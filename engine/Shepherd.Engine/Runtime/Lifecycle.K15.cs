using Shepherd.Engine.Native;
namespace Shepherd.Engine.Runtime;

/// <summary>Awake / OnEnable inside ONE activation the way Unity's player delivers them (the "k15" in the names is a leftover build
/// label). Unity wakes the objects of one activation -- an Instantiate, a SetActive(true), a SetParent that moves an object into an
/// active hierarchy -- from one queue: the built-in components of the whole activation first (a 2D collider of any object in it is in
/// the physics world before the first script runs), then the scripts sorted by their execution order (the project's Script Execution
/// Order table or [DefaultExecutionOrder]), each with Awake and, when enabled and still active, OnEnable back to back. Scripts of EQUAL
/// order go in creation order (descending instance id: a runtime object's id falls as objects are made; an Instantiate makes its copy
/// depth first, so a clone's ties come out depth first). A script whose object is no longer active in hierarchy by its turn -- an
/// earlier script of the same activation deactivated it or an ancestor -- gets no Awake then; it wakes when the object is activated
/// again. A game may rely on this: a component ordered early (say a skeleton renderer at -5) on a CHILD object must be initialised
/// before its parent's OnEnable reads it.
/// <para>Measured against Unity 2022.3.62f2's macOS player with the shared probe suites life-order / life-deact / life-phys / life-ties
/// (vita/tests/probes/ProbesLifecycle.cs; vita/tests/oracle run.sh): 4 x 200 seeded random hierarchies woken all three ways.</para>
/// <para>SHEPHERD_K15_AWAKEORDER: unset / 1 / on = ON (every Instantiate / SetActive / SetParent activation through the queue);
/// 0 / off / false / no = the earlier engine's walk (depth first, parent before child, every script of a visited object awoken);
/// ordered = only activations that hold a script with a non-zero order go through the queue (a diagnosis arm); all = ON + a scene's
/// load as one sorted activation (a test arm: a scene's load breaks ties by ASCENDING id in Unity and loaded objects' ids are not
/// Unity's here). Any other value: ON, with a warning line. SHEPHERD_K15_AWAKEORDER_TIES=df: ties depth first (a diagnosis arm).
/// SHEPHERD_K15_AWAKEORDER_TIME=1: the queue's own bookkeeping timed (the end line).</para>
/// <para>Not covered (no evidence yet): the order among equal-order scripts of objects LOADED from a scene file (Unity numbers them as it
/// loads; this engine's ids for loaded objects are not Unity's): an activation that holds a loaded record keeps depth-first ties.
/// Two deactivation differences the probes found are outside this queue (BecameInactive, the same with the switch off): Unity calls
/// OnDisable children first, and calls it on a script deactivated during its own Awake.</para></summary>
public static partial class Lifecycle
{
    static readonly string K15Raw = Environment.GetEnvironmentVariable("SHEPHERD_K15_AWAKEORDER")?.Trim() ?? "";
    static readonly string K15Mode = K15Raw.ToLowerInvariant() switch
    {
        "" or "1" or "on" or "true" or "yes" => "on",
        "0" or "off" or "false" or "no" => "off",
        "ordered" => "ordered",
        "all" => "all",
        _ => "?"
    };
    /// <summary>The queue on (every mode but off).</summary>
    public static readonly bool K15Order = K15Mode != "off";
    /// <summary>Only activations holding an ordered script take the queue (the diagnosis arm).</summary>
    static readonly bool K15OnlyOrdered = K15Mode == "ordered";
    /// <summary>Kit 15.1 (owner 28 Nov, the base): a scene's load as one sorted activation (opt-in, see below) -- Unity's player sorts a loaded scene's
    /// Awake / OnEnable by script execution order too; without it a parent's OnEnable could run before an earlier-ordered child's Awake (seen:
    /// a door's OnEnable reading its child skeleton's animation state before that child woke, an exception on every load of the scene).
    /// SHEPHERD_K151_SCENEORDER unset / 0 = kit 15 (a scene's roots walked depth first). Ties among equal-order scripts of LOADED objects stay
    /// depth first, as in the "all" arm. Not in the "ordered" diagnosis arm or with SHEPHERD_K15_AWAKEORDER=0.</summary>
    /// OPT-IN for now (28 Nov, same day): with it on, the player's skin rebuild on a forced difficulty change (a test hook's quick start from a
    /// dungeon) met a null skin (Spine.Skin.AddSkin) -- not understood yet, so the default stays kit 15's until it is. SHEPHERD_K151_SCENEORDER=1 = on.
    static readonly bool K151SceneOrder = (Environment.GetEnvironmentVariable("SHEPHERD_K151_SCENEORDER")?.Trim().ToLowerInvariant() ?? "") is "1" or "on" or "true" or "yes";
    static readonly bool K15OrderScene = K15Mode == "all" || (K151SceneOrder && K15Mode is "on" or "?");
    static readonly bool K15SceneEach = K15OrderScene && Environment.GetEnvironmentVariable("SHEPHERD_K15_AWAKEORDER_SCENE") == "0";
    static readonly bool K15TiesDf = Environment.GetEnvironmentVariable("SHEPHERD_K15_AWAKEORDER_TIES")?.Trim().ToLowerInvariant() == "df";
    static readonly bool K15Time = Environment.GetEnvironmentVariable("SHEPHERD_K15_AWAKEORDER_TIME") == "1";
    static long _k15Acts, _k15Queued, _k15Scripts, _k15Ordered, _k15Skipped, _k15ById, _k15Ticks, _k15MaxTicks, _k15Max;
    static bool _k15Warned;
    static readonly Stack<List<NMono>> _k15Lists = new();
    static readonly Stack<int[]> _k15Idx = new();
    static long[] _k15Keys = new long[256];   // (used only between the collect and the first callback of one delivery: nested ones may reuse it)

    /// <summary>The GameObject (or an ancestor) just became active in hierarchy: Awake + OnEnable everything under it.</summary>
    public static void BecameActive(NGameObject go)
    {
        if (!K15Order) { BecameActiveDepthFirst(go); return; }
        if (K15Mode == "?" && !_k15Warned) { _k15Warned = true; Log.Warn($"[k15 route] SHEPHERD_K15_AWAKEORDER='{K15Raw}' is not a value it knows (1 / on, 0 / off, ordered, all): ON"); }
        _k15Acts++;
        long t0 = K15Time ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        if (K15OnlyOrdered && !K15HasOrder(go)) { if (K15Time) K15Tick(t0, 0); BecameActiveDepthFirst(go); return; }
        var list = _k15Lists.Count > 0 ? _k15Lists.Pop() : new List<NMono>(64);
        try { K15Collect(go, list); K15Deliver(list, t0); }
        finally { list.Clear(); if (list.Capacity <= 8192) _k15Lists.Push(list); }
    }

    /// <summary>A scene's active roots (Assets/Loader.cs). skipDestroyed: the caller's own test of a root. Kit 14.4's walk, root by root,
    /// unless SHEPHERD_K15_AWAKEORDER=all (the test arm: the roots as one sorted activation; with SHEPHERD_K15_AWAKEORDER_SCENE=0 each root
    /// sorted on its own).</summary>
    public static void BecameActiveRoots(NGameObject[] roots, bool skipDestroyed)
    {
        if (!K15OrderScene) { foreach (var r in roots) if (r.ActiveSelf && !(skipDestroyed && r.Destroyed)) BecameActiveDepthFirst(r); return; }
        if (K15SceneEach) { foreach (var r in roots) if (r.ActiveSelf && !(skipDestroyed && r.Destroyed)) BecameActive(r); return; }
        _k15Acts++;
        long t0 = K15Time ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        var list = _k15Lists.Count > 0 ? _k15Lists.Pop() : new List<NMono>(1024);
        try { foreach (var r in roots) if (r.ActiveSelf && !(skipDestroyed && r.Destroyed)) K15Collect(r, list); K15Deliver(list, t0); }
        finally { list.Clear(); if (list.Capacity <= 8192) _k15Lists.Push(list); }
    }

    /// <summary>Does the subtree that is about to wake hold a script with a non-zero execution order? (the "ordered" arm; a read-only walk)</summary>
    static bool K15HasOrder(NGameObject go)
    {
        var cs = go.Components;
        for (int i = 0; i < cs.Count; i++) if (cs[i] is NMono m && !m.Destroyed && m.Managed != null && For(m).Order != 0) return true;
        var ch = go.Transform.Children;
        for (int i = 0; i < ch.Count; i++) if (ch[i].Go.ActiveSelf && K15HasOrder(ch[i].Go)) return true;
        return false;
    }

    /// <summary>The subtree's scripts depth first; its physics records join on the way (Unity: the built-in components of the whole
    /// activation before its first script).</summary>
    static void K15Collect(NGameObject go, List<NMono> list)
    {
        if (go.Transform.PhysInterest != 0) Physics.PhysWorld.Activated(go);
        var cs = go.Components;
        for (int i = 0; i < cs.Count; i++) if (cs[i] is NMono m && !m.Destroyed) list.Add(m);
        var ch = go.Transform.Children;
        for (int i = 0; i < ch.Count; i++) if (ch[i].Go.ActiveSelf) K15Collect(ch[i].Go, list);
    }

    /// <summary>The scripts sorted by (execution order, tie) -- one sort of unique 64-bit keys: the order in the high half, the tie rank in
    /// the low half (descending instance id, or the depth-first index when the activation holds a loaded record or ties are depth first)
    /// -- then Awake / OnEnable in that order, each tested at its turn.</summary>
    static void K15Deliver(List<NMono> list, long t0)
    {
        int n = list.Count;
        _k15Queued++; _k15Scripts += n; if (n > _k15Max) _k15Max = n;
        if (n == 0) { if (K15Time) K15Tick(t0, 0); return; }
        bool byId = !K15TiesDf;
        if (byId) for (int i = 0; i < n; i++) if (list[i].HasSource) { byId = false; break; }   // (a loaded or cloned record: ties depth first)
        if (byId) _k15ById++;
        if (_k15Keys.Length < n) _k15Keys = new long[n + n / 4];
        int[] idx = null;
        while (_k15Idx.Count > 0) { var a = _k15Idx.Pop(); if (a.Length >= n) { idx = a; break; } }
        idx ??= new int[Math.Max(64, n + n / 4)];
        try
        {
            var keys = _k15Keys;
            for (int i = 0; i < n; i++)
            {
                var m = list[i]; int o = m.Managed != null ? For(m).Order : 0;
                if (o != 0) _k15Ordered++;
                uint rank = byId ? (uint)((long)int.MaxValue - m.InstanceId) : (uint)i;   // (ids are unique: no two keys equal)
                keys[i] = ((long)o << 32) + rank; idx[i] = i;
            }
            K15Sort(keys, idx, n);
            if (K15Time) K15Tick(t0, n);
            for (int k = 0; k < n; k++)
            {
                var m = list[idx[k]]; var g = m.Go;
                if (m.Destroyed || g == null || !g.ActiveInHierarchy) { _k15Skipped++; continue; }
                Awake(m);
                if (m.Enabled && !m.Destroyed && g.ActiveInHierarchy) Enable(m);
            }
        }
        finally { if (idx.Length <= 16384) _k15Idx.Push(idx); }
    }
    /// <summary>keys[0..n) ascending, idx moved with them: insertion sort up to 16, else heapsort -- in place, no recursion, no generic
    /// instance for the ahead-of-time compiler to miss (the keys are unique, so stability does not arise).</summary>
    static void K15Sort(long[] keys, int[] idx, int n)
    {
        if (n <= 16)
        {
            for (int i = 1; i < n; i++)
            {
                long k = keys[i]; int v = idx[i], j = i - 1;
                while (j >= 0 && keys[j] > k) { keys[j + 1] = keys[j]; idx[j + 1] = idx[j]; j--; }
                keys[j + 1] = k; idx[j + 1] = v;
            }
            return;
        }
        for (int i = n / 2 - 1; i >= 0; i--) K15Down(keys, idx, i, n);
        for (int end = n - 1; end > 0; end--)
        {
            (keys[0], keys[end]) = (keys[end], keys[0]); (idx[0], idx[end]) = (idx[end], idx[0]);
            K15Down(keys, idx, 0, end);
        }
    }
    static void K15Down(long[] keys, int[] idx, int i, int n)
    {
        while (true)
        {
            int c = 2 * i + 1; if (c >= n) return;
            if (c + 1 < n && keys[c + 1] > keys[c]) c++;
            if (keys[i] >= keys[c]) return;
            (keys[i], keys[c]) = (keys[c], keys[i]); (idx[i], idx[c]) = (idx[c], idx[i]); i = c;
        }
    }
    static void K15Tick(long t0, int n) { long d = System.Diagnostics.Stopwatch.GetTimestamp() - t0; _k15Ticks += d; if (d > _k15MaxTicks) _k15MaxTicks = d; }

    /// <summary>The row's end-of-run line.</summary>
    public static string K15OrderSummary()
    {
        if (!K15Order) return $"[k15 route] Awake / OnEnable in Unity's activation order: OFF (SHEPHERD_K15_AWAKEORDER={K15Raw}: depth first, the earlier engine's walk)";
        string mode = K15Mode switch { "ordered" => "ordered (only activations holding an ordered script)", "all" => "all (+ a scene's load sorted: a test arm)", "?" => $"ON ('{K15Raw}' not known)", _ => "ON" };
        if (K15OrderScene && K15Mode != "all") mode += " + a scene's load sorted (kit 15.1 opt-in SHEPHERD_K151_SCENEORDER=1)";
        string time = K15Time ? $"; bookkeeping {_k15Ticks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms in all, longest {_k15MaxTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.000} ms, largest queue {_k15Max} scripts" : "";
        return $"[k15 route] Awake / OnEnable in Unity's activation order: {mode}{(K15TiesDf ? ", ties depth first (_TIES=df)" : "")}; {_k15Acts} activations, {_k15Queued} through the queue " +
               $"({_k15Scripts} scripts, {_k15Ordered} with an order of their own, {_k15Skipped} skipped: destroyed or inactive by their turn; {_k15ById} queues with ties by creation, the rest depth first){time}";
    }
}
