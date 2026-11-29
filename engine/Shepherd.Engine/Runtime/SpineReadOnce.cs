using System.Collections;
using System.Reflection;
using System.Runtime.InteropServices;
using Shepherd.Engine.Native;

namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.1, spine track (vita/notes/kit14-1-spine.md): a skeleton read once. A game can hold one skeleton file in two
/// SkeletonDataAssets (a Resources-folder copy and an Addressables-bundle copy of the same asset are separate objects in separate files), and
/// each asset parses it: the same bytes, the same scale, the same atlas text, two equal SkeletonData graphs. With the owner's spine-unity.dll
/// rewritten by tools/Rewriter --spine-once, SkeletonDataAsset.GetSkeletonData asks <see cref="Reuse"/> right before it would parse (after its
/// atlases were read, as before); when an earlier parse had byte-identical inputs, this builds the asker's SkeletonData from that parse
/// instead of parsing again, and the asset takes it exactly as it takes a parsed one (InitializeWithData).
/// <para>What the asker gets is ITS OWN graph wherever the game or spine-unity can change an object, compare it by reference or hand it from
/// one asset's skeleton to the other's, and the first asset's objects only where nothing can: its own SkeletonData object (its own name
/// lookup memo), its own bone / slot / event / constraint data (an EventData fired by one asset's animation is compared with
/// skeleton.Data.FindEvent, a clipping end slot with slot.Data, a skin's constraints with the skeleton's), its own Skin objects (a game can
/// add skins into a data skin: Skin.AddSkin on Skeleton.Skin / FindSkin results), its own attachments pointing at ITS OWN atlas regions (it
/// draws with its own materials, which a game can tint per asset through Renderer.sharedMaterial), its own Animation objects, timeline lists,
/// deform timelines (they hold attachments), event timelines and the events they fire, its own lazy-skin tokens (a waiting skin is read
/// with its own reader and loader, from its own asset's file record, into its own skin) and its own VertexAttachment ids (the ids its parse
/// would have taken, reserved before the copy hands any out). Shared with the first asset: arrays (the read-time array sharing already
/// shares every array), strings, the timelines that hold only numbers and indices, the waiting skins' string tables -- nothing anyone writes
/// or tells apart (kit14-1-spine.md has the searches). The copy is taken from a snapshot of the first asset's skins made right after its
/// parse, so anything the game added into them since never reaches the asker.</para>
/// <para>"Byte-identical inputs" = everything the parse reads: the skeleton file's bytes (compared byte for byte, from the pack or memory),
/// the scale (float bits), binary vs JSON, no modifier on either asset (a modifier writes into the data after the parse), and the atlases
/// pair by pair: the same atlas type, the atlas text byte for byte, and the parsed pages and regions equal in every number and name (what
/// the attachment loader copies into the attachments).</para>
/// Switches (env files): SHEPHERD_SPINE_ONCE=0 -- every asset parses its own file (kit 14); SHEPHERD_SPINE_ONCE_SKIP=&lt;asset&gt;[,...] --
/// those assets (by name, as askers) parse their own. Without the --spine-once spine-unity.dll on the card nothing calls in: no line, no
/// effect.</summary>
[ProfileOnly]
public static class SpineReadOnce
{
    static readonly string Setting = (Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE") ?? "").Trim().ToLowerInvariant();
    public static readonly bool On = Profile.Vita && Setting is "" or "1" or "on";
    static readonly string[] Skip = (Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_SKIP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
    /// <summary>Only a skeleton file of at least this many bytes is a read-once source (SHEPHERD_SPINE_ONCE_MIN_KB, default 16,384 KiB; 0 = every
    /// size): a source keeps a snapshot of its skins until a copy is made (or for as long as its data lives, if no second asker comes), which
    /// costs more than a smaller file's parse saves. At 16 MiB the intro's 20 MB 'Follower' is a source and the 8 MB 'Player' is not (its
    /// 124 KiB snapshot was held all session for a second asker the walk + fight never has; 1024 = 2d15310..9c21df0's sources).</summary>
    static readonly int MinBytes = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_MIN_KB"), out var kb) && kb >= 0 ? (int)Math.Min(kb * 1024L, int.MaxValue) : 16 << 20;
    /// <summary>A source serves ONE copy: once an asker has its copy, the source's skin snapshot (~100 KiB on 32-bit for a skeleton of 600
    /// skins) is let go, so the copy's own objects (bone / slot / event / constraint data, event timelines, events, tokens: ~0.12 MiB) do not
    /// add to the GC heap at the memory edge; a third asker with the same inputs parses its own, as without read once.
    /// SHEPHERD_SPINE_ONCE_KEEP=1 keeps every source for as long as its data lives (9c21df0's behaviour: any number of copies).</summary>
    static readonly bool Keep = Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_KEEP") == "1";
    /// <summary>Kit 14.2 spine item 4 (Runtime/SpineBake.cs): the read-once rules the bake follows for a second asset of one skeleton file (it shares
    /// with the first asset's built graph what this row's copy shares: the row on, a file of MinBytes or more, the asker not on the skip list,
    /// one copy per source unless Keep).</summary>
    internal static bool ShareOn => On;
    internal static int ShareMinBytes => MinBytes;
    internal static bool ShareKeep => Keep;
    internal static bool ShareSkips(string asset) => Array.IndexOf(Skip, asset) >= 0;
    /// <summary>Kit 14.2 spine item 4: does a read-once source of this asset's skeleton file's length wait for a copy (an earlier asset of it was
    /// parsed, its data and snapshot alive)? The bake then leaves a second asset to that copy (kit 14.1's path) instead of building a whole graph.</summary>
    internal static bool HasSourceFor(object asset)
    {
        if (!On || Array.IndexOf(Skip, (asset as UnityEngine.Object)?.name) >= 0 || Field(asset, "skeletonJSON") is not UnityEngine.TextAsset json) return false;
        int len = BytesLen(json);
        lock (_reads)
            foreach (var r in _reads)
                if (r.Len == len && r.Ids >= 0 && r.Data.Target is { } d && _snaps.TryGetValue(d, out _) && !ReferenceEquals(r.Asset.Target, asset)) return true;
        return false;
    }

    /// <summary>A finished parse that a later asset may copy: weak references to the asset, its data and its file; a snapshot of its skins.</summary>
    sealed class Read
    {
        public WeakReference Asset, Data, Json; public object[] Atlases; public string Name, Src; public int Len, ScaleBits, Frame; public bool Binary;
        public int V0, Ids = -1; public double Ms; public bool Source; public long SnapBytes;
    }
    /// <summary>The first asset's skins as its parse left them (what a later Skin.AddSkin into them may change), compact: per skin of the skins list
    /// its lazy token, its entries as three parallel arrays (slot, name, attachment; none for a waiting skin), its bones / constraints lists' items,
    /// count, capacity and version. Arrays only, no boxes: ~0.1 MiB for a skeleton of 600 skins.</summary>
    sealed class Snap
    {
        public object[] Items, Atlases, Lazy; public int Count; public object Default; public bool[] Was;
        public int[][] ESlot; public string[][] EName; public object[][] EAtt;
        public object[][] Bones, Cons; public int[] NBones, NCons, LBones, LCons, VBones, VCons;
        /// <summary>Its size on a 32-bit Mono heap (arrays: 16-byte header, 8-aligned), for the log.</summary>
        public long Bytes32()
        {
            static long A(int n, int e) => (16 + (long)n * e + 7) & ~7L;
            long b = 96 + A(Items.Length, 4) + A(Lazy.Length, 4) + A(Was.Length, 1) + 5 * A(ESlot.Length, 4) + 6 * A(NBones.Length, 4);
            for (int i = 0; i < ESlot.Length; i++)
            {
                if (ESlot[i] != null) b += 3 * A(ESlot[i].Length, 4);
                if (Bones[i] != null) b += A(Bones[i].Length, 4);
                if (Cons[i] != null) b += A(Cons[i].Length, 4);
            }
            return b;
        }
    }
    /// <summary>The snapshots, held only as long as the first asset's SkeletonData lives (a snapshot reaches its data through the lazy tokens: a
    /// strong list would keep every parsed skeleton alive after the game let it go).</summary>
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<object, Snap> _snaps = new();

    static readonly List<Read> _reads = new();
    /// <summary>One GetSkeletonData call's bracket state (the counter before it, the parse in progress, the parse waiting for its counter line):
    /// per thread, so two threads reading skeletons at once never mix their brackets (Unity lets GetSkeletonData run on the main thread only --
    /// it reads TextAsset.bytes -- so in a game they never overlap; per thread they could not mix even then).</summary>
    [ThreadStatic] static Read _open, _awaitIds; [ThreadStatic] static int _v0; [ThreadStatic] static bool _haveV0; [ThreadStatic] static long _t0;
    static int _reused, _refused; static long _reusedBytes; static double _savedMs, _checkMs;   // (the totals: under lock (_reads))
    static volatile bool _calledIn;

    /// <summary>The id counter line of each big parse is logged with the switch off too (the OFF arm's ids are what the ON arm's must equal).
    /// The copy reserves its own ids before it hands any out (<see cref="IdCounter"/>), so the rewrite's "counter moved by ReuseIds()" after
    /// the answer is a move by 0.</summary>
    public static void Install()
    {
        if (!Profile.Vita) return;
        Shepherd.Hooks.SpineShare.OnIds = Ids;
        if (On || SpineBake.On) { Shepherd.Hooks.SpineShare.OnReuse = Reuse; Shepherd.Hooks.SpineShare.OnReuseIds = () => 0; }   // (kit 14.2: the bake answers through the same hook)
    }

    /// <summary>VertexAttachment's id counter (the static nextID under its own lock nextIdLock, which every VertexAttachment constructor takes):
    /// a copy reserves the block its skipped parse would have taken BEFORE it gives any attachment an id, so an attachment built on another
    /// thread meanwhile takes the id after the block (as if the parse had run first) and never one of the copy's. A copy that fails after its
    /// reservation gives the block back when nothing was taken after it (the asker then parses its own, taking those ids itself).</summary>
    sealed class IdCounter
    {
        readonly FieldInfo _next; readonly object _lock;
        IdCounter(Type va)
        {
            const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            _next = va.GetField("nextID", S) ?? throw new MissingFieldException(va.Name, "nextID");
            _lock = (va.GetField("nextIdLock", S) ?? throw new MissingFieldException(va.Name, "nextIdLock")).GetValue(null) ?? throw new InvalidOperationException("nextIdLock is null");
            if (_next.FieldType != typeof(int)) throw new InvalidOperationException("nextID is not an int");
        }
        static IdCounter _one;
        public static IdCounter Of(Assembly spine) => _one ??= new IdCounter(spine.GetType("Spine.VertexAttachment", true));
        /// <summary>The counter's value, and the counter moved by n (one step under the lock).</summary>
        public int Reserve(int n) { lock (_lock) { int b = (int)_next.GetValue(null); _next.SetValue(null, unchecked(b + n)); return b; } }
        /// <summary>The block [b, b + n) given back if the counter still stands right after it; false = ids were taken after it meanwhile.</summary>
        public bool GiveBack(int b, int n) { lock (_lock) { if ((int)_next.GetValue(null) != unchecked(b + n)) return false; _next.SetValue(null, b); return true; } }
        public int Read() { lock (_lock) return (int)_next.GetValue(null); }
#if !SHEPHERD_EBOOT
        /// <summary>Mac-only race test: the counter moved by d if it still reads 'expect'.</summary>
        public bool MoveIf(int expect, int d) { lock (_lock) { if ((int)_next.GetValue(null) != expect) return false; _next.SetValue(null, unchecked(expect + d)); return true; } }
#endif
    }
    public static string ModeLine() => On
        ? $"[spineonce] read once: on (an asset whose skeleton inputs are byte-identical to an earlier asset's gets its own copy of that parse on its own atlas, no parse; skeleton files of {MinBytes / 1024:N0} KiB and more (SHEPHERD_SPINE_ONCE_MIN_KB); SHEPHERD_SPINE_ONCE=0 = every asset parses its own)" + (Skip.Length > 0 ? "; parse their own: " + string.Join(", ", Skip) : "") + "; a line per skipped parse follows when the owner's spine-unity.dll is the --spine-once rewrite"
        + (Keep ? "; sources kept for any number of copies (SHEPHERD_SPINE_ONCE_KEEP=1)" : "") + CompareLine()
        : Setting.Length > 0 ? "[spineonce] read once off (SHEPHERD_SPINE_ONCE=" + Setting + "): every asset parses its own skeleton file (kit 14)" : null;

    // ---- the parse bracket (SpineReadShare's Begin / End, and the id counter the rewrite reads before and after each parse) ----
    static void Ids(int counter)
    {
        _calledIn = true;
        if (_awaitIds != null) { _awaitIds.Ids = unchecked(counter - _awaitIds.V0); LogIds(_awaitIds, counter); _awaitIds = null; return; }
        _v0 = counter; _haveV0 = true;
    }
    static void LogIds(Read r, int v1)
    {
        if (r.Len >= (64 << 10)) Log.Info($"[spineonce] f{r.Frame} '{r.Name}' ({r.Src}) parsed: {r.Ids:N0} vertex attachment ids taken (counter {r.V0:N0} -> {v1:N0}){(r.Source ? $"; kept as a read-once source (its skins' snapshot {r.SnapBytes / 1024.0:N0} KiB on 32-bit)" : "")}");
    }
    internal static void Begin(object asset)
    {
        _awaitIds = null; _open = null;
        if (!Profile.Vita || asset is not UnityEngine.Object u) { _haveV0 = false; return; }
        try
        {
            var json = Field(asset, "skeletonJSON") as UnityEngine.TextAsset;
            if (json != null && _haveV0)
            {
                _open = new Read { Asset = new WeakReference(asset), Json = new WeakReference(json), Name = u.name, Src = Src(asset), Frame = Time.FrameCount, V0 = _v0 };
                _open.Len = BytesLen(json);
                _open.Source = On && _open.Len >= MinBytes && !HasModifier(asset);   // a modifier writes into the data after the parse: never a source
                _open.ScaleBits = BitConverter.SingleToInt32Bits(Field(asset, "scale") is float s ? s : float.NaN);
                _open.Binary = json.name.ToLower().Contains(".skel"); _open.Atlases = (Field(asset, "atlasAssets") as Array)?.Cast<object>().ToArray() ?? Array.Empty<object>();
            }
        }
        catch { _open = null; }
        _haveV0 = false; _t0 = System.Diagnostics.Stopwatch.GetTimestamp();
    }
    internal static void End(object data)
    {
        var r = _open; _open = null;
        if (r == null || data == null) return;
        r.Data = new WeakReference(data); r.Ms = (System.Diagnostics.Stopwatch.GetTimestamp() - _t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (r.Source)
            try { var sn = SnapSkins(data); sn.Atlases = r.Atlases; r.Atlases = null; r.SnapBytes = sn.Bytes32(); _snaps.AddOrUpdate(data, sn); lock (_reads) { _reads.RemoveAll(x => !x.Data.IsAlive); _reads.Add(r); } }
            catch (Exception e) { r.Source = false; Log.Warn($"[spineonce] '{r.Name}': no read-once source ({e.GetType().Name}: {e.Message})"); }
        _awaitIds = r;
    }
    static Snap SnapSkins(object data)
    {
        var list = Field(data, "skins"); var items = (Array)Field(list, "Items"); int n = (int)Field(list, "Count");
        var sn = new Snap { Items = new object[items.Length], Count = n, Default = Field(data, "defaultSkin"), Lazy = new object[n], Was = new bool[n],
            ESlot = new int[n][], EName = new string[n][], EAtt = new object[n][], Bones = new object[n][], Cons = new object[n][],
            NBones = new int[n], NCons = new int[n], LBones = new int[n], LCons = new int[n], VBones = new int[n], VCons = new int[n] };
        items.CopyTo(sn.Items, 0);
        for (int i = 0; i < n; i++)
        {
            var sk = items.GetValue(i); if (sk == null) continue;
            sn.Lazy[i] = Field(sk, "<Shepherd>lazy"); sn.Was[i] = Field(sk, "<Shepherd>was") is true;
            var dict = (IDictionary)Field(sk, "attachments");
            if (dict.Count > 0)
            {
                int k = 0, m = dict.Count; var sl = new int[m]; var nm = new string[m]; var at = new object[m];
                foreach (var e in dict.Values) { var et = e.GetType(); sl[k] = (int)FI(et, "slotIndex").GetValue(e); nm[k] = (string)FI(et, "name").GetValue(e); at[k] = FI(et, "attachment").GetValue(e); k++; }
                sn.ESlot[i] = sl; sn.EName[i] = nm; sn.EAtt[i] = at;
            }
            Lst(Field(sk, "bones"), out sn.Bones[i], out sn.NBones[i], out sn.LBones[i], out sn.VBones[i]);
            Lst(Field(sk, "constraints"), out sn.Cons[i], out sn.NCons[i], out sn.LCons[i], out sn.VCons[i]);
        }
        return sn;
    }
    static void Lst(object list, out object[] items, out int count, out int capacity, out int version)
    {
        var a = (Array)Field(list, "Items"); count = (int)Field(list, "Count"); capacity = a.Length; version = Field(list, "version") is int v ? v : 0;
        items = count > 0 ? new object[count] : null; for (int i = 0; i < count; i++) items[i] = a.GetValue(i);
    }

    // ---- the reuse check (GetSkeletonData, before its parse) ----
    static object Reuse(object asset)
    {
        _calledIn = true;
        bool have = _haveV0;
        // kit 14.2 spine item 4 (Runtime/SpineBake.cs): a skeleton the pack builder recorded is built from the bake first (no parse, no copy); it
        // reserves its own ids, so the rewrite's counter move after the answer stays 0
        if (SpineBake.On && SpineBake.Load(asset) is { } baked) { _haveV0 = false; return baked; }
        if (!On || !have || asset is not UnityEngine.Object u) return null;
        try
        {
            if (Array.IndexOf(Skip, u.name) >= 0) return null;
            var json = Field(asset, "skeletonJSON") as UnityEngine.TextAsset; if (json == null) return null;
            bool mod = HasModifier(asset);
            int len = BytesLen(json), sbits = BitConverter.SingleToInt32Bits(Field(asset, "scale") is float s ? s : float.NaN);
            if (len < MinBytes) return null;   // (no source is this small)
            bool binary = json.name.ToLower().Contains(".skel");
#if !SHEPHERD_EBOOT
            if (BreakKind == "scale") sbits ^= 1; else if (BreakKind == "binary") binary = !binary; else if (BreakKind == "modifier") mod = true;   // the negative controls
#endif
            var atlases = (Field(asset, "atlasAssets") as Array)?.Cast<object>().ToArray() ?? Array.Empty<object>();
            Read[] reads; lock (_reads) reads = _reads.ToArray();
            foreach (var r in reads)
            {
                if (r.Len != len || r.Ids < 0) continue;
                var a = r.Asset.Target; var d = r.Data.Target; var j = r.Json.Target as UnityEngine.TextAsset;
                if (a == null || d == null || j == null || ReferenceEquals(a, asset)) continue;   // the asset itself asks again (after Clear): a fresh parse, as before
                if (!_snaps.TryGetValue(d, out var sn)) continue;
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), c0 = CardReads();
                var pairs = new IdMap();   // first asset's region -> the asker's
                string why = mod ? "it has a skeleton data modifier (a modifier writes into the data after the parse)"
                    : r.ScaleBits != sbits ? $"its scale differs ({BitConverter.Int32BitsToSingle(sbits):R} vs {BitConverter.Int32BitsToSingle(r.ScaleBits):R})"
                    : r.Binary != binary ? $"it is {(binary ? "binary" : "JSON")}, the first {(r.Binary ? "binary" : "JSON")}" : null;
                why ??= SameAtlases(sn.Atlases, atlases, pairs);
                long t1 = System.Diagnostics.Stopwatch.GetTimestamp(), c1 = CardReads();
                why ??= SameBytes(j, json, "the skeleton file");
                long t2 = System.Diagnostics.Stopwatch.GetTimestamp(), c2 = CardReads();
                object copy = null; int objs = 0, b0 = 0; string back = null;
                if (why == null)
                {
                    var ctr = IdCounter.Of(d.GetType().Assembly);
                    b0 = ctr.Reserve(r.Ids);   // the ids its parse would take, reserved before the copy hands any out
                    try
                    {
                        var cp = new Copier(sn, pairs, unchecked(b0 - r.V0), asset, json);
#if !SHEPHERD_EBOOT
                        var race = TestRace != null ? Racer.Start(d.GetType().Assembly, TestRace == "old" ? ctr : null, b0, r.Ids) : null;
                        try { copy = cp.Run(d); } finally { race?.Finish(ctr); }
#else
                        copy = cp.Run(d);
#endif
                        objs = cp.Objects;
                    }
                    catch (Exception e)
                    {
                        copy = null; why = "its copy could not be made (" + e.GetType().Name + ": " + e.Message + ")";
                        back = ctr.GiveBack(b0, r.Ids) ? "; its reserved ids given back" : "; WARN: its reserved ids could not be given back (taken after them meanwhile): every later id runs " + r.Ids + " ahead";
                    }
                }
                double F(long x, long y) => (y - x) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
                double ms = F(t0, System.Diagnostics.Stopwatch.GetTimestamp());
                if (why != null)
                {
                    lock (_reads) { _refused++; _checkMs += ms; }
                    Log.Info($"[spineonce] f{Time.FrameCount} '{u.name}' ({Src(asset)}) parses its own: its skeleton file has the length of '{r.Name}' ({r.Src}) but {why} (checked in {ms:F0} ms, {c2 - c0:N0} card reads){back}");
                    continue;
                }
                lock (_reads) { _reused++; _reusedBytes += len; _savedMs += r.Ms; _checkMs += ms; if (!Keep) _reads.Remove(r); }
                if (!Keep) _snaps.Remove(d);   // one copy per source: its snapshot let go
#if !SHEPHERD_EBOOT
                SpineBake.CheckCopy(asset, json, copy, b0);   // kit 14.2 spine item 4, Mac only: the check mode compares the bake's build of this asset with the copy
#endif
                Log.Info($"[spineonce] f{Time.FrameCount} '{u.name}' ({Src(asset)}) copies the parse of '{r.Name}' ({r.Src}, f{r.Frame}): inputs byte-identical (skeleton file {len / 1024.0:N0} KiB compared in {F(t1, t2):F0} ms, {c2 - c1:N0} card reads{ReadsHow()}; scale, {(binary ? "binary" : "JSON")}, no modifiers; {atlases.Length} atlas(es): text and every page / region equal, {F(t0, t1):F0} ms, {c1 - c0:N0} card reads); its own copy: {objs:N0} objects in {F(t2, System.Diagnostics.Stopwatch.GetTimestamp()):F0} ms, on its own atlas -- no parse (that one took {r.Ms:F0} ms); vertex attachment ids from {b0:N0} (reserved before the copy: the counter moved by {r.Ids:N0}){(Keep ? "" : $"; the source's snapshot ({r.SnapBytes / 1024.0:N0} KiB) let go: one copy per source")}");
                return copy;
            }
        }
        catch (Exception e) { Log.Warn("[spineonce] check failed (" + e.GetType().Name + ": " + e.Message + "): the asset parses its own"); }
        return null;
    }

    public static void Summary()
    {
        if (!On || !_calledIn) return;
        int kept, reused, refused; long bytes; double saved, check;
        lock (_reads) { kept = _reads.Count(x => x.Data.IsAlive); reused = _reused; refused = _refused; bytes = _reusedBytes; saved = _savedMs; check = _checkMs; }
        Log.Info($"[spineonce] totals: {reused} parse(s) skipped ({bytes / 1048576.0:F2} MiB of skeleton files; their sources' parses took {saved:F0} ms), {refused} same-length file(s) parsed (inputs differ), checks + copies {check:F0} ms; {kept} read-once sources alive");
    }

    // ---- the asker's own graph ----
    /// <summary>One copy. Every object that has an identity a game or spine-unity can see -- one it writes, compares by reference, keys a
    /// collection by, or hands from one asset's skeleton to the other's -- is the asker's own (made here; skins from the snapshot): the
    /// SkeletonData, its bone / slot / event / IK / transform / path constraint data, skins, attachments (drawn from the asker's own atlas
    /// regions), animations with their timeline lists, deform and event timelines and the events these fire, and the lazy-skin tokens with
    /// their own reader over the asker's own loader and skeleton file record. So an object of one asset meets an object of the other (an
    /// animation of one played on the other's skeleton: a fired EventData against skeleton.Data.FindEvent; a skin of one on the other's
    /// skeleton: a clipping end slot against slot.Data, a skin's constraints against the skeleton's) exactly as two parses meet. Shared with
    /// the first asset: what has no identity anyone sees -- arrays (shared by the read-time array sharing already), strings, the timelines
    /// that hold only numbers and indices (rotate / translate / scale / shear / colour / attachment-name / draw-order / constraint mixes) and
    /// the lazy skins' string tables. A field this does not know on a copied kind refuses the copy (another spine-unity build).</summary>
    sealed class Copier
    {
        readonly Snap _sn; readonly int _shift; readonly object _asker; readonly UnityEngine.TextAsset _json;
        readonly IdMap _map = new();
        readonly IdMap _regions;
        object _loader, _data, _record; int _n;
        public int Objects => _n;
        public Copier(Snap sn, IdMap regions, int shift, object asker, UnityEngine.TextAsset json) { _sn = sn; _shift = shift; _asker = asker; _regions = regions; _json = json; }

        public object Run(object src)
        {
            var asm = src.GetType().Assembly;
            // the asker's own attachment loader over its own atlases, as GetSkeletonData made one (a lazy skin is read later with it)
            var atl = ((Field(_asker, "atlasAssets") as Array)?.Cast<object>() ?? Enumerable.Empty<object>()).Where(x => x is UnityEngine.Object o && o)
                .Select(x => x.GetType().GetMethod("GetAtlas", Type.EmptyTypes).Invoke(x, null)).Where(x => x != null).ToArray();
            var atlasT = asm.GetType("Spine.Atlas", true); var arr = Array.CreateInstance(atlasT, atl.Length); for (int i = 0; i < atl.Length; i++) arr.SetValue(atl[i], i);
            _loader = atl.Length > 0 ? Activator.CreateInstance(asm.GetType("Spine.AtlasAttachmentLoader", true), new object[] { arr }) : Activator.CreateInstance(asm.GetType("Spine.Unity.RegionlessAttachmentLoader", true));
            _record = Shepherd.Engine.Native.Objects.Get(_json)?.Get("__bytes");   // the asker's own skeleton file record (its lazy skins are read again from it)
            if (_record is not (byte[] or Assets.PackAssets.PackBytes)) throw new InvalidOperationException("the asker's skeleton file has no readable record");
            Expect(src, "name", "bones", "slots", "skins", "defaultSkin", "events", "animations", "ikConstraints", "transformConstraints", "pathConstraints", "x", "y", "width", "height", "version", "hash", "fps", "imagesPath", "audioPath", "animationsCache");
            var d = Clone(src); _data = d;
            var memo = (IDictionary)Field(src, "animationsCache");
            Set(d, "animationsCache", Activator.CreateInstance(memo.GetType(), memo.GetType().GetProperty("Comparer").GetValue(memo)));   // its own name memo, empty as after a parse
            foreach (var f in new[] { "bones", "slots", "events", "ikConstraints", "transformConstraints", "pathConstraints" })   // its own data objects, in list order
            {
                var l = Field(src, f);
                Set(d, f, l == null ? null : List(l, (Array)Field(l, "Items"), (int)Field(l, "Count"), Data));
            }
            var sn = _sn;
            Set(d, "skins", List(Field(src, "skins"), sn.Items, sn.Count, Skin));
            Set(d, "defaultSkin", sn.Default == null ? null : Skin(sn.Default));
            var an = Field(src, "animations");
            Set(d, "animations", List(an, (Array)Field(an, "Items"), (int)Field(an, "Count"), Animation));
            return d;
        }

        /// <summary>A bone / slot / event / constraint data object: the asker's own, its references to other data objects (a bone's parent, a
        /// slot's bone, a constraint's bones and target) the asker's own too; numbers, strings, enums as they are.</summary>
        object Data(object o)
        {
            if (o == null) return null;
            if (_map.TryGetValue(o, out var m)) return m;
#if !SHEPHERD_EBOOT
            if (TestShareData) return o;   // the pose test's negative control: the 3d51b69 sharing (Mac only)
#endif
            var c = Clone(o);
            foreach (var step in DataPlan(o.GetType()))
            {
                var v = step.F.GetValue(o);
                if (step.K == 3) step.F.SetValue(c, Data(v));
                else if (v != null) step.F.SetValue(c, List(v, (Array)Field(v, "Items"), (int)Field(v, "Count"), Data));   // K 4: ExposedList<a data kind>
            }
            return c;
        }

        object Clone(object o) { var c = MemberwiseCloneM.Invoke(o, null); _map[o] = c; _n++; return c; }
        static readonly MethodInfo MemberwiseCloneM = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>A copy of an ExposedList&lt;T&gt; (its count, capacity and version as they were) holding <paramref name="items"/>, each mapped.</summary>
        object List(object list, Array items, int count, Func<object, object> map)
        {
            var c = Clone(list); var src = (Array)Field(list, "Items");
            if (src.Length == 0 && count == 0) return c;   // ExposedList's shared empty array (every new list starts on it): kept, as a parse leaves it
            var a = Array.CreateInstance(src.GetType().GetElementType(), Math.Max(src.Length, items.Length));
            for (int i = 0; i < items.Length && i < a.Length; i++) { var v = items.GetValue(i); a.SetValue(i < count && v != null && map != null ? map(v) : v, i); }
            Set(c, "Items", a); Set(c, "Count", count); return c;
        }

        IdMap _skinIndex;
        object Skin(object s)
        {
            if (_map.TryGetValue(s, out var m)) return m;
            if (_skinIndex == null) { _skinIndex = new IdMap(); for (int k = _sn.Count - 1; k >= 0; k--) if (_sn.Items[k] != null) _skinIndex[_sn.Items[k]] = k; }   // (the first index of a skin listed twice)
            if (!_skinIndex.TryGetValue(s, out var io)) throw new InvalidOperationException("a skin outside the first parse's skins list");
            int i = (int)io;
            Expect(s, "name", "attachments", "bones", "constraints", "<Shepherd>lazy", "<Shepherd>was");
            var c = Clone(s);
            var dict = (IDictionary)Field(s, "attachments");
            Set(c, "<Shepherd>lazy", null);   // (while it is filled: SetAttachment reads the dictionary through the lazy-skin check)
            Set(c, "attachments", Activator.CreateInstance(dict.GetType(), dict.GetType().GetProperty("Comparer").GetValue(dict)));
            if (_sn.EAtt[i] is { } at)   // the entries in the order the parse made them, through the skin's own SetAttachment (the reader's call)
            {
                var set = SetAttachmentOf(c.GetType());
                var args = new object[3];
                for (int k = 0; k < at.Length; k++) { args[0] = _sn.ESlot[i][k]; args[1] = _sn.EName[i][k]; args[2] = Attachment(at[k]); set.Invoke(c, args); }
            }
            Set(c, "bones", ListOf(Field(s, "bones"), _sn.Bones[i], _sn.NBones[i], _sn.LBones[i], _sn.VBones[i]));
            Set(c, "constraints", ListOf(Field(s, "constraints"), _sn.Cons[i], _sn.NCons[i], _sn.LCons[i], _sn.VCons[i]));
            Set(c, "<Shepherd>lazy", _sn.Lazy[i] == null ? null : Lazy(_sn.Lazy[i]));
            Set(c, "<Shepherd>was", _sn.Was[i]);
            return c;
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

        /// <summary>A copy of a skin's bones / constraints list as the snapshot has it: its items, count, capacity and version; an empty one on the
        /// list type's shared empty array, as a new list is.</summary>
        object ListOf(object list, object[] items, int count, int capacity, int version)
        {
            var c = Clone(list);
            if (capacity == 0) Set(c, "Items", list.GetType().GetField("EmptyArray", BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(null) ?? Field(list, "Items"));
            else { var a = Array.CreateInstance(((Array)Field(list, "Items")).GetType().GetElementType(), capacity); for (int k = 0; k < count; k++) a.SetValue(Data(items[k]), k); Set(c, "Items", a); }   // (the asker's own bone / constraint data)
            Set(c, "Count", count); if (FI(list.GetType(), "version") != null) Set(c, "version", version);
            return c;
        }

        /// <summary>The reader a waiting skin of the copy is read again with: the first parse's SkeletonBinary cloned (its scale) over the asker's
        /// own attachment loader, with its own (empty) linked-mesh list -- nothing of the first asset's loader, atlases or materials.</summary>
        object Binary(object b)
        {
            if (b == null) return null;
            if (_map.TryGetValue(b, out var m)) return m;
            Expect(b, "attachmentLoader", "linkedMeshes", "<Scale>k__BackingField");
            var lm = Field(b, "linkedMeshes");
            var c = Clone(b);
            Set(c, "attachmentLoader", _loader); Set(c, "linkedMeshes", Activator.CreateInstance(lm.GetType()));
            return c;
        }

        object Lazy(object l)
        {
            if (_map.TryGetValue(l, out var m)) return m;
            Expect(l, "binary", "data", "strings", "nonessential", "count", "token", "slots", "loading", "real", "ids");
            var c = Clone(l);
            Set(c, "data", _data); Set(c, "real", _loader); Set(c, "loading", false);
            Set(c, "binary", Binary(Field(l, "binary")));
            Set(c, "token", SpineLazySkins.TokenOn(Field(l, "token"), _record, ((UnityEngine.Object)_asker).name));   // the same section of the asker's own file record
            var ids = Field(l, "ids");
            if (ids != null)
            {
                var src = (Array)Field(ids, "Items"); int n = (int)Field(ids, "Count"); var a = (int[])src.Clone();
                for (int i = 0; i < n; i++) a[i] = Shift(a[i]);
                var ci = Clone(ids); Set(ci, "Items", a); Set(c, "ids", ci);
            }
            return c;
        }

        int Shift(int id) => (int)(((((uint)id >> 11) + (uint)_shift) & 0xFFFF) << 11);   // VertexAttachment: id = (nextID++ & 0xFFFF) << 11

        object Attachment(object a)
        {
            if (a == null) return null;
            if (_map.TryGetValue(a, out var m)) return m;
            var c = Clone(a);
            foreach (var step in Plan(a.GetType()))
            {
                var f = step.F; var v = f.GetValue(a);
                switch (step.K)
                {
                    case 0: f.SetValue(c, Shift((int)v)); break;                                     // VertexAttachment.id
                    case 1: f.SetValue(c, Attachment(v)); break;                                     // deformAttachment / parentMesh
                    case 2:                                                                          // the region it is drawn from
                        if (v == null) break;
                        if (!_regions.TryGetValue(v, out var reg)) throw new InvalidOperationException("an attachment drawn from outside the first asset's atlases");
                        f.SetValue(c, reg); break;
                    case 3: f.SetValue(c, Data(v)); break;                                           // a clipping end slot (and any bone / slot data): the asker's own
                }
            }
            return c;
        }

        object Animation(object an)
        {
            if (_map.TryGetValue(an, out var m)) return m;
            Expect(an, "name", "timelines", "timelineIds", "duration");
            var c = Clone(an);
            var tl = Field(an, "timelines");
            var nl = List(tl, (Array)Field(tl, "Items"), (int)Field(tl, "Count"), Timeline);
            Set(c, "timelines", nl);
            // the ids its constructor collects, from its own timelines (a deform timeline's id holds its attachment's id)
            // (through reflection: no HashSet<int> instantiation compiled into the engine's image)
            var hst = Field(an, "timelineIds").GetType(); var hs = Activator.CreateInstance(hst); var add = hst.GetMethod("Add"); var one = new object[1];
            var items = (Array)Field(nl, "Items"); int n = (int)Field(nl, "Count");
            for (int i = 0; i < n; i++) { one[0] = PropertyId(items.GetValue(i)); add.Invoke(hs, one); }
            Set(c, "timelineIds", hs);
            return c;
        }

        object Timeline(object t)
        {
            var k = t.GetType().Name;
            if (k == "EventTimeline")   // the events it fires carry their EventData: the asker's own events and data
            {
#if !SHEPHERD_EBOOT
                if (TestShareData) return t;
#endif
                if (_map.TryGetValue(t, out var me)) return me;
                Expect(t, "frames", "events");
                var c = Clone(t); var ev = (Array)Field(t, "events");
                if (ev != null) { var a = Array.CreateInstance(ev.GetType().GetElementType(), ev.Length); for (int i = 0; i < ev.Length; i++) a.SetValue(Event(ev.GetValue(i)), i); Set(c, "events", a); }
                return c;
            }
            if (k != "DeformTimeline") return t;   // the other timelines hold numbers, indices and names only: shared
            if (_map.TryGetValue(t, out var m)) return m;
            Expect(t, "slotIndex", "attachment", "frames", "frameVertices", "curves");
            var d = Clone(t); Set(d, "attachment", Attachment(Field(t, "attachment"))); return d;
        }

        object Event(object e)
        {
            if (e == null) return null;
            if (_map.TryGetValue(e, out var m)) return m;
            Expect(e, "data", "time", "intValue", "floatValue", "stringValue", "volume", "balance");
            var c = Clone(e); Set(c, "data", Data(Field(e, "data"))); return c;
        }
    }

    /// <summary>A bone / slot / event / constraint data kind (by its spine-unity name; constraint data by its base ConstraintData).</summary>
    static bool IsDataKind(Type t)
    {
        if (t == null || t.IsValueType || t == typeof(string)) return false;
        if (t.Name is "BoneData" or "SlotData" or "EventData") return true;
        for (var b = t; b != null && b != typeof(object); b = b.BaseType) if (b.Name == "ConstraintData") return true;
        return false;
    }
    /// <summary>A data kind's fields the copy rewrites: 3 = another data object, 4 = an ExposedList of data objects. Numbers, enums, strings and
    /// arrays stay as cloned; any other reference refuses the copy (made once per type).</summary>
    static readonly Dictionary<Type, List<Step>> _dataPlans = new();
    static List<Step> DataPlan(Type t0)
    {
        lock (_dataPlans) if (_dataPlans.TryGetValue(t0, out var p0)) return p0;
        var p = new List<Step>();
        for (var t = t0; t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var ft = f.FieldType;
                if (IsDataKind(ft)) p.Add(new Step { F = f, K = 3 });
                else if (ft.IsGenericType && ft.Name == "ExposedList`1" && IsDataKind(ft.GetGenericArguments()[0])) p.Add(new Step { F = f, K = 4 });
                else if (ft.IsValueType || ft == typeof(string) || ft.IsArray) continue;
                else throw new InvalidOperationException($"{t.Name}.{f.Name} ({ft.Name}) is not a field this copy knows");
            }
        lock (_dataPlans) _dataPlans[t0] = p;
        return p;
    }

    static readonly HashSet<Type> _expected = new();
    static void Expect(object o, params string[] known)
    {
        var t0 = o.GetType();
        lock (_expected) if (_expected.Contains(t0)) return;   // checked once per type
        for (var t = t0; t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                if (Array.IndexOf(known, f.Name) < 0) throw new InvalidOperationException($"{t.Name}.{f.Name} is not a field this copy knows");
        lock (_expected) _expected.Add(t0);
    }

    /// <summary>An attachment type's fields the copy rewrites: 0 = the vertex attachment id, 1 = another attachment (deform / parent mesh), 2 = the
    /// region it is drawn from, 3 = slot / bone data (a clipping attachment's end slot: the asker's own). Everything else MemberwiseClone already
    /// copied: numbers, strings, arrays (shared by the read-time array sharing too). A reference field of any other type refuses the copy (made
    /// once per type).</summary>
    sealed class Step { public FieldInfo F; public int K; }   // (a class, not a value tuple: no value-type generic in the engine's image)
    static readonly Dictionary<Type, List<Step>> _plans = new();
    static List<Step> Plan(Type t0)
    {
        lock (_plans) if (_plans.TryGetValue(t0, out var p0)) return p0;
        var p = new List<Step>();
        for (var t = t0; t != null && t != typeof(object); t = t.BaseType)
            foreach (var f in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                var ft = f.FieldType;
                if (f.Name == "id" && t.Name == "VertexAttachment") p.Add(new Step { F = f, K = 0 });
                else if (f.Name is "deformAttachment" or "parentMesh") p.Add(new Step { F = f, K = 1 });
                else if (f.Name == "<RendererObject>k__BackingField") p.Add(new Step { F = f, K = 2 });
                else if (IsDataKind(ft)) p.Add(new Step { F = f, K = 3 });
                else if (ft.IsValueType || ft == typeof(string) || ft.IsArray) continue;
                else throw new InvalidOperationException($"{t.Name}.{f.Name} ({ft.Name}) is not a field this copy knows");
            }
        lock (_plans) _plans[t0] = p;
        return p;
    }
    static readonly Dictionary<Type, PropertyInfo> _propertyId = new();
    static object PropertyId(object timeline)
    {
        var t = timeline.GetType(); PropertyInfo pi;
        lock (_propertyId) if (!_propertyId.TryGetValue(t, out pi)) _propertyId[t] = pi = t.GetProperty("PropertyId");
        return pi.GetValue(timeline);
    }

    // ---- input comparison ----
    static string Src(object u) => Objects.Get(u) is { } r ? $"{(r.SourceFile as Shepherd.Assets.SerializedFile)?.Name ?? "(runtime)"}#{r.PathId}" : "(no record)";
    static readonly Dictionary<Type, Dictionary<string, FieldInfo>> _fields = new();   // (no value-tuple key: no new value-type generic in the engine's image)
    static FieldInfo FI(Type t0, string name)
    {
        lock (_fields)
        {
            if (!_fields.TryGetValue(t0, out var byName)) _fields[t0] = byName = new Dictionary<string, FieldInfo>();
            if (byName.TryGetValue(name, out var fi)) return fi;
            for (var t = t0; t != null && fi == null; t = t.BaseType) fi = t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            return byName[name] = fi;
        }
    }
    static object Field(object o, string name) => o == null ? null : FI(o.GetType(), name)?.GetValue(o);
    static void Set(object o, string name, object v) => (FI(o.GetType(), name) ?? throw new MissingFieldException(o.GetType().Name, name)).SetValue(o, v);
    static bool HasModifier(object asset)
    {
        if (Field(asset, "skeletonDataModifiers") is not IEnumerable mods) return false;
        foreach (var m in mods) if (m is UnityEngine.Object mo ? mo : m != null) return true;   // a destroyed / missing reference is skipped by GetSkeletonData too
        return false;
    }
    static int BytesLen(UnityEngine.TextAsset t) => Objects.Get(t)?.Get("__bytes") switch { byte[] b => b.Length, Assets.PackAssets.PackBytes pb => pb.Length, _ => -1 };

    /// <summary>Kit 14.2 spine (d) (vita/notes/kit14-2-spine.md): the byte check reads each pack record in long runs straight off the card.
    /// 14.1 compared the two records 8 KiB at a time in turn through the pack's read-ahead windows: on the Vita's three 128 KiB windows the
    /// two records' data windows and their headers' windows evicted each other, so every 8 KiB pair cost four window fills (DEVICE, kit 14.1
    /// STEP 1: a pair of 20 MiB skeleton files took 150 s and ~10,000 card reads of 128 KiB for a 40 MiB compare). Now each record is read in
    /// runs of <see cref="RunBytes"/> (default 512 KiB, the pack reader's largest card request; anything over half a window takes the reader's
    /// direct path and fills no window) into one native buffer pair made once per check and freed after it (malloc, newlib on the Vita, as
    /// the pack's texture uploads do: no large object in the GC's heap, no hole left in the pool it shares with newlib). The bytes compared
    /// and every answer are the same, byte for byte; a refusal names the same first 8 KiB as 14.1's. SHEPHERD_K142_SPINECMP=0 = 14.1's
    /// compare; SHEPHERD_K142_SPINECMP_KB=&lt;n&gt; the run (72..4,096 KiB, rounded up to 8 KiB). If the buffers cannot be had the check runs as 14.1.</summary>
    static readonly string CmpSetting = (Environment.GetEnvironmentVariable("SHEPHERD_K142_SPINECMP") ?? "").Trim().ToLowerInvariant();
    public static readonly bool LongRuns = CmpSetting is not ("0" or "off");
    static readonly int RunBytes = (((int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K142_SPINECMP_KB"), out var rkb) && rkb >= 72 && rkb <= 4096 ? rkb : 512) << 10) + 8191) & ~8191;
    static int RunFor() => Math.Max(RunBytes, ((Shepherd.Assets.PackReader.WindowSize / 2 + 1) + 8191) & ~8191);   // (past half a window: no window filled)
    /// <summary>The pack's card reads so far (the check's own reads are logged: the device's evidence that the windows no longer thrash). The
    /// chunked pack (shepherd.pk2) counts its card reads itself (its reading thread's + its decode-ahead worker's); its Reads also counts each
    /// long run once more (ReadRawInto's own count), so it is not used there.</summary>
    static long CardReads() => Assets.PackAssets.Reader is not { } r ? 0 : r.IsChunked ? r.V2CardReads + r.V2WorkerReads : r.Reads;
    /// <summary>How the check's reads went, for its log line: the version-1 pack's read windows or the chunked pack's pages, or long runs.</summary>
    static string ReadsHow() => (Assets.PackAssets.Reader?.IsChunked ?? false)
        ? (LongRuns ? $" in runs of {RunFor() / 1024:N0} KiB (chunked pack: whole chunks decoded straight in)" : " through the chunked pack's pages")
        : (LongRuns ? $" in runs of {RunFor() / 1024:N0} KiB" : " through the read windows");
    public static string CompareLine() => LongRuns
        ? $"; byte checks in runs of {RunFor() / 1024:N0} KiB straight off the card into a native buffer pair (kit 14.2; SHEPHERD_K142_SPINECMP=0 = 14.1's 8 KiB through the read windows)"
        : "; byte checks 8 KiB at a time through the read windows (SHEPHERD_K142_SPINECMP=0: 14.1's compare)";

    /// <summary>null = the same bytes; else why not. Pack records are compared in long runs off the card (<see cref="LongRuns"/>), or with the
    /// switch off 8 KiB at a time in two stack buffers served from the pack's read-ahead windows (14.1); never as whole arrays and with no heap
    /// buffer: a big temporary in the GC's large-object space leaves a hole in the pool the GC shares with newlib when it is freed.</summary>
    static string SameBytes(UnityEngine.TextAsset a, UnityEngine.TextAsset b, string what)
    {
        if (ReferenceEquals(a, b)) return null;
        object sa = Objects.Get(a)?.Get("__bytes"), sb = Objects.Get(b)?.Get("__bytes");
        int la = sa switch { byte[] x => x.Length, Assets.PackAssets.PackBytes p => p.Length, _ => -1 }, lb = sb switch { byte[] x => x.Length, Assets.PackAssets.PackBytes p => p.Length, _ => -1 };
        if (la < 0 || lb < 0) return what + "'s bytes are not readable here";
        if (la != lb) return what + $" differs in length ({la:N0} vs {lb:N0} B)";
        int flip = -1;
#if !SHEPHERD_EBOOT
        flip = what == "the skeleton file" ? FlipSkel : what.StartsWith("atlas", StringComparison.Ordinal) ? FlipAtlas : -1;   // the negative controls (Mac only)
        if (flip < 0)
#endif
        if (sa is Assets.PackAssets.PackBytes pa0 && pa0.SameRecord(sb as Assets.PackAssets.PackBytes)) return null;
        if (LongRuns && (sa is Assets.PackAssets.PackBytes || sb is Assets.PackAssets.PackBytes) && SameBytesRuns(sa, sb, la, what, flip, out var why)) return why;
        const int Chunk = 8 << 10; Span<byte> ba = stackalloc byte[Chunk], bb = stackalloc byte[Chunk];
        for (int at = 0; at < la; at += Chunk)
        {
            int n = Math.Min(Chunk, la - at);
            ReadOnlySpan<byte> x = sa is byte[] xa ? xa.AsSpan(at, n) : Fill(sa, at, ba[..n]), y = sb is byte[] ya ? ya.AsSpan(at, n) : Fill(sb, at, bb[..n]);
            if (x.Length != n || y.Length != n) return what + " could not be read in full";
#if !SHEPHERD_EBOOT
            if (flip >= at && flip < at + n) { if (sb is byte[]) y.CopyTo(bb); bb[flip - at] ^= 1; y = bb[..n]; }   // one bit of the asker's bytes flipped in the comparison
#endif
            if (!x.SequenceEqual(y)) return what + $" differs (first in the 8 KiB at {at:N0})";
        }
        return null;
    }
#if !SHEPHERD_EBOOT
    /// <summary>Mac-only negative controls, one input check each (the asker must then parse its own, the refusal naming the check):
    /// SHEPHERD_SPINE_ONCE_TEST_BREAK= skel:&lt;offset&gt; (one bit of the asker's skeleton file flipped in the byte compare; the older
    /// SHEPHERD_SPINE_ONCE_TEST_FLIP=&lt;offset&gt; is the same) | atlas:&lt;offset&gt; (one bit of its atlas text) | page:&lt;k&gt;:&lt;field&gt; (one field of
    /// its atlas page k, as the page / region compare sees it: a float's low bit, an int's low bit, a bool, an enum's low bit, a string or an
    /// int[] changed, a null array made one of length 1) | region:&lt;k&gt;:&lt;field&gt; (the same for region k) | regionpage:&lt;k&gt; (region k on
    /// another page) | scale (its scale's low bit) | binary (JSON for binary) | modifier (as if it had a modifier).</summary>
    static readonly string[] Break = (Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_TEST_BREAK") ?? "").Split(':');
    static string BreakKind => Break[0];
    static int BreakInt(int i) => Break.Length > i && int.TryParse(Break[i], out var v) ? v : -1;
    static string BreakStr(int i) => Break.Length > i ? Break[i] : null;
    static readonly int FlipSkel = BreakKind == "skel" ? BreakInt(1) : int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_TEST_FLIP"), out var fa) ? fa : -1;
    static readonly int FlipAtlas = BreakKind == "atlas" ? BreakInt(1) : -1;
    /// <summary>Mac-only: the value the asker "has" for a perturbed field (the compare must find it differs).</summary>
    static object Perturb(object v, Type ft) => v switch
    {
        float f => BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(f) ^ 1),
        int i => i ^ 1,
        bool b => !b,
        string s => s + "\u0001",
        int[] a => a.Length == 0 ? new[] { 1 } : a.Select((e, k) => k == 0 ? e ^ 1 : e).ToArray(),
        float[] a => a.Length == 0 ? new[] { 1f } : a.Select((e, k) => k == 0 ? BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(e) ^ 1) : e).ToArray(),
        Enum e => Enum.ToObject(e.GetType(), Convert.ToInt64(e) ^ 1),
        null when ft == typeof(string) => "\u0001",
        null when ft == typeof(int[]) => new int[1],
        null when ft == typeof(float[]) => new float[1],
        _ => throw new InvalidOperationException($"no perturbation for a {ft.Name}"),
    };
    /// <summary>SHEPHERD_SPINE_ONCE_TEST_SHAREDATA=1 (Mac only, the pose test's negative control): the copy shares the first asset's bone / slot /
    /// event / constraint data and event timelines, as 3d51b69 did.</summary>
    static readonly bool TestShareData = Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_TEST_SHAREDATA") == "1";
    /// <summary>SHEPHERD_SPINE_ONCE_TEST_RACE=1 (Mac only): while the copy runs, another thread builds vertex attachments one by one (ids from the
    /// shared counter, as a skeleton read or an attachment Copy on another thread would); checked: none of its ids is in the copy's block and
    /// the counter ends at the block's end + the builder's count; the counter is then set back by that count (later ids as without the test).
    /// =old (the negative control): the copy's block is not reserved until the copy is done (3d51b69's order): the builder's first id collides.</summary>
    static readonly string TestRace = Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_TEST_RACE") is "1" or "old" ? Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_TEST_RACE") : null;
    sealed class Racer
    {
        readonly Thread _t; volatile bool _stop; readonly List<int> _ids = new(); readonly IdCounter _old; readonly int _b0, _n; Exception _err;
        Racer(Assembly spine, IdCounter old, int b0, int n)
        {
            _old = old; _b0 = b0; _n = n;
            var meshT = spine.GetType("Spine.MeshAttachment", true); var idF = FI(meshT, "id");
            if (old != null) old.GiveBack(b0, n);   // =old: the block taken back before the copy starts (3d51b69 moved the counter after the copy)
            _t = new Thread(() =>
            {
                try { do { var m = Activator.CreateInstance(meshT, "race"); lock (_ids) _ids.Add((int)(((uint)(int)idF.GetValue(m)) >> 11)); Thread.Sleep(1); } while (!_stop); }
                catch (Exception e) { _err = e; }
            }) { IsBackground = true, Name = "spineonce-race" };
            _t.Start();
        }
        public static Racer Start(Assembly spine, IdCounter old, int b0, int n) => new(spine, old, b0, n);
        public void Finish(IdCounter ctr)
        {
            _stop = true; _t.Join();
            int k; int[] ids; lock (_ids) { ids = _ids.ToArray(); k = ids.Length; }
            if (_old != null) _old.Reserve(_n);   // =old: the counter moved by the block after the copy, as 3d51b69 did
            int end = ctr.Read(), inBlock = ids.Count(x => ((x - (_b0 & 0xFFFF)) & 0xFFFF) < _n);
            bool ok = _err == null && inBlock == 0 && end == unchecked(_b0 + _n + k);
            bool back = ctr.MoveIf(end, -k);
            Log.Info($"[spineonce] TEST race{(_old != null ? " (negative control: no reservation)" : "")}: {k} vertex attachment(s) built on another thread during the copy, ids {(k > 0 ? ids.Min() + ".." + ids.Max() : "-")} (mod 65,536); the copy's block {_b0 & 0xFFFF:N0}..{(_b0 + _n - 1) & 0xFFFF:N0}: {inBlock} of them inside it; the counter {end:N0} (want {_b0 + _n + k:N0}){(_err != null ? "; builder failed: " + _err.Message : "")} -> {(ok ? "PASS" : "FAIL")}; the counter set back by {k}: {(back ? "yes" : "NO")}");
        }
    }
#endif
    static ReadOnlySpan<byte> Fill(object src, int at, Span<byte> buf)
    {
        var p = (Assets.PackAssets.PackBytes)src; int got = 0, n = buf.Length;
        while (got < n) { int k = p.ReadInto(at + got, buf[got..]); if (k <= 0) break; got += k; }
        return buf[..got];
    }

    /// <summary>Kit 14.2 spine (d): <see cref="SameBytes"/> in long runs (<see cref="LongRuns"/>): each pack side read run by run into its half of
    /// one native buffer pair (a byte[] side is compared in place), the runs compared; on a difference the first differing 8 KiB is named, as
    /// 14.1's check named it. False = not run (no buffers): the caller then compares as 14.1 did.</summary>
    static unsafe bool SameBytesRuns(object sa, object sb, int len, string what, int flip, out string why)
    {
        why = null;
        const int Chunk = 8 << 10;
        int run = RunFor();
        bool pka = sa is Assets.PackAssets.PackBytes, pkb = sb is Assets.PackAssets.PackBytes;
        IntPtr ma = IntPtr.Zero, mb = IntPtr.Zero;
        try
        {
            try
            {
                if (pka) ma = Marshal.AllocHGlobal(run);
                if (pkb || flip >= 0) mb = Marshal.AllocHGlobal(run);
            }
            catch (OutOfMemoryException) { return false; }
            for (int at = 0; at < len; at += run)
            {
                int n = Math.Min(run, len - at);
                ReadOnlySpan<byte> x = pka ? Fill(sa, at, new Span<byte>((void*)ma, n)) : ((byte[])sa).AsSpan(at, n);
                ReadOnlySpan<byte> y = pkb ? Fill(sb, at, new Span<byte>((void*)mb, n)) : ((byte[])sb).AsSpan(at, n);
                if (x.Length != n || y.Length != n) { why = what + " could not be read in full"; return true; }
#if !SHEPHERD_EBOOT
                if (flip >= at && flip < at + n) { var yb = new Span<byte>((void*)mb, n); if (!pkb) y.CopyTo(yb); yb[flip - at] ^= 1; y = yb; }   // one bit of the asker's bytes flipped in the comparison
#endif
                if (x.SequenceEqual(y)) continue;
                for (int k = 0; k < n; k += Chunk)
                {
                    int m = Math.Min(Chunk, n - k);
                    if (!x.Slice(k, m).SequenceEqual(y.Slice(k, m))) { why = what + $" differs (first in the 8 KiB at {at + k:N0})"; return true; }
                }
            }
            return true;
        }
        finally { if (ma != IntPtr.Zero) Marshal.FreeHGlobal(ma); if (mb != IntPtr.Zero) Marshal.FreeHGlobal(mb); }
    }

    /// <summary>An identity map in 256 small dictionaries: none of its arrays reaches the GC's large-object size (8,000 B) for the ~16,000
    /// objects of one copy (one dictionary's arrays would: ~0.5 MiB of large temporaries, holes in the shared pool once freed).</summary>
    sealed class IdMap
    {
        readonly Dictionary<object, object>[] _d = new Dictionary<object, object>[256];
        static int Slot(object k) { int h = System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(k); return (h ^ (h >> 8) ^ (h >> 16)) & 255; }
        public bool TryGetValue(object k, out object v) { var d = _d[Slot(k)]; if (d != null) return d.TryGetValue(k, out v); v = null; return false; }
        public object this[object k] { set { int i = Slot(k); (_d[i] ??= new Dictionary<object, object>(ReferenceEqualityComparer.Instance))[k] = value; } }
    }

    /// <summary>The atlases pair by pair: the same type, the atlas text byte for byte, and the parsed pages and regions (what the attachment loader
    /// reads into an attachment) equal in every field but the page's renderer object (each asset's own material) -- regions paired in order
    /// into <paramref name="pairs"/> (the copy draws every attachment from its own asset's region).</summary>
    static string SameAtlases(object[] a, object[] b, IdMap pairs)
    {
        var la = a.Where(x => x is UnityEngine.Object o && o).ToArray(); var lb = b.Where(x => x is UnityEngine.Object o && o).ToArray();
        if (la.Length != lb.Length) return $"its {lb.Length} atlas asset(s) are not the {la.Length} of the first";
        for (int i = 0; i < la.Length; i++)
        {
            var x = la[i]; var y = lb[i];
            if (x.GetType() != y.GetType()) return $"atlas {i} is a different atlas type";
            if (ReferenceEquals(x, y)) { if (Regions(x) is { } same) foreach (var r in same) pairs[r] = r; continue; }
            if (Field(x, "atlasFile") is not UnityEngine.TextAsset tx || Field(y, "atlasFile") is not UnityEngine.TextAsset ty) return $"atlas {i} has no atlas text";
            if (SameBytes(tx, ty, $"atlas {i}'s text") is { } why) return why;
            var ax = x.GetType().GetMethod("GetAtlas", Type.EmptyTypes)?.Invoke(x, null); var ay = y.GetType().GetMethod("GetAtlas", Type.EmptyTypes)?.Invoke(y, null);
            if (ax == null || ay == null) return $"atlas {i} did not load";
            var px = (IList)Field(ax, "pages"); var py = (IList)Field(ay, "pages");
            if (px.Count != py.Count) return $"atlas {i}'s pages differ in number";
            string pp = null, pr = null; int pk = -1, rk = -1, rpk = -1;
#if !SHEPHERD_EBOOT
            if (BreakKind == "page") { pk = BreakInt(1); pp = BreakStr(2); } else if (BreakKind == "region") { rk = BreakInt(1); pr = BreakStr(2); } else if (BreakKind == "regionpage") rpk = BreakInt(1);
#endif
            for (int k = 0; k < px.Count; k++) if (Diff(px[k], py[k], "rendererObject", k == pk ? pp : null) is { } f) return $"atlas {i}'s page {k} differs ({f})";
            var rx = (IList)Field(ax, "regions"); var ry = (IList)Field(ay, "regions");
            if (rx.Count != ry.Count) return $"atlas {i}'s regions differ in number";
            for (int k = 0; k < rx.Count; k++)
            {
                if (Diff(rx[k], ry[k], "page", k == rk ? pr : null) is { } f) return $"atlas {i}'s region {k} differs ({f})";
                if (px.IndexOf(Field(rx[k], "page")) != py.IndexOf(Field(ry[k], "page")) + (k == rpk ? 1 : 0)) return $"atlas {i}'s region {k} is on another page";
                pairs[rx[k]] = ry[k];
            }
        }
        return null;
    }
    static IList Regions(object atlasAsset) => atlasAsset.GetType().GetMethod("GetAtlas", Type.EmptyTypes)?.Invoke(atlasAsset, null) is { } at ? (IList)Field(at, "regions") : null;
    /// <summary>The first field (other than <paramref name="skip"/>) whose values differ: numbers by their bits, strings, enums, int / float arrays.</summary>
    static readonly Dictionary<Type, FieldInfo[]> _diffFields = new();
    static FieldInfo[] DiffFields(Type t0)
    {
        lock (_diffFields)
        {
            if (_diffFields.TryGetValue(t0, out var fs)) return fs;
            var l = new List<FieldInfo>();
            for (var t = t0; t != null && t != typeof(object); t = t.BaseType) l.AddRange(t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
            return _diffFields[t0] = l.ToArray();
        }
    }
    static string Diff(object x, object y, string skip, string perturb = null)
    {
        if (x.GetType() != y.GetType()) return "(type)";
        foreach (var f in DiffFields(x.GetType()))
        {
            if (f.Name == skip) continue;
            object a = f.GetValue(x), b = f.GetValue(y);
#if !SHEPHERD_EBOOT
            if (perturb != null && f.Name == perturb) b = Perturb(b, f.FieldType);   // the negative controls (Mac only)
#endif
            bool same = (a, b) switch
            {
                (null, null) => true,
                (float p, float q) => BitConverter.SingleToInt32Bits(p) == BitConverter.SingleToInt32Bits(q),
                (string p, string q) => p == q,
                (int[] p, int[] q) => p.AsSpan().SequenceEqual(q),
                (float[] p, float[] q) => System.Runtime.InteropServices.MemoryMarshal.AsBytes(p.AsSpan()).SequenceEqual(System.Runtime.InteropServices.MemoryMarshal.AsBytes(q.AsSpan())),
                _ when a != null && b != null && (a.GetType().IsPrimitive || a.GetType().IsEnum) => a.Equals(b),
                _ => false,
            };
            if (!same) return f.Name;
        }
        return null;
    }
}
