#if !SHEPHERD_EBOOT   // a Mac planning tool, left out of the eboots (as MemReport.Census.cs)
using System.Reflection;
using Shepherd.Engine.Native;
namespace Shepherd.Engine.Diag;

/// <summary>Kit 15 memdive (vita/notes/kit15-memdive.md): who keeps DESTROYED objects alive. SHEPHERD_CENSUS_DEAD=&lt;n&gt; with the heap census
/// (SHEPHERD_MEMREPORT=N:W:census): after the census, two more walks over its roots.
///   Walk 1 follows every edge EXCEPT one from a live object into a dead one (a destroyed engine record, or a UnityEngine.Object whose
///   record is gone): what it reaches is what the live world holds by itself. Every refused edge is a HOLDER edge and is tallied by its key
///   ("Type.field", "Type[]", or the root's label), with one sample path from its root.
///   Walk 2 starts at the refused edges' targets: what it reaches and walk 1 did not is held ONLY through dead objects -- the bytes that a
///   fix of every holder edge gives back (32-bit Mono projection + SGen's size classes, the census's rules). Per key: the dead objects it
///   points at, what it reaches first, and what ONLY it holds (the region minus a walk without that key).
/// n = how many keys to print. Reads only; runs no game code.</summary>
public static partial class MemReport
{
    static readonly int DeadKeys = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_CENSUS_DEAD"), out var dk) ? dk : 0;
    static bool DeadIsh(object o)
    {
        if (o is NObj n) return n.Destroyed;
        if (o is UnityEngine.Object u) { try { return Objects.PtrOf(u) == IntPtr.Zero; } catch { return false; } }
        return false;
    }
    static void DeadHolders(List<Root> roots)
    {
        if (DeadKeys <= 0) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var cmp = ReferenceEqualityComparer.Instance;
        var live = new HashSet<object>(1 << 20, cmp);
        var parent = new Dictionary<object, (object p, string key)>(1 << 20, cmp);
        var q = new Queue<object>(1 << 16);
        var entries = new List<(object target, object from, string key, int root)>();
        var entrySeen = new HashSet<(object, string)>(new PairCmp());
        int curRoot = 0;
        // edges of one object: (child, key)
        void Edges(object o, Action<object, string> edge)
        {
            var ti = TOf(o.GetType());
            if (ti.Leaf || ti.IsString) return;
            void Struct(object box, VInfo v, string key, int depth)
            {
                if (box == null || depth > 16) return;
                foreach (var f in v.Refs) { object x; try { x = f.GetValue(box); } catch { continue; } if (x != null) edge(x, key + "." + f.Name); }
                foreach (var (f, iv) in v.Structs) { object x; try { x = f.GetValue(box); } catch { continue; } Struct(x, iv, key + "." + f.Name, depth + 1); }
            }
            if (ti.IsArray)
            {
                string k = ti.Name;
                if (ti.ElemRef) { foreach (var e in (Array)o) if (e != null) edge(e, k); }
                else foreach (var e in (Array)o) Struct(e, ti.ElemV, k, 0);
                return;
            }
            foreach (var f in ti.Refs) { object x; try { x = f.GetValue(o); } catch { continue; } if (x != null) edge(x, f.DeclaringType!.Name + "." + f.Name); }
            foreach (var (f, v) in ti.Structs) { object x; try { x = f.GetValue(o); } catch { continue; } Struct(x, v, f.DeclaringType!.Name + "." + f.Name, 0); }
        }
        // ---- walk 1: the live world, never into a dead object
        void Visit1(object c, object from, string key)
        {
            if (live.Contains(c)) return;
            if (DeadIsh(c)) { if (entrySeen.Add((c, key))) entries.Add((c, from, key, curRoot)); return; }
            live.Add(c); if (from != null) parent[c] = (from, key); q.Enqueue(c);
        }
        for (int i = 0; i < roots.Count; i++)
        {
            curRoot = i; var root = roots[i];
            if (root.V == null) Visit1(root.Value, null, "root " + root.Label);
            else
            {
                void RS(object box, VInfo v, int depth)
                {
                    if (box == null || depth > 16) return;
                    foreach (var f in v.Refs) { object x; try { x = f.GetValue(box); } catch { continue; } if (x != null) Visit1(x, null, "root " + root.Label); }
                    foreach (var (f, iv) in v.Structs) { object x; try { x = f.GetValue(box); } catch { continue; } RS(x, iv, depth + 1); }
                }
                RS(root.Value, root.V, 0);
            }
            while (q.Count > 0) { var o = q.Dequeue(); Edges(o, (c, k) => Visit1(c, o, k)); }
        }
        // (a dead object the live walk reached later as... it cannot: walk 1 never enters one. An entry whose target is also in `live` cannot exist.)
        // ---- walk 2: from the holder edges' targets; the region = reached here, not in walk 1
        (long n, long b32, long sg, Dictionary<string, (long n, long b32, long sg)> byKey, Dictionary<Type, (long n, long sg)> types) Region(string without, bool detail)
        {
            var seen = new HashSet<object>(1 << 16, cmp); var st = new Stack<(object o, string key)>();
            long n = 0, b32 = 0, sg = 0; var byKey = new Dictionary<string, (long, long, long)>(); var types = detail ? new Dictionary<Type, (long, long)>() : null;
            foreach (var e in entries)
            {
                if (e.key == without) continue;
                if (!seen.Add(e.target)) continue;
                st.Push((e.target, e.key));
                while (st.Count > 0)
                {
                    var (o, key) = st.Pop();
                    long s = Size32Of(o), g = Sgen(s); n++; b32 += s; sg += g;
                    var cur = byKey.GetValueOrDefault(key); byKey[key] = (cur.Item1 + 1, cur.Item2 + s, cur.Item3 + g);
                    if (types != null) { var ct = types.GetValueOrDefault(o.GetType()); types[o.GetType()] = (ct.Item1 + 1, ct.Item2 + g); }
                    Edges(o, (c, k) => { if (!live.Contains(c) && seen.Add(c)) st.Push((c, key)); });
                }
            }
            return (n, b32, sg, byKey, types);
        }
        var all = Region(null, true);
        W($"===== dead holders (SHEPHERD_CENSUS_DEAD; kit 15 memdive): {entries.Count:N0} edge(s) from a live object into a destroyed one, {entries.Select(e => e.key).Distinct().Count():N0} kind(s); held ONLY through destroyed objects: {all.n:N0} objects, 32-bit {MB(all.b32)}, + SGen classes {MB(all.sg)} =====");
        string PathOf(object from, int root)
        {
            var parts = new List<string>(); object o = from; int hops = 0;
            while (o != null && parent.TryGetValue(o, out var p)) { if (hops++ < 7) parts.Add(p.key); o = p.p; }
            parts.Reverse();
            return "root " + roots[root].Label + (hops > 7 ? $" -> ...({hops - 7} more)" : "") + (parts.Count > 0 ? " -> " + string.Join(" -> ", parts) : "");
        }
        var keys = entries.GroupBy(e => e.key).Select(g => (key: g.Key, n: g.Count(), first: g.First())).OrderByDescending(k => all.byKey.GetValueOrDefault(k.key).sg).ThenByDescending(k => k.n).ToList();
        W("   holder edge | dead objects it points at | first reach: objects, 32-bit + SGen | ONLY this edge holds | a sample path");
        foreach (var k in keys.Take(DeadKeys))
        {
            var fr = all.byKey.GetValueOrDefault(k.key); var wo = Region(k.key, false);
            W($"   {k.key,-58} {k.n,7:N0} | {fr.n,8:N0} {MB(fr.sg),11} | {MB(all.sg - wo.sg),11} | {PathOf(k.first.from, k.first.root)}  => {Pretty(k.first.target.GetType())}");
        }
        if (keys.Count > DeadKeys) W($"   (+ {keys.Count - DeadKeys} more kinds)");
        W("   the region's top types (count, 32-bit + SGen): " + string.Join("; ", all.types.OrderByDescending(t => t.Value.sg).Take(24).Select(t => $"{Pretty(t.Key)} x{t.Value.n:N0} {MB(t.Value.sg)}")));
        // by root group: which holders are the engine's and which the game's
        var byGroup = keys.GroupBy(k => { var l = roots[k.first.root].Label; int b = l.IndexOf(']'); return b > 0 ? l[..(b + 1)] : "?"; }).Select(g => $"{g.Key} {g.Count()} kind(s)");
        W($"   holder kinds by their sample path's root group: {string.Join(", ", byGroup)}; {sw.Elapsed.TotalSeconds:F1} s");
    }
    sealed class PairCmp : IEqualityComparer<(object, string)>
    {
        public bool Equals((object, string) a, (object, string) b) => ReferenceEquals(a.Item1, b.Item1) && a.Item2 == b.Item2;
        public int GetHashCode((object, string) a) => System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(a.Item1) * 31 + a.Item2.GetHashCode();
    }
}
#endif
