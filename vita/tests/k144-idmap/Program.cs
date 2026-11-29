// Kit 14.4 mem, verify round (vita/notes/kit14-4-mem.md): checks of the compact id table (Shepherd.Engine.Native.IdMap, Objects.ById) against
// .NET's Dictionary<int, NObj> -- the oracle whose observable behaviour it must keep. Each mode exits 1 on any failure. The table's mode is
// SHEPHERD_K144_IDMAP, read once when the type is first used: each mode below sets it before that (one mode per process).
//   random [seed] [n]  compact mode; a random sequence of the engine's operations (insert under two id counters as Bind does, removal as Kill,
//                      overwrite as kit #13's tombstones, hits and misses) grown to n live entries (default 450,000: past the bucket table's
//                      growths at 196,608 and 393,216, beyond any measured walk) and shrunk again; after every operation the answer, the count;
//                      every 4,096 operations the whole enumeration (foreach and Values.CopyTo) element for element.
//   enum               the enumerator's rules against the Dictionary's: an overwrite and a removal during an enumeration go on (the same
//                      sequence), an insert makes the next MoveNext throw InvalidOperationException in both.
//   check [seed]       SHEPHERD_K144_IDMAP=check: the same random sequence (smaller); the table's own check must count 0 differences and
//                      some full order checks.
//   negctl [seed]      SHEPHERD_K144_IDMAP=negctl (the seeded fault: an insert takes the second most recently freed entry): the table's
//                      own check must count differences AND this program's comparison must see the order differ -- both negative controls.
//   all                the four in child processes; exit 0 only if every one passed.
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.Loader;
using Shepherd.Engine.Native;

const string UnityDir = "$SHEPHERD_REPO/runtime/Managed";
AssemblyLoadContext.Default.Resolving += (ctx, name) => { var p = Path.Combine(UnityDir, name.Name + ".dll"); return File.Exists(p) ? ctx.LoadFromAssemblyPath(p) : null; };
var mode = args.Length > 0 ? args[0] : "all";
int seed = args.Length > 1 ? int.Parse(args[1]) : 14;
if (mode == "all")
{
    int bad = 0;
    foreach (var m in new[] { "random", "enum", "check", "negctl" })
    {
        var psi = new ProcessStartInfo(Environment.ProcessPath, $"\"{typeof(Checks).Assembly.Location}\" {m} {seed}") { RedirectStandardOutput = true };
        if (Path.GetFileNameWithoutExtension(Environment.ProcessPath) != "dotnet") psi = new ProcessStartInfo(Environment.ProcessPath, $"{m} {seed}") { RedirectStandardOutput = true };
        var p = Process.Start(psi); var o = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        foreach (var l in o.Split('\n')) if (l.StartsWith("IDMAP")) Console.WriteLine(l);
        Console.WriteLine($"  {m}: exit {p.ExitCode}"); if (p.ExitCode != 0) bad++;
    }
    Console.WriteLine(bad == 0 ? "IDMAP ALL PASS" : $"IDMAP ALL FAIL ({bad} of 4)");
    return bad == 0 ? 0 : 1;
}
Environment.SetEnvironmentVariable("SHEPHERD_K144_IDMAP", mode switch { "check" => "check", "negctl" => "negctl", _ => null });
Shepherd.Engine.Log.Echo = false;
return Checks.Run(mode, seed, args.Length > 2 ? int.Parse(args[2]) : 450_000);

static class Checks
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static int Run(string mode, int seed, int n) => mode switch
    {
        "random" => Random(seed, n, false),
        "check" => Check(seed),
        "negctl" => NegCtl(seed),
        "enum" => Enum(),
        _ => Usage()
    };
    static int Usage() { Console.WriteLine("usage: IdMapCheck random [seed] [n] | enum | check [seed] | negctl [seed] | all [seed]"); return 2; }

    /// <summary>Drives map and a Dictionary with the same operations; returns the number of mismatches this program saw.</summary>
    static long Drive(IdMap map, Dictionary<int, NObj> d, int seed, int target, int checkEvery, bool stopOnFirst, out long ops, out long orderChecks)
    {
        var rng = new Random(seed); var keys = new List<int>(); int nextAsset = 2, nextRuntime = -2; long bad = 0, op = 0; orderChecks = 0;
        var tomb = new NObj { Destroyed = true };
        void Fail(string what) { bad++; if (bad <= 5) Console.WriteLine($"IDMAP mismatch after {op:N0} operations: {what}"); }
        // grow to target with churn, then shrink to a tenth with churn, then grow again to half
        foreach (var (goal, grow) in new[] { (target, true), (target / 10, false), (target / 2, true) })
        {
            while (grow ? keys.Count < goal : keys.Count > goal)
            {
                op++;
                int r = rng.Next(100);
                if (r < (grow ? 55 : 25))
                {   // insert (Bind): a fresh id from one of the two counters
                    int k = rng.Next(2) == 0 ? (nextAsset += 2) : (nextRuntime -= 2); var v = new NObj();
                    map[k] = v; d[k] = v; keys.Add(k);
                }
                else if (r < (grow ? 80 : 85) && keys.Count > 0)
                {   // remove (Kill): a random live key
                    int i = rng.Next(keys.Count); int k = keys[i]; keys[i] = keys[^1]; keys.RemoveAt(keys.Count - 1);
                    bool a = map.Remove(k), b = d.Remove(k); if (a != b || !a) Fail($"remove {k}: {a} vs {b}");
                }
                else if (r < 90 && keys.Count > 0)
                {   // overwrite in place (kit #13's tombstone / restore)
                    int k = keys[rng.Next(keys.Count)]; var v = rng.Next(2) == 0 ? tomb : new NObj(); map[k] = v; d[k] = v;
                }
                else
                {   // lookups: a live key, an absent key
                    int k = keys.Count > 0 && rng.Next(2) == 0 ? keys[rng.Next(keys.Count)] : rng.Next(int.MinValue, int.MaxValue) | 1;   // (odd: never an engine id)
                    bool a = map.TryGetValue(k, out var va), b = d.TryGetValue(k, out var vb);
                    if (a != b || !ReferenceEquals(va, vb)) Fail($"lookup {k}"); if (map.ContainsKey(k) != b) Fail($"contains {k}");
                    if (b && !ReferenceEquals(map[k], vb)) Fail($"indexer {k}");
                }
                if (map.Count != d.Count) Fail($"count {map.Count} vs {d.Count}");
                if (op % checkEvery == 0 && Order(map, d, Fail)) orderChecks++;
                if (stopOnFirst && bad > 0) { ops = op; return bad; }
            }
            if (Order(map, d, Fail)) orderChecks++;
        }
        ops = op; return bad;
    }
    /// <summary>The whole enumeration, foreach and CopyTo, element for element.</summary>
    static bool Order(IdMap map, Dictionary<int, NObj> d, Action<string> fail)
    {
        var a = new NObj[map.Count + 3]; map.Values.CopyTo(a, 3); var b = new NObj[d.Count]; d.Values.CopyTo(b, 0);
        for (int i = 0; i < b.Length; i++) if (!ReferenceEquals(a[i + 3], b[i])) { fail($"CopyTo order at {i}"); return false; }
        int j = 0; using var e = d.Values.GetEnumerator();
        foreach (var v in map.Values) { if (!e.MoveNext() || !ReferenceEquals(v, e.Current)) { fail($"foreach order at {j}"); return false; } j++; }
        if (e.MoveNext()) { fail($"foreach length {j}"); return false; }
        return true;
    }

    static int Random(int seed, int n, bool quiet)
    {
        var sw = Stopwatch.StartNew(); var map = new IdMap(); var d = new Dictionary<int, NObj>();
        long bad = Drive(map, d, seed, n, 4096, false, out long ops, out long oc);
        Console.WriteLine($"IDMAP random seed {seed}: {ops:N0} operations to {n:N0} live entries and back, {oc:N0} full order checks, {bad} mismatches; mode {IdMap.Mode}; {map.Describe()}; {sw.ElapsedMilliseconds} ms");
        return bad == 0 && oc > 0 && IdMap.Rehashes >= (n > 393_216 ? 9 : n > 196_608 ? 8 : 0) && IdMap.Mode == 1 ? 0 : 1;   // (the default n: 9 growths, 1,024 -> 524,288 buckets, past the 262,144-bucket one)
    }
    static int Check(int seed)
    {
        var map = new IdMap(); var d = new Dictionary<int, NObj>();
        long bad = Drive(map, d, seed, 120_000, 4096, false, out long ops, out _);
        Console.WriteLine($"IDMAP check seed {seed}: {ops:N0} operations, this program's mismatches {bad}; the table's own check: {IdMap.Diffs} differences, {IdMap.FullChecks:N0} full order checks; mode {IdMap.Mode}");
        return bad == 0 && IdMap.Mode == 2 && IdMap.Diffs == 0 && IdMap.FullChecks > 0 ? 0 : 1;
    }
    static int NegCtl(int seed)
    {
        var map = new IdMap(); var d = new Dictionary<int, NObj>();
        long bad = Drive(map, d, seed, 120_000, 256, false, out long ops, out _);
        Console.WriteLine($"IDMAP negctl seed {seed}: {ops:N0} operations; this program's mismatches {bad} (must be > 0); the table's own check: {IdMap.Diffs} differences (must be > 0); mode {IdMap.Mode}");
        return IdMap.Mode == 3 && bad > 0 && IdMap.Diffs > 0 ? 0 : 1;
    }
    static int Enum()
    {
        int bad = 0;
        void Case(string name, Action<IdMap, Dictionary<int, NObj>, int, int> during, bool throws)
        {
            var map = new IdMap(); var d = new Dictionary<int, NObj>();
            for (int k = 2; k <= 200; k += 2) { var v = new NObj(); map[k] = v; d[k] = v; }
            map.Remove(40); d.Remove(40); map.Remove(80); d.Remove(80);   // (freed entries: the walk skips them)
            var sa = new List<NObj>(); var sb = new List<NObj>(); Exception xa = null, xb = null;
            try { int i = 0; foreach (var v in map.Values) { sa.Add(v); if (i++ == 10) during(map, null, 0, 0); } } catch (Exception x) { xa = x; }
            try { int i = 0; foreach (var v in d.Values) { sb.Add(v); if (i++ == 10) during(null, d, 0, 0); } } catch (Exception x) { xb = x; }
            bool same = sa.Count == sb.Count && sa.Zip(sb).All(p => ReferenceEquals(p.First, p.Second));
            bool ok = same && (xa?.GetType() == xb?.GetType()) && (xa != null) == throws;
            Console.WriteLine($"IDMAP enum {name}: {sa.Count} / {sb.Count} values, same sequence {same}, threw {xa?.GetType().Name ?? "-"} / {xb?.GetType().Name ?? "-"} (expected {(throws ? "InvalidOperationException" : "none")}): {(ok ? "PASS" : "FAIL")}");
            if (!ok) bad++;
        }
        var shared = new NObj();
        Case("overwrite", (m, d, _, _) => { if (m != null) m[20] = shared; else d[20] = shared; }, false);
        Case("remove", (m, d, _, _) => { if (m != null) m.Remove(24); else d.Remove(24); }, false);
        Case("remove current", (m, d, _, _) => { if (m != null) m.Remove(22); else d.Remove(22); }, false);
        Case("insert", (m, d, _, _) => { if (m != null) m[1001] = shared; else d[1001] = shared; }, true);
        Case("insert into a freed entry", (m, d, _, _) => { if (m != null) m[40] = shared; else d[40] = shared; }, true);
        return bad == 0 && IdMap.Mode == 1 ? 0 : 1;
    }
}
