using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.3 spine (vita/notes/kit14-3-spine.md): <b>a game's skeleton jobs on the spare cores, their events in the original order.</b>
/// <para>A Unity game may already update its animated skeletons off the main thread: its skeleton component's Update hands one job per
/// skeleton (pose: the skeleton's and the animation state's Update / Apply with the state's events QUEUED, the world transforms, the mesh) to a
/// background dispatch helper -- a static ConcurrentQueue of a void() delegate that ONE thread drains -- and its LateUpdate waits for that
/// skeleton's job and then delivers the queued events on the main thread (the original order: each skeleton's LateUpdate slot) and fills the
/// mesh. That one thread is created by the game with the kernel's default affinity (any user core: it can share the main thread's core or the
/// render thread's), and when it falls behind, the main thread waits in the LateUpdates.</para>
/// <para>This row keeps every piece of that design and changes only WHO drains the queue: after the game created its helper (its own log
/// line), N engine threads are started and held at a gate, then the helper's thread is let go the way its own loop allows (its run flag
/// cleared, one no-op job queued so it wakes, drains what is queued and leaves; the main thread waits for that, once), then the gate opens and
/// the N threads, pinned to the spare cores, drain the same queue with the same loop (the runtime's Thread.Yield back-off while it is empty; a
/// job's exception handed to the helper's main-thread queue as the helper's loop does). Anything that fails before the helper's thread is let
/// go leaves it untouched (kit 14.2 exactly). Jobs of different skeletons run at the same time. Exact because such a job writes only its own
/// skeleton's objects (a call-graph audit of the job, the note's section 2) -- except two things, and a job that may do either runs ALONE, in
/// queue order (every job taken before it has finished, none after it starts until it is done: the one-thread schedule exactly): (1) a skin
/// read on first use (a skin the owner-local --spine-lazyskin rewrite left unread: shared data written under one lock, attachment ids taken in
/// order); (2) a mesh callback another component registered on the renderer (it may touch engine objects). A job of a kind this code does not
/// know (not a skeleton renderer's) runs alone too.</para>
/// <para><b>The schedule (SHEPHERD_K143_SPINE_SCHED).</b> The game's design lets main-thread code run while a skeleton's job is still queued or
/// running (its LateUpdate waits, nothing before it does): game code that touches that skeleton (sets an animation, reads a bone) lands before or
/// after the job by timing -- one thread or N, a different picture and event frame from the single-thread order (the Mac's free-schedule run
/// differs from it within the intro, the note's section 4). <c>batch</c> (the default) makes the order exact: only an Update callback that is
/// CHECKED, before it is called, to touch nothing but the skeleton it hands may leave earlier jobs running -- a callback of a skeleton-updater
/// type (<c>SHEPHERD_K143_SPINE_UPDATERS</c>: spine-unity's skeleton component and the game's LOD manager, of a shape this code knows) whose
/// skeleton is set up (its LOD and threading initialised: a skeleton's first frames add a component and make a frame on the main thread with its
/// events -- game code), not already handed in this run, and, for a manager, whose skeleton component is already disabled (disabling it runs
/// its OnDisable) -- and every other callback (any other type, an updater that is not provably so, the Update loop's end, the end of a
/// callback outside a run that handed a job) is preceded by a join: the main thread takes queued jobs and runs them itself until none is
/// queued or held. A job with a mesh callback (or of an unknown kind) is held by the thread that takes it until the main thread joins (it
/// may touch engine objects: it never runs beside game code); an engine callback entered inside a run (none is expected: the check rules them
/// out) joins first and is counted. So no game code runs while a job is unfinished: the single-thread order
/// (the Mac's join), the same poses and the same event frames. <c>free</c>: the game's own schedule on the N threads (the game's race kept).</para>
/// <para><c>SHEPHERD_K143_SPINE=0</c>: kit 14.2 exactly (nothing touched; the game's own thread drains its queue). <c>SHEPHERD_K143_SPINE_WORKERS=1..3</c>
/// (default 2): the first on the latency-tolerant worker core (CPU3 when the C3 probe passed, else USER_2; <c>SHEPHERD_K143_SPINE_CPU3=0</c>:
/// USER_2), the second on USER_2, the third on USER_1 -- only where the host pins (SHEPHERD_VITA_PIN, the MT apps); 1 = the one-thread schedule,
/// pinned and measured. Which helper (default the game's): <c>SHEPHERD_K143_SPINE_QUEUE=&lt;assembly&gt;/&lt;type&gt;</c>, its creation line
/// <c>SHEPHERD_K143_SPINE_LINE</c>.</para>
/// <para><b>Kit 14.4</b> (vita/notes/kit14-4-spine.md; <c>SHEPHERD_K144_SPINE=0</c> = kit 14.3 exactly). The device's 14.3 logs: the batch
/// schedule's joins cost the main thread more than the LateUpdate waits they removed, in every scene measured (a join waits for all of a run's
/// jobs at once, right after the run; the game's own schedule lets them overlap the rest of the Update loop). So (1) the schedule is per scene
/// (<c>SHEPHERD_K144_SPINE_SCENES</c>, default <c>*=free</c>: the game's own schedule on the engine's threads, no join and no hook; batch where a
/// scene is set to it), changed when the active scene changes -- before the new scene's objects wake -- with every job joined first; (2) under batch the helpers PARK instead of
/// polling and the main thread wakes them at a run's first checked Update, so the run's jobs start on the helpers while the main thread is
/// still handing them, and the main thread takes a queued job only when no helper can; (3) the updater check finds a manager by the Update
/// loop's slot and marks a skeleton handed with a stamp, and a callback of another type outside a run costs no queue read.</para>
/// <para>Measured with the profiler on (count rows, per window) and at the end (<see cref="Summary"/>): the jobs, their busy time, the joins
/// and the time the main thread spent in them, per thread how long a join waited for a job that thread held, and per frame how far into the
/// LateUpdate phase the last job ran (an upper bound of the main thread's wait for the skeletons).</para></summary>
[ProfileOnly]   // switch names and log text only
public static class K143Spine
{
    static readonly string Setting = (Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE") ?? "").Trim().ToLowerInvariant();
    /// <summary>The row asked for: the Vita profile, not switched off.</summary>
    public static readonly bool On = Profile.Vita && Setting is "" or "1" or "on";
    public static readonly int Workers = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_WORKERS"), out var w) ? Math.Clamp(w, 1, 3) : 2;
    static readonly string Sched = (Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_SCHED") ?? "").Trim().ToLowerInvariant();
    /// <summary>The exact schedule (default): the jobs joined before any game code other than a checked skeleton updater's Update runs.
    /// SHEPHERD_K143_SPINE_SCHED=free: the game's own schedule (its race kept).</summary>
    public static bool Batch => _batch;
    static volatile bool _batch = On && Sched != "free";
    // ---- kit 14.4 (vita/notes/kit14-4-spine.md): the schedule per scene, the helpers woken for a run instead of polling, the main thread's
    // take rule, the cheap updater check. SHEPHERD_K144_SPINE=0 = kit 14.3 exactly (the batch schedule in every scene, the 14.3 code paths).
    static readonly bool K144 = On && (Environment.GetEnvironmentVariable("SHEPHERD_K144_SPINE") ?? "").Trim() != "0";
    const int MOff = 0, MFree = 1, MBatch = 2;
    static readonly string[] ModeName = { "off", "free", "batch" };
    /// <summary>The schedule per scene (kit 14.4): <c>SHEPHERD_K144_SPINE_SCENES=&lt;scene&gt;=&lt;batch|free|off&gt;;...;*=&lt;mode&gt;</c> (the
    /// active scene's name, exact; <c>*</c> = every other scene). <c>batch</c>: the exact schedule (the single-thread order; the main thread
    /// waits in the joins). <c>free</c>: the game's own schedule on the engine's threads (no join, no hook: the main thread pays nothing; the
    /// game's own race between main-thread code and a queued job is kept, as in the game itself and kit 14.2). <c>off</c>: the game's own
    /// thread until the first scene of another mode (kit 14.2 exactly up to there); once the engine's threads drain the queue an off scene
    /// runs free. The default applies the owner's rule for this row (kit 14.4 ledger: "keep it where it wins, off where it loses") to the
    /// device's evidence (kit 14.3's logs, the note's section 1): batch cost the main thread 4-6 ms a frame in every scene measured, so no
    /// scene is batch by default, and a losing scene gets the game's own schedule (free: the same schedule and race as kit 14.2's thread, on
    /// the engine's two pinned threads; <c>*=off</c> = kit 14.2's own thread). NOT exact: the note's section 0. An explicit
    /// SHEPHERD_K143_SPINE_SCHED=batch|free sets every scene.</summary>
    const string DefaultScenes = "*=free";
    static readonly Dictionary<string, int> _sceneModes = new(StringComparer.Ordinal);
    static int _defMode = MBatch; static bool _fixedMode = true; static string _scenesText = "";
    static int _mode = InitMode();
    static int _sceneHandle = int.MinValue; static string _sceneName = "?"; static long _switches; static bool _offNoted;
    static int InitMode()
    {
        if (!On) { _batch = false; return MOff; }
        if (!K144 || Sched is "free" or "batch") { int m0 = Sched == "free" ? MFree : MBatch; _defMode = m0; _batch = m0 == MBatch; return m0; }
        _fixedMode = false; _defMode = MFree;
        string spec = Environment.GetEnvironmentVariable("SHEPHERD_K144_SPINE_SCENES") is { Length: > 0 } sp ? sp : DefaultScenes;
        foreach (var part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int eq = part.LastIndexOf('='); if (eq <= 0) continue;
            string nm = part.Substring(0, eq).Trim(), md = part.Substring(eq + 1).Trim().ToLowerInvariant();
            int m = md == "batch" ? MBatch : md == "free" ? MFree : md is "off" or "0" ? MOff : -1;
            if (m < 0) continue;
            if (nm == "*") _defMode = m; else _sceneModes[nm] = m;
        }
        _scenesText = string.Join("; ", _sceneModes.Select(kv => kv.Key + "=" + ModeName[kv.Value]).Append("*=" + ModeName[_defMode]));
        _batch = _defMode == MBatch;
        return _defMode;
    }
    /// <summary>Kit 14.4 (review): the engine made another scene active (Loader's activation, SceneManager.SetActiveScene / a load's
    /// completion; main thread) -- its schedule applies from here, BEFORE that scene's objects wake (their Awake / OnEnable / Start run right
    /// after), not from the end of its first frame's LateUpdate loop. Engine code between callbacks (no job runs on this thread): jobs still
    /// queued or held are joined first.</summary>
    public static void OnActiveScene()
    {
        if (!On || _fixedMode || _joining || _mainTid == 0 || Environment.CurrentManagedThreadId != _mainTid) return;   // (before the first frame's LateEnd: the backstop there)
        SceneTick(true);
    }
    /// <summary>The active scene's schedule (main thread): at the scene's activation (<see cref="OnActiveScene"/>) and, as a backstop, each frame
    /// after the LateUpdate loop. A change joins the jobs still queued or held first (a batch scene starts with none; a job held for a join runs),
    /// and from an off scene the engine's threads take over at once if the game's helper exists (the game's thread drains and leaves first).</summary>
    static void SceneTick(bool atActivation)
    {
        int h = Scenes.ActiveHandle; if (h == _sceneHandle) return;
        _sceneHandle = h; _sceneName = Scenes.All.TryGetValue(h, out var sc) ? sc.Name ?? "?" : "?";
        int m = _sceneModes.TryGetValue(_sceneName, out var mm) ? mm : _defMode;
        if (m == MOff && Active)
        {
            m = MFree;
            if (!_offNoted) { _offNoted = true; Log.Info($"[k144] spine: scene '{_sceneName}' is set off, but the game's own thread was let go at frame {_bindFrame}: it runs the free schedule on the engine's threads (as every later off scene)"); }
        }
        if (m == _mode) return;
        if (Active && PendingNow()) Join(JSwitch);
        _inRun = false; _outer = false; NewRun(); CloseRun();
        _mode = m; _batch = m == MBatch; _switches++; if (atActivation) _switchesAct++;
        if (_switches <= 12) Log.Info($"[k144] spine: scene '{_sceneName}': schedule {ModeName[m]} ({(atActivation ? "at its activation, before its objects wake" : "after the LateUpdate loop")})" + (Active ? "" : m == MOff ? " (the game's own thread)" : _created && !_tried ? " (the engine's threads take over now)" : " (the engine's threads take over once the game's helper exists)"));
        if (m != MOff && !Active && _created && !_tried) TryBind();
    }
    static long _switchesAct;
    // ---- the one game's names (the defaults; each has a switch, the reflected members are checked by type at the bind)
    static readonly HashSet<string> UpdaterNames = new((Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_UPDATERS") is { Length: > 0 } un ? un : "Spine.Unity.SkeletonAnimation,SkeletonAnimationLODManager")
        .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries), StringComparer.Ordinal);
    static readonly string[] Queue = (Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_QUEUE") is { Length: > 0 } q ? q : "DOGames.Threading/DispatchThread").Split('/');
    static readonly string CreatedLine = Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_LINE") is { Length: > 0 } cl ? cl : "Dispatch Thread Created";
    /// <summary>SHEPHERD_K143_SPINE_CPU3=0: thread 1 on USER_2 instead of the latency-tolerant worker core (the device arm that tells a stall of
    /// the 4th core apart from the join's own cost).</summary>
    static readonly bool Cpu3 = (Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_CPU3") ?? "").Trim() != "0";
    /// <summary>The consumers' stack: the size the game's own helper thread had on the device (the runtime's default there: 256 KiB, kit 14.2's
    /// STK line), given explicitly so a smaller runtime default (a thread-stack row) never reaches these threads unmeasured: they run the same
    /// jobs, a first-use skin read and a job's exception path included.</summary>
    const int StackBytes = 256 * 1024;
#if !SHEPHERD_EBOOT
    /// <summary>Mac test runs only: SHEPHERD_K143_SPINE_NEGCTL=&lt;frame&gt; runs the first job at or after that frame twice (the pose / picture checks must see it).</summary>
    static readonly int NegCtl = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_NEGCTL"), out var nc) ? nc : -1;
    static int _negDone;
    /// <summary>Mac test runs only: SHEPHERD_K143_SPINE_TESTALONE=&lt;n&gt; makes every n-th job taken run ALONE (the alone rule's path -- the take
    /// gate held, the wait for every earlier job -- under the pose / event / picture gates; the walk itself hands no job that needs it).</summary>
    static readonly int TestAlone = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_TESTALONE"), out var ta) && ta > 0 ? ta : 0;
    static long _takeN, _testAlone;
    /// <summary>Mac test runs only: SHEPHERD_K143_SPINE_TESTDELAY=&lt;us&gt; makes an engine thread hold each job it takes that long before
    /// running it (a slow consumer, as on the device: jobs stay in flight while the main thread goes on -- the joins before an updater that is
    /// not provably its own skeleton's only, and the runs' overlap, then happen under the pose / event / picture gates).</summary>
    static readonly int TestDelayUs = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_TESTDELAY"), out var td) && td > 0 ? td : 0;
    /// <summary>Mac test runs only: SHEPHERD_K143_SPINE_TESTHOLD=&lt;n&gt; makes every n-th job an engine thread takes run as a mesh-callback job does
    /// under batch (alone, and only once the main thread joins): that path under the gates (the walk has no mesh callback).</summary>
    static readonly int TestHold = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_TESTHOLD"), out var th) && th > 0 ? th : 0;
    static long _holdN, _testHold;
    /// <summary>Mac test runs only: Diag/TestSpine.cs's join is waiting (a job held for a join may run then: the main thread runs no game code).</summary>
    internal static volatile bool TestWaiting;
    /// <summary>Mac test runs only (kit 14.4 review): SHEPHERD_K144_SPINE_TESTSTRAY=1 -- under batch, the joins at the end of an updater's Update
    /// that failed the check (and of the callbacks it starts) are left out, so the job it hands stays pending past it: a path with no join, as an
    /// engine callback place without the After hook would be; the stray join before the next Update callback must catch it (the gates equal,
    /// JStray &gt; 0). =2: the stray join left out too (kit 14.4's first form: the negative control).</summary>
    static readonly int TestStray = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K144_SPINE_TESTSTRAY"), out var ts) && ts is 1 or 2 ? ts : 0;
    static bool _testNoAfter; static long _testSkipped, _testStrayLeft;
#endif

    static volatile bool _created;      // the game's helper exists (its log line reached the engine)
    static bool _tried;                  // the bind ran (once)
    /// <summary>The engine's consumers drain the queue (the game's thread was let go).</summary>
    public static bool Active { get; private set; }
    static string _why;                  // why the row stood down (a bind failure)
    static int _bindFrame = -1; static string _retire;
    static volatile int _go;             // the consumers' start gate: 0 = wait, 1 = take jobs (the game's thread has left), 2 = leave (the bind stood down)

    // the queue, through typed helpers made once (MakeGenericMethod over the game's delegate type: no reflection per job)
    static Func<Delegate> _take; static Func<bool> _empty; static Func<int> _count; static Action<Delegate> _put;
    static MethodInfo _dispatchMain; static Type _evT;

    // ---- the consumers
    static readonly object _gate = new();          // the take (and an exclusive job's start) happen under it: the queue order is the take order
    static volatile bool _excl;                     // an exclusive job was taken and has not finished: nobody takes another
    static int _inflight;                           // jobs taken (or being taken) and not finished
    static long _jobs, _busy, _exclJobs, _unknown, _lastEnd, _errors; static int _maxInflight;
    static readonly long[] _wJobs = new long[4], _wBusy = new long[4];   // [3] = the main thread (batch: the jobs it ran while it joined)
    static readonly int[] _hold = new int[4];       // consumer k holds a job now (a join's waits are put on the threads that hold one)
    static Thread[] _threads;
    [ThreadStatic] static bool _onWorker;
    /// <summary>True on this row's consumer threads (the engine's Debug.Log icall serializes their lines: two jobs never log at the same time,
    /// as with the game's one thread).</summary>
    public static bool OnWorker => _onWorker;
    public static readonly object LogGate = new();

    // ---- per frame (main thread)
    static long _late0, _jobs0, _busy0, _excl0;
    static bool _pendingAtLate, _batchAtLate; static long _framesPendingBatch;
    static long _framesPending, _tailTicks, _tailMax, _frames; static readonly long[] _modeFrames = new long[3];

    // ---- the batch schedule (main thread only)
    static int _mainTid;                 // the Update loop's thread (the first BeforeUpdate)
    static bool _inRun;                  // inside a run of checked skeleton-updater Update callbacks (their jobs may be pending)
    static volatile bool _joining;       // the main thread is inside a join (read by a thread holding a job that may only run then)
    static bool _outer;                  // the run's next engine call is the checked callback itself
    static readonly HashSet<object> _runSet = new(ReferenceEqualityComparer.Instance);   // the skeletons handed in this run (a second Update of one joins first) -- kit 14.3's form (SHEPHERD_K144_SPINE=0)
    static int _runId = 1;               // kit 14.4: the run's id; a skeleton's entry stamped with it was handed in this run
    /// <summary>A new run's set (kit 14.4: the id moves on; kit 14.3: the set cleared).</summary>
    static void NewRun() { if (K144) _runId++; else _runSet.Clear(); }
    // kit 14.4, batch: a helper with nothing to take PARKS (a monitor wait) unless a run is open, and the main thread opens a run (and wakes
    // them) at the run's first checked Update / at a join: inside a run the helpers stay awake and poll without sleeping (kit 14.3: every
    // empty poll was a Thread.Yield -- on the Vita a sleep of 100 us .. 1 ms -- so a run's first jobs waited for a sleeping helper and the
    // main thread took them itself when it joined).
    static readonly object _wakeLock = new();
    static volatile int _runOpen;        // 1 = a run is open (helpers stay awake)
    static readonly int[] _parked = new int[3];
    static long _parks, _wakes, _stallTakes, _mainWaitsForHelper;
    static readonly bool Pinned = Diag.VitaHost.Pin;
    static void OpenRun()
    {
        if (_runOpen != 0) return;
        _runOpen = 1; _wakes++;
        if (!ParkMonitor) return;
        // (the main thread never waits for this lock: a helper inside it is awake -- it reads _runOpen before it waits -- and one that
        // already waits has released it; a helper missed here wakes by its 2 ms cap)
        if (Monitor.TryEnter(_wakeLock)) { try { Monitor.PulseAll(_wakeLock); } finally { Monitor.Exit(_wakeLock); } }
    }
    /// <summary>SHEPHERD_K144_SPINE_PARK=monitor: a parked helper waits on a monitor the main thread pulses at a run's start (woken at once;
    /// VLX: the main thread's frame got slower with it, the note's section 3). Default <c>yield</c>: a parked helper sleeps in Thread.Yield
    /// as kit 14.3's idle helper does (the Vita's back-off, 100 us .. 1 ms) and stops sleeping once it sees a run open.</summary>
    static readonly bool ParkMonitor = (Environment.GetEnvironmentVariable("SHEPHERD_K144_SPINE_PARK") ?? "").Trim().ToLowerInvariant() == "monitor";
    static void CloseRun() { if (_runOpen != 0) _runOpen = 0; }
    /// <summary>A helper that is awake and holds no job: it takes the next queued job itself within microseconds.</summary>
    static bool HelperFree()
    {
        for (int k = 0; k < Workers; k++) if (Volatile.Read(ref _hold[k]) == 0 && Volatile.Read(ref _parked[k]) == 0) return true;
        return false;
    }
    static Upd _runInfo; static bool _runStatics;   // the run's skeleton type and its two static switches (read at the run's start)
    static long _joins, _joinTicks, _joinMax, _mainJobs, _notPure, _nested; static readonly long[] _joinsAt = new long[8];
    static readonly long[] _waitOn = new long[3], _waitOnMax = new long[3], _jw = new long[3];   // per thread: a join's waits for a job that thread held
    static long _fJoins0, _fJoinTicks0, _fMainJobs0;
    const int JRun = 0, JLoop = 1, JOther = 2, JAfter = 3, JNested = 4, JUpd = 5, JSwitch = 6, JStray = 7;   // JUpd: before a skeleton-updater Update that is not provably its own skeleton's only (the 0817003 schedule ran those with the jobs pending); JStray (kit 14.4): before an Update callback outside a run with a job pending (0 expected)
    static bool _pureFault;
    static readonly bool Prof = Diag.K7Prof.On;   // profiler runs only: the hooks' own cost (exit line)
    static long _hookTicks, _hookCalls, _checkTicks, _checks, _getterTicks;
    static long _heldForJoin;            // jobs with a mesh callback (or of an unknown kind) a thread held until the main thread joined
    /// <summary>Per manager (role 2): the updater's skeleton, fixed once the manager has its updater (the updater is made once and its skeleton
    /// is set in its constructor only), and whether that skeleton is set up (its LOD and threading flags only ever go from false to true; cached
    /// only for the exact skeleton type, whose subclasses could do otherwise). Main thread; entries of destroyed managers dropped every 512 frames.</summary>
    sealed class Mgr { public object S; public bool Steady; public Ent E; }
    static readonly Dictionary<object, Mgr> _mgr = new(ReferenceEqualityComparer.Instance);
    static readonly List<object> _mgrDead = new();
    /// <summary>Kit 14.4, per skeleton component: set up (as Mgr.Steady, for the exact skeleton type) and the run it was last handed in.</summary>
    sealed class Ent { public bool Steady; public int Stamp; }
    static readonly Dictionary<object, Ent> _ents = new(ReferenceEqualityComparer.Instance);
    // kit 14.4: the Update loop's slot -> the manager seen there last frame and its entry (the loop's order is stable from frame to frame:
    // a hit skips the two dictionary lookups). Only updater types are stored; cleared with the manager cache's sweep.
    static object[] _slotObj = new object[256]; static Mgr[] _slotMgr = new Mgr[256];

    /// <summary>Icalls/AppIcalls.cs (the engine's Debug.Log): the helper's creation line. Any thread; reads nothing of the game's.</summary>
    public static void OnGameLog(string msg)
    {
        if (_created || msg == null || msg.Length != CreatedLine.Length || !string.Equals(msg, CreatedLine, StringComparison.Ordinal)) return;
        _created = true;
    }

    /// <summary>Lifecycle, right before the LateUpdate loop (main thread): binds once after the helper exists, then the frame's mark.</summary>
    public static void LateBegin()
    {
        if (!On) return;
        if (!Active)
        {
            if (!_created || _tried || _mode == MOff) return;   // (kit 14.4: an off scene keeps the game's own thread)
            if (_mainTid == 0) _mainTid = Environment.CurrentManagedThreadId;
            TryBind();
            if (!Active) return;
        }
        _late0 = Stopwatch.GetTimestamp();
        _pendingAtLate = PendingNow(); _batchAtLate = _batch;
    }

    /// <summary>Lifecycle, right after the LateUpdate loop (main thread): the frame's counts.</summary>
    public static void LateEnd()
    {
        if (!On) return;
        if (K144 && _mainTid == 0) _mainTid = Environment.CurrentManagedThreadId;   // (the main thread: OnActiveScene's test)
        if (!_fixedMode) SceneTick(false);
        if (!Active) return;
        _frames++; _modeFrames[_mode]++;
        long tail = 0;
        if (_pendingAtLate) { _framesPending++; if (_batchAtLate) _framesPendingBatch++; tail = Math.Max(0, Interlocked.Read(ref _lastEnd) - _late0); _tailTicks += tail; if (tail > _tailMax) _tailMax = tail; }
        // the jobs finished since the previous frame's LateUpdate phase ended = this frame's (its Update phase's and its LateUpdate phase's)
        long j = Interlocked.Read(ref _jobs), b = Interlocked.Read(ref _busy), x = Interlocked.Read(ref _exclJobs);
        long dj = j - _jobs0, db = b - _busy0, dx = x - _excl0; _jobs0 = j; _busy0 = b; _excl0 = x;
        if (!Diag.K7Prof.Sub) return;
        long f = Stopwatch.Frequency;
        Diag.K7Prof.Count(Diag.K7Prof.CSpineJobs, dj);
        Diag.K7Prof.Count(Diag.K7Prof.CSpineBusyUs, db * 1_000_000 / f);
        Diag.K7Prof.Count(Diag.K7Prof.CSpineExcl, dx);
        if (_pendingAtLate) { Diag.K7Prof.Count(Diag.K7Prof.CSpineLateFrames, 1); Diag.K7Prof.Count(Diag.K7Prof.CSpineTailUs, tail * 1_000_000 / f); }
        if (Batch)
        {
            Diag.K7Prof.Count(Diag.K7Prof.CSpineJoins, _joins - _fJoins0); Diag.K7Prof.Count(Diag.K7Prof.CSpineJoinUs, (_joinTicks - _fJoinTicks0) * 1_000_000 / f);
            Diag.K7Prof.Count(Diag.K7Prof.CSpineMainJobs, _mainJobs - _fMainJobs0);
            _fJoins0 = _joins; _fJoinTicks0 = _joinTicks; _fMainJobs0 = _mainJobs;
        }
    }

    static void TryBind()
    {
        _tried = true;
        try { Bind(); }
        catch (Exception e)
        {
            if (!Active) { _go = 2; Active = false; }   // (only reached before the game's thread was touched: see Bind) consumers already started leave at the gate
            _why = $"bind failed: {e.GetType().Name}: {e.Message}"; Log.Warn("[k143] spine: " + _why + " -- the game's own thread drains its queue (kit 14.2)");
        }
    }

    // ---------------------------------------------------------------- the batch schedule (main thread: Lifecycle's hooks)
    /// <summary>Jobs queued or held by a thread.</summary>
    static bool Pending => PendingNow();
    /// <summary>Bound (binding now, on the main thread, the first time a hook runs after the game made its helper: from the first job on).</summary>
    static bool Ready()
    {
        if (Active) return true;
        if (!_created || _tried || _mode == MOff || _mainTid == 0 || Environment.CurrentManagedThreadId != _mainTid) return false;
        TryBind();
        return Active;
    }
    /// <summary>Lifecycle's Update loop, before each callback (main thread): a callback that is not CHECKED to touch only the skeleton it hands
    /// first joins the jobs handed before it. <paramref name="slot"/>: the callback's index in the loop (kit 14.4: the manager cache's key;
    /// -1 = not known -- a caller with one argument, e.g. another dispatch loop: the same decisions, through the dictionary).</summary>
    public static void BeforeUpdate(object behaviour, int slot = -1)
    {
        if (!_batch) return;
        if (!Prof) { if (K144) BeforeUpdate144(behaviour, slot); else BeforeUpdateCore(behaviour); return; }
        long h0 = Stopwatch.GetTimestamp(), j0 = _joinTicks;   // (profiler runs: the hook's own time, its joins left out)
        if (K144) BeforeUpdate144(behaviour, slot); else BeforeUpdateCore(behaviour);
        _hookTicks += Stopwatch.GetTimestamp() - h0 - (_joinTicks - j0); _hookCalls++;
    }
    /// <summary>Kit 14.4's form of <see cref="BeforeUpdateCore"/>: the same rule (a callback not CHECKED to touch only the skeleton it hands
    /// first joins the jobs handed before it), cheaper. (1) Outside a run nothing should be pending -- every game callback's end joins what it
    /// handed (After) -- so a callback of another type outside a run, and a run's first checked Update, only test that (one queue read, as
    /// kit 14.3's join test): a job still pending there was handed where no join follows (a path without the After hook) and is joined first,
    /// counted (JStray, 0 expected) and named in a WRN line. (The frame's completeness counter at LateBegin cannot see such a job: the Update
    /// loop's end joins everything first.) (2) A manager is found by the loop's slot, a skeleton's "handed in this run" is a stamp. (3) A run's
    /// first checked Update opens the run: the helpers wake and stay awake until the join.</summary>
    static void BeforeUpdate144(object behaviour, int slot)
    {
        if (_mainTid == 0) _mainTid = Environment.CurrentManagedThreadId;
        _outer = false;
        var u = behaviour == null ? NotUpd : UpdOf(behaviour.GetType());
        if (u.Role == 0)
        {
            if (!_inRun) { if (Ready() && PendingNow()) Stray(behaviour); return; }   // (1)
            if (Active && PendingNow()) Join(JRun);
            NewRun(); _runInfo = null; _inRun = false; CloseRun();
            return;
        }
        if (!Ready()) { _inRun = false; return; }
        bool pure = false; Ent ent = null;
        long c0 = Prof ? Stopwatch.GetTimestamp() : 0;
        try { pure = Pure144(u, behaviour, slot, out ent); }
        catch (Exception e) { pure = false; if (!_pureFault) { _pureFault = true; Log.Warn($"[k143] spine: the updater check of {behaviour.GetType().FullName} threw {e.GetType().Name}: {e.Message} (joined like any other callback)"); } }
        if (pure)
        {
            var si = u.Role == 1 ? u : u.Skel;
            if (!_inRun || !ReferenceEquals(si, _runInfo)) { _runInfo = si; _runStatics = StaticsOn(si); }   // (only checked callbacks ran since: unchanged)
            pure = _runStatics;
            if (pure && ent != null) { if (ent.Stamp == _runId) pure = false; else ent.Stamp = _runId; }   // (handed twice in one run: joined first)
        }
        if (!pure) _notPure++;
        if (Prof) { _checkTicks += Stopwatch.GetTimestamp() - c0; _checks++; }
        if (!pure)
        {
            if (PendingNow()) Join(JUpd);
            NewRun(); _runInfo = null; _inRun = false; CloseRun();
#if !SHEPHERD_EBOOT
            if (TestStray > 0) _testNoAfter = true;    // (Mac test: this callback's end leaves what it hands pending -- a path with no join)
#endif
            return;
        }
        if (!_inRun && PendingNow()) Stray(behaviour);  // (1) a run starts with nothing pending
        _inRun = true; _outer = true;
        if (_runOpen == 0) OpenRun();                  // (3)
    }
    /// <summary>Kit 14.4: a job pending before an Update callback outside a run (a callback of another type, or a run's first checked Update):
    /// handed where no join follows. Joined first (kit 14.3 joined there too), counted, the first three named.</summary>
    static void Stray(object b)
    {
#if !SHEPHERD_EBOOT
        if (TestStray == 2) { _testStrayLeft++; return; }   // (Mac negative control: the join left out -- kit 14.4's first form)
#endif
        if (_joinsAt[JStray] < 3) Log.Warn($"[k144] spine: !! a skeleton job was still pending before {b?.GetType().FullName ?? "?"}'s Update outside a run (handed where no join follows): joined first (0 expected)");
        Join(JStray);
    }
    /// <summary><see cref="Pure"/> with kit 14.4's caches: the same reads decide (the component through the manager's getter each time -- the
    /// manager's field can be set again by game code --, its engine record's enabled flag, the updater's skeleton fixed once made, its set-up
    /// flags cached once true for the exact skeleton type); the manager's entry comes from the loop's slot when the same manager sits there
    /// as last frame, and the skeleton's entry carries the run stamp.</summary>
    static bool Pure144(Upd u, object b, int slot, out Ent ent)
    {
        ent = null;
        if (u.Role == 1)
        {
            if (!_ents.TryGetValue(b, out ent)) _ents[b] = ent = new Ent();
            if (ent.Steady) return true;
            if (!Steady(u, b)) return false;
            ent.Steady = b.GetType() == u.SkelType;
            return true;
        }
        var comp = u.MgrComp != null ? u.MgrComp(b) : u.MgrSkel.GetValue(b);
        if (comp == null) return true;                                                   // returns at once
        if (Native.Objects.Get(comp) is not Native.NBehaviour nb || nb.Enabled) return false;   // it would disable it (or it is gone): joined first
        Mgr e;
        if ((uint)slot < (uint)_slotObj.Length && ReferenceEquals(_slotObj[slot], b)) e = _slotMgr[slot];
        else
        {
            if (!_mgr.TryGetValue(b, out e)) _mgr[b] = e = new Mgr();
            if ((uint)slot >= (uint)_slotObj.Length && slot >= 0 && slot < 65536) { int n = Math.Max(slot + 1, _slotObj.Length * 2); Array.Resize(ref _slotObj, n); Array.Resize(ref _slotMgr, n); }
            if ((uint)slot < (uint)_slotObj.Length) { _slotObj[slot] = b; _slotMgr[slot] = e; }
        }
        if (e.S == null)
        {
            var upd = u.MgrUpd.GetValue(b);
            if (upd == null) return true;                                                // returns at once
            e.S = u.UpdSkel.GetValue(upd);
            if (e.S == null) return false;
        }
        if (e.E == null && !_ents.TryGetValue(e.S, out e.E)) _ents[e.S] = e.E = new Ent();
        ent = e.E;
        if (ent.Steady) return true;
        if (!Steady(u.Skel, e.S)) return false;
        ent.Steady = e.S.GetType() == u.Skel.SkelType;
        return true;
    }
    static void BeforeUpdateCore(object behaviour)
    {
        if (_mainTid == 0) _mainTid = Environment.CurrentManagedThreadId;
        _outer = false;
        if (!Ready()) { _inRun = false; return; }
        var u = behaviour == null ? NotUpd : UpdOf(behaviour.GetType());
        bool pure = false;
        if (u.Role != 0)
        {
            object sk = null;
            long c0 = Prof ? Stopwatch.GetTimestamp() : 0;
            try { pure = Pure(u, behaviour, out sk); }
            catch (Exception e) { pure = false; if (!_pureFault) { _pureFault = true; Log.Warn($"[k143] spine: the updater check of {behaviour.GetType().FullName} threw {e.GetType().Name}: {e.Message} (joined like any other callback)"); } }
            if (pure)
            {
                var si = u.Role == 1 ? u : u.Skel;
                if (!_inRun || !ReferenceEquals(si, _runInfo)) { _runInfo = si; _runStatics = StaticsOn(si); }   // (only checked callbacks ran since: unchanged)
                pure = _runStatics && (sk == null || _runSet.Add(sk));
            }
            if (!pure) _notPure++;
            if (Prof) { _checkTicks += Stopwatch.GetTimestamp() - c0; _checks++; }
        }
        if (!pure)
        {
            if (Pending) Join(u.Role != 0 ? JUpd : JRun);
            NewRun(); _runInfo = null; _inRun = false;
            return;
        }
        _inRun = true; _outer = true;
    }
    /// <summary>Lifecycle's Update loop, right after each callback (main thread): the run's marker for the checked callback's own engine call ends.
    /// (A job with a mesh callback needs no join here: the thread that takes one holds it until the main thread joins -- TakeAndRun.)</summary>
    public static void AfterUpdate()
    {
#if !SHEPHERD_EBOOT
        _testNoAfter = false;
#endif
        if (!Batch) return;
        _outer = false;
    }
    /// <summary>Lifecycle's Call / CallD, as an engine callback starts (main thread): inside a run, any engine callback but the checked Update
    /// itself joins first (none is expected: the check rules out the paths that start one; counted).</summary>
    public static void Enter()
    {
        if (!_inRun || _joining) return;
        if (_outer) { _outer = false; return; }
        if (!Active || Environment.CurrentManagedThreadId != _mainTid) return;
        if (PendingNow()) { _nested++; Join(JNested); }
    }
    /// <summary>Lifecycle, right after the Update loop (main thread): the last run's jobs joined before anything else runs.</summary>
    public static void EndUpdates()
    {
#if !SHEPHERD_EBOOT
        _testNoAfter = false;
#endif
        if (!Batch) return;
        _inRun = false; _outer = false;
        if (Ready() && Pending) Join(JLoop);
        NewRun(); _runInfo = null; CloseRun();
        if ((Time.FrameCount & 511) == 0 && (_mgr.Count > 0 || _ents.Count > 0))   // the manager cache: entries of destroyed managers dropped
        {
            foreach (var kv in _mgr) if (Native.Objects.Get(kv.Key) == null) _mgrDead.Add(kv.Key);
            foreach (var d in _mgrDead) _mgr.Remove(d);
            _mgrDead.Clear();
            foreach (var kv in _ents) if (Native.Objects.Get(kv.Key) == null) _mgrDead.Add(kv.Key);   // (kit 14.4: the skeletons' entries; a manager's entry keeps its own reference)
            foreach (var d in _mgrDead) _ents.Remove(d);
            _mgrDead.Clear();
            Array.Clear(_slotObj); Array.Clear(_slotMgr);
        }
    }
    /// <summary>Lifecycle and the message paths, after each game callback (the same places as the Mac's join): a callback that handed a job
    /// (outside a run of checked skeleton-updater Updates) has it joined before the next game code runs. Main thread only.</summary>
    public static void After()
    {
        if (!_batch || _inRun || _joining) return;
#if !SHEPHERD_EBOOT
        if (_testNoAfter) { _testSkipped++; return; }   // (Mac test: SHEPHERD_K144_SPINE_TESTSTRAY)
#endif
        if (K144 && Active)
        {   // kit 14.4: the queue is read first (nearly always empty), the thread only when something is pending
            if (!PendingNow() || Environment.CurrentManagedThreadId != _mainTid) return;
            Join(JOther); return;
        }
        if (_mainTid == 0 || Environment.CurrentManagedThreadId != _mainTid) return;
        if (Ready() && Pending) Join(JOther);
    }
    /// <summary>Wait until the queue is empty and no thread holds a job, taking queued jobs on this (the main) thread meanwhile.</summary>
    static void Join(int at)
    {
        _joining = true; long t0 = Stopwatch.GetTimestamp(); long ran = 0; int spins = 0; long last = 0;
        for (int k = 0; k < _jw.Length; k++) _jw[k] = 0;
        try
        {
            _onWorker = true;   // (the jobs the main thread runs log through the same gate as the threads')
            if (!K144)
            while (true)
            {
                if (TakeAndRun(3)) { ran++; spins = 0; last = 0; continue; }
                if (!PendingNow()) break;
                long now = Stopwatch.GetTimestamp();   // a thread holds the last job(s): the wait goes on the threads that hold one
                if (last != 0) { long d = now - last; for (int k = 0; k < Workers; k++) if (Volatile.Read(ref _hold[k]) != 0) _jw[k] += d; }
                last = now;
                if (++spins < 256) Thread.SpinWait(16); else Thread.Yield();
            }
            else
            {
                // Kit 14.4: the main thread takes a queued job only when no helper can (every helper holds one, or is parked and still
                // waking, or did not take it within StallTicks: a helper whose core is busy elsewhere) -- a job the main thread runs is
                // time its own core loses, a job a free helper runs is not. The wait itself is as 14.3's (the queue read before the
                // in-flight count), but where the threads are pinned to their own cores it spins up to SpinTicks before the first
                // Thread.Yield (on the Vita a 100 us sleep).
                if (_runOpen == 0) OpenRun();
                long idle0 = 0;   // since when a queued job waits for a free helper / the wait has made no progress
                while (true)
                {
                    bool queued = !_empty();
                    if (!queued) { Interlocked.MemoryBarrier(); if (Volatile.Read(ref _inflight) <= 0) break; }
                    long now = Stopwatch.GetTimestamp();
                    if (queued && !_excl)
                    {
                        bool free = HelperFree();
                        if (!free || (idle0 != 0 && now - idle0 > StallTicks))
                        {
                            if (free) _stallTakes++;
                            if (TakeAndRun(3)) { ran++; spins = 0; last = 0; idle0 = 0; continue; }
                        }
                        else { if (idle0 == 0) { idle0 = now; _mainWaitsForHelper++; } }
                    }
                    else idle0 = 0;
                    if (last != 0) { long d = now - last; for (int k = 0; k < Workers; k++) if (Volatile.Read(ref _hold[k]) != 0) _jw[k] += d; }
                    last = now;
                    if (Pinned ? now - t0 < SpinTicks || (++spins & 63) != 0 : ++spins < 256) Thread.SpinWait(16); else Thread.Yield();
                }
                CloseRun();
            }
        }
        finally { _onWorker = false; _joining = false; }
        long dt = Stopwatch.GetTimestamp() - t0;
        _joins++; _joinsAt[at]++; _joinTicks += dt; if (dt > _joinMax) _joinMax = dt; _mainJobs += ran;
        for (int k = 0; k < Workers; k++) { _waitOn[k] += _jw[k]; if (_jw[k] > _waitOnMax[k]) _waitOnMax[k] = _jw[k]; }
        NewRun();
    }
    /// <summary>Kit 14.4: how long a queued job may wait for a helper that looks free before the main thread takes it itself (50 us: an
    /// awake helper's poll is a few us; VLX on a loaded host showed 150 us of waiting per stalled helper adding up), and how long a join
    /// spins before its first Thread.Yield where the threads are pinned (4 ms).</summary>
    static readonly long StallTicks = Stopwatch.Frequency * 50 / 1_000_000, SpinTicks = Stopwatch.Frequency * 4 / 1000;

    /// <summary>The queue is empty and no consumer holds a job (the Mac's join: Diag/TestSpine.cs). Called by the only thread that queues jobs
    /// (the main thread) while it queues none.</summary>
    public static bool Idle => Active && !PendingNow();
    /// <summary>A job is queued or held by a thread. The queue is read FIRST: a job leaves it only under the gate after the taker counted it in
    /// _inflight (full barrier), so once the queue reads empty every job taken before is in _inflight until it is done -- read the other way
    /// round, a job taken between the two reads would be missed. (Main thread: nothing is queued meanwhile.)</summary>
    static bool PendingNow()
    {
        if (!_empty()) return true;
        Interlocked.MemoryBarrier();
        return Volatile.Read(ref _inflight) > 0;
    }

    // ---------------------------------------------------------------- the updater check (main thread)
    /// <summary>An updater type's shape (made once per type, on first sight). Role 1: the skeleton component itself (its Update makes its own
    /// frame); role 2: a manager that holds the skeleton component and an updater of it (its Update tests the component's bounds, may disable
    /// it, and makes the updater's skeleton's frame); 0: not named, or a shape this code cannot check (its Update is joined like any other).</summary>
    sealed class Upd
    {
        public int Role;
        public Func<object, bool> IsLod, Mt;            // role 1: the skeleton's LOD / threading set-up flags (public getters)
        public FieldInfo Ovr, Post, GlobalMt, Playing;  // role 1: its two mesh callbacks; the two static switches of a threaded frame
        public FieldInfo MgrSkel, MgrUpd, UpdSkel;      // role 2: manager.skeletonAnimation, manager.skeletonUpdater, updater.skeletonAnimation
        public Func<object, object> MgrComp;            // role 2: the manager's public getter of its component (a delegate: much cheaper than a field read)
        public Upd Skel;                                // role 2: the skeleton type's (role 1) shape
        public Type SkelType;                           // role 1: the exact skeleton type (its set-up flags are cached only for it)
    }
    static readonly Upd NotUpd = new();
    static readonly Dictionary<Type, Upd> _updOf = new();
    static Type _lastT; static Upd _lastU;
    static Upd UpdOf(Type t)
    {
        if (ReferenceEquals(t, _lastT)) return _lastU;
        if (!_updOf.TryGetValue(t, out var u)) _updOf[t] = u = UpdaterNames.Contains(t.FullName ?? t.Name) ? Classify(t) : NotUpd;
        _lastT = t; _lastU = u; return u;
    }
    static Upd Classify(Type t)
    {
        const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        try
        {
            if (SkelShape(t) is { } a)
            {
                a.Role = 1;
                Log.Info($"[k143] spine: updater {t.FullName}: the skeleton component (checked before each Update: its LOD and threading set up, not handed in this run)");
                return a;
            }
            var ms = t.GetField("skeletonAnimation", I); var mu = t.GetField("skeletonUpdater", I); var us = mu?.FieldType.GetField("skeletonAnimation", I);
            if (ms != null && us != null && ms.FieldType == us.FieldType && SkelShape(ms.FieldType) is { } s)
            {
                var pc = t.GetProperty(ms.FieldType.Name, BindingFlags.Instance | BindingFlags.Public);   // (a public getter of the component, when it has one)
                Func<object, object> comp = null;
                if (pc?.GetMethod is { } gm && pc.PropertyType == ms.FieldType && gm.GetParameters().Length == 0)
                    comp = (Func<object, object>)typeof(K143Spine).GetMethod(nameof(RefGetter), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(gm.DeclaringType!, ms.FieldType).Invoke(null, new object[] { gm })!;
                Log.Info($"[k143] spine: updater {t.FullName}: a manager of {ms.FieldType.FullName} (checked before each Update: the component it holds already disabled, its updater's skeleton set up and not handed in this run; the component read through {(comp != null ? "its getter" : "its field")})");
                return new Upd { Role = 2, MgrSkel = ms, MgrUpd = mu, UpdSkel = us, MgrComp = comp, Skel = s };
            }
        }
        catch (Exception e) { Log.Warn($"[k143] spine: updater {t.FullName}: {e.GetType().Name}: {e.Message}"); }
        Log.Warn($"[k143] spine: updater {t.FullName}: not a shape this code can check -- its Update is joined like any other callback's (exact, less parallel)");
        return NotUpd;
    }
    /// <summary>The skeleton component's shape: a Spine skeleton renderer (derives from a type named Spine.Unity.SkeletonRenderer) with public
    /// bool getters IsLOD / MultiThreaded, a public static bool GlobalMultithread, the renderer's static applicationIsPlaying and its two mesh
    /// callbacks. Null when any is missing.</summary>
    static Upd SkelShape(Type t)
    {
        const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
        Type r = null; for (var x = t; x != null; x = x.BaseType) if (x.FullName == "Spine.Unity.SkeletonRenderer") { r = x; break; }
        if (r == null) return null;
        var pl = t.GetProperty("IsLOD", BindingFlags.Instance | BindingFlags.Public); var pm = t.GetProperty("MultiThreaded", BindingFlags.Instance | BindingFlags.Public);
        var gm = t.GetField("GlobalMultithread", S | BindingFlags.FlattenHierarchy); var ap = r.GetField("applicationIsPlaying", S);
        var ovr = r.GetField("generateMeshOverride", I); var post = r.GetField("OnPostProcessVertices", I);
        if (pl?.GetMethod == null || pl.PropertyType != typeof(bool) || pm?.GetMethod == null || pm.PropertyType != typeof(bool) || gm?.FieldType != typeof(bool)
            || ap?.FieldType != typeof(bool) || ovr == null || post == null) return null;
        var g = typeof(K143Spine).GetMethod(nameof(Getter), BindingFlags.Static | BindingFlags.NonPublic)!;
        return new Upd
        {
            IsLod = (Func<object, bool>)g.MakeGenericMethod(pl.GetMethod.DeclaringType!).Invoke(null, new object[] { pl.GetMethod })!,
            Mt = (Func<object, bool>)g.MakeGenericMethod(pm.GetMethod.DeclaringType!).Invoke(null, new object[] { pm.GetMethod })!,
            Ovr = ovr, Post = post, GlobalMt = gm, Playing = ap, SkelType = t,
        };
    }
    static Func<object, object> RefGetter<T, TR>(MethodInfo m) where T : class where TR : class
    {
        var d = (Func<T, TR>)Delegate.CreateDelegate(typeof(Func<T, TR>), null, m, true)!;
        return o => d((T)o);
    }
    static Func<object, bool> Getter<T>(MethodInfo m) where T : class
    {
        var d = (Func<T, bool>)Delegate.CreateDelegate(typeof(Func<T, bool>), null, m, true)!;
        return o => d((T)o);
    }
    /// <summary>The callback touches nothing but the skeleton it hands (sk; null = it hands none). Read in the reading copies (the note's section 3,
    /// item 4): the skeleton component's Update = its own flags, then (set up) its frame queued -- or, before its LOD / threading set-up, a new
    /// LOD component (Awake / Start / a first frame with its events) or a frame made on the main thread (its events delivered there): game code;
    /// the manager's Update = early returns, its own fields, the UI pause flag, the global frustum, its component's bounds, `enabled = false` on
    /// the component when it is enabled (its OnDisable: game code), the updater's skeleton's frame as above.</summary>
    static bool Pure(Upd u, object b, out object sk)
    {
        sk = null;
        if (u.Role == 1) { sk = b; return Steady(u, b); }
        var comp = u.MgrComp != null ? u.MgrComp(b) : u.MgrSkel.GetValue(b);
        if (comp == null) return true;                                                   // returns at once
        if (Native.Objects.Get(comp) is not Native.NBehaviour nb || nb.Enabled) return false;   // it would disable it (or it is gone): joined first
        if (!_mgr.TryGetValue(b, out var e)) _mgr[b] = e = new Mgr();
        if (e.S == null)
        {
            var upd = u.MgrUpd.GetValue(b);
            if (upd == null) return true;                                                // returns at once
            e.S = u.UpdSkel.GetValue(upd);
            if (e.S == null) return false;
        }
        sk = e.S;
        if (e.Steady) return true;
        if (!Steady(u.Skel, e.S)) return false;
        e.Steady = e.S.GetType() == u.Skel.SkelType;
        return true;
    }
    static bool Steady(Upd a, object s)
    {
        long g0 = Prof ? Stopwatch.GetTimestamp() : 0;
        bool set = a.IsLod(s) && a.Mt(s);   // false = its first frames: game code on the main thread
        if (Prof) _getterTicks += Stopwatch.GetTimestamp() - g0;
        return set;
    }
    static bool StaticsOn(Upd a) { try { return a.GlobalMt.GetValue(null) is true && a.Playing.GetValue(null) is true; } catch (Exception) { return false; } }

    // ---------------------------------------------------------------- binding (main thread, once)
    static void Bind()
    {
        const BindingFlags S = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        Type t = null;
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies()) if (a.GetName().Name == Queue[0]) { t = a.GetType(Queue.Length > 1 ? Queue[1] : "", false); if (t != null) break; }
        if (t == null) { _why = $"the helper type {string.Join("/", Queue)} is not loaded"; Log.Warn("[k143] spine: " + _why + " (kit 14.2)"); return; }
        var qf = t.GetField("_backgroundThreadQueue", S); var runF = t.GetField("_isRunning", I); var thF = t.GetField("_thread", I);
        var inst = t.GetProperty("Instance", S)?.GetValue(null); _evT = t.GetNestedType("DispatchEvent", BindingFlags.Public | BindingFlags.NonPublic);
        _dispatchMain = t.GetMethod("DispatchMain", S);
        var inv = _evT?.GetMethod("Invoke");
        if (qf == null || runF == null || runF.FieldType != typeof(bool) || thF == null || inst == null || _evT == null || inv == null || inv.ReturnType != typeof(void) || inv.GetParameters().Length != 0 || _dispatchMain == null
            || qf.FieldType != typeof(ConcurrentQueue<>).MakeGenericType(_evT))
        { _why = "the helper's members are not the expected ones (its queue, run flag, thread, Instance, DispatchEvent, DispatchMain)"; Log.Warn("[k143] spine: " + _why + " (kit 14.2)"); return; }
        var qobj = qf.GetValue(null);
        var mk = typeof(K143Spine).GetMethod(nameof(MakeQueue), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(_evT);
        var fns = (object[])mk.Invoke(null, new[] { qobj });
        _take = (Func<Delegate>)fns[0]; _empty = (Func<bool>)fns[1]; _count = (Func<int>)fns[2]; _put = (Action<Delegate>)fns[3];
        // Everything that can still fail happens BEFORE the game's thread is touched: the no-op job, our threads (started, held at the gate).
        // A failure here leaves the game's thread draining its queue as in kit 14.2 (the started threads leave at the gate).
        var nudge = Delegate.CreateDelegate(_evT, new Nudge(), typeof(Nudge).GetMethod(nameof(Nudge.Run))!);
        var gameThread = thF.GetValue(inst) as Thread;
        var threads = new Thread[Workers]; int started = 0;
        try
        {
            for (int k = 0; k < Workers; k++) { int kk = k; threads[k] = new Thread(() => Loop(kk), StackBytes) { Name = "shepherd-spine-" + (k + 1), IsBackground = true }; }
            for (int k = 0; k < Workers; k++) { threads[k].Start(); started++; }
        }
        catch (Exception e)
        {
            _go = 2; _why = $"engine thread {started + 1} of {Workers} did not start ({e.GetType().Name}: {e.Message})";
            Log.Warn("[k143] spine: " + _why + " -- the game's thread untouched: it drains its queue (kit 14.2)"); return;
        }
        // The game's thread: its loop is "while running { while empty: yield; take until empty }" -- cleared run flag + one no-op job = it
        // drains what is queued (in order, as always), runs the no-op and leaves. Wait for it here (the main thread would now wait for those
        // jobs anyway), then open the gate: no job is ever taken by both kinds of thread.
        long t0 = Stopwatch.GetTimestamp();
        try { runF.SetValue(inst, false); }
        catch (Exception e)
        {
            _go = 2; _why = $"the helper's run flag could not be cleared ({e.GetType().Name}: {e.Message})";
            Log.Warn("[k143] spine: " + _why + " -- the game's thread untouched: it drains its queue (kit 14.2)"); return;
        }
        try { _put(nudge); }
        catch (Exception e)
        {
            // the game's thread reads its flag only after a drain, and nothing was queued since it was cleared: set back, it never saw it
            bool back; try { runF.SetValue(inst, true); back = true; } catch (Exception) { back = false; }
            if (back)
            {
                _go = 2; _why = $"the no-op job could not be queued ({e.GetType().Name}: {e.Message})";
                Log.Warn("[k143] spine: " + _why + " -- the run flag set back: the game's thread drains its queue (kit 14.2)"); return;
            }
            Log.Warn($"[k143] spine: !! the no-op job could not be queued ({e.GetType().Name}) and the helper's run flag could not be set back: the engine's threads take over now (the game's thread leaves after its next drain and may take the jobs it finds then)");
        }
        bool left = true;
        try
        {
            if (gameThread != null && gameThread.IsAlive && !gameThread.Join(2000))
            {
                left = false;
                Log.Warn("[k143] spine: the game's thread is still draining after 2 s: waiting for it (no job is ever taken by both kinds of thread)");
                gameThread.Join();
            }
        }
        catch (Exception e) { Log.Warn($"[k143] spine: !! waiting for the game's thread: {e.GetType().Name}: {e.Message} (the engine's threads start now)"); }
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        _retire = gameThread == null ? "the helper had no thread" : $"its thread left after draining the queue in {ms:F1} ms" + (left ? "" : " (more than 2 s: waited for)");
        _threads = threads; _bindFrame = Time.FrameCount;
        Active = true; _go = 1;
        try
        {
            string pin = Diag.VitaHost.Pin ? "pinned: 1 -> " + (Cpu3 ? "CPU3 if open, else USER_2" : "USER_2 (SHEPHERD_K143_SPINE_CPU3=0)") + (Workers > 1 ? "; 2 -> USER_2" : "") + (Workers > 2 ? "; 3 -> USER_1" : "") : "not pinned: core pinning is off in this app";
            Log.Info($"[k143] spine: the skeleton jobs of {t.Assembly.GetName().Name}'s {t.Name} on {Workers} engine thread(s) ({StackBytes / 1024} KiB stacks) from frame {_bindFrame}" +
                     (!_fixedMode ? $", schedule per scene (kit 14.4: {_scenesText}; SHEPHERD_K144_SPINE_SCENES; batch = exact, the main thread waits in the joins; free = the game's own schedule, no join; SHEPHERD_K144_SPINE=0 = kit 14.3: batch everywhere), now {ModeName[_mode]} in '{_sceneName}'" : "") +
                     (_fixedMode && Batch ? $", schedule batch (exact: joined before any game code but a checked skeleton updater's Update [{string.Join(", ", UpdaterNames)}]; the main thread runs queued jobs while it joins; SHEPHERD_K143_SPINE_SCHED=free = the game's own schedule)" : !_fixedMode ? "" : ", schedule free (the game's own: its race between main-thread code and queued jobs kept)") +
                     $" ({pin}); the game's thread let go: {_retire}; a job that may read a skin on first use or has a mesh callback runs alone, in queue order (SHEPHERD_K143_SPINE=0: kit 14.2)");
        }
        catch (Exception) { }
    }
    sealed class Nudge { public void Run() { } }

    /// <summary>The typed queue operations over the game's delegate type T (made once; Mono shares the code of reference instantiations).</summary>
    static object[] MakeQueue<T>(object q) where T : class
    {
        var cq = (ConcurrentQueue<T>)q;
        return new object[] { new Func<Delegate>(() => cq.TryDequeue(out var d) ? d as Delegate : null), new Func<bool>(() => cq.IsEmpty), new Func<int>(() => cq.Count),
                              new Action<Delegate>(d => cq.Enqueue((T)(object)d)) };
    }

    // ---------------------------------------------------------------- the consumers
    static void Loop(int k)
    {
        _onWorker = true;
        while (_go == 0) Thread.Yield();   // held until the game's thread has left (or the bind stood down)
        if (_go != 1) return;
        try { Pin(k); } catch (Exception e) { Log.Warn($"[k143] spine: consumer {k + 1} not pinned ({e.GetType().Name}: {e.Message})"); }
        int idle = 0; long idle0 = 0;
        while (true)
        {
            bool ran;
            try { ran = TakeAndRun(k); }
            catch (Exception e) { Interlocked.Increment(ref _errors); Log.Warn($"[k143] spine: consumer {k + 1}: {e.GetType().Name}: {e.Message}"); ran = false; }
            if (ran) { idle = 0; continue; }
            if (!K144 || !_batch) { Thread.Yield(); continue; }   // the helper's own idle wait (on the Vita: the runtime's back-off, 100 us .. 1 ms)
            // kit 14.4, batch: awake while a run is open (the main thread will wait for these jobs), parked otherwise. Awake = no sleep for at
            // most HelperSpinTicks since its last job (or since it woke), then a Thread.Yield per empty poll (kit 14.4 review: the helpers'
            // cores carry other threads at the same priority -- on the device USER_2 the audio threads, vitaGL's collector and the GC's
            // worker, CPU3 the writer, the catalog and the read-ahead: a spin with no bound would keep them off for the whole run and join)
            if (_runOpen != 0)
            {
                long now = Stopwatch.GetTimestamp();
                if (idle++ == 0) idle0 = now;
                if (now - idle0 < HelperSpinTicks && (Pinned || (idle & 1023) != 0)) Thread.SpinWait(16);   // (not pinned: the core may be the main thread's)
                else { Thread.Yield(); Interlocked.Increment(ref _helperYields); }
                continue;
            }
            Park(k); idle = 0;
        }
    }
    /// <summary>Kit 14.4, batch: how long a helper in an open run polls without sleeping after its last job (SHEPHERD_K144_SPINE_SPIN_US,
    /// default 200 us; 0 = a Thread.Yield at every empty poll, as kit 14.3's helpers).</summary>
    static readonly long HelperSpinUs = long.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K144_SPINE_SPIN_US"), out var hs) && hs >= 0 ? Math.Min(hs, 100_000) : 200;
    static readonly long HelperSpinTicks = Stopwatch.Frequency * HelperSpinUs / 1_000_000;
    static long _helperYields;
    /// <summary>Kit 14.4, batch: a helper with nothing to take and no run open parks: one Thread.Yield (kit 14.3's idle wait: on the Vita a
    /// sleep of 100 us .. 1 ms), marked as parked meanwhile so the main thread does not wait for it; with SHEPHERD_K144_SPINE_PARK=monitor it
    /// waits for the main thread's signal (OpenRun), 2 ms at most.</summary>
    static void Park(int k)
    {
        if (!ParkMonitor)
        {
            Volatile.Write(ref _parked[k], 1);
            Interlocked.Increment(ref _parks);
            Thread.Yield();
            Volatile.Write(ref _parked[k], 0);
            return;
        }
        lock (_wakeLock)
        {
            Volatile.Write(ref _parked[k], 1);
            Interlocked.MemoryBarrier();
            if (_runOpen == 0 && _batch) { _parks++; Monitor.Wait(_wakeLock, 2); }
            Volatile.Write(ref _parked[k], 0);
        }
    }

    static bool TakeAndRun(int k)
    {
        Delegate job; Kind kind; bool excl, mainOnly;
        lock (_gate)
        {
            if (_excl || _empty()) return false;    // (an idle poll counts nothing: no transient _inflight for the joins / counters to see)
            Interlocked.Increment(ref _inflight);   // (before the take: the join never sees "empty and none held" while a job changes hands)
            job = _take();
            if (job == null) { Interlocked.Decrement(ref _inflight); return false; }
            kind = KindOf(job);
            int why = kind == null ? 2 : kind.Exclusive(job.Target);   // 0 beside others, 1 a skin read on first use, 2 a mesh callback / no target / unknown kind
            excl = why != 0;
            mainOnly = Batch && why == 2 && k < 3;   // batch: such a job (it may touch engine objects) runs only while the main thread is in a join
#if !SHEPHERD_EBOOT
            if (!excl && TestAlone > 0 && ++_takeN % TestAlone == 0) { excl = true; _testAlone++; }
            if (Batch && k < 3 && TestHold > 0 && ++_holdN % TestHold == 0) { excl = true; mainOnly = true; _testHold++; }
#endif
            if (excl) _excl = true;
            Volatile.Write(ref _hold[k], 1);
            int held = Volatile.Read(ref _inflight); if (held > _maxInflight) _maxInflight = held;   // (under the gate: no other taker is between its count and its take)
        }
        if (excl) { Interlocked.Increment(ref _exclJobs); if (kind == null) Interlocked.Increment(ref _unknown); while (Volatile.Read(ref _inflight) > 1) Thread.Yield(); }   // every job taken before it finishes first
        if (mainOnly)
        {
            Interlocked.Increment(ref _heldForJoin);
#if !SHEPHERD_EBOOT
            while (!_joining && !TestWaiting) Thread.Yield();
#else
            while (!_joining) Thread.Yield();
#endif
        }   // held until the main thread joins (it then waits for this job: it cannot leave the join first)
#if !SHEPHERD_EBOOT
        if (TestDelayUs > 0 && k < 3) { long until = Stopwatch.GetTimestamp() + TestDelayUs * Stopwatch.Frequency / 1_000_000; while (Stopwatch.GetTimestamp() < until) Thread.Yield(); }
#endif
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            if (kind?.Run != null) kind.Run(job.Target); else job.DynamicInvoke(null);
#if !SHEPHERD_EBOOT
            if (NegCtl >= 0 && kind?.Run != null && Time.FrameCount >= NegCtl && Interlocked.Exchange(ref _negDone, 1) == 0) { kind.Run(job.Target); Log.Warn($"[k143] spine: NEGATIVE CONTROL: one job ran twice at frame {Time.FrameCount}"); }
#endif
        }
        catch (Exception e) { Mirror(e is TargetInvocationException { InnerException: { } ie } && kind?.Run == null ? ie : e); }
        long t1 = Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _jobs); Interlocked.Add(ref _busy, t1 - t0); _wJobs[k]++; _wBusy[k] += t1 - t0;
        long le; do { le = Interlocked.Read(ref _lastEnd); } while (t1 > le && Interlocked.CompareExchange(ref _lastEnd, t1, le) != le);   // (64-bit: Interlocked on the Vita's 32-bit ARM)
        if (excl) _excl = false;
        Volatile.Write(ref _hold[k], 0);
        Interlocked.Decrement(ref _inflight);   // (a full barrier: the job's writes are seen before it counts as done)
        return true;
    }

    /// <summary>The helper's loop hands a job's exception to its main-thread queue as a Debug.LogError (DispatchMain): the same here.</summary>
    static void Mirror(Exception e)
    {
        Interlocked.Increment(ref _errors);
        try { _dispatchMain.Invoke(null, new object[] { Delegate.CreateDelegate(_evT, new LogErr(e), typeof(LogErr).GetMethod(nameof(LogErr.Run))!) }); }
        catch (Exception x) { Log.Warn($"[k143] spine: a job threw {e.GetType().Name} and its hand-over failed ({x.GetType().Name})"); }
    }
    static MethodInfo _logError;
    sealed class LogErr
    {
        readonly Exception _e; public LogErr(Exception e) => _e = e;
        public void Run()
        {
            _logError ??= AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("UnityEngine.Debug", false)).FirstOrDefault(x => x != null)?.GetMethod("LogError", new[] { typeof(object) });
            _logError?.Invoke(null, new object[] { _e });
        }
    }

    // ---------------------------------------------------------------- job kinds (one per job method: a skeleton renderer's frame job)
    sealed class Kind
    {
        public MethodInfo M; public Action<object> Run;
        public FieldInfo Skeleton, Skin, Lazy, Override, Post;   // renderer.skeleton, Skeleton.skin, Skin.<Shepherd>lazy (the lazy-skin rewrite), the two mesh callbacks
        /// <summary>0 = runs beside others; 1 = alone (its skin is read on first use); 2 = alone and, under batch, only while the main thread
        /// joins (a mesh callback: engine objects touched from the job; no target).</summary>
        public int Exclusive(object target)
        {
            if (target == null) return 2;
            if (Override?.GetValue(target) != null || Post?.GetValue(target) != null) return 2;
            if (Lazy == null) return 0;
            var sk = Skeleton.GetValue(target); var skin = sk == null ? null : Skin.GetValue(sk);
            return skin != null && Lazy.GetValue(skin) != null ? 1 : 0;
        }
    }
    static Kind[] _kinds = Array.Empty<Kind>();
    static readonly object _kindsGate = new();
    /// <summary>The job's kind, or null (unknown: it runs alone, through DynamicInvoke). A kind is a method of a Spine skeleton renderer type
    /// (a type deriving from one named Spine.Unity.SkeletonRenderer) with no parameters.</summary>
    static Kind KindOf(Delegate job)
    {
        var m = job.Method; var ks = _kinds;
        for (int i = 0; i < ks.Length; i++) if (ks[i].M == m) return ks[i].Run == null ? null : ks[i];
        lock (_kindsGate)
        {
            foreach (var x in _kinds) if (x.M == m) return x.Run == null ? null : x;
            var kd = new Kind { M = m };
            try
            {
                const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
                Type r = null; for (var x = m.DeclaringType; x != null; x = x.BaseType) if (x.FullName == "Spine.Unity.SkeletonRenderer") { r = x; break; }
                if (r != null && !m.IsStatic && m.GetParameters().Length == 0 && job.Target != null && job.GetInvocationList().Length == 1)
                {
                    kd.Skeleton = r.GetField("skeleton", I); kd.Override = r.GetField("generateMeshOverride", I); kd.Post = r.GetField("OnPostProcessVertices", I);
                    kd.Skin = kd.Skeleton?.FieldType.GetField("skin", I);
                    kd.Lazy = kd.Skin?.FieldType.GetField("<Shepherd>lazy", I);
                    if (kd.Skeleton == null || kd.Skin == null || kd.Override == null || kd.Post == null) kd.Skeleton = null;   // (not the renderer this code knows: unknown)
                    else kd.Run = (Action<object>)typeof(K143Spine).GetMethod(nameof(Open), BindingFlags.Static | BindingFlags.NonPublic)!.MakeGenericMethod(m.DeclaringType!).Invoke(null, new object[] { m });
                }
            }
            catch (Exception e) { kd.Run = null; kd.Skeleton = null; Log.Warn($"[k143] spine: job kind {m.DeclaringType?.Name}.{m.Name}: {e.GetType().Name}: {e.Message} (it runs alone)"); }
            if (kd.Run == null) kd.Skeleton = null;
            var nk = new Kind[_kinds.Length + 1]; Array.Copy(_kinds, nk, _kinds.Length); nk[^1] = kd; _kinds = nk;
            Log.Info($"[k143] spine: job kind {m.DeclaringType?.FullName}.{m.Name}: {(kd.Run != null ? "a skeleton renderer's job (runs beside others" + (kd.Lazy != null ? "; alone while its skin is unread" : "") + "; alone with a mesh callback)" : "unknown: runs alone")}");
            return kd.Run == null ? null : kd;
        }
    }
    /// <summary>Never called: names the reference instantiations of the generic helpers so the engine's AOT image holds their shared code
    /// (MakeGenericMethod over the game's types then runs compiled code instead of the interpreter's).</summary>
    internal static void AotHint() { MakeQueue<object>(new ConcurrentQueue<object>()); Open<object>(null); Getter<object>(null); RefGetter<object, object>(null); }
    static Action<object> Open<TTarget>(MethodInfo m) where TTarget : class
    {
        var d = (Action<TTarget>)Delegate.CreateDelegate(typeof(Action<TTarget>), null, m, true)!;
        return o => d((TTarget)o);
    }

    // ---------------------------------------------------------------- pinning (the host's export; Vita only)
    static void Pin(int k)
    {
        if (!Diag.VitaHost.Pin) return;
        int mask = k == 0 ? (Cpu3 ? shepherd_vita_worker_mask() : Diag.VitaHost.CoreUser2) : k == 1 ? Diag.VitaHost.CoreUser2 : Diag.VitaHost.CoreUser1;
        int rc = shepherd_vita_pin(mask, "shepherd-spine-" + (k + 1));
        if (rc != 0) Log.Warn($"[k143] spine: consumer {k + 1}: sceKernelChangeThreadCpuAffinityMask(0x{mask:x}) -> 0x{rc:x8} (it keeps its affinity)");
    }
    [DllImport("__Internal")] static extern int shepherd_vita_pin(int mask, [MarshalAs(UnmanagedType.LPUTF8Str)] string who);
    [DllImport("__Internal")] static extern int shepherd_vita_worker_mask();

    /// <summary>Boot.cs, the exit summary.</summary>
    public static string Summary()
    {
        if (!On) return Setting.Length > 0 ? $"[k143] spine: off (SHEPHERD_K143_SPINE={Setting}): the game's own thread drained its queue (kit 14.2)" : null;
        if (!Active) return $"[k143] spine: not active ({(_why ?? (_created ? (!_fixedMode && !_tried ? $"no scene after the helper's creation had a schedule other than off: {_scenesText}" : "never bound") : "the game never created its helper"))}): the game's own thread drained its queue";
        double f = Stopwatch.Frequency / 1000.0;
        bool anyBatch = Batch || _joins > 0 || _modeFrames[MBatch] > 0;
        var per = string.Join(", ", Enumerable.Range(0, Workers).Select(k => $"{k + 1}: {_wJobs[k]} jobs {_wBusy[k] / f:F0} ms")) + (anyBatch ? $", main: {_wJobs[3]} jobs {_wBusy[3] / f:F0} ms" : "");
        string k144 = !K144 ? " kit 14.4 off (SHEPHERD_K144_SPINE=0: kit 14.3's schedule and code paths);"
            : $" kit 14.4: schedule {(_fixedMode ? ModeName[_mode] + " in every scene (SHEPHERD_K143_SPINE_SCHED)" : "per scene [" + _scenesText + "]")}: {_modeFrames[MBatch]} batch frame(s), {_modeFrames[MFree]} free, {_switches} change(s) ({_switchesAct} at a scene's activation), LateUpdate phases of batch frames that began with a job unfinished: {_framesPendingBatch} (0 expected);" +
              (anyBatch ? $" helpers parked {_parks} time(s) ({(ParkMonitor ? "a monitor wait: SHEPHERD_K144_SPINE_PARK=monitor" : "a Thread.Yield each")}), {_wakes} run(s) opened, awake in a run {HelperSpinUs} us without sleeping after a job then a Thread.Yield per empty poll ({_helperYields}; SHEPHERD_K144_SPINE_SPIN_US); the main thread took a job a free helper left for {StallTicks * 1000000 / Stopwatch.Frequency} us: {_stallTakes} (waited for a free helper {_mainWaitsForHelper} time(s));" : "");
#if !SHEPHERD_EBOOT
        if (TestStray > 0) k144 += $" (Mac test SHEPHERD_K144_SPINE_TESTSTRAY={TestStray}: {_testSkipped} join(s) left out at a callback's end{(TestStray == 2 ? $", {_testStrayLeft} stray join(s) left out" : "")})";
#endif
        string alone = $"{_exclJobs} ran alone ({_unknown} of an unknown kind)";
#if !SHEPHERD_EBOOT
        if (TestAlone > 0) alone += $" (of them {_testAlone} made alone by SHEPHERD_K143_SPINE_TESTALONE={TestAlone})";
        if (TestDelayUs > 0) alone += $" (the threads held each job {TestDelayUs} us first: SHEPHERD_K143_SPINE_TESTDELAY)";
        if (TestHold > 0) alone += $" (of them {_testHold} held for a join by SHEPHERD_K143_SPINE_TESTHOLD={TestHold})";
#endif
        string waits = string.Join(", ", Enumerable.Range(0, Workers).Select(k => $"{k + 1}: {_waitOn[k] / f:F1} ms (max {_waitOnMax[k] / f:F2} ms in one join)"));
        return $"[k143] spine: {Workers} engine thread(s) from frame {_bindFrame}: {_jobs} jobs, busy {_busy / f:F0} ms ({per}); up to {_maxInflight} at once; {alone}; {_errors} exception(s);" +
               $" LateUpdate phases that began with a job unfinished: {_framesPending} of {_frames} frames, the last job ran {_tailTicks / f:F1} ms into them in all (max {_tailMax / f:F2} ms: an upper bound of the main thread's wait); " +
               (anyBatch ? $"schedule batch: {_joins} joins ({_joinsAt[JRun]} before another type's callback, {_joinsAt[JUpd]} before an updater's not provably its own skeleton's only, {_joinsAt[JLoop]} at the Update loop's end, {_joinsAt[JOther]} after another callback, {_joinsAt[JSwitch]} at a schedule change, {_joinsAt[JStray]} before an Update callback outside a run with a job pending (0 expected: handed where no join follows)), the main thread waited {_joinTicks / f:F1} ms in them (max {_joinMax / f:F2} ms) and ran {_mainJobs} jobs itself;" +
                        $" jobs a thread held until the main thread joined (a mesh callback / no target): {_heldForJoin}; the joins' waits for a job a thread held: {waits};" + (Prof ? $" the hook before each Update callback (profiler on): {_hookTicks / f:F1} ms over {_hookCalls} calls, of it the updater check {_checkTicks / f:F1} ms over {_checks} calls (its two getters {_getterTicks / f:F1} ms);" : "") + $" skeleton-updater Updates joined first as not provably touching only their own skeleton: {_notPure}; engine callbacks entered inside a run with a job unfinished: {_nested} (joined first; 0 expected); "
                      : "schedule free (the game's own); ") + _retire + ";" + k144.TrimEnd(';');
    }
    // ---------------------------------------------------------------- kit 14.4 cdispatch (appended; read-only: vita/notes/kit14-4-cdispatch.md)
    /// <summary>Kit 14.4 cdispatch: a type the batch schedule names as a skeleton updater (anything else is Role 0: BeforeUpdate only joins what
    /// is pending and ends the run for it).</summary>
    internal static bool K144Named(Type t) => UpdaterNames.Contains(t.FullName ?? t.Name);
    /// <summary>Kit 14.4 cdispatch: the state BeforeUpdate leaves for a Role-0 callback with nothing to join -- bound, on the Update loop's
    /// thread, no run open, no job queued or held. Lifecycle's plain-callback pass skips the hook only where its own bookkeeping proves this;
    /// SHEPHERD_K144_DISPATCH=check evaluates it at every skipped hook.</summary>
    internal static bool K144QuietNow() => Active && !_inRun && !_outer && !_joining && _runInfo == null && _runSet.Count == 0
        && _mainTid == Environment.CurrentManagedThreadId && !PendingNow();
}
