using System.Diagnostics;
using System.Reflection;
using Shepherd.Hooks;
namespace Shepherd.Engine;

/// <summary>Marks a static `object F(object[] a)` as the implementation of one Unity native hook. Key = manifest key,
/// or "Type::Method" to cover every overload. a[0] is `this` for instance hooks; write ref/out results back into a[i].
/// Profile = "vita": registered only under that SHEPHERD_PROFILE, after (and over) the default hooks; never bound otherwise.</summary>
/// Phys = n (physics Stage 1+, physics-plan-v2 Appendix A): bound only when SHEPHERD_PHYS is at level n or above and the core binds, in a last
/// pass (over the default and profile hooks); otherwise the table is exactly what it was without the hook (missing / auto-prop / inert).
[AttributeUsage(AttributeTargets.Method, AllowMultiple = true)]
public sealed class IcallAttribute : Attribute { public readonly string Key; public string Profile; public int Phys; public IcallAttribute(string key) => Key = key; }

public static class IcallRegistry
{
    public static string[] Names = Array.Empty<string>();
    public static readonly Dictionary<string, int> MissingHits = new();
    public static int Implemented;
    /// <summary>Where the rows came from (icalls.bin / icalls.json, and why), for the log.</summary>
    public static string Source = "";

    /// <summary>kit #4 boot (B-1): SHEPHERD_ICALL_BAKE = unset/1 (icalls.bin when it was made from this icalls.json: its length and content
    /// hash, else icalls.json) | 0 (always icalls.json, the pre-kit-4 input) | verify (also parse the json and compare every row). The
    /// content hash's cost is on the icalls line ("read + hashed in N ms").</summary>
    static readonly string BakeMode = (Environment.GetEnvironmentVariable("SHEPHERD_ICALL_BAKE") ?? "1").Trim().ToLowerInvariant();

    static double Ms(long t0) => (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
    /// <summary>Kit 14.4 boot (row a): the rows came from icalls.bin made from the icalls.json of this length and content hash (the table file's key).</summary>
    static bool RowsFromBin; static long RowsJsonLen; static ulong RowsJsonHash;

    /// <summary>The manifest rows: from icalls.bin next to <paramref name="manifestPath"/> when it is there and was made from this
    /// icalls.json (same length and content hash: one read of the json, no parse), else from icalls.json itself (read in one call; it
    /// used to be read in 4 KiB pieces, 915 calls on the device's card).</summary>
    public static IcallRow[] LoadRows(string manifestPath)
    {
        var bin = IcallManifest.BakePath(manifestPath);
        byte[] json = null;
        if (BakeMode != "0" && BakeMode != "off" && File.Exists(bin))
        {
            long jsonLen = new FileInfo(manifestPath).Length;
            var rows = IcallManifest.Read(File.ReadAllBytes(bin), jsonLen, out var hash, out var why);
            if (rows != null)
            {
                long th = Stopwatch.GetTimestamp();
                ulong have; bool pieces = IcallManifest.HashInPieces && BakeMode != "verify";
                Runtime.K15Boot.Checkpoint(3);   // kit 15 boot: a place the engine's boot may stop (Runtime/K15Boot.cs; off: one field test)
                if (pieces && Runtime.K15Boot.On) IcallManifest.PieceDone = Runtime.K15Boot.ManifestPiece;   // (kit 15 boot: and one per piece of the hash)
                if (pieces) have = IcallManifest.ContentHashFile(manifestPath, out _);   // kit 14.4 mem: the manifest never in one array (SHEPHERD_K144_JSONHASH=0: kit 14.3)
                else { json = File.ReadAllBytes(manifestPath); have = IcallManifest.ContentHash(json); }
                IcallManifest.PieceDone = null;
                double hashMs = Ms(th);
                if (have != hash) why = $"stale: made from another {jsonLen}-byte icalls.json (content hash {hash:x16}, this one {have:x16})";
                else if (BakeMode == "verify" && IcallManifest.Diff(IcallManifest.FromJson(json), rows) is { } d) why = "verify: rows differ: " + d;
                if (why != null) rows = null;
                else Source = BakeMode == "verify" ? "icalls.bin (verified against icalls.json: content hash and every row)"
                    : $"icalls.bin ({new FileInfo(bin).Length} bytes, made from this icalls.json: {jsonLen} bytes, content hash {have:x16}, {(pieces ? "hashed in pieces" : "read + hashed")} in {hashMs:F0} ms)";   // (kit 14.4 mem, verify round: the line names the arm)
            }
            if (rows != null) { RowsFromBin = true; RowsJsonLen = jsonLen; RowsJsonHash = hash; return rows; }   // (kit 14.4 boot: the table file's key)
            Log.Warn($"[Icall] {bin}: {why}; parsing icalls.json instead");
            Source = "icalls.json (the bake was refused: " + why + ")";
        }
        else Source = BakeMode is "0" or "off" ? "icalls.json (SHEPHERD_ICALL_BAKE=0)" : "icalls.json (no icalls.bin next to it: tools/IcallBake makes one)";
        return IcallManifest.FromJson(json ?? File.ReadAllBytes(manifestPath));
    }

    public static void Init(string manifestPath)
    {
        long t0 = Stopwatch.GetTimestamp();
        var rows = LoadRows(manifestPath);
        double tRows = Ms(t0); long t1 = Stopwatch.GetTimestamp();
        Names = new string[rows.Length];
        for (int i = 0; i < rows.Length; i++) Names[i] = rows[i].Key;
        Icalls.Init(Names.Length, Names);
        Runtime.K15Boot.Checkpoint(5);   // kit 15 boot: a place the engine's boot may stop (Runtime/K15Boot.cs; off: one field test)
        // kit 14.4 boot (row a, Runtime/IcallTableCache.cs): the bound table replayed from the file made by an earlier start / the kit's VLX boot (the
        // slow path below when there is none or it does not match: it records what it binds and writes the file). SHEPHERD_K144_ICTABLE=0: kit 14.3.
        Runtime.IcallTableCache.Recorder rec = null;
#if SHEPHERD_NO_K144BOOT
        if (Profile.Vita && RowsFromBin) Runtime.IcallTableCache.Note = "[k144] icall table: this app's engine was built without the row (SHEPHERD_K144_BOOT_CODE=0, build.sh): kit 14.3's registry";
#else
        int tLevel = 0; byte tFlags = 0;
        if (Profile.Vita && !Runtime.IcallTableCache.Off && RowsFromBin)
        {
            tLevel = Physics.PhysConfig.Level;
            bool sim = tLevel >= 1 && Physics.PhysWorld.Sim, poly = false;
#if !SHEPHERD_NO_PHYS
            poly = Physics.PhysConfig.On && Runtime.K13Basec.PolyPathsAt(tLevel);
#endif
            tFlags = (byte)((Physics.PhysConfig.On ? 1 : 0) | (sim ? 2 : 0) | (poly ? 4 : 0));
            if (!Runtime.IcallTableCache.Check && FromTable(rows, t0, tRows, t1, tLevel, tFlags)) return;
            rec = new Runtime.IcallTableCache.Recorder(rows.Length) { Before = Runtime.IcallTableCache.Loaded(), Sim = sim, Poly = poly };
        }
#endif
        // key -> id; an [Icall] key that is no row's key binds every overload of that name ("Type::Method" for the rows whose keys
        // carry a signature: the Rewriter adds "(param types)" only to overloaded names, so only those rows need the base-name map)
        var exact = new Dictionary<string, int>(Names.Length); var byBase = new Dictionary<string, List<int>>();
        for (int i = 0; i < Names.Length; i++)
        {
            exact[Names[i]] = i;
            var b = Names[i]; int p = b.IndexOf('(');
            if (p > 0) (byBase.TryGetValue(b = b[..p], out var l) ? l : byBase[b] = new List<int>()).Add(i);
        }
        double tNames = Ms(t1); long t2 = Stopwatch.GetTimestamp();
        Runtime.K15Boot.Checkpoint(6);
        // the hooks to bind, in bind order: every [Icall] method's keys in scan order, then the profile's hooks over them. Under the Vita
        // profile the list can come from Runtime/IcallScanCache.cs (kit #5 B4: the engine module's MVID, method tokens + keys; no scan)
        var binds = Profile.Vita ? Runtime.IcallScanCache.Load(typeof(IcallRegistry).Module) : null;
        List<(MethodInfo m, int level, string key)> physHooks = null;   // physics Stage 1+ (k6-physics): the [Icall(Phys = n)] hooks
        bool scanned = binds == null;
        if (binds == null)
        {
            var loadedBefore = Profile.Vita ? AppDomain.CurrentDomain.GetAssemblies() : null;   // (the scan loads assemblies: the cache replays them)
            binds = new List<(MethodInfo m, string key)>(); var profiled = new List<(MethodInfo m, string key)>();
            physHooks = new List<(MethodInfo m, int level, string key)>();
            foreach (var t in typeof(IcallRegistry).Assembly.GetTypes())
                foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic))
                {
                    if (!m.IsDefined(typeof(IcallAttribute), true)) continue;   // (the attribute decode below only for the ~1,200 hooks of ~2,500 static methods)
                    foreach (var a in m.GetCustomAttributes<IcallAttribute>())
                    {
                        if (a.Phys > 0) { physHooks.Add((m, a.Phys, a.Key)); continue; }   // physics level hooks: never in the cached list; bound last, at their level (below)
                        if (a.Profile != null) { if (a.Profile == Profile.Name) profiled.Add((m, a.Key)); continue; }   // profile hooks: second pass
                        binds.Add((m, a.Key));
                    }
                }
            binds.AddRange(profiled);
            if (Profile.Vita) Runtime.IcallScanCache.ScanDone(loadedBefore);   // (the assemblies the scan loaded; no I/O, no log)
            if (Physics.PhysConfig.Level >= 1 && Physics.PhysHooks.Outside(physHooks) is { } outside) Log.Warn(outside);
        }
        foreach (var (m, key) in binds) Bind(m, key);
        // the cache's file and log line after the binds (a log line before them made the console's first write -- and its assembly load
        // -- come earlier than in a scanned start)
        if (Profile.Vita) Runtime.IcallScanCache.After(typeof(IcallRegistry).Module, scanned ? binds : null);
        // physics Stage 1+ (k8-physics merge of k6-physics): the level's hooks bound last, only at their level and only with a core (the order
        // k6-physics bound them: after every other hook, in scan order). Level 0 / none never asks for the core and binds none of them. A
        // cached start (no scan) reads them from the physics icall classes alone (Physics.PhysHooks: the same methods in the same order).
        if (Physics.PhysConfig.Level >= 1 && Physics.PhysWorld.Sim)
            foreach (var (m, level, key) in physHooks ?? Physics.PhysHooks.Scan())
                if (Physics.PhysConfig.Level >= level) Bind(m, key);
        if (rec != null) rec.PolyStart = rec.Binds.Count;
#if !SHEPHERD_NO_PHYS
        // kit #13 basec (Runtime/K13Basec.cs, SHEPHERD_K13_POLYPATHS): below level 4 the PolygonCollider2D / EdgeCollider2D path hooks read the
        // typed records too (the base's bounds polygon: Follower.EnsureWithinBounds, LocationManager's structure placement). Default: level 0 off the
        // Vita host only (no core: record reads / writes only); off = unbound (kit #12)
        if (Physics.PhysConfig.On && Runtime.K13Basec.PolyPathsAt(Physics.PhysConfig.Level))
        {
            int nb = 0; foreach (var (m, key) in Physics.Physics2DPaths.BelowLevel4()) { Bind(m, key); nb++; }
            Runtime.K13Basec.PolyPathsBound = nb;
            if (rec != null) rec.PolyBound = nb;
            Log.Info($"[k13 basec] physics level {Physics.PhysConfig.Level}: {nb} PolygonCollider2D / EdgeCollider2D path hooks bound from the records (SHEPHERD_K13_POLYPATHS=0: unbound, kit #12)");
        }
#endif
        void Bind(MethodInfo m, string key)
        {
            var del = (IcallImpl)Delegate.CreateDelegate(typeof(IcallImpl), m);
            var ids = exact.TryGetValue(key, out var id) ? new List<int> { id } : byBase.GetValueOrDefault(key);
            rec?.Bind(m, key, ids);   // (kit 14.4 boot: what this bind wrote, for the table file)
            if (ids == null) { Log.Warn($"[Icall] no such hook: {key}"); return; }
            foreach (var i in ids) { if (Icalls.Table[i] == null) Implemented++; Icalls.Table[i] = del; }
        }
        Runtime.K15Boot.Checkpoint(7);   // kit 15 boot (the review's finding 6): the slow path's places too, as the replay's -- with only 6 its ~1.3 s to the GL gate had none
        double tBind = Ms(t2); long t3 = Stopwatch.GetTimestamp();
        Shepherd.Engine.Impl.AutoProps.Register(rows, rec);
        double tAuto = Ms(t3); long t4 = Stopwatch.GetTimestamp();
        Shepherd.Engine.Impl.InertStubs.Register(rows, rec);
        double tInert = Ms(t4);
        Runtime.K15Boot.Checkpoint(8);
#if !SHEPHERD_NO_K144BOOT
        if (rec != null)
        {   // kit 14.4 boot (row a): the file for the next starts (or, =check, the file replayed into a second table and compared slot by slot)
            rec.After = Runtime.IcallTableCache.Loaded();
            if (Runtime.IcallTableCache.Check)
            {
                var plan = Runtime.IcallTableCache.Load(typeof(IcallRegistry).Module, RowsJsonLen, RowsJsonHash, rows.Length, tLevel, tFlags, rec, out var cwhy);
                if (plan == null) { Log.Info("[k144] icall table CHECK: no file to compare (" + cwhy + ")"); Runtime.IcallTableCache.Write(typeof(IcallRegistry).Module, rec, RowsJsonLen, RowsJsonHash, rows.Length, tLevel, tFlags); }
                else
                {
                    string d = Runtime.IcallTableCache.Compare(rec, plan);
                    Log.Info("[k144] icall table CHECK: the table made here against the file's replay: " + rec.Binds.Count.ToString() + " binds, " + rows.Length.ToString() + " slots, the getter keys, the counts -- " + (d == null ? "0 differences -- PASS" : "DIFFERS at " + d + " -- FAIL"));
                }
            }
            else Runtime.IcallTableCache.Write(typeof(IcallRegistry).Module, rec, RowsJsonLen, RowsJsonHash, rows.Length, tLevel, tFlags);
            Runtime.K15Boot.Checkpoint(9);   // (kit 15 boot: the table file written / checked)
        }
#endif
        Finish(t0, tRows, tNames, tBind, tAuto, tInert);
    }

    /// <summary>The registry's last steps, the same after the slow path and the table's replay.</summary>
    static void Finish(long t0, double tRows, double tNames, double tBind, double tAuto, double tInert)
    {
        Icalls.OnMissing = i => { lock (MissingHits) MissingHits[Names[i]] = 1; Log.Write("MIS", Names[i]); };
        long t5 = Stopwatch.GetTimestamp();
        Runtime.K9Typed.Bind();   // kit #9 track runtime: the typed twins (lever 10, D6) and the E5 mirrors, over the hooks bound above
        double tTyped = Ms(t5);   // (kit 14.4 boot, fix round: its own part on the line -- the replay's and the slow path's totals compared part by part)
        Log.Info($"icalls: {Implemented} implemented of {Names.Length}");
        if (Runtime.IcallTableCache.Note != null) { Log.Info(Runtime.IcallTableCache.Note); Runtime.IcallTableCache.Note = null; }
        Log.Info($"icalls: rows from {Source}; registry up in {Ms(t0):F0} ms (rows {tRows:F0}, names {tNames:F0}, [Icall] scan + bind {tBind:F0}, auto-props {tAuto:F0}, inert stubs {tInert:F0}, typed twins {tTyped:F0}){Runtime.K15Boot.StopNote()}");
        if (Environment.GetEnvironmentVariable("SHEPHERD_ICALL_DUMP") is { Length: > 0 } dump) Dump(dump);
#if !SHEPHERD_EBOOT
        Diag.K9IcallAlloc.Wrap();   // kit #9 engine: SHEPHERD_K9_ICALL_ALLOC=<from>:<to> (Mac measurement; unset: nothing wrapped)
#endif
    }

#if !SHEPHERD_NO_K144BOOT
    /// <summary>Kit 14.4 boot (row a): the table replayed from its file (Runtime/IcallTableCache.cs) -- false = no file / it does not match (nothing was
    /// written: the slow path runs). The same binds in the same order (one delegate per bind, the same ids, the same "no such hook" lines), the
    /// polygon-path line at its place, the property-bag hooks and the stubs from the same factories, the same counts.</summary>
    static bool FromTable(IcallRow[] rows, long t0, double tRows, long t1, int level, byte flags)
    {
        var plan = Runtime.IcallTableCache.Load(typeof(IcallRegistry).Module, RowsJsonLen, RowsJsonHash, rows.Length, level, flags, null, out var why);
        if (plan == null) { Runtime.IcallTableCache.Note = "[k144] icall table: made here (" + why + ")"; return false; }
        Runtime.K15Boot.Checkpoint(6);
        double tNames = Ms(t1); long t2 = Stopwatch.GetTimestamp();
        for (int k = 0; k < plan.Binds.Length; k++)
        {
            var (m, key, ids) = plan.Binds[k];
            var del = (IcallImpl)Delegate.CreateDelegate(typeof(IcallImpl), m);
            if (ids == null) { Log.Warn($"[Icall] no such hook: {key}"); continue; }
            foreach (var i in ids) { if (Icalls.Table[i] == null) Implemented++; Icalls.Table[i] = del; }
        }
#if !SHEPHERD_NO_PHYS
        if ((flags & 4) != 0) PolyLine(level, plan.PolyBound);   // (the polygon-path binds are the last ones: the slow path's line comes right after them)
#endif
        Runtime.K15Boot.Checkpoint(7);
        double tBind = Ms(t2); long t3 = Stopwatch.GetTimestamp();
        Shepherd.Engine.Impl.AutoProps.Replay(plan);
        double tAuto = Ms(t3); long t4 = Stopwatch.GetTimestamp();
        Shepherd.Engine.Impl.InertStubs.Replay(plan);
        double tInert = Ms(t4);
        Runtime.K15Boot.Checkpoint(8);
        Runtime.IcallTableCache.Note = "[k144] icall table: replayed from cache/icalls/" + Runtime.IcallTableCache.LastFile + " (" + plan.Binds.Length.ToString() + " binds, " + plan.Loads.ToString() +
            " assembly load(s) as the slow path made them, no type scan, no name maps, no property / stub search; the file's load " + (plan.MsRead + plan.MsParse + plan.MsTokens + plan.MsLoads + plan.MsTypes).ToString("F0") +
            " ms = read + checksum " + plan.MsRead.ToString("F0") + ", parse " + plan.MsParse.ToString("F0") + ", hook tokens " + plan.MsTokens.ToString("F0") + ", assembly loads " + plan.MsLoads.ToString("F0") +
            ", types " + plan.MsTypes.ToString("F0") + " -- inside 'names' below); SHEPHERD_K144_ICTABLE=0 = kit 14.3";
        Finish(t0, tRows, tNames, tBind, tAuto, tInert);
        return true;
    }
#if !SHEPHERD_NO_PHYS
    static void PolyLine(int level, int nb)
    {
        Runtime.K13Basec.PolyPathsBound = nb;
        Log.Info($"[k13 basec] physics level {level}: {nb} PolygonCollider2D / EdgeCollider2D path hooks bound from the records (SHEPHERD_K13_POLYPATHS=0: unbound, kit #12)");
    }
#endif
#endif   // (!SHEPHERD_NO_K144BOOT)

    /// <summary>SHEPHERD_ICALL_DUMP=&lt;file&gt; (kit #4 check): one line per id after Init -- what fills the slot: nothing, an [Icall] method,
    /// or a registry closure (AutoProps / InertStubs) with its captured values. Two runs whose dumps are equal bound the same table.</summary>
    public static void Dump(string path)
    {
        static string Val(object v) => v switch { null => "null", Type t => "type:" + t.AssemblyQualifiedName, string s => "\"" + s + "\"", _ => v.GetType().FullName + ":" + v };
        // a closure's captured values, nested display classes flattened (which class a value sits in is the compiler's choice)
        static IEnumerable<string> Captures(object target, int depth)
        {
            if (target == null || depth > 4) yield break;
            foreach (var f in target.GetType().GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic))
            {
                var v = f.GetValue(target);
                if (v != null && v.GetType().Name.Contains("<>")) { foreach (var c in Captures(v, depth + 1)) yield return c; }
                else if (v is not Delegate) yield return f.Name + "=" + Val(v);   // (not the compiler's cached-delegate fields)
            }
        }
        var lines = new List<string>(Names.Length);
        for (int i = 0; i < Names.Length; i++)
        {
            var d = Icalls.Table[i];
            string what;
            if (d == null) what = "-";
            else if (d.Method.IsDefined(typeof(IcallAttribute), true)) what = "icall " + d.Method.DeclaringType.FullName + "::" + d.Method.Name;
            else
            {
                // a closure: its method's role (the lambda's name without the compiler's ordinals) and the values it captured
                var role = System.Text.RegularExpressions.Regex.Replace(d.Method.DeclaringType.FullName + "::" + d.Method.Name, @"(DisplayClass|b__|c__)\d+(_\d+)?", "$1#");
                var fields = string.Join(" ", Captures(d.Target, 0).OrderBy(x => x, StringComparer.Ordinal));
                what = "closure " + role + " " + fields;
            }
            lines.Add($"{i}\t{Names[i]}\t{what}");
        }
        File.WriteAllLines(path, lines);
        Log.Info($"icalls: table dump -> {path}");
    }

    /// <summary>Kit 15 memdive ("End-of-run reports never run out of memory", SHEPHERD_K15_REPORTS): the two files of <see cref="Report"/> with the same
    /// bytes, made without a large object -- no array of every icall's count (9,459 longs: 75 KB), no list grown past sgen's 8,000-byte small-object
    /// limit: the hit lines are counted first, made into sorted runs of at most 1,000 (4,000 bytes of references each, however many icalls were
    /// hit) and merged as they are written. (Verify round: one array per file was a large object above ~2,000 hit icalls.)</summary>
    static void ReportK15(string path)
    {
        int run = Diag.SimStats.K15Check ? 64 : 1000;   // (the Mac's check arm: short runs, so its menu route merges several)
        int nm = K15Write(path, K15Runs(true, run), null);
        K15Write(Path.Combine(Path.GetDirectoryName(path)!, "icall-hits.txt"), K15Runs(false, run), Icalls.Counting ? null : NoCounts);
        Log.Info($"missing icalls hit: {nm} (see {path})");
    }
    const string NoCounts = "# no counts: SHEPHERD_ICALL_HITS=0 (kit #11 player build) -- SHEPHERD_K11_PLAYER=0 or SHEPHERD_ICALL_HITS=1 counts every icall";
    static string K15Line(int i, long h, bool missing) => missing ? $"{h,9}  {Names[i]}" : $"{h,9}  {(Icalls.Table[i] == null ? "-" : "+")} {Names[i]}";
    /// <summary>The hit lines (the missing icalls only, or every one), in runs of at most <paramref name="run"/>, each sorted descending (ordinal).</summary>
    static string[][] K15Runs(bool missing, int run)
    {
        int n = 0;
        for (int i = 0; i < Names.Length; i++) if (Icalls.HitCount(i) > 0 && (!missing || Icalls.Table[i] == null)) n++;
        var runs = new string[(n + run - 1) / run][]; int r = 0, k = 0;
        Comparison<string> desc = static (a, b) => string.CompareOrdinal(b, a);
        for (int i = 0; i < Names.Length && r < runs.Length; i++)
        {
            long h = Icalls.HitCount(i); if (h <= 0 || (missing && Icalls.Table[i] != null)) continue;
            var a = runs[r] ??= new string[Math.Min(run, n - r * run)];
            a[k++] = K15Line(i, h, missing);
            if (k == a.Length) { Array.Sort(a, desc); r++; k = 0; }   // (a count that rose between the two passes adds no line: another thread's icall)
        }
        if (k > 0) { Array.Resize(ref runs[r], k); Array.Sort(runs[r], desc); r++; }
        if (r < runs.Length) Array.Resize(ref runs, r);
        return runs;
    }
    /// <summary>The runs merged into one descending list, written line by line (File.WriteAllLines' bytes: UTF-8 without a BOM, a newline after each line).</summary>
    static int K15Write(string path, string[][] runs, string head)
    {
        var at = new int[runs.Length]; int n = 0;
        using var w = new StreamWriter(path, false);
        if (head != null) w.WriteLine(head);
        while (true)
        {
            int b = -1;
            for (int r = 0; r < runs.Length; r++)
                if (at[r] < runs[r].Length && (b < 0 || string.CompareOrdinal(runs[r][at[r]], runs[b][at[b]]) > 0)) b = r;
            if (b < 0) return n;
            w.WriteLine(runs[b][at[b]++]); n++;
        }
    }
    public static void Report(string path)
    {
#if SHEPHERD_EBOOT
        ReportK15(path);   // (the eboots carry the new path only: the same bytes; code room)
#else
        if (Diag.SimStats.K15)
        {
            string oldMiss = null, oldAll = null;
            if (Diag.SimStats.K15Check) { OldLines(out var m, out var a); oldMiss = Joined(m); oldAll = Joined(a); }   // (the old path's bytes from the same counts, before the new path writes)
            ReportK15(path);
            if (oldMiss != null)
            {
                Diag.SimStats.CheckLine("missing-icalls.txt", oldMiss, File.ReadAllText(path));
                Diag.SimStats.CheckLine("icall-hits.txt", oldAll, File.ReadAllText(Path.Combine(Path.GetDirectoryName(path)!, "icall-hits.txt")));
            }
            return;
        }
        OldLines(out var lines, out var all);
        File.WriteAllLines(path, lines);
        File.WriteAllLines(Path.Combine(Path.GetDirectoryName(path)!, "icall-hits.txt"), all);
        Log.Info($"missing icalls hit: {lines.Count} (see {path})");
#endif
    }
#if !SHEPHERD_EBOOT
    /// <summary>Kit 14.4's report lines (SHEPHERD_K15_REPORTS=0, and the check arm's reference).</summary>
    static void OldLines(out List<string> lines, out List<string> all)
    {
        lines = new List<string>(); var hits = Icalls.HitCounts();   // (kit #6 fps: the counts as one array, Icalls.Hits + the 32-bit counters)
        for (int i = 0; i < Names.Length; i++)
            if (hits[i] > 0 && Icalls.Table[i] == null) lines.Add($"{hits[i],9}  {Names[i]}");
        lines.Sort((a, b) => string.CompareOrdinal(b, a));
        all = new List<string>();
        for (int i = 0; i < Names.Length; i++) if (hits[i] > 0) all.Add($"{hits[i],9}  {(Icalls.Table[i] == null ? "-" : "+")} {Names[i]}");
        all.Sort((a, b) => string.CompareOrdinal(b, a));
        if (!Icalls.Counting) all.Insert(0, NoCounts);
    }
    static string Joined(List<string> l) { var sb = new System.Text.StringBuilder(); foreach (var x in l) sb.Append(x).Append(Environment.NewLine); return sb.ToString(); }
#endif
}
