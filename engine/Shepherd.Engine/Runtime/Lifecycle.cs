using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Shepherd.Engine.Native;
using UnityEngine;
using UObject = UnityEngine.Object;
namespace Shepherd.Engine.Runtime;

/// <summary>Unity's script lifecycle + player loop: Awake/OnEnable/Start/Update/LateUpdate/FixedUpdate/OnDisable/OnDestroy,
/// coroutines, Invoke, deferred Destroy. Exceptions in callbacks are logged and swallowed, like Unity.</summary>
public static partial class Lifecycle   // (kit 14.4 cdispatch: Runtime/Lifecycle.K144.cs holds the phase lists' upkeep and the Update loop's plain-callback pass)
{
    sealed class Msgs
    {
        public MethodInfo Awake, OnEnable, Start, Update, LateUpdate, FixedUpdate, OnDisable, OnDestroy, OnApplicationQuit;
        public int Order;
        public bool K6;   // kit #6 toggles: the Graphics tab (Runtime/VitaToggles.cs adds its rows right after this type's Start)
        public bool K8;   // kit #8 play: a type whose Awake the track follows (Runtime/K8Play.cs: the PC-only links)
        public int[] K7;  // kit #7 profiler: this type's ids per phase (FixedUpdate, Update, LateUpdate, Start; kit 14.2 menu: Awake, OnEnable, OnDisable); made on first use with the profiler on
        public sbyte K144Plain;   // kit 14.4 cdispatch: 1 = not a skeleton-updater type of the spine batch schedule, 2 = one (0: not asked yet)
        public int Empty; // kit #8 speed: the phase messages dropped because their IL is only 'ret' (bits: 1 FixedUpdate, 2 Update, 4 LateUpdate)
    }
    static readonly Dictionary<Type, Msgs> MsgCache = new();
    static readonly string[] Names = { "Awake", "OnEnable", "Start", "Update", "LateUpdate", "FixedUpdate", "OnDisable", "OnDestroy", "OnApplicationQuit" };

    static Msgs For(Type t)
    {
        if (MsgCache.TryGetValue(t, out var m)) return m;
        long fu = K143FirstUse.Start();   // kit 14.3 ui: the first use's time (measurement only; off: no clock read)
        m = new Msgs();
        foreach (var name in Names)
        {
            MethodInfo found = null;
            for (var c = t; c != null && c != typeof(MonoBehaviour) && c != typeof(ScriptableObject) && c != typeof(Behaviour); c = c.BaseType)
            {
                found = c.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly, null, Type.EmptyTypes, null);
                if (found != null) break;
            }
            typeof(Msgs).GetField(name).SetValue(m, found);
        }
        m.Empty = K8Speed.DropEmpty(ref m.FixedUpdate, ref m.Update, ref m.LateUpdate);   // kit #8 speed: an empty phase message is never called (SHEPHERD_K8_SKIP_EMPTY=0: kit #7)
        var deo = t.GetCustomAttributes(true).FirstOrDefault(a => a.GetType().Name == "DefaultExecutionOrder");
        if (deo != null) m.Order = (int)deo.GetType().GetProperty("order")!.GetValue(deo)!;
        if (t.FullName != null && Assets.Loader.ScriptOrders.TryGetValue(t.FullName.Replace('+', '.'), out var so)) m.Order = so;   // project setting wins
        m.K6 = VitaToggles.Watches(t);   // (the rows' switch and the FullScreen Mode fix's: Watches is false with both off)
        m.K8 = K8Play.Watches(t);        // kit #8 play (false with SHEPHERD_K8_PLAY=0 / SHEPHERD_PC_LINKS=1)
        K142Rewired.SeeType(t);          // kit 14.2 logic: a Rewired.Glyphs component alive is named (its glyphs read the keyboard's state)
        MsgCache[t] = m; K143FirstUse.Done(K143FirstUse.Msgs, fu);
        return m;
    }

    /// <summary>For(m.Managed.GetType()), remembered on the record (a record's managed type never changes; MsgCache entries are never
    /// replaced): the per-frame Update/LateUpdate/FixedUpdate loops asked the type dictionary once per behaviour per phase.</summary>
    static Msgs For(NMono m) => (Msgs)(m.LifecycleMsgs ??= For(m.Managed.GetType()));
    /// <summary>A copy of <see cref="Active"/> for one phase's loop (the old Active.ToArray(): the loop body may enable/disable
    /// behaviours), in a buffer kept per phase; cleared after the loop so it keeps nothing alive.</summary>
    static int Snapshot(ref NMono[] buf)
    {
        int n = Active.Count;
        if (buf == null || buf.Length < n) buf = new NMono[Math.Max(256, n + n / 4)];
        Active.CopyTo(buf); return n;
    }
    static NMono[] _fixedBuf, _updateBuf, _lateBuf;
    static Action[] _fixedD, _updateD, _lateD;
    // ---- menu-speed (top hotspots): per-phase member lists ----
    // Each phase loop visited every Active behaviour (~5,230 per idle Main Menu frame over the three phases) and called Call(m, null, ...) for the
    // ~4,600 whose type has no such message (Call returns at once: no effect). The phase's snapshot now holds only Active's members whose type
    // has the message, in Active's order -- kept per phase and rebuilt from Active whenever Active changed (every Add / Remove / Sort bumps
    // _activeVer) -- so the loop makes the same calls on the same behaviours in the same order, with the same per-visit tests (Started,
    // IsEnabledCalled, Destroyed). SHEPHERD_HOTSPOTS=0: the whole-Active snapshot as before.
    const int PhFixed = 0, PhUpdate = 1, PhLate = 2;
    static int _activeVer;
    // (arrays sized n + n/4 like the phase buffers, not Lists: a List's doubling would put the LateUpdate list -- ~600 at the menu -- in large-object space)
    static readonly NMono[][] _phase = { new NMono[64], new NMono[64], new NMono[64] };
    static readonly Action[][] _phaseD = { new Action[64], new Action[64], new Action[64] };   // parallel to _phase: each member's message as a bound delegate (null: Invoke)
    static readonly int[] _phaseN = new int[3], _phaseVer = { -1, -1, -1 }, _phaseSkip = new int[3];   // _phaseSkip: kit #8, Active's members whose phase message was dropped as empty (counted only)
    static MethodInfo PhaseMsg(Msgs g, int ph) => ph == PhFixed ? g.FixedUpdate : ph == PhUpdate ? g.Update : g.LateUpdate;
    static int PhaseSnapshot(int ph, ref NMono[] buf, ref Action[] dbuf)
    {
        if (!Shepherd.Engine.Render.HotCfg.On) return Snapshot(ref buf);
        if (_phaseVer[ph] != _activeVer)
        {   // (For(m): computed for every member by its Enable)
            long k144t0 = K144T0();   // kit 14.4 cdispatch: the rebuild's own time (profiler runs / SHEPHERD_K144_DISPATCH_TIME=1)
            int c = 0;
            if (!K8Speed.SkipEmpty) foreach (var m in Active) { if (PhaseMsg(For(m), ph) != null) c++; }
            else
            {   // kit #8 speed (review fix): the skipped-call count from the same pass (it was a third pass over Active, for a log number only)
                int bit = 1 << ph, sk = 0;
                foreach (var m in Active) { var g = For(m); if (PhaseMsg(g, ph) != null) c++; else if ((g.Empty & bit) != 0) sk++; }
                _phaseSkip[ph] = sk;
            }
            if (_phase[ph].Length < c) { _phase[ph] = new NMono[c + c / 4]; _phaseD[ph] = new Action[c + c / 4]; }
            var a = _phase[ph]; var ad = _phaseD[ph]; int k = 0;
            foreach (var m in Active) { var mi = PhaseMsg(For(m), ph); if (mi != null) { a[k] = m; ad[k++] = PhaseDelegate(m, mi, ph); } }
            Array.Clear(a, k, _phaseN[ph] > k ? _phaseN[ph] - k : 0); Array.Clear(ad, k, _phaseN[ph] > k ? _phaseN[ph] - k : 0);
            _phaseN[ph] = k; _phaseVer[ph] = _activeVer; _k144Unres[ph] = 0; K144RebuildDone(k144t0);
        }
        else if (_k144Unres[ph] > 0) K144Resolve(ph);   // kit 14.4 cdispatch: the members appended since the last snapshot get their delegates here (where the rebuild made them)
        if (K144Check) K144CheckLists(ph);
        K8Speed.SkippedCalls += _phaseSkip[ph];
        int n = _phaseN[ph];
        if (buf == null || buf.Length < n) buf = new NMono[Math.Max(256, n + n / 4)];
        if (dbuf == null || dbuf.Length < n) dbuf = new Action[Math.Max(256, n + n / 4)];
        Array.Copy(_phase[ph], buf, n); Array.Copy(_phaseD[ph], dbuf, n);
        if (Shepherd.Engine.Render.HotCfg.Check) PhaseCheck(ph, buf, n);
        return n;
    }
    // ---- menu-speed (top hotspots): the phase messages through bound delegates ----
    // MethodInfo.Invoke validated the arguments and the target and went through the runtime-invoke wrapper for each of the ~600 messages per idle
    // Main Menu frame (~9 % of the engine-AOT frame before the interpreted callee ran). A message the loop would invoke -- the method For(type)
    // found, an instance method without parameters returning void -- is now called through an Action bound to the behaviour's managed object
    // (made once per behaviour and phase: CreateDelegate on a virtual method binds the target's override, as Invoke dispatches), checked to
    // still be bound to that object at each call. Exceptions: Invoke wrapped them in a TargetInvocationException, which Log.Exception
    // unwraps; the delegate's are the inner exception itself, and the one frame its stack trace has in addition (CallD, where it is caught) is
    // the one Log.Exception leaves out (HotCfg.IsCallFrame), so the logged lines are the same. Anything else (a coroutine-returning message, a
    // method CreateDelegate refuses) keeps Invoke.
    static readonly Action NoDelegate = () => { };
    static Action PhaseDelegate(NMono m, MethodInfo mi, int ph)
    {
        if (!Shepherd.Engine.Render.HotCfg.Delegates) return null;
        var g = For(m); bool one = (g.FixedUpdate != null ? 1 : 0) + (g.Update != null ? 1 : 0) + (g.LateUpdate != null ? 1 : 0) == 1;   // (the usual case: one phase message, kept as the Action itself)
        var d = one ? m.PhaseD as Action : (m.PhaseD as Action[])?[ph];
        if (d == null)
        {
            d = NoDelegate;
            if (!mi.IsStatic && mi.ReturnType == typeof(void) && !mi.ContainsGenericParameters && mi.GetParameters().Length == 0 && m.Managed != null)
                try { d = Delegate.CreateDelegate(typeof(Action), m.Managed, mi, false) as Action ?? NoDelegate; } catch (Exception) { d = NoDelegate; }
            if (one) m.PhaseD = d; else ((Action[])(m.PhaseD ??= new Action[3]))[ph] = d;
        }
        return ReferenceEquals(d, NoDelegate) || !ReferenceEquals(d.Target, m.Managed) ? null : d;
    }
    /// <summary>Call(n, m, what) for a phase message with its bound delegate d (null: Invoke, as Call).</summary>
    static void CallD(NMono n, MethodInfo m, Action d, string what)
    {
        if (d == null || !ReferenceEquals(d.Target, n.Managed)) { Call(n, m, what); return; }
        if (m == null || n.Destroyed) return;
        if (K143Spine.Batch) K143Spine.Enter();   // kit 14.3 spine: inside a run of checked skeleton-updater Updates, any engine callback but the checked one joins first
#if !SHEPHERD_EBOOT
        if (K144Trace != null) K144TraceCall(n, what);   // kit 14.4 cdispatch: SHEPHERD_K144_CALLTRACE (Mac check: every engine callback, in order)
#endif
        try { d(); }
        catch (Exception e) { Log.Exception(e, $"{what} {n.Managed?.GetType().FullName} '{n.Name}'"); }
        if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
        if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (Mac test runs only)
#endif
    }
    /// <summary>Kit #7 (Diag/K7Prof.cs, SHEPHERD_K7_PROF): the profiler's id of m's message in phase ph (3 = Start).</summary>
    static int K7Id(NMono m, int ph)
    {
        var g = For(m); var a = g.K7 ??= new[] { -1, -1, -1, -1, -1, -1, -1 };   // (kit 14.2 menu: + Awake, OnEnable, OnDisable)
        if (a[ph] < 0) a[ph] = Diag.K7Prof.TypeId(m.Managed.GetType(), ph);
        return Diag.K7Prof.Spine(a[ph], m);
    }
    static void PhaseCheck(int ph, NMono[] buf, int n) => Shepherd.Engine.Render.HotCheck.PhaseList(Active, buf, n, m => PhaseMsg(For(m), ph) != null);   // (its own method: the closure is made only in check runs)

    public static readonly List<NMono> Active = new();       // enabled && activeInHierarchy (Update set)
    static readonly List<NMono> PendingStart = new();
    /// <summary>Kit 14.3 prep, row (b) (Runtime/K143Starts.cs): the Start pass's queue that parks the behaviours waiting disabled for their first Start
    /// instead of re-visiting them every frame (the same Starts, frames and order); null with SHEPHERD_K143_STARTS=0 (PendingStart, as before).</summary>
    static readonly K143Starts StartQ = K143Starts.On ? new K143Starts { KeyOf = m => For(m).Order } : null;
    /// <summary>A destroy path's removal from the Start queue (the old PendingStart.Remove).</summary>
    static void StartRemoved(NMono m) { if (StartQ != null) StartQ.Removed(m); else PendingStart.Remove(m); }
    static List<NMono> _startsOrig;
    static void StartsCheck(NMono[] starts, int n) => _startsOrig = starts.Take(n).ToArray().OrderBy(x => For(x.Managed.GetType()).Order).ToList();
    const int StartsSmall = 32; static readonly NMono[] _starts = new NMono[StartsSmall]; static readonly int[] _startKeys = new int[StartsSmall];
    // kit #8 speed (lever 2, "no LINQ re-sort"): the same path for any number of pending Starts, in buffers kept between frames (grown, never
    // shrunk). In the intro thousands of behaviours sit in PendingStart for good -- pooled objects enabled then disabled before their first Start
    // (ObjectPool's startup pools): the >32 path re-sorted all of them with PendingStart.ToArray() + OrderBy every frame (Mac intro window:
    // 157 MiB of allocation per 1,000 frames, 0.88 ms a frame). Kept in their sorted order from frame to frame, a stable insertion sort passes
    // over them in one comparison each; a long reorder (a scene's many new behaviours) falls back to the stable merge sort. Same order as
    // OrderBy (stable, by Order), the same loop. SHEPHERD_K8_LISTS=0: kit #7's OrderBy path above 32.
    static NMono[] _startsBig = Array.Empty<NMono>(); static int[] _startKeysBig = Array.Empty<int>();
    static bool _activeDirty;

    /// <summary>Kit 14.3 prep, row (b): the Start pass over the queue -- the old pass's loop body, for the entries the queue hands out in the old order
    /// (the ones waiting disabled are parked by the queue, not visited again until they are enabled).</summary>
    static void StartsQ(bool k7)
    {
        var q = StartQ; long v0 = q.Visited;
        q.Begin();
        try
        {
            while (q.Next(out var m))
            {
                var g = For(m.Managed.GetType()); m.Started = true;
                if (k7) Diag.K7Prof.Push(K7Id(m, 3));
#if !SHEPHERD_EBOOT
                if (K143Trace != null) StartTraceLine(m);
#endif
                Call(m, g.Start, "Start");
                if (k7) Diag.K7Prof.Pop();
                if (g.K6) VitaToggles.AfterStart(m.Managed);
            }
        }
        finally { q.End(); }
        if (Diag.K7Prof.Sub) Diag.K7Prof.Count(Diag.K7Prof.CStartsVisited, q.Visited - v0);
    }
    /// <summary>Kit 14.3 prep (the profiler): per frame, the entries the Start pass visits / keeps parked -- with the row off, every waiting entry is
    /// visited (the old list's length at the pass).</summary>
    internal static void K143StartCounts()
    {
        if (!Diag.K7Prof.Sub) return;
        if (StartQ != null) Diag.K7Prof.Count(Diag.K7Prof.CStartsParked, StartQ.Parked);
        else if (PendingStart.Count > 0) Diag.K7Prof.Count(Diag.K7Prof.CStartsVisited, PendingStart.Count);
    }
#if !SHEPHERD_EBOOT
    /// <summary>Kit 14.3 prep (Mac tests): SHEPHERD_K143_STARTTRACE=&lt;file&gt; -- one line per Start call, in both arms (frame, the pass's position,
    /// type, instance id), so the row's ON and OFF runs of one route compare their Starts line for line.</summary>
    static readonly System.IO.StreamWriter K143Trace = Environment.GetEnvironmentVariable("SHEPHERD_K143_STARTTRACE") is { Length: > 0 } tp ? new System.IO.StreamWriter(tp) { AutoFlush = true } : null;
    static int _traceFrame = -1, _tracePos;
    static void StartTraceLine(NMono m)
    {
        int f = Time.FrameCount; if (f != _traceFrame) { _traceFrame = f; _tracePos = 0; }
        K143Trace.WriteLine($"{f}\t{_tracePos++}\t{m.Managed?.GetType().FullName}\t{m.InstanceId}");
    }
#endif
    /// <summary>Kit 14.3 prep: the queue's totals for the session's end line (null with the row off).</summary>
    internal static string K143StartTotals() => StartQ == null ? null : $"{StartQ.Passes} passes visited {StartQ.Visited} entries; {StartQ.ParkedTotal} parkings, {StartQ.Unparked} taken back, {StartQ.Parked} parked at the end, {StartQ.Renumbers} renumberings; in-pass rules: {StartQ.UnparkedIntoPass} taken back into the running pass, {StartQ.PassAddsBetween} adds placed between ticks, {StartQ.PassAddsAfter} after all";

    static void Call(NObj n, MethodInfo m, string what)
    {
        if (m == null || n.Destroyed) return;
        if (K143Spine.Batch) K143Spine.Enter();   // kit 14.3 spine: inside a run of checked skeleton-updater Updates, any engine callback but the checked one joins first
#if !SHEPHERD_EBOOT
        if (K144Trace != null) K144TraceCall(n, what);   // kit 14.4 cdispatch: SHEPHERD_K144_CALLTRACE (Mac check: every engine callback, in order)
#endif
        try
        {
            var r = m.Invoke(n.Managed, null);
            if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
            if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (Mac test runs only)
#endif
            if (r is IEnumerator e && n is NMono mono) Coroutines.Start(mono, e, m.Name);
        }
        catch (Exception e)
        {
            Log.Exception(e, $"{what} {n.Managed?.GetType().FullName} '{n.Name}'");
            if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
            if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (review fix: a callback that threw after handing work)
#endif
        }
    }

    // ---------- activation ----------
    public static void Awake(NMono m) { if (m.Awoken) return; m.Awoken = true; if (TraceAwake != null) TraceAwakeLine(m); if (Profile.Vita) { Impl.VitaPad.BeforeAwake(m.Managed); VitaMemory.BeforeAwake(m.Managed); } var g = For(m.Managed.GetType()); if (g.Awake != null && Diag.K7Prof.LifeMsgs) { Diag.K7Prof.Push(K7Id(m, 4)); Call(m, g.Awake, "Awake"); Diag.K7Prof.Pop(); } else Call(m, g.Awake, "Awake"); if (Time.VirtualRealtime) RewiredClock.AfterAwake(m.Managed); if (g.K8) K8Play.AfterAwake(m.Managed); }
    /// <summary>kit5 mem (diagnostic, off unless set): SHEPHERD_TRACE_AWAKE=&lt;type short name&gt;[,...] logs each Awake of those types with the
    /// GameObject path, its activeInHierarchy, every UnityEngine.Object field's source file / path id, and the caller.</summary>
#if !SHEPHERD_EBOOT
    static readonly HashSet<string> TraceAwake = Environment.GetEnvironmentVariable("SHEPHERD_TRACE_AWAKE") is { Length: > 0 } ta ? new(ta.Split(',')) : null;
#else
    static readonly HashSet<string> TraceAwake = null;   // kit #5 integration: the diagnostic is not in the eboot (SHEPHERD_ENGINE_TOOLS=1 keeps it)
    static void TraceAwakeLine(NMono m) { }
#endif
#if !SHEPHERD_EBOOT
    static void TraceAwakeLine(NMono m)
    {
        var t = m.Managed.GetType(); if (!TraceAwake.Contains(t.Name)) return;
        try
        {
            var path = new System.Text.StringBuilder(); for (var tr = m.Go?.Components.FirstOrDefault(c => c is NTransform) as NTransform; tr != null; tr = tr.Parent) path.Insert(0, "/" + tr.Name);
            var refs = new System.Text.StringBuilder();
            for (var c = t; c != null && c != typeof(object); c = c.BaseType)
                foreach (var fi in c.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly))
                    if (typeof(UnityEngine.Object).IsAssignableFrom(fi.FieldType) && fi.GetValue(m.Managed) is UnityEngine.Object u && Objects.Get(u) is { } r && r.SourceFile != null)
                        refs.Append($" {fi.Name}='{r.Name}'@{(r.SourceFile as Shepherd.Assets.SerializedFile)?.Name}#{r.PathId}");
            var st = new System.Diagnostics.StackTrace(2, false).ToString().Replace(Environment.NewLine, " < ").Replace("   at ", "");
            Log.Info($"[awake] {t.Name} go='{path}' activeInHierarchy={m.Go?.ActiveInHierarchy} scene={m.Go?.Scene}{refs} via {st[..Math.Min(900, st.Length)]}");
        }
        catch (Exception e) { Log.Warn($"[awake] trace: {e.Message}"); }
    }
#endif
    public static void Enable(NMono m)
    {
        if (m.IsEnabledCalled || m.Destroyed) return;
        m.IsEnabledCalled = true; Active.Add(m); _activeDirty = true; if (K144Lists) K144Added(m); _activeVer++;   // (kit 14.4 cdispatch: the phase lists follow the add)
        if (!m.Started) { if (StartQ != null) StartQ.Enable(m, For(m).Order); else PendingStart.Add(m); m.StartQueued = true; }   // (kit 14.3 prep: the queue)
        var oe = For(m.Managed.GetType()).OnEnable;
        if (oe != null && Diag.K7Prof.LifeMsgs) { Diag.K7Prof.Push(K7Id(m, 5)); Call(m, oe, "OnEnable"); Diag.K7Prof.Pop(); } else Call(m, oe, "OnEnable");   // (kit 14.2 menu: timed with the profiler)
    }
    public static void Disable(NMono m)
    {
        if (!m.IsEnabledCalled) return;
        m.IsEnabledCalled = false; bool k144rm = Active.Remove(m); if (K144Lists) K144Removed(m, k144rm); _activeVer++;   // (kit 14.4 cdispatch: the phase lists follow the removal)
        var od = For(m.Managed.GetType()).OnDisable;
        if (od != null && Diag.K7Prof.LifeMsgs) { Diag.K7Prof.Push(K7Id(m, 6)); Call(m, od, "OnDisable"); Diag.K7Prof.Pop(); } else Call(m, od, "OnDisable");   // (kit 14.2 menu: timed with the profiler)
    }

    /// <summary>The GameObject (or an ancestor) just became active in hierarchy: Awake + OnEnable everything under it, depth first, parent
    /// before child (kit 14.4's order; kit 15 route: BecameActive in Lifecycle.K15.cs sorts an activation that holds ordered scripts).</summary>
    // (menu-speed: the loops below iterate pooled copies -- Pooled<T>.Copy, what List.ToArray() gave -- instead of a new array each)
    static void BecameActiveDepthFirst(NGameObject go)
    {
        if (go.Transform.PhysInterest != 0) Physics.PhysWorld.Activated(go);   // physics stage 0: the activation hook (an empty facade)
        var cs = Pooled<NComponent>.Copy(go.Components, out int n);
        try { for (int i = 0; i < n; i++) if (cs[i] is NMono m && !m.Destroyed) { Awake(m); if (m.Enabled && !m.Destroyed && go.ActiveInHierarchy) Enable(m); } }
        finally { Pooled<NComponent>.Back(cs, n); }
        var ch = Pooled<NTransform>.Copy(go.Transform.Children, out int k);
        try { for (int i = 0; i < k; i++) if (ch[i].Go.ActiveSelf) BecameActiveDepthFirst(ch[i].Go); }
        finally { Pooled<NTransform>.Back(ch, k); }
    }
    public static void BecameInactive(NGameObject go)
    {
        if (go.Transform.PhysInterest != 0) Physics.PhysWorld.Deactivated(go);   // physics stage 0: the activation hook (an empty facade)
        var cs = Pooled<NComponent>.Copy(go.Components, out int n);
        try { for (int i = 0; i < n; i++) if (cs[i] is NMono m) { Disable(m); Coroutines.StopAll(m); } }
        finally { Pooled<NComponent>.Back(cs, n); }
        var ch = Pooled<NTransform>.Copy(go.Transform.Children, out int k);
        try { for (int i = 0; i < k; i++) if (ch[i].Go.ActiveSelf) BecameInactive(ch[i].Go); }
        finally { Pooled<NTransform>.Back(ch, k); }
    }
    public static void SetActive(NGameObject go, bool v)
    {
        if (go.ActiveSelf == v) return;
        bool before = go.ActiveInHierarchy; go.ActiveSelf = v; bool after = go.ActiveInHierarchy;
        if (!before && after) BecameActive(go); else if (before && !after) BecameInactive(go);
    }
    public static void SetEnabled(NBehaviour b, bool v)
    {
        if (b.Enabled == v) return; b.Enabled = v;
        if (b is Physics.NCollider2D) Physics.PhysWorld.Enabled(b, v);   // physics stage 0: the enable hook (an empty facade)
        if (b is NMono m && m.Go != null && m.Go.ActiveInHierarchy && m.Awoken) { if (v) Enable(m); else Disable(m); }
    }

    // ---------- creation ----------
    public static NGameObject NewGameObject(GameObject managed, string name, bool rect = false)
    {
        var go = Objects.Bind(managed, new NGameObject { Name = name ?? "New Game Object" });
        var tType = rect ? typeof(RectTransform) : typeof(Transform);
        var tr = Objects.Bind(Objects.NewManaged(tType), new NTransform { Go = go, Name = go.Name, IsRect = rect });
        go.Components.Add(tr); Scenes.AddRoot(go);
        return go;
    }

    public static NComponent NewComponentRecord(Type t) =>
        typeof(MonoBehaviour).IsAssignableFrom(t) ? new NMono() :
        typeof(CanvasRenderer).IsAssignableFrom(t) ? new NCanvasRenderer() :
        typeof(Transform).IsAssignableFrom(t) ? new NTransform { IsRect = typeof(RectTransform).IsAssignableFrom(t) } :
        (Physics.PhysConfig.On ? Physics.PhysRecords.New(t) : null) ??   // physics stage 0 (plan 1.4): typed records for Rigidbody2D / colliders, by name
        (typeof(Behaviour).IsAssignableFrom(t) ? new NBehaviour() :
        typeof(Renderer).IsAssignableFrom(t) ? new NRenderer() : new NComponent());   // menu-speed: NRenderer = NComponent + the world pass's bag cache

    /// <summary>AddComponent: bind first, then run the managed ctor (field initializers), then Awake/OnEnable if active.</summary>
    public static Component AddComponent(NGameObject go, Type t, bool runCallbacks = true)
    {
        if (t == null || t.IsAbstract || t.IsInterface) { Log.Error($"AddComponent: bad type {t}"); return null; }
        if (typeof(Transform).IsAssignableFrom(t))
        {
            if (t == typeof(RectTransform) && !go.Transform.IsRect) return ConvertToRect(go);
            return (Component)go.Transform.Managed;
        }
        foreach (var req in RequiredComponents(t))
        {
            bool has = false; foreach (var c in go.Components) if (req.IsInstanceOfType(c.Managed)) { has = true; break; }   // (was Components.Any(closure))
            if (!has) AddComponent(go, req, runCallbacks);
        }
        var managed = Objects.NewManaged(t);
        var rec = Objects.Bind(managed, NewComponentRecord(t)); rec.Go = go; rec.Name = go.Name;
        go.Components.Add(rec);
        if (rec is Physics.NCollider2D fit && Physics.PhysConfig.Level >= 1 && Physics.PhysWorld.Sim) Physics.PhysRecords.AutoFit(fit, go);   // physics since E1: H-AUTOFIT=on (level 1+ with a core; kit #8 review: without one = stage 0 = level 0, as the logs say)
        if (rec is Physics.NRigidbody2D or Physics.NCollider2D or Physics.NCollider3D) { Physics.PhysRecords.NoteRuntime(); Physics.PhysWorld.Added(rec); Physics.PhysWorld.AddedAtRuntime(rec); }   // physics stage 0: the add hook (Stage 4a: a runtime composite)
        Objects.RunCtor(managed);
        if (runCallbacks && rec is NMono m && go.ActiveInHierarchy) { Awake(m); if (m.Enabled && go.ActiveInHierarchy) Enable(m); }
        return (Component)managed;
    }

    static Component ConvertToRect(NGameObject go)
    {
        var old = go.Transform; var managed = Objects.NewManaged(typeof(RectTransform));
        var rt = Objects.Bind(managed, new NTransform { Go = go, Name = go.Name, IsRect = true, Parent = old.Parent, LocalPosition = old.LocalPosition, LocalRotation = old.LocalRotation, LocalScale = old.LocalScale });
        if (old.Children.Count > 0) rt.ChildrenW.AddRange(old.Children); foreach (var c in rt.Children) c.Parent = rt;   // (kit 14.4 mem: ChildrenW, the list made on its first write)
        if (old.Parent != null) { int i = old.Parent.Children.IndexOf(old); old.Parent.ChildrenW[i] = rt; }
        go.Components[0] = rt;
        if (old.PhysInterest != 0 || old.PhysDesc != 0) Physics.PhysWorld.TransformReplaced(old, rt);   // physics stage 0: the interest moves to the new transform
        Objects.Kill(old);
        return (Component)managed;
    }

    static readonly Dictionary<Type, Type[]> RequiredCache = new();
    /// <summary>[RequireComponent] closure inputs of t, cached per type (attribute reflection allocated on every AddComponent).</summary>
    static Type[] RequiredComponents(Type t)
    {
        if (!RequiredCache.TryGetValue(t, out var r)) RequiredCache[t] = r = RequiredComponentsUncached(t).ToArray();
        return r;
    }
    static IEnumerable<Type> RequiredComponentsUncached(Type t)
    {
        for (var c = t; c != null && c != typeof(MonoBehaviour); c = c.BaseType)
            foreach (var a in c.GetCustomAttributes(false).Where(a => a.GetType().Name == "RequireComponent"))
                foreach (var f in new[] { "m_Type0", "m_Type1", "m_Type2" })
                {
                    var v = a.GetType().GetField(f, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)?.GetValue(a) as Type;
                    if (v != null && v != t) yield return v;
                }
    }

    // ---------- destruction ----------
    static readonly List<(NObj n, double at)> DestroyQueue = new();
    /// <summary>menu-speed (top hotspots): &gt; 0 while a GameObject's subtree is being destroyed. DestroyTree kills the records (their names leave
    /// GameObject.Find's name filter) before the root is unlinked from its parent / scene, so in that window a destroyed GameObject is still
    /// reachable by Find's walk; Find takes the filter's shortcut only at 0.</summary>
    internal static int DestroyDepth;
    public static void Destroy(NObj n, float delay)
    {
        if (n == null || n.Destroyed) return;
        DestroyQueue.Add((n, Time.Now + Math.Max(0, delay)));
        if (delay <= 0f && Physics.PhysConfig.Level >= 2 && Physics.PhysWorld.Sim2) Physics.PhysWorld.DestroyRequested(n);   // physics Stage 2 since E1: Unity's colliders leave the world at the Destroy call (level 2+ only)
    }
    public static void DestroyNow(NObj n)
    {
        if (n == null || n.Destroyed) return;
        Triggers2D.Destroying(n);   // fid1-fixup D5: a touching collider in it: the surviving side hears OnTriggerExit2D now
        switch (n)
        {
            case NGameObject go:
                if (go.ActiveInHierarchy) BecameInactive(go);
                if (go.Transform.PhysDesc != 0) Physics.PhysWorld.SubtreeGone(go.Transform);   // physics stage 0: the ancestors lose the subtree's interested transforms
                DestroyDepth++;   // menu-speed (top hotspots): see DestroyDepth
                try
                {
                    DestroyTree(go);
                    var tr = go.Transform; if (tr.Parent != null) tr.Parent.Children.Remove(tr); else Scenes.RemoveRoot(go);
                }
                finally { DestroyDepth--; }
                break;
            case NTransform t: DestroyNow(t.Go); break;
            case NComponent c:
                if (c is NMono m) { Disable(m); Coroutines.StopAll(m); if (m.Awoken) Call(m, For(m.Managed.GetType()).OnDestroy, "OnDestroy"); StartRemoved(m); }
                c.Go?.Components.Remove(c); Objects.Kill(c);
                break;
            default:
                if (n.Managed is ScriptableObject) { Call(n, For(n.Managed.GetType()).OnDisable, "OnDisable"); Call(n, For(n.Managed.GetType()).OnDestroy, "OnDestroy"); }
                Objects.Kill(n); break;
        }
    }
    static void DestroyTree(NGameObject go)
    {
        if (K6Engine.DestroyOrder) { WillDestroyTree(go); KillTree(go); return; }   // kit #6 (b): Unity's two passes
        var ch = Pooled<NTransform>.Copy(go.Transform.Children, out int k);
        try { for (int i = 0; i < k; i++) DestroyTree(ch[i].Go); }
        finally { Pooled<NTransform>.Back(ch, k); }
        var cs = Pooled<NComponent>.Copy(go.Components, out int n);
        try
        {
            for (int i = 0; i < n; i++)
                if (cs[i] is NMono m)
                {
                    Coroutines.StopAll(m); Invokes.CancelAll(m); if (m.Awoken) Call(m, For(m.Managed.GetType()).OnDestroy, "OnDestroy");
                    // kit3 (sub-menus): both removals were unconditional linear scans, and a destroyed hierarchy's behaviours are almost never in
                    // either list: closing the Settings screen (17,984 behaviours against ~5,000 Active and a few hundred PendingStart) made
                    // 19.4 M comparisons, a 645 ms frame on the Mac interpreter (~40 s on the Vita). A behaviour is in Active only while
                    // IsEnabledCalled (Enable sets it and adds; Disable clears it and removes; only this line removes without clearing, and the
                    // behaviour is destroyed then). It is in PendingStart only if it was ever queued (Enable sets StartQueued when it adds) and
                    // not started -- except one enabled again during the Start pass that then starts it, which the next pass drops unseen
                    // (started); left there, it changes no call.
                    if (m.StartQueued && !m.Started) StartRemoved(m);
                    bool k144rm = m.IsEnabledCalled && Active.Remove(m);
                    if (K144Lists) K144Removed(m, k144rm);   // (kit 14.4 cdispatch: the phase lists follow the removal; a behaviour that was not in Active changes none)
                    _activeVer++;
                }
        }
        finally { Pooled<NComponent>.Back(cs, n); }
        cs = Pooled<NComponent>.Copy(go.Components, out n);
        try { for (int i = 0; i < n; i++) Objects.Kill(cs[i]); }
        finally { Pooled<NComponent>.Back(cs, n); }
        Objects.Kill(go);
    }

    /// <summary>Kit #6 (b): the first of Unity's two passes over a destroyed hierarchy (read from the game's UnityPlayer: GameObject's
    /// will-destroy step marks the object as being destroyed and calls each component's will-destroy -- a MonoBehaviour's OnDestroy -- in
    /// component order, then recurses into the children: pre-order, parent first). Nothing is deleted in this pass, so every OnDestroy
    /// still finds the whole hierarchy: BiomeConstants.OnDestroy reaches its particle child, StencilBufferRender its own Camera. Kit #5
    /// (SHEPHERD_K6_DESTROY_ORDER=0) deleted each child subtree before its parent's OnDestroy ran.</summary>
    static void WillDestroyTree(NGameObject go)
    {
        var cs = Pooled<NComponent>.Copy(go.Components, out int n);
        try
        {
            for (int i = 0; i < n; i++)
                if (cs[i] is NMono m && !m.Destroyed)
                {
                    Coroutines.StopAll(m); Invokes.CancelAll(m); if (m.Awoken) Call(m, For(m.Managed.GetType()).OnDestroy, "OnDestroy");
                    if (m.StartQueued && !m.Started) StartRemoved(m);   // (DestroyTree's rules, unchanged)
                    bool k144rm = m.IsEnabledCalled && Active.Remove(m);
                    if (K144Lists) K144Removed(m, k144rm);   // (kit 14.4 cdispatch: the phase lists follow the removal; a behaviour that was not in Active changes none)
                    _activeVer++;
                }
        }
        finally { Pooled<NComponent>.Back(cs, n); }
        var ch = Pooled<NTransform>.Copy(go.Transform.Children, out int k);
        try { for (int i = 0; i < k; i++) if (!ch[i].Go.Destroyed) WillDestroyTree(ch[i].Go); }
        finally { Pooled<NTransform>.Back(ch, k); }
    }
    /// <summary>Kit #6 (b): the second pass deletes in kit #5's order (each child subtree, then the object's components, then the object):
    /// the records leave the registry's slot order exactly as before.</summary>
    static void KillTree(NGameObject go)
    {
        var ch = Pooled<NTransform>.Copy(go.Transform.Children, out int k);
        try { for (int i = 0; i < k; i++) KillTree(ch[i].Go); }
        finally { Pooled<NTransform>.Back(ch, k); }
        var cs = Pooled<NComponent>.Copy(go.Components, out int n);
        try { for (int i = 0; i < n; i++) Objects.Kill(cs[i]); }
        finally { Pooled<NComponent>.Back(cs, n); }
        Objects.Kill(go);
    }

    // ---------- ScriptableObject ----------
    public static void ScriptableAwakeEnable(NObj so)
    {
        var msgs = For(so.Managed.GetType()); Call(so, msgs.Awake, "Awake"); Call(so, msgs.OnEnable, "OnEnable");
    }

    // ---------- the frame ----------
    public static Action Render;
    static readonly MethodInfo SyncInit = typeof(MonoBehaviour).Assembly.GetType("UnityEngine.UnitySynchronizationContext")?.GetMethod("InitializeSynchronizationContext", BindingFlags.Static | BindingFlags.NonPublic);
    static readonly MethodInfo SyncExec = typeof(MonoBehaviour).Assembly.GetType("UnityEngine.UnitySynchronizationContext")?.GetMethod("ExecuteTasks", BindingFlags.Static | BindingFlags.NonPublic);
    public static void InstallSyncContext() { try { SyncInit?.Invoke(null, null); Log.Info($"UnitySynchronizationContext installed: {SynchronizationContext.Current?.GetType().Name}"); } catch (Exception e) { Log.Exception(e, "UnitySynchronizationContext"); } }
    static double _fixedAcc;
    /// <summary>Physics Stage 1 (slot C, H-INTERP): (Time.time - fixedTime) / fixedDeltaTime -- the frame clock's remainder, or the wall clock's.</summary>
    internal static double FixedAlpha => Time.Wall ? (Time.Now - Time.FixedNow) / Time.FixedDeltaTime : _fixedAcc / Time.FixedDeltaTime;
    public static void Frame()
    {
        Time.BeginFrame();
        if (Assets.K143Atlas.Pending) Assets.K143Atlas.FrameStart();   // kit 14.3 ui: late-binding sprite atlases requested (nothing waiting: one bool test)
        if (K143FirstUse.Pending) K143FirstUse.FrameStart();   // kit 14.3 ui: the last frame's first-use type tables line (measurement only; one bool test)
#if !SHEPHERD_NO_K8
        if (K8Preload.On) K8Preload.Tick();   // kit #8 boot track: the read-order map's window / the idle-window preload (data only)
#endif
#if !SHEPHERD_NO_K144AHEAD
        if (K144Ahead.On) K144Ahead.Tick();   // kit 14.4 ahead: the route's next window (data only; off or no route: one bool test)
#endif
        bool k7 = Diag.K7Prof.Types;   // kit #7: per-behaviour keys of the profiler (off: SHEPHERD_K7_PROF unset)
        Diag.K7Prof.Push(Diag.K7Prof.ZStarts);
        // Start (before first Update)
        K143StartCounts();
        if (StartQ != null) { if (StartQ.Live > 0) StartsQ(k7); }   // kit 14.3 prep, row (b): the queue (the same Starts in the same order)
        else if (PendingStart.Count > 0 && (!Shepherd.Engine.Render.HotCfg.On || (PendingStart.Count > StartsSmall && !K8Speed.Lists)))
        {
            var starts = PendingStart.ToArray(); PendingStart.Clear();
            foreach (var m in starts.OrderBy(x => For(x.Managed.GetType()).Order))
            {
                if (m.Destroyed || m.Started || !m.IsEnabledCalled) { if (!m.Started && !m.Destroyed) PendingStart.Add(m); continue; }
                var g = For(m.Managed.GetType()); m.Started = true;
                if (k7) Diag.K7Prof.Push(K7Id(m, 3));
#if !SHEPHERD_EBOOT
                if (K143Trace != null) StartTraceLine(m);
#endif
                Call(m, g.Start, "Start");
                if (k7) Diag.K7Prof.Pop();
                if (g.K6) VitaToggles.AfterStart(m.Managed);
            }
        }
        else if (PendingStart.Count > 0)
        {   // menu-speed (top hotspots): the same for a few behaviours (every idle frame: the game makes objects per frame) without LINQ's
            // buffers: the copy, every key computed first in element order (as OrderBy does), a stable insertion sort (OrderBy is stable), the same loop
            int n = PendingStart.Count; var starts = _starts; var keys = _startKeys;
            if (n > StartsSmall)
            {   // kit #8 (SHEPHERD_K8_LISTS): the kept, grown buffers
                if (_startsBig.Length < n) { _startsBig = new NMono[Math.Max(256, n + n / 4)]; _startKeysBig = new int[_startsBig.Length]; }
                starts = _startsBig; keys = _startKeysBig;
            }
            PendingStart.CopyTo(starts); PendingStart.Clear();
            for (int i = 0; i < n; i++) keys[i] = For(starts[i]).Order;   // (For(m): the record's cached message table = For(its type))
            if (Shepherd.Engine.Render.HotCfg.Check) StartsCheck(starts, n);   // (the OrderBy order of the unsorted copy, computed before the sort)
            long moves = 0, budget = 8L * n + 4096;
            for (int i = 1; i < n; i++)
            {
                int k = keys[i]; if (keys[i - 1] <= k) continue;
                var x = starts[i]; int j = i - 1;
                while (j >= 0 && keys[j] > k) { keys[j + 1] = keys[j]; starts[j + 1] = starts[j]; j--; }
                keys[j + 1] = k; starts[j + 1] = x;
                if ((moves += i - 1 - j) > budget) { MergeSortStable(starts, keys, n); break; }   // (stable: the same order; a long reorder only)
            }
            if (Shepherd.Engine.Render.HotCfg.Check) Shepherd.Engine.Render.HotCheck.Seq(Shepherd.Engine.Render.HotCheck.Starts, new ArraySegment<NMono>(starts, 0, n), _startsOrig);
            try
            {
                for (int i = 0; i < n; i++)
                {
                    var m = starts[i];
                    if (m.Destroyed || m.Started || !m.IsEnabledCalled) { if (!m.Started && !m.Destroyed) PendingStart.Add(m); continue; }
                    var g = For(m.Managed.GetType()); m.Started = true;
                    if (k7) Diag.K7Prof.Push(K7Id(m, 3));
#if !SHEPHERD_EBOOT
                    if (K143Trace != null) StartTraceLine(m);
#endif
                    Call(m, g.Start, "Start");
                    if (k7) Diag.K7Prof.Pop();
                    if (g.K6) VitaToggles.AfterStart(m.Managed);
                }
            }
            finally { Array.Clear(starts, 0, n); }
        }
        if (_activeDirty)
        {   // kit #8 speed: the profiler's "Active list sort" zone (30) -- only with the track on (review fix: SHEPHERD_K8_SPEED=0 = kit #7's prof.tsv,
            // the sort's time in "Start calls" again); no try/finally, as every kit #7 zone: K7Prof.FrameBegin unwinds a zone an exception skipped
            bool zs = K8Speed.Track; if (zs) Diag.K7Prof.Push(Diag.K7Prof.ZSort);
            bool k144mv = true;
            if (K6Cfg.StableOrder) k144mv = SortActiveStable(); else Active.Sort((a, b) => For(a.Managed.GetType()).Order.CompareTo(For(b.Managed.GetType()).Order));
            if (K144Lists) K144Sorted(k144mv);   // (kit 14.4 cdispatch: a sort that moved nothing leaves the phase lists as they are)
            _activeDirty = false; _activeVer++;
            if (zs) Diag.K7Prof.Pop();
        }
        Diag.K7Prof.Pop();
        if (PhysSlots) Physics.PhysWorld.EarlyUpdate();   // physics stage 0, loop slot A (plan section 3): Stage 1 restores interpolated bodies' true poses here
        // FixedUpdate at fixed rate
        if (!Time.Wall)
        {   // frame clock (Runtime/Time.cs): the reference timeline of the scripted runs, unchanged (at 1/60 s per frame the cap never binds)
            _fixedAcc += Time.DeltaTime; int steps = 0, done = 0;
            long k0 = FixedSteps.On ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;   // kit #8: the per-scene steps / frame (counted and timed only)
            while (_fixedAcc >= Time.FixedDeltaTime && steps++ < FrameStepCap)   // physics Stage 3: Unity's rule (no cap) where Stage 3 runs; 5 otherwise (SHEPHERD_PHYS_STEPCAP)
            {
                _fixedAcc -= Time.FixedDeltaTime; Time.FixedNow += Time.FixedDeltaTime;
                if (FrameFixedTime) { Time.FixedUnscaledDeltaTime = Time.TimeScale > 0 ? Time.FixedDeltaTime / Time.TimeScale : Time.FixedDeltaTime; Time.FixedUnscaledNow += Time.FixedUnscaledDeltaTime; }   // (Stage 3 time fixes: the fixed unscaled clock)
                long fx0 = Diag.SimStats.FixedTiming ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;   // kit4 intro-plan diag (timing only)
                Diag.K7Prof.Push(Diag.K7Prof.ZFixed); FixedStep(); Diag.K7Prof.Pop(); done++;
                if (Diag.SimStats.FixedTiming) Diag.SimStats.NoteFixedStep(System.Diagnostics.Stopwatch.GetTimestamp() - fx0);
            }
            if (FixedSteps.On) FixedSteps.Note(done, System.Diagnostics.Stopwatch.GetTimestamp() - k0);
        }
        else
        {   // kit3 play mode: Unity's StepFixedTime, as many 50 Hz steps as time needs (kit #3 review: counted and timed for the heartbeat)
            long f0 = System.Diagnostics.Stopwatch.GetTimestamp(); int steps = 0;
            while (Time.StepFixedTime()) { Diag.K7Prof.Push(Diag.K7Prof.ZFixed); FixedStep(); Diag.K7Prof.Pop(); steps++; }
            long ft = System.Diagnostics.Stopwatch.GetTimestamp() - f0;
            Time.NoteFixedFrame(steps, ft);
            if (FixedSteps.On) FixedSteps.Note(steps, ft);   // kit #8: the per-scene steps / frame
        }
        if (PhysSlots) Physics.PhysWorld.Update();   // physics stage 0, loop slot C: Stage 1's interpolation (slot C) and render-pose snapshot

        Shepherd.Audio.Silence.BeforeUpdates();   // Mac default, headless: mute FMOD before RuntimeManager.Update's first Studio update
#if !SHEPHERD_EBOOT
        Diag.TestAstar.BeforeUpdates();          // kit #7 tests: SHEPHERD_TEST_ASTAR (Mac test runs only; not in the eboots)
#endif
        Diag.K7Prof.Push(Diag.K7Prof.ZUpdate);
        int nu = PhaseSnapshot(PhUpdate, ref _updateBuf, ref _updateD); var ud = Shepherd.Engine.Render.HotCfg.On ? _updateD : null;
        bool pf = Prefetch.On;   // kit #9 engine (SHEPHERD_K9_PREFETCH, off): the next behaviour's record prefetched while this one runs
        if (K143Spine.Batch && K144Hook && ud != null) UpdateLoopK144(nu, ud, pf, k7); else   // kit 14.4 cdispatch: UpdateLoopChecked's loop; a callback of a type the schedule does not name, right after another such, without the hook's repeat of the join test (Runtime/Lifecycle.K144.cs; SHEPHERD_K144_DISPATCH=0: the loops below)
#if !SHEPHERD_EBOOT
        if (Diag.TestSpine.Par || Diag.K143SpineLog.On) UpdateLoopChecked(nu, ud, pf, k7); else   // kit 14.3 spine: the Mac's par join / the pose and event log (Mac test runs only)
#endif
        if (K143Spine.Batch) UpdateLoopChecked(nu, ud, pf, k7); else   // kit 14.3 spine: the exact schedule's joins (Runtime/K143Spine.cs; SHEPHERD_K143_SPINE_SCHED=free / SHEPHERD_K143_SPINE=0: the plain loop below)
        for (int i = 0; i < nu; i++) { var m = _updateBuf[i]; if (pf && i + 1 < nu) Prefetch.Line(_updateBuf[i + 1]); if (m.Started && m.IsEnabledCalled) { if (k7) Diag.K7Prof.Push(K7Id(m, PhUpdate)); if (ud != null) CallD(m, For(m).Update, ud[i], "Update"); else Call(m, For(m).Update, "Update"); if (k7) Diag.K7Prof.Pop(); } }
        Array.Clear(_updateBuf, 0, nu); if (ud != null) Array.Clear(ud, 0, nu);
        Diag.K7Prof.Pop();
        Diag.K7Prof.Push(Diag.K7Prof.ZCoNext); Coroutines.Resume(Coroutines.Wait.NextFrame); Diag.K7Prof.Pop();
        Diag.K7Prof.Push(Diag.K7Prof.ZSync);
        try { SyncExec?.Invoke(null, null); } catch (Exception e) { Log.Exception(e, "UnitySynchronizationContext.ExecuteTasks"); }
        if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
        if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (review fix: the synchronization context's tasks)
#endif
        Diag.K7Prof.Pop();
        Diag.K7Prof.Push(Diag.K7Prof.ZInvokes); Invokes.Tick(); Diag.K7Prof.Pop();
        if (!K6Engine.Video) { Diag.K7Prof.Push(Diag.K7Prof.ZVideo); Impl.VideoIcalls.Tick(); Diag.K7Prof.Pop(); }   // kit #5's place (before LateUpdate)
        Diag.K7Prof.Push(Diag.K7Prof.ZAnimator); Anim.AnimatorRuntime.UpdateAll(); Diag.K7Prof.Pop();
        Diag.K7Prof.Push(Diag.K7Prof.ZLate);
        K143Spine.LateBegin();   // kit 14.3 spine: the skeleton jobs' consumers (bound once, after the game made its helper) + the frame's mark
        int nl = PhaseSnapshot(PhLate, ref _lateBuf, ref _lateD); var lde = Shepherd.Engine.Render.HotCfg.On ? _lateD : null;
        for (int i = 0; i < nl; i++) { var m = _lateBuf[i]; if (pf && i + 1 < nl) Prefetch.Line(_lateBuf[i + 1]); if (m.Started && m.IsEnabledCalled) { if (k7) Diag.K7Prof.Push(K7Id(m, PhLate)); if (lde != null) CallD(m, For(m).LateUpdate, lde[i], "LateUpdate"); else Call(m, For(m).LateUpdate, "LateUpdate"); if (k7) Diag.K7Prof.Pop(); } }
        Array.Clear(_lateBuf, 0, nl); if (lde != null) Array.Clear(lde, 0, nl);
        K143Spine.LateEnd();     // kit 14.3 spine: the frame's counts
        Diag.K7Prof.Pop();
        if (K6Engine.Video) { Diag.K7Prof.Push(Diag.K7Prof.ZVideo); Impl.VideoIcalls.Tick(); Diag.K7Prof.Pop(); }    // kit #6 (a): Unity's PostLateUpdate.UpdateVideo, after every LateUpdate
        // deferred destroys
        if (DestroyQueue.Count > 0)
        {
            Diag.K7Prof.Push(Diag.K7Prof.ZDestroy);
            if (K8Speed.Lists) DueDestroys();   // kit #8 speed (lever 2 lists): the same objects destroyed in the same order, no LINQ / closures
            else
            {
                var due = DestroyQueue.Where(d => d.at <= Time.Now).ToList();
                DestroyQueue.RemoveAll(d => d.at <= Time.Now);
                foreach (var d in due) DestroyNow(d.n);
            }
            Diag.K7Prof.Pop();
        }
        Diag.K7Prof.Push(Diag.K7Prof.ZAsync); AsyncOps.Tick(); Diag.K7Prof.Pop();
        Diag.K7Prof.Push(Diag.K7Prof.ZRender);
        try { Render?.Invoke(); } catch (Exception e) { Log.Exception(e, "Render"); }
        Diag.K7Prof.Pop();
        Time.RenderedFrames++;
        Diag.K7Prof.Push(Diag.K7Prof.ZCoEnd); Coroutines.Resume(Coroutines.Wait.EndOfFrame); Diag.K7Prof.Pop();
        Diag.K7Prof.Push(Diag.K7Prof.ZEngEnd);
        Assets.Diet.EndFrame();   // V3 diet: release whole-file buffers nothing read lately
        Registry.EndFrame();      // fid1-fixup D2: every list in use classifies this frame's records; the bind log never outlives a frame
        K9House.EndFrame();       // kit #9 engine: one slice of the engine's 16-frame housekeeping cycle (SHEPHERD_K9_PHASE / _PURGE / _FIND / _SORT)
#if !SHEPHERD_EBOOT
        if (K142Rewired.HashOn) K142Rewired.HashFrame(Time.FrameCount);   // kit 14.2 logic: SHEPHERD_K142_REWIRED_HASH (Mac check: every action value this frame)
        if (Diag.K143SpineLog.On) Diag.K143SpineLog.EndFrame(Time.FrameCount);   // kit 14.3 spine: SHEPHERD_K143_SPINE_LOG (Mac check: the skeletons' poses this frame)
        if (K144Trace != null) K144TraceFrame(Time.FrameCount);   // kit 14.4 cdispatch: SHEPHERD_K144_CALLTRACE (Mac check: the frame's callbacks, count + order hash)
#endif
        Diag.K7Prof.Pop();
    }
    /// <summary>Kit 14.3 spine: the Update loop as above, with the batch schedule's hooks around each callback (K143Spine.BeforeUpdate / AfterUpdate / EndUpdates;
    /// SHEPHERD_K143_SPINE_SCHED) and, in Mac test runs, the par join's and the pose log's.</summary>
    static void UpdateLoopChecked(int nu, Action[] ud, bool pf, bool k7)
    {
        for (int i = 0; i < nu; i++)
        {
            var m = _updateBuf[i]; if (pf && i + 1 < nu) Prefetch.Line(_updateBuf[i + 1]);
            if (m.Started && m.IsEnabledCalled)
            {
#if !SHEPHERD_EBOOT
                Diag.K143SpineLog.See(m.Managed); Diag.TestSpine.BeforeUpdate(m.Managed);
#endif
                K143Spine.BeforeUpdate(m.Managed, i);   // (kit 14.4: + the loop's slot)
                if (k7) Diag.K7Prof.Push(K7Id(m, PhUpdate)); if (ud != null) CallD(m, For(m).Update, ud[i], "Update"); else Call(m, For(m).Update, "Update"); if (k7) Diag.K7Prof.Pop();
                K143Spine.AfterUpdate();
            }
        }
#if !SHEPHERD_EBOOT
        Diag.TestSpine.EndUpdates();
#endif
        K143Spine.EndUpdates();
    }

    /// <summary>Kit #8 speed: the deferred destroys due now -- the queue's entries with at &lt;= Time.Now taken out in queue order (the rest keep
    /// their order), then destroyed in that order: what Where(..).ToList() + RemoveAll(..) + foreach did (Time.Now does not change in between;
    /// a Destroy called from an OnDestroy here appends to the queue, as before).</summary>
    static readonly List<NObj> _due = new();
    static void DueDestroys()
    {
        double now = Time.Now; int w = 0, n = DestroyQueue.Count;
        for (int r = 0; r < n; r++) { var d = DestroyQueue[r]; if (d.at <= now) _due.Add(d.n); else DestroyQueue[w++] = d; }
        DestroyQueue.RemoveRange(w, n - w);
        try { for (int i = 0; i < _due.Count; i++) DestroyNow(_due[i]); }
        finally { _due.Clear(); }
    }

    /// <summary>One fixed step (fixedTime already advanced by the caller): FixedUpdate on every behaviour, the step's trigger
    /// callbacks, then the WaitForFixedUpdate coroutines.</summary>
    static void FixedStep()
    {
        Time.InFixedStep = true;
        bool k7 = Diag.K7Prof.Types;
        Diag.K7Prof.Push(Diag.K7Prof.ZFixedUpd);
        int nf = PhaseSnapshot(PhFixed, ref _fixedBuf, ref _fixedD); var fd = Shepherd.Engine.Render.HotCfg.On ? _fixedD : null;
        bool pf = Prefetch.On;   // kit #9 engine (SHEPHERD_K9_PREFETCH, off)
        for (int i = 0; i < nf; i++) { var m = _fixedBuf[i]; if (pf && i + 1 < nf) Prefetch.Line(_fixedBuf[i + 1]); if (m.Started && m.IsEnabledCalled) { if (k7) Diag.K7Prof.Push(K7Id(m, PhFixed)); if (fd != null) CallD(m, For(m).FixedUpdate, fd[i], "FixedUpdate"); else Call(m, For(m).FixedUpdate, "FixedUpdate"); if (k7) Diag.K7Prof.Pop(); } }
        Array.Clear(_fixedBuf, 0, nf); if (fd != null) Array.Clear(fd, 0, nf);
        Diag.K7Prof.Pop();
#if !SHEPHERD_EBOOT
        if (K142Rewired.HashOn) K142Rewired.HashFixed(Time.FrameCount);   // kit 14.2 logic: SHEPHERD_K142_REWIRED_HASH, Rewired's FixedUpdate-loop values this step (Mac check)
#endif
        Diag.K7Prof.Push(Diag.K7Prof.ZTriggers);
        if (PhysSlots) Physics.PhysWorld.FixedStep();   // physics stage 0, loop slot B (plan section 3): calls Triggers2D.Step() exactly as below (level 0); the core's step from level 1 (inside kit #7's triggers zone)
        else Triggers2D.Step();   // fidelity round 1: the physics step's trigger callbacks (no simulation yet), after the step's FixedUpdate loop
        Diag.K7Prof.Pop();
        Time.InFixedStep = false;
        Diag.K7Prof.Push(Diag.K7Prof.ZCoFixed); Coroutines.Resume(Coroutines.Wait.FixedUpdate); Diag.K7Prof.Pop();
    }

    public static void Quit() { foreach (var m in Active.ToArray()) Call(m, For(m.Managed.GetType()).OnApplicationQuit, "OnApplicationQuit"); }

    // ---------- kit #6 toggles review: Active in a stable order (kit #6 integration: default ON; SHEPHERD_K6_STABLE_ORDER=0 = kit #5's sort) ----------
    // Unity keeps its update lists per execution order and only appends to them (a behaviour enabled goes to the end of its order's list, one
    // disabled leaves it): behaviours of the same order run in the order they were enabled. Active gets the same Add / Remove, but Frame put it
    // in order with List.Sort -- introsort, not stable: ~1,800 of the menu's ~1,850 active behaviours share order 0, so their order after each
    // sort depends on everything Active held at that moment, and an unrelated object enabled or destroyed (a Settings tab's extra rows, a
    // dropdown opened and closed) can swap e.g. the UI navigator and DOTween's component and shift later tweens by a frame
    // (vita/notes/kit6-toggles.md, "Review fixes"). The stable sort keeps equal orders in Active's order = the order they were enabled in.
    // (Toggles review: off by default, as it changes kit #5's own frames and Unity's order among equal orders is inferred from its update
    // lists, not checked against a capture of the game. Kit #6 integration: on by default -- the frame-clock references are re-based once
    // anyway for the Devolver splash, and an order that depends on unrelated objects' history is an engine artifact either way; the
    // Unity editor check E1 (kit #7) is where the tie order gets verified.)
    static NMono[] _ordA; static int[] _ordK;
    static bool SortActiveStable()   // (kit 14.4 cdispatch: says whether any member moved)
    {
        int n = Active.Count;
        if (_ordA == null || _ordA.Length < n) { _ordA = new NMono[Math.Max(256, n + n / 4)]; _ordK = new int[_ordA.Length]; }
        var a = _ordA; var k = _ordK; Active.CopyTo(a);
        for (int i = 0; i < n; i++) k[i] = For(a[i]).Order;
        // insertion sort (stable; Active is sorted but for the behaviours enabled since the last sort, at its end: ~n steps), a merge sort
        // when that would be long (a big activation of mixed orders)
        long moves = 0, budget = 8L * n + 4096; bool moved = false;
        for (int i = 1; i < n; i++)
        {
            int key = k[i]; if (k[i - 1] <= key) continue;
            var x = a[i]; int j = i - 1; moved = true;
            while (j >= 0 && k[j] > key) { k[j + 1] = k[j]; a[j + 1] = a[j]; j--; }
            k[j + 1] = key; a[j + 1] = x;
            if ((moves += i - 1 - j) > budget) { MergeSortStable(a, k, n); break; }
        }
        if (moved) for (int i = 0; i < n; i++) Active[i] = a[i];
        Array.Clear(a, 0, n);
        return moved;
    }
    static void MergeSortStable(NMono[] a, int[] k, int n)
    {   // bottom-up; equal keys keep their order (the left run's first)
        var b = new NMono[n]; var kb = new int[n];
        for (int w = 1; w < n; w *= 2)
        {
            for (int lo = 0; lo < n; lo += 2 * w)
            {
                int mid = Math.Min(lo + w, n), hi = Math.Min(lo + 2 * w, n), i = lo, j = mid, o = lo;
                while (i < mid && j < hi) { if (k[j] < k[i]) { b[o] = a[j]; kb[o++] = k[j++]; } else { b[o] = a[i]; kb[o++] = k[i++]; } }
                while (i < mid) { b[o] = a[i]; kb[o++] = k[i++]; }
                while (j < hi) { b[o] = a[j]; kb[o++] = k[j++]; }
            }
            Array.Copy(b, a, n); Array.Copy(kb, k, n);
        }
    }
    /// <summary>Physics stage 0: the loop slots A / B / C are entered (SHEPHERD_PHYS >= 0, the default); <c>none</c> = kit #4's loop.</summary>
    static readonly bool PhysSlots = Physics.PhysConfig.On;
    static int FrameStepCap => Physics.PhysTime.FrameStepCap;   // physics Stage 3 (Physics/PhysTime.cs)
    static bool FrameFixedTime => Physics.PhysTime.FrameFixed;
}

public static class Coroutines
{
    public enum Wait { NextFrame, Seconds, FixedUpdate, EndOfFrame, Coroutine, Async, Done }
    public sealed class State
    {
        public NMono Owner; public readonly Stack<IEnumerator> Stack = new(); public IEnumerator Root; public string Method;
        public Wait Kind; public double ResumeAt; public State WaitingOn; public AsyncOperation Async; public Coroutine Handle;
        /// <summary>Finished or stopped. Kit #9 engine: a property (was a field) so that a state that finishes while in <see cref="All"/> is
        /// counted for the end-of-pass sweep (SHEPHERD_K9_WHEEL); the value is the same bool as before.</summary>
        public bool Done { get => _done; set { if (value && !_done && InAll) _doneInAll++; _done = value; } }
        bool _done;
        // kit #9 engine (SHEPHERD_K9_WHEEL): in All (wheel bookkeeping), its wait group (-1 none, 0..4) and the group lists it sits in (bits 0..2).
        // Declared right after _done, Seq last and an int (review round 2, the object's size): on the Vita (32-bit Mono auto layout: the other
        // fields in declaration order at their alignment) they fill the padding after _done and after YieldFrame, so a state stays 64 bytes, SGen's
        // 64 class (with a long Seq and two ints it was 80: +16 bytes per coroutine started).
        internal bool InAll; internal sbyte Group = -1; internal byte InLists;
        /// <summary>Kit #7: the profiler's id of this coroutine (owner type + method), made on its first timed step.</summary>
        public int K7Id = -1;
        /// <summary>The frame (Time.FrameCount) of the step that produced the current wait.</summary>
        public int YieldFrame;
        /// <summary>Kit #9 engine (SHEPHERD_K9_WHEEL): its place in All's order (renumbered in All's order before the counter would wrap).</summary>
        internal int Seq;
    }
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_Seconds")] static extern ref float Seconds(WaitForSeconds w);
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_Ptr")] static extern ref IntPtr CoPtr(Coroutine c);

    static readonly List<State> All = new();
    static readonly Dictionary<IntPtr, State> ByHandle = new();
    static long _nextHandle = 0x1000;

    public static Coroutine Start(NMono owner, IEnumerator e, string method = null)
    {
        if (e == null) return null;
        var s = new State { Owner = owner, Root = e, Method = method }; s.Stack.Push(e);
        var h = (Coroutine)RuntimeHelpers.GetUninitializedObject(typeof(Coroutine));
        var ptr = new IntPtr(_nextHandle++); CoPtr(h) = ptr; s.Handle = h; ByHandle[ptr] = s;
        if (Diag.K7Prof.Types) StepK7(s); else Step(s);   // Unity runs the first step synchronously (kit #7: timed as the coroutine's own key)
        if (!s.Done) { All.Add(s); if (Wheel) Joined(s); }
        else if (Wheel) ByHandle.Remove(ptr);   // kit #9: finished in its first step -- its handle answers as a finished one either way
        return h;
    }

    /// <summary>Kit #7 (SHEPHERD_K7_PROF): Step under the coroutine's own profiler key (owner type + method).</summary>
    static void StepK7(State s)
    {
        Diag.K7Prof.Push(s.K7Id >= 0 ? s.K7Id : s.K7Id = Diag.K7Prof.CoId(s.Owner?.Managed, s.Method, s.Root));
        Step(s);
        Diag.K7Prof.Pop();
    }
    static void Step(State s)
    {
        s.YieldFrame = Time.FrameCount;
        for (int guard = 0; guard < 10000; guard++)
        {
            if (s.Owner != null && s.Owner.Destroyed) { s.Done = true; return; }
            var top = s.Stack.Peek(); bool more;
            try { more = top.MoveNext(); }
            catch (Exception e)
            {
                Log.Exception(e, $"coroutine {s.Owner?.Managed?.GetType().Name}.{s.Method}"); s.Done = true; s.Kind = Wait.Done;
                if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
                if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (review fix: a step that threw)
#endif
                return;
            }
            if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
            if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (Mac test runs only)
#endif
            if (!more) { s.Stack.Pop(); if (s.Stack.Count == 0) { s.Done = true; s.Kind = Wait.Done; return; } continue; }
            var y = top.Current;
            switch (y)
            {
                case null: s.Kind = Wait.NextFrame; return;
                case WaitForSeconds w:
                    s.Kind = Wait.Seconds; s.ResumeAt = Time.Now + Seconds(w);
                    if (K12BootSeq.HoldsBootScreen && K12BootSeq.IsSplash(s.Root)) { s.ResumeAt = Time.Now; K12BootSeq.WaitSkipped(); }   // kit #12 boot: the game's splash's waits resume on the next frame (the launcher showed it)
                    return;
                case WaitForFixedUpdate: s.Kind = Wait.FixedUpdate; return;
                case WaitForEndOfFrame: s.Kind = Wait.EndOfFrame; return;
                case Coroutine c:
                    if (ByHandle.TryGetValue(CoPtr(c), out var other) && !other.Done) { s.Kind = Wait.Coroutine; s.WaitingOn = other; return; }
                    continue;
                case AsyncOperation op:
                    if (AsyncOps.IsDone(op)) continue;
                    s.Kind = Wait.Async; s.Async = op; return;
                case IEnumerator nested:
                    if (K12BootSeq.HoldsBootScreen && s.Stack.Count == 1 && K12BootSeq.IsSplash(s.Root)) { K12BootSeq.NestedSkipped(); continue; }   // kit #12 boot: the splash logo's animation wait is not waited for
                    s.Stack.Push(nested); continue;
                default: s.Kind = Wait.NextFrame; return;
            }
        }
        Log.Warn($"coroutine {s.Method} looped 10000 times without yielding; parked");
        s.Kind = Wait.NextFrame;
    }

    public static void Resume(Wait phase)
    {
        if (All.Count == 0) return;
        if (Wheel) { ResumeWheel(phase); return; }   // kit #9 engine (SHEPHERD_K9_WHEEL); below: kit #8's pass
        var arr = Pooled<State>.Copy(All, out int na);   // (menu-speed: was All.ToArray(); the same copy, pooled)
        try { for (int ia = 0; ia < na; ia++) ResumeOne(arr[ia], phase); }
        finally { Pooled<State>.Back(arr, na); }
        All.RemoveAll(s => s.Done);
    }
    static void ResumeOne(State s, Wait phase)
    {
        if (s.Done) return;
        if (Due(s, phase)) { if (Diag.K7Prof.Types) StepK7(s); else Step(s); }
    }
    /// <summary>Unity: `yield return null` (and WaitForSeconds) continue after the Update functions of a LATER frame, never in the frame
    /// that yielded -- a coroutine started from Update/Awake/Start (or a button handler) used to resume in the same frame's
    /// coroutine phase, ahead of the Start() of objects created in that frame (polish round 1: the Settings menu's DoShow fired
    /// OnShow before its tab navigator's Start had subscribed, so no tab was ever shown).</summary>
    static bool Due(State s, Wait phase) => s.Kind switch
    {
        Wait.NextFrame => phase == Wait.NextFrame && s.YieldFrame != Time.FrameCount,
        Wait.Seconds => phase == Wait.NextFrame && s.YieldFrame != Time.FrameCount && Time.Now >= s.ResumeAt,
        Wait.FixedUpdate => phase == Wait.FixedUpdate,
        Wait.EndOfFrame => phase == Wait.EndOfFrame,
        Wait.Coroutine => phase == Wait.NextFrame && (s.WaitingOn == null || s.WaitingOn.Done),
        Wait.Async => phase == Wait.NextFrame && AsyncOps.IsDone(s.Async),
        _ => false
    };

    // ---------------- kit #9 engine (SHEPHERD_K9_WHEEL): the coroutine timer wheel ----------------
    // A pass of kit #8 visits every live coroutine and steps, in All's order, those whose wait is over (Due). Which coroutines CAN be due in a
    // pass is known from their wait kind alone, and a coroutine's kind changes only when it steps: so the live coroutines are kept in groups --
    // 0 = the NextFrame pass's waits (null, a Coroutine, an AsyncOperation, a WaitForSeconds whose time has come), 1 = WaitForFixedUpdate,
    // 2 = WaitForEndOfFrame, 3 = WaitForSeconds still asleep (a heap ordered by the wake-up time; the NextFrame pass first moves those whose time
    // has come into group 0: Time.Now only changes between frames), 4 = never due (a NaN wait). Each group list is in All's order (Seq: the
    // order of All.Add; All only appends and removes), a pass copies its group's list and calls Due on each in that order -- the coroutines it
    // steps, and their order, are kit #8's (the others' Due is false in kit #8's pass too). A finished coroutine leaves All at the end of the
    // pass that saw it finish, as before (one sweep per pass that has finished ones), and leaves the handle table then (a handle that is not
    // there answers exactly like a finished one: Step's `yield return handle` and Stop(handle)). =check runs kit #8's pass (its copy of All,
    // its order) and checks that every coroutine it steps is in the wheel's group list, in order.
    static readonly bool Wheel = K9Engine.Wheel, WheelCheck = K9Engine.WheelCheck;
    static readonly List<State>[] _grp = { new(), new(), new() };
    static State[] _heap = new State[64]; static int _heapN; static int _seq; static int _doneInAll;
    static void Joined(State s)
    {
        if (_seq >= SeqWrap) Renumber();
        s.InAll = true; s.Seq = ++_seq;
        if (s.Owner != null && s.Owner.CoN < 255) s.Owner.CoN++;
        Classify(s);
    }
    /// <summary>The Seq counter's limit (int.MaxValue - 1; a test may lower it with SHEPHERD_K9_SEQ_WRAP to exercise the renumbering).</summary>
    static readonly int SeqWrap = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K9_SEQ_WRAP"), out var w) && w > 0 ? w : int.MaxValue - 1;
    /// <summary>Before Seq would wrap: the group lists drop the entries that left All (or finished: the next pass would drop them), then every state
    /// in All is renumbered 1..n in All's order -- each list is a subsequence of All, so it stays sorted and the binary insertion keeps working.</summary>
    static void Renumber()
    {
        for (int g = 0; g < _grp.Length; g++)
        {
            var l = _grp[g]; int w = 0, bit = 1 << g;
            for (int r = 0; r < l.Count; r++) { var x = l[r]; if (x.InAll && !x.Done) l[w++] = x; else x.InLists = (byte)(x.InLists & ~bit); }
            l.RemoveRange(w, l.Count - w);
        }
        int q = 0; foreach (var x in All) x.Seq = ++q;
        _seq = q; K9Engine.WheelRenumbers++;
    }
    static void Classify(State s)
    {
        if (s.Done) return;
        if (s.Kind == Wait.Seconds) { if (double.IsNaN(s.ResumeAt)) s.Group = 4; else { s.Group = 3; HeapPush(s); K9Engine.WheelSleeps++; } return; }
        int g = s.Kind == Wait.FixedUpdate ? 1 : s.Kind == Wait.EndOfFrame ? 2 : 0;
        s.Group = (sbyte)g;
        if ((s.InLists & (1 << g)) == 0) { Insert(_grp[g], s); s.InLists = (byte)(s.InLists | 1 << g); }
    }
    static void Insert(List<State> l, State s)
    {
        int lo = 0, hi = l.Count;
        if (hi == 0 || l[hi - 1].Seq < s.Seq) { l.Add(s); return; }
        while (lo < hi) { int mid = (lo + hi) >> 1; if (l[mid].Seq < s.Seq) lo = mid + 1; else hi = mid; }
        l.Insert(lo, s);
    }
    static void ResumeWheel(Wait phase)
    {
        int g = phase == Wait.NextFrame ? 0 : phase == Wait.FixedUpdate ? 1 : phase == Wait.EndOfFrame ? 2 : -1;
        if (g < 0) { Sweep(); return; }
        if (g == 0)
        {
            double now = Time.Now;
            while (_heapN > 0 && now >= _heap[0].ResumeAt)
            {
                var s = HeapPop(); K9Engine.WheelWakes++;
                if (s.Done || s.Group != 3) continue;
                s.Group = 0; if ((s.InLists & 1) == 0) { Insert(_grp[0], s); s.InLists = (byte)(s.InLists | 1); }
            }
        }
        var l = _grp[g]; int w = 0, bit = 1 << g;
        for (int r = 0; r < l.Count; r++) { var s = l[r]; if (s.Group == g && !s.Done) l[w++] = s; else s.InLists = (byte)(s.InLists & ~bit); }
        l.RemoveRange(w, l.Count - w);
        if (WheelCheck) CheckPass(phase, l);
        else if (w > 0)
        {
            var arr = Pooled<State>.Copy(l, out int n);
            try
            {
                bool pf = Prefetch.On;   // (SHEPHERD_K9_PREFETCH, off: the next coroutine's state prefetched)
                for (int i = 0; i < n; i++)
                {
                    var s = arr[i]; if (pf && i + 1 < n) Prefetch.Line(arr[i + 1]);
                    if (s.Done || !Due(s, phase)) continue;
                    if (Diag.K7Prof.Types) StepK7(s); else Step(s);
                    Classify(s);
                }
            }
            finally { Pooled<State>.Back(arr, n); }
        }
        Sweep();
    }
    /// <summary>=check: kit #8's pass, each step classified for the wheel; a stepped coroutine missing from the wheel's list (or out of its
    /// order) is a difference.</summary>
    static void CheckPass(Wait phase, List<State> candList)
    {
        var arr = Pooled<State>.Copy(All, out int na); int ci = 0;
        var cand = Pooled<State>.Copy(candList, out int nc);   // (review fix: a copy -- a black-frame collection inside a step may prune the group list)
        try
        {
            for (int ia = 0; ia < na; ia++)
            {
                var s = arr[ia];
                if (s.Done || !Due(s, phase)) continue;
                while (ci < nc && !ReferenceEquals(cand[ci], s)) ci++;
                if (ci == nc) K9Engine.DiffCoroutine(s.Owner?.Managed, s.Method); else ci++;
                if (Diag.K7Prof.Types) StepK7(s); else Step(s);
                Classify(s);
            }
        }
        finally { Pooled<State>.Back(cand, nc); Pooled<State>.Back(arr, na); }
    }
    /// <summary>The end of a pass: the finished coroutines leave All (kit #8 removes them at the end of every pass: when none finished that is a
    /// no-op) and the handle table.</summary>
    static void Sweep()
    {
        if (_doneInAll == 0) return;
        _doneInAll = 0;
        All.RemoveAll(s =>
        {
            if (!s.Done) return false;
            s.InAll = false; ByHandle.Remove(CoPtr(s.Handle));
            if (s.Owner != null && s.Owner.CoN is > 0 and < 255) s.Owner.CoN--;
            return true;
        });
    }
    static void HeapPush(State s)
    {
        if (_heapN == _heap.Length) Array.Resize(ref _heap, _heapN * 2);
        int i = _heapN++;
        while (i > 0) { int p = (i - 1) >> 1; if (_heap[p].ResumeAt <= s.ResumeAt) break; _heap[i] = _heap[p]; i = p; }
        _heap[i] = s;
    }
    static State HeapPop()
    {
        var top = _heap[0]; var last = _heap[--_heapN]; _heap[_heapN] = null;
        if (_heapN > 0)
        {
            int i = 0;
            while (true)
            {
                int c = 2 * i + 1; if (c >= _heapN) break;
                if (c + 1 < _heapN && _heap[c + 1].ResumeAt < _heap[c].ResumeAt) c++;
                if (last.ResumeAt <= _heap[c].ResumeAt) break;
                _heap[i] = _heap[c]; i = c;
            }
            _heap[i] = last;
        }
        return top;
    }
    /// <summary>Kit #9 engine, review fix (SHEPHERD_K9_WHEEL_COMPACT; Runtime/K9House.cs slot 12 and right before the black-frame collection): the
    /// sleepers' heap drops the coroutines that were stopped while asleep (popping skips them anyway: `s.Done` -> continue) and is rebuilt over
    /// the rest. Nothing else changes: a wake-up pops every sleeper whose time has come and puts each into group 0 by Seq (All's order), so the
    /// heap's internal layout never decides an order. Returns the entries dropped.</summary>
    internal static int CompactHeap()
    {
        int w = 0;
        for (int r = 0; r < _heapN; r++) { var s = _heap[r]; if (!s.Done) _heap[w++] = s; }
        int dropped = _heapN - w; if (dropped == 0) return 0;
        Array.Clear(_heap, w, _heapN - w); _heapN = w;
        for (int i = (w >> 1) - 1; i >= 0; i--)
        {
            var x = _heap[i]; int j = i;
            while (true)
            {
                int c = 2 * j + 1; if (c >= w) break;
                if (c + 1 < w && _heap[c + 1].ResumeAt < _heap[c].ResumeAt) c++;
                if (x.ResumeAt <= _heap[c].ResumeAt) break;
                _heap[j] = _heap[c]; j = c;
            }
            _heap[j] = x;
        }
        if (_heap.Length > 64 && w < _heap.Length / 4) Array.Resize(ref _heap, Math.Max(64, w * 2));   // a burst's doubled array is given back
        return dropped;
    }

    /// <summary>Kit #9 engine, review fix (SHEPHERD_K9_WHEEL_COMPACT; Runtime/K9House.cs BeforeCollect, right before the black-frame collection,
    /// after CompactHeap): the group lists drop the coroutines that left All or finished (Renumber's rule) -- a list is otherwise pruned only by
    /// its own pass (none at all while All is empty), so a swept coroutine, its owner and its enumerators stayed reachable through the
    /// collection although kit #8's All no longer held them. A list is a subsequence of All either way; every pass iterates a copy (the check's
    /// candidate list too), so this may run inside a step. Returns the entries dropped.</summary>
    internal static int ReleaseDead()
    {
        int dropped = 0;
        for (int g = 0; g < _grp.Length; g++)
        {
            var l = _grp[g]; int w = 0, bit = 1 << g;
            for (int r = 0; r < l.Count; r++) { var x = l[r]; if (x.InAll && !x.Done) l[w++] = x; else x.InLists = (byte)(x.InLists & ~bit); }
            dropped += l.Count - w; l.RemoveRange(w, l.Count - w);
        }
        return dropped;
    }

    /// <summary>Kit #9 engine (SHEPHERD_K9_WHEEL): a behaviour no live coroutine belongs to (its count of them is 0) is not searched for.
    /// =check (review fix): the search runs anyway; a live coroutine of the behaviour found there is a difference, and kit #8's stop is applied.</summary>
    public static void StopAll(NMono m) { if (Wheel && m.CoN == 0) { if (WheelCheck) CheckSkipped(m, K9Engine.SkipStopAll, null, null); return; } foreach (var s in All) if (s.Owner == m) s.Done = true; }
    public static void Stop(NMono m, IEnumerator e) { if (Wheel && m.CoN == 0) { if (WheelCheck) CheckSkipped(m, K9Engine.SkipStopRoutine, e, null); return; } foreach (var s in All) if (s.Owner == m && s.Root == e) s.Done = true; }
    public static void Stop(NMono m, string method) { if (Wheel && m.CoN == 0) { if (WheelCheck) CheckSkipped(m, K9Engine.SkipStopMethod, null, method); return; } foreach (var s in All) if (s.Owner == m && s.Method == method) s.Done = true; }
    /// <summary>=check: kit #8's loop for a skipped Stop* (what = which: all / by enumerator / by method name); a match that was still live (kit #8
    /// would stop it; the skip did not) is counted and stopped.</summary>
    static void CheckSkipped(NMono m, int what, IEnumerator e, string method)
    {
        foreach (var s in All)
            if (s.Owner == m && (what == K9Engine.SkipStopAll || what == K9Engine.SkipStopRoutine && s.Root == e || what == K9Engine.SkipStopMethod && s.Method == method))
            { if (!s.Done) K9Engine.DiffCount(m.Managed, s.Method, what); s.Done = true; }
    }
    public static void Stop(Coroutine c) { if (c != null && ByHandle.TryGetValue(CoPtr(c), out var s)) s.Done = true; }
    public static int Count => All.Count;
}

public static class Invokes
{
    // (kit #9 engine: Due declared before Seq -- on the Vita it sits in the padding after Cancelled: 40 bytes, not 48)
    sealed class Item { public NMono Owner; public string Method; public double At; public float Repeat; public bool Cancelled; internal bool Due; internal long Seq; }
    static readonly List<Item> Items = new();
    public static void Add(NMono m, string method, float time, float repeat)
    {
        var it = new Item { Owner = m, Method = method, At = Time.Now + time, Repeat = repeat };
        Items.Add(it);
        if (Wheel) { it.Seq = ++_seq; if (m.InvN < 255) m.InvN++; Place(it); }
    }
    public static void Cancel(NMono m, string method)
    {
        if (Wheel) { if (m.InvN == 0) { if (WheelCheck) CheckSkippedCancel(m, method); return; } _dirty = true; }   // kit #9 engine: a behaviour with no live timer is not searched for
        foreach (var i in Items) if (i.Owner == m && (method == null || i.Method == method)) i.Cancelled = true;
    }
    public static void CancelAll(NMono m) => Cancel(m, null);
    public static bool IsInvoking(NMono m, string method)
    {
        if (Wheel && m.InvN == 0) return WheelCheck && CheckSkippedIsInvoking(m, method);   // kit #9 engine: no live timer -> false without a search
        return Items.Any(i => !i.Cancelled && i.Owner == m && (method == null || i.Method == method));
    }
    /// <summary>=check (review fix): kit #8's CancelInvoke loop although the behaviour's timer count was 0; a timer it cancels that was still live is
    /// a difference (cancelled, as kit #8 does).</summary>
    static void CheckSkippedCancel(NMono m, string method)
    {
        foreach (var i in Items)
            if (i.Owner == m && (method == null || i.Method == method))
            { if (!i.Cancelled) { K9Engine.DiffCount(m.Managed, i.Method, K9Engine.SkipCancelInvoke); _dirty = true; } i.Cancelled = true; }
    }
    /// <summary>=check (review fix): kit #8's IsInvoking answer although the behaviour's timer count was 0; true is a difference (and is returned).</summary>
    static bool CheckSkippedIsInvoking(NMono m, string method)
    {
        bool r = Items.Any(i => !i.Cancelled && i.Owner == m && (method == null || i.Method == method));
        if (r) K9Engine.DiffCount(m.Managed, method, K9Engine.SkipIsInvoking);
        return r;
    }
    static Item[] _tickBuf = Array.Empty<Item>();
    public static void Tick()
    {
        if (Wheel) { TickWheel(); return; }   // kit #9 engine (SHEPHERD_K9_WHEEL); below: kit #8's tick
        int n = Items.Count; if (_tickBuf.Length < n) _tickBuf = new Item[Math.Max(16, n * 2)];
        Items.CopyTo(_tickBuf); var snap = _tickBuf;   // (was Items.ToArray(); cleared below)
        for (int k = 0; k < n; k++)
        {
            var i = snap[k];
            if (i.Cancelled || i.Owner.Destroyed) { i.Cancelled = true; continue; }
            if (Time.Now < i.At || !i.Owner.Go.ActiveInHierarchy) continue;
            Fire(i);
        }
        Array.Clear(snap, 0, n);
        Items.RemoveAll(i => i.Cancelled);
    }
    static void Fire(Item i)
    {
        var mi = FindMethod(i.Owner.Managed.GetType(), i.Method);
        try { mi?.Invoke(i.Owner.Managed, null); } catch (Exception e) { Log.Exception(e, $"Invoke {i.Method}"); }
        if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
        if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (review fix: Invoke / InvokeRepeating targets)
#endif
        if (i.Repeat > 0) i.At += i.Repeat; else i.Cancelled = true;
    }
    public static MethodInfo FindMethod(Type t, string name)
    {
        if (K9Memo.On) return K9Memo.InvokeTarget(t, name);   // kit #9 engine (SHEPHERD_K9_MEMO): this walk, memoized per (type, name)
        for (var c = t; c != null; c = c.BaseType)
        {
            var m = c.GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
            if (m != null) return m;
        }
        return null;
    }

    // ---------------- kit #9 engine (SHEPHERD_K9_WHEEL): Invoke / InvokeRepeating into the timer wheel ----------------
    // Kit #8's tick visits every timer and fires, in Items' order, those that are due (!(Time.Now < At)) and whose behaviour is active in the
    // hierarchy. A timer that is not due stays not due until Time.Now passes it (Time.Now changes between frames only; At changes only when the
    // timer fires): so the timers sleep in a heap by At, and the tick first moves the due ones into the due list (kept in Items' order: Seq),
    // then copies the due list and fires from it with kit #8's tests, in that order -- kit #8's fires in kit #8's order. A due timer whose
    // behaviour is inactive stays in the due list (kit #8 re-tests it every tick); a NaN At is always due (kit #8's test); a repeating timer
    // goes back to sleep once its next At is in the future. Timers added while the tick fires are not fired in it (kit #8's copy). Cancelled
    // timers leave Items at the end of a tick that cancelled any (kit #8: every tick). =check runs kit #8's tick and checks each fire was in the
    // wheel's due list, in order.
    static readonly bool Wheel = K9Engine.Wheel, WheelCheck = K9Engine.WheelCheck;
    static readonly List<Item> _due = new();
    static Item[] _heap = new Item[16]; static int _heapN; static long _seq; static bool _dirty;
    static void Place(Item i)
    {
        if (!(Time.Now < i.At) || double.IsNaN(i.At)) { if (!i.Due) { i.Due = true; InsertDue(i); } return; }
        i.Due = false; HeapPush(i); K9Engine.WheelSleeps++;
    }
    static void InsertDue(Item it)
    {
        int lo = 0, hi = _due.Count;
        if (hi == 0 || _due[hi - 1].Seq < it.Seq) { _due.Add(it); return; }
        while (lo < hi) { int mid = (lo + hi) >> 1; if (_due[mid].Seq < it.Seq) lo = mid + 1; else hi = mid; }
        _due.Insert(lo, it);
    }
    static void TickWheel()
    {
        double now = Time.Now;
        while (_heapN > 0 && !(now < _heap[0].At)) { var it = HeapPop(); K9Engine.WheelWakes++; if (it.Cancelled) continue; if (!it.Due) { it.Due = true; InsertDue(it); } }
        int n = _due.Count;
        if (WheelCheck) CheckTick(n);
        else if (n > 0)
        {
            if (_tickBuf.Length < n) _tickBuf = new Item[Math.Max(16, n * 2)];
            _due.CopyTo(_tickBuf); var snap = _tickBuf;
            for (int k = 0; k < n; k++)
            {
                var i = snap[k];
                if (i.Cancelled || i.Owner.Destroyed) { i.Cancelled = true; _dirty = true; continue; }
                if (Time.Now < i.At || !i.Owner.Go.ActiveInHierarchy) continue;
                Fire(i); if (i.Cancelled) _dirty = true;
            }
            Array.Clear(snap, 0, n);
        }
        // the due list: cancelled timers out, repeating ones whose next time is in the future back to sleep
        int w = 0;
        for (int r = 0; r < _due.Count; r++)
        {
            var i = _due[r];
            if (i.Cancelled) { i.Due = false; continue; }
            if (Time.Now < i.At && !double.IsNaN(i.At)) { i.Due = false; HeapPush(i); continue; }
            _due[w++] = i;
        }
        _due.RemoveRange(w, _due.Count - w);
        if (_dirty)
        {
            _dirty = false;
            Items.RemoveAll(i => { if (!i.Cancelled) return false; if (i.Owner != null && i.Owner.InvN is > 0 and < 255) i.Owner.InvN--; return true; });
        }
    }
    /// <summary>=check: kit #8's tick over Items (its copy, its order, its tests); a fire missing from the wheel's due list (or out of its order) is
    /// a difference.</summary>
    static void CheckTick(int nd)
    {
        int n = Items.Count; var snap = new Item[n]; Items.CopyTo(snap); int di = 0;
        var due = _due.GetRange(0, nd);   // (review fix: a copy -- a black-frame collection inside a fire may release the due list's cancelled timers)
        for (int k = 0; k < n; k++)
        {
            var i = snap[k];
            if (i.Cancelled || i.Owner.Destroyed) { i.Cancelled = true; _dirty = true; continue; }
            if (Time.Now < i.At || !i.Owner.Go.ActiveInHierarchy) continue;
            while (di < nd && !ReferenceEquals(due[di], i)) di++;
            if (di == nd) K9Engine.DiffInvoke(i.Owner?.Managed, i.Method); else di++;
            Fire(i); if (i.Cancelled) _dirty = true;
        }
        _dirty = true;
    }
    static void HeapPush(Item s)
    {
        if (_heapN == _heap.Length) Array.Resize(ref _heap, _heapN * 2);
        int i = _heapN++;
        while (i > 0) { int p = (i - 1) >> 1; if (_heap[p].At <= s.At) break; _heap[i] = _heap[p]; i = p; }
        _heap[i] = s;
    }
    static Item HeapPop()
    {
        var top = _heap[0]; var last = _heap[--_heapN]; _heap[_heapN] = null;
        if (_heapN > 0)
        {
            int i = 0;
            while (true)
            {
                int c = 2 * i + 1; if (c >= _heapN) break;
                if (c + 1 < _heapN && _heap[c + 1].At < _heap[c].At) c++;
                if (last.At <= _heap[c].At) break;
                _heap[i] = _heap[c]; i = c;
            }
            _heap[i] = last;
        }
        return top;
    }
    /// <summary>Kit #9 engine, review fix (SHEPHERD_K9_WHEEL_COMPACT; Runtime/K9House.cs slot 12 and right before the black-frame collection): the
    /// timers' heap drops the cancelled ones (they left Items at the end of the tick that cancelled them; popping skips them) and is rebuilt over
    /// the rest. A sleeping timer whose behaviour was destroyed is cancelled here, as kit #8's next tick cancels it (`i.Owner.Destroyed` ->
    /// Cancelled), and leaves Items at the end of the next tick (_dirty), as in kit #8; its Cancelled flag is not observable in between (a
    /// destroyed behaviour's managed object has no record: the CancelInvoke / IsInvoking icalls do not reach Invokes). A wake-up pops every timer
    /// whose time has come and puts each into the due list by Seq (Items' order), so the heap's internal layout never decides an order. Returns
    /// the entries dropped.</summary>
    internal static int CompactHeap()
    {
        int w = 0;
        for (int r = 0; r < _heapN; r++)
        {
            var it = _heap[r];
            if (!it.Cancelled && it.Owner.Destroyed) { it.Cancelled = true; _dirty = true; }
            if (!it.Cancelled) _heap[w++] = it;
        }
        int dropped = _heapN - w; if (dropped == 0) return 0;
        Array.Clear(_heap, w, _heapN - w); _heapN = w;
        for (int i = (w >> 1) - 1; i >= 0; i--)
        {
            var x = _heap[i]; int j = i;
            while (true)
            {
                int c = 2 * j + 1; if (c >= w) break;
                if (c + 1 < w && _heap[c + 1].At < _heap[c].At) c++;
                if (x.At <= _heap[c].At) break;
                _heap[j] = _heap[c]; j = c;
            }
            _heap[j] = x;
        }
        if (_heap.Length > 16 && w < _heap.Length / 4) Array.Resize(ref _heap, Math.Max(16, w * 2));   // a burst's doubled array is given back
        return dropped;
    }
    /// <summary>Kit #9 engine, review fix (SHEPHERD_K9_WHEEL_COMPACT; Runtime/K9House.cs BeforeCollect, right before the black-frame collection,
    /// after CompactHeap): the cancelled timers leave Items and the due list now -- the next tick would drop them (kit #8's tick: Items.RemoveAll
    /// at its end), but it runs after the collection, so a destroyed behaviour's sleeping timer (cancelled by CompactHeap) kept the behaviour
    /// and everything it references alive through it. Removing cancelled timers never changes the order of the others, and a cancelled timer
    /// never fires (kit #8's test); the tick's own RemoveAll then finds them gone (each owner's count is decremented once, here). The fire loops
    /// iterate copies (the check's due list too), so this may run inside a fire. Returns the timers released.</summary>
    internal static int ReleaseDead()
    {
        int w = 0;
        for (int r = 0; r < _due.Count; r++) { var i = _due[r]; if (i.Cancelled) { i.Due = false; continue; } _due[w++] = i; }
        _due.RemoveRange(w, _due.Count - w);
        if (!_dirty) return 0;
        _dirty = false;
        return Items.RemoveAll(i => { if (!i.Cancelled) return false; if (i.Owner != null && i.Owner.InvN is > 0 and < 255) i.Owner.InvN--; return true; });
    }
}

/// <summary>Our AsyncOperation bookkeeping (scene/bundle/asset loads complete via callbacks we control).</summary>
public static class AsyncOps
{
    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_Ptr")] public static extern ref IntPtr OpPtr(AsyncOperation c);
    public sealed class Op { public AsyncOperation Managed; public bool Done; public float Progress; public bool AllowActivation = true; public int Priority; public Func<bool> Poll; public Action OnComplete; public object Result; }
    static readonly Dictionary<IntPtr, Op> ByPtr = new();
    static long _next = 0x10000;
#if !SHEPHERD_NO_K13WALKC
    // Kit #13 walkc (Runtime/K13Unload.cs, SHEPHERD_K13_ASYNC): kit #12 never let an operation go -- ByPtr kept every Op (its result: the loaded
    // assets of every bundle request; its closures) and through Op.Managed the managed AsyncOperation itself, so the managed object's finalizer
    // (Unity's ~AsyncOperation -> InternalDestroy) never ran. With the row: the frame's integration walks the pending operations in creation
    // order (= ByPtr's order in kit #12, which never removed one: the same callbacks in the same order); a finished operation lets go of its
    // managed object once its completion event has fired (nothing reads it after that); when the game drops it, its finalizer queues its
    // pointer and the next integration forgets the Op -- Unity's lifetime. No string literal here (Assets/Diet.cs).
    static readonly bool K13Async = K13Unload.Async;
    static readonly List<Op> _pending = new();
    static readonly System.Collections.Concurrent.ConcurrentQueue<IntPtr> _dead = new();
    public static int K13Forgotten;
    /// <summary>AsyncOperation.InternalDestroy (the managed object's finalizer, on the finalizer thread): forgotten at the next integration.</summary>
    public static void Destroyed(IntPtr p) { if (K13Async && p != IntPtr.Zero) _dead.Enqueue(p); }
#endif
    public static Op Of(AsyncOperation a) => a != null && ByPtr.TryGetValue(OpPtr(a), out var o) ? o : null;
    public static bool IsDone(AsyncOperation a) => Of(a)?.Done ?? true;
    public static T Create<T>(Func<bool> poll = null, Action onComplete = null, object result = null) where T : AsyncOperation
    {
        var a = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
        var p = new IntPtr(_next++); OpPtr(a) = p;
#if !SHEPHERD_NO_K13WALKC
        var op = new Op { Managed = a, Poll = poll, OnComplete = onComplete, Result = result };
        ByPtr[p] = op;
        if (K13Async) _pending.Add(op);
#else
        ByPtr[p] = new Op { Managed = a, Poll = poll, OnComplete = onComplete, Result = result };
#endif
        return a;
    }
    /// <summary>Unity: reading an asset-bundle request's result before it is done (AssetBundleRequest.asset / allAssets,
    /// AssetBundleCreateRequest.assetBundle) stalls until the load is integrated, completes the request there and then, and fires its
    /// completed event before the getter returns. Addressables' WaitForCompletion relies on exactly this (BundledAssetProvider polls
    /// m_RequestOperation.asset; AssetBundleResource reads .assetBundle) -- with completion only at the end-of-frame Tick, every
    /// synchronous Addressables load failed (vita/notes/gameplay-survey.md item 1, experiment E1). Ops whose work is not ready
    /// (Poll false) or whose activation is held stay pending, as before.</summary>
    public static void CompleteNow(AsyncOperation a)
    {
        var o = Of(a);
        if (o == null || o.Done || !o.AllowActivation || (o.Poll != null && !o.Poll())) return;
        o.Done = true; o.Progress = 1f;
        try { o.OnComplete?.Invoke(); } catch (Exception e) { Log.Exception(e, "async onComplete"); }
        try { InvokeCompletionEvent(o.Managed); } catch (Exception e) { Log.Exception(e, "AsyncOperation.completed"); }
        if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
        if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (review fix: AsyncOperation.completed handlers)
#endif
#if !SHEPHERD_NO_K13WALKC
        if (K13Async) o.Managed = null;   // (kit #13 walkc: its completion event has fired; the managed object may go)
#endif
    }
    static Op[] _tickBuf = Array.Empty<Op>();
    /// <summary>The frame's integration of finished loads. Kit #10 (boot track, Runtime/K10Load.cs): under the play clock, while Unity's
    /// background-loading slice lasts, operations that became ready during a pass are taken in further passes of the same frame;
    /// SHEPHERD_K10_LOADPRIO=0 (and every frame-clock run unless a test forces it) = kit #9's single pass.</summary>
    public static void Tick()
    {
        if (!K10Load.Active) { TickPass(); return; }
        K10Load.Begin();
        int passes = 1, done = TickPass(), extra = 0;
        while (K10Load.More(passes, done)) { done = TickPass(); extra += done; passes++; }
        K10Load.End(passes, extra);
    }
    static int TickPass()
    {
#if !SHEPHERD_NO_K13WALKC
        if (K13Async) return TickPassK13();
#endif
        int n = ByPtr.Count, done = 0; if (_tickBuf.Length < n) _tickBuf = new Op[Math.Max(16, n * 2)];
        ByPtr.Values.CopyTo(_tickBuf, 0); var snap = _tickBuf;   // (was ByPtr.Values.ToArray(): the same elements, the same order)
        for (int k = 0; k < n; k++)
        {
            var o = snap[k];
            if (o.Done) continue;
            if (!o.AllowActivation) { o.Progress = Math.Max(o.Progress, 0.9f); continue; }
            if (o.Poll == null || o.Poll())
            {
                o.Done = true; o.Progress = 1f; done++;
                try { o.OnComplete?.Invoke(); } catch (Exception e) { Log.Exception(e, "async onComplete"); }
                try { InvokeCompletionEvent(o.Managed); } catch (Exception e) { Log.Exception(e, "AsyncOperation.completed"); }
                if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
                if (Diag.TestSpine.On) Diag.TestSpine.After();   // kit #7 tests: SHEPHERD_TEST_SPINE (review fix: AsyncOperation.completed handlers)
#endif
            }
        }
        Array.Clear(snap, 0, n);
        return done;
    }
#if !SHEPHERD_NO_K13WALKC
    /// <summary>Kit #13 walkc: <see cref="TickPass"/> over the pending operations (creation order; the operations created during the pass wait
    /// for the next pass, as with kit #12's snapshot), then the finished ones leave the pending list, and the operations whose managed object
    /// was finalized are forgotten.</summary>
    static int TickPassK13()
    {
        while (_dead.TryDequeue(out var dp)) if (ByPtr.TryGetValue(dp, out var dop) && dop.Done) { ByPtr.Remove(dp); K13Forgotten++; }
        int n = _pending.Count, done = 0; if (_tickBuf.Length < n) _tickBuf = new Op[Math.Max(16, n * 2)];
        _pending.CopyTo(0, _tickBuf, 0, n); var snap = _tickBuf;
        for (int k = 0; k < n; k++)
        {
            var o = snap[k];
            if (o.Done) continue;
            if (!o.AllowActivation) { o.Progress = Math.Max(o.Progress, 0.9f); continue; }
            if (o.Poll == null || o.Poll())
            {
                o.Done = true; o.Progress = 1f; done++;
                try { o.OnComplete?.Invoke(); } catch (Exception e) { Log.Exception(e, "async onComplete"); }
                try { InvokeCompletionEvent(o.Managed); } catch (Exception e) { Log.Exception(e, "AsyncOperation.completed"); }
                if (K143Spine.Batch) K143Spine.After();   // kit 14.3 spine: the batch schedule's join (the device's; the same places as the Mac's)
#if !SHEPHERD_EBOOT
                if (Diag.TestSpine.On) Diag.TestSpine.After();
#endif
                o.Managed = null;
            }
        }
        Array.Clear(snap, 0, n);
        int w = 0;
        for (int r = 0; r < _pending.Count; r++) { var o = _pending[r]; if (!o.Done) _pending[w++] = o; }
        if (w < _pending.Count) _pending.RemoveRange(w, _pending.Count - w);
        return done;
    }
#endif
    static void InvokeCompletionEvent(AsyncOperation a)
    {
        var m = typeof(AsyncOperation).GetMethod("InvokeCompletionEvent", BindingFlags.Instance | BindingFlags.NonPublic);
        m?.Invoke(a, null);
    }
}

public static class Scenes
{
    public sealed class Info { public int Handle; public string Name, Path; public int BuildIndex = -1; public readonly List<NGameObject> Roots = new(); public bool Loaded = true; }
    public static readonly Dictionary<int, Info> All = new() { [1] = new Info { Handle = 1, Name = "Shepherd", Path = "Shepherd" } };
    public static int ActiveHandle = 1, DontDestroyHandle = -1;
    static int _next = 2;
    public static Info Active => All[ActiveHandle];
    public static Info Create(string name, string path) { var s = new Info { Handle = _next++, Name = name, Path = path }; All[s.Handle] = s; return s; }
    public static void AddRoot(NGameObject go, int scene = 0)
    {
        if (scene == 0) scene = ActiveHandle;
        go.Scene = scene; if (All.TryGetValue(scene, out var s) && !s.Roots.Contains(go)) s.Roots.Add(go);
    }
    public static void RemoveRoot(NGameObject go) { if (All.TryGetValue(go.Scene, out var s)) s.Roots.Remove(go); }
    public static void DontDestroyOnLoad(NGameObject go)
    {
        if (DontDestroyHandle < 0) { var s = Create("DontDestroyOnLoad", "DontDestroyOnLoad"); DontDestroyHandle = s.Handle; }
        var root = go.Transform.Root.Go; RemoveRoot(root); AddRoot(root, DontDestroyHandle); SetSceneRecursive(root, DontDestroyHandle);
    }
    public static void SetSceneRecursive(NGameObject go, int scene) { go.Scene = scene; foreach (var c in go.Transform.Children) SetSceneRecursive(c.Go, scene); }
    public static IEnumerable<NGameObject> AllGameObjects()
    {
        foreach (var s in All.Values.ToArray()) foreach (var r in s.Roots.ToArray()) foreach (var g in Walk(r)) yield return g;
    }
    public static IEnumerable<NGameObject> Walk(NGameObject go)
    {
        yield return go;
        foreach (var c in go.Transform.Children.ToArray()) foreach (var g in Walk(c.Go)) yield return g;
    }
}
