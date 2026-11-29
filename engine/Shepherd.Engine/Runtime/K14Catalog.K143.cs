#if !SHEPHERD_NO_K14SMALL
using System.Collections;
using System.Reflection;
using Microsoft.Win32.SafeHandles;
namespace Shepherd.Engine.Runtime;

/// <summary>Device kit 14.3, track boot (vita/notes/kit14-3-boot.md, "the first frame's long call pre-built"): the compact catalog of kit #14 loaded from a file made
/// beside the pack instead of built at boot. Building it is one long call inside the game's first frame (the reader's walk + four calls into the game's own code per
/// entry, in interpreted code on the device); what it produces depends on the catalog's data alone, except the few things only the running system can make.
///
/// The file (owner-local, never in git: it holds the catalog's key text) = the store's arrays after a Read on the pack builder's machine, exactly as Read left them
/// (the buckets, references, key text, the lookup table, the entry rows), the text of every internal id that depends on the data alone, the resource types' names, and
/// the reader's own plan (opaque here). At load: the identity is checked first (a hash of every input string, their counts, the modules the game's pieces live in,
/// this file's and the reader's revisions; every section's hash as it is read) -- any mismatch = the catalog is built here as before, with nothing changed. Then the
/// reader's Replay runs what Read does at load that has an effect, in Read's order (the provider names, the non-text keys' objects, every entry's data object, the ids
/// only this system can make, each resource type's first lookup), and the store closes exactly as Read's: the id text store is made by the same Add rule in the same
/// class order (a file id through AddFrom = Add of its text), the type table by the same EntryType calls. A refusal after Replay began = built here by Read (its
/// effects then ran twice: never seen, logged as a WARN).
///
/// Switches (env file): SHEPHERD_K143_CATBAKE=1 (default with the compact catalog on) | 0 = built here (kit 14.2; also SHEPHERD_K143_BOOT=0) | check = loaded from
/// the file AND built here, the two stores compared field by field (test: the effects run twice); SHEPHERD_K143_CATBAKE_FILE=&lt;file&gt; (default: the pack's folder /
/// shepherd.catbake); SHEPHERD_K143_CATPROF=1 = the calls into the game timed (the split's line). Pack builder only (not in the eboot):
/// SHEPHERD_K143_CATBAKE_OUT=&lt;file&gt; writes the file after a Read. Test only, with check: SHEPHERD_K143_CATBAKE_NEGCTL=1..7 changes one value of the loaded
/// store (an entry's dependency hash, a reference, a key's text byte, an id's text byte, an entry's id class, a lookup table slot, a data object's field): the check must report each.</summary>
public static partial class K14Catalog
{
    public const string BakeFileName = "shepherd.catbake";
    const uint BakeMagic = 0x42434853;   // "SHCB"
    /// <summary>The file's layout + the store's layout it mirrors: any change to either = a new number (an older file is then refused and the catalog built here).</summary>
    const int BakeRev = 2;   // (2: + the data documents' recorded fills, Runtime/JsonMemo.cs)
    const int SecChunk = 64 << 10, NSec = 19;
    static readonly string BakeSetting = Env("SHEPHERD_K143_CATBAKE");
    static readonly bool BakeMaster = Env("SHEPHERD_K143_BOOT") != "0";
    static readonly bool BakeOn = On && BakeMaster && BakeSetting is not ("0" or "off");
    static readonly bool BakeCheck = BakeOn && BakeSetting == "check";
    static readonly int BakeNeg = BakeCheck && int.TryParse(Env("SHEPHERD_K143_CATBAKE_NEGCTL"), out int ng) ? ng : 0;
    static readonly bool Prof = Env("SHEPHERD_K143_CATPROF") == "1";
    static string Raw(string n) => (Environment.GetEnvironmentVariable(n) ?? "").Trim();
    static string _bakeWhy;   // (why the last catalog was not loaded from the file)

    static string BakePath()
    {
        var p = Raw("SHEPHERD_K143_CATBAKE_FILE");
        if (p.Length > 0) return p;
        return string.IsNullOrEmpty(Assets.PackAssets.Dir) ? null : Path.Combine(Assets.PackAssets.Dir, BakeFileName);
    }

    // ---------------------------------------------------------------- the identity (pure: nothing of the game runs)
    sealed class BakeId
    {
        public ulong Inputs, Modules; public int LBucket, LKey, LEntry, LExtra, NIds, NPrefixes, NProviders, NTypes; public string Locator; public long Chars;
        public string Differs(BakeId o)
        {
            if (LBucket != o.LBucket || LKey != o.LKey || LEntry != o.LEntry || LExtra != o.LExtra || NIds != o.NIds || NPrefixes != o.NPrefixes || NProviders != o.NProviders || NTypes != o.NTypes)
                return "made from a catalog of other sizes";
            if (Locator != o.Locator) return "made from the catalog '" + o.Locator + "'";
            if (Modules != o.Modules) return "made with other builds of the game's catalog code (the modules' ids differ)";
            if (Inputs != o.Inputs) return "made from another catalog (the data's hash " + o.Inputs.ToString("x16") + ", this catalog's " + Inputs.ToString("x16") + ")";
            return null;
        }
    }

    const uint P1 = 2654435761u, P2 = 2246822519u, P3 = 3266489917u, P4 = 668265263u, P5 = 374761393u;
    static uint Rotl(uint x, int r) => (x << r) | (x >> (32 - r));
    /// <summary>XXH32's rounds with a seed, 32-bit words read through the pointer (p 4-aligned: an array's or a string's first element).</summary>
    static unsafe uint Xxh32(byte* p, int n, uint seed)
    {
        int i = 0; uint h;
        if (n >= 16)
        {
            uint v1 = unchecked(seed + P1 + P2), v2 = unchecked(seed + P2), v3 = seed, v4 = unchecked(seed - P1); int lim = n - 16;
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
        else h = unchecked(seed + P5);
        h += (uint)n;
        while (i + 4 <= n) { h = Rotl(h + *(uint*)(p + i) * P3, 17) * P4; i += 4; }
        while (i < n) { h = Rotl(h + p[i] * P5, 11) * P1; i++; }
        h ^= h >> 15; h *= P2; h ^= h >> 13; h *= P3; h ^= h >> 16;
        return h;
    }
    static unsafe uint HashBytes(byte[] b, int n, uint seed) { if (n == 0) return Xxh32(null, 0, seed); fixed (byte* p = b) return Xxh32(p, n, seed); }
    /// <summary>One string into the two running hashes (each the seed of its next round, so the order and the boundaries count); null and "" differ.</summary>
    static unsafe void Mix(ref uint a, ref uint b, string s)
    {
        if (s == null) { a = Rotl(a, 7) * P4 + 0x6e756c6cu; b = Rotl(b, 9) * P3 + 0x6e756c6cu; return; }
        fixed (char* p = s) { a = Xxh32((byte*)p, s.Length * 2, a); b = Xxh32((byte*)p, s.Length * 2, b ^ 0x5bd1e995u); }
    }

    static BakeId Identity(string bucketS, string keyS, string entryS, string extraS, string[] ids, string[] prefixes, string[] providers, int typeCount, string locatorId, string providerSuffix)
    {
        var id = new BakeId
        {
            LBucket = bucketS?.Length ?? -1, LKey = keyS?.Length ?? -1, LEntry = entryS?.Length ?? -1, LExtra = extraS?.Length ?? -1, NIds = ids?.Length ?? -1,
            NPrefixes = prefixes?.Length ?? -1, NProviders = providers?.Length ?? -1, NTypes = typeCount, Locator = locatorId ?? "",
        };
        uint a = 0x9E3779B1u, b = 0x85EBCA77u; long chars = 0;
        Mix(ref a, ref b, bucketS); Mix(ref a, ref b, keyS); Mix(ref a, ref b, entryS); Mix(ref a, ref b, extraS);
        chars += Math.Max(0, id.LBucket) + (long)Math.Max(0, id.LKey) + Math.Max(0, id.LEntry) + Math.Max(0, id.LExtra);
        if (ids != null) for (int k = 0; k < ids.Length; k++) { Mix(ref a, ref b, ids[k]); chars += ids[k]?.Length ?? 0; }
        Mix(ref a, ref b, null);
        if (prefixes != null) for (int k = 0; k < prefixes.Length; k++) Mix(ref a, ref b, prefixes[k]);
        Mix(ref a, ref b, null);
        if (providers != null) for (int k = 0; k < providers.Length; k++) Mix(ref a, ref b, providers[k]);
        Mix(ref a, ref b, null);
        Mix(ref a, ref b, providerSuffix); Mix(ref a, ref b, locatorId);
        a = Rotl(a + (uint)typeCount * P2, 13) * P1;
        id.Inputs = ((ulong)a << 32) | b; id.Chars = chars;
        id.Modules = CatalogModules();
        return id;
    }
    /// <summary>The modules the game's pieces live in (their names and build ids): another build of that code = another file. (Kit 14.4 boot, fix round: its
    /// own function -- the identity and the stamp (K14Catalog.K144.cs) both compute it from this start's live delegates.)</summary>
    static ulong CatalogModules()
    {
        uint ma = 0x12345671u, mb = 0x9abcdef3u; var seen = new List<string>();
        foreach (var d in new Delegate[] { Shepherd.Hooks.AddrLazy.Read, Shepherd.Hooks.AddrLazy.Expand, Shepherd.Hooks.AddrLazy.Resolve, Shepherd.Hooks.AddrLazy.TypeValue, Shepherd.Hooks.AddrLazy.NewArray, Shepherd.Hooks.AddrLazy.NewLocation })
        {   // (the assembly's name + its module's build id; kept in ordinal order by hand: no List.Sort instance, no Module.Name in the device's compiled core library)
            var asm = d.Method.DeclaringType.Assembly; string line = asm.GetName().Name + " " + asm.ManifestModule.ModuleVersionId.ToString("N");
            if (seen.Contains(line)) continue;
            int at = 0; while (at < seen.Count && string.CompareOrdinal(seen[at], line) < 0) at++;
            seen.Insert(at, line);
        }
        foreach (var line in seen) Mix(ref ma, ref mb, line);
        return ((ulong)ma << 32) | mb;
    }

    // ---------------------------------------------------------------- the text store's parts a file needs
    sealed partial class Text
    {
        Text(byte[] b, int[] off, ushort[] dir, string[] dirs) { _b = b; _nb = b.Length; _off = off; _dir = dir; _n = dir.Length; _dirs = dirs; }
        /// <summary>A trimmed store from its arrays (what Trim leaves).</summary>
        public static Text FromArrays(byte[] b, int[] off, ushort[] dir, string[] dirs) => new Text(b, off, dir, dirs);
        public byte[] B => _b; public int[] Off => _off; public ushort[] DirOf => _dir; public string[] Dirs => _dirs;
        public bool IsHexLeaf(int h) => _dir[h] == Hex;
        /// <summary>Add (src.Get (h)) without making the text: the same leaf bytes, the directory found (or added) by its text as Add does. dirMap: src directory
        /// -> this store's, -1 = not looked up yet. -1 = Add's refusal (too many directories).</summary>
        public int AddFrom(Text src, int h, int[] dirMap)
        {
            int a = src._off[h], len = src._off[h + 1] - a; ushort di;
            if (src._dir[h] == Hex) di = Hex;
            else
            {
                int sd = src._dir[h], m = dirMap[sd];
                if (m < 0)
                {
                    string d = src._dirs[sd];
                    if (!_dirIx.TryGetValue(d, out m)) { m = _dirList.Count; if (m >= Hex) return -1; _dirIx[d] = m; _dirList.Add(d); }
                    dirMap[sd] = m;
                }
                di = (ushort)m;
            }
            if (_n + 1 >= _off.Length) { Array.Resize(ref _off, _off.Length * 2); Array.Resize(ref _dir, _dir.Length * 2); }
            while (_nb + len > _b.Length) Array.Resize(ref _b, _b.Length * 2);
            Buffer.BlockCopy(src._b, a, _b, _nb, len);
            _off[_n] = _nb; _dir[_n] = di; _nb += len; _off[_n + 1] = _nb;
            return _n++;
        }
        public string Differs(Text o)
        {
            if (_n != o._n || _nb != o._nb) return $"{_n} texts / {_nb} bytes vs {o._n} / {o._nb}";
            if (_b.Length != o._b.Length || _off.Length != o._off.Length || _dir.Length != o._dir.Length) return "array lengths differ";
            for (int k = 0; k < _b.Length; k++) if (_b[k] != o._b[k]) return "text byte " + k;
            for (int k = 0; k < _off.Length; k++) if (_off[k] != o._off[k]) return "offset " + k;
            for (int k = 0; k < _dir.Length; k++) if (_dir[k] != o._dir[k]) return "directory slot of text " + k;
            if ((_dirs?.Length ?? -1) != (o._dirs?.Length ?? -1)) return "directory counts differ";
            for (int k = 0; k < _dirs.Length; k++) if (!string.Equals(_dirs[k], o._dirs[k], StringComparison.Ordinal)) return "directory " + k;
            return null;
        }
        public void TestFlip(int k) { if (_b.Length > 0) _b[k % _b.Length] ^= 1; }
    }

    // ---------------------------------------------------------------- the store's parts a file needs
    sealed partial class Store
    {
        // counts of the calls into the game (always); their time with SHEPHERD_K143_CATPROF=1
        public int NRead, NExpand, NResolve, NType, NLive; public long TRead, TExpand, TResolve, TType;
        // recording (the pack builder's run)
        public BakeId Rec; public byte[] LiveClass; public byte[] PlanBlob, MemoBlob; public bool PlanGiven; public int MemoCalls, MemoLive;
        // a store loaded from the file
        public bool Replaying; public int[] ClassBaked; public string[] LiveStr; public Dictionary<object, int> LiveObj; public string BakeNote;

        public bool WantsPlan => Rec != null;
        public void Plan(byte[] plan) { PlanBlob = plan; PlanGiven = true; }
        public void EntryIdLive(int entry, string id)
        {
            if (!Replaying)
            {   // a Read: EntryId, and the class marked (a file leaves its text out)
                EntryId(entry, id);
                int cls = EShare[entry];
                if (LiveClass == null) LiveClass = new byte[1024];
                if (cls >= LiveClass.Length) Array.Resize(ref LiveClass, Math.Max(cls + 1, LiveClass.Length * 2));
                LiveClass[cls] = 1;
                return;
            }
            NLive++;
            int c = EShare[entry];
            if (id == null) { RefuseLate ??= "an internal id resolved to null"; return; }
            if (ClassBaked[c] >= 0) { RefuseLate ??= "an id made here belongs to a class the file holds the text of"; return; }
            var have = LiveStr[c];
            if (have == null)
            {   // (the sharing is the recording's: one object per class, never one object in two classes)
                if (LiveObj.ContainsKey(id)) { RefuseLate ??= "one id object here where the recording had two"; return; }
                LiveObj[id] = c; LiveStr[c] = id;
            }
            else if (!ReferenceEquals(have, id)) RefuseLate ??= "two id objects here where the recording had one";
        }
    }

    // ---------------------------------------------------------------- the file's reader (no BinaryReader: the device's trimmed core library)
    sealed class HeadIn
    {
        readonly byte[] _d; int _p; public bool Bad;
        public HeadIn(byte[] d) { _d = d; }
        public int I32() { if (_p + 4 > _d.Length) { Bad = true; return 0; } int v = _d[_p] | (_d[_p + 1] << 8) | (_d[_p + 2] << 16) | (_d[_p + 3] << 24); _p += 4; return v; }
        public ulong U64() { uint lo = (uint)I32(), hi = (uint)I32(); return ((ulong)hi << 32) | lo; }
        public string Str()
        {
            int n = I32(); if (n < 0 || _p + 2L * n > _d.Length) { Bad = true; return ""; }
            var c = new char[n]; for (int k = 0; k < n; k++) c[k] = (char)(_d[_p + 2 * k] | (_d[_p + 2 * k + 1] << 8));
            _p += 2 * n; return new string(c);
        }
        public string[] Strs() { int n = I32(); if (n < 0 || n > (1 << 20)) { Bad = true; return Array.Empty<string>(); } var a = new string[n]; for (int k = 0; k < n && !Bad; k++) a[k] = Str(); return a; }
        public bool AtEnd => _p == _d.Length;
    }

    static int ReadAt(SafeFileHandle fh, byte[] buf, int n, long at)
    {
        int got = 0;
        while (got < n) { int k = RandomAccess.Read(fh, buf.AsSpan(got, n - got), at + got); if (k <= 0) break; got += k; }
        return got;
    }

    /// <summary>One section into its array: read in 64 KiB pieces, each hashed as it came off the card (the hash chained through the pieces), then copied. false = short or damaged.</summary>
    static bool ReadSec(SafeFileHandle fh, byte[] buf, ref long at, Array dst, int bytes, uint want, bool hash, ref uint sample)
    {
        uint h = 0x53454354u; int done = 0;
        while (done < bytes)
        {
            int n = Math.Min(SecChunk, bytes - done);
            if (ReadAt(fh, buf, n, at + done) != n) return false;
            if (hash) h = HashBytes(buf, n, h);   // (kit 14.4 boot row b: a start whose stamp holds reads without the hash; every index is still range-checked)
#if !SHEPHERD_NO_K144BOOT
            if (StampMode > 0) sample = SampleAt(buf, n, done == 0, done + n == bytes, sample);
#endif   // (kit 14.4: the first + last 4 KiB of each section, for the stamp)
            Buffer.BlockCopy(buf, 0, dst, done, n);
            done += n;
        }
        at += (bytes + 3) & ~3;
        return !hash || h == want;
    }

    static string TypeLine(Type t) => t == null ? "" : t.FullName + ", " + t.Assembly.GetName().Name;

    /// <summary>The store from the file, or null with <see cref="_bakeWhy"/> (the catalog is then built here by Read).</summary>
    static Store BakeLoad(ICatalogReader reader, string bucketS, string keyS, string entryS, string extraS, string[] ids, string[] prefixes, string[] providers, object types, int typeCount, string locatorId, string providerSuffix)
    {
        _bakeWhy = null;
        if (!BakeOn) { _bakeWhy = !BakeMaster ? "SHEPHERD_K143_BOOT=0" : "SHEPHERD_K143_CATBAKE=" + BakeSetting; return null; }
        if (BakeRecording) { _bakeWhy = "recording the file"; return null; }
        string path = BakePath();
        if (path == null) { _bakeWhy = "no pack: no pre-built file"; return null; }
        if (!File.Exists(path)) { _bakeWhy = "no pre-built file (" + path + ")"; return null; }
        Store st = null;
        try
        {
            for (int attempt = 0; attempt < 2 && st == null; attempt++)
            {
                st = LoadOnce(path, reader, bucketS, keyS, entryS, extraS, ids, prefixes, providers, types, typeCount, locatorId, providerSuffix, out bool again);
                if (st == null && !again) break;
                if (st == null && attempt == 0) Log.Warn("[k143] " + path + ": " + _bakeWhy + " -- read again");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or OutOfMemoryException or InvalidDataException)
        { _bakeWhy = "the pre-built file could not be read (" + e.GetType().Name + ")"; st = null; }
        if (st == null) { Log.Warn("[k143] catalog: " + path + " not used (" + _bakeWhy + "): the catalog is built here"); return null; }
        if (BakeCheck) CheckAgainstRead(st, reader, bucketS, keyS, entryS, extraS, ids, prefixes, providers, types, typeCount, providerSuffix);
        return st;
    }

#if SHEPHERD_NO_K144BOOT
    static string _stampNote;   // (kit 14.4 boot's catalog stamp compiled out: K14Catalog.K144.cs left out by -p:ShepherdK144Boot=0)
#endif
    static Store LoadOnce(string path, ICatalogReader reader, string bucketS, string keyS, string entryS, string extraS, string[] ids, string[] prefixes, string[] providers, object types, int typeCount, string locatorId, string providerSuffix, out bool again)
    {
        again = false;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp(), fileLen = new FileInfo(path).Length;
        using var fh = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var h16 = new byte[16];
        if (ReadAt(fh, h16, 16, 0) != 16 || (uint)(h16[0] | h16[1] << 8 | h16[2] << 16 | h16[3] << 24) != BakeMagic) { _bakeWhy = "not a pre-built catalog file"; return null; }
        int rev = h16[4] | h16[5] << 8 | h16[6] << 16 | h16[7] << 24, headLen = h16[8] | h16[9] << 8 | h16[10] << 16 | h16[11] << 24;
        uint headHash = (uint)(h16[12] | h16[13] << 8 | h16[14] << 16 | h16[15] << 24);
        if (rev != BakeRev) { _bakeWhy = "file revision " + rev + ", this engine reads " + BakeRev; return null; }
        if (headLen < 64 || headLen > (4 << 20) || 16L + headLen > fileLen) { _bakeWhy = "its head does not fit the file: a truncated or damaged copy"; return null; }
        var hb = new byte[headLen];
        if (ReadAt(fh, hb, headLen, 16) != headLen || HashBytes(hb, headLen, 0x48454144u) != headHash) { _bakeWhy = "its head differs from its hash (a card read that returned wrong bytes, or a damaged copy)"; again = true; return null; }
        var r = new HeadIn(hb);
        int api = r.I32();
        var fid = new BakeId { Inputs = r.U64(), Modules = r.U64(), LBucket = r.I32(), LKey = r.I32(), LEntry = r.I32(), LExtra = r.I32(), NIds = r.I32(), NPrefixes = r.I32(), NProviders = r.I32(), NTypes = r.I32(), Locator = r.Str() };
        int nb = r.I32(), ne = r.I32(), nrefs = r.I32(), nshare = r.I32(), tsz = r.I32(), keysN = r.I32(), keysB = r.I32(), idsN = r.I32(), idsB = r.I32(), planLen = r.I32(), memoLen = r.I32();
        string[] typeNames = r.Strs(), keyDirs = r.Strs(), idDirs = r.Strs();
        int nsec = r.I32(); if (nsec != NSec) r.Bad = true;
        var secBytes = new int[NSec]; var secHash = new uint[NSec];
        for (int k = 0; k < NSec && !r.Bad; k++) { secBytes[k] = r.I32(); secHash[k] = (uint)r.I32(); }
        if (r.Bad || !r.AtEnd) { _bakeWhy = "its head is malformed"; return null; }
        if (api != ReaderApi) { _bakeWhy = "made with reader contract " + api + ", this engine's is " + ReaderApi; return null; }
        // sizes: every section's length is the one its counts give (nothing is read past an array)
        if (nb < 0 || ne < 0 || nrefs < 0 || nshare < 0 || tsz <= 0 || (tsz & (tsz - 1)) != 0 || keysN < 0 || keysB < 0 || idsN < 0 || idsB < 0 || planLen < 0 || memoLen < 0 ||
            nb >= ushort.MaxValue || ne > ushort.MaxValue + 1 || nshare > ushort.MaxValue + 1 || idsN > nshare || typeNames.Length > ushort.MaxValue)
        { _bakeWhy = "its counts are out of range"; return null; }
        int[] want = { 4 * (nb + 1), 2 * nrefs, 4 * nb, 2 * tsz, keysB, 4 * (keysN + 1), 2 * keysN, 2 * ne, 4 * ne, 2 * ne, ne, 2 * ne, 2 * ne, idsB, 4 * (idsN + 1), 2 * idsN, 4 * nshare, planLen, memoLen };
        long total = 16L + ((headLen + 3) & ~3);
        for (int k = 0; k < NSec; k++) { if (secBytes[k] != want[k]) { _bakeWhy = "section " + k + " has another length than its counts give"; return null; } total += (secBytes[k] + 3) & ~3; }
        if (total != fileLen) { _bakeWhy = "the file is " + fileLen + " bytes, its head describes " + total + ": a truncated or damaged copy"; return null; }
        long tHead = System.Diagnostics.Stopwatch.GetTimestamp();   // (kit 14.4 boot, fix round: the window's first part -- the file's open, its head read + hashed + parsed -- is paid by both paths)
        // kit 14.4 boot (row b, K14Catalog.K144.cs): a stamp of an earlier start's full check of exactly this file and these inputs = no identity hash, no section hashes
#if SHEPHERD_NO_K144BOOT
        bool trusted = false, skipSec = false;   // (this app's engine was built without the row: SHEPHERD_K144_BOOT_CODE=0, build.sh -- kit 14.3)
#else
        string noStamp = "SHEPHERD_K144_CATSTAMP=0", stampWhy; CatStamp stampNow = null, stampHad = null;
        try
        {
            stampNow = StampMode > 0 ? StampNow(path, fh, fileLen, headHash, fid, reader, bucketS, keyS, entryS, extraS, ids, typeCount, locatorId, providerSuffix, out noStamp) : null;
            stampWhy = StampMode > 0 && stampNow != null ? StampHolds(stampNow, fid, prefixes, providers, out stampHad) : noStamp;
        }
        catch (Exception e) { stampNow = null; stampWhy = "the stamp could not be judged (" + e.GetType().Name + ")"; }   // (the identity then runs: kit 14.3)
        bool trusted = (StampMode == 1 || StampMode == 3) && stampWhy == null, skipSec = trusted && StampMode == 3;   // (=all, TEST: the sections' hashes too)
#endif
        // the identity: pure, before anything of the game runs
        BakeId id; string why;
        if (trusted) id = fid;   // (the stamp: the full check found this start's inputs equal to the file's identity)
        else
        {
            id = Identity(bucketS, keyS, entryS, extraS, ids, prefixes, providers, typeCount, locatorId, providerSuffix);
            why = id.Differs(fid);
            if (why != null) { _bakeWhy = why; return null; }
        }
        long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        var st = new Store { Name = locatorId ?? "", NBuckets = nb, NEntries = ne };
        var buf = new byte[SecChunk]; long at = 16L + ((headLen + 3) & ~3); int s = 0; bool ok = true;
        var kB = new byte[keysB]; var kOff = new int[keysN + 1]; var kDir = new ushort[keysN];
        var iB = new byte[idsB]; var iOff = new int[idsN + 1]; var iDir = new ushort[idsN];
        var eType = new ushort[ne]; var plan = new byte[planLen]; var memo = new byte[memoLen];
        st.BStart = new int[nb + 1]; st.BRef16 = new ushort[nrefs]; st.KeyText = new int[nb]; st.Table = new ushort[tsz]; st.Mask = tsz - 1;
        st.EDep = new ushort[ne]; st.EDepHash = new int[ne]; st.EPk = new ushort[ne]; st.EProv = new byte[ne]; st.EShare = new ushort[ne]; st.ClassBaked = new int[nshare];
        Array[] dst = { st.BStart, st.BRef16, st.KeyText, st.Table, kB, kOff, kDir, st.EDep, st.EDepHash, st.EPk, st.EProv, st.EShare, eType, iB, iOff, iDir, st.ClassBaked, plan, memo };
        uint sample = 0x53414d50u;
        for (; s < NSec && ok; s++) ok = ReadSec(fh, buf, ref at, dst[s], secBytes[s], secHash[s], !skipSec, ref sample);
        if (!ok) { _bakeWhy = "section " + (s - 1) + " differs from its hash (a card read that returned wrong bytes, or a damaged copy)"; again = true; return null; }
#if !SHEPHERD_NO_K144BOOT
        if (stampNow != null) stampNow.Sample = sample;
        if (skipSec && stampHad.Sample != sample)
        {   // (kit 14.4 boot row b: the file changed under the same path, size, time and head -- this start's second attempt runs the full check)
            _stampRefused = true; _bakeWhy = "the stamp was refused: the sections' sampled bytes differ from the stamped file's"; again = true; return null;
        }
#endif
        // what the arrays index must be in range before anything reads through them (a file that passed its hashes was written by the recorder: these never fail)
        if (st.BStart[nb] != nrefs || kOff[keysN] != keysB || iOff[idsN] != idsB) { _bakeWhy = "its tables do not close"; return null; }
        for (int k = 0; k < keysN; k++) if (kDir[k] != ushort.MaxValue && kDir[k] >= keyDirs.Length) { _bakeWhy = "a key's directory is out of range"; return null; }
        for (int k = 0; k < idsN; k++) if (iDir[k] != ushort.MaxValue && iDir[k] >= idDirs.Length) { _bakeWhy = "an id's directory is out of range"; return null; }
        for (int k = 0; k < nshare; k++) if (st.ClassBaked[k] >= idsN) { _bakeWhy = "a class's text is out of range"; return null; }
        for (int k = 0; k < ne; k++) if (st.EShare[k] >= nshare || st.EDep[k] > nb || st.EPk[k] >= nb || st.EProv[k] >= providers.Length) { _bakeWhy = "an entry's row is out of range"; return null; }
        for (int k = 0; k < nb; k++) if (st.BStart[k] < 0 || st.BStart[k] > st.BStart[k + 1] || st.KeyText[k] < -1 || st.KeyText[k] >= keysN) { _bakeWhy = "a bucket's row is out of range"; return null; }
        for (int k = 0; k < nrefs; k++) if (st.BRef16[k] >= ne) { _bakeWhy = "a reference is out of range"; return null; }
        for (int k = 0; k < tsz; k++) if (st.Table[k] > nb) { _bakeWhy = "a lookup table slot is out of range"; return null; }
        st.Keys = Text.FromArrays(kB, kOff, kDir, keyDirs);
        var idsBaked = Text.FromArrays(iB, iOff, iDir, idDirs);
        long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
        // ---- from here the game's effects run (the reader's Replay: Read's phase with an effect, in its order)
        st.Replaying = true; st.LiveStr = new string[nshare]; st.LiveObj = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
        st.EType = new ushort[ne]; st.TypeSlot = new int[Math.Max(0, typeCount)];
        // the data documents' fills from the recording while the replay runs (JsonMemo: the n-th FromJson call of the replay = the n-th of the recorded Read,
        // checked per call by type, length and hash; anything else is parsed as before)
        string memoWhy = JsonMemo.Arm(memo), memoEnd; int memoUsed, memoLive, memoTotal;
        try { why = reader.Replay(plan, extraS, ids, prefixes, providers, types, typeCount, providerSuffix, st); }
        finally { memoEnd = JsonMemo.Disarm(out memoUsed, out memoLive, out memoTotal); }
        memo = null;
        if ((memoWhy ?? memoEnd) != null) Log.Warn("[k143] catalog: the data documents' recorded fills were not used to the end (" + (memoWhy ?? memoEnd) + "): the rest parsed here, as before");
        why ??= st.RefuseLate;
        if (why == null)
        {
            if (st.Providers == null) why = "the replay named no providers";
            else for (int k = 0; k < ne && why == null; k++) if (st.EType[k] != eType[k]) why = "entry " + k + "'s resource type is another one here";
        }
        if (why == null)
        {
            if (st.TypeList.Count != typeNames.Length) why = st.TypeList.Count + " resource types here, " + typeNames.Length + " in the recording";
            else for (int k = 0; k < typeNames.Length && why == null; k++) if (TypeLine(st.TypeList[k]) != typeNames[k]) why = "resource type " + k + " is '" + TypeLine(st.TypeList[k]) + "' here, '" + typeNames[k] + "' in the recording";
        }
        if (why == null)
        {   // the id text: every class in its order, by Add's rule (a file id: AddFrom = Add of its text; an id made here: Add)
            var idt = new Text(); var dmap = new int[idDirs.Length]; for (int k = 0; k < dmap.Length; k++) dmap[k] = -1;
            for (int c = 0; c < nshare && why == null; c++)
            {
                int hnd;
                if (st.ClassBaked[c] >= 0) hnd = idt.AddFrom(idsBaked, st.ClassBaked[c], dmap);
                else if (st.LiveStr[c] == null) { why = "id class " + c + " was neither in the file nor made here"; break; }
                else hnd = idt.Add(st.LiveStr[c]);
                if (hnd != c) why = "an internal id made here is not Latin-1 / too many directories";
            }
            if (why == null) { idt.Trim(); st.Ids = idt; }
        }
        if (why != null)
        {   // (never seen) the effects began: Read runs them again from the start -- the same answers, the first run's objects dropped
            _bakeWhy = "after its replay began: " + why;
            Log.Warn("[k143] catalog: the pre-built file's replay was refused (" + why + "): the game's effects at load run a second time in the read that follows");
            return null;
        }
        st.NShare = nshare; st.TypeTab = st.TypeList.ToArray();
        st.TypeList = null; st.TypeSlot = null; st.ShareStr = null; st.ShareOf = null; st.Replaying = false; st.ClassBaked = null; st.LiveStr = null; st.LiveObj = null;
        long t3 = System.Diagnostics.Stopwatch.GetTimestamp(); double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        st.BakeNote = (trusted
                      ? $"{path} ({fileLen / 1024.0:N0} KiB, revision {rev}): made from exactly this catalog (data hash {id.Inputs:x16}, the game's catalog modules {id.Modules:x16}: the stamp of an earlier identity check, kit 14.4) -- " +
                        $"the stamp {(t1 - t0) * f:F0} ms, the file's {NSec} sections read + {(skipSec ? "range-checked (TEST =all: not hashed)" : "checked")} {(t2 - t1) * f:F0} ms, the replay + the id text {(t3 - t2) * f:F0} ms; "
                      : $"{path} ({fileLen / 1024.0:N0} KiB, revision {rev}): made from exactly this catalog (data hash {id.Inputs:x16} over {id.Chars / 1048576.0:F1} M chars, the game's catalog modules {id.Modules:x16}) -- " +
                        $"identity {(t1 - t0) * f:F0} ms, the file's {NSec} sections read + checked {(t2 - t1) * f:F0} ms, the replay + the id text {(t3 - t2) * f:F0} ms; ") +
                      $"{memoUsed:N0} of {memoTotal:N0} data documents filled from the recording ({memoLive:N0} marked for the parser)";
        // kit 14.4 boot (row b): an identity that matched leaves a stamp (when this start has the cheap proof of its inputs); =check says what the stamp would have done
#if SHEPHERD_NO_K144BOOT
        _stampNote = $"this app's engine was built without the row (SHEPHERD_K144_BOOT_CODE=0, build.sh): the full check every start (kit 14.3) | the identity's {(t1 - t0) * f:F0} ms = the file's open + head read + checked {(tHead - t0) * f:F0} ms + the identity hash {(t1 - tHead) * f:F0} ms";
#else
        try
        {
            if (!trusted && StampMode > 0 && stampNow != null && stampWhy != null) StampWrite(stampNow);
            _stampNote = StampMode == 0 ? "SHEPHERD_K144_CATSTAMP=0 / SHEPHERD_K144_BOOT=0: the full check every start (kit 14.3)"
                       : trusted ? "the identity taken by the stamp of an earlier start's check (no hash of the 9.4 M chars)" + (skipSec ? "; TEST =all: the sections' hashes skipped too" : "; the sections hashed as they came off the card") + "; SHEPHERD_K144_CATSTAMP=0 = the identity every start (kit 14.3)"
                       : stampNow == null ? "the identity hashed (" + (stampWhy ?? "?") + "): no stamp made"
                       : stampWhy == null ? "=check: the identity hashed and matched; the stamp holds (kept)"
                       : "the identity hashed and matched (" + stampWhy + "): stamped for the next starts";
            _stampNote += $" | the {(trusted ? "stamp" : "identity")}'s {(t1 - t0) * f:F0} ms = the file's open + head read + checked {(tHead - t0) * f:F0} ms (both paths) + {(trusted ? "the stamp's checks" : "the identity hash")} {(t1 - tHead) * f:F0} ms";
            if (StampMode == 2) Log.Info("[k144] catalog stamp CHECK: the identity and the " + NSec + " sections checked in full and matched; the stamp " + (stampWhy == null ? "would have taken this file" : "would NOT have taken it (" + stampWhy + ")"));
        }
        catch (Exception e) { Log.Warn("[k144] catalog stamp: " + e.GetType().Name + " (the store is loaded; no stamp)"); }   // (never a reason to lose the loaded store)
#endif
        return st;
    }

    /// <summary>After Attached's line: where the store came from and what ran of the game.</summary>
    static void BakeAttached(Store st)
    {
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        string calls = $"{st.NRead:N0} object reads, {st.NExpand:N0} id expansions, {st.NResolve:N0} id resolves, {st.NType:N0} type lookups" +
                       (Prof ? $" ({st.TRead * f:F0} / {st.TExpand * f:F0} / {st.TResolve * f:F0} / {st.TType * f:F0} ms, SHEPHERD_K143_CATPROF=1)" : "");
        if (st.BakeNote != null)
        {
            Log.Info($"[k143] catalog '{st.Name}': loaded from {st.BakeNote}; calls into the game: {calls} ({st.NLive:N0} ids made here); SHEPHERD_K143_CATBAKE=0 = built here (kit 14.2)");
            if (_stampNote != null) Log.Info($"[k144] catalog file: {_stampNote}");
        }
        else if (Profile.Vita)
            Log.Info($"[k143] catalog '{st.Name}': built here ({_bakeWhy ?? "no pre-built file"}); calls into the game: {calls}");
    }

    // ---------------------------------------------------------------- check mode: the loaded store against a Read of the same data
    static void CheckAgainstRead(Store st, ICatalogReader reader, string bucketS, string keyS, string entryS, string extraS, string[] ids, string[] prefixes, string[] providers, object types, int typeCount, string providerSuffix)
    {
        var live = new Store { Name = st.Name };
        string why = reader.Read(bucketS, keyS, entryS, extraS, ids, prefixes, providers, types, typeCount, providerSuffix, live);
        if (why != null) { Log.Warn("[k143] catalog bake CHECK: the read refused (" + why + "): nothing compared -- FAIL"); return; }
        Finish(live);
        switch (BakeNeg)
        {   // test only: one wrong value in the loaded store
            case 1: if (st.NEntries > 1) st.EDepHash[1] ^= 1; break;
            case 2: if (st.BRef16.Length > 1) st.BRef16[st.BRef16.Length / 2] ^= 1; break;
            case 3: st.Keys.TestFlip(12345); break;
            case 4: st.Ids.TestFlip(54321); break;
            case 5: if (st.NEntries > 2) st.EShare[st.NEntries / 2] ^= 1; break;
            case 6: st.Table[st.Table.Length / 3] ^= 1; break;
            case 7:   // one field of one data object (what a wrong recorded fill would give)
                foreach (var kv in st.EData)
                {
                    foreach (var f in kv.Value.GetType().GetFields(I))
                    {
                        if (f.FieldType == typeof(string)) { f.SetValue(kv.Value, (string)f.GetValue(kv.Value) + "x"); goto done; }
                        if (f.FieldType == typeof(int)) { f.SetValue(kv.Value, (int)f.GetValue(kv.Value) + 1); goto done; }
                    }
                }
                done: break;
        }
        long n = 0; var d = new List<string>();
        void A<T>(string name, T[] a, T[] b) where T : IEquatable<T>
        {
            if (a == null || b == null || a.Length != b.Length) { d.Add($"{name}: lengths {a?.Length} vs {b?.Length}"); return; }
            for (int k = 0; k < a.Length; k++) { n++; if (!a[k].Equals(b[k])) { d.Add($"{name}[{k}]: {a[k]} vs the read's {b[k]}"); return; } }
        }
        void V(string name, long a, long b) { n++; if (a != b) d.Add($"{name}: {a} vs the read's {b}"); }
        V("buckets", st.NBuckets, live.NBuckets); V("entries", st.NEntries, live.NEntries); V("id classes", st.NShare, live.NShare); V("table mask", st.Mask, live.Mask);
        V("late refusal", st.RefuseLate == null ? 0 : 1, live.RefuseLate == null ? 0 : 1); V("whole map at once", st.FullNow ? 1 : 0, live.FullNow ? 1 : 0);
        A("bucket starts", st.BStart, live.BStart); A("references", st.BRef16, live.BRef16); A("key text handles", st.KeyText, live.KeyText); A("lookup table", st.Table, live.Table);
        A("entry dependency keys", st.EDep, live.EDep); A("entry dependency hashes", st.EDepHash, live.EDepHash); A("entry primary keys", st.EPk, live.EPk);
        A("entry providers", st.EProv, live.EProv); A("entry id classes", st.EShare, live.EShare); A("entry types", st.EType, live.EType);
        string t = st.Keys.Differs(live.Keys); n += st.Keys.Count; if (t != null) d.Add("key text: " + t);
        t = st.Ids.Differs(live.Ids); n += st.Ids.Count; if (t != null) d.Add("id text: " + t);
        A("provider names", st.Providers, live.Providers);
        if (st.TypeTab.Length != live.TypeTab.Length) d.Add($"type table: {st.TypeTab.Length} vs {live.TypeTab.Length}");
        else for (int k = 0; k < st.TypeTab.Length; k++) { n++; if (!ReferenceEquals(st.TypeTab[k], live.TypeTab[k])) d.Add($"type {k}: {TypeLine(st.TypeTab[k])} vs the read's {TypeLine(live.TypeTab[k])}"); }
        V("non-text keys", st.NonText.Count, live.NonText.Count);
        foreach (var kv in live.NonText)
        {
            n++;
            if (!st.NonText.TryGetValue(kv.Key, out var o) || o == null || o.GetType() != kv.Value.GetType() || !o.Equals(kv.Value)) d.Add($"non-text key of bucket {kv.Key}: {o} vs the read's {kv.Value}");
            else if (!st.KeyMemo.TryGetValue(kv.Key, out var m) || !ReferenceEquals(m, o)) d.Add($"non-text key of bucket {kv.Key}: not the key object the map hands out");
        }
        V("key objects made at load", st.KeyMemo.Count, live.KeyMemo.Count);
        V("entry data objects", st.EData.Count, live.EData.Count);
        foreach (var kv in live.EData)
        {
            n++;
            if (!st.EData.TryGetValue(kv.Key, out var o) || o == null) d.Add($"entry {kv.Key}: no data object");
            else if (o.GetType() != kv.Value.GetType() || DataText(o) != DataText(kv.Value)) d.Add($"entry {kv.Key}'s data: {DataText(o)} vs the read's {DataText(kv.Value)}");
            else if (ReferenceEquals(o, kv.Value)) d.Add($"entry {kv.Key}'s data object is the read's own (each load makes its own)");
            if (d.Count > 12) break;
        }
        V("primary key texts", st.EPkText.Count, live.EPkText.Count);
        foreach (var kv in live.EPkText) { n++; if (!st.EPkText.TryGetValue(kv.Key, out var o) || o != kv.Value) d.Add($"entry {kv.Key}'s primary key text: '{o}' vs the read's '{kv.Value}'"); if (d.Count > 12) break; }
        V("memo: arrays", st.ArrMemo.Count, live.ArrMemo.Count); V("memo: locations", st.LocMemo.Count, live.LocMemo.Count); V("memo: ids", st.IdMemo.Count, live.IdMemo.Count);
        long cb(Store x) => x.Keys.Bytes + x.Ids.Bytes + 4L * (x.KeyText.Length + x.BStart.Length) + 2L * x.Table.Length + 2L * x.BRef16.Length + x.NEntries * (4L + 2 * 4 + 1) + 40L * (x.EData.Count + x.EPkText.Count + x.NonText.Count);
        V("compact bytes", cb(st), cb(live));
        Log.Info($"[k143] catalog bake CHECK '{st.Name}': the store loaded from the file against a read of the same catalog here: {n:N0} values compared (every array element, both text stores, the provider names, the type table by object, " +
                 $"{live.NonText.Count} non-text key(s), {live.EData.Count:N0} data objects by type + fields, the primary key texts, the sizes), {d.Count} difference(s) -- {(d.Count == 0 ? "PASS" : "FAIL: " + string.Join(" / ", d.Take(8)))}" +
                 $"{(BakeNeg != 0 ? $" (NEGCTL {BakeNeg}: a FAIL is the expected answer)" : "")}; the read's calls into the game: {live.NRead:N0} / {live.NExpand:N0} / {live.NResolve:N0} / {live.NType:N0}, the load's {st.NRead:N0} / {st.NExpand:N0} / {st.NResolve:N0} / {st.NType:N0}");
    }

    // ---------------------------------------------------------------- recording (the pack builder's machine; not in the eboot)
#if SHEPHERD_EBOOT
    static bool BakeRecording => false;
    static BakeId BakeRecordBegin(string bucketS, string keyS, string entryS, string extraS, string[] ids, string[] prefixes, string[] providers, int typeCount, string locatorId, string providerSuffix) => null;
    static void BakeRecordEnd(Store st) { }
#else
    static readonly string BakeOut = Raw("SHEPHERD_K143_CATBAKE_OUT");
    static bool BakeRecording => BakeOut.Length > 0 && On;
    static BakeId BakeRecordBegin(string bucketS, string keyS, string entryS, string extraS, string[] ids, string[] prefixes, string[] providers, int typeCount, string locatorId, string providerSuffix)
        => BakeRecording && !t_bypass ? Identity(bucketS, keyS, entryS, extraS, ids, prefixes, providers, typeCount, locatorId, providerSuffix) : null;

    sealed class HeadOut
    {
        public readonly List<byte> D = new();
        public void I32(int v) { D.Add((byte)v); D.Add((byte)(v >> 8)); D.Add((byte)(v >> 16)); D.Add((byte)(v >> 24)); }
        public void U64(ulong v) { I32((int)(uint)v); I32((int)(uint)(v >> 32)); }
        public void Str(string s) { I32(s.Length); foreach (char c in s) { D.Add((byte)c); D.Add((byte)(c >> 8)); } }
        public void Strs(string[] a) { I32(a.Length); foreach (var s in a) Str(s); }
    }

    static byte[] Bytes(Array a) { var b = new byte[Buffer.ByteLength(a)]; Buffer.BlockCopy(a, 0, b, 0, b.Length); return b; }
    static uint SecHash(byte[] b)
    {
        uint h = 0x53454354u; var buf = new byte[SecChunk];
        for (int done = 0; done < b.Length; done += SecChunk) { int n = Math.Min(SecChunk, b.Length - done); Buffer.BlockCopy(b, done, buf, 0, n); h = HashBytes(buf, n, h); }
        return h;
    }

    /// <summary>Finish's step of a recording store (its tables closed, its text trimmed, the share strings still held): the file written, or the reason it was not.</summary>
    static void BakeRecordEnd(Store st)
    {
        string why = st.RefuseLate != null ? "the read ended in a late refusal (" + st.RefuseLate + ")" : !st.PlanGiven ? "the reader handed over no plan (an older owner-local reader)" : st.PlanBlob == null ? "the reader cannot replay this catalog exactly" : null;
        for (int k = 0; why == null && k < st.TypeTab.Length; k++) if (st.TypeTab[k] == null) why = "a resource type did not resolve";
        if (why != null) { Log.Warn("[k143] catalog '" + st.Name + "' NOT recorded: " + why + " (it is built on the Vita as before)"); return; }
        int ns = st.NShare; var classBaked = new int[ns]; var ib = new Text(); int live = 0;
        for (int c = 0; c < ns; c++)
        {
            if (st.LiveClass != null && c < st.LiveClass.Length && st.LiveClass[c] != 0) { classBaked[c] = -1; live++; continue; }
            classBaked[c] = ib.Add(st.ShareStr[c]);
            if (classBaked[c] < 0) { Log.Warn("[k143] catalog '" + st.Name + "' NOT recorded: an id's text is outside the compact text"); return; }
        }
        ib.Trim();
        byte[][] sec =
        {
            Bytes(st.BStart), Bytes(st.BRef16), Bytes(st.KeyText), Bytes(st.Table), st.Keys.B, Bytes(st.Keys.Off), Bytes(st.Keys.DirOf),
            Bytes(st.EDep), Bytes(st.EDepHash), Bytes(st.EPk), st.EProv, Bytes(st.EShare), Bytes(st.EType), ib.B, Bytes(ib.Off), Bytes(ib.DirOf), Bytes(classBaked), st.PlanBlob, st.MemoBlob ?? Array.Empty<byte>(),
        };
        var h = new HeadOut(); var id = st.Rec;
        h.I32(ReaderApi); h.U64(id.Inputs); h.U64(id.Modules); h.I32(id.LBucket); h.I32(id.LKey); h.I32(id.LEntry); h.I32(id.LExtra); h.I32(id.NIds); h.I32(id.NPrefixes); h.I32(id.NProviders); h.I32(id.NTypes); h.Str(id.Locator);
        h.I32(st.NBuckets); h.I32(st.NEntries); h.I32(st.BRef16.Length); h.I32(ns); h.I32(st.Table.Length); h.I32(st.Keys.Count); h.I32(st.Keys.B.Length); h.I32(ib.Count); h.I32(ib.B.Length); h.I32(st.PlanBlob.Length); h.I32(st.MemoBlob?.Length ?? 0);
        var names = new string[st.TypeTab.Length]; for (int k = 0; k < names.Length; k++) names[k] = TypeLine(st.TypeTab[k]);
        h.Strs(names); h.Strs(st.Keys.Dirs); h.Strs(ib.Dirs);
        h.I32(NSec); foreach (var s in sec) { h.I32(s.Length); h.I32((int)SecHash(s)); }
        var hb = h.D.ToArray();
        string tmp = BakeOut + ".tmp";
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(BakeOut))!);
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
        {
            var pad = new byte[4];
            void W4(uint v) { fs.WriteByte((byte)v); fs.WriteByte((byte)(v >> 8)); fs.WriteByte((byte)(v >> 16)); fs.WriteByte((byte)(v >> 24)); }
            W4(BakeMagic); W4(BakeRev); W4((uint)hb.Length); W4(HashBytes(hb, hb.Length, 0x48454144u));
            fs.Write(hb, 0, hb.Length); fs.Write(pad, 0, (4 - (hb.Length & 3)) & 3);
            foreach (var s in sec) { fs.Write(s, 0, s.Length); fs.Write(pad, 0, (4 - (s.Length & 3)) & 3); }
        }
        File.Move(tmp, BakeOut, true);
        Log.Info($"[k143] catalog '{st.Name}' RECORDED into {BakeOut} ({new FileInfo(BakeOut).Length / 1024.0:N0} KiB, revision {BakeRev}): {st.NBuckets:N0} keys, {st.NEntries:N0} entries, {ns:N0} id classes ({ns - live:N0} with their text, " +
                 $"{live:N0} left for the system that loads it), {names.Length} resource types, the reader's plan {st.PlanBlob.Length / 1024.0:N0} KiB, {st.MemoCalls:N0} data documents' fills {(st.MemoBlob?.Length ?? 0) / 1024.0:N0} KiB ({st.MemoLive:N0} marked for the parser); data hash {id.Inputs:x16} over {id.Chars / 1048576.0:F1} M chars, modules {id.Modules:x16}");
    }
#endif
}
#endif
