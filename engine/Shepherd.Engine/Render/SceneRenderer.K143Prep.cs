using System.Runtime.CompilerServices;
using Shepherd.Engine.Native;
using UnityEngine;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.3 prep, row (a) (vita/notes/kit14-3-prep.md): the world pass's renderer walk read on the spare cores.
///
/// The walk (DrawWorld: every world renderer of the pass, its GameObject's scene / activeness / layer, the property-bag reads the world-pass cache
/// keeps, the sprite and material records, the texture's state, the world matrix, the frustum test, the sort keys) ran on the main thread, one
/// renderer after another (the device's intro room: 30.3 ms a frame, kit 14.2 STEP 1). Now the walk's records go in chunks of
/// <see cref="K143Prep.Chunk"/>; each chunk is first READ by fork-join jobs over contiguous ranges of it -- the prep workers and the main thread,
/// each writing only its own slots -- and then walked by the main thread in order, as before, every record taking its slot's answer when the slot
/// can still be trusted and reading the record itself otherwise.
///
/// Exactness. A slot holds what the walk's reads would give, read WITHOUT any write (no memo stamped, no cache filled, no record looked up, no
/// texture touched): a record whose reads would write anything (a world matrix or a stamp not memoized yet, a bag read not cached, a LazyRef, a
/// texture not loaded, a sprite's geometry or bounds not built, a mesh, a sprite shape -- game code --) gets no answer and the main thread reads it
/// as before, at its place. A slot's answer is used only after the main thread, at the record's place in the walk, has re-checked every input it
/// came from that the walk so far could have changed: the record alive, its GameObject and its transform record, the scene, the activeInHierarchy stamp and the hierarchy
/// epoch, the layer, the bag's version, the sprite / material / texture records still bound, the texture loaded, the geometry and its bounds the
/// same, the transform write counter unchanged (no transform's own state or parent link written since the read: the world matrix and the position
/// are then what the getters return), the sorting-layer function / count unchanged. The walk then does exactly what it did with the answer -- the
/// walk lists' adds, the counters, the sequence number, the SortingGroup's first sequence, the cull count, the item -- in the same order. The skipped
/// writes are memo stamps of unchanged values (no clock value is handed out by a read of an unchanged chain), so every later read returns the same.
/// Nothing in the workers allocates; the slots are kept between chunks.
///
/// SHEPHERD_K143_PREP=0 = the walk as before. =check: the slots are made and re-checked as ON and the ON arm's apply (PrepApply: the walk lists'
/// adds, the counters, the sequence number, the SortingGroup first-sequence stamps, the cull count, the item) runs on copies of the walk's state;
/// what it did is recorded and undone, the walk then reads the record itself as before, and the two are compared (the counters' steps, the walk
/// lists' adds, the stamps, the item's fields bit for bit). SHEPHERD_K143_PREP_WORKERS=0..3 (default 2; 0 = the reads on the main thread only: the
/// logic without threads), SHEPHERD_K143_PREP_CHUNK=32..4096 (default 256). Mac tests: =negctl flips a bit of every 64th kept sprite's sort depth
/// in the apply (the gates must FAIL; =checkneg = =check with that flip: the check must count differences); SHEPHERD_K143_PREP_POKE=&lt;n&gt; writes
/// a later record's bag / transform / activeness / layer at every n-th record of the walk in either arm (ON must stay = OFF; =negstale, the
/// re-checks skipped, must differ); SHEPHERD_K143_PREP_FAILSTART=1 makes the pool's second worker fail to start (the FAIL line, the chunks on the
/// main thread, the first worker leaving its loop).</summary>
[ProfileOnly]
public static class K143Prep
{
    public static readonly string Mode = Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP")?.Trim() ?? "";
    /// <summary>The row asked for. Kit 14.4 cprep: OFF unless asked for (SHEPHERD_K143_PREP=1 / =check) -- the device's 14.3 STEP 1 showed the chunks
    /// on the spare cores exact but not faster (the workers' guard, an in-run A/B, lost all 6 windows it judged and parked them: balance -207 ms),
    /// and kit 14.4's native walk (SceneRenderer.K144CPrep.cs) reads the same records in C on the main thread. Kit 14.3: unset / anything but "0".</summary>
    public static readonly bool Row = Mode.Length > 0 && Mode != "0";
#if !SHEPHERD_EBOOT
    /// <summary>=check: the ON arm's apply on copies, undone, every record walked as before, the two compared (Mac: =checkneg the same with =negctl's flip).</summary>
    public static readonly bool Check = Mode == "check" || Mode == "checkneg";
    internal static readonly bool NegCtl = Mode == "negctl" || Mode == "checkneg", NegStale = Mode == "negstale";
    internal static readonly int Poke = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_POKE"), out var pk) && pk > 0 ? pk : 0;
    internal static readonly bool FailStart = Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_FAILSTART") == "1";
    /// <summary>(Mac reading aid SHEPHERD_K13_WDUMP: it logs from the walk's own reads, so the walk reads every record itself.)</summary>
    static readonly bool WDump = Diag.K13WorldDump.On;
#else
    /// <summary>=check: the ON arm's apply on copies, undone, every record walked as before, the two compared.</summary>
    public static readonly bool Check = Mode == "check";
    internal const bool NegCtl = false, NegStale = false, FailStart = false; internal const int Poke = 0; const bool WDump = false;
#endif
    /// <summary>Prep workers besides the main thread (0..3; default 2: the core-unlock plugin's CPU3 -- else USER_2 -- and USER_2).</summary>
    public static readonly int Workers = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_WORKERS"), out var w) && w is >= 0 and <= 3 ? w : 2;
    /// <summary>Records per chunk (one fork-join each): small enough that a chunk's records are still in the shared L2 when the main thread walks them.</summary>
    public static readonly int Chunk = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_CHUNK"), out var c) && c is >= 32 and <= 4096 ? c : 256;
    /// <summary>SHEPHERD_K143_PREP_SPIN=&lt;n&gt; (0..100000, default 2000): how long a waiting thread spins (n short pauses) before it blocks -- the main
    /// thread for the workers' ranges, a worker for its next chunk. 0 = block at once (the Mac's CPU-time measurement: a spin is CPU time).</summary>
    /// <summary>SHEPHERD_K143_PREP_RECHECK=all: every slot re-checked (default: only after the walk read a record whose reading could change another
    /// record's inputs -- a lookup, a load, game code -- in the same chunk; before that nothing but memo stamps of unchanged values and the
    /// pass's own state was written, so every slot read at the chunk's start is still the answer).</summary>
    public static readonly bool RecheckAll = Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_RECHECK") == "all";
    internal static long Dirtied, Unchecked;
    /// <summary>Why the walk read a record itself (the read that would have written), by Peek's place: the [k143] line.</summary>
    internal static readonly long[] Why = new long[16];
    static readonly string[] WhyNames = { "?", "activeInHierarchy stamp stale", "no world-pass cache", "kind / enabled not cached", "mesh (benign)", "mesh", "sprite shape culled by its box (benign)", "sprite shape",
        "sprite / colour / flips / materials not cached or not bound", "texture not loaded / bound", "geometry not built", "world matrix not memoized", "bounds not memoized", "blend / sort keys not cached", "position not memoized", "?" };
    internal static string WhyLine() { var b = new System.Text.StringBuilder(); for (int i = 0; i < 16; i++) if (Why[i] > 0) b.Append(b.Length > 0 ? ", " : "").Append(WhyNames[i]).Append(' ').Append(Why[i]); return b.ToString(); }
    /// <summary>SHEPHERD_K143_PREP_BLOCK=&lt;n&gt; (4..512, default 8): records per block -- the unit a thread claims inside a chunk (the caller's wait at a
    /// chunk's end is for blocks a worker is still reading: about half a block per worker, so small blocks keep that tail short).</summary>
    public static readonly int Block = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_BLOCK"), out var bl) && bl is >= 4 and <= 512 ? bl : 8;
    /// <summary>SHEPHERD_K143_PREP_ADAPT=0: the workers take part in every chunk. Default (the guard, <see cref="K143Guard.Done"/>): the main thread's
    /// time in each chunk's reading phase is measured with the workers and without them (a baseline of <see cref="K143Guard.Window"/> chunks read by
    /// the main thread alone right before), and each window of Window chunks with the workers is judged against it; a lost window parks the workers
    /// (the main thread reads every block itself: the same slots, the same answers), each further loss doubling the park, which shrinks back only
    /// once the workers' running balance (their measured gains minus their measured losses) is above zero. Only the timing changes.</summary>
    public static readonly bool Adapt = Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_ADAPT") != "0";
    public static readonly int Spin = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_SPIN"), out var sp) && sp is >= 0 and <= 100000 ? sp : 2000;
    /// <summary>Why the row is off although asked for (null: it can run). It needs the multicore pipeline's apps (the spare cores' plan), the
    /// world-pass cache and the activeInHierarchy stamps, and none of the test modes whose reads compare as they go. Kit 14.4 cprep: off whenever
    /// the native walk is on, its =check included (DrawWorld never begins a chunked walk where the native walk runs, so a 14.3 line saying ON there
    /// would report a row -- and a 14.3 check -- that covered only the rare snapshot / nested passes).</summary>
    public static readonly string Blocked =
        !Row ? (Mode == "0" ? "SHEPHERD_K143_PREP=0" : "off by default since kit 14.4: SHEPHERD_K143_PREP=1 = kit 14.3's chunks on the spare cores") :
#if !SHEPHERD_NO_K144CPREP
        K144CPrep.On ? $"kit 14.4's native walk is on{(K144CPrep.Check ? " (its =check)" : "")} (SHEPHERD_K144_CPREP=0 with SHEPHERD_K143_PREP=1 = kit 14.3)" :
#endif
        !MtRender.Requested ? "single-threaded rendering (the row runs with SHEPHERD_MT_RENDER=1)" :
        !HotCfg.On ? "SHEPHERD_HOTSPOTS=0 (no world-pass cache)" : HotCfg.Check ? "SHEPHERD_HOTSPOT_CHECK=1" : HopCheck.On ? "SHEPHERD_HOPFIX_CHECK=1" :
        !NTransform.AhOn || Runtime.K9Engine.StampsCheck ? "no activeInHierarchy stamps (SHEPHERD_K9_STAMPS)" : Runtime.Visibility.On ? "SHEPHERD_K8_VISIBILITY=1" :
        Diag.K7.CullOff ? "SHEPHERD_K7_CULL=off" : K11World.Reuse || K11World.GpuProj ? "kit #11's reuse / GPU projection" : WDump ? "SHEPHERD_K13_WDUMP (Mac)" : null;
    public static readonly bool On = Blocked == null;

    // ---- counters (the [k143] lines; the profiler's count rows) ----
    internal static long Records, FromSlot, ReadByMain, Refused, Chunks, Faults, CheckDiffs, CheckCompared, Pokes, WaitTicks;

    static bool _said;
    internal static void Say()
    {
        if (_said) return; _said = true;
        Log.Info(On ? $"[k143] render prep ON: the world walk's reads in chunks of {Chunk} records (blocks of {Block}) on the main thread + {Workers} prep worker(s) (spin {Spin}){(Check ? " (=check: every record also walked as before and compared)" : "")}{(NegCtl ? " (NEGATIVE CONTROL: a sort depth bit flipped)" : NegStale ? " (NEGATIVE CONTROL: the re-checks skipped)" : "")}{(Poke > 0 ? $" (Mac test: a later record poked every {Poke} records)" : "")}; SHEPHERD_K143_PREP=0 = the walk as before"
                     : $"[k143] render prep off ({Blocked}): the world walk reads every renderer on the main thread, as before");
    }
    internal static string Summary() => !_said ? null :
        $"[k143] render prep: {Records} records walked through chunks ({Chunks} chunks), {FromSlot} answered by their slot, {ReadByMain} read by the main thread (no answer without a write), {Refused} slots refused at the re-check, {Unchecked} answers taken unchecked (no reading since the chunk's start could have changed them), {Dirtied} chunks dirtied{(RecheckAll ? " (SHEPHERD_K143_PREP_RECHECK=all)" : "")}; read by the main thread because: {WhyLine()}" +
        (Check ? $"; check: {CheckCompared} answers compared, {CheckDiffs} differ" : "") + (Pokes > 0 ? $"; Mac test pokes {Pokes}" : "") +
        $"; the main thread's wait for blocks being read {WaitTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} ms; blocks the workers read {SceneRenderer.PrepByWorkers}" +
        $"{SceneRenderer.PrepGuardLine()}; {Faults} job faults";
    /// <summary>The prep workers could not be started (the FAIL line said why): the chunks are read by the main thread alone for the session.</summary>
    internal static bool PoolFailed;
}

public static partial class SceneRenderer
{
    // ---------------- a chunk's slots ----------------
    const byte KMain = 0, KNotComp = 1, KNoGo = 2, KNoScene = 3, KInactive = 4, KMask = 5, KDisabled = 6, KOther = 7, KSprite = 8;
    /// <summary>One record's answer (see K143Prep): its kind, the inputs the main thread re-checks, and what the walk's reads gave.</summary>
    struct PSlot
    {
        public byte K, Why; public bool Culled, Fx, Fy, Benign, AhStale;
        public NGameObject Go; public NTransform Tr; public int Ah, Layer, PropsVer; public WCache Wc;
        public NSprite Ns; public Sprite Sp; public Assets.LazyRef Lr; public NTexture Tex; public UnityEngine.Object TexM; public Vector2[] Verts;
        public NMaterial Mat; public Material M0; public string Sn;
        public Color Col; public uint Blend; public float SLayer, SOrder, Dist; public Matrix4x4 Lw; public SGroup G;
    }
    static PSlot[] _ps;
    static int _ppLo, _ppHi;              // the chunk the slots hold: walk positions [lo, hi)
    static int _ppMask; static bool _ppGroups; static Vector3 _ppCam;   // the pass's constants
    static NObj[] _ppList; static Objects.Snap _ppSnap; static bool _ppFromSnap;   // the walk's records (a walk list, or the snapshot)
    static long _ppWrites; static int _ppHier, _ppNl, _ppFp, _ppSg; static Func<NComponent, float> _ppFn;   // the globals the slots were read at
    /// <summary>Bumped by every FrustumPlanes (each world pass's start, and any other caller): a pass started inside the walk -- game code rendering a
    /// camera -- leaves its planes, its sort mode and its SortingGroup stamps behind, which the outer walk then reads (the slots read the outer ones).</summary>
    static int _fpEpoch;
    static K143Pool _pool;
    internal static long PrepByWorkers => _pool?.ByWorkers ?? 0;
    internal static string PrepGuardLine()
    {
        if (K143Prep.PoolFailed) return "; the prep workers could not start (see the FAIL line): every chunk read by the main thread alone";
        if (_pool == null) return "";
        if (!K143Prep.Adapt) return " (SHEPHERD_K143_PREP_ADAPT=0: the workers in every chunk)";
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency; var gd = _pool.Guard;
        return $"; the workers' guard: {gd.ChunksWith} chunks with the workers, {gd.ChunksAlone} without ({gd.ChunksBase} of them baselines); windows won {gd.WindowsWon}, lost {gd.WindowsLost}" +
               $"; the main thread's reading phase in the judged windows: {gd.WithTicks * f:F1} ms with the workers vs {gd.AloneEstTicks * f:F1} ms the same blocks would have taken it alone (its adjacent baseline's time per block) -> " +
               $"balance {(gd.Balance >= 0 ? "+" : "")}{gd.Balance * f:F1} ms ({(gd.Balance > 0 ? "the workers paid" : "the workers did NOT pay")}; not counted: the apply phase's reads of slots another core wrote); the next park {gd.ParkNow} chunks";
    }
    static readonly Action<int> _ppJob = PrepJob;
    /// <summary>The walk read a record itself whose reading could change other records' inputs since this chunk's slots were read: from then
    /// on (to the chunk's end) every slot is re-checked before its answer is taken.</summary>
    static bool _ppDirty;

    /// <summary>A pass's walk starts: the row's state for it (false = the walk as before).</summary>
    static bool PrepBegin(int mask, bool groups, Vector3 cam, int swm, NObj[] list, in Objects.Snap snap)
    {
        K143Prep.Say();
        if (!K143Prep.On || _ppBusy) return false;   // (a world pass inside the walk -- game code rendering a camera: that pass walks as before)
        // (everything that can fail first: the busy flag is set last, so a failure never leaves the row off for the rest of the session)
        if (_ps == null) _ps = new PSlot[K143Prep.Chunk];
        if (_pool == null && K143Prep.Workers > 0 && !K143Prep.PoolFailed) PoolStart();
        _ppBusy = true;
        _ppMask = mask; _ppGroups = groups; _ppCam = cam; _ppFromSnap = swm == 0; _ppList = swm == 0 ? null : list; _ppSnap = snap;
        _ppLo = _ppHi = 0;
        if (Diag.K7Prof.Sub) { _pc0[0] = K143Prep.Records; _pc0[1] = K143Prep.FromSlot; _pc0[2] = K143Prep.ReadByMain; _pc0[3] = K143Prep.Refused; _pc0[4] = K143Prep.Chunks; _pc0[5] = K143Prep.WaitTicks; _pc0[6] = PrepByWorkers; }
        return true;
    }
    /// <summary>The prep workers, once: the main thread's float rules first (the workers' self-test). A worker thread that cannot be made (the device's
    /// thread / stack reserve) leaves the pool unmade -- the threads already started leave their loop -- and the chunks are read by the main thread
    /// alone for the session (the same slots, the same answers), said by a FAIL line.</summary>
    static void PoolStart()
    {
        K143Pool.MainFloat = K142World.FloatBits();
        try { _pool = new K143Pool(K143Prep.Workers); }
        catch (Exception e)
        {
            K143Prep.PoolFailed = true; K143Prep.Faults++;
            Log.Warn($"FAIL [k143] render prep: the prep workers could not start ({e.GetType().Name}: {e.Message}) -- the chunks are read by the main thread alone (the same answers); report it");
        }
    }
    /// <summary>The pass's walk ended (or went on in the snapshot): the slots let go of their records.</summary>
    static bool _ppBusy;
    static void PrepEnd()
    {
        _ppBusy = false;
        if (_ps != null) Array.Clear(_ps, 0, Math.Min(_ps.Length, Math.Max(0, _ppHi - _ppLo)));
        _ppList = null; _ppSnap = default; _ppLo = _ppHi = 0;
        if (Diag.K7Prof.Sub)
        {   // (the profiler: this pass's counts, once a pass)
            Diag.K7Prof.Count(Diag.K7Prof.CPrepRecords, K143Prep.Records - _pc0[0]); Diag.K7Prof.Count(Diag.K7Prof.CPrepFromSlot, K143Prep.FromSlot - _pc0[1]);
            Diag.K7Prof.Count(Diag.K7Prof.CPrepMain, K143Prep.ReadByMain - _pc0[2]); Diag.K7Prof.Count(Diag.K7Prof.CPrepRefused, K143Prep.Refused - _pc0[3]);
            Diag.K7Prof.Count(Diag.K7Prof.CPrepChunks, K143Prep.Chunks - _pc0[4]); Diag.K7Prof.Count(Diag.K7Prof.CPrepWaitUs, (K143Prep.WaitTicks - _pc0[5]) * 1000000 / System.Diagnostics.Stopwatch.Frequency);
            Diag.K7Prof.Count(Diag.K7Prof.CPrepBlocksW, PrepByWorkers - _pc0[6]);
        }
    }
    static readonly long[] _pc0 = new long[7];

    /// <summary>The slots for the chunk that starts at walk position q (len = the walk's length): read by the main thread and the workers.</summary>
    static void PrepChunk(int q, int len)
    {
        Array.Clear(_ps, 0, Math.Max(0, _ppHi - _ppLo));
        _ppLo = q; _ppHi = Math.Min(len, q + K143Prep.Chunk); K143Prep.Chunks++;
        _ppWrites = NTransform.WritesNow; _ppHier = NTransform.HierEpoch; _ppFn = SortingLayerValue; _ppNl = Assets.Loader.SortingLayers.Count; _ppFp = _fpEpoch; _ppSg = _sgStamp; _ppDirty = K143Prep.RecheckAll;
        Diag.K7Prof.SubPush(Diag.K7Prof.ZRWPrep);
        int nb = (_ppHi - _ppLo + K143Prep.Block - 1) / K143Prep.Block;
        if (_pool == null) for (int b = 0; b < nb; b++) PrepJob(b);   // (no workers: the main thread reads every block)
        else
        {   // (the guard: this chunk's reading phase timed either way -- with the workers, or alone when it parked them -- and handed to it)
            bool with = _pool.Guard.Use(); long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (!with) for (int b = 0; b < nb; b++) PrepJob(b);
            else { _pool.Run(_ppJob, nb); K143Prep.WaitTicks += _pool.LastWait; }
            _pool.Guard.Done(with, System.Diagnostics.Stopwatch.GetTimestamp() - t0, nb);
        }
        Diag.K7Prof.SubPop();
    }
    /// <summary>Block k of the chunk (the main thread or a worker, whoever claimed it): its records' slots, each written only here. Reads only.</summary>
    static void PrepJob(int k)
    {
        int a = _ppLo + k * K143Prep.Block, b = Math.Min(_ppHi, a + K143Prep.Block);
        var ps = _ps; int i = a;
        try
        {
            for (; i < b; i++) Peek(ref ps[i - _ppLo], _ppFromSnap ? _ppSnap[i] : _ppList[i]);
        }
        catch (Exception)
        {   // (an impossible state: every slot of this block is left to the main thread, which reads its records as before -- maybe game code: dirty)
            for (int j = a; j < b; j++) { ps[j - _ppLo].K = KMain; ps[j - _ppLo].Benign = false; }
            Interlocked.Increment(ref K143Prep.Faults);
        }
    }
    /// <summary>One record's reads, as the walk makes them, without any write (see K143Prep). The slot's K says how far they got.</summary>
    static void Peek(ref PSlot s, NObj o)
    {
        s.K = KMain; s.Benign = false; s.Why = 0; s.AhStale = false;
        if (o is not NComponent r || r.Destroyed) { s.K = KNotComp; return; }
        var go = r.Go; s.Go = go;
        if (go == null) { s.K = KNoGo; return; }
        if (go.Scene == 0) { s.K = KNoScene; return; }
        var tr = go.Transform; s.Tr = tr;
        int act = tr.PeekChainActive(out s.Ah);
        if (act < 0)
        {   // (its stamp is stale: the answer by the walk up the chain -- what ChainActive computes; the main thread then calls ChainActive itself,
            //  which stamps the chain as the walk's read did. Without the stamps (SHEPHERD_K9_STAMPS=0) the row is off.)
            s.AhStale = true; act = 1;
            for (var c = tr; c != null; c = c.Parent) if (!c.Go.ActiveSelf) { act = 0; break; }
        }
        if (act == 0) { s.K = KInactive; return; }
        int layer = go.Layer; s.Layer = layer;
        if ((_ppMask & (1 << layer)) == 0) { s.K = KMask; return; }
        if (r is not NRenderer nr || nr.WC is not { } wc) { s.Why = 2; return; }   // (no cache yet: the walk makes it)
        s.Wc = wc; s.PropsVer = nr.PropsVer;
        if (!wc.PeekKindEnabled(nr, out int kind, out bool en)) { s.Why = 3; return; }
        if (!en) { s.K = KDisabled; return; }
        if (kind != 1)
        {
            if (kind == 0 || kind == 3 && !SpriteShapes.On) s.K = KOther;
            else if (kind == 2) { s.Benign = MeshBenign(nr, go); s.Why = (byte)(s.Benign ? 4 : 5); }   // (a mesh: the walk reads it)
            else { s.Benign = ShapeCulledBenign(r, tr); s.Why = (byte)(s.Benign ? 6 : 7); }   // (a sprite shape: game code at its OnWillRenderObject, unless its own box culls it first)
            return;
        }
        if (!wc.PeekSprite(out var sp, out var ns, out var col, out bool fx, out bool fy, out var mat, out var m0, out var lr)) { s.Why = 8; return; }
        var t = ns.Texture;
        if (!(t != null && t.Loaded && t.Managed is { } tm && Bound(t, tm))) { s.Why = 9; return; }   // (TouchTex would load / look it up)
        var vs = ns.Vertices;
        if (vs == null || ns.Uv == null || ns.Triangles == null) { s.Why = 10; return; }   // (EnsureGeometry would build it)
        s.Benign = true;   // (from here on a record the walk reads itself only fills memos: the world matrix, the bounds, the kept keys, the position)
        if (!tr.PeekLocalToWorld(out var lw)) { s.Why = 11; return; }
        bool culled = false;
        if (vs.Length > 0)
        {   // SpriteOutside, its bounds memo current (else it would write it)
            if (!ReferenceEquals(ns.CullOf, vs)) { s.Why = 12; return; }
            float x0 = fx ? -ns.CullMax.x : ns.CullMin.x, x1 = fx ? -ns.CullMin.x : ns.CullMax.x, y0 = fy ? -ns.CullMax.y : ns.CullMin.y, y1 = fy ? -ns.CullMin.y : ns.CullMax.y;
            culled = BoxOutside(in lw, x0, y0, 0f, x1, y1, 0f);
        }
        if (!culled)
        {
            if (!wc.PeekKept(mat, out s.Blend, out s.Sn, out s.SLayer, out s.SOrder)) { s.Why = 13; return; }
            if (!tr.PeekPosition(out var pos)) { s.Why = 14; return; }
            s.Dist = SortDist(pos, _ppCam);
        }
        s.G = _ppGroups ? MemberOf(tr) : null;
        s.Ns = ns; s.Sp = sp; s.Lr = lr; s.Tex = t; s.TexM = t.Managed; s.Verts = vs; s.Mat = mat; s.M0 = m0; s.Col = col; s.Fx = fx; s.Fy = fy; s.Lw = lw; s.Culled = culled;
        s.K = KSprite;
    }
    /// <summary>A SpriteShapeRenderer culled by the box its controller set, before its OnWillRenderObject: the walk then reads its world matrix (a memo),
    /// its sequence number, its group and the box -- nothing else. (Any other sprite shape runs game code: never benign.)</summary>
    static bool ShapeCulledBenign(NComponent r, NTransform tr)
    {
        var d = Impl.SpriteShapeIcalls.Of(r);
        if (d == null || !d.AabbSet || !tr.PeekLocalToWorld(out var lw)) return false;
        var a = d.LocalAabb;
        return BoxOutside(in lw, a.min.x, a.min.y, a.min.z, a.max.x, a.max.y, a.max.z);
    }
    /// <summary>A MeshRenderer's walk reads nothing but its own records and memos when its filter's mesh is a Mesh already bound to a record and its
    /// sharedMaterials are already the converted array (no LazyRef resolved, no record looked up for the first time, no bag written).</summary>
    static bool MeshBenign(NRenderer r, NGameObject go)
    {
        var mf = FirstMeshFilter(go); if (mf == null) return true;
        var v = mf.Get("sharedMesh") ?? mf.Get("mesh");
        if (v is Assets.LazyRef lr) { if (Runtime.Conv.ResolveRef == null || !lr.Peek(out var u)) return false; v = u; }   // (Conv.To's ResolveRef: its memo when current)
        if (v != null && v is not Mesh) return false;
        if (v != null && Objects.Get(v) is not NMesh && Objects.PtrOf((Mesh)v) != IntPtr.Zero) return false;
        return r.Get("sharedMaterials") is Material[];
    }

    /// <summary>The main thread, at the record's place in the walk: the slot's answer re-checked against everything the walk so far could have
    /// changed, then applied exactly as the walk applies its own reads. False = no answer (or a stale one): the walk reads the record itself.</summary>
    static bool PrepApply(int q, NObj o, int fi, ref int inMask, ref int noScene, ref int inactive, ref int n, ref int seq)
    {
        ref var s = ref _ps[q - _ppLo];
        byte k = s.K; K143Prep.Records++;
        if (k == KMain) { K143Prep.ReadByMain++; K143Prep.Why[s.Why]++; if (!s.Benign && !_ppDirty) { _ppDirty = true; K143Prep.Dirtied++; } return false; }
        if (k == KNotComp) { K143Prep.FromSlot++; return true; }   // (not a component / destroyed: it stays so)
        var r = (NComponent)o;
        if (!_ppDirty || K143Prep.NegStale) K143Prep.Unchecked++;
        else if (!Recheck(ref s, r)) { K143Prep.Refused++; _ppDirty = true; return false; }
        K143Prep.FromSlot++;
        switch (k)
        {
            case KNoGo: if (K141Render.SceneWalk) { SwAdd1(o, fi); SwAdd2(o, fi); } return true;
            case KNoScene: noScene++; return true;
        }
        if (s.AhStale && s.Tr.ChainActive() != (k != KInactive))
        {   // (the stamped answer always equals the walk's -- kit #9's rule, its =check; should it not, the walk reads the record as before:
            //  the stamps are then current, the same answer, one more stamp hit than the OFF arm counts. Tested before the walk list's add, so that
            //  the walk's own add is the record's only one)
            K143Prep.Faults++; Log.Warn("FAIL [k143] render prep: activeInHierarchy's stamp and the chain's walk disagree -- report it"); return false;
        }
        if (K141Render.SceneWalk) SwAdd1(o, fi);
        if (!s.AhStale) Runtime.K9Engine.AhHits++;   // (the activeInHierarchy read: a stamp hit)
        if (k == KInactive) { inactive++; return true; }
        if (K141Render.SceneWalk) SwAdd2(o, fi);
        if (k == KMask) return true;
        inMask++;
        if (k != KSprite) return true;   // (disabled, or a renderer the pass draws nothing for)
        int sq = seq++; SGroup[] grp = null;
        if (_ppGroups && s.G is { } g) { foreach (var x in g.Chain) if (x.Seq < 0) x.Seq = sq; grp = g.Chain; }   // (Grouped)
        if (s.Culled) { _culled++; return true; }
        ref var it = ref Item(n++); it.R = r;
        it.Mesh = false; it.Shape = null; it.Sprite = s.Ns; it.Col = s.Col; it.Fx = s.Fx; it.Fy = s.Fy; it.Lw = s.Lw; it.Mat = s.Mat; it.Blend = s.Blend;
        it.Layer = s.SLayer; it.Order = s.SOrder; it.Dist = K143Prep.NegCtl && (n & 63) == 0 ? BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(s.Dist) ^ 1) : s.Dist; it.Seq = sq; if (K11World.Tie) K11Cre(n - 1, r.InstanceId);
        it.Groups = grp;
        return true;
    }
    /// <summary>Every input of the slot's answer that the walk so far could have changed, read again (the cheap fields; the expensive reads --
    /// the transform chain, the bag, the arithmetic -- are covered by the write counter, the bag's version and the records' identity).</summary>
    static bool Recheck(ref PSlot s, NComponent r)
    {
        if (r.Destroyed) return false;
        var go = r.Go;
        if (s.K == KNoGo) return go == null;
        if (!ReferenceEquals(go, s.Go)) return false;
        if (s.K == KNoScene) return go.Scene == 0;
        // (the GameObject's transform record itself: AddComponent of a RectTransform replaces it (Lifecycle.ConvertToRect) and a root without children
        //  at the identity pose moves neither the hierarchy epoch nor the write counter -- the old record's stamps, matrix and group would pass)
        if (!ReferenceEquals(go.Transform, s.Tr)) return false;
        if (go.Scene == 0 || NTransform.HierEpoch != _ppHier || s.Tr.AhStampNow != s.Ah) return false;
        if (s.AhStale)
        {   // (a stale stamp stays stale through a leaf's activeSelf change -- its stamp is cleared to 0 again --, so the walk's answer is read again)
            bool a = true; for (var c = s.Tr; c != null; c = c.Parent) if (!c.Go.ActiveSelf) { a = false; break; }
            if (a != (s.K != KInactive)) return false;
        }
        if (s.K == KInactive) return true;
        if (go.Layer != s.Layer) return false;
        if (s.K == KMask) return true;
        var nr = (NRenderer)r;
        if (!ReferenceEquals(nr.WC, s.Wc) || nr.PropsVer != s.PropsVer) return false;
        if (s.K != KSprite) return true;
        var ns = s.Ns;
        if (s.Lr != null && !(s.Lr.Peek(out var u) && ReferenceEquals(u, s.Sp))) return false;   // (a LazyRef sprite: its memo still the answer)
        if (!(ReferenceEquals(s.Sp, ns.Managed) && Bound(ns, s.Sp))) return false;
        if (s.M0 is not null && !Bound(s.Mat, s.M0)) return false;
        var t = s.Tex;
        if (!ReferenceEquals(ns.Texture, t) || !t.Loaded || !ReferenceEquals(t.Managed, s.TexM) || !Bound(t, s.TexM)) return false;
        if (!ReferenceEquals(ns.Vertices, s.Verts) || ns.Uv == null || ns.Triangles == null || s.Verts.Length > 0 && !ReferenceEquals(ns.CullOf, s.Verts)) return false;
        if (NTransform.WritesNow != _ppWrites) return false;
        if (_fpEpoch != _ppFp || _sgStamp != _ppSg) return false;   // (the frustum planes / the sort mode / the SortingGroup stamps of another pass)
        if (!s.Culled && (!ReferenceEquals(s.Mat?.ShaderName ?? "Sprites/Default", s.Sn) || !ReferenceEquals(SortingLayerValue, _ppFn) || Assets.Loader.SortingLayers.Count != _ppNl)) return false;
        return true;
    }

#if !SHEPHERD_EBOOT
    // ---------------- Mac tests ----------------
    static long _pokeN;
    /// <summary>SHEPHERD_K143_PREP_POKE=&lt;n&gt; (both arms, at the same place of the walk): at every n-th record, the record 7 places later in the
    /// walk is written -- its bag's colour, its transform's position, its GameObject's activeness or its layer, in turn -- so that a slot read
    /// before the write must be refused at its re-check (ON = OFF) and is used anyway with =negstale (they differ).</summary>
    static void PrepPoke(int q, int len, NObj[] list, in Objects.Snap snap, bool fromSnap)
    {
        if (++_pokeN % K143Prep.Poke != 0 || q + 7 >= len) return;
        var o = fromSnap ? snap[q + 7] : list[q + 7];
        if (o is not NRenderer r || r.Destroyed || r.Go == null || r.Go.Scene == 0) return;
        K143Prep.Pokes++; _ppDirty = true;   // (the poke stands for game code run by the walk: a non-benign reading)
        switch ((_pokeN / K143Prep.Poke) & 3)
        {
            case 0: r.Set("color", (r.Get("color") is Color c ? c : Um.White) with { r = 0.5f }); break;
            case 1: { var t = r.Go.Transform; var p = t.LocalPosition; t.LocalPosition = Um.V3(p.x + 0.25f, p.y, p.z); break; }
            case 2: r.Go.ActiveSelf = !r.Go.ActiveSelf; break;
            default: r.Go.Layer ^= 1; break;
        }
    }
#endif

    // ---------------- =check ----------------
    // The ON arm's own apply (PrepApply) runs on copies of the walk's counters; everything else it wrote -- the walk lists' adds, the stamp hits, the
    // cull count, the SortingGroups' first sequence numbers, the item -- is recorded and put back; the walk then reads the record itself, as OFF, and
    // PrepCheckAfter compares what the walk did with what the apply did. (Its other writes are the ON arm's own: the row's counters, the chunk's dirty
    // flag, a stale activeInHierarchy stamp computed -- a memo the walk computes too.)
    static bool _pcOn; static int _pcQ, _pcInMask, _pcNoScene, _pcInactive, _pcN, _pcSeq, _pcCulled, _pcN1, _pcN2; static long _pcHits;   // the walk's state before
    static int _paInMask, _paNoScene, _paInactive, _paN, _paSeq, _paCulled, _paN1, _paN2, _paP1, _paP2, _paNG; static long _paHits; static NObj _paO1, _paO2;   // the apply's
    static WItem _paItem; static long _paCre; static int[] _pcGSeq = new int[8], _paGSeq = new int[8]; static SGroup[] _pcChain;
    /// <summary>=check, before the walk reads record q itself: the ON arm's apply on copies, recorded, undone.</summary>
    static void PrepCheckBefore(int q, NObj o, int fi, int inMask, int noScene, int inactive, int n, int seq)
    {
        ref var s = ref _ps[q - _ppLo];
        _pcQ = q; _pcInMask = inMask; _pcNoScene = noScene; _pcInactive = inactive; _pcN = n; _pcSeq = seq; _pcCulled = _culled; _pcHits = Runtime.K9Engine.AhHits; _pcN1 = _n1; _pcN2 = _n2;
        var chain = _ppGroups && s.K == KSprite ? s.G?.Chain : null; _pcChain = chain; _paNG = chain?.Length ?? 0;
        if (_paNG > _pcGSeq.Length) { _pcGSeq = new int[_paNG * 2]; _paGSeq = new int[_paNG * 2]; }
        for (int i = 0; i < _paNG; i++) _pcGSeq[i] = chain[i].Seq;
        var keep = n < _wi.Length ? _wi[n] : default;
        int m = inMask, ns = noScene, ia = inactive, nn = n, sq = seq;
        _pcOn = PrepApply(q, o, fi, ref m, ref ns, ref ia, ref nn, ref sq);
        if (!_pcOn) { _pcChain = null; return; }   // (no answer, or refused: the walk reads the record as in the ON arm; the apply wrote nothing of the walk's)
        _paInMask = m; _paNoScene = ns; _paInactive = ia; _paN = nn; _paSeq = sq; _paCulled = _culled; _paHits = Runtime.K9Engine.AhHits; _paN1 = _n1; _paN2 = _n2;
        _paO1 = _n1 > _pcN1 ? _l1[_pcN1] : null; _paP1 = _n1 > _pcN1 ? _p1[_pcN1] : -1; _paO2 = _n2 > _pcN2 ? _l2[_pcN2] : null; _paP2 = _n2 > _pcN2 ? _p2[_pcN2] : -1;
        for (int i = 0; i < _paNG; i++) { _paGSeq[i] = chain[i].Seq; chain[i].Seq = _pcGSeq[i]; }
        if (nn > n) { _paItem = _wi[n]; _wi[n] = keep; _paCre = K11World.Tie ? _k11Cre[n] : 0; } else _paItem = default;
        // (put back: the walk lists' lengths -- their entries past the length are cleared --, the cull count, the stamp hits)
        for (int i = _pcN1; i < _n1; i++) _l1[i] = null; _n1 = _pcN1;
        for (int i = _pcN2; i < _n2; i++) _l2[i] = null; _n2 = _pcN2;
        _culled = _pcCulled; Runtime.K9Engine.AhHits = _pcHits;
    }
    /// <summary>=check, after the walk read the record: what the walk did against what the ON arm's apply did (the counters' steps, the walk lists' adds,
    /// the stamp hits, the cull count, the SortingGroups' first sequence numbers, the item's fields bit for bit).</summary>
    static void PrepCheckAfter(int inMask, int noScene, int inactive, int n, int seq)
    {
        if (!_pcOn) return; _pcOn = false;
        ref var s = ref _ps[_pcQ - _ppLo]; K143Prep.CheckCompared++;
        bool ok = inMask == _paInMask && noScene == _paNoScene && inactive == _paInactive && n == _paN && seq == _paSeq && _culled == _paCulled
                  && (s.AhStale || Runtime.K9Engine.AhHits == _paHits)   // (a stale stamp: the apply computed it, then the walk hit it -- not compared)
                  && _n1 == _paN1 && _n2 == _paN2 && (_n1 == _pcN1 || ReferenceEquals(_l1[_pcN1], _paO1) && _p1[_pcN1] == _paP1) && (_n2 == _pcN2 || ReferenceEquals(_l2[_pcN2], _paO2) && _p2[_pcN2] == _paP2);
        for (int i = 0; ok && i < _paNG; i++) ok = _pcChain[i].Seq == _paGSeq[i];
        if (ok && n > _pcN)
        {
            ref var it = ref _wi[_pcN]; ref var a = ref _paItem;
            ok = ReferenceEquals(it.R, a.R) && ReferenceEquals(it.Sprite, a.Sprite) && ReferenceEquals(it.Mat, a.Mat) && ReferenceEquals(it.Shape, a.Shape) && it.Mesh == a.Mesh
                 && FB(it.Col.r) == FB(a.Col.r) && FB(it.Col.g) == FB(a.Col.g) && FB(it.Col.b) == FB(a.Col.b) && FB(it.Col.a) == FB(a.Col.a)
                 && it.Fx == a.Fx && it.Fy == a.Fy && LwBits(in it.Lw, in a.Lw) && it.Blend == a.Blend
                 && FB(it.Layer) == FB(a.Layer) && FB(it.Order) == FB(a.Order) && FB(it.Dist) == FB(a.Dist) && it.Seq == a.Seq && ReferenceEquals(it.Groups, a.Groups)
                 && (!K11World.Tie || _k11Cre[_pcN] == _paCre);   // (kit #11's tie key, when on: written at the item's index by both)
        }
        _paItem = default; _paO1 = _paO2 = null; _pcChain = null;
        if (!ok && K143Prep.CheckDiffs++ < 20)
            Log.Warn($"[k143] render prep check: slot {_pcQ} (kind {s.K}) -- the ON arm's apply differs from the walk (steps walk / apply: mask {inMask - _pcInMask}/{_paInMask - _pcInMask} scene {noScene - _pcNoScene}/{_paNoScene - _pcNoScene} inactive {inactive - _pcInactive}/{_paInactive - _pcInactive} items {n - _pcN}/{_paN - _pcN} seq {seq - _pcSeq}/{_paSeq - _pcSeq} culled {_culled - _pcCulled}/{_paCulled - _pcCulled} list adds {_n1 - _pcN1}+{_n2 - _pcN2}/{_paN1 - _pcN1}+{_paN2 - _pcN2})");
    }
    static int FB(float f) => BitConverter.SingleToInt32Bits(f);
    static bool LwBits(in Matrix4x4 a, in Matrix4x4 b)
    {
        for (int i = 0; i < 16; i++) if (FB(a[i]) != FB(b[i])) return false;
        return true;
    }
}

/// <summary>Kit 14.3 prep: the fork-join pool of the render prep (Render/SceneRenderer.K143Prep.cs). Run(block, n) hands out the blocks 0..n-1 of one
/// chunk to whoever asks first -- the caller and the n workers -- and returns when every block is done; nothing else runs on the workers. A block is
/// claimed by one compare-and-swap of a word that also holds the run's number and its block count (run << 32 | count << 16 | next), so a worker that
/// wakes late for an earlier run never takes a block of a later one -- nor a block past the end of its own run while the caller is already setting up the
/// next --, and a worker that does not wake at all (its core busy) costs the caller nothing but the blocks it has not taken: the caller reads them
/// itself and waits only for blocks already being read. A worker waits for its next run spinning briefly, then blocked. Under the Vita host the first
/// worker goes to the host's worker core (CPU3 when the core-unlock plugin's C3 probe passed, else USER_2), the others to USER_2 -- the cores the main
/// thread (USER_0) and the render thread (USER_1) do not use. A worker whose float rules are not the main thread's takes no block.</summary>
[ProfileOnly]
public sealed class K143Pool
{
    readonly int _n; readonly Thread[] _t;
    readonly object _go = new(), _doneGate = new();
    int _gen, _nBlocks, _done; long _claim; Action<int> _block;   // (_claim = run << 32 | blocks << 16 | next block; _nBlocks: the caller's wait only)
    bool _quit;   // (the pool could not be made: the workers already started leave their loop)
    /// <summary>The caller's wait for blocks still being read in the last Run (Stopwatch ticks); blocks the workers read, in all.</summary>
    public long LastWait, ByWorkers;
    /// <summary>The main thread's float self-test (K142World.FloatBits), taken before the workers start.</summary>
    internal static (int Den, int NaN) MainFloat;
    /// <summary>Whether a chunk runs with the workers (<see cref="K143Guard"/>).</summary>
    internal readonly K143Guard Guard = new(K143Prep.Adapt);
    public K143Pool(int n)
    {
        _n = n; _t = new Thread[n];
        try
        {
            for (int i = 0; i < n; i++)
            {
                int k = i + 1;
#if !SHEPHERD_EBOOT
                if (K143Prep.FailStart && i == 1) throw new InvalidOperationException("Mac test SHEPHERD_K143_PREP_FAILSTART=1: worker 2 not started");
#endif
                _t[i] = new Thread(() => Loop(k), 64 * 1024) { IsBackground = true, Name = "shepherd-prep-" + k };
                _t[i].Start();
            }
        }
        catch
        {   // (a worker that could not be made or started: the ones already running leave their loop -- nothing waits on them -- and the caller hears it)
            lock (_go) { _quit = true; _gen++; Monitor.PulseAll(_go); }
            throw;
        }
    }
    /// <summary>One chunk's blocks 0..nBlocks-1, read by the caller and the workers; returns when every block is done, with the number the workers read.</summary>
    public int Run(Action<int> block, int nBlocks)
    {
        if ((uint)nBlocks > 0xffff) throw new ArgumentOutOfRangeException(nameof(nBlocks));   // (a chunk is at most 4096 records of blocks >= 4)
        _block = block; _nBlocks = nBlocks; Volatile.Write(ref _done, 0);
        int g; lock (_go) { g = ++_gen; Interlocked.Exchange(ref _claim, (long)g << 32 | (long)nBlocks << 16); Monitor.PulseAll(_go); }
        int mine = 0;
        while (Claim(g, out int b)) { block(b); Interlocked.Increment(ref _done); mine++; }
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int spin = 0; Volatile.Read(ref _done) < nBlocks && spin < K143Prep.Spin; spin++) Thread.SpinWait(8);
        if (Volatile.Read(ref _done) < nBlocks) lock (_doneGate) { while (Volatile.Read(ref _done) < nBlocks) Monitor.Wait(_doneGate); }
        LastWait = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        return nBlocks - mine;
    }

    /// <summary>The next block of run g, or false (another run, or none left). Everything is read from the one word the swap compares: a word of an
    /// earlier run, or one whose blocks are all taken, is never advanced (a separate block count would be the NEXT run's while the caller sets it up,
    /// letting a worker that read the old word late take a block past the old run's end and count it done in the new one).</summary>
    bool Claim(int g, out int b)
    {
        while (true)
        {
            long w = Volatile.Read(ref _claim);
            b = (int)(w & 0xffff);
            if ((int)(w >> 32) != g || b >= (int)((w >> 16) & 0xffff)) return false;
            if (Interlocked.CompareExchange(ref _claim, w + 1, w) == w) return true;
        }
    }
    void Loop(int k)
    {
        if (k == 1) Diag.VitaHost.PinWorker("shepherd-prep-1"); else Diag.VitaHost.PinUser2("shepherd-prep-" + k);
        // the float rules read back on this thread (the walk's frustum test and sort depth are float arithmetic): the host's self-test against the
        // main thread's answer. Not the same: this worker takes no block (the main thread and the other worker read them).
        var fb = K142World.FloatBits(); bool fpOk = fb == MainFloat;
        Log.Info($"[k143] float rules on thread 'shepherd-prep-{k}': 1e-30 x 1e-10 = 0x{fb.Den:x8}, NaN(0x123) + 1 = 0x{fb.NaN:x8} -- " +
                 (fpOk ? "the same as the main thread's" : $"NOT the main thread's (0x{MainFloat.Den:x8} / 0x{MainFloat.NaN:x8}): this worker reads nothing -- report it"));
        if (!fpOk) return;
        int seen = 0;
        while (true)
        {
            for (int spin = 0; Volatile.Read(ref _gen) == seen && spin < K143Prep.Spin; spin++) Thread.SpinWait(8);
            int g; lock (_go) { while (_gen == seen) Monitor.Wait(_go); g = seen = _gen; if (_quit) break; }
            while (Claim(g, out int b))
            {
                try { _block(b); } catch (Exception) { Interlocked.Increment(ref K143Prep.Faults); }
                Interlocked.Increment(ref ByWorkers);
                if (Interlocked.Increment(ref _done) == Volatile.Read(ref _nBlocks)) lock (_doneGate) Monitor.PulseAll(_doneGate);   // (the run g's count: the caller waits in it until every block is done)
            }
        }
        Log.Info($"[k143] prep worker {k}: the pool was not made (a later worker could not start) -- this worker ends");
    }
}

/// <summary>Kit 14.3 prep: the workers' guard (SHEPHERD_K143_PREP_ADAPT, default on; <see cref="Done"/> says how it judges). Timing only: whichever
/// thread reads a block, its slots hold the same answers. Its model test: k143guardtest (<see cref="K143GuardTest"/>).</summary>
[ProfileOnly]
public sealed class K143Guard
{
    readonly bool _adapt;
    public K143Guard(bool adapt) { _adapt = adapt; }
    /// <summary>Chunks per judged window and per baseline; the park after a lost window and its cap (each further loss doubles it); the stretch with the
    /// workers between two baselines after a won window and its cap (each further won stretch doubles it).</summary>
    internal const int Window = 64, Park = 512, ParkMax = 16384, StayMax = 4096;
    int _alone = Window, _park = Park, _stay = Park, _withRun, _wN;   // _alone: chunks still to run without the workers (the last Window of them: the baseline)
    long _bT, _bB, _bMT, _bMB;   // the baseline: the main thread's reading-phase ticks and blocks; its slowest chunk per block (dropped)
    long _wT, _wB, _wMT, _wMB;   // the window with the workers: the same
    internal long ChunksWith, ChunksAlone, ChunksBase, WindowsWon, WindowsLost, WithTicks, AloneEstTicks, Balance;
    /// <summary>The park a lost window would start now (Park .. ParkMax: grown = the workers' losses outweigh their gains so far).</summary>
    internal int ParkNow => _park;
    /// <summary>Whether this chunk runs with the workers (false: the guard has them sit out -- the caller reads every block itself).</summary>
    public bool Use()
    {
        if (!_adapt || _alone == 0) { ChunksWith++; return true; }
        ChunksAlone++; return false;
    }
    /// <summary>A chunk's reading phase as the main thread spent it (ticks: with the workers its own reading + waking them + its wait for their blocks;
    /// alone all of the reading) and its blocks. Alone: the last <see cref="Window"/> such chunks before the workers are tried are the baseline -- the main
    /// thread's time per block without the workers, measured right next to the window it is set against (the same mix of chunks: a window is ~8 frames
    /// of the walk). With the workers: every Window chunks, the window's time is set against the baseline's time per block x the window's blocks (each
    /// side's slowest chunk per block dropped: one collection or preemption landing in one chunk) -- won = the workers made the main thread's reading
    /// phase shorter. A lost window parks them for _park chunks (doubled per further loss, up to ParkMax). _park goes back to Park only at a won window
    /// while the running balance of every judged window (the time they saved minus the time they cost) is above zero: won and lost windows that sum to a
    /// loss keep the parks growing, so their cost is bounded by about one window per park. A won window keeps them on; after _stay chunks with them a
    /// fresh baseline is taken (_stay doubled per won stretch up to StayMax, back to Park after a loss). Not counted: the apply phase's reads of slots
    /// another core wrote.</summary>
    public void Done(bool with, long ticks, int blocks)
    {
        if (!_adapt) return;
        if (!with)
        {
            if (_alone <= Window) { ChunksBase++; Add(ref _bT, ref _bB, ref _bMT, ref _bMB, ticks, blocks); }
            if (--_alone == 0) { _wT = _wB = _wMT = _wMB = 0; _wN = 0; }
            return;
        }
        Add(ref _wT, ref _wB, ref _wMT, ref _wMB, ticks, blocks);
        if (++_wN < Window) return;
        long bB = _bB - _bMB, bT = _bT - _bMT, wB = _wB - _wMB, wT = _wT - _wMT;
        long est = bB > 0 ? wB * bT / bB : wT;   // (what the window's blocks would have cost the main thread alone)
        long net = est - wT; Balance += net; WithTicks += wT; AloneEstTicks += est;
        if (net > 0)
        {
            WindowsWon++; if (Balance > 0) _park = Park;
            _withRun += Window;
            if (_withRun >= _stay) { _withRun = 0; _stay = Math.Min(StayMax, _stay * 2); Rebase(Window); }
        }
        else { WindowsLost++; _withRun = 0; _stay = Park; Rebase(_park); _park = Math.Min(ParkMax, _park * 2); }
        _wT = _wB = _wMT = _wMB = 0; _wN = 0;
    }
    /// <summary>The workers sit out the next n chunks; the last Window of them are the next baseline.</summary>
    void Rebase(int n) { _alone = n; _bT = _bB = _bMT = _bMB = 0; }
    static void Add(ref long t, ref long b, ref long mt, ref long mb, long ticks, int blocks)
    {
        t += ticks; b += blocks;
        if (mb == 0 || ticks * mb > mt * blocks) { mt = ticks; mb = blocks; }   // (the slowest chunk per block so far)
    }
}

/// <summary>Kit 14.3 prep (review fix): <c>k143guardtest</c> (Mac / tools builds only) -- the workers' guard (<see cref="K143Guard"/>) on a model of the walk's
/// chunks, without threads: each chunk has a cost per block read alone and one with the workers (seeded jitter of +-10 %, one chunk in 500 thirty times
/// as long: a collection), and the guard decides chunk by chunk. Scenarios: the workers always lose (+50 %), always win (-50 %), lose then win, cost the
/// same, and two where windows alternate -- a small win and a big loss that sum to a loss (the reviewed failure: the old rule, a won window resetting the
/// back-off, kept them in), and a big win and a small loss that sum to a gain. The guard's cost (the main thread's time over always reading alone) must
/// stay under 1 % where they lose, its gain reach most of what they give where they win; the old rule (8f0f87d's policy, given a perfect judge of each
/// window) runs the alternating scenarios as the negative control and must lose more than 3 % in the one that sums to a loss. Exit 0 = PASS.</summary>
[ProfileOnly]
public static class K143GuardTest
{
#if !SHEPHERD_EBOOT
    public static bool Handles(string mode) => mode == "k143guardtest";

    /// <summary>8f0f87d's policy: a window of 64 chunks with the workers judged (here: perfectly, by the true alone cost); won resets the park, lost parks
    /// them for it and doubles it.</summary>
    sealed class OldRule
    {
        int _left, _park = K143Guard.Park, _n; long _net;
        public bool Use() { if (_left > 0) { _left--; return false; } return true; }
        public void Done(bool with, long ticks, long alone)
        {
            if (!with) return;
            _net += alone - ticks; if (++_n < K143Guard.Window) return;
            if (_net > 0) _park = K143Guard.Park; else { _left = _park; _park = Math.Min(K143Guard.ParkMax, _park * 2); }
            _n = 0; _net = 0;
        }
    }

    /// <summary>One scenario: n chunks; cost(w) = the with-workers cost per block in the w-th window of chunks run with the workers (alone: 100).
    /// Returns the cost over always-alone in % (negative = a gain), the share of chunks run with the workers (all, and in the run's second half).</summary>
    static (double costPct, double share, double share2, long won, long lost, int park) Sim(Func<long, double> cost, int n, bool old)
    {
        var g = new K143Guard(true); var o = new OldRule(); ulong x = 0x9E3779B97F4A7C15UL; long withN = 0, with2 = 0; double run = 0, alone = 0;
        for (int c = 0; c < n; c++)
        {
            x = x * 6364136223846793005UL + 1442695040888963407UL;
            double jit = 0.9 + 0.2 * ((x >> 33) / (double)(1UL << 31)); if ((x >> 20) % 500 == 0) jit *= 30;
            int blocks = c % 8 == 7 ? 12 : 32;   // (a pass's last chunk is short)
            long a = (long)(blocks * 100 * jit), w = (long)(blocks * cost(withN / K143Guard.Window) * jit);
            bool use = old ? o.Use() : g.Use();
            long t = use ? w : a; run += t; alone += a;
            if (use) { withN++; if (c >= n / 2) with2++; }
            if (old) o.Done(use, t, a); else g.Done(use, t, blocks);
        }
        return ((run - alone) * 100 / alone, withN / (double)n, with2 / (double)(n - n / 2), g.WindowsWon, g.WindowsLost, g.ParkNow);
    }

    public static int Run()
    {
        const int N = 400_000; int fails = 0;
        void Line(string name, (double costPct, double share, double share2, long won, long lost, int park) r, string want, bool ok, bool old = false)
        {
            if (!ok) fails++;
            Log.Info($"[k143] guardtest {name}{(old ? " (the OLD rule, negative control)" : "")}: cost over always-alone {r.costPct:+0.00;-0.00} %, chunks with the workers {r.share * 100:F1} % (second half {r.share2 * 100:F1} %)" +
                     (old ? "" : $", windows won {r.won} / lost {r.lost}, next park {r.park}") + $" -- want {want}: {(ok ? "PASS" : "FAIL")}");
        }
        var r1 = Sim(_ => 150, N, false); Line("always lose (+50 %)", r1, "cost <= 1 %", r1.costPct <= 1.0);
        var r2 = Sim(_ => 50, N, false); Line("always win (-50 %)", r2, "a gain of >= 45 % (the most: 50 %)", r2.costPct <= -45.0);
        var r3 = Sim(_ => 100, N, false); Line("the same cost", r3, "cost <= 1 %", r3.costPct <= 1.0);
        var r6 = SimSwitch(N); Line("lose (+50 %) for the first quarter, then win (-50 %)", r6, "chunks with the workers in the second half >= 90 %", r6.share2 >= 0.90);
        Func<long, double> altLoss = w => w % 2 == 0 ? 90 : 200, altGain = w => w % 2 == 0 ? 50 : 110;
        var r7 = Sim(altLoss, N, false); Line("windows alternate: win 10 %, lose 100 % (sum a loss)", r7, "cost <= 1 %", r7.costPct <= 1.0);
        var r7o = Sim(altLoss, N, true); Line("windows alternate: win 10 %, lose 100 % (sum a loss)", r7o, "cost > 3 % (the reviewed failure shows)", r7o.costPct > 3.0, true);
        var r8 = Sim(altGain, N, false); Line("windows alternate: win 50 %, lose 10 % (sum a gain)", r8, "a gain (cost < 0)", r8.costPct < 0);
        var r8o = Sim(altGain, N, true); Line("windows alternate: win 50 %, lose 10 % (sum a gain)", r8o, "(reference)", true, true);
        bool pass = fails == 0;
        Log.Info($"[k143] guardtest END {(pass ? "PASS" : "FAIL (" + fails + ")")}");
        Console.WriteLine($"k143guardtest {(pass ? "PASS" : "FAIL")}");
        return pass ? 0 : 1;
    }
    /// <summary>The workers lose (+50 %) in the first quarter of the chunks, then win (-50 %): the guard must take them back in.</summary>
    static (double costPct, double share, double share2, long won, long lost, int park) SimSwitch(int n)
    {
        var g = new K143Guard(true); ulong x = 0x9E3779B97F4A7C15UL; long withN = 0, with2 = 0; double run = 0, alone = 0;
        for (int c = 0; c < n; c++)
        {
            x = x * 6364136223846793005UL + 1442695040888963407UL;
            double jit = 0.9 + 0.2 * ((x >> 33) / (double)(1UL << 31)); if ((x >> 20) % 500 == 0) jit *= 30;
            int blocks = c % 8 == 7 ? 12 : 32;
            long a = (long)(blocks * 100 * jit), w = (long)(blocks * (c < n / 4 ? 150 : 50) * jit);
            bool use = g.Use(); long t = use ? w : a; run += t; alone += a;
            if (use) { withN++; if (c >= n / 2) with2++; }
            g.Done(use, t, blocks);
        }
        return ((run - alone) * 100 / alone, withN / (double)n, with2 / (double)(n - n / 2), g.WindowsWon, g.WindowsLost, g.ParkNow);
    }
#else
    public static bool Handles(string mode) => false;
    public static int Run() => 1;
#endif
}
