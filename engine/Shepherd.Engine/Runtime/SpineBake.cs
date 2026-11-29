using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Shepherd.Engine.Native;

namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.2 spine, item 4 (vita/notes/kit14-2-spine.md): pre-parsed Spine skeleton data. A big binary skeleton file's parse runs in the
/// game's spine-unity (interpreted on the Vita) and costs minutes on the device; here the Mac's pack builder run records each parse's FINISHED
/// SkeletonData graph -- every object, every field, every array, every string, in the parse's own identity structure -- into a bake file beside
/// the pack (owner-local, game-derived: never in git), and the Vita builds the same graph from it, with no parse, through the --spine-once
/// rewrite's reuse hook (SkeletonDataAsset.GetSkeletonData asks right before it would parse, after its atlases were read).
/// <para>What makes the built graph the parse's, field by field (the Mac's check mode, SHEPHERD_K142_SPINEBAKE=check, compares the two):
/// - every object of the graph is made as the parse's object of that type, and every field written with the parse's value; the objects whose
///   construction builds a runtime collection the game can see (Animation's timeline id set) are made by their own constructor with the
///   parse's arguments, and a skin's entries go in through the skin's own SetAttachment in the parse's order (the dictionary the parse left);
/// - the arrays the read-time array sharing (SpineReadShare) saw are handed to it again in the parse's order, so the sharing table ends as
///   the parse leaves it and the graph holds the same shared arrays; every other array, and every string, is the graph's own, with the
///   parse's identity structure (a string or array the parse used twice is one object here too);
/// - what belongs to the asking asset is its own: its atlas regions (the attachments draw from its own regions), a fresh attachment loader
///   over its own atlases (as GetSkeletonData makes one), its waiting skins' tokens on its own skeleton file record;
/// - the vertex attachment ids are the ones its parse would have taken: the parse's count is reserved under the counter's lock before any
///   is handed out, and every recorded id moved by the same amount (what the counter's start differs by).
/// A bake entry is used only for its inputs: the same pack (the pack's identity and its payload hash: the skeleton and atlas bytes are the
/// pack's records), the same skeleton and atlas records, the same scale bits, binary, no modifier, the same spine-unity build (its module
/// id: the field layout the bake names) and the same engine settings the graph depends on (lazy skins, array sharing, streaming: their
/// effective values, and <see cref="GraphRev"/> for the engine's own parse-side code). Anything else -- no bake file, another pack, an entry
/// missing, any check failing -- parses as before (the live read), with a line saying why.
/// What the bytes can and cannot do: the file's index sits under its own hash and every entry is checked chunk by chunk right after each card
/// read, before any of its bytes is used (a bad chunk is read again once, then the entry is refused); every count and length is bounded by the
/// bytes left; an object is made only as one of the shapes and types the recording makes, every field is written only with its own kind, and
/// every reference written is checked against its field's type -- so no byte of the file can make a graph the runtime's types do not allow; a
/// changed byte is a refusal. A sharing table that cannot answer as it answered the recorded parse (busy on another thread, stopped) is a
/// refusal too: the recorded graph names one array where such a parse would hold several.</para>
/// Switches (env files): SHEPHERD_K142_SPINEBAKE=0 = the live read (14.1 + (d)); SHEPHERD_K142_SPINEBAKE_FILE=&lt;file&gt; (default: the pack's
/// folder / shepherd.spinebake). Mac only: SHEPHERD_K142_SPINEBAKE_OUT=&lt;file&gt; (the pack builder's run: every parse of a skeleton file of
/// SHEPHERD_K142_SPINEBAKE_MIN_KB or more (default 64) is recorded), SHEPHERD_K142_SPINEBAKE=check (parse live AND build from the bake,
/// compare every field, keep the live graph).</summary>
[ProfileOnly]
public static class SpineBake
{
    static string Env(string n) => (Environment.GetEnvironmentVariable(n) ?? "").Trim();
    static readonly string Setting = Env("SHEPHERD_K142_SPINEBAKE").ToLowerInvariant();
    public static readonly bool On = Profile.Vita && Setting is not ("0" or "off");
#if !SHEPHERD_EBOOT
    static readonly bool CheckMode = On && Setting == "check";
    static readonly string OutPath = Env("SHEPHERD_K142_SPINEBAKE_OUT");
    static bool Recording => OutPath.Length > 0 && Profile.Vita;
#else
    const bool CheckMode = false;
    static bool Recording => false;
    const string OutPath = "";
#endif
    static readonly int MinBytes = (int.TryParse(Env("SHEPHERD_K142_SPINEBAKE_MIN_KB"), out var mk) && mk >= 0 ? mk : 64) << 10;
#if !SHEPHERD_EBOOT
    static readonly string TestBreak = Env("SHEPHERD_K142_SPINEBAKE_TEST_BREAK").ToLowerInvariant();
#endif
    public const string FileName = "shepherd.spinebake";
    const uint Magic = 0x52475053;   // "SPGR" (a Spine graph; not kit #7's pose bake, Diag/SpineBake.cs, whose files start "SPBK")
    const int Version = 3;   // (3: the index under its own hash, every entry checked in chunks before any of its bytes is used; 2: static references, the read-once share flags)
    /// <summary>An entry is checked in chunks of this size (XXH32 each, in the index): every chunk is checked right after its card read and
    /// before any of its bytes is used (a bad one is read again once through a fresh open, then the entry is refused: the live parse).</summary>
    const int ChunkBytes = 32 << 10;
    /// <summary>The engine's own parse-side code a recorded graph depends on (the lazy skins' waiting rules, the array sharing's kept / handed
    /// back rules, the streaming): bump it with any change there, so a bake recorded before the change is refused (the settings line).</summary>
    const int GraphRev = 1;

    // field kinds in a type's field list
    const byte KBool = 1, KU8 = 2, KI8 = 3, KI16 = 4, KU16 = 5, KI32 = 6, KU32 = 7, KI64 = 8, KU64 = 9, KF32 = 10, KF64 = 11, KRef = 12, KVaId = 13;
    // object shapes
    const byte SObj = 1, SPrim = 2, SIds = 3, SRefArr = 4, SDict = 5, SList = 6, SAnim = 7;
    // content kinds (primitive arrays)
    const byte CF32 = 1, CI32 = 2, CI16 = 3, CU16 = 4, CU8 = 5, CBool = 6;
    // reference tags (a reference is 0 = null, else 1 + (index << 3 | tag))
    const int TObj = 0, TStr = 1, TIntern = 2, TRegion = 3, TPage = 4, TLoader = 5, TToken = 6, TStatic = 7;

    static int _loads, _refusals; static double _loadMs; static long _loadObjects;
#if !SHEPHERD_EBOOT
    static int _recorded;
#endif
    static string _fileNote;

    /// <summary>The engine settings a recorded graph depends on (a skin waits only when lazy skins and streaming are on; arrays are shared only
    /// with the sharing on): the bake is used only under the settings it was made with.</summary>
    /// The EFFECTIVE values (an env line that spells out a default is the same setting), and <see cref="GraphRev"/> for the engine's own code.
    static string Config() => $"rev={GraphRev} lazy={(SpineLazySkins.On ? 1 : 0)} share={(SpineReadShare.On ? 1 : 0)} stream={(SpineReadShare.Stream ? 1 : 0)} streammin={SpineReadShare.StreamMinBytes} lazyskip={SpineLazySkins.SkipList} shareskip={SpineReadShare.SkipList}";

    public static string ModeLine()
    {
        if (!Profile.Vita) return null;
        if (!On) return Setting.Length > 0 ? $"[spinebake] pre-parsed Spine data off (SHEPHERD_K142_SPINEBAKE={Setting}): every skeleton file is parsed (the live read)" : null;
        return $"[spinebake] pre-parsed Spine data: on (kit 14.2; a skeleton recorded by the pack builder is built from {(InPath() ?? "(no pack: none)")} with no parse; SHEPHERD_K142_SPINEBAKE=0 = the live read)"
            + (CheckMode ? "; CHECK mode: every recorded skeleton is parsed live AND built from the bake, the two compared field by field, the live graph kept" : "")
            + (Recording ? $"; RECORDING every parse of a skeleton file of {MinBytes / 1024:N0} KiB or more into {OutPath}" : "");
    }

    static string InPath()
    {
        var p = Env("SHEPHERD_K142_SPINEBAKE_FILE");
        if (p.Length > 0) return p;
        return string.IsNullOrEmpty(Assets.PackAssets.Dir) ? null : Path.Combine(Assets.PackAssets.Dir, FileName);
    }

    // ================================================================== the reuse hook (SpineReadOnce.Reuse asks first)
    /// <summary>The asker's graph built from the bake, or null (it parses: the live read, or read once's copy). Called right before the parse.</summary>
    internal static object Load(object asset)
    {
        if (!On || CheckMode || Recording || asset is not UnityEngine.Object u) return null;
        var json = Field(asset, "skeletonJSON") as UnityEngine.TextAsset; if (json == null || BytesLen(json) < MinBytes) return null;   // (a small file is never recorded: no bake read for it)
        var bake = Bake.Get(); if (bake == null) return null;
        var key = Key(json); if (key == null) return null;
        if (!bake.Entries.TryGetValue(key, out var e)) return null;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        string why = Inputs(asset, json, e, out var atlases);
        object data = null; int objs = 0, b0 = 0, shared = 0, rereads = 0; IdCounter ctr = null; string phases = null;
        if (why == null)
        {
            // read once (kit 14.1's row, its rules): a second asset of one skeleton file shares with the first asset's built graph exactly what
            // that row's copy shares (arrays, strings, the timelines that hold only numbers and indices, the waiting skins' string table)
            bool shareRow = SpineReadOnce.ShareOn && e.Length >= SpineReadOnce.ShareMinBytes && e.Records > 1 && !SpineReadOnce.ShareSkips(u.name);
            var from = shareRow ? Shares.Take(e.Blob) : null;
            if (shareRow && from == null && SpineReadOnce.HasSourceFor(asset))
            {   // the first asset of this file was PARSED (its bake was refused or its build failed): read once's copy of that parse follows, as in
                // kit 14.1 -- it shares with that graph and lets the source's snapshot go (a whole graph of its own here would hold both)
                _deferred++;
                Log.Info($"[spinebake] f{Time.FrameCount} '{u.name}' ({key}): left to read once -- the first asset of this skeleton file was parsed, so this one copies that parse (kit 14.1's path; {(System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F0} ms)");
                return null;
            }
            try
            {
                ctr = IdCounter.Of(asset.GetType().Assembly);
                b0 = ctr.Reserve(e.Ids);   // the ids its parse would take, reserved before any is handed out
                var b = new Builder(bake, e, asset, json, atlases, b0, probe: false);
                if (from != null) b.ShareFrom(from, ShareName(e.Blob));
                else if (shareRow) b.CollectShares();
#if !SHEPHERD_EBOOT
                if (Brk("failfirst") && shareRow && from == null && !_failedFirst) { _failedFirst = true; throw new InvalidOperationException("TEST: the first asset's build fails"); }   // (negative control: the mixed path)
#endif
                data = b.Run(); objs = b.Objects; phases = b.Phases; shared = b.SharedCount; rereads = b.Rereads;
                if (b.Collected != null) Shares.Put(e.Blob, data, b.Collected, $"'{u.name}' ({key})");
            }
            catch (Exception ex)
            {
                data = null; why = "the bake could not be built (" + ex.GetType().Name + ": " + ex.Message + ")";
                if (ctr != null && !ctr.GiveBack(b0, e.Ids)) why += "; WARN: its reserved ids could not be given back (taken after them meanwhile): every later id runs " + e.Ids + " ahead";
            }
        }
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (data == null)
        {
            _refusals++;
            Log.Info($"[spinebake] f{Time.FrameCount} '{u.name}' ({key}) parses (the live read): {why} ({ms:F0} ms)");
            return null;
        }
        _loads++; _loadMs += ms; _loadObjects += objs; _rereads += rereads;
        Log.Info($"[spinebake] f{Time.FrameCount} '{u.name}' ({key}) built from the bake in {ms:F0} ms -- no parse (the Mac's parse took {e.ParseMs:F0} ms): {objs:N0} objects{(shared > 0 ? $" ({objs - shared:N0} its own, {shared:N0} shared with {ShareName(e.Blob)}'s graph: read once; SHEPHERD_SPINE_ONCE=0 = all its own)" : "")}, {e.Interns:N0} arrays through the sharing, {e.Bytes / 1024.0:N0} KiB of the bake read{(rereads > 0 ? $" ({rereads} chunk(s) read again after a bad check, then right)" : "")}; vertex attachment ids from {b0:N0} (the counter moved by {e.Ids:N0}, reserved before any was handed out); {phases}");
        return data;
    }
    static int _deferred, _rereads;
#if !SHEPHERD_EBOOT
    static bool _failedFirst;
#endif

    /// <summary>Why the entry does not apply to this asker (null = it does): the scale bits, binary, no modifier, its atlases (count, records, pages,
    /// regions); the atlases' Atlas objects are returned for the build.</summary>
    static string Inputs(object asset, UnityEngine.TextAsset json, Entry e, out object[] atlases)
    {
        atlases = null;
        if (BitConverter.SingleToInt32Bits(Field(asset, "scale") is float s ? s : float.NaN) != e.ScaleBits) return "its scale differs from the recorded parse's";
        if (json.name.ToLower().Contains(".skel") != e.Binary) return "binary / JSON differs from the recorded parse's";
        if (Field(asset, "skeletonDataModifiers") is IEnumerable mods) foreach (var m in mods) if (m is UnityEngine.Object mo ? mo : m != null) return "it has a skeleton data modifier";
        if (BytesLen(json) != e.Length) return "its skeleton file's length differs from the recorded one";
        var aa = (Field(asset, "atlasAssets") as Array)?.Cast<object>().Where(x => x is UnityEngine.Object o && o).ToArray() ?? Array.Empty<object>();
        if (aa.Length != e.Atlases.Length) return $"its {aa.Length} atlas asset(s) are not the recorded {e.Atlases.Length}";
        var at = new object[aa.Length];
        for (int i = 0; i < aa.Length; i++)
        {
            var tx = Field(aa[i], "atlasFile") as UnityEngine.TextAsset;
            if (tx == null || Key(tx) != e.Atlases[i].Key) return $"atlas {i}'s text is not the recorded record ({e.Atlases[i].Key})";
            at[i] = aa[i].GetType().GetMethod("GetAtlas", Type.EmptyTypes)?.Invoke(aa[i], null);
            if (at[i] == null) return $"atlas {i} did not load";
            if (((IList)Field(at[i], "pages")).Count != e.Atlases[i].Pages || ((IList)Field(at[i], "regions")).Count != e.Atlases[i].Regions) return $"atlas {i}'s pages / regions differ in number from the recorded parse's";
        }
        atlases = at;
        return null;
    }

    // ================================================================== the bake file (read side)
    sealed class AtlasKey { public string Key; public int Pages, Regions; }
    sealed class Entry
    {
        public int Blob; public long Offset; public int Bytes;
        public int ScaleBits, Length, V0, Ids, Interns, Objects, Records; public bool Binary; public double ParseMs; public AtlasKey[] Atlases;
        public int Chunk; public uint[] Hashes;   // the entry's bytes in chunks of Chunk, an XXH32 each (checked before use)
    }
    sealed class Bake
    {
        public string Path; public Guid Mvid; public string Config, Pack;
        public readonly Dictionary<string, Entry> Entries = new(StringComparer.Ordinal);
        static Bake _one; static bool _tried;
        public static Bake Get()
        {
            if (_tried) return _one;
            _tried = true;
            var p = InPath();
            if (p == null || !File.Exists(p)) { _fileNote = p == null ? "no pack: no bake" : "no bake file (" + p + ")"; Log.Info("[spinebake] " + _fileNote + ": every skeleton file is parsed"); return null; }
            try
            {
                var b = Read(p); string why = b.Refuse();
                if (why != null) { _fileNote = "bake file refused: " + why; Log.Warn("[spinebake] " + p + ": " + why + " -- every skeleton file is parsed"); return null; }
                int blobs = 0; foreach (var x in b.Entries.Values) blobs = Math.Max(blobs, x.Blob + 1);   // (no value-type generic: the engine's image has none of these)
                _fileNote = $"{blobs} recorded skeleton(s) under {b.Entries.Count} record(s)";
                Log.Info($"[spinebake] {p}: {_fileNote} ({new FileInfo(p).Length / 1024.0:N0} KiB); made for this pack and this spine-unity build");
                return _one = b;
            }
            catch (Exception e) { _fileNote = "bake file unreadable"; Log.Warn($"[spinebake] {p}: unreadable ({e.GetType().Name}: {e.Message}) -- every skeleton file is parsed"); return null; }
        }
        static Bake Read(string p)
        {
            // header: magic, version, the index's length and XXH32; then the index (read with the engine's own reader, checked before any of it is
            // used: no BinaryReader in the device's trimmed core library), then the entries. (No stackalloc in a method that throws: the Vita build
            // could not unwind out of such a frame -- kit 14.2 boot's stale-pk2 root cause.)
            long fileLen = new FileInfo(p).Length;
            var h = new byte[16]; int got = 0;
            using (var fh = File.OpenHandle(p, FileMode.Open, FileAccess.Read, FileShare.Read)) while (got < 16) { int k = RandomAccess.Read(fh, h.AsSpan(got), got); if (k <= 0) break; got += k; }
            if (got < 16 || System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(h) != Magic) throw new InvalidDataException("not a Shepherd Spine graph bake (" + FileName + ")");
            int ver = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(4));
            if (ver != Version) throw new InvalidDataException("bake version " + ver + ", this engine reads " + Version);
            int ilen = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(8)); uint ihash = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12));
            if (ilen <= 0 || ilen > (4 << 20) || 16L + ilen > fileLen) throw new InvalidDataException("its index (" + ilen + " B) does not fit the file (" + fileLen + " B): a truncated or damaged copy");
            using var r = new In(p, 16, ilen, ilen + 4096, ilen, new[] { ihash });   // (one chunk: the whole index, checked before any of it is read)
            var mv = new byte[16]; for (int k = 0; k < 16; k++) mv[k] = r.U8();
            var b = new Bake { Path = p, Mvid = new Guid(mv), Config = r.BS(), Pack = r.BS() };
            int n = r.V();
            for (int i = 0; i < n; i++)
            {
                long off = r.I64(); int bytes = r.I32(), sbits = r.I32(); bool bin = r.U8() != 0; int len = r.I32(), ids = r.I32(), interns = r.I32(), objs = r.I32(); double pms = BitConverter.Int64BitsToDouble(r.I64());
                int chunk = r.I32(), nh = r.V();
                if (bytes <= 0 || off < 16L + ilen || off + bytes > fileLen) throw new InvalidDataException($"entry {i} ({off}+{bytes}) lies outside the file ({fileLen} B): a truncated or damaged copy");
                if (chunk < (4 << 10) || chunk > (128 << 10) || (chunk & 4095) != 0 || nh != (int)((bytes + (long)chunk - 1) / chunk)) throw new InvalidDataException($"entry {i}: its chunk table ({nh} x {chunk} B) does not cover its {bytes} B");
                var hs = new uint[nh]; for (int k = 0; k < nh; k++) hs[k] = unchecked((uint)r.I32());
                int nk = r.V();
                for (int k = 0; k < nk; k++)
                {   // one blob, a record per asset that parsed to it (each with its own atlas records)
                    var e = new Entry { Offset = off, Bytes = bytes, ScaleBits = sbits, Binary = bin, Length = len, Ids = ids, Interns = interns, Objects = objs, ParseMs = pms, Blob = i, Records = nk, Chunk = chunk, Hashes = hs };
                    var key = r.BS(); e.V0 = r.I32();
                    e.Atlases = new AtlasKey[r.V()];
                    for (int a = 0; a < e.Atlases.Length; a++) e.Atlases[a] = new AtlasKey { Key = r.BS(), Pages = r.I32(), Regions = r.I32() };
                    b.Entries[key] = e;
                }
            }
            r.Finish("the index");
            return b;
        }
        public string Refuse()
        {
            var spine = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "spine-unity");
            if (spine == null) return "spine-unity is not loaded";
            if (spine.ManifestModule.ModuleVersionId != Mvid) return $"made with another spine-unity build ({Mvid} vs {spine.ManifestModule.ModuleVersionId})";
            if (Config != Config()) return $"made under other settings ({Config} vs {Config()})";
            if (Pack != PackIdentity()) return $"made for another pack ({Pack} vs {PackIdentity()})";
            return null;
        }
    }
    /// <summary>The pack a bake was made for: its layout (payload offset and size, TOC size, object and file counts) and its payload hash (the bake
    /// property every pack carries: a hash of the payload bytes), so a re-baked pack is another. (Not PackReader.Identity: the eboot apps leave
    /// kit #8's preload hooks out, and that property with them.)</summary>
    static string PackIdentity()
    {
        var r = Assets.PackAssets.Reader;
        return r == null ? "(no pack)" : $"payload {r.PayloadOffset}+{r.PayloadSize} toc {r.TocBytes} objects {r.ObjectCount} files {r.FileCount} {Assets.PackAssets.Property("payload-hash") ?? "-"}";
    }
    static string Key(UnityEngine.TextAsset t) => Objects.Get(t) is { } r && r.SourceFile is Shepherd.Assets.SerializedFile f ? f.Name + "#" + r.PathId : null;
    static int BytesLen(UnityEngine.TextAsset t) => Objects.Get(t)?.Get("__bytes") switch { byte[] b => b.Length, Assets.PackAssets.PackBytes pb => pb.Length, _ => -1 };

    /// <summary>A forward reader over one range of the bake file (the index, or one entry): a native buffer refilled from the card in order (no
    /// managed large object), varints and raw little-endian values. The range is checked in chunks (an XXH32 each, from the index): every card
    /// read brings whole chunks, each checked right after the read and before any of its bytes is used (kit 14.1's rule: a read that succeeds
    /// can still return wrong bytes); a chunk that fails is read again once through a fresh open of the file, and if it fails again the reader
    /// throws (the asker then parses: the live read). New bytes land 8-aligned in the buffer (the hash reads 32-bit words).</summary>
    sealed unsafe class In : IDisposable
    {
        readonly Microsoft.Win32.SafeHandles.SafeFileHandle _h; readonly string _path; long _at; readonly long _start, _end; byte* _b; int _n, _i; readonly int Cap, _chunk; readonly uint[] _hashes;
        public int Reads, Rereads; public long Got, CheckTicks;
        public In(string path, long offset, int length, int cap, int chunk, uint[] hashes)
        {
            if (hashes == null || chunk <= 0 || (long)hashes.Length * chunk < length) throw new InvalidDataException("the range has no chunk table");
            _path = path; _h = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.None);
            _chunk = chunk; _hashes = hashes;
            Cap = Math.Max(cap, chunk + 4096) + 8; _start = _at = offset; _end = offset + length; _b = (byte*)Marshal.AllocHGlobal(Cap);
        }
        /// <summary>The longest run of bytes this reader holds at once (a Need or Peek of more is refused).</summary>
        int MaxSpan => Cap - 8 - _chunk;
        void Need(int k)
        {
            if (_n - _i >= k) return;
            if (k > MaxSpan) throw new InvalidOperationException($"a read of {k} B past the bake reader's buffer");
            int keep = _n - _i, pad = (8 - (keep & 7)) & 7;   // (the kept tail moved so that the next card read lands 8-aligned)
            Buffer.MemoryCopy(_b + _i, _b + pad, Cap - pad, keep); _i = pad; _n = pad + keep;
            while (_n - _i < k)
            {
                long left = _end - _at; if (left <= 0) throw new EndOfStreamException("the bake entry ends early");
                int want = (int)Math.Min(Cap - _n, left);
                if (want < left) want -= want % _chunk;   // whole chunks (the range's last one may be short); want >= one chunk: k <= MaxSpan
                ReadAt(_h, _b + _n, want, _at);
                Reads++; Got += want;
                long c0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Check(_b + _n, want, _at);
                CheckTicks += System.Diagnostics.Stopwatch.GetTimestamp() - c0;
                _n += want; _at += want;
            }
        }
        static void ReadAt(Microsoft.Win32.SafeHandles.SafeFileHandle h, byte* dst, int n, long at)
        {
            for (int done = 0; done < n;)
            {
                int got = RandomAccess.Read(h, new Span<byte>(dst + done, n - done), at + done);
                if (got <= 0) throw new EndOfStreamException("the bake file ends early");
                done += got;
            }
        }
        /// <summary>The chunks in [at, at + n) against their hashes; a bad one read again once (a fresh open), then refused.</summary>
        void Check(byte* p, int n, long at)
        {
            for (int o = 0; o < n; o += _chunk)
            {
                int len = Math.Min(_chunk, n - o); long k = (at + o - _start) / _chunk;
                if ((at + o - _start) % _chunk != 0 || k >= _hashes.Length) throw new InvalidDataException("a bake read off its chunk table");
#if !SHEPHERD_EBOOT
                bool flip = TestFlip((int)k, _hashes.Length, again: false); if (flip) p[o + len / 2] ^= 0x10;   // (negative control: the card returned one wrong byte)
#endif
                if (Xxh32(p + o, len) == _hashes[k]) continue;
                Rereads++;
                using (var h2 = File.OpenHandle(_path, FileMode.Open, FileAccess.Read, FileShare.Read, FileOptions.None)) ReadAt(h2, p + o, len, at + o);
#if !SHEPHERD_EBOOT
                if (TestFlip((int)k, _hashes.Length, again: true)) p[o + len / 2] ^= 0x10;
#endif
                if (Xxh32(p + o, len) != _hashes[k])
                    throw new InvalidDataException($"its chunk {k} (file offset {at + o:N0}, {len:N0} B) differs from its hash, read twice (a damaged card or copy of {FileName})");
                Log.Warn($"[spinebake] {FileName}: chunk {k} (file offset {at + o:N0}) differed from its hash on its first read and was right when read again (a card read that returned wrong bytes)");
            }
        }
        /// <summary>The range read to its end (the reader's whole range consumed), or throw.</summary>
        public void Finish(string what) { if (Left != 0) throw new InvalidDataException($"{what} has {Left:N0} B its reader did not take (a damaged copy)"); }
        public byte U8() { Need(1); return _b[_i++]; }
        public int Left => (int)Math.Min(int.MaxValue, _end - _at + (_n - _i));
        /// <summary>n items of at least `each` bytes each still fit the range (a count read from the file never asks for more than it holds).</summary>
        public int Count(int n, int each = 1, string what = "a count") => n >= 0 && (long)n * each <= Left ? n : throw new InvalidDataException($"{what} of {n} does not fit the {Left:N0} B left (a damaged copy)");
        public int V()   // unsigned varint (7 bits a byte)
        {
            int avail = _n - _i;
            if (avail < 5) { avail = Math.Min(5, Left); if (avail <= 0) throw new EndOfStreamException("the bake range ends early"); Need(avail); }
            uint r = 0; int s = 0; byte x;
            do { if (avail-- == 0) throw new InvalidDataException("a varint runs past the bake range"); x = _b[_i++]; r |= (uint)(x & 0x7F) << s; s += 7; } while ((x & 0x80) != 0 && s < 35);
            return (int)r;
        }
        public int Z() { uint v = (uint)V(); return (int)(v >> 1) ^ -(int)(v & 1); }   // zigzag
        public long Z64() { int avail = Math.Min(10, Left); if (avail <= 0) throw new EndOfStreamException("the bake range ends early"); Need(avail); ulong r = 0; int s = 0; byte x; do { if (avail-- == 0) throw new InvalidDataException("a varint runs past the bake range"); x = _b[_i++]; r |= (ulong)(x & 0x7F) << s; s += 7; } while ((x & 0x80) != 0 && s < 70); return (long)(r >> 1) ^ -(long)(r & 1); }
        public int I32() { Need(4); int v = *(int*)(_b + _i); _i += 4; return v; }   // (an unaligned 32-bit LDR: allowed on the A9)
        public long I64() { Need(8); ulong v = 0; for (int k = 7; k >= 0; k--) v = v << 8 | _b[_i + k]; _i += 8; return (long)v; }   // (byte loads: never an unaligned LDRD, which faults on the A9)
        public string S() { int n = V(); if (n == 0) return null; n--; return Utf8(n); }
        // (the byte[] overload, as the parse's own reader decodes: it is in the device's compiled core library; the pointer overload is not)
        byte[] _sb = new byte[1024];
        string Utf8(int n)
        {
            if (n == 0) return "";
            Count(n, 1, "a string's length");
            if (_sb.Length < n) _sb = new byte[Math.Max(n, _sb.Length * 2)];
            fixed (byte* d = _sb) Bytes(d, n);
            return Encoding.UTF8.GetString(_sb, 0, n);
        }
        public string BS() => Utf8(V());   // (a BinaryWriter string: its length, its bytes)
        public void SkipS() { int n = V(); if (n > 0) Skip(n - 1); }
        public void Skip(int n) { while (n > 0) { if (_n - _i == 0) Need(1); int k = Math.Min(n, _n - _i); _i += k; n -= k; } }
        /// <summary>n bytes into dst (dst may be larger than the buffer).</summary>
        public void Bytes(byte* dst, int n)
        {
            while (n > 0)
            {
                if (_n - _i == 0) Need(1);
                int k = Math.Min(n, _n - _i); Buffer.MemoryCopy(_b + _i, dst, k, k); _i += k; dst += k; n -= k;
            }
        }
        /// <summary>The next n bytes as a span, when they fit the buffer (null pointer otherwise: the caller copies them out).</summary>
        public byte* Peek(int n) { if (n > MaxSpan) return null; Need(n); var p = _b + _i; _i += n; return p; }
        public void Dispose() { if (_b != null) { Marshal.FreeHGlobal((IntPtr)_b); _b = null; } _h.Dispose(); }
    }

    // ================================================================== the build (one asker's graph from its entry)
    /// <summary>A chunked object table: no array of it reaches the GC's large-object size (an array of ~120,000 references would: a hole in
    /// the pool the GC shares with newlib once it is freed).</summary>
    sealed class Table
    {
        readonly List<object[]> _c = new(); int _n;
        public int Count => _n;
        public void Add(object o) { if ((_n & 1023) == 0) _c.Add(new object[1024]); _c[_n >> 10][_n & 1023] = o; _n++; }
        public object this[int i] { get => (uint)i < (uint)_n ? _c[i >> 10][i & 1023] : throw new InvalidDataException("a reference past its table (" + i + " of " + _n + ")"); set => _c[i >> 10][i & 1023] = value; }
    }


    /// <summary>Read once for built graphs: what a second asset of the same blob takes from the first's built graph -- the objects the bake marked
    /// shareable (in object order), the strings, the sharing's answers per content. Held only while the first graph lives (keyed weakly by its
    /// root) and given up after one copy (SHEPHERD_SPINE_ONCE_KEEP=1 keeps it), as the row's source snapshot is.</summary>
    sealed class ShareCache { public Table Shared = new(), Strs, Memo; public string Name; }
    /// <summary>The build cannot be the parse's graph (the sharing table could not answer as it answered the recorded parse): the asker parses.</summary>
    sealed class NotTheParse : InvalidOperationException { public NotTheParse(string m) : base(m) { } }
    static class Shares
    {
        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, ShareCache> _byRoot = new();
        static readonly Dictionary<int, WeakReference> _root = new();
        public static void Put(int blob, object root, ShareCache c, string name)
        {
            if (root == null) return;
            c.Name = name;
            lock (_root) { _byRoot.AddOrUpdate(root, c); _root[blob] = new WeakReference(root); }
        }
        public static ShareCache Take(int blob)
        {
            lock (_root)
            {
                if (!_root.TryGetValue(blob, out var w) || w.Target is not { } root || !_byRoot.TryGetValue(root, out var c)) return null;
                if (!SpineReadOnce.ShareKeep) { _byRoot.Remove(root); _root.Remove(blob); }   // one copy per source
                _lastName[blob] = c.Name;
                return c;
            }
        }
        public static readonly Dictionary<int, string> _lastName = new();
    }
    static string ShareName(int blob) { lock (Shares._lastName) return Shares._lastName.TryGetValue(blob, out var n) ? n : "the first asset"; }
    /// <summary>A chunked int table (chunks of 1,024: no large temporaries).</summary>
    sealed class IntTable
    {
        readonly List<int[]> _c = new(); int _n;
        public int Count => _n;
        public void Add(int v) { if ((_n & 1023) == 0) _c.Add(new int[1024]); _c[_n >> 10][_n & 1023] = v; _n++; }
        public int this[int i] { get => (uint)i < (uint)_n ? _c[i >> 10][i & 1023] : throw new InvalidDataException("an index past its table"); set => _c[i >> 10][i & 1023] = value; }
    }
    sealed class TypePlan
    {
        public Type T; public byte Shape; public Type Elem; public byte ContentKind;
        public FieldInfo[] Fields; public byte[] Kinds; public int[] Offsets; public ConstructorInfo Ctor;
        /// <summary>Per reference field: its declared type, and the last object type seen fit it (a written reference is checked against the field's
        /// type: never an object of another type in a typed field, whatever the bytes say).</summary>
        public Type[] RefTypes, LastOk;
        public bool Skip; TypePlan _twin;
        /// <summary>The same plan, for an object a read-once copy takes from the first graph: its payload is read past, nothing written.</summary>
        public TypePlan SkipTwin => _twin ??= new TypePlan { T = T, Shape = Shape, Elem = Elem, ContentKind = ContentKind, Fields = Fields, Kinds = Kinds, Offsets = Offsets, Ctor = Ctor, RefTypes = RefTypes, LastOk = LastOk, Skip = true };
    }

    /// <summary>One asker's graph. probe = the Mac check mode's second graph: ids from the recorded start without a reservation, arrays looked up
    /// in the sharing table without adding (the live parse has just added them), nothing of it kept.</summary>
    sealed unsafe class Builder
    {
        readonly Bake _bake; readonly Entry _e; readonly object _asset; readonly UnityEngine.TextAsset _json; readonly object[] _atlases; readonly int _shift; readonly bool _probe;
        readonly Table _objs = new(), _interns = new(); Table _strs = new();
        object _loader, _record; string _assetName;
        TypePlan[] _types; object[] _statics; readonly Table _tokens = new(), _plans = new(), _skins = new(), _ent = new(), _anims = new(); IList[] _regions, _pages;   // (chunked: no large temporaries)
        public int Objects => _objs.Count;
        public string Phases;
        ShareCache _from; int _fromAt; public ShareCache Collected; public int SharedCount, Rereads;
        public void ShareFrom(ShareCache c, string name) { _from = c; }
        public void CollectShares() { Collected = new ShareCache(); }
        public Builder(Bake bake, Entry e, object asset, UnityEngine.TextAsset json, object[] atlases, int shift, bool probe)
        { _bake = bake; _e = e; _asset = asset; _json = json; _atlases = atlases; _shift = shift; _probe = probe; }

        public object Run()
        {
            var spine = _asset.GetType().Assembly;
            _assetName = ((UnityEngine.Object)_asset).name;
            // the asker's own attachment loader over its own atlases, as GetSkeletonData makes one (its waiting skins are read with it later)
            var atlasT = spine.GetType("Spine.Atlas", true); var arr = Array.CreateInstance(atlasT, _atlases.Length); for (int i = 0; i < _atlases.Length; i++) arr.SetValue(_atlases[i], i);
            _loader = _atlases.Length > 0 ? Activator.CreateInstance(spine.GetType("Spine.AtlasAttachmentLoader", true), new object[] { arr }) : Activator.CreateInstance(spine.GetType("Spine.Unity.RegionlessAttachmentLoader", true));
            _record = Shepherd.Engine.Native.Objects.Get(_json)?.Get("__bytes");
            if (_record is not (byte[] or Assets.PackAssets.PackBytes)) throw new InvalidOperationException("the asker's skeleton file has no readable record");
            using var r = new In(_bake.Path, _e.Offset, _e.Bytes, 256 << 10, _e.Chunk, _e.Hashes);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            // types
            int nt = r.Count(r.V(), 2, "a type count"); _types = new TypePlan[nt];
            for (int i = 0; i < nt; i++) _types[i] = Plan(r, spine);
            // strings (each one object, as the parse made them)
            long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
            int ns = r.Count(r.V(), 1, "a string count");
            if (_from != null) { for (int i = 0; i < ns; i++) r.SkipS(); _strs = _from.Strs; if (_strs.Count != ns) throw new InvalidOperationException("the first graph has " + _strs.Count + " strings, this entry " + ns); }   // (a read-once copy: the first graph's strings, as the row's copy shares them)
            else for (int i = 0; i < ns; i++) _strs.Add(r.S());
            if (Collected != null) Collected.Strs = _strs;
            // tokens: a waiting skin's section on the asker's own skeleton file record
            int nk = r.Count(r.V(), 2, "a token count"), recLen = _record is byte[] rb ? rb.Length : ((Assets.PackAssets.PackBytes)_record).Length;
            for (int i = 0; i < nk; i++) { int off = r.V(), seq = r.V(); if (i == 0 && Brk("token")) off++; if (off < 0 || off >= recLen) throw new InvalidDataException("a waiting skin's section past its skeleton file"); _tokens.Add(SpineLazySkins.TokenAt(_record, off, seq, _assetName)); }
            int nst = r.Count(r.V(), 2, "a static count"); _statics = new object[nst];   // (statics: a runtime's own objects the parse's graph points at, e.g. ExposedList's shared empty arrays)
            for (int i = 0; i < nst; i++) { var tn = r.S(); var fn = r.S(); var st = TypeNames.Resolve(tn, spine) ?? throw new InvalidOperationException("type " + tn); _statics[i] = (st.GetField(fn, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic) ?? throw new MissingFieldException(tn, fn)).GetValue(null); }
            _regions = new IList[_atlases.Length]; _pages = new IList[_atlases.Length];
            for (int i = 0; i < _atlases.Length; i++) { _regions[i] = (IList)Field(_atlases[i], "regions"); _pages[i] = (IList)Field(_atlases[i], "pages"); }
            // the arrays the sharing saw, in the parse's order: the sharing table gets them as the parse handed them in
            long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
            Interns(r);
            long t3 = System.Diagnostics.Stopwatch.GetTimestamp();
            // every other object: allocated first (the payloads refer forward), then filled
            int no = r.Count(r.V(), 1, "an object count");
            for (int i = 0; i < no; i++) _objs.Add(Alloc(r));
            if (_from != null && _fromAt != _from.Shared.Count) throw new InvalidOperationException($"the first graph has {_from.Shared.Count} shareable objects, this entry {_fromAt}");
            long t4 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < no; i++) Fill(r, _objs[i], (TypePlan)_plans[i]);
            long t5 = System.Diagnostics.Stopwatch.GetTimestamp();
            var root = Ref(r.V());
            r.Finish("the entry");   // (every byte of the entry read and checked before the skins and animations are put together)
            Rereads = r.Rereads;
            if (root == null || root.GetType().FullName != "Spine.SkeletonData") throw new InvalidDataException("the entry's root is not a SkeletonData");
#if !SHEPHERD_EBOOT
            if (SpanCheck) Log.Info($"[spinebake] TEST span check '{_assetName}': {_spanChecked:N0} contents taken straight from the read buffer, {_spanBad} answered otherwise by the sharing table");
#endif
            // the skins' entries through the skin's own SetAttachment, in the parse's order; then the animations by their own constructor
            for (int i = 0; i < _skins.Count; i += 3) SkinEntries(_skins[i], (int)_skins[i + 1], (int)_skins[i + 2]);
            long t6 = System.Diagnostics.Stopwatch.GetTimestamp();
            for (int i = 0; i < _anims.Count; i += 2) { var a = (object[])_anims[i + 1]; ((ConstructorInfo)a[3]).Invoke(_anims[i], new[] { a[0], a[1], a[2] }); }
            long t7 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!_probe) SpineLazySkins.Baked(nk);   // (counted with the parses' waiting skins once the graph is whole)
            static double M(long a, long b) => (b - a) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            Phases = $"types {M(t0, t1):F0} ms, strings + tokens {M(t1, t2):F0}, the sharing's arrays {M(t2, t3):F0}, objects made {M(t3, t4):F0}, filled {M(t4, t5):F0}, skin entries {M(t5, t6):F0} ({_ent.Count / 3:N0}), animations {M(t6, t7):F0} ({_anims.Count / 2:N0}); {r.Reads} reads of the bake, its {_e.Hashes.Length:N0} chunks checked in {M(0, r.CheckTicks):F0} ms (in the phases)";
            return root;
        }

        TypePlan Plan(In r, Assembly spine)
        {
            var name = r.S(); byte shape = r.U8();
            var p = new TypePlan { Shape = shape, T = TypeNames.Resolve(name, spine) ?? throw new InvalidOperationException("type " + name + " is not in this spine-unity / runtime") };
            // (the shapes the recording makes, each only of the types it makes them for: whatever the bytes say, an object is made only as one of these)
            var t = p.T; bool gen = t.IsGenericType && !t.IsGenericTypeDefinition;
            bool fits = shape switch
            {
                SPrim or SIds => t.IsArray && t.GetArrayRank() == 1,
                SRefArr => t.IsArray && t.GetArrayRank() == 1 && !t.GetElementType().IsValueType && !t.GetElementType().IsPointer,
                SDict => gen && t.GetGenericTypeDefinition() == typeof(Dictionary<,>),
                SList => gen && t.GetGenericTypeDefinition() == typeof(List<>),
                SAnim => t.FullName == "Spine.Animation",
                SObj => t.IsClass && !t.IsAbstract && !t.IsArray && t != typeof(string) && t.Namespace != null && t.Namespace.StartsWith("Spine", StringComparison.Ordinal) && !typeof(UnityEngine.Object).IsAssignableFrom(t),
                _ => false,
            };
            if (!fits) throw new InvalidDataException($"type {name} as shape {shape} is not one the recording makes");
            if (shape is SPrim or SIds)
            {
                p.ContentKind = r.U8();
                if (ContentType(p.ContentKind) != t.GetElementType() || (shape == SIds && p.ContentKind != CI32)) throw new InvalidDataException($"type {name}: content kind {p.ContentKind}");
                return p;
            }
            if (shape == SRefArr) { p.Elem = t.GetElementType(); return p; }
            int nf = r.Count(r.V(), 3, "a field count"); p.Fields = new FieldInfo[nf]; p.Kinds = new byte[nf]; p.Offsets = new int[nf]; p.RefTypes = new Type[nf]; p.LastOk = new Type[nf];
            if (nf > 0 && shape != SObj) throw new InvalidDataException($"type {name}: fields on shape {shape}");
            for (int k = 0; k < nf; k++)
            {
                var decl = r.S(); var fname = r.S(); p.Kinds[k] = r.U8();
                Type dt = p.T; while (dt != null && TypeNames.Of(dt) != decl) dt = dt.BaseType;
                p.Fields[k] = dt?.GetField(fname, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) ?? throw new InvalidOperationException($"{decl}.{fname} is not a field of this build");
                if (p.Kinds[k] != KindOf(p.Fields[k])) throw new InvalidDataException($"{decl}.{fname}: recorded as kind {p.Kinds[k]}, the field is kind {KindOf(p.Fields[k])}");
                if (p.Kinds[k] == KRef) p.RefTypes[k] = p.Fields[k].FieldType;
                p.Offsets[k] = Offsets.Of(p.Fields[k], p.Kinds[k], p.T);
            }
            if (shape == SAnim) p.Ctor = p.T.GetConstructors(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(c => c.GetParameters().Length == 3) ?? throw new MissingMethodException(p.T.Name, ".ctor(name, timelines, duration)");
            return p;
        }

        void Interns(In r)
        {
            int n = r.Count(r.V(), 1, "a sharing call count");
            if (_from != null)
            {   // a read-once copy hands nothing to the sharing (as the row's copy): the first graph's answers per content (one array each: a first
                // graph that could not answer so was refused), the contents read past
                int seen = 0;
                for (int i = 0; i < n; i++)
                {
                    int c = r.V();
                    if (c == seen) { byte kind = r.U8(); int len = r.V(); r.Skip(r.Count(len, kind is CF32 or CI32 ? 4 : kind is CI16 or CU16 ? 2 : 1, "an array's length") * (kind is CF32 or CI32 ? 4 : kind is CI16 or CU16 ? 2 : 1)); seen++; }
                    else if (c > seen) throw new InvalidDataException("a sharing call names a content not yet written");
                    _interns.Add(_from.Memo[c]);
                }
                return;
            }
            bool share = SpineReadShare.ActiveFor(_assetName);
            var memo = new Table();   // content -> the array the sharing answered for it (the same content: the same kept array)
            // per content: -2 = handed back unkept (a busy or stopped table, as in a parse), -1 = kept (no slot known), else the table slot it was
            // kept at + its generation << 24 (a later call marks it shared without hashing it again)
            var kept = new IntTable();
            for (int i = 0; i < n; i++)
            {
                int c = r.V();
                object a; bool k = false; int sl = -1;
                if (c > memo.Count) throw new InvalidDataException("a sharing call names a content not yet written");
                if (c == memo.Count)
                {   // a new content: kind, length, bytes
                    byte kind = r.U8(); int len = r.Count(r.V(), kind is CF32 or CI32 ? 4 : kind is CI16 or CU16 ? 2 : 1, "an array's length");
                    byte* sp = share && !_probe && !Brk("nospan") && kind is CF32 or CI32 && len > 0 ? r.Peek(len * 4) : null;
                    if (sp != null)
                    {   // straight from the read buffer: the table's kept array when it has this content (no array made), else a new kept one
                        a = SpineReadShare.InternBakedSpan((int*)sp, len, kind == CF32, out k, out int slot, out int gen);
                        sl = slot >= 0 && slot < (1 << 24) && gen < 128 ? slot | (gen << 24) : -1;
                        if (a == null) { a = kind == CF32 ? new float[len] : new int[len]; fixed (byte* d = &MemoryMarshal.GetArrayDataReference((Array)a)) Buffer.MemoryCopy(sp, d, len * 4L, len * 4L); }
#if !SHEPHERD_EBOOT
                        if (SpanCheck)
                        {   // Mac test: the table answers a fresh array of this content with the very array the span path took
                            Array f = kind == CF32 ? new float[len] : new int[len]; fixed (byte* d = &MemoryMarshal.GetArrayDataReference(f)) Buffer.MemoryCopy(sp, d, len * 4L, len * 4L);
                            _spanChecked++; if (!ReferenceEquals(SpineReadShare.Lookup(f, out var fk), a) || fk != k) _spanBad++;
                        }
#endif
                    }
                    else
                    {
                        a = NewPrim(kind, len, r);
                        if (share) a = _probe ? SpineReadShare.Lookup(a, out k) : SpineReadShare.InternBaked(a, out k);
                    }
                    memo.Add(a); kept.Add(k ? sl : -2);
                }
                else
                {   // a later call of a content: the recorded graph names the FIRST call's array at every place the parse put this content (the
                    // table answered one kept array to all of them), so the table must answer that array again -- it marks it shared, as InternOne
                    // does. A table that cannot (busy on another thread, stopped, or the sharing off: a parse would then hold an array of its own at
                    // this place) means this graph would not be the parse's: refused, the asker parses (never seen on the device: kit 14 / 14.1
                    // logs have no 'kept unshared' line)
                    a = memo[c];
                    if (!share || kept[c] == -2) a = null;
                    else if (_probe) a = SpineReadShare.Lookup(a, out _);
                    else { int sv = kept[c]; a = SpineReadShare.InternBakedAgain(a, sv >= 0 ? sv & 0xFFFFFF : -1, sv >= 0 ? sv >> 24 : -1); }
                    if (!ReferenceEquals(a, memo[c]))
                    {
#if !SHEPHERD_EBOOT
                        if (Brk("memo")) a = ((Array)memo[c]).Clone(); else   // (negative control: the build goes on with one array where a parse holds several)
#endif
                        throw new NotTheParse($"sharing call {i:N0} (a content of {((Array)memo[c]).Length:N0} values): the table could not answer the kept array again ({(!share ? "the sharing is off for this asset" : kept[c] == -2 ? "its first call was handed back unkept" : "busy on another thread, or stopped")}), so a parse would hold an array of its own there");
                    }
                }
                if (i == 0 && Brk("share")) a = ((Array)a).Clone();   // (negative control: one shared array made its own)
                _interns.Add(a);
            }
            if (Collected != null) Collected.Memo = memo;
        }
        static object NewPrim(byte kind, int len, In r)
        {
            int each = kind is CF32 or CI32 ? 4 : kind is CI16 or CU16 ? 2 : 1;
            r.Count(len, each, "an array's length");
            Array a = kind switch { CF32 => new float[len], CI32 => new int[len], CI16 => new short[len], CU16 => new ushort[len], CU8 => new byte[len], CBool => new bool[len], _ => throw new InvalidDataException("content kind " + kind) };
            int bytes = len * each;
            if (bytes > 0) fixed (byte* d = &MemoryMarshal.GetArrayDataReference(a)) r.Bytes(d, bytes);
            return a;
        }

        object Alloc(In r)
        {
            int code = r.V(), ti = code >> 1; bool share = (code & 1) != 0; var p = _types[ti];
            if (share && _from != null)
            {   // a read-once copy: the first graph's object (its allocation record read past)
                var o = _from.Shared[_fromAt++]; SharedCount++;
                if (o == null || o.GetType() != p.T) throw new InvalidOperationException("the first graph's shareable object " + (_fromAt - 1) + " is not a " + p.T.Name);
                switch (p.Shape)
                {
                    case SPrim: { int each = p.ContentKind is CF32 or CI32 ? 4 : p.ContentKind is CI16 or CU16 ? 2 : 1; r.Skip(r.Count(r.V(), each, "an array's length") * each); break; }
                    case SRefArr: r.V(); break;
                    case SObj: break;
                    default: throw new InvalidDataException("a shareable " + p.T.Name + " of shape " + p.Shape);
                }
                _plans.Add(p.SkipTwin); return o;
            }
            _plans.Add(p);
            var made = AllocNew(r, p);
            if (share && Collected != null) Collected.Shared.Add(made);
            return made;
        }
        object AllocNew(In r, TypePlan p)
        {
            switch (p.Shape)
            {
                case SObj: case SAnim: return RuntimeHelpers.GetUninitializedObject(p.T);
                case SPrim: { int len = r.V(); return NewPrim(p.ContentKind, len, r); }
                case SIds: { int len = r.V(), cnt = r.V(); var a = (int[])NewPrim(p.ContentKind, len, r); for (int k = 0; k < cnt && k < a.Length; k++) a[k] = Shift(a[k]); return a; }   // (a waiting skin's recorded vertex ids)
                case SRefArr: return Array.CreateInstance(p.Elem, r.Count(r.V(), 1, "an array's length"));   // (each element: at least one byte of its payload)
                case SDict: { var cmp = Comparer(r.U8(), p.T); return cmp == null ? Activator.CreateInstance(p.T) : Activator.CreateInstance(p.T, cmp); }
                case SList: { int cap = r.V(); if (cap < 0 || cap > Math.Max(r.Left, 1 << 16)) throw new InvalidDataException("a list's capacity of " + cap); return Activator.CreateInstance(p.T, cap); }
                default: throw new InvalidDataException("shape " + p.Shape);
            }
        }
        object Comparer(byte code, Type dictType) => code switch
        {
            0 => null,
            1 => StringComparer.OrdinalIgnoreCase,
            2 => (dictType.GetGenericArguments()[0].DeclaringType ?? throw new InvalidDataException("comparer")).GetNestedType("SkinKeyComparer", BindingFlags.NonPublic | BindingFlags.Public)?.GetField("Instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null)
                 ?? throw new InvalidOperationException("Skin.SkinKeyComparer.Instance not found"),
            3 => StringComparer.Ordinal,
            _ => throw new InvalidDataException("comparer " + code),
        };

        object Ref(int v)
        {
            if (v == 0) return null;
            v--; int i = v >> 3;
            switch (v & 7)
            {
                case TObj: return _objs[i];
                case TStr: return _strs[i];
                case TIntern: return _interns[i];
                case TRegion: { var rg = _regions[i >> 20]; int k = i & 0xFFFFF; if (Brk("region") && !_broke) { _broke = true; k = (k + 1) % rg.Count; } return rg[k]; }
                case TPage: return _pages[i >> 20][i & 0xFFFFF];
                case TLoader: return _loader;
                case TToken: return _tokens[i];   // (Table indexer)
                case TStatic: return _statics[i];
                default: throw new InvalidDataException("reference tag " + (v & 7));   // (unreachable: 3 bits)
            }
        }
        int Shift(int id) => (int)(((((uint)id >> 11) + (uint)_shift + (Brk("id") ? 1u : 0u)) & 0xFFFF) << 11);   // VertexAttachment: id = (nextID++ & 0xFFFF) << 11
        bool _broke; int _f32s;
#if !SHEPHERD_EBOOT
        int _spanChecked, _spanBad;
        static readonly bool SpanCheck = Env("SHEPHERD_K142_SPINEBAKE_TEST_SPAN") == "1";
#endif

        void Fill(In r, object o, TypePlan p)
        {
            if (p.Skip) { SkipPayload(r, o, p); return; }
            switch (p.Shape)
            {
                case SPrim: case SIds: return;
                case SRefArr: { var a = (object[])(Array)o; for (int k = 0; k < a.Length; k++) a[k] = Ref(r.V()); return; }
                case SList: { var l = (IList)o; int n = r.V(); for (int k = 0; k < n; k++) l.Add(Ref(r.V())); return; }
                case SDict:
                {   // entries: only a skin's (filled through its SetAttachment once the skin is whole) -- recorded with the dictionary, kept for the skin
                    int n = r.V(); if (n == 0) return;
                    var owner = Ref(r.V()); int start = _ent.Count;
                    for (int k = 0; k < n; k++) { _ent.Add(r.V()); _ent.Add(Ref(r.V())); _ent.Add(Ref(r.V())); }
                    _skins.Add(owner); _skins.Add(start); _skins.Add(n * 3); return;
                }
                case SAnim:
                {   // name, timelines, duration: its own constructor runs once every timeline exists (it builds the timeline id set)
                    var name = Ref(r.V()); var tl = Ref(r.V()); float d = BitConverter.Int32BitsToSingle(r.I32());
                    _anims.Add(o); _anims.Add(new object[] { name, tl, d, p.Ctor }); return;
                }
            }
            var f = p.Fields; var kinds = p.Kinds; var offs = p.Offsets;
            for (int k = 0; k < f.Length; k++)
            {
                ref byte at = ref Offsets.At(o, offs[k]);
                switch (kinds[k])
                {
                    case 0: break;   // (a field the build leaves as the object's default: none today)
                    case KBool: case KU8: case KI8: at = r.U8(); break;
                    case KI16: case KU16: Unsafe.As<byte, short>(ref at) = (short)r.Z(); break;
                    case KI32: case KU32: Unsafe.As<byte, int>(ref at) = r.Z(); break;
                    case KVaId: Unsafe.As<byte, int>(ref at) = Shift(r.Z()); break;
                    case KI64: case KU64: Unsafe.As<byte, long>(ref at) = r.Z64(); break;
                    case KF32: { int bits = r.I32(); if (bits != 0 && ((!_broke && Brk("f32") && ++_f32s == 1000 && (_broke = true)) || (Brk("f32all") && ++_f32s % 50 == 0))) bits ^= 1 << 20; Unsafe.As<byte, int>(ref at) = bits; break; }   // (f32all: every 50th float of every built skeleton, for the route's negative control)
                    case KF64: Unsafe.As<byte, long>(ref at) = r.I64(); break;
                    case KRef:
                    {
                        var v = Ref(r.V());
                        if (v != null)
                        {
                            var vt = v.GetType();
                            if (!ReferenceEquals(vt, p.LastOk[k])) { if (!p.RefTypes[k].IsAssignableFrom(vt)) throw new InvalidDataException($"{p.T.Name}.{f[k].Name}: a {vt.Name} for a {p.RefTypes[k].Name} field"); p.LastOk[k] = vt; }
                        }
                        Unsafe.As<byte, object>(ref at) = v; break;
                    }
                    default: throw new InvalidDataException("field kind " + kinds[k]);
                }
            }
        }

        /// <summary>A shared object's payload read past (a read-once copy takes it from the first graph whole).</summary>
        static void SkipPayload(In r, object o, TypePlan p)
        {
            if (p.Shape is SPrim or SIds) return;
            if (p.Shape == SRefArr) { int n = ((Array)o).Length; for (int k = 0; k < n; k++) r.V(); return; }
            if (p.Shape != SObj) throw new InvalidDataException("a shared object of shape " + p.Shape);
            foreach (var k in p.Kinds)
                switch (k)
                {
                    case 0: break;
                    case KBool: case KU8: case KI8: r.U8(); break;
                    case KI16: case KU16: case KI32: case KU32: case KVaId: case KRef: r.V(); break;
                    case KI64: case KU64: r.Z64(); break;
                    case KF32: r.Skip(4); break;
                    case KF64: r.Skip(8); break;
                    default: throw new InvalidDataException("field kind " + k);
                }
        }

        void SkinEntries(object skin, int start, int count)
        {
            var lazyF = FI(skin.GetType(), "<Shepherd>lazy"); var lazy = lazyF?.GetValue(skin);
            lazyF?.SetValue(skin, null);   // (SetAttachment reads the dictionary through the lazy-skin check)
            var set = SetAttachmentOf(skin.GetType()); var args = new object[3];
            int end = start + count; if (Brk("entry") && !_broke && count >= 6) { _broke = true; end -= 3; }   // (negative control: the last entry of the first skin left out)
            for (int k = start; k < end; k += 3) { args[0] = _ent[k]; args[1] = _ent[k + 1]; args[2] = _ent[k + 2]; set.Invoke(skin, args); }
            lazyF?.SetValue(skin, lazy);
        }
    }
    static MethodInfo _setAttachment;
    static MethodInfo SetAttachmentOf(Type skin)
    {
        var m = _setAttachment;
        if (m != null && m.DeclaringType == skin) return m;
        foreach (var x in skin.GetMethods(BindingFlags.Instance | BindingFlags.Public))
            if (x.Name == "SetAttachment" && x.GetParameters() is { Length: 3 } p && p[0].ParameterType == typeof(int) && p[1].ParameterType == typeof(string)) m = x;
        return _setAttachment = m ?? throw new MissingMethodException(skin.Name, "SetAttachment(int, string, Attachment)");
    }

    /// <summary>Field offsets from the start of an object's data, the runtime's own: Mono's RuntimeFieldInfo.GetFieldOffset (the Vita); on a runtime
    /// without it (the Mac's CoreCLR) found by writing the field through reflection into a fresh object and finding the bytes that changed.
    /// Every field is checked once both ways (written by offset and read through reflection, and the other way) before any build uses it.</summary>
    static class Offsets
    {
        sealed class Raw { public byte B; }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static ref byte At(object o, int off) => ref Unsafe.Add(ref Unsafe.As<Raw>(o).B, off);
        static readonly MethodInfo Mono = typeof(FieldInfo).Assembly.GetType("System.Reflection.RuntimeFieldInfo")?.GetMethod("GetFieldOffset", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null);
        static readonly Dictionary<FieldInfo, object> _known = new();   // (a boxed offset: no value-type generic in the engine's image)
        public static string Source => Mono != null ? "the runtime's field offsets (Mono)" : "field offsets found by a probe write (no Mono offsets in this runtime)";
        public static int Of(FieldInfo f, byte kind, Type host)
        {
            lock (_known) if (_known.TryGetValue(f, out var k0)) return (int)k0;
            int off = Mono != null && Mono.Invoke(f, null) is int m && m >= 0 ? m : Probe(f, kind, host);
            Check(f, kind, off, host);
            lock (_known) _known[f] = off;
            return off;
        }
        static object Sample(byte kind, Type ft) => kind switch
        {
            KBool => true, KU8 => ft.IsEnum ? Enum.ToObject(ft, 0x5A) : (object)(byte)0x5A, KI8 => ft.IsEnum ? Enum.ToObject(ft, 0x5A) : (sbyte)0x5A,
            KI16 => ft.IsEnum ? Enum.ToObject(ft, 0x5A5A) : (short)0x5A5A, KU16 => ft == typeof(char) ? (object)(char)0x5A5A : ft.IsEnum ? Enum.ToObject(ft, 0x5A5A) : (ushort)0x5A5A,
            KI32 or KVaId => ft.IsEnum ? Enum.ToObject(ft, 0x5A5A5A5A) : 0x5A5A5A5A, KU32 => ft.IsEnum ? Enum.ToObject(ft, 0x5A5A5A5A) : 0x5A5A5A5Au,
            KI64 => ft.IsEnum ? Enum.ToObject(ft, 0x5A5A5A5A5A5A5A5AL) : 0x5A5A5A5A5A5A5A5AL, KU64 => ft.IsEnum ? Enum.ToObject(ft, 0x5A5A5A5A5A5A5A5AL) : 0x5A5A5A5A5A5A5A5AUL,
            KF32 => BitConverter.Int32BitsToSingle(0x3F8CCCCD), KF64 => BitConverter.Int64BitsToDouble(0x3FF199999999999AL),
            _ => null,
        };
        static int Size(byte kind) => kind switch { KBool or KU8 or KI8 => 1, KI16 or KU16 => 2, KI32 or KU32 or KVaId or KF32 => 4, KI64 or KU64 or KF64 => 8, _ => IntPtr.Size };
        static int Probe(FieldInfo f, byte kind, Type host)
        {
            var o = RuntimeHelpers.GetUninitializedObject(host);
            object v = kind == KRef ? Exemplar(f.FieldType) : Sample(kind, f.FieldType);
            f.SetValue(o, v);
            int bound = 16; for (var t = o.GetType(); t != null; t = t.BaseType) bound += 16 * t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).Length;
            int sz = Size(kind);
            for (int i = 0; i < bound; i++)
                if (At(o, i) != 0) { int off = i & ~(sz - 1); GC.KeepAlive(v); return off; }   // the fresh object is all zero but for this field
            throw new InvalidOperationException($"no offset found for {f.DeclaringType.Name}.{f.Name}");
        }
        /// <summary>An object that fits a reference field (for the probe): an array, a string, a fresh instance of the type or of a concrete type
        /// of the same assembly derived from it.</summary>
        static readonly Dictionary<Type, Type> _concrete = new();
        static object Exemplar(Type t)
        {
            if (t == typeof(string)) return "x";
            if (t.IsArray) return Array.CreateInstance(t.GetElementType(), 0);
            if (t == typeof(object)) return new object();
            Type c;
            lock (_concrete)
                if (!_concrete.TryGetValue(t, out c))
                    _concrete[t] = c = !t.IsAbstract && !t.IsInterface ? t : t.Assembly.GetTypes().FirstOrDefault(x => !x.IsAbstract && !x.IsInterface && t.IsAssignableFrom(x) && !x.ContainsGenericParameters)
                        ?? throw new InvalidOperationException("no concrete type for " + t.Name);
            return RuntimeHelpers.GetUninitializedObject(c);
        }
        static void Check(FieldInfo f, byte kind, int off, Type host)
        {
            var t = host;
            var o = RuntimeHelpers.GetUninitializedObject(host);
            if (kind == KRef)
            {
                var v = Exemplar(f.FieldType);
                Unsafe.As<byte, object>(ref At(o, off)) = v;
                if (!ReferenceEquals(f.GetValue(o), v)) throw new InvalidOperationException($"offset check failed: {t.Name}.{f.Name} written at {off} reads back otherwise");
                f.SetValue(o, null);
                if (Unsafe.As<byte, object>(ref At(o, off)) != null) throw new InvalidOperationException($"offset check failed: {t.Name}.{f.Name} cleared through reflection, not at {off}");
                return;
            }
            var s = Sample(kind, f.FieldType);
            f.SetValue(o, s);
            int sz = Size(kind); long bits = 0;
            for (int i = 0; i < sz; i++) bits |= (long)At(o, off + i) << (8 * i);
            long want = kind switch { KBool => 1, KU8 or KI8 => 0x5A, KI16 or KU16 => 0x5A5A, KI32 or KU32 or KVaId => 0x5A5A5A5A, KF32 => 0x3F8CCCCD, KF64 => 0x3FF199999999999AL, _ => 0x5A5A5A5A5A5A5A5AL };
            if (bits != want) throw new InvalidOperationException($"offset check failed: {t.Name}.{f.Name} at {off} holds {bits:x} after a reflection write, want {want:x}");
        }
    }

    /// <summary>Type names that do not depend on a runtime's assembly versions: a generic instance as its definition and arguments, an array as its
    /// element and rank-1 brackets; resolved in spine-unity first, then the core library, then every loaded assembly.</summary>
    static class TypeNames
    {
        public static string Of(Type t)
        {
            if (t.IsArray) return Of(t.GetElementType()) + "[]";
            if (t.IsGenericType && !t.IsGenericTypeDefinition) return t.GetGenericTypeDefinition().FullName + Open + string.Join(Sep, t.GetGenericArguments().Select(Of)) + Close;   // (control characters: a type name may hold '<', '[', ',')
            return t.FullName;
        }
        const string Open = "\u0001", Sep = "\u0002", Close = "\u0003";
        public static Type Resolve(string n, Assembly spine)
        {
            if (n.EndsWith("[]", StringComparison.Ordinal)) return Resolve(n[..^2], spine)?.MakeArrayType();
            int lt = n.IndexOf(Open[0]);
            if (lt > 0)
            {
                var def = Plain(n[..lt], spine); if (def == null) return null;
                var args = new List<Type>(); int depth = 0, start = lt + 1;
                for (int i = lt + 1; i < n.Length - 1; i++)
                {
                    char c = n[i];
                    if (c == Open[0]) depth++; else if (c == Close[0]) depth--;
                    else if (c == Sep[0] && depth == 0) { args.Add(Resolve(n[start..i], spine)); start = i + 1; }
                }
                args.Add(Resolve(n[start..^1], spine));
                return args.Any(a => a == null) ? null : def.MakeGenericType(args.ToArray());
            }
            return Plain(n, spine);
        }
        static Type Plain(string n, Assembly spine) => spine.GetType(n) ?? typeof(object).Assembly.GetType(n) ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(n)).FirstOrDefault(x => x != null);
    }

    sealed class IdCounter
    {
        readonly FieldInfo _next; readonly object _lock;
        IdCounter(Type va)
        {
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            _next = va.GetField("nextID", S) ?? throw new MissingFieldException(va.Name, "nextID");
            _lock = (va.GetField("nextIdLock", S) ?? throw new MissingFieldException(va.Name, "nextIdLock")).GetValue(null) ?? throw new InvalidOperationException("nextIdLock is null");
        }
        static IdCounter _one;
        public static IdCounter Of(Assembly spine) => _one ??= new IdCounter(spine.GetType("Spine.VertexAttachment", true));
        public int Reserve(int n) { lock (_lock) { int b = (int)_next.GetValue(null); _next.SetValue(null, unchecked(b + n)); return b; } }
        public bool GiveBack(int b, int n) { lock (_lock) { if ((int)_next.GetValue(null) != unchecked(b + n)) return false; _next.SetValue(null, b); return true; } }
        public int Read() { lock (_lock) return (int)_next.GetValue(null); }
    }

    static readonly Dictionary<Type, Dictionary<string, FieldInfo>> _fieldsOf = new();   // (type -> field name -> field, base types searched)
    static FieldInfo FI(Type t0, string name)
    {
        lock (_fieldsOf)
        {
            if (!_fieldsOf.TryGetValue(t0, out var byName)) _fieldsOf[t0] = byName = new Dictionary<string, FieldInfo>();
            if (byName.TryGetValue(name, out var fi)) return fi;
            for (var t = t0; t != null && fi == null; t = t.BaseType) fi = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            return byName[name] = fi;
        }
    }
    static object Field(object o, string name) => o == null ? null : FI(o.GetType(), name)?.GetValue(o);

#if !SHEPHERD_EBOOT
    /// <summary>Mac-only negative controls (SHEPHERD_K142_SPINEBAKE_TEST_BREAK=f32 | f32all | id | share | entry | region | token): one wrong value of that
    /// kind in the built graph -- the check mode and the route's records must see it. =nospan: the sharing's arrays made first and handed in
    /// (InternBaked) instead of taken from the read buffer (an A/B of the two paths; SHEPHERD_K142_SPINEBAKE_TEST_SPAN=1 checks every span answer).
    /// =byte: the first card read of one chunk (the middle chunk of the first entry of 8 chunks or more) returns one wrong byte (the reader reads
    /// it again and goes on); =bytebad: every read of that chunk of every such entry does (the entry is refused: the live parse); =failfirst: the
    /// first asset of a shared skeleton file fails its build (the mixed path: it parses, the second copies that parse); =memo: a read-once copy
    /// takes one array per content even where the first graph had several (the check mode's shared comparison must see it, with
    /// SHEPHERD_SPINE_READSHARE_TEST_BUSY).</summary>
    static bool Brk(string kind) => TestBreak == kind;
    static bool _flipped;
    static bool TestFlip(int chunk, int chunks, bool again)
    {
        if (chunks < 8 || chunk != chunks / 2) return false;
        if (TestBreak == "bytebad") return true;
        if (TestBreak != "byte" || again || _flipped) return false;
        return _flipped = true;
    }
#else
    static bool Brk(string kind) => false;
#endif

    /// <summary>XXH32 (seed 0) over n bytes at p, 32-bit words read through the pointer (p 4-aligned): the same values as
    /// Shepherd.Assets.VitaPack2Format.Xxh32, without a span slice per word.</summary>
    static unsafe uint Xxh32(byte* p, int n)
    {
        const uint P1 = 2654435761u, P2 = 2246822519u, P3 = 3266489917u, P4 = 668265263u, P5 = 374761393u;
        int i = 0; uint h;
        if (n >= 16)
        {
            uint v1 = unchecked(P1 + P2), v2 = P2, v3 = 0, v4 = unchecked(0u - P1); int lim = n - 16;
            do
            {
                v1 = Rotl(v1 + *(uint*)(p + i) * P2, 13) * P1;
                v2 = Rotl(v2 + *(uint*)(p + i + 4) * P2, 13) * P1;
                v3 = Rotl(v3 + *(uint*)(p + i + 8) * P2, 13) * P1;
                v4 = Rotl(v4 + *(uint*)(p + i + 12) * P2, 13) * P1;
                i += 16;
            } while (i <= lim);
            h = Rotl(v1, 1) + Rotl(v2, 7) + Rotl(v3, 12) + Rotl(v4, 18);
        }
        else h = P5;
        h += (uint)n;
        while (i + 4 <= n) { h = Rotl(h + *(uint*)(p + i) * P3, 17) * P4; i += 4; }
        while (i < n) { h = Rotl(h + p[i] * P5, 11) * P1; i++; }
        h ^= h >> 15; h *= P2; h ^= h >> 13; h *= P3; h ^= h >> 16;
        return h;
    }
    static uint Rotl(uint x, int r) => (x << r) | (x >> (32 - r));

    /// <summary>A field's kind (how its value is written), from the field itself: the recording writes it, the build checks the recorded kind is it.</summary>
    static byte KindOf(FieldInfo f)
    {
        var t = f.FieldType; if (t.IsEnum) t = Enum.GetUnderlyingType(t);
        if (f.Name == "id" && f.DeclaringType?.Name == "VertexAttachment" && t == typeof(int)) return KVaId;
        if (!t.IsValueType) return KRef;
        return System.Type.GetTypeCode(t) switch
        {
            TypeCode.Boolean => KBool, TypeCode.Byte => KU8, TypeCode.SByte => KI8, TypeCode.Int16 => KI16, TypeCode.UInt16 or TypeCode.Char => KU16, TypeCode.Int32 => KI32, TypeCode.UInt32 => KU32,
            TypeCode.Int64 => KI64, TypeCode.UInt64 => KU64, TypeCode.Single => KF32, TypeCode.Double => KF64,
            _ => throw new InvalidOperationException($"{f.DeclaringType.Name}.{f.Name}: a {f.FieldType.Name} field (a struct) is not recorded"),
        };
    }
    static Type ContentType(byte kind) => kind switch { CF32 => typeof(float), CI32 => typeof(int), CI16 => typeof(short), CU16 => typeof(ushort), CU8 => typeof(byte), CBool => typeof(bool), _ => null };

    public static void Summary()
    {
#if !SHEPHERD_EBOOT
        Recorder.Summary(); Checker.Summary();
#endif
        if (!On || (_loads == 0 && _refusals == 0 && _deferred == 0)) return;
        Log.Info($"[spinebake] totals: {_loads} skeleton(s) built from the bake in {_loadMs:F0} ms ({_loadObjects:N0} objects), {_refusals} parsed instead (see their lines){(_deferred > 0 ? $", {_deferred} left to read once's copy of a parse" : "")}{(_rereads > 0 ? $"; {_rereads} chunk(s) read again after a bad check" : "")}{(_fileNote != null ? "; " + _fileNote : "")}; every entry checked in {ChunkBytes >> 10} KiB chunks before use; field writes by {Offsets.Source}");
    }

    // ================================================================== Mac only: the pack builder's recording and the check mode
#if !SHEPHERD_EBOOT
    /// <summary>The parse bracket (SpineReadShare's Begin / End): with SHEPHERD_K142_SPINEBAKE_OUT the arrays the sharing sees during a big parse
    /// are recorded, and the finished graph is written as an entry at its End; in check mode the entry for this asker is built as a probe and
    /// compared with the live graph.</summary>
    [ThreadStatic] static Recorder.Parse _open;
    internal static void Begin(object asset)
    {
        _open = null;
        if (!(Recording || CheckMode) || asset is not UnityEngine.Object) return;
        var json = Field(asset, "skeletonJSON") as UnityEngine.TextAsset; if (json == null || BytesLen(json) < MinBytes) return;
        _open = new Recorder.Parse { Asset = asset, Json = json, V0 = IdCounter.Of(asset.GetType().Assembly).Read(), T0 = System.Diagnostics.Stopwatch.GetTimestamp(), Busy0 = SpineReadShare.BusyKept };
    }
    /// <summary>SpineReadShare.InternOne: the array handed in (its content) and the one the sharing answered.</summary>
    internal static void Interned(object fresh, object result) { var p = _open; if (p != null && Recording) p.Calls.Add((fresh, result)); }
    internal static void End(object data)
    {
        var p = _open; _open = null;
        if (p == null || data == null) return;
        p.Ms = (System.Diagnostics.Stopwatch.GetTimestamp() - p.T0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        p.Ids = unchecked(IdCounter.Of(data.GetType().Assembly).Read() - p.V0);
        if (Recording) try { Recorder.Add(p, data); } catch (Exception e) { Log.Warn($"[spinebake] '{((UnityEngine.Object)p.Asset).name}': not recorded ({e.GetType().Name}: {e.Message})"); }
        if (CheckMode) try { Checker.Run(p, data); } catch (Exception e) { Log.Warn($"[spinebake] CHECK '{((UnityEngine.Object)p.Asset).name}': could not run ({e.GetType().Name}: {e.Message})"); }
    }
    /// <summary>SpineReadOnce.Reuse, after read once's copy (Mac only): in check mode the bake's build of this second asset is compared with the copy.</summary>
    internal static void CheckCopy(object asset, UnityEngine.TextAsset json, object copy, int b0)
    {
        if (CheckMode && copy != null) try { Checker.Copy(asset, json, copy, b0); } catch (Exception e) { Log.Warn($"[spinebake] CHECK '{((UnityEngine.Object)asset).name}': the read-once comparison could not run ({e.GetType().Name}: {e.Message})"); }
    }

    static class Recorder
    {
        public sealed class Parse { public object Asset; public UnityEngine.TextAsset Json; public int V0, Ids, Busy0; public long T0; public double Ms; public readonly List<(object fresh, object result)> Calls = new(); }
        sealed class Blob { public byte[] Bytes; public Entry E; public List<(string key, Entry e)> Keys = new(); public string Hash; }
        static readonly List<Blob> _blobs = new();
        static int _refused;

        public static void Add(Parse p, object data)
        {
            var asset = (UnityEngine.Object)p.Asset;
            var e = new Entry { ScaleBits = BitConverter.SingleToInt32Bits(Field(p.Asset, "scale") is float s ? s : float.NaN), Binary = p.Json.name.ToLower().Contains(".skel"), Length = BytesLen(p.Json),
                V0 = p.V0, Ids = p.Ids, ParseMs = p.Ms };
            if (Field(p.Asset, "skeletonDataModifiers") is IEnumerable mods) foreach (var m in mods) if (m is UnityEngine.Object mo ? mo : m != null) { Refuse(asset, "it has a modifier"); return; }
            // (a parse that met a busy or stopped sharing table kept arrays of its own the table never saw: its graph is not what a parse with the
            // table free gives, and that is what a build reproduces)
            if (SpineReadShare.BusyKept != p.Busy0 || SpineReadShare.Broken) { Refuse(asset, "the sharing table was busy on another thread or stopped during its parse"); return; }
            var aa = (Field(p.Asset, "atlasAssets") as Array)?.Cast<object>().Where(x => x is UnityEngine.Object o && o).ToArray() ?? Array.Empty<object>();
            var atlases = new object[aa.Length]; e.Atlases = new AtlasKey[aa.Length];
            for (int i = 0; i < aa.Length; i++)
            {
                atlases[i] = aa[i].GetType().GetMethod("GetAtlas", Type.EmptyTypes)?.Invoke(aa[i], null);
                var tx = Field(aa[i], "atlasFile") as UnityEngine.TextAsset;
                if (atlases[i] == null || tx == null || Key(tx) == null) { Refuse(asset, $"atlas {i} has no atlas text record"); return; }
                e.Atlases[i] = new AtlasKey { Key = Key(tx), Pages = ((IList)Field(atlases[i], "pages")).Count, Regions = ((IList)Field(atlases[i], "regions")).Count };
            }
            var key = Key(p.Json); if (key == null) { Refuse(asset, "its skeleton file has no record"); return; }
            if (Objects.Get(p.Json)?.Get("__bytes") is not Assets.PackAssets.PackBytes) { Refuse(asset, "its skeleton file is not a pack record"); return; }
            var w = new Writer(p, data, atlases);
            byte[] bytes; try { bytes = w.Write(); } catch (Exception ex) { Refuse(asset, ex.Message); return; }
            e.Interns = p.Calls.Count; e.Objects = w.ObjectCount; e.Bytes = bytes.Length;
            // two assets of one skeleton file (a bundle's and a Resources copy) record the same bytes: one blob, both records
            var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes));
            var b = _blobs.FirstOrDefault(x => x.Hash == hash && x.E.ScaleBits == e.ScaleBits && x.E.Ids == e.Ids && x.E.Length == e.Length && x.E.Binary == e.Binary && SameAtlasKeys(x.E, e));
            if (b == null) _blobs.Add(b = new Blob { Bytes = bytes, E = e, Hash = hash });
            b.Keys.Add((key, e)); _recorded++;   // (ids are recorded relative to the parse's own start: one blob serves both)
            Log.Info($"[spinebake] RECORDED f{Time.FrameCount} '{asset.name}' ({key}): parse {p.Ms:F0} ms, {w.ObjectCount:N0} objects ({w.Census()}), {p.Calls.Count:N0} arrays through the sharing ({w.Contents:N0} distinct contents, {w.ContentBytes / 1048576.0:F2} MiB), {w.StringCount:N0} strings, {w.TokenCount:N0} waiting skins, {(w.NoShare == null ? $"{w.Shareable:N0} objects a read-once copy shares" : "no read-once sharing: " + w.NoShare)}; entry {bytes.Length / 1024.0:N0} KiB{(b.Keys.Count > 1 ? $" (the same bytes as {b.Keys[0].key}: one blob)" : "")}");
            Save();
        }
        static bool SameAtlasKeys(Entry a, Entry b) => a.Atlases.Length == b.Atlases.Length && a.Atlases.Zip(b.Atlases).All(x => x.First.Pages == x.Second.Pages && x.First.Regions == x.Second.Regions);
        static void Refuse(UnityEngine.Object a, string why) { _refused++; Log.Warn($"[spinebake] '{a.name}' not recorded: {why} (it is parsed on the Vita)"); }

        /// <summary>The file (format 3): magic, version, the index's length and XXH32, the index (the module id, the settings line, the pack's
        /// identity, per entry its place, inputs and chunk hashes, per record its key and atlases), then the entries.</summary>
        static unsafe void Save()
        {
            var spine = AppDomain.CurrentDomain.GetAssemblies().First(a => a.GetName().Name == "spine-unity");
            byte[] Index(long first)
            {
                var ms = new MemoryStream(); var w = new BinaryWriter(ms, Encoding.UTF8);
                w.Write(spine.ManifestModule.ModuleVersionId.ToByteArray()); w.Write(Config()); w.Write(PackIdentity());
                w.Write7BitEncodedInt(_blobs.Count);
                long at = first;
                foreach (var b in _blobs)
                {
                    w.Write(at); w.Write(b.Bytes.Length); w.Write(b.E.ScaleBits); w.Write(b.E.Binary); w.Write(b.E.Length); w.Write(b.E.Ids);
                    w.Write(b.E.Interns); w.Write(b.E.Objects); w.Write(b.E.ParseMs);
                    int nh = (b.Bytes.Length + ChunkBytes - 1) / ChunkBytes; w.Write(ChunkBytes); w.Write7BitEncodedInt(nh);
                    fixed (byte* p = b.Bytes) for (int k = 0; k < nh; k++) w.Write(Xxh32(p + (long)k * ChunkBytes, Math.Min(ChunkBytes, b.Bytes.Length - k * ChunkBytes)));
                    w.Write7BitEncodedInt(b.Keys.Count);
                    foreach (var (k, ke) in b.Keys) { w.Write(k); w.Write(ke.V0); w.Write7BitEncodedInt(ke.Atlases.Length); foreach (var a in ke.Atlases) { w.Write(a.Key); w.Write(a.Pages); w.Write(a.Regions); } }
                    at += b.Bytes.Length;
                }
                w.Flush(); return ms.ToArray();
            }
            var idx0 = Index(0); var idx = Index(16 + idx0.Length);   // (the offsets are fixed-size: the same length both times)
            if (idx.Length != idx0.Length) throw new InvalidOperationException("the index changed length");
            // (once: the pointer hash = the pack's XXH32, so the format's hash is the one the pack and its tools use)
            if (_blobs.Count > 0 && _blobs[0].Bytes.Length > 0) fixed (byte* p = _blobs[0].Bytes) { int m = Math.Min(ChunkBytes, _blobs[0].Bytes.Length); if (Xxh32(p, m) != Shepherd.Assets.VitaPack2Format.Xxh32(_blobs[0].Bytes.AsSpan(0, m))) throw new InvalidOperationException("Xxh32 differs from the pack's"); }
            uint ih; fixed (byte* p = idx) ih = Xxh32(p, idx.Length);
            var tmp = OutPath + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            using (var w = new BinaryWriter(fs, Encoding.UTF8))
            {
                w.Write(Magic); w.Write(Version); w.Write(idx.Length); w.Write(ih); w.Write(idx);
                foreach (var b in _blobs) w.Write(b.Bytes);
            }
            File.Move(tmp, OutPath, true);
        }
        public static void Summary()
        {
            if (!Recording || (_recorded == 0 && _refused == 0)) return;
            Log.Info($"[spinebake] RECORDING totals: {_recorded} parse(s) recorded into {_blobs.Count} entr{(_blobs.Count == 1 ? "y" : "ies")} ({_blobs.Sum(b => (long)b.Bytes.Length) / 1048576.0:F2} MiB) in {OutPath}; {_refused} refused");
        }
    }

    /// <summary>One parse's graph as an entry: types, strings, waiting-skin tokens, the sharing's arrays in order, every other object.</summary>
    sealed class Writer
    {
        readonly Recorder.Parse _p; readonly object _root; readonly object[] _atlases;
        readonly Dictionary<object, int> _obj = new(ReferenceEqualityComparer.Instance), _str = new(ReferenceEqualityComparer.Instance), _intern = new(ReferenceEqualityComparer.Instance),
            _region = new(ReferenceEqualityComparer.Instance), _page = new(ReferenceEqualityComparer.Instance), _token = new(ReferenceEqualityComparer.Instance);
        readonly List<object> _objs = new(); readonly List<string> _strs = new(); readonly List<(int off, int seq)> _tokens = new();
        readonly List<(Type t, byte shape, byte content, List<(FieldInfo f, byte k)> fields)> _types = new(); readonly Dictionary<string, int> _typeIx = new(StringComparer.Ordinal);
        readonly Dictionary<object, int> _shapeOf = new(ReferenceEqualityComparer.Instance);   // object -> type index
        readonly Dictionary<object, object> _dictOwner = new(ReferenceEqualityComparer.Instance);
        readonly Dictionary<object, int> _idsLists = new(ReferenceEqualityComparer.Instance);   // a waiting skin's recorded vertex ids: its list's item array -> the list's count
        // statics: a runtime's own object the graph points at (ExposedList<T>'s shared empty array), recorded by its declaring type and field
        readonly Dictionary<object, int> _static = new(ReferenceEqualityComparer.Instance); readonly List<(Type t, string f)> _statics = new();
        // read once's sharing (a second asset of the same blob takes these from the first's built graph, as the row's copy shares them):
        // arrays outside an own list's / event timeline's item slot, the number-only timelines, the waiting skins' string table
        readonly HashSet<object> _ownCtx = new(ReferenceEqualityComparer.Instance), _otherCtx = new(ReferenceEqualityComparer.Instance), _sharedLists = new(ReferenceEqualityComparer.Instance);
        public int Shareable; public string NoShare;
        object _loader;
        public int ObjectCount => _objs.Count; public int StringCount => _strs.Count; public int TokenCount => _tokens.Count; public int Contents; public long ContentBytes;
        public Writer(Recorder.Parse p, object root, object[] atlases)
        {
            _p = p; _root = root; _atlases = atlases;
            for (int i = 0; i < atlases.Length; i++)
            {
                var rg = (IList)Field(atlases[i], "regions"); for (int k = 0; k < rg.Count; k++) _region.TryAdd(rg[k], (i << 20) | k);
                var pg = (IList)Field(atlases[i], "pages"); for (int k = 0; k < pg.Count; k++) _page.TryAdd(pg[k], (i << 20) | k);
            }
            for (int i = 0; i < p.Calls.Count; i++) _intern.TryAdd(p.Calls[i].result, i);
        }
        int Rel(int id) => (int)(((((uint)id >> 11) - (uint)_p.V0) & 0xFFFF) << 11);
        public string Census() => string.Join(", ", _objs.GroupBy(o => o.GetType().Name).OrderByDescending(g => g.Count()).Take(8).Select(g => $"{g.Key} {g.Count():N0}"));

        // ---- discovery: every object reachable from the root, numbered in first-visit order (breadth first)
        readonly Queue<object> _q = new();
        int Type(Type t, byte shape, byte content = 0)
        {
            var key = t.AssemblyQualifiedName + "|" + shape;
            if (_typeIx.TryGetValue(key, out var i)) return i;
            List<(FieldInfo, byte)> fs = null;
            if (shape is SObj or SAnim)
            {
                fs = new();
                for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                    foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly).OrderBy(x => x.MetadataToken))
                    {
                        if (shape == SAnim) continue;
                        fs.Add((f, KindOf(f)));
                    }
            }
            _types.Add((t, shape, content, fs)); _typeIx[key] = _types.Count - 1; return _types.Count - 1;
        }
        static byte ContentOf(Type e) => e == typeof(float) ? CF32 : e == typeof(int) ? CI32 : e == typeof(short) ? CI16 : e == typeof(ushort) ? CU16 : e == typeof(byte) ? CU8 : e == typeof(bool) ? CBool : (byte)0;
        void Visit(object v, string via)
        {
            if (v == null || v is string || _obj.ContainsKey(v) || _intern.ContainsKey(v) || _region.ContainsKey(v) || _page.ContainsKey(v) || ReferenceEquals(v, _loader) || _token.ContainsKey(v) || _static.ContainsKey(v)) return;
            var t = v.GetType();
            if (StaticOf(v) is { } st) { _static[v] = _statics.Count; _statics.Add(st); return; }
            if (SpineLazySkins.TokenInfo(v, out _, out _)) return;
            if (t.IsArray)
            {
                var e = t.GetElementType(); byte ck = ContentOf(e);
                if (ck != 0) { Add(v, Type(t, _idsLists.ContainsKey(v) ? SIds : SPrim, ck)); return; }
                if (e.IsValueType) throw new InvalidOperationException($"{via}: an array of {e.Name} is not recorded");
                Add(v, Type(t, SRefArr)); return;
            }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Dictionary<,>)) { Add(v, Type(t, SDict)); return; }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>)) { Add(v, Type(t, SList)); return; }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(HashSet<>)) throw new InvalidOperationException($"{via}: a HashSet outside an Animation is not recorded");
            if (t.IsValueType || t.Namespace == null || !t.Namespace.StartsWith("Spine", StringComparison.Ordinal)) throw new InvalidOperationException($"{via}: a {t.FullName} is not recorded");
            if (typeof(UnityEngine.Object).IsAssignableFrom(t)) throw new InvalidOperationException($"{via}: a Unity object is not recorded");
            if (t.Name.Contains("AttachmentLoader") || t.Name.Contains("<Shepherd>SkipLoader") || t.Name.Contains("<Shepherd>ReplayLoader")) throw new InvalidOperationException($"{via}: an attachment loader other than the parse's own ({t.Name})");
            Add(v, Type(t, t.FullName == "Spine.Animation" ? SAnim : SObj));
        }
        void Add(object v, int type) { _obj[v] = _objs.Count; _objs.Add(v); _shapeOf[v] = type; _q.Enqueue(v); }
        /// <summary>ExposedList&lt;T&gt;'s shared empty array (every new list starts on it), or null.</summary>
        (Type, string)? StaticOf(object v)
        {
            if (v is not Array a || a.Length != 0 || a.Rank != 1) return null;
            var def = _root.GetType().Assembly.GetType("Spine.ExposedList`1"); if (def == null) return null;
            var closed = def.MakeGenericType(a.GetType().GetElementType());
            var f = closed.GetField("EmptyArray", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);
            return f != null && ReferenceEquals(f.GetValue(null), v) ? (closed, "EmptyArray") : null;
        }
        static bool NumberTimeline(Type t) => t.Name.EndsWith("Timeline", StringComparison.Ordinal) && t.Name is not ("DeformTimeline" or "EventTimeline") && t.Namespace == "Spine";
        bool Shared(object o) => NoShare == null && (o is Array ? !_ownCtx.Contains(o) && _types[_shapeOf[o]].shape != SIds : NumberTimeline(o.GetType()) || _sharedLists.Contains(o));

        void Walk()
        {
            // the parse's loader: the one its SkeletonBinary holds (found through the waiting skins' reader, or none)
            _loader = FindLoader(_root);
            Visit(_root, "data");
            while (_q.Count > 0)
            {
                var o = _q.Dequeue(); var ti = _shapeOf[o]; var tp = _types[ti];
                switch (tp.shape)
                {
                    case SPrim: case SIds: break;
                    case SRefArr: foreach (var x in (Array)o) { if (x is Array) _otherCtx.Add(x); Note(x, tp.t.Name); } break;
                    case SList: foreach (var x in (IList)o) Note(x, tp.t.Name); break;
                    case SDict:
                    {
                        var d = (IDictionary)o;
                        if (d.Count > 0)
                        {
                            if (!_dictOwner.ContainsKey(o)) throw new InvalidOperationException("a dictionary with entries outside a skin");
                            foreach (DictionaryEntry de in d) { var se = de.Value; Note(FieldOf(se, "name"), "skin entry"); Note(FieldOf(se, "attachment"), "skin entry"); }
                        }
                        break;
                    }
                    case SAnim: Note(Field(o, "name"), "animation"); Note(Field(o, "timelines"), "animation"); break;
                    default:
                        foreach (var (f, k) in tp.fields)
                        {
                            if (k != KRef) continue;
                            var v = f.GetValue(o);
                            if (v is IDictionary dd && f.Name == "attachments" && tp.t.Name == "Skin") _dictOwner[dd] = o;
                            else if (v is IDictionary d2 && d2.Count > 0) throw new InvalidOperationException($"{tp.t.Name}.{f.Name}: a dictionary with entries");
                            if (f.Name == "ids" && tp.t.Name == "<Shepherd>LazySkin" && v != null) { var items = Field(v, "Items"); if (items != null) { int cnt = (int)Field(v, "Count"); if (_idsLists.TryGetValue(items, out var c0) && c0 != cnt) throw new InvalidOperationException("one id array under two counts"); _idsLists[items] = cnt; } }
                            if (v is UnityEngine.Object) throw new InvalidOperationException($"{tp.t.Name}.{f.Name}: a Unity object is not recorded");
                            if (f.Name == "strings" && tp.t.Name == "<Shepherd>LazySkin" && v != null) _sharedLists.Add(v);
                            if (v is Array)
                            {
                                bool own = (tp.t.Name == "ExposedList`1" && f.Name == "Items" && !_sharedLists.Contains(o)) || (tp.t.Name == "EventTimeline" && f.Name == "events");
                                (own ? _ownCtx : _otherCtx).Add(v);
                            }
                            Note(v, tp.t.Name + "." + f.Name);
                        }
                        break;
                }
            }
        }
        void Note(object v, string via)
        {
            if (v != null && SpineLazySkins.TokenInfo(v, out int off, out int seq)) { if (!_token.ContainsKey(v)) { _token[v] = _tokens.Count; _tokens.Add((off, seq)); } return; }
            if (v is string s) { if (!_str.ContainsKey(s)) { _str[s] = _strs.Count; _strs.Add(s); } return; }
            Visit(v, via);
        }
        static object FieldOf(object box, string name) => box.GetType().GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(box);
        static object FindLoader(object data)
        {
            var skins = Field(data, "skins"); var items = Field(skins, "Items") as Array; int n = Field(skins, "Count") is int c ? c : 0;
            for (int i = 0; i < n && items != null; i++) { var lz = Field(items.GetValue(i), "<Shepherd>lazy"); if (lz != null) return Field(lz, "real"); }
            return null;
        }

        // ---- emit
        public byte[] Write()
        {
            Walk();
            // read once's sharing, self-checked: an array in an own slot and elsewhere, or a shareable object pointing at an object of its own, turns it off for this entry
            foreach (var x in _ownCtx) if (_otherCtx.Contains(x)) { NoShare = "an array both in an own item slot and elsewhere (" + x.GetType().Name + ")"; break; }
            if (NoShare == null)
                foreach (var o in _objs)
                {
                    if (!Shared(o)) continue;
                    IEnumerable refs = o is Array arr ? (arr.GetType().GetElementType().IsValueType ? Array.Empty<object>() : arr) : _types[_shapeOf[o]].fields.Where(fk => fk.k == KRef).Select(fk => fk.f.GetValue(o));
                    foreach (var v in refs) if (v != null && _obj.ContainsKey(v) && !Shared(v)) { NoShare = $"a shareable {o.GetType().Name} points at an object of its own ({v.GetType().Name})"; break; }
                    if (NoShare != null) break;
                }
            if (NoShare == null) foreach (var o in _objs) if (Shared(o)) Shareable++;
            var ms = new MemoryStream(); var w = new BinaryWriter(ms, Encoding.UTF8);
            void V(int x) { uint u = (uint)x; while (u >= 0x80) { ms.WriteByte((byte)(u | 0x80)); u >>= 7; } ms.WriteByte((byte)u); }
            void Z(int x) => V((x << 1) ^ (x >> 31));
            void Z64(long x) { ulong u = (ulong)((x << 1) ^ (x >> 63)); while (u >= 0x80) { ms.WriteByte((byte)(u | 0x80)); u >>= 7; } ms.WriteByte((byte)u); }
            void S(string s) { if (s == null) { V(0); return; } var b = Encoding.UTF8.GetBytes(s); V(b.Length + 1); ms.Write(b); }
            void R(object v)
            {
                if (v == null) { V(0); return; }
                int tag, i;
                if (v is string s) { tag = TStr; i = _str[s]; }
                else if (_intern.TryGetValue(v, out i)) tag = TIntern;
                else if (_obj.TryGetValue(v, out i)) tag = TObj;
                else if (_region.TryGetValue(v, out i)) tag = TRegion;
                else if (_page.TryGetValue(v, out i)) tag = TPage;
                else if (ReferenceEquals(v, _loader)) { tag = TLoader; i = 0; }
                else if (_token.TryGetValue(v, out i)) tag = TToken;
                else if (_static.TryGetValue(v, out i)) tag = TStatic;
                else throw new InvalidOperationException("an unrecorded reference: " + v.GetType().FullName);
                V(1 + ((i << 3) | tag));
            }
            void Content(Array a)
            {
                ReadOnlySpan<byte> b = a switch { float[] f => MemoryMarshal.AsBytes<float>(f), int[] x => MemoryMarshal.AsBytes<int>(x), short[] x => MemoryMarshal.AsBytes<short>(x), ushort[] x => MemoryMarshal.AsBytes<ushort>(x), byte[] x => x, bool[] x => MemoryMarshal.AsBytes<bool>(x), _ => throw new InvalidOperationException("content of " + a.GetType().Name) };
                ms.Write(b); ContentBytes += b.Length;
            }
            // types
            V(_types.Count);
            foreach (var (t, shape, content, fields) in _types)
            {
                S(TypeNames.Of(t)); ms.WriteByte(shape);
                if (shape is SPrim or SIds) { ms.WriteByte(content); continue; }
                if (shape == SRefArr) continue;
                if (shape is SDict or SList) { V(0); continue; }
                V(fields?.Count ?? 0); if (fields != null) foreach (var (f, k) in fields) { S(TypeNames.Of(f.DeclaringType)); S(f.Name); ms.WriteByte(k); }
            }
            // strings, tokens
            V(_strs.Count); foreach (var s in _strs) S(s);
            V(_tokens.Count); foreach (var (off, seq) in _tokens) { V(off); V(seq); }
            V(_statics.Count); foreach (var (st, sf) in _statics) { S(TypeNames.Of(st)); S(sf); }
            // the sharing's arrays in the parse's order: a content written at its first call, later calls name it
            var contentIx = new Dictionary<object, int>(new ContentCmp());
            V(_p.Calls.Count);
            foreach (var (fresh, result) in _p.Calls)
            {
                if (contentIx.TryGetValue(fresh, out var ci)) { V(ci); continue; }
                ci = contentIx.Count; contentIx[fresh] = ci; V(ci);
                var a = (Array)fresh; ms.WriteByte(ContentOf(a.GetType().GetElementType())); V(a.Length); Content(a);
            }
            Contents = contentIx.Count;
            // objects: allocation records, then payloads
            V(_objs.Count);
            foreach (var o in _objs)
            {
                int ti = _shapeOf[o]; V((ti << 1) | (Shared(o) ? 1 : 0)); var tp = _types[ti];
                switch (tp.shape)
                {
                    case SPrim: { var a = (Array)o; V(a.Length); Content(a); break; }
                    case SIds: { var a = (int[])o; int cnt = _idsLists[o]; V(a.Length); V(cnt); var rel = (int[])a.Clone(); for (int k = 0; k < cnt; k++) rel[k] = Rel(a[k]); Content(rel); break; }   // (the ids only: the list's spare capacity stays as it is)
                    case SRefArr: V(((Array)o).Length); break;
                    case SDict:
                    {
                        var cmp = o.GetType().GetProperty("Comparer").GetValue(o);
                        byte code = cmp == null ? (byte)0 : ReferenceEquals(cmp, StringComparer.OrdinalIgnoreCase) ? (byte)1 : cmp.GetType().Name == "SkinKeyComparer" ? (byte)2 : ReferenceEquals(cmp, StringComparer.Ordinal) ? (byte)3
                            : ReferenceEquals(cmp, EqualityComparer<string>.Default) ? (byte)0 : throw new InvalidOperationException("a dictionary comparer " + cmp.GetType().FullName);
                        if (code == 2 && !ReferenceEquals(cmp, cmp.GetType().GetField("Instance", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null))) throw new InvalidOperationException("a skin comparer that is not SkinKeyComparer.Instance");
                        ms.WriteByte(code); break;
                    }
                    case SList: V(((IList)o).Count == 0 ? (int)o.GetType().GetProperty("Capacity").GetValue(o) : (int)o.GetType().GetProperty("Capacity").GetValue(o)); break;
                }
            }
            foreach (var o in _objs)
            {
                var tp = _types[_shapeOf[o]];
                switch (tp.shape)
                {
                    case SPrim: case SIds: break;
                    case SRefArr: foreach (var x in (Array)o) R(x); break;
                    case SList: { var l = (IList)o; V(l.Count); foreach (var x in l) R(x); break; }
                    case SDict:
                    {
                        var d = (IDictionary)o; V(d.Count); if (d.Count == 0) break;
                        R(_dictOwner[o]);
                        foreach (DictionaryEntry de in d) { var se = de.Value; V((int)FieldOf(se, "slotIndex")); R(FieldOf(se, "name")); R(FieldOf(se, "attachment")); }
                        break;
                    }
                    case SAnim: R(Field(o, "name")); R(Field(o, "timelines")); w.Write(BitConverter.SingleToInt32Bits((float)Field(o, "duration"))); w.Flush(); break;
                    default:
                        foreach (var (f, k) in tp.fields)
                        {
                            var v = f.GetValue(o);
                            switch (k)
                            {
                                case KBool: ms.WriteByte((bool)v ? (byte)1 : (byte)0); break;
                                case KU8: case KI8: ms.WriteByte(unchecked((byte)Convert.ToInt64(v))); break;
                                case KI16: case KU16: Z(unchecked((short)Convert.ToInt64(v is char ch ? (int)ch : v))); break;
                                case KI32: Z(Convert.ToInt32(v)); break;
                                case KVaId: Z(Rel((int)v)); break;   // (relative to the parse's first id: the same entry serves any counter start)
                                case KU32: Z(unchecked((int)Convert.ToUInt32(v))); break;
                                case KI64: Z64(Convert.ToInt64(v)); break;
                                case KU64: Z64(unchecked((long)Convert.ToUInt64(v))); break;
                                case KF32: w.Write(BitConverter.SingleToInt32Bits((float)v)); w.Flush(); break;
                                case KF64: w.Write(BitConverter.DoubleToInt64Bits((double)v)); w.Flush(); break;
                                case KRef: R(v); break;
                            }
                        }
                        break;
                }
            }
            R(_root);
            w.Flush(); return ms.ToArray();
        }
    }
    /// <summary>Array content equality (type and bits), for the recording's content table.</summary>
    sealed class ContentCmp : IEqualityComparer<object>
    {
        static ReadOnlySpan<byte> B(object o) => o switch { float[] f => MemoryMarshal.AsBytes<float>(f), int[] x => MemoryMarshal.AsBytes<int>(x), short[] x => MemoryMarshal.AsBytes<short>(x), ushort[] x => MemoryMarshal.AsBytes<ushort>(x), byte[] x => x, bool[] x => MemoryMarshal.AsBytes<bool>(x), _ => default };
        public new bool Equals(object x, object y) => x.GetType() == y.GetType() && B(x).SequenceEqual(B(y));
        public int GetHashCode(object o) { var h = new HashCode(); h.Add(o.GetType()); h.AddBytes(B(o)); return h.ToHashCode(); }
    }

    /// <summary>Check mode: the recorded entry for this asker built as a probe right after its live parse, and the two graphs compared field by
    /// field -- every object's type, every field (numbers by their bits), every array's content, the identity structure (an object the live
    /// graph reaches twice the built one reaches twice, as the same object), the shared arrays as the same objects, the waiting skins' tokens
    /// (record, section, sequence), the attachment loader by type and atlases; collections by their entries in order. The live graph is kept.</summary>
    static class Checker
    {
        static int _runs, _bad; static long _objs;
        public static void Run(Recorder.Parse p, object live)
        {
            var bake = Bake.Get(); var asset = (UnityEngine.Object)p.Asset;
            var key = Key(p.Json);
            if (bake == null || key == null || !bake.Entries.TryGetValue(key, out var e)) { Log.Info($"[spinebake] CHECK '{asset.name}' ({key}): no bake entry"); return; }
            string why = Inputs(p.Asset, p.Json, e, out var atlases);
            if (why != null) { Log.Info($"[spinebake] CHECK '{asset.name}' ({key}): the entry does not apply: {why}"); _bad++; return; }
            if (e.Ids != p.Ids) { Log.Warn($"[spinebake] CHECK '{asset.name}': the live parse took {p.Ids} ids, the recorded one {e.Ids}"); _bad++; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var b = new Builder(bake, e, p.Asset, p.Json, atlases, p.V0, probe: true);
            // the first asset of a skeleton file read once shares: its probe keeps what a second asset's build takes from it (compared below,
            // when that second asset gets read once's copy of this parse: CheckCopy)
            bool shareRow = SpineReadOnce.ShareOn && e.Length >= SpineReadOnce.ShareMinBytes && e.Records > 1 && !SpineReadOnce.ShareSkips(asset.name);
            if (shareRow) b.CollectShares();
            object built;
            try { built = b.Run(); }
            catch (NotTheParse x) { _refusedChecks++; Log.Info($"[spinebake] CHECK f{Time.FrameCount} '{asset.name}' ({key}): the build refuses here, as it would on the device (the live parse runs): {x.Message}"); return; }
            double buildMs = sw.Elapsed.TotalMilliseconds;
            var cmp = new Cmp(); cmp.Same(built, live, "data"); _runs++; _objs += cmp.Objects; if (cmp.Diffs > 0) _bad++;
            if (shareRow) lock (_firsts) _firsts[e.Blob] = (b.Collected, cmp, $"'{asset.name}' ({key})");
            Log.Info($"[spinebake] CHECK f{Time.FrameCount} '{asset.name}' ({key}): built from the bake in {buildMs:F0} ms ({b.Objects:N0} objects) vs the live parse ({p.Ms:F0} ms): {cmp.Objects:N0} objects and {cmp.Values:N0} values compared, {cmp.Diffs} differ{(cmp.Diffs > 0 ? " -- first: " + string.Join(" | ", cmp.First) : " -- the same, field by field")}{(shareRow ? $"; kept for the second asset's check ({b.Collected.Shared.Count:N0} shareable objects)" : "")}");
        }
        static readonly Dictionary<int, (ShareCache c, Cmp cmp, string name)> _firsts = new();
        static int _shared, _knownEmpty, _refusedChecks;
        /// <summary>The shipped default's second asset (read once on): read once's copy of the first asset's parse (what the game gets with the bake
        /// off) vs the bake's build of the second asset from the first's probe, field by field, the two graphs' sharing included -- every object
        /// the copy shares with the first parse must be the object the build shares with the first probe (the pairs of the first check), and
        /// every own object an own object. Known and counted apart: an empty item array the copy shares and the build gives its own, as a parse
        /// does (the note's two empty Timeline[] slots). The live copy is kept.</summary>
        public static void Copy(object asset, UnityEngine.TextAsset json, object copy, int b0)
        {
            var bake = Bake.Get(); var u = (UnityEngine.Object)asset; var key = Key(json);
            if (bake == null || key == null || !bake.Entries.TryGetValue(key, out var e)) return;
            (ShareCache c, Cmp cmp, string name) first;
            lock (_firsts) { if (!_firsts.TryGetValue(e.Blob, out first)) { Log.Info($"[spinebake] CHECK '{u.name}' ({key}): read once's copy, no first probe kept to compare it with"); return; } _firsts.Remove(e.Blob); }
            string why = Inputs(asset, json, e, out var atlases);
            if (why != null) { Log.Info($"[spinebake] CHECK '{u.name}' ({key}): the entry does not apply: {why}"); _bad++; return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var b = new Builder(bake, e, asset, json, atlases, b0, probe: true);
            b.ShareFrom(first.c, first.name);
            object built;
            try { built = b.Run(); }
            catch (NotTheParse x) { _refusedChecks++; Log.Info($"[spinebake] CHECK f{Time.FrameCount} '{u.name}' ({key}): the build refuses here (read once on), as it would on the device: {x.Message}"); return; }
            double buildMs = sw.Elapsed.TotalMilliseconds;
            var cmp = new Cmp(first.cmp) { SharedMode = true }; cmp.Same(built, copy, "data"); _runs++; _shared++; _objs += cmp.Objects; _knownEmpty += cmp.KnownOwnEmpty + cmp.KnownCopyEmpty; if (cmp.Diffs > 0) _bad++;
            Log.Info($"[spinebake] CHECK f{Time.FrameCount} '{u.name}' ({key}): read once on -- built from the bake in {buildMs:F0} ms ({b.Objects:N0} objects, {b.SharedCount:N0} shared with {first.name}'s probe) vs read once's copy of the live parse: {cmp.Objects:N0} objects and {cmp.Values:N0} values compared, the two graphs' sharing included, {cmp.Diffs} differ{(cmp.Diffs > 0 ? " -- first: " + string.Join(" | ", cmp.First) : " -- the same, field by field")}; known: {cmp.KnownOwnEmpty} empty item array(s) the copy shares and the build gives its own, {cmp.KnownCopyEmpty} empty array(s) the copy makes its own where the build has the runtime's shared one (both as a parse)");
        }
        public static void Summary() { if (CheckMode && (_runs > 0 || _refusedChecks > 0)) Log.Info($"[spinebake] CHECK totals: {_runs} skeleton(s) compared ({_objs:N0} objects; {_shared} of them a read-once second asset against read once's copy, {_knownEmpty} known empty array(s): the parse's, not 14.1's copy's), {_bad} with a difference; {_refusedChecks} build(s) refused (the device would parse)"); }

        sealed class Cmp
        {
            readonly Dictionary<object, object> _ab, _ba;
            public Cmp() { _ab = new(ReferenceEqualityComparer.Instance); _ba = new(ReferenceEqualityComparer.Instance); }
            /// <summary>Starts from another comparison's pairs (the first asset's probe -> its live graph): an object both second graphs share
            /// with their first graphs must meet as that pair.</summary>
            public Cmp(Cmp seed) { _ab = seed._ab; _ba = seed._ba; }
            public bool SharedMode; public int KnownOwnEmpty, KnownCopyEmpty;
            public long Objects, Values; public int Diffs; public readonly List<string> First = new();
            void Diff(string path, string what) { Diffs++; if (First.Count < 12) First.Add(path + ": " + what); }
            public void Same(object a, object b, string path)
            {
                var stack = new Stack<(object, object, string)>(); stack.Push((a, b, path));
                while (stack.Count > 0)
                {
                    var (x, y, at) = stack.Pop(); Values++;
                    if (x == null || y == null) { if (x != y) Diff(at, x == null ? "null in the bake" : "null in the live parse"); continue; }
                    if (x.GetType() != y.GetType()) { Diff(at, $"{x.GetType().Name} vs {y.GetType().Name}"); continue; }
                    var t = x.GetType();
                    if (t.IsPrimitive || t.IsEnum) { if (!Bits(x, y)) Diff(at, $"{x} vs {y}"); continue; }
                    if (x is string sx) { if (sx != (string)y) Diff(at, "string differs"); if (!Pair(x, y, at)) continue; continue; }
                    if (SpineLazySkins.TokenInfo(x, out int xo, out int xs)) { SpineLazySkins.TokenInfo(y, out int yo, out int ys); if (xo != yo || xs != ys || !ReferenceEquals(SpineLazySkins.TokenRecord(x), SpineLazySkins.TokenRecord(y))) Diff(at, "token"); continue; }
                    if (x is UnityEngine.Object) { if (!ReferenceEquals(x, y)) Diff(at, "another Unity object"); continue; }
                    if (t.Name is "AtlasRegion" or "AtlasPage") { if (!ReferenceEquals(x, y)) Diff(at, "another atlas region / page"); continue; }
                    if (t.Name is "AtlasAttachmentLoader" or "RegionlessAttachmentLoader")
                    {   // the asker's loader: the same type over the same atlases
                        if (!Pair(x, y, at)) continue;
                        var ax = Field(x, "atlasArray") as Array; var ay = Field(y, "atlasArray") as Array;
                        if ((ax?.Length ?? 0) != (ay?.Length ?? 0)) Diff(at, "loader atlases"); else for (int i = 0; i < (ax?.Length ?? 0); i++) if (!ReferenceEquals(ax.GetValue(i), ay.GetValue(i))) Diff(at, "loader atlas " + i);
                        continue;
                    }
                    if (x is Array ex0 && ex0.Length == 0 && (IsStaticEmpty(x) || IsStaticEmpty(y)) && !ReferenceEquals(x, y))
                    {
                        // (known, read once on: 14.1's copy gives a waiting skin without recorded ids a fresh empty int[] where a parse -- and the build -- has
                        // the runtime's shared empty array; nothing writes a length-0 array)
                        if (SharedMode && IsStaticEmpty(x) && !IsStaticEmpty(y) && y is Array ey0 && ey0.Length == 0 && x.GetType() == y.GetType()) { KnownCopyEmpty++; continue; }
                        Diff(at, "a runtime's shared empty array is not the same object in both graphs"); continue;
                    }
                    if (!Pair(x, y, at)) continue;
                    Objects++;
                    if (x is Array arx)
                    {
                        var ary = (Array)y; if (arx.Length != ary.Length) { Diff(at, "array length"); continue; }
                        var et = t.GetElementType();
                        if (et.IsPrimitive)
                        {
                            if (!PrimBits(arx, ary)) Diff(at, "array content");
                            bool kx = SpineReadShare.Lookup(arx, out var kxk) is var lx && kxk && ReferenceEquals(lx, arx), ky = SpineReadShare.Lookup(ary, out var kyk) is var ly && kyk && ReferenceEquals(ly, ary);
                            if (kx != ky || (ky && !ReferenceEquals(arx, ary))) Diff(at, "a shared array is not the sharing table's in both graphs");   // (the sharing's arrays are one object: the same in both)
                            continue;
                        }
                        for (int i = ary.Length - 1; i >= 0; i--) stack.Push((arx.GetValue(i), ary.GetValue(i), at + "[" + i + "]"));
                        continue;
                    }
                    if (x is IDictionary dx)
                    {
                        var dy = (IDictionary)y; if (dx.Count != dy.Count) { Diff(at, $"dictionary count {dx.Count} vs {dy.Count}"); continue; }
                        if (!ReferenceEquals(t.GetProperty("Comparer")?.GetValue(x), t.GetProperty("Comparer")?.GetValue(y))) Diff(at, "dictionary comparer");
                        var ex = dx.GetEnumerator(); var ey = dy.GetEnumerator(); int k = 0;
                        while (ex.MoveNext() && ey.MoveNext()) { StructPush(ex.Key, ey.Key, at + "{" + k + "}.key", stack); StructPush(ex.Value, ey.Value, at + "{" + k + "}.value", stack); k++; }
                        continue;
                    }
                    if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(HashSet<>))
                    {
                        var lx = ((IEnumerable)x).Cast<object>().ToList(); var ly = ((IEnumerable)y).Cast<object>().ToList();
                        if (lx.Count != ly.Count || !lx.SequenceEqual(ly)) Diff(at, "hash set entries / order");
                        continue;
                    }
                    if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>))
                    {
                        var lx = (IList)x; var ly = (IList)y; if (lx.Count != ly.Count) { Diff(at, "list count"); continue; }
                        for (int i = ly.Count - 1; i >= 0; i--) stack.Push((lx[i], ly[i], at + "[" + i + "]"));
                        continue;
                    }
                    for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                        foreach (var f in c.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                            stack.Push((f.GetValue(x), f.GetValue(y), at + "." + f.Name));
                }
            }
            static bool IsStaticEmpty(object v)
            {
                var spine = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "spine-unity");
                var def = spine?.GetType("Spine.ExposedList`1"); if (def == null || v is not Array a || a.Rank != 1) return false;
                return ReferenceEquals(def.MakeGenericType(a.GetType().GetElementType()).GetField("EmptyArray", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null), v);
            }
            /// <summary>Identity structure: x and y meet as a pair, always the same pair. False = seen before (nothing more to compare).</summary>
            bool Pair(object x, object y, string at)
            {
                if (_ab.TryGetValue(x, out var y0)) { if (!ReferenceEquals(y0, y)) Diff(at, "identity structure differs (shared in one graph, not the other)"); return false; }
                if (_ba.ContainsKey(y))
                {
                    if (SharedMode && x is Array ax && y is Array ay && ax.Length == 0 && ay.Length == 0 && x.GetType() == y.GetType()) { KnownOwnEmpty++; return false; }   // (known: the copy shares an empty item array)
                    Diff(at, "identity structure differs (the live object is reached from two built ones)"); return false;
                }
                _ab[x] = y; _ba[y] = x; return true;
            }
            void StructPush(object x, object y, string at, Stack<(object, object, string)> stack)
            {
                if (x == null || y == null || !x.GetType().IsValueType) { stack.Push((x, y, at)); return; }
                foreach (var f in x.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)) stack.Push((f.GetValue(x), f.GetValue(y), at + "." + f.Name));
            }
            static bool Bits(object a, object b) => a switch
            {
                float f => BitConverter.SingleToInt32Bits(f) == BitConverter.SingleToInt32Bits((float)b),
                double d => BitConverter.DoubleToInt64Bits(d) == BitConverter.DoubleToInt64Bits((double)b),
                _ => a.Equals(b),
            };
            static bool PrimBits(Array a, Array b)
            {
                var ba = a switch { float[] f => MemoryMarshal.AsBytes<float>(f).ToArray(), int[] x => MemoryMarshal.AsBytes<int>(x).ToArray(), short[] x => MemoryMarshal.AsBytes<short>(x).ToArray(), ushort[] x => MemoryMarshal.AsBytes<ushort>(x).ToArray(), byte[] x => x, bool[] x => MemoryMarshal.AsBytes<bool>(x).ToArray(), _ => null };
                var bb = b switch { float[] f => MemoryMarshal.AsBytes<float>(f).ToArray(), int[] x => MemoryMarshal.AsBytes<int>(x).ToArray(), short[] x => MemoryMarshal.AsBytes<short>(x).ToArray(), ushort[] x => MemoryMarshal.AsBytes<ushort>(x).ToArray(), byte[] x => x, bool[] x => MemoryMarshal.AsBytes<bool>(x).ToArray(), _ => null };
                return ba != null && bb != null && ba.AsSpan().SequenceEqual(bb);
            }
        }
    }
#else
    internal static void Begin(object asset) { }
    internal static void Interned(object fresh, object result) { }
    internal static void End(object data) { }
#endif
}
