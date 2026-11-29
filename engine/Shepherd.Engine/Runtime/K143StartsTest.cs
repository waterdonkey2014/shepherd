using Shepherd.Engine.Native;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.3 prep, row (b): <c>k143starttest</c> (Mac / tools builds only) -- the Start pass's parked queue (<see cref="K143Starts"/>) against the old
/// list's algorithm (Lifecycle's PendingStart pass before the row: copy, stable sort by script order, visit, put back what waits disabled), without the game.
/// Two worlds of the same behaviours (random script orders from a small set, so that many tie) run the same seeded random life: enables, disables and
/// destroys between passes AND inside the Start calls (a Start that enables an earlier, the same or a later script order, re-enables a parked behaviour
/// whose place the pass has or has not reached, disables or destroys one the pass has not visited yet, enables the same behaviour twice), new
/// behaviours, long runs that wait disabled. One world runs the old list, the other the queue; every pass's Starts (which behaviour, in which order)
/// must be the same, and the same behaviours must be left waiting. The decisions inside a Start call are seeded by (pass, position in the pass,
/// behaviour), so the two worlds make the same ones while their Starts agree. Families: the production ticks, and ticks 4 / 1 apart (renumbering on
/// nearly every in-pass add). The negative control (SHEPHERD_K143_STARTS=negctl: the in-pass adds treated as outside adds) must FAIL. Exit 0 = PASS.</summary>
[ProfileOnly]
public static class K143StartsTest
{
#if !SHEPHERD_EBOOT
    public static bool Handles(string mode) => mode == "k143starttest";

    sealed class World
    {
        public readonly List<NMono> B = new(); public readonly List<int> Key = new();
        public readonly List<NMono> L = new();   // the old list
        public K143Starts Q;                      // the queue (null: the old list)
        public readonly List<string> Log = new();
        public NMono Add(int key) { var m = new NMono(); B.Add(m); Key.Add(key); return m; }
        int Idx(NMono m) => B.IndexOf(m);
        public void Enable(int i)
        {
            var m = B[i]; if (m.IsEnabledCalled || m.Destroyed) return;
            m.IsEnabledCalled = true;
            if (!m.Started) { if (Q != null) Q.Enable(m, Key[i]); else L.Add(m); m.StartQueued = true; }
        }
        public void Disable(int i) { var m = B[i]; if (m.IsEnabledCalled) m.IsEnabledCalled = false; }
        public void Destroy(int i)
        {
            var m = B[i]; if (m.Destroyed) return;
            Disable(i);
            if (Q != null) Q.Removed(m); else L.Remove(m);
            m.Destroyed = true;
        }
        /// <summary>One pass; start(i, position) runs inside each Start call.</summary>
        public void Pass(int pass, Action<World, int, int> start)
        {
            int pos = 0;
            if (Q != null)
            {
                if (Q.Live == 0) return;
                Q.Begin();
                try { while (Q.Next(out var m)) { m.Started = true; int i = Idx(m); Log.Add($"p{pass} #{pos} b{i}"); start(this, i, pos++); } }
                finally { Q.End(); }
                return;
            }
            if (L.Count == 0) return;
            var s = L.ToArray(); L.Clear();
            var keys = s.Select(x => Key[Idx(x)]).ToArray();
            var ord = Enumerable.Range(0, s.Length).OrderBy(k => keys[k]).ToArray();   // stable
            foreach (var k in ord)
            {
                var m = s[k];
                if (m.Destroyed || m.Started || !m.IsEnabledCalled) { if (!m.Started && !m.Destroyed) L.Add(m); continue; }
                m.Started = true; int i = Idx(m); Log.Add($"p{pass} #{pos} b{i}"); start(this, i, pos++);
            }
        }
        public string Waiting() => string.Join(",", B.Select((m, i) => (m, i)).Where(x => !x.m.Started && !x.m.Destroyed).Select(x => x.i));
    }

    static readonly int[] Keys = { -50, 0, 0, 0, 0, 7, 7, 100 };

    /// <summary>One random life on both worlds; returns the first difference or null.</summary>
    static string Life(int seed, long step, long seqStep, int passes, out long renumbers, out long unparked, out int maxParked, bool big = false)
    {
        var a = new World(); var b = new World { Q = new K143Starts(step, seqStep) { Strict = true } };
        b.Q.KeyOf = m => b.Key[b.B.IndexOf(m)];
        var r0 = new Random(seed);
        int n0 = big ? 400 + r0.Next(600) : 40 + r0.Next(60);
        for (int i = 0; i < n0; i++) { int k = Keys[r0.Next(Keys.Length)]; a.Add(k); b.Add(k); }
        void Ops(World w, Random r, int count)
        {
            for (int c = 0; c < count; c++)
            {
                int n = w.B.Count, i = r.Next(n), op = r.Next(100);
                if (op < 38) w.Enable(i);
                else if (op < 72) w.Disable(i);
                else if (op < 76) w.Destroy(i);
                else if (op < 84) { w.Enable(i); w.Disable(i); w.Enable(i); w.Disable(i); }   // enabled again before its first Start: duplicates
                else if (op < 92) { int k = Keys[r.Next(Keys.Length)]; w.Add(k); if (r.Next(2) == 0) w.Enable(w.B.Count - 1); }
                else { w.Disable(i); w.Enable(i); }
            }
        }
        maxParked = 0;
        for (int p = 0; p < passes; p++)
        {
            int sp = seed * 7919 + p;
            int nops = big ? 60 + p % 90 : 6 + p % 9;
            Ops(a, new Random(sp), nops); Ops(b, new Random(sp), nops);
            void Start(World w, int i, int pos) { var r = new Random(sp * 31 + pos * 1009 + i); if (r.Next(3) == 0) Ops(w, r, 1 + r.Next(5)); }
            a.Pass(p, Start); b.Pass(p, Start);
            maxParked = Math.Max(maxParked, b.Q.Parked);
            if (a.Log.Count != b.Log.Count || !a.Log.SequenceEqual(b.Log))
            {
                int d = 0; while (d < a.Log.Count && d < b.Log.Count && a.Log[d] == b.Log[d]) d++;
                renumbers = b.Q.Renumbers; unparked = b.Q.Unparked;
                return $"pass {p}: Start #{d} differs: old list '{(d < a.Log.Count ? a.Log[d] : "(none)")}', queue '{(d < b.Log.Count ? b.Log[d] : "(none)")}'";
            }
            if (a.Waiting() != b.Waiting()) { renumbers = b.Q.Renumbers; unparked = b.Q.Unparked; return $"pass {p}: the waiting behaviours differ"; }
        }
        renumbers = b.Q.Renumbers; unparked = b.Q.Unparked;
        return null;
    }

    public static int Run()
    {
        bool neg = K143Starts.NegCtl; int fails = 0, lives = 0; long starts = 0;
        foreach (var (step, seqStep, name, big) in new[] { (1L << 32, 1L << 16, "production ticks", false), (4L, 1L, "ticks 4 / 1 apart", false), (1L << 32, 1L << 16, "production ticks, 400-1,000 behaviours", true) })
        {
            long ren = 0, unp = 0; int maxP = 0, f = 0; string first = null;
            for (int seed = 1; seed <= 300; seed++)
            {
                lives++;
                string d;
                try { d = Life(seed + (big ? 100000 : 0), step, seqStep, 120, out long r, out long u, out int mp, big); ren += r; unp += u; maxP = Math.Max(maxP, mp); }
                catch (Exception e) { d = "exception: " + e.Message; }
                if (d != null) { f++; first ??= $"seed {seed}: {d}"; }
            }
            fails += f;
            Log.Info($"[k143] starttest {name}: 300 lives x 120 passes ({K143Starts.Mode switch { "" => "the row", var x => x }}): {(f == 0 ? "all equal" : f + " differ (first " + first + ")")}; renumberings {ren}, parked entries taken back {unp}, most parked at once {maxP}");
        }
        bool pass = neg ? fails > 0 : fails == 0;
        Log.Info($"[k143] starttest END {(pass ? "PASS" : "FAIL")}{(neg ? " (negative control: it must differ -- " + (fails > 0 ? "it did" : "it did NOT") + ")" : "")}");
        Console.WriteLine($"k143starttest {(pass ? "PASS" : "FAIL")}{(neg ? " (negctl)" : "")}");
        return pass ? 0 : 1;
    }
#else
    public static bool Handles(string mode) => false;
    public static int Run() => 1;
#endif
}
