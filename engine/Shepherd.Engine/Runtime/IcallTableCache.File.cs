using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Shepherd.Hooks;
namespace Shepherd.Engine.Runtime;

/// <summary>Device kit 14.4, track boot, row (a): the icall table file's code (IcallTableCache.cs has the row's switches, the recorder and the plan) --
/// written, keyed, loaded, compared. A file of its own so that an app can be built without it (fix round: -p:ShepherdK144Boot=0, vita/shepherd/build.sh
/// SHEPHERD_K144_BOOT_CODE=0 -- by default the menu app 00011, which has no Derived AOT image and was a MiB step short; IcallTableCache.Off is then true:
/// kit 14.3's registry).</summary>
public static partial class IcallTableCache
{
    static readonly bool NegCtl = Check && Env("SHEPHERD_K144_ICTABLE_NEGCTL") == "1";
    const string Magic = "SHPDITAB"; const int Version = 2;   // (2, fix round: a type = its assembly's place in the loaded list + its full name)
    const int KeepPerBuild = 4;   // table files kept per engine build and profile (one per app / env that differs in the key)
    static string Prefix(Module m) => "table-" + m.ModuleVersionId.ToString("N") + "-" + (Profile.Name.Length > 0 ? Profile.Name : "default") + "-";
    static string PathFor(Module m, ulong key) => System.IO.Path.Combine(Program.Root, "cache", "icalls", Prefix(m) + key.ToString("x16") + ".bin");
    /// <summary>The key a table file's name carries: everything the bound table depends on besides the engine build itself (the name's MVID) -- the
    /// Hooks build, the profile, the manifest (json length + hash, rows), the physics level / core / polygon-path flags and the assemblies loaded
    /// when the registry starts (names, order, module ids). The file records the same values and Load compares them again.</summary>
    static ulong KeyOf(long jsonLen, ulong jsonHash, int rows, int level, byte flags, List<(string name, Guid mvid)> before)
    {
        var w = new W();
        w.G(typeof(Icalls).Module.ModuleVersionId); w.Str(Profile.Name); w.I64(jsonLen); w.I64((long)jsonHash); w.I32(rows); w.I32(level); w.U8(flags);
        w.I32(before.Count); foreach (var (n, g) in before) { w.Str(n); w.G(g); }
        return IcallManifest.ContentHash(w.Bytes());
    }
    /// <summary>Load's verdict on this start's file, for Write: refused before any assembly load (= replace it) / after them (= remove it, write nothing:
    /// this start's assembly list is not a clean start's).</summary>
    static string _replace, _drop, _refusedWhy;


    // ---------------------------------------------------------------- the file
    // "SHPDITAB" | u32 version (2) | 16 engine MVID | 16 Hooks MVID | str profile | i64 json length | u64 json hash | u32 rows | i32 phys level | u8 flags (1 phys on,
    // 2 sim, 4 polygon paths) | before: u32 n + (str name, 16 mvid) | after: same | binds: u32 n + (i32 token, str name, str key, i32 nids (-1 = no such
    // hook) + i32 ids) | i32 poly bound | i32 poly start | strings: u32 n + str | types: u32 n + (i32 index in "after", str full name) | slots: u32 n + (i32 id, u8 kind, payload: get/getinj i32 key + i32
    // type; set i32 key; const u8 code + i32 value; ptr nothing) | getter keys: u32 n + i32 key | i32 phys skipped | i64 counter | u64 checksum
    // (IcallManifest.ContentHash of every byte before it)
    sealed class W
    {
        readonly MemoryStream _m = new();
        public void I32(int v) { Span<byte> t = stackalloc byte[4]; BinaryPrimitives.WriteInt32LittleEndian(t, v); _m.Write(t); }
        public void I64(long v) { Span<byte> t = stackalloc byte[8]; BinaryPrimitives.WriteInt64LittleEndian(t, v); _m.Write(t); }
        public void U8(byte v) => _m.WriteByte(v);
        public void G(Guid g) => _m.Write(g.ToByteArray());
        public void Str(string s) { if (s == null) { I32(-1); return; } var x = Encoding.UTF8.GetBytes(s); I32(x.Length); _m.Write(x); }
        public void Raw(byte[] b) => _m.Write(b, 0, b.Length);
        public byte[] Bytes() => _m.ToArray();
        public byte[] Done() { var b = _m.ToArray(); var h = new byte[8]; BinaryPrimitives.WriteUInt64LittleEndian(h, IcallManifest.ContentHash(b)); return b.Concat(h).ToArray(); }
    }
    sealed class R
    {
        readonly byte[] _b; int _p; readonly int _end;
        public R(byte[] b) { _b = b; _end = b.Length - 8; }
        void Need(int n) { if (n < 0 || _p + n > _end) throw new FormatException("truncated"); }
        public int I32() { Need(4); int v = BinaryPrimitives.ReadInt32LittleEndian(_b.AsSpan(_p)); _p += 4; return v; }
        public long I64() { Need(8); long v = BinaryPrimitives.ReadInt64LittleEndian(_b.AsSpan(_p)); _p += 8; return v; }
        public byte U8() { Need(1); return _b[_p++]; }
        public Guid G() { Need(16); var g = new Guid(_b.AsSpan(_p, 16)); _p += 16; return g; }
        public string Str() { int n = I32(); if (n == -1) return null; Need(n); var s = Encoding.UTF8.GetString(_b, _p, n); _p += n; return s; }
        public int Count(int max) { int n = I32(); if (n < 0 || n > max) throw new FormatException("count"); return n; }
        public bool AtEnd => _p == _end;
    }

    static byte ConstCode(object v, out int x)
    {
        x = 0;
        switch (v)
        {
            case null: return 0;
            case bool b: x = b ? 1 : 0; return 1;
            case int i: x = i; return 2;
            case uint u: x = (int)u; return 3;
            case long l: x = (int)l; return l == x ? (byte)4 : (byte)255;
            case ulong ul: x = (int)ul; return ul == (ulong)x ? (byte)5 : (byte)255;
            case float f: x = BitConverter.SingleToInt32Bits(f); return 6;
            case double d: x = (int)d; return d == x && BitConverter.DoubleToInt64Bits(d) == BitConverter.DoubleToInt64Bits((double)x) ? (byte)7 : (byte)255;
            case ushort us: x = us; return 8;
            case string s: return s.Length == 0 ? (byte)9 : (byte)255;
            case byte by: x = by; return 10;
            default: return 255;
        }
    }
    static object ConstValue(byte code, int x) => code switch
    {
        0 => null, 1 => x != 0, 2 => x, 3 => (uint)x, 4 => (long)x, 5 => (ulong)(uint)x, 6 => BitConverter.Int32BitsToSingle(x), 7 => (double)x, 8 => (ushort)x,
        9 => "", 10 => (byte)x, _ => throw new FormatException("constant kind " + code),
    };

    /// <summary>After a slow Init (Vita profile, the row on): the file, when there is none for this engine build and key, or this start's Load refused
    /// the one there before any assembly load (it is replaced; check mode: always). A file Load refused after its assembly loads is removed and nothing is
    /// written (this start's loaded list is not a clean start's). Refuses quietly what it cannot record exactly (a bind outside the engine module, an
    /// unknown constant, a type outside the loaded assemblies): no file.</summary>
    public static void Write(Module mod, Recorder r, long jsonLen, ulong jsonHash, int rows, int level, byte flags)
    {
        if (Off || r == null) return;
        string pre = Note != null ? Note + "; " : "";
        if (_drop != null)
        {   // (refused after its assembly loads: this start's loaded list is not a clean start's -- the file goes, the next clean start makes it again)
            string d = _drop; _drop = null;
            try { File.Delete(d); Note = pre + "the file was refused after its assembly loads (" + _refusedWhy + "): removed, the next start makes it again (nothing written this start)"; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Note = pre + "the refused file could not be removed (" + e.GetType().Name + ")"; }
            return;
        }
        var path = PathFor(mod, KeyOf(jsonLen, jsonHash, rows, level, flags, r.Before));
        bool replacing = _replace != null && string.Equals(_replace, path, StringComparison.Ordinal); _replace = null;
        try
        {
            if (File.Exists(path) && !Check && !replacing) return;
            var w = new W();
            foreach (var c in Magic) w.U8((byte)c);
            w.I32(Version); w.G(mod.ModuleVersionId); w.G(typeof(Icalls).Module.ModuleVersionId); w.Str(Profile.Name);
            w.I64(jsonLen); w.I64((long)jsonHash); w.I32(rows); w.I32(level); w.U8(flags);
            foreach (var list in new[] { r.Before, r.After }) { w.I32(list.Count); foreach (var (n, g) in list) { w.Str(n); w.G(g); } }
            w.I32(r.Binds.Count);
            foreach (var (m, key, ids) in r.Binds)
            {
                if (m.Module != mod || !m.IsStatic) { Note = pre + "[k144] icall table: a hook outside the engine module (" + m.DeclaringType?.FullName + "::" + m.Name + "): not recorded"; return; }
                w.I32(m.MetadataToken); w.Str(m.Name); w.Str(key);
                if (ids == null) w.I32(-1); else { w.I32(ids.Length); foreach (var i in ids) w.I32(i); }
            }
            w.I32(r.PolyBound); w.I32(r.PolyStart);
            var strs = new List<string>(); var sIx = new Dictionary<string, int>(StringComparer.Ordinal);
            var types = new List<(int asm, string name)>(); var tIx = new Dictionary<Type, int>();
            int S(string s) { if (!sIx.TryGetValue(s, out int k)) { sIx[s] = k = strs.Count; strs.Add(s); } return k; }
            int T(Type t)
            {   // (a type = its assembly's place in the loaded list after the registry + its full name: Load asks that assembly for it, no name parse)
                if (t == null || t.FullName == null) return -1;
                if (tIx.TryGetValue(t, out int k)) return k;
                int ai = r.After.IndexOf((t.Assembly.FullName, t.Assembly.ManifestModule.ModuleVersionId)); if (ai < 0) return -1;
                tIx[t] = k = types.Count; types.Add((ai, t.FullName)); return k;
            }
            var slots = new W(); int nslots = 0;
            for (int id = 0; id < rows; id++)
            {
                byte k = r.Kind[id];
                if (k == KNone) continue;
                slots.I32(id); slots.U8(k); nslots++;
                if (k == KGet || k == KGetInj) { int ti = T(r.Rt[id]); if (ti < 0) { Note = pre + "[k144] icall table: a bag hook whose type it cannot record (none, no full name, or not in a loaded assembly): not recorded"; return; } slots.I32(S(r.Key[id])); slots.I32(ti); }
                else if (k == KSet) slots.I32(S(r.Key[id]));
                else if (k == KConst) { byte c = ConstCode(r.Val[id], out int x); if (c == 255) { Note = pre + "[k144] icall table: a stub constant it cannot record: not recorded"; return; } slots.U8(c); slots.I32(x); }
            }
            var gk = new List<int>(); foreach (var k in r.GetterKeys) gk.Add(S(k));
            w.I32(strs.Count); foreach (var s in strs) w.Str(s);
            w.I32(types.Count); foreach (var (ai, tn) in types) { w.I32(ai); w.Str(tn); }
            w.I32(nslots); w.Raw(slots.Bytes());
            w.I32(gk.Count); foreach (var k in gk) w.I32(k);
            w.I32(r.PhysSkipped); w.I64(r.Counter);
            var bytes = w.Done();
            var err = Render.GxpCache.WriteAtomic(path, bytes);
            string pruned = err == null ? Prune(mod, path) : "";
            Note = pre + (err == null ? "[k144] icall table " + (replacing ? "REWRITTEN (the file there was refused: " + _refusedWhy + ")" : "written") + " to cache/icalls/" + System.IO.Path.GetFileName(path) + " (" + bytes.Length.ToString() + " bytes: " + r.Binds.Count.ToString() + " binds, " + nslots.ToString() + " bag / stub slots): the next starts replay it" + pruned : "[k144] icall table: not written (" + err + ")");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException) { Note = pre + "[k144] icall table: not written (" + e.GetType().Name + ")"; }
    }
    /// <summary>At most <see cref="KeepPerBuild"/> table files of this engine build and profile (the newest by write time, <paramref name="keep"/> always):
    /// a key that changes with every start (an assembly list that moves) cannot fill the card.</summary>
    static string Prune(Module mod, string keep)
    {
        try
        {
            var dir = System.IO.Path.GetDirectoryName(keep);
            if (!Directory.Exists(dir)) return "";
            var others = new List<(DateTime t, string p)>();
            foreach (var f in Directory.GetFiles(dir, Prefix(mod) + "*.bin"))
                if (!string.Equals(f, keep, StringComparison.Ordinal)) others.Add((File.GetLastWriteTimeUtc(f), f));
            if (others.Count < KeepPerBuild) return "";
            others.Sort((a, b) => b.t.CompareTo(a.t));
            int n = 0; for (int k = KeepPerBuild - 1; k < others.Count; k++) { File.Delete(others[k].p); n++; }
            return "; " + n.ToString() + " older table file(s) of this build removed (" + KeepPerBuild.ToString() + " kept)";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return "; older files not pruned (" + e.GetType().Name + ")"; }
    }

    public static Plan Load(Module mod, long jsonLen, ulong jsonHash, int rows, int level, byte flags, Recorder checkAgainst, out string why)
    {
        why = null; _replace = _drop = _refusedWhy = null;
        bool load = checkAgainst == null;   // (=check: the slow path's own lists stand for the live state; nothing is loaded)
        var now = load ? Loaded() : checkAgainst.Before;
        var path = PathFor(mod, KeyOf(jsonLen, jsonHash, rows, level, flags, now));
        LastFile = System.IO.Path.GetFileName(path);
        bool exists = false, loadsMade = false;
        double f = 1000.0 / Stopwatch.Frequency; long q0 = Stopwatch.GetTimestamp(), q1 = q0, q2 = q0, q3 = q0, q4 = q0;
        try
        {
            if (!(exists = File.Exists(path))) { why = "no table for this engine build and key yet"; return null; }
            var b = File.ReadAllBytes(path);
            if (b.Length < 8 + 8 || Encoding.ASCII.GetString(b, 0, 8) != Magic) { why = "not a table file"; return Refused(path, why, false); }
            if (IcallManifest.ContentHash(b.AsSpan(0, b.Length - 8)) != BinaryPrimitives.ReadUInt64LittleEndian(b.AsSpan(b.Length - 8))) { why = "its checksum does not match (damaged)"; return Refused(path, why, false); }
            q1 = Stopwatch.GetTimestamp();
            var r = new R(b); for (int k = 0; k < 8; k++) r.U8();
            if (r.I32() != Version) { why = "another version"; return Refused(path, why, false); }
            if (r.G() != mod.ModuleVersionId) { why = "made by another engine build"; return Refused(path, why, false); }
            if (r.G() != typeof(Icalls).Module.ModuleVersionId) { why = "made with another Shepherd.Hooks build"; return Refused(path, why, false); }
            if (r.Str() != Profile.Name) { why = "made under another profile"; return Refused(path, why, false); }
            if (r.I64() != jsonLen || (ulong)r.I64() != jsonHash) { why = "made from another manifest (icalls.json)"; return Refused(path, why, false); }
            if (r.I32() != rows) { why = "another row count"; return Refused(path, why, false); }
            if (r.I32() != level || r.U8() != flags) { why = "made at another physics level / core / polygon-path row"; return Refused(path, why, false); }
            var before = new List<(string, Guid)>(); int nb = r.Count(4096); for (int k = 0; k < nb; k++) before.Add((r.Str(), r.G()));
            var after = new List<(string, Guid)>(); int na = r.Count(4096); for (int k = 0; k < na; k++) after.Add((r.Str(), r.G()));
            if (!now.SequenceEqual(before)) { why = "other assemblies were loaded when the registry started (" + now.Count.ToString() + " vs " + before.Count.ToString() + ")"; return Refused(path, why, false); }
            if (!load && !checkAgainst.After.SequenceEqual(after)) { why = "the slow path loaded other assemblies than the file records"; return Refused(path, why, false); }
            if (na < nb || !after.Take(nb).SequenceEqual(before)) { why = "a malformed assembly list"; return Refused(path, why, false); }
            int nbind = r.Count(1 << 16); var binds = new (MethodInfo m, string key, int[] ids)[nbind];
            var toks = new (int tok, string name)[nbind];
            for (int k = 0; k < nbind; k++)
            {
                int tok = r.I32(); string name = r.Str(), key = r.Str(); int nids = r.I32(); int[] ids = null;
                if (nids < -1 || nids > rows) { why = "a malformed bind"; return Refused(path, why, false); }
                if (nids >= 0) { ids = new int[nids]; for (int q = 0; q < nids; q++) { ids[q] = r.I32(); if ((uint)ids[q] >= (uint)rows) { why = "a bind's id out of range"; return Refused(path, why, false); } } }
                binds[k] = (null, key, ids); toks[k] = (tok, name);
            }
            int poly = r.I32(), polyStart = r.I32();
            if (polyStart < 0 || polyStart > nbind) { why = "a malformed polygon-path start"; return Refused(path, why, false); }
            int ns = r.Count(1 << 20); var strs = new string[ns]; for (int k = 0; k < ns; k++) strs[k] = r.Str();
            int nt = r.Count(1 << 16); var tasm = new int[nt]; var tnames = new string[nt];
            for (int k = 0; k < nt; k++) { tasm[k] = r.I32(); tnames[k] = r.Str(); if ((uint)tasm[k] >= (uint)na || tnames[k] == null) { why = "a type's assembly out of range"; return Refused(path, why, false); } }
            var kind = new byte[rows]; var keys = new string[rows]; var rti = new int[rows]; var vals = new object[rows];
            int nsl = r.Count(rows);
            for (int k = 0; k < nsl; k++)
            {
                int id = r.I32(); byte kd = r.U8();
                if ((uint)id >= (uint)rows || kind[id] != KNone) { why = "a slot out of range / twice"; return Refused(path, why, false); }
                kind[id] = kd;
                if (kd == KGet || kd == KGetInj) { int s = r.I32(), t = r.I32(); if ((uint)s >= (uint)ns || (uint)t >= (uint)nt) { why = "a slot's key / type out of range"; return Refused(path, why, false); } keys[id] = strs[s]; rti[id] = t; }
                else if (kd == KSet) { int s = r.I32(); if ((uint)s >= (uint)ns) { why = "a slot's key out of range"; return Refused(path, why, false); } keys[id] = strs[s]; }
                else if (kd == KConst) { byte c = r.U8(); int x = r.I32(); vals[id] = ConstValue(c, x); }
                else if (kd != KPtr) { why = "an unknown slot kind"; return Refused(path, why, false); }
            }
            int ng = r.Count(1 << 20); var gk = new List<string>(ng); for (int k = 0; k < ng; k++) { int s = r.I32(); if ((uint)s >= (uint)ns) { why = "a getter key out of range"; return Refused(path, why, false); } gk.Add(strs[s]); }
            int skipped = r.I32(); long counter = r.I64();
            if (!r.AtEnd) { why = "bytes after the table"; return Refused(path, why, false); }
            q2 = Stopwatch.GetTimestamp();
            // every hook resolved before anything is changed (the scan cache's rule: the token is a static method of that name)
            var byTok = new Dictionary<int, MethodInfo>();
            for (int k = 0; k < nbind; k++)
            {
                var (tok, name) = toks[k];
                if (!byTok.TryGetValue(tok, out var m))
                {
                    m = mod.ResolveMethod(tok) as MethodInfo;
                    if (m == null || m.Name != name || !m.IsStatic) { why = "token 0x" + tok.ToString("x8") + " is not " + name; return Refused(path, why, false); }
                    byTok[tok] = m;
                }
                binds[k].m = m;
            }
            q3 = Stopwatch.GetTimestamp();
            // the loads the slow path made, in its order; then the list must be the recorded one (names, order, module ids)
            int loads = 0;
            if (load) { foreach (var (n, _) in after.Skip(nb)) { loadsMade = true; Assembly.Load(new AssemblyName(n)); loads++; } }
            var live = AppDomain.CurrentDomain.GetAssemblies();
            if (!AsList(live).SequenceEqual(after)) { why = "after its assembly loads, the loaded assemblies are not the recorded ones"; return Refused(path, why, loadsMade); }
            long q3b = Stopwatch.GetTimestamp();
            var rt = new Type[rows]; var types = new Type[nt];
            for (int k = 0; k < nt; k++)
                if ((types[k] = live[tasm[k]].GetType(tnames[k], false, false)) == null || types[k].FullName != tnames[k]) { why = "type '" + tnames[k] + "' is not in " + after[tasm[k]].Item1; return Refused(path, why, loadsMade); }
            for (int id = 0; id < rows; id++) if (kind[id] is KGet or KGetInj) rt[id] = types[rti[id]];
            q4 = Stopwatch.GetTimestamp();
            return new Plan { Binds = binds, PolyBound = poly, PolyStart = polyStart, Kind = kind, Key = keys, Rt = rt, Val = vals, GetterKeys = gk, PhysSkipped = skipped, Counter = counter, Loads = loads,
                              MsRead = (q1 - q0) * f, MsParse = (q2 - q1) * f, MsTokens = (q3 - q2) * f, MsLoads = (q3b - q3) * f, MsTypes = (q4 - q3b) * f };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or ArgumentException or BadImageFormatException or FileNotFoundException or FileLoadException)
        { why = e.GetType().Name + ": " + e.Message; return exists ? Refused(path, why, loadsMade) : null; }
    }
    /// <summary>This start's file was refused: Write replaces it (refused before any assembly load) or removes it (after them). null for the caller.</summary>
    static Plan Refused(string path, string why, bool afterLoads)
    {
        _refusedWhy = why;
        if (afterLoads) _drop = path; else _replace = path;
        return null;
    }

    /// <summary>check mode: the slow path's recording against the file's plan, slot by slot. null = the same.</summary>
    public static string Compare(Recorder r, Plan p)
    {
        if (NegCtl)
        {   // (TEST) one recorded slot changed: the check must report it
            for (int id = 0; id < p.Kind.Length; id++) if (p.Kind[id] == KSet) { p.Key[id] += "x"; break; }
        }
        if (r.Binds.Count != p.Binds.Length) return r.Binds.Count.ToString() + " binds, the file " + p.Binds.Length.ToString();
        for (int k = 0; k < p.Binds.Length; k++)
        {
            var (m, key, ids) = r.Binds[k]; var (pm, pk, pids) = p.Binds[k];
            if (m.MetadataToken != pm.MetadataToken || m.Module != pm.Module || key != pk || (ids == null) != (pids == null) || ids != null && !ids.SequenceEqual(pids)) return "bind " + k.ToString() + " (" + key + ")";
        }
        if (r.PolyBound != p.PolyBound || r.PolyStart != p.PolyStart) return "the polygon-path binds";
        for (int id = 0; id < p.Kind.Length; id++)
        {
            if (r.Kind[id] != p.Kind[id]) return "slot " + id.ToString() + "'s kind";
            if (r.Kind[id] is KGet or KGetInj or KSet && !string.Equals(r.Key[id], p.Key[id], StringComparison.Ordinal)) return "slot " + id.ToString() + "'s key";
            if (r.Kind[id] is KGet or KGetInj && r.Rt[id] != p.Rt[id]) return "slot " + id.ToString() + "'s type";
            if (r.Kind[id] == KConst && !Equals(r.Val[id], p.Val[id])) return "slot " + id.ToString() + "'s constant";
            if (r.Kind[id] == KConst && (r.Val[id]?.GetType() != p.Val[id]?.GetType())) return "slot " + id.ToString() + "'s constant type";
        }
        if (!r.GetterKeys.SequenceEqual(p.GetterKeys)) return "the getter keys";
        if (r.PhysSkipped != p.PhysSkipped || r.Counter != p.Counter) return "the guard count / the stub counter";
        return null;
    }
}
