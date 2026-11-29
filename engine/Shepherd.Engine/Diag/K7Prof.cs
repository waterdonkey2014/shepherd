using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Shepherd.Engine.Runtime;
namespace Shepherd.Engine.Diag;

/// <summary>Device kit #7, track measure: the HOT-PATH PROFILER (preloader design section 7: first-call trace + safepoint-free sampling +
/// counters) and the LIVE FRAME TIMELINE (Chrome trace-event JSON, opened on the Mac in chrome://tracing or any trace viewer, no
/// download). Opt-in: <c>SHEPHERD_K7_PROF</c> unset / 0 = off (one static bool test per zone: kit #6's frames and timing).
/// <para><c>SHEPHERD_K7_PROF</c> = a comma list: <c>time</c> (each zone and each behaviour's message timed: calls, inclusive / self ms, max),
/// <c>sample</c> (only an id store per zone change; the host's sampler thread -- the Mac: a managed one -- counts the running id ~1000
/// times a second: the cheapest mode, statistical), <c>calls</c> (the host's first-call trace, prof-calls.tsv), <c>zones</c> (no
/// per-behaviour keys: the least overhead), <c>all</c> / <c>1</c> = time + sample + calls; <c>win=&lt;from&gt;:&lt;to&gt;</c> (frames, m+N
/// allowed) = the frames in it get their own rows ("[window]"). Rows per scene (the active scene at each frame's start), written to
/// &lt;logs&gt;/prof.tsv at every scene change and at the end (vita/tools/prof_rank.py ranks them: the named suspects -- the coroutine
/// scheduler, DOTween, Rewired, the FixedUpdate scripts, A* path requests, the SkeletonUtilityBones -- and the top systems).</para>
/// <para><c>SHEPHERD_K7_TRACE=&lt;from&gt;:&lt;to&gt;[:types]</c>: every zone (and with :types every behaviour message and coroutine step) of
/// those frames as Chrome trace events -- main thread, render thread, the host's GC pauses, frame markers -- to
/// &lt;logs&gt;/trace-f&lt;from&gt;-f&lt;to&gt;.json; buffer SHEPHERD_K7_TRACE_CAP events (default 131072 main + 32768 render thread).</para>
/// <para><c>SHEPHERD_K7_STALL=&lt;KiB&gt;</c> (timing tests only): before each candidate loop in every other frame, a KiB-sized buffer is read
/// through (the caches evicted): the rows "cold" / "warm" of each candidate give its STALL SHARE = 1 - warm / cold (memory-bound loops
/// slow down when cold; compute-bound ones do not) -- the "thread only compute-bound work" measurement.</para>
/// Exclusive attribution: a zone or message started inside another pauses its parent's self time (inclusive = self + children).</summary>
[ProfileOnly]
public static unsafe partial class K7Prof
{
    static readonly string Spec = K7.Master ? Environment.GetEnvironmentVariable("SHEPHERD_K7_PROF") : null;
    static bool Has(string w) { if (Spec == null) return false; foreach (var p in Spec.Split(',')) if (p.Trim() == w) return true; return false; }
    public static readonly bool Timed = Has("time") || Has("all") || Has("1");
    public static readonly bool Sampled = Has("sample") || Has("all") || Has("1");
    /// <summary>Kit #8 speed track (the gameplay engine pass's "&lt;= 64 KiB alloc / frame" target): <c>alloc</c> (with time) adds each zone's and
    /// each behaviour message's own main-thread allocation (GC.GetAllocatedBytesForCurrentThread before / after, children subtracted, as the
    /// self times) -- rows "alloc" in prof.tsv (calls, KiB in the self column). Measurement only.</summary>
    public static readonly bool Allocs = Has("alloc");
    public static readonly bool On = Timed || Sampled || Allocs || TraceSpec() != null || StallSpec() > 0;
    /// <summary>Per-behaviour keys (messages, Start, coroutine steps); not with "zones".</summary>
    public static readonly bool Types = On && !Has("zones");
    /// <summary>Kit 14.1 render: the world pass's sub-zones (ZRWRt .. ZRWDraw), their count rows and the GL backend's static-mesh counts
    /// (GpuMeshStats): on with the profiler; <c>SHEPHERD_K141_ZONES=0</c> = none of them (the profiler's zones exactly as kit 14 had them: the
    /// arm that measures their own cost). Independent of SHEPHERD_K141_RENDER (the rows' OFF arm keeps the sub-zones, to compare the zones).</summary>
    public static readonly bool Sub = On && (Environment.GetEnvironmentVariable("SHEPHERD_K141_ZONES") is not { } sz || sz.Trim() != "0");
    /// <summary>Kit 14.2 menu: the behaviours' Awake / OnEnable / OnDisable messages timed as their own rows ("&lt;type&gt;.Awake" ...), nested where
    /// they run (an Instantiate, a SetActive inside a button handler: a menu's open), with the per-behaviour keys; <c>SHEPHERD_K142_PROFMSG=0</c> =
    /// not timed (the profile's rows as kit 14.1 had them: they are then inside their caller's self time).</summary>
    public static readonly bool LifeMsgsOn = Types && (Environment.GetEnvironmentVariable("SHEPHERD_K142_PROFMSG") is not { } pm || pm.Trim() != "0");
    /// <summary>LifeMsgsOn on the main thread (the profiler's stack is the main thread's; from its first frame on).</summary>
    public static bool LifeMsgs => LifeMsgsOn && Environment.CurrentManagedThreadId == _mainTid;
    static int _mainTid;

    // ---------------------------------------------------------------- ids
    public const int ZFrame = 1, ZInput = 2, ZStarts = 3, ZFixed = 4, ZFixedUpd = 5, ZTriggers = 6, ZCoFixed = 7, ZUpdate = 8, ZCoNext = 9, ZSync = 10,
        ZInvokes = 11, ZVideo = 12, ZAnimator = 13, ZLate = 14, ZDestroy = 15, ZAsync = 16, ZRender = 17, ZRLayout = 18, ZRWorld = 19, ZRPost = 20,
        ZRUi = 21, ZREnd = 22, ZCoEnd = 23, ZEngEnd = 24, ZDiag = 25, ZPresent = 26, ZThrottle = 27, ZOverlay = 28, ZRWaitRt = 29, ZSort = 30, ZGc = 31,
        ZRtJob = 40,
        // kit #13 speed: the layout zone split (nested in ZRLayout: its self time is then only what none of the three covers)
        ZRLRoots = 32, ZRLRects = 33, ZRLWill = 34,
        // kit 14.1 render: the world pass split (nested in ZRWorld; each is one zone per camera pass, or per RUN of lit draws / of owner-local looks
        // draws: a few dozen timestamps a frame, never one per renderer). The walk's per-renderer parts (mask, cull) are counted, not timed: see Count.
        // (40 is ZRtJob, the render thread's: the draw loop is 45.) SHEPHERD_K141_ZONES=0: none of them, nor their counts (see Sub)
        ZRWRt = 35, ZRWSetup = 36, ZRWGroups = 37, ZRWWalk = 38, ZRWSort = 39, ZRWLit = 41, ZRWLooks = 42, ZRWShape = 43, ZRWEnd = 44, ZRWDraw = 45,
        // kit 14.2 menu: an Instantiate (the engine's clone; the clones' Awake / OnEnable rows nested in it with LifeMsgs)
        ZClone = 46,
        // kit 14.2 menu: a pack texture's upload at its first draw (or row A's re-upload): the card read + the GPU copy, wherever it happens (a menu's open)
        ZUpload = 47, ZUploadPx = 48,
        // kit 14.3 prep: a render prep chunk's fork-join (nested in ZRWWalk: the main thread's own range of the chunk + its wait for the workers)
        ZRWPrep = 49,
        // kit 14.4 render: the post zone split (nested in ZRPost; the owner-local post effects push them around their parts; profiler only)
        ZRPSettings = 50, ZRPMask = 51, ZRPGrade = 52, ZRPStylizer = 53, ZRPMaskDecal = 54, ZRPMaskSphere = 55;
    const int FirstType = 64, MaxIds = 64 + 4096, Depth = 64;
    // (everything below is made by Init, at the first zone with the profiler on: off, this class holds only its switches)
    static string[] Names;
    static int _nIds = FirstType;
    static Dictionary<string, int> Ids;
    static bool[] SpineType;
    static readonly string[] PhaseNames = { "FixedUpdate", "Update", "LateUpdate", "Start", "Awake", "OnEnable", "OnDisable" };

    static void InitNames()
    {
        Names = new string[MaxIds]; Ids = new Dictionary<string, int>(); SpineType = new bool[MaxIds]; SpineAlt = new(); UtilAlt = new int[MaxIds];
        string[] z = { "-", "frame (rest of the boot loop)", "input", "Start calls", "fixed step", "FixedUpdate loop", "Triggers2D.Step", "coroutines (WaitForFixedUpdate)",
            "Update loop", "coroutines (next frame)", "SynchronizationContext", "Invoke calls", "video update", "Animator update", "LateUpdate loop", "deferred Destroy",
            "async operations", "render (SceneRenderer.Frame)", "render: layout + canvases", "render: world pass", "render: post + Stylizer", "render: UI canvases",
            "render: end / handoff", "coroutines (end of frame)", "engine end of frame", "diagnostics after the frame", "present", "frame pacing (throttle)",
            "k7 overlay", "render: wait for the render thread", "Active list sort (kit #8 zone)", "GC (the world stopped)" };
        for (int i = 0; i < z.Length; i++) Names[i] = z[i];
        Names[ZRtJob] = "render thread: frame job";
        Names[ZRLRoots] = "render: layout: root canvases placed"; Names[ZRLRects] = "render: layout: rect size messages"; Names[ZRLWill] = "render: layout: willRenderCanvases (uGUI + game)";
        Names[ZRWRt] = "render: world: a target camera's pass (incl.)"; Names[ZRWSetup] = "render: world: camera pass setup"; Names[ZRWGroups] = "render: world: sorting groups stamped";
        Names[ZRWWalk] = "render: world: renderer walk + mask + cull + items"; Names[ZRWSort] = "render: world: sort"; Names[ZRWDraw] = "render: world: draw loop (emit / capture for MT)";
        Names[ZRWLit] = "render: world: lit draws (build + CPU shading)"; Names[ZRWLooks] = "render: world: owner-local looks draws (build + flush)"; Names[ZRWShape] = "render: world: sprite shapes";
        Names[ZRWEnd] = "render: world: pass end";
        Names[ZClone] = "engine: Instantiate (the clone; its Awake / OnEnable nested)";
        Names[ZUpload] = "engine: pack texture upload (card read + GPU copy)";
        Names[ZUploadPx] = "engine: CPU-pixel texture upload (decode / the game's pixels + GPU copy)";
        Names[ZRWPrep] = "render: world: prep chunks (kit 14.3: the main thread's range + its wait for the prep workers; inside the walk)";
        Names[ZRPSettings] = "render: post: the grading effect's settings looked up (kit 14.4: owner-local; inside 'render: post + Stylizer')";
        Names[ZRPMask] = "render: post: the light mask built (kit 14.4: owner-local; its target, clear and draws)";
        Names[ZRPGrade] = "render: post: the grading pass handed over (kit 14.4: owner-local, from EndWorldPass)";
        Names[ZRPStylizer] = "render: post: the Stylizer's settings + pass (kit 14.4: owner-local, from EndWorldPass)";
        Names[ZRPMaskDecal] = "render: post: light mask: decal draws (kit 14.4: inside 'the light mask built')";
        Names[ZRPMaskSphere] = "render: post: light mask: sphere draws (kit 14.4: inside 'the light mask built')";
        for (int i = 0; i < FirstType; i++) Names[i] ??= "zone " + i;
    }

    /// <summary>The id of a behaviour type's message (Lifecycle keeps it per type and phase).</summary>
    public static int TypeId(Type t, int phase)
    {
        if (!_init) Init();
        var n = t.FullName ?? t.Name;
        int id = Id(n + "." + PhaseNames[phase]);
        // (the game updates most skeletons from its SkeletonAnimationLODManager, one per skeleton, not from SkeletonAnimation.Update: Mac intro profile)
        if (n == "Spine.Unity.SkeletonAnimation" || n == "Spine.Unity.SkeletonMecanim" || n == "Spine.Unity.SkeletonGraphic" || n == "SkeletonAnimationLODManager") SpineType[id] = true;
        return id;
    }
    static int Id(string key)
    {
        if (Ids.TryGetValue(key, out var id)) return id;
        if (_nIds >= MaxIds) return MaxIds - 1;
        id = _nIds++; Names[id] = _nIds == MaxIds ? "(more keys than the profiler holds)" : key; Ids[key] = id; return id;
    }
    /// <summary>Review fix (kit #7 measure): a weak table -- an entry lives only as long as its behaviour's record, so a destroyed skeleton
    /// (dungeon enemies, followers spawned and despawned in a long profiled session) is collected as in the unprofiled run; the strong
    /// Dictionary&lt;NMono, int&gt; kept every skeleton the profiler ever saw (NMono holds Managed and its GameObject record). The value: whether
    /// its GameObject carries a SkeletonUtility (one of two shared boxes). (The engine already uses this table type: Icalls/CameraIcalls.cs.)
    /// The "[+SkeletonUtility]" key is per message id (<see cref="UtilAlt"/>): the table used to keep the first message's key, so a skeleton's
    /// LateUpdate was counted under its Update's "[+SkeletonUtility]" key.</summary>
    static System.Runtime.CompilerServices.ConditionalWeakTable<Native.NMono, object> SpineAlt;
    static readonly object Util = true, NoUtil = false;
    /// <summary>Per message id: its "[+SkeletonUtility]" key id (0 = not made yet).</summary>
    static int[] UtilAlt;
    /// <summary>The SkeletonUtilityBone suspect: a Spine skeleton whose GameObject carries a SkeletonUtility gets its own key ("[+SkeletonUtility]"),
    /// so its per-instance time (the bones' DoUpdate runs inside its update events) is told apart from the plain skeletons'.</summary>
    public static int Spine(int id, Native.NMono m)
    {
        if (!SpineType[id]) return id;
        if (!SpineAlt.TryGetValue(m, out var box))
        {
            bool util = false;
            if (m.Go != null) foreach (var c in m.Go.Components) if (c.Managed != null && c.Managed.GetType().Name == "SkeletonUtility") { util = true; break; }
            SpineAlt.Add(m, box = util ? Util : NoUtil);   // (main thread only; not in the table yet: TryGetValue just said so)
        }
        if (!ReferenceEquals(box, Util)) return id;
        int alt = UtilAlt[id];
        if (alt == 0) UtilAlt[id] = alt = Id(Names[id] + " [+SkeletonUtility]");
        return alt;
    }
    /// <summary>A coroutine's key: its owner's type, its method, " [coroutine]".</summary>
    public static int CoId(object owner, string method, object root) =>
        !_init && Init0() ? 0 : Id((owner?.GetType().FullName ?? "?") + "." + (method ?? root?.GetType().Name ?? "?") + " [coroutine]");

    // ---------------------------------------------------------------- the stack (main thread)
    static int[] _stk;
    static long[] _t0, _child;
    static int _sp, _overflow, _unbalanced;
    static long[] _incl, _self, _max; static int[] _calls;
    static long[] _a0, _achild, _aself;   // kit #8 alloc mode
    static int* _slot;           // the profiler block: [1] frame, [2] main id, [3] render id, [16..] main samples by id, [16 + MaxIds ..] render samples, GC ring
    static bool _cold;           // stall mode: this frame's candidates run cold

    public static void Push(int id)
    {
        if (!On) return;
        if (!_init) Init();
        int sp = _sp++;
        if (sp >= Depth) { _overflow++; return; }
        _stk[sp] = id;
        if (_slot != null) _slot[2] = id;
        if (_cold && IsCandidate(id)) Evict();
        if (Timed || _trOn)
        {
            long t = Stopwatch.GetTimestamp(); _t0[sp] = t; _child[sp] = 0;
            if (_trOn) Tr(t, id, true);
        }
        else _child[sp] = 0;
        if (Allocs) { _a0[sp] = GC.GetAllocatedBytesForCurrentThread(); _achild[sp] = 0; }
    }
    public static void Pop()
    {
        if (!On || !_init) return;
        int sp = --_sp;
        if (sp < 0) { _sp = 0; _unbalanced++; return; }
        if (sp >= Depth) return;
        int id = _stk[sp];
        _calls[id]++;
        if (Allocs) { long a = GC.GetAllocatedBytesForCurrentThread() - _a0[sp]; _aself[id] += a - _achild[sp]; if (sp > 0) _achild[sp - 1] += a; }
        if (Timed || _trOn)
        {
            long t = Stopwatch.GetTimestamp();
            if (_trOn) Tr(t, id, false);
            if (Timed)
            {
                long el = t - _t0[sp];
                _incl[id] += el; _self[id] += el - _child[sp]; if (el > _max[id]) _max[id] = el;
                if (sp > 0) _child[sp - 1] += el;
                if (_stall != null && IsCandidate(id)) _fz[id] += el;   // (this frame's time in the candidate; FrameBegin files it by parity)
            }
        }
        if (_slot != null) _slot[2] = sp > 0 ? _stk[sp - 1] : 0;
    }

    // ---------------------------------------------------------------- counters (kit 14.1 render): per-scene sums, "count" rows in prof.tsv
    /// <summary>The world pass's counts (summed over the scene's frames; a row's calls column = the sum, divide by frames): renderers walked in
    /// all camera passes, those in the camera's mask, culled, draw items, lit draws, sprites the owner-local looks took, camera passes, target
    /// cameras' passes. Main thread only; nothing is counted with the profiler off.</summary>
    public const int CWalked = 0, CInMask = 1, CCulled = 2, CItems = 3, CLit = 4, CLooks = 5, CPasses = 6, CRtPasses = 7, CShapes = 8, CNoScene = 9, CInactive = 10, CSwSkipped = 11, CSwUsed = 12, CLitVerts = 13,
        CSubZones = 14, CLitMt = 15, CRtUs = 16 /* kit 14.2 world */,
        CUploads = 17, CUploadKiB = 18, CUploadsPx = 19, CUploadPxKiB = 20 /* kit 14.2 menu */,
        CSyncs = 21, CSyncWaitUs = 22, CSyncRunUs = 23 /* kit 14.2 world (verify round): the MT pipeline's sync points */,   // (kit 14.2 integration: world 15-16 + 21-23, menu 17-20)
        CLitBeginUs = 24, CLitCapUs = 25, CLitGpu = 26 /* kit 14.3 lit: the lit zone's split (SHEPHERD_K143_LITSPLIT=1), the lit draws the GPU shaded */,
        CStartsVisited = 27, CStartsParked = 28 /* kit 14.3 prep (b) */,
        CPrepRecords = 29, CPrepFromSlot = 30, CPrepMain = 31, CPrepRefused = 32, CPrepChunks = 33, CPrepWaitUs = 34 /* kit 14.3 prep (a) */,
        CSpineJobs = 35, CSpineBusyUs = 36, CSpineExcl = 37, CSpineLateFrames = 38, CSpineTailUs = 39 /* kit 14.3 spine (Runtime/K143Spine.cs) */,
        CPrepBlocksW = 40 /* kit 14.3 prep (a) */,
        CSpineJoins = 41, CSpineJoinUs = 42, CSpineMainJobs = 43 /* kit 14.3 spine: the batch schedule */,
        CLitKept = 44, CLitDecided = 45 /* kit 14.4 render: the lit model's answers kept per material / decided (SHEPHERD_K144_LITMEMO) */,
        /* kit 14.4 integration: 46-47 the render track's spare placeholders */
        CCwRecords = 48, CCwHandled = 49, CCwCalls = 50, CCwUs = 51, CCwSortUs = 52, CCwSortCmps = 53 /* kit 14.4 cprep: the native drawing prep */,
        CDispRebuilds = 54, CDispRebuildUs = 55, CDispUpkeepUs = 56 /* kit 14.4 cdispatch: the phase lists (Runtime/Lifecycle.K144.cs) */, NCount = 57;   // (kit 14.3 integration: lit 24-26, prep 27-34 + 40, spine 35-39 + 41-43; kit 14.4 integration: render 44-45, cprep 48-53, cdispatch 54-56; prof.tsv names the rows)
    static readonly string[] CountNames = { "world: renderers walked (all camera passes)", "world: renderers in the camera's mask", "world: culled",
        "world: draw items", "world: lit draws", "world: sprites the owner-local looks drew", "world: camera passes", "world: target cameras' passes", "world: sprite shapes drawn",
        "world: walked, in no scene", "world: walked, inactive in the hierarchy",
        "world: skipped by the walk lists (kit 14.1)", "world: passes that walked a walk list (kit 14.1)", "world: lit vertices shaded (main thread)",
        "world: sub-zones opened (kit 14.1; their cost = 2 timestamps each, SHEPHERD_K141_ZONES=0 = none)",
        "world: lit draws captured for the render thread (kit 14.2: built + shaded there; SHEPHERD_K142_LITMT=0 = none)",
        "render thread: frame jobs' busy time (us; kit 14.2: SHEPHERD_MT_RENDER=1, counted when the next frame joins it)",
        "engine: pack textures uploaded (kit 14.2: first draws + re-uploads)", "engine: pack texture KiB uploaded (kit 14.2)",
        "engine: CPU-pixel textures uploaded (kit 14.2)", "engine: CPU-pixel texture KiB uploaded (RGBA8, kit 14.2)",
        "render: sync points (kit 14.2: texture creations / re-uploads / read-backs / full lists -- each waits for the render thread)",
        "render: main thread's wait at sync points for the render thread's frame job (us; kit 14.2: inside whatever zone was open, not in 'wait for the render thread')",
        "render thread: the commands recorded before a sync point, run while the main thread waits (us; kit 14.2: not in the frame jobs' busy time)",
        "world: lit zone: the lit model's per-draw decision (us; kit 14.3: SHEPHERD_K143_LITSPLIT=1, inside 'render: world: lit draws')",
        "world: lit zone: the captures for the render thread -- texture handle, command, the model's floats, mesh copies (us; kit 14.3: SHEPHERD_K143_LITSPLIT=1, inside 'render: world: lit draws'; the zone's rest = the per-item work between lit draws + 3 timestamps a draw)",
        "render thread: lit draws shaded by the GPU (kit 14.3: SHEPHERD_K143_LITGPU=1; off = none; counted when the next frame joins the job)",
        "Start calls: entries the pass visited (kit 14.3 prep: with SHEPHERD_K143_STARTS=0 every behaviour waiting for its first Start, every frame)",
        "Start calls: behaviours parked, waiting disabled for their first Start (kit 14.3 prep: summed over frames; not visited)",
        "world: records walked through the render prep's chunks (kit 14.3 prep: SHEPHERD_K143_PREP=0 = none)",
        "world: records answered by their prep slot (kit 14.3 prep: read on the prep workers + the main thread, re-checked, applied in order)",
        "world: records the walk read itself (kit 14.3 prep: no answer without a write -- a memo, a lookup, a load, a mesh, a sprite shape)",
        "world: prep slots refused at the re-check (kit 14.3 prep: an input changed by the walk since the read)",
        "world: render prep chunks (kit 14.3 prep: one fork-join each)",
        "world: the main thread's wait for prep blocks still being read (us; kit 14.3 prep: after it has claimed the last block of a chunk)",
        "spine: skeleton jobs run by the engine's threads (kit 14.3: SHEPHERD_K143_SPINE=0 = the game's own thread, none counted)",
        "spine: the skeleton jobs' busy time on the engine's threads (us; kit 14.3)",
        "spine: skeleton jobs run alone (kit 14.3: a skin read on first use, a mesh callback, an unknown kind)",
        "spine: frames whose LateUpdate phase began with a skeleton job unfinished (kit 14.3)",
        "spine: how far into those LateUpdate phases the last job ran (us; kit 14.3: an upper bound of the main thread's wait for the skeletons)",
        "world: prep blocks read by the prep workers (kit 14.3 prep: the rest by the main thread; a block = SHEPHERD_K143_PREP_BLOCK records)",
        "spine: joins (kit 14.3 batch schedule: the skeleton jobs finished before other game code runs)",
        "spine: the main thread's time in those joins (us; kit 14.3 batch: running queued jobs itself + waiting for the threads' last ones)",
        "spine: skeleton jobs the main thread ran while it joined (kit 14.3 batch)",
        "world: lit decisions kept per material -- the lit model's answer given again (kit 14.4 render: SHEPHERD_K144_LITMEMO=0 = none)",
        "world: lit decisions made in full while the row is on (kit 14.4 render: no kept answer, or one of its inputs changed)",
        "(kit 14.4 render: reserved)", "(kit 14.4 render: reserved)",
        "world: walk-list records through the native prep's calls (kit 14.4 cprep: SHEPHERD_K144_CPREP=0 = none)",
        "world: records the native prep read and applied in C (kit 14.4 cprep; the rest: read by the managed walk -- a cache, a memo, a mesh, a sprite shape)",
        "world: native prep calls (kit 14.4 cprep: one per run of records the C code can take)",
        "world: time in the native prep's calls and their reference fix-ups (us; kit 14.4 cprep; inside the walk zone)",
        "world: time in the native sort (us; kit 14.4 cprep; inside the sort zone)",
        "world: the native sort's comparisons (kit 14.4 cprep)",
        "dispatch: phase lists rebuilt from the whole active list (kit 14.4 cdispatch: SHEPHERD_K144_DISPATCH=0 = at every phase snapshot after a change of the active list; on = only after a sort that moved a member)",
        "dispatch: those rebuilds' time (us; kit 14.4 cdispatch: inside the FixedUpdate / Update / LateUpdate loops' self time; 2 timestamps each)",
        "dispatch: the phase lists' upkeep (us; kit 14.4 cdispatch: each enable / removal of an active behaviour + the delegates made at a snapshot, wherever they run; 2 timestamps each; none with SHEPHERD_K144_DISPATCH=0)" };
    static long[] _cnt;
    public static void Count(int c, long v) { if (!Sub) return; if (!_init) Init(); _cnt[c] += v; }
    /// <summary>Kit 14.1 render: a world-pass sub-zone (SHEPHERD_K141_ZONES): opened and counted when <see cref="Sub"/>; SubPop closes it.</summary>
    public static void SubPush(int id) { if (!Sub) return; Push(id); _cnt[CSubZones]++; }
    public static void SubPop() { if (Sub) Pop(); }

    /// <summary>Kit 14.1 render: the zone stack's depth, and the zones an exception went past closed back to it (a caught exception inside nested
    /// sub-zones: the parent zone's Pop then closes the parent, not a child). Only sub-zones are ever open there: nothing with them off.</summary>
    public static int StackDepth => _sp;
    public static void UnwindTo(int depth) { if (!Sub || !_init) return; while (_sp > depth) Pop(); }

    // ---------------------------------------------------------------- the render thread (Render/MtRender.cs: one zone per frame job)
    public static void RtBegin() { if (!On || !_init) return; if (_slot != null) _slot[3] = ZRtJob; if (_trOn) TrRt(Stopwatch.GetTimestamp(), true); }
    public static void RtEnd() { if (!On || !_init) return; if (_slot != null) _slot[3] = 0; if (_trOn) TrRt(Stopwatch.GetTimestamp(), false); }

    // ---------------------------------------------------------------- frames and scenes
    static string _scene; static int _sceneFrames, _sceneFrom, _maxFrameN;
    static long _sceneWall, _maxFrame, _frameT, _alloc0; static double _sceneGc;
    static int[] _sample0;   // the sample counts at the scene's start
    static StringBuilder Out;
    static bool _init;

    static bool Init0() { Init(); return false; }
    static void Init()
    {
        _init = true;
        InitNames(); Out = K15 ? new StringBuilder(K15Chunk) : new StringBuilder();
        _stk = new int[Depth]; _t0 = new long[Depth]; _child = new long[Depth];
        _incl = new long[MaxIds]; _self = new long[MaxIds]; _max = new long[MaxIds]; _calls = new int[MaxIds]; _cnt = new long[NCount];
        if (Allocs) { _a0 = new long[Depth]; _achild = new long[Depth]; _aself = new long[MaxIds]; }
        foreach (var p in (Spec ?? "").Split(','))
        {
            var q = p.Trim(); if (!q.StartsWith("win=")) continue;
            if (K142Wins.Parse(q.Substring(4))) continue;   // kit 14.2 menu: an anchored window (scene: / log: / @Screen) or a second, third ... window
            var ab = q.Substring(4).Split(':');
            if (ab.Length == 2 && MenuClock.Parse(ab[0], out var a) && MenuClock.Parse(ab[1], out var b)) { WinFromSet = a; WinToSet = b; WinSet = true; }
        }
        if (Sampled)
        {
            if (VitaHost.On) _slot = (int*)K7.HostPtr(1);
            if (_slot == null)
            {   // the Mac (or a host without the block): our own block and a managed sampler thread (it only reads the ids)
                _slot = (int*)Marshal.AllocHGlobal(4 * (16 + MaxIds + 64 + 512)); new Span<int>(_slot, 16 + MaxIds + 64 + 512).Clear();
                var th = new Thread(MacSampler) { IsBackground = true, Name = "k7-sampler" }; th.Start();
            }
            else K7.Host(1, 0);   // the host starts its sampler thread
            _sample0 = new int[MaxIds + 64 + 2];
        }
        else if (VitaHost.On) _slot = (int*)K7.HostPtr(1);   // (the GC ring for the trace)
        InitTrace(); InitStall();
        Log.Info("[k7] hot-path profiler ON: " + (Timed ? "timed" : "") + (Timed && Sampled ? " + " : "") + (Sampled ? "sampled" : "") + (!Timed && !Sampled ? "calls counted" : "") + (Types ? ", per behaviour" : ", zones only") +
                 (WinSet ? ", window " + WinFromSet + ".." + WinToSet : "") + K142Wins.Describe() + (TraceSpec() != null ? ", Chrome trace " + TraceSpec() : "") + (_stall != null ? ", stall share (" + _stall.Length / 1024 + " KiB eviction)" : "") +
                 " (SHEPHERD_K7_PROF=" + Spec + "; rows -> prof.tsv)");
    }
    static MenuClock.At WinFromSet, WinToSet; static bool WinSet;

    static void MacSampler()
    {
        while (true)
        {
            Thread.Sleep(1);
            int z = _slot[2], r = _slot[3];
            if ((uint)z < MaxIds) _slot[16 + z]++;
            if ((uint)r < 64) _slot[16 + MaxIds + r]++;
            _slot[5]++;
        }
    }

    /// <summary>K7.FrameBegin: the previous frame closes (its zone), the scene key, the trace / stall windows, the next frame opens.</summary>
    public static void FrameBegin(int frame, long now)
    {
        if (!_init) Init();
        _mainTid = Environment.CurrentManagedThreadId; _curFrame = frame;   // (kit 14.2 menu: LifeMsgs times the main thread's messages only; the anchored windows' frame)
        if (_sp > 1) { _unbalanced++; while (_sp > 1) Pop(); }   // (an exception went past a zone: unwound here)
        if (_sp == 1) Pop();                                      // the previous frame
        if (_frameT != 0) { long d = now - _frameT; _sceneWall += d; _sceneFrames++; _sceneGc += SimStats.LastGcMs; if (d > _maxFrame) { _maxFrame = d; _maxFrameN = frame - 1; } }
        _frameT = now;
        var key = SceneKey(frame);
        if (key != _scene) { if (_scene != null) Flush(frame - 1); _scene = key; _sceneFrom = frame; Snapshot(); }
        if (_slot != null) _slot[1] = frame;
        TraceFrame(frame);
        if (_stall != null) StallFrame();
        _cold = _stall != null && (frame & 1) == 1;
        Push(ZFrame);
    }

    static string SceneKey(int frame)
    {
        var n = Scenes.All.TryGetValue(Scenes.ActiveHandle, out var s) ? s.Name : "?";
        string old = WinSet && frame >= WinFromSet.Frame && frame <= WinToSet.Frame ? "[window " + WinFromSet + ".." + WinToSet + "] " + n : null;
        if (K142Wins.Any) return K142Wins.Key(frame, n, old) ?? n;   // kit 14.2 menu: the anchored / extra windows see every frame's scene; the first listed window wins (none: one bool test)
        return old ?? n;
    }

    static void Snapshot()
    {
        Array.Clear(_incl); Array.Clear(_self); Array.Clear(_max); Array.Clear(_calls); if (_aself != null) Array.Clear(_aself);
        Array.Clear(_cnt); GpuMeshStats.Mark();
        if (_stall != null) for (int i = 0; i < Cand.Length; i++) { _coldL[i].Clear(); _warmL[i].Clear(); }
        _sceneWall = 0; _sceneFrames = 0; _sceneGc = 0; _maxFrame = 0; _alloc0 = GC.GetAllocatedBytesForCurrentThread();
        if (_sample0 != null && _slot != null) { for (int i = 0; i < MaxIds + 64; i++) _sample0[i] = _slot[16 + i]; _sample0[MaxIds + 64] = _slot[5]; _sample0[MaxIds + 65] = _slot[6]; }
    }

    static string Ms(long t) => (t * 1000.0 / Stopwatch.Frequency).ToString("F3");

    /// <summary>The scene's rows into prof.tsv (rewritten whole: a crash keeps every scene that ended before it).</summary>
    static void Flush(int lastFrame)
    {
        try { FlushCore(lastFrame); }
        catch (OutOfMemoryException) { if (!SimStats.K15) throw; K15Fail(null); K15Close(); SimStats.EndRefused("the profiler's rows of scene '" + _scene + "' (prof.tsv)"); }
    }
    // ---- kit 15 memdive ("End-of-run reports never run out of memory"; SHEPHERD_K15_REPORTS=1|0, default ON, 0 = kit 14.4): prof.tsv is APPENDED
    // scene by scene through one small scratch builder instead of being kept whole in a builder for the session and rewritten at every scene's
    // end. Kit 14.4 kept the whole file in memory (2 bytes a character, in 16,000-byte chunks = large objects), and the chunk the last
    // scene's rows needed was an allocation that ended a device session with an unhandled OutOfMemoryException. The file's bytes are the
    // same (the header once, then each scene's rows in order; a crash keeps every scene that ended before it, as before). The scratch never
    // grows past its first chunk: it is drained to the file whenever it holds 1,024 characters (one row is a few hundred at most). ----
#if SHEPHERD_EBOOT
    internal const bool K15 = true;   // (the eboots carry the appending path only: the same bytes -- the Mac's SHEPHERD_K15_REPORTS=check arm compares; code room)
#else
    internal static readonly bool K15 = Environment.GetEnvironmentVariable("SHEPHERD_K15_REPORTS") != "0";
#endif
    const int K15Chunk = 3900, K15Slice = 1300;   // (3,900 chars = 7.8 KB and 3,903 bytes: small objects)
#if !SHEPHERD_EBOOT
    static readonly StringBuilder _k15old = SimStats.K15Check ? new StringBuilder() : null;
#endif
    static FileStream _k15fs; static bool _k15hdr; static char[] _k15cb; static byte[] _k15bb; static UTF8Encoding _k15enc;
    // (kit 15 memdive, verify round: a card that refuses the open or a write is the scene's "[k7] prof.tsv not written" warning, as kit 14.4's
    // try { WriteOut } catch (Exception) { Log.Warn } made it -- never an exception into the frame loop, never a stream left open. The scene's
    // rows written so far are cut off again (the file ends on a whole row) and a header not yet on the card is written with the next scene.
    // Plain catch clauses, as kit 14.4's: an exception FILTER (catch ... when) takes the whole method out of LLVM into Mono's own backend,
    // ~2-3x the code -- K15Open, K15Drain and FlushCore cost 3.8 KB more that way in the first build of this round.)
    static long _k15at; static string _k15err;
    static void K15Open()
    {
        _k15enc ??= new UTF8Encoding(false, true); _k15cb ??= new char[K15Slice]; _k15bb ??= new byte[_k15enc.GetMaxByteCount(K15Slice)];
        _k15err = null;
        try { _k15fs = new FileStream(Path.Combine(Program.LogDir, "prof.tsv"), _k15hdr ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.Read, 4096); _k15at = _k15fs.Position; }
        catch (Exception e) { K15Fail(e); }
    }
    /// <summary>The scene's write failed (an I/O error, or no room: null): what it wrote is cut off, the stream closed; later drains only empty the scratch.</summary>
    static void K15Fail(Exception e)
    {
        if (e != null) _k15err ??= e.GetBaseException().Message;
        var fs = _k15fs; _k15fs = null;
        if (fs != null) { try { fs.SetLength(_k15at); } catch (Exception) { } try { fs.Dispose(); } catch (Exception) { } }
    }
    static void K15Close() { try { _k15fs?.Dispose(); } catch (Exception) { } _k15fs = null; Out.Length = 0; }
    /// <summary>The scratch's characters to the file (as WriteOut slices them: a surrogate pair is never split), the scratch emptied.</summary>
    static void K15Drain()
    {
        if (_k15fs != null)
            try
            {
                for (int i = 0; i < Out.Length; )
                {
                    int n = Math.Min(_k15cb.Length, Out.Length - i);
                    Out.CopyTo(i, _k15cb, 0, n);
                    if (n > 1 && i + n < Out.Length && char.IsHighSurrogate(_k15cb[n - 1])) n--;
                    _k15fs.Write(_k15bb, 0, _k15enc.GetBytes(_k15cb, 0, n, _k15bb, 0));
                    i += n;
                }
            }
            catch (Exception e) { K15Fail(e); }
#if !SHEPHERD_EBOOT
        _k15old?.Append(Out);   // (SHEPHERD_K15_REPORTS=check: what kit 14.4's whole-file builder would hold)
#endif
        Out.Length = 0;
    }
    /// <summary>After a row: drained once the scratch holds 1,024 characters (kit 14.4's path: nothing).</summary>
    static void D() { if (K15 && Out.Length >= 1024) K15Drain(); }
    static void FlushCore(int lastFrame)
    {
        if (K15) K15Open();
        if (K15 ? !_k15hdr : Out.Length == 0)
            Out.Append("# Shepherd hot-path profile (kit #7, Diag/K7Prof.cs): SHEPHERD_K7_PROF=").Append(Spec).Append("; ").Append(VitaHost.On ? "Vita host" : "no Vita host").Append(", ")
               .Append(Time.Wall ? "play clock" : "frame clock").Append("; times in ms (exclusive: self = incl - nested zones / messages); samples ~1/ms\n")
               .Append("scene\tframes\tkind\tname\tcalls\tincl_ms\tself_ms\tmax_ms\tsamples\n");
        D();
        string sc = _scene.Replace('\t', ' ');
        int nS = 0, gcS = 0, totS = 0;
        if (_sample0 != null && _slot != null) { totS = _slot[5] - _sample0[MaxIds + 64]; gcS = _slot[6] - _sample0[MaxIds + 65]; }
        Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tscene\tf").Append(_sceneFrom).Append("-f").Append(lastFrame).Append("\t0\t").Append(Ms(_sceneWall)).Append('\t')
           .Append(_sceneGc.ToString("F3")).Append('\t').Append(Ms(_maxFrame)).Append('\t').Append(totS).Append('\n');
        Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tcount\tmain-thread allocation (KiB)\t0\t").Append((GC.GetAllocatedBytesForCurrentThread() - _alloc0) >> 10).Append("\t0\t0\t0\n");
        Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tcount\tlongest frame f").Append(_maxFrameN).Append("\t0\t").Append(Ms(_maxFrame)).Append("\t0\t0\t0\n");
        D(); Census(sc); D();
        for (int c = 0; c < NCount; c++) if (_cnt[c] != 0) { Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tcount\t").Append(CountNames[c]).Append('\t').Append(_cnt[c]).Append("\t0\t0\t0\t0\n"); D(); }
        GpuMeshStats.Rows(Out, sc, _sceneFrames); D();
        for (int id = 1; id < _nIds; id++)
        {
            int smp = _sample0 != null && _slot != null ? _slot[16 + id] - _sample0[id] : 0;
            if (_calls[id] == 0 && smp == 0) continue;
            nS += smp; D();
            Out.Append(sc).Append('\t').Append(_sceneFrames).Append('\t').Append(id < FirstType ? "zone" : Names[id].EndsWith(" [coroutine]") ? "coro" : "type").Append('\t')
               .Append(Names[id]).Append('\t').Append(_calls[id]).Append('\t').Append(Ms(_incl[id])).Append('\t').Append(Ms(_self[id])).Append('\t').Append(Ms(_max[id])).Append('\t').Append(smp).Append('\n');
            if (_aself != null && _aself[id] != 0)   // kit #8 alloc mode: the id's own allocation (KiB in the self column)
                Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\talloc\t").Append(Names[id]).Append('\t').Append(_calls[id]).Append("\t0\t").Append(_aself[id] >> 10).Append("\t0\t0\n");
            int ci = _stall != null ? Array.IndexOf(Cand, id) : -1;
            if (ci >= 0 && _coldL[ci].Count > 0 && _warmL[ci].Count > 0)   // medians of the frames' times, cold (evicted first) vs warm; calls = frames
                Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tstall\t").Append(Names[id]).Append('\t').Append(_coldL[ci].Count + _warmL[ci].Count).Append('\t')
                   .Append(Ms(Median(_coldL[ci]))).Append('\t').Append(Ms(Median(_warmL[ci]))).Append("\t0\t0\n");
        }
        if (_sample0 != null && _slot != null)
        {
            Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tsample\tGC (the world stopped)\t0\t0\t0\t0\t").Append(gcS).Append('\n');
            int rt = _slot[16 + MaxIds + ZRtJob] - _sample0[MaxIds + ZRtJob], rtAll = 0;
            for (int i = 0; i < 64; i++) rtAll += _slot[16 + MaxIds + i] - _sample0[MaxIds + i];
            Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tsample\trender thread: frame job (of all its samples)\t").Append(rtAll).Append("\t0\t0\t0\t").Append(rt).Append('\n');
        }
        if (_overflow + _unbalanced > 0) Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tcount\tzone stack overflow / unbalanced (unwound)\t").Append(_overflow).Append("\t0\t0\t0\t").Append(_unbalanced).Append('\n');
        if (K15)
        {
            K15Drain();
            if (_k15fs != null) try { _k15fs.Flush(); } catch (Exception e) { K15Fail(e); }   // (the last bytes: a refusal here is this scene's too)
            if (_k15err == null) _k15hdr = true; else Log.Warn("[k7] prof.tsv not written: " + _k15err);   // (the header is on the card once a scene was written whole)
            K15Close();
            // (check: kit 14.4 wrote the whole builder with UTF8Encoding(false, true); the appended file must hold exactly those bytes)
#if !SHEPHERD_EBOOT
            if (_k15old != null && _k15err == null) SimStats.CheckLine("prof.tsv after scene '" + _scene + "'", _k15old.ToString(), File.ReadAllText(Path.Combine(Program.LogDir, "prof.tsv"), new UTF8Encoding(false, true)));
#endif
        }
#if !SHEPHERD_EBOOT
        else
        try { WriteOut(Path.Combine(Program.LogDir, "prof.tsv")); } catch (Exception e) { Log.Warn("[k7] prof.tsv not written: " + e.GetBaseException().Message); }
#endif
        Log.Info("[k7] profile: scene '" + _scene + "' f" + _sceneFrom + "-f" + lastFrame + " (" + _sceneFrames + " frames, " + Ms(_sceneWall) + " ms) -> prof.tsv");
    }

#if !SHEPHERD_EBOOT
    /// <summary>Kit 14.2 integration: prof.tsv written from the builder in slices of 2,048 chars (UTF-8 without a BOM, refusing a lone surrogate as it did: the bytes File.WriteAllText wrote
    /// from Out.ToString()), never as one string. The whole file as one string is a large object (2 bytes a char: ~0.5-0.7 MiB for a walk's profile),
    /// and at the walk's end the shared pool could not give the new 1 MiB large-object section it asked for (VLX, the profiled walk + fight at the
    /// device partitions: an OutOfMemoryException at the last frame, the memory guard's red END, prof.tsv not written). Each slice and its byte buffer
    /// are small objects; a surrogate pair is never split between two slices, so the bytes are the whole string's.</summary>
    static void WriteOut(string path)
    {
        var enc = new UTF8Encoding(false, true); var cb = new char[2048]; var bb = new byte[enc.GetMaxByteCount(cb.Length)];
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096);
        for (int i = 0; i < Out.Length; )
        {
            int n = Math.Min(cb.Length, Out.Length - i);
            Out.CopyTo(i, cb, 0, n);
            if (n > 1 && i + n < Out.Length && char.IsHighSurrogate(cb[n - 1])) n--;   // the pair's low half starts the next slice with it
            fs.Write(bb, 0, enc.GetBytes(cb, 0, n, bb, 0));
            i += n;
        }
    }
#endif

    /// <summary>The named suspects' populations at the scene's end: the active behaviours of the types that matter, the coroutines.</summary>
    static void Census(string sc)
    {
        int bones = 0, utils = 0, skel = 0, astar = 0, seek = 0, tw = 0, rew = 0;
        foreach (var m in Lifecycle.Active)
        {
            var n = m.Managed?.GetType().FullName; if (n == null) continue;
            if (n == "Spine.Unity.SkeletonUtilityBone") bones++; else if (n == "Spine.Unity.SkeletonUtility") utils++;
            else if (n.StartsWith("Spine.Unity.Skeleton")) skel++; else if (n.StartsWith("Pathfinding.")) { if (n == "Pathfinding.Seeker") seek++; else astar++; }
            else if (n.StartsWith("DG.Tweening.")) tw++; else if (n.StartsWith("Rewired.")) rew++;
        }
        void C(string what, int v) => Out.Append(sc).Append('\t').Append(_sceneFrames).Append("\tcount\t").Append(what).Append('\t').Append(v).Append("\t0\t0\t0\t0\n");
        C("active behaviours", Lifecycle.Active.Count); C("coroutines running", Coroutines.Count); C("SkeletonUtilityBone (active)", bones); C("SkeletonUtility (active)", utils);
        C("other Spine.Unity.Skeleton* (active)", skel); C("Pathfinding.* (active, not Seeker)", astar); C("Pathfinding.Seeker (active)", seek); C("DG.Tweening.* (active)", tw); C("Rewired.* (active)", rew);
    }

    public static void End()
    {
        if (!_init) return;
        while (_sp > 0) Pop();
        if (_scene != null) Flush(Time.FrameCount);
        if (K142Wins.Any) K142Wins.EndLines();   // kit 14.2 menu: each window's anchor, or "never came"
        if (_trCap > 0 && !_trWritten && _tn > 0) WriteTrace("the run ended inside the window");
    }

    // ---------------------------------------------------------------- the Chrome trace (SHEPHERD_K7_TRACE)
    static string TraceSpec() => K7.Master ? Environment.GetEnvironmentVariable("SHEPHERD_K7_TRACE") is { Length: > 0 } t && t != "0" ? t : null : null;
    static MenuClock.At _trFrom, _trTo; static bool _trTypes, _trOn, _trWritten;
    static int _trCap, _tn, _rtCap; static volatile int _rn;
    static long[] _tts, _rts; static int[] _tev; static byte[] _rev;
    static void InitTrace()
    {
        var t = TraceSpec(); if (t == null) return;
        var p = t.Split(':');
        if (p.Length < 2 || !MenuClock.Parse(p[0], out _trFrom) || !MenuClock.Parse(p[1], out _trTo)) { Log.Warn("[k7] SHEPHERD_K7_TRACE=" + t + ": want <from>:<to>[:types]"); return; }
        _trTypes = p.Length > 2 && p[2] == "types";
        _trCap = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K7_TRACE_CAP"), out var c) && c > 1000 ? c : 131072; _rtCap = Math.Max(4096, _trCap / 4);
        _tts = new long[_trCap]; _tev = new int[_trCap]; _rts = new long[_rtCap]; _rev = new byte[_rtCap];
    }
    static void TraceFrame(int frame)
    {
        if (_trCap == 0 || _trWritten) return;
        bool inWin = frame >= _trFrom.Frame && frame <= _trTo.Frame;
        if (inWin)
        {   // a frame marker (instant event)
            _trOn = true;
            if (_tn < _trCap) { _tts[_tn] = Stopwatch.GetTimestamp(); _tev[_tn++] = Marker | frame; }
        }
        else if (_trOn) { _trOn = false; WriteTrace("window end"); }
    }
    const int Marker = 0x40000000;   // _tev: a begin = the id, an end = id | int.MinValue, a frame marker = Marker | frame
    static void Tr(long t, int id, bool begin)
    {
        if (!_trTypes && id >= FirstType) return;
        if (_tn >= _trCap) { _trOn = false; WriteTrace("buffer full (SHEPHERD_K7_TRACE_CAP)"); return; }
        _tts[_tn] = t; _tev[_tn++] = begin ? id : id | int.MinValue;
    }
    /// <summary>The render thread's event. Review fix (kit #7 measure): the arrays are read once into locals -- WriteTrace on the main thread
    /// ends the window and drops them (null) while this thread may be past its _trOn test; a local keeps the array it holds alive and its
    /// stores harmless (nobody reads them any more) instead of a NullReferenceException on the render thread (RtBegin / RtEnd sit outside
    /// the frame job's try: it would have ended the run).</summary>
    static void TrRt(long t, bool begin)
    {
        var ts = Volatile.Read(ref _rts); var ev = Volatile.Read(ref _rev);
        int n = _rn;
        if (ts == null || ev == null || (uint)n >= (uint)ts.Length || (uint)n >= (uint)ev.Length) return;
        ts[n] = t; ev[n] = (byte)(begin ? 1 : 0); _rn = n + 1;
    }

    static void WriteTrace(string why)
    {
        _trWritten = true; _trOn = false;
        var path = Path.Combine(Program.LogDir, "trace-f" + _trFrom.Frame + "-f" + _trTo.Frame + ".json");
        try
        {
            double us(long x) => x * 1e6 / Stopwatch.Frequency;
            long t0 = _tn > 0 ? _tts[0] : 0, tEnd = _tn > 0 ? _tts[_tn - 1] : 0;
            using var w = new StreamWriter(path, false, new UTF8Encoding(false), 65536);
            w.Write("{\"displayTimeUnit\":\"ms\",\"otherData\":{\"source\":\"Shepherd kit #7 Diag/K7Prof.cs\",\"why\":\"" + why + "\"},\"traceEvents\":[\n");
            w.Write("{\"name\":\"process_name\",\"ph\":\"M\",\"pid\":1,\"args\":{\"name\":\"Shepherd\"}},{\"name\":\"thread_name\",\"ph\":\"M\",\"pid\":1,\"tid\":1,\"args\":{\"name\":\"main (game + render prep)\"}},");
            w.Write("{\"name\":\"thread_name\",\"ph\":\"M\",\"pid\":1,\"tid\":2,\"args\":{\"name\":\"render thread\"}},{\"name\":\"thread_name\",\"ph\":\"M\",\"pid\":1,\"tid\":3,\"args\":{\"name\":\"GC (world stopped)\"}}");
            for (int i = 0; i < _tn; i++)
            {
                int e = _tev[i]; string ts = us(_tts[i] - t0).ToString("F1");
                if (e >= 0 && (e & Marker) != 0) { w.Write(",\n{\"name\":\"f" + (e & ~Marker) + "\",\"ph\":\"i\",\"s\":\"t\",\"pid\":1,\"tid\":1,\"ts\":" + ts + "}"); continue; }
                int id = e & int.MaxValue;
                w.Write(",\n{\"name\":\"" + Esc(Names[id]) + "\",\"ph\":\"" + (e >= 0 ? "B" : "E") + "\",\"pid\":1,\"tid\":1,\"ts\":" + ts + "}");
            }
            int rn = _rn;
            for (int i = 0; i < rn; i++)
                if (_rts[i] >= t0 && _rts[i] <= tEnd + Stopwatch.Frequency) w.Write(",\n{\"name\":\"" + Names[ZRtJob] + "\",\"ph\":\"" + (_rev[i] == 1 ? "B" : "E") + "\",\"pid\":1,\"tid\":2,\"ts\":" + us(_rts[i] - t0).ToString("F1") + "}");
            if (VitaHost.On && _slot != null)
            {   // the host's GC ring (process time in us = Stopwatch / 1000 on the Vita)
                long t0us = (long)us(t0), tEus = (long)us(tEnd);
                for (int i = 0; i < 256; i++)
                {
                    uint st = (uint)_slot[16 + MaxIds + 64 + 2 * i]; int d = _slot[16 + MaxIds + 64 + 2 * i + 1];
                    if (d <= 0) continue;
                    long s = (t0us & ~0xffffffffL) | st; if (s < t0us - 0x80000000L) s += 0x100000000L;
                    if (s < t0us || s > tEus) continue;
                    w.Write(",\n{\"name\":\"GC pause\",\"ph\":\"X\",\"pid\":1,\"tid\":3,\"ts\":" + (s - t0us) + ",\"dur\":" + d + "}");
                }
            }
            w.Write("\n]}\n");
            Log.Info("[k7] Chrome trace: " + _tn + " main-thread events, " + rn + " render-thread events (" + why + ") -> " + path + " (chrome://tracing: Load)");
        }
        catch (Exception e) { Log.Warn("[k7] trace not written: " + e.GetBaseException().Message); }
        _rtCap = 0; _tts = null; _tev = null; Volatile.Write(ref _rts, null); Volatile.Write(ref _rev, null); _trCap = 0;   // (TrRt: its own locals, see there)
    }
    static string Esc(string s) => s.IndexOf('"') < 0 && s.IndexOf('\\') < 0 ? s : s.Replace("\\", "\\\\").Replace("\"", "\\\"");

    // ---------------------------------------------------------------- stall share (SHEPHERD_K7_STALL)
    static int StallSpec() => K7.Master && int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K7_STALL"), out var k) && k > 0 ? k : 0;
    static byte[] _stall; static long[] _fz; static List<long>[] _coldL, _warmL; static int _sink;
    /// <summary>The candidate loops: the zones that walk the scene's records every frame.</summary>
    static readonly int[] Cand = { ZUpdate, ZLate, ZFixedUpd, ZCoNext, ZAnimator, ZRLayout, ZRWorld, ZRUi };
    static void InitStall()
    {
        int k = StallSpec(); if (k <= 0) return;
        if (!Timed) { Log.Warn("[k7] SHEPHERD_K7_STALL needs SHEPHERD_K7_PROF=time"); return; }
        _stall = new byte[k * 1024]; _fz = new long[FirstType]; _coldL = new List<long>[Cand.Length]; _warmL = new List<long>[Cand.Length];
        for (int i = 0; i < Cand.Length; i++) { _coldL[i] = new List<long>(); _warmL[i] = new List<long>(); }
    }
    static bool IsCandidate(int id) => id < FirstType && Array.IndexOf(Cand, id) >= 0;
    /// <summary>The frame that just ended: each candidate's time into its parity's list (odd frames ran it cold).</summary>
    static void StallFrame()
    {
        for (int i = 0; i < Cand.Length; i++) { long t = _fz[Cand[i]]; if (t > 0) (_cold ? _coldL[i] : _warmL[i]).Add(t); _fz[Cand[i]] = 0; }
    }
    static long Median(List<long> l) { var a = l.ToArray(); Array.Sort(a); return a[a.Length / 2]; }
    static void Evict() { var b = _stall; int s = 0; for (int i = 0; i < b.Length; i += 32) { s += b[i]; b[i] = (byte)s; } _sink += s; }
}

/// <summary>Kit 14.1 render: the GL backend's static-mesh path (IGpuMesh) counted -- draws, buffer lookups and the entries each walked, the table's
/// largest size, buffers made / freed and the bytes uploaded, the lookups' time. Written by the thread that runs the backend (the render thread
/// under SHEPHERD_MT_RENDER=1), read by the profiler at a scene's rows (a stale read is a few draws off); nothing is counted with the profiler off.</summary>
[ProfileOnly]
public static class GpuMeshStats
{
    public static readonly bool On = K7Prof.Sub, Timed = K7Prof.Sub && K7Prof.Timed;   // (SHEPHERD_K141_ZONES=0: not counted)
    public static long Draws, Lookups, Scanned, Made, Freed, Bytes, Ticks, Updated; public static int Max, Live;
    static long _d, _l, _s, _m, _f, _b, _t, _u;
    internal static void Mark() { _d = Draws; _l = Lookups; _s = Scanned; _m = Made; _f = Freed; _b = Bytes; _t = Ticks; _u = Updated; Max = Live; }
    internal static void Rows(StringBuilder o, string sc, int frames)
    {
        if (Draws == _d && Made == _m && Freed == _f && Lookups == _l) return;
        void C(string what, long v, string ms = "0") => o.Append(sc).Append('\t').Append(frames).Append("\tcount\t").Append(what).Append('\t').Append(v).Append('\t').Append(ms).Append("\t0\t0\t0\n");
        C("gl: static mesh draws", Draws - _d); C("gl: static mesh lookups (incl_ms = their time)", Lookups - _l, (( Ticks - _t) * 1000.0 / Stopwatch.Frequency).ToString("F3"));
        C("gl: static mesh table entries walked", Scanned - _s); C("gl: static mesh table, largest", Max); C("gl: static mesh table, now", Live);
        C("gl: static buffers made", Made - _m); C("gl: static buffers freed", Freed - _f); C("gl: static buffers re-filled in place", Updated - _u); C("gl: static buffer KiB uploaded", (Bytes - _b) >> 10);
    }
}
