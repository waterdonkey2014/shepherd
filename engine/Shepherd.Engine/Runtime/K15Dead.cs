using System.Runtime.InteropServices;
using Shepherd.Engine.Native;
using UnityEngine;
using UObject = UnityEngine.Object;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 15 memdive (vita/notes/kit15-memdive.md): destroyed objects the engine itself kept alive.
/// A destroyed record keeps its links (Go / Components / Parent / Children / Managed), so ONE engine reference to ONE destroyed record keeps
/// the whole destroyed hierarchy and every managed object under it: a menu opened and closed once stayed in memory, whole, for the session.
/// The census tool that names the holders is Diag/MemReport.Dead.cs (SHEPHERD_CENSUS_DEAD, Mac). Two rows, each with its switch:
///
/// 1. SHEPHERD_K15_DEADREFS=1|0 (default ON; 0 = kit 14.4): the engine's own references to destroyed records are dropped when the record dies.
///    (a) a recycled transform memo waiting in the free list forgets its parent transform and its cold part (NewMemo resets both before the
///        memo is used again: the same values either way) -- the free list held up to 1,024 destroyed transforms, each with its hierarchy;
///    (b) a destroyed animator's runtime leaves AnimatorRuntime's map at once (kit 13's purge did it only inside a covered collection, which
///        kit 14.3 / 14.4's loading screens never made; the map is only looked up by a live animator's record);
///    (c) the title prompt's cached text record (Runtime/K12PressX.cs) is forgotten when that record is destroyed (it was tested for
///        "destroyed" only while the title waited, so it kept the title's destroyed scene for the session).
/// 2. SHEPHERD_K15_LOOSE=1|0 (default ON; 0 = kit 14.4): Unity's unload of unused assets for ScriptableObjects made at run time. Unity destroys
///    a ScriptableObject nothing reaches at every non-additive scene load and every Resources.UnloadUnusedAssets call; the engine's registries
///    kept every one for the session, and with it whatever its fields point at (a localisation target keeps its destroyed text component and
///    that text's character tables). Inside a full collection the engine already makes at such a point (Runtime/K13Unload.Collect), each
///    candidate leaves the registries for that one collection and is tied to its managed object as an ephemeron (kit 13's mechanism): reached
///    by anything but the registries, it goes back exactly where it was; reached by nothing, it is gone with its managed object. Candidates:
///    made at run time by ScriptableObject.CreateInstance (no file), a plain record, in no engine list, not DontDestroyOnLoad, hide flags
///    without DontUnloadUnusedAsset, a managed type with no finalizer and no OnDisable / OnDestroy (Unity would call them: those stay). Its
///    instance id and its entry stay as a tombstone, so every later object gets the id and the place it got before. What the game can observe:
///    an enumeration of every loaded object of such a type (Resources.FindObjectsOfTypeAll) no longer returns an instance nothing referenced
///    -- as in Unity after the same scene load. It never releases at a point where Unity would not have.
///    SHEPHERD_K15_LOOSE_EARLY=1|0 (default OFF since the verify round: 1 = opt in, a test arm): UNDER MEMORY PRESSURE ONLY -- the memory ladder at its
///    step 3 (the host's level: the GC heap or newlib near its limit) -- the same test also runs in a full collection of its own: once as a
///    piece of that ladder step, and again while the level stays there whenever 1,000 more records have been destroyed (a closed menu) and
///    600 frames have passed. That is BEFORE Unity's next scene load, so there the row is not Unity's timing: an instance nothing references
///    leaves an all-objects-of-a-type enumeration earlier than in Unity. It is the choice between that and the memory guard ending the
///    session (without it every opened and closed menu's texts stay until the next scene load). Never without pressure. OFF by default:
///    a default may change no game-visible answer except as a documented fidelity fix, and this one changes what the game's own
///    Resources.FindObjectsOfTypeAll / Object.FindObjectsOfType calls (both hit on the walk) can return, at a time Unity would not; it was
///    proven only with the ladder's level forced, and each rise costs one full collection. In the ladder's step 3 it runs AFTER the step's
///    built-in pieces (Runtime/MemLadder.cs), so its collection also reclaims what they dropped.
///    Two answers differ from Unity's and are named here: Resources.InstanceIDIsValid / Object.DoesObjectWithInstanceIDExist still say "yes" for a
///    released object's id (its tombstone; Unity says no once it destroyed the object), and a type with OnDisable / OnDestroy is never
///    released (Unity would call them and release it).</summary>
[ProfileOnly]
public static class K15Dead
{
    static readonly string RefsMode = Environment.GetEnvironmentVariable("SHEPHERD_K15_DEADREFS") ?? "", LooseMode = Environment.GetEnvironmentVariable("SHEPHERD_K15_LOOSE") ?? "";
    public static readonly bool Refs = RefsMode != "0";
#if !SHEPHERD_NO_K13WALKC
    public static readonly bool Loose = LooseMode != "0" && K13Unload.Master;
#else
    public static readonly bool Loose = false;   // (a build without kit 13's release code: Runtime/K13Unload.cs is not in it)
#endif
    public static readonly bool LooseEarly = Loose && Environment.GetEnvironmentVariable("SHEPHERD_K15_LOOSE_EARLY") == "1";   // (verify round: opt-in)
    public static int MemoRefs, Animators, Prompts, LoosePasses, LooseTested, LooseReleased, LooseMade, EarlyPasses, EarlyReleased; static double _looseMs;
    /// <summary>Objects.Kill: every destroyed record (the early release's "something died since the last one").</summary>
    public static int Kills;
    static int _killsAtEarly, _lastEarly = -100000; static bool _registered;
    sealed class LoosePiece : MemLadder.IRelease
    {
        public string Name => "run-time ScriptableObjects nothing reaches (a full collection; beyond the pieces before it)";
        public long Release() => Math.Max(0, Early("the memory ladder's step") - MemLadder.StepSoFar);   // (what the step's earlier pieces dropped is in their figures: not counted twice)
    }
    /// <summary>Boot (once, the Vita host only): the early release joins the memory ladder's step 3.</summary>
    public static void Register() { if (_registered || !LooseEarly || !Profile.Vita || !Diag.VitaHost.On) return; _registered = true; MemLadder.Register(MemLadder.ImageCaches, new LoosePiece()); }
    static long Early(string why)
    {
        if (!LooseEarly || _madeN == 0) return 0;
        long u0 = GC.GetTotalMemory(false); int r0 = LooseReleased; var sw = System.Diagnostics.Stopwatch.StartNew();
        Collect();
        _lastEarly = Time.FrameCount; _killsAtEarly = Kills; EarlyPasses++; EarlyReleased += LooseReleased - r0;
        long u1 = GC.GetTotalMemory(false);
        Log.Info($"[k15] loose objects, EARLY (under memory pressure: {why}): a full collection {sw.Elapsed.TotalMilliseconds:F0} ms, {LooseReleased - r0} released, GC heap in use {u0 / 1048576.0:F1} -> {u1 / 1048576.0:F1} MiB");
        return Math.Max(0, u0 - u1);
    }

    // ---- row 2: the run-time ScriptableObjects, by instance id (ints: the list itself keeps nothing alive). In chunks of 1,024: no array of
    // this row is a large object, however many are made (a list grown past 8,000 bytes would ask for a new section at a full heap). ----
    const int ChunkBits = 10, ChunkSize = 1 << ChunkBits;
    static int[][] _made = new int[16][]; static int _madeN;
    static void MadeAdd(int id)
    {
        int c = _madeN >> ChunkBits;
        if (c == _made.Length) Array.Resize(ref _made, c * 2);
        (_made[c] ??= new int[ChunkSize])[_madeN & (ChunkSize - 1)] = id; _madeN++;
    }
    static int MadeAt(int i) => _made[i >> ChunkBits][i & (ChunkSize - 1)];
    /// <summary>ScriptableObject.CreateInstance bound a record made at run time.</summary>
    public static void Made(NObj n) { if (Loose && n != null && n.GetType() == typeof(NObj)) { MadeAdd(n.InstanceId); LooseMade++; } }

#if !SHEPHERD_NO_K13WALKC
    static bool Candidate(NObj n) =>
        !n.Destroyed && !n.DontDestroy && n.InstanceId < 0 && !n.HasSource && n.RegMask == 0 && n.GetType() == typeof(NObj) &&
        n.Managed is ScriptableObject && (n.HideFlags & 32) == 0 && K13Unload.TypeOk(n.Managed.GetType());

    /// <summary>One batch of candidates around the collection: at most 900, so each of its arrays is a small object.</summary>
    sealed class Batch
    {
        public const int Max = 900;
        public readonly int[] Idx = new int[Max]; public readonly IntPtr[] Ptr = new IntPtr[Max]; public readonly GCHandle[] H = new GCHandle[Max];
        public readonly K13Unload.Tie Tie = new(Max); public int N; public Batch Next;
    }
    /// <summary>The engine's full collection at a release point (K13Unload.Collect's GC.Collect): with the row on, the unreached run-time
    /// ScriptableObjects go inside it.</summary>
    public static void Collect()
    {
        if (!Loose || _madeN == 0 || !Objects.SlotsExact) { GC.Collect(); return; }
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Batch first = null, cur = null; int c = 0, rel = 0, m = 0;
        // 1. ids whose record is gone leave the list (compacted in place; nothing here allocates, so the list is whole whatever happens below)
        for (int i = 0; i < _madeN; i++)
        {
            int id = MadeAt(i);
            if (!Objects.ById.TryGetValue(id, out var n) || n.Destroyed || n.InstanceId != id) continue;   // (killed, or a tombstone)
            _made[m >> ChunkBits][m & (ChunkSize - 1)] = id; m++;
        }
        _madeN = m;
        try
        {
            // 2. the candidates, in the order they were made
            for (int i = 0; i < _madeN; i++)
            {
                if (!Objects.ById.TryGetValue(MadeAt(i), out var n) || !Candidate(n)) continue;
                if (cur == null || cur.N == Batch.Max)
                {
                    var b = new Batch(); b.Tie.Arm();   // (armed before its first record is detached: kit 13's rule)
                    if (cur == null) first = b; else cur.Next = b;
                    cur = b;
                }
                int k = cur.N; cur.Ptr[k] = n.Ptr;
                cur.H[k] = GCHandle.Alloc(n, GCHandleType.WeakTrackResurrection);
                cur.Tie.Add(k, n.Managed, n);
                cur.Idx[k] = Objects.K13Detach(n);
                cur.N = k + 1; c++;
            }
            GC.Collect();
            for (var b = first; b != null; b = b.Next) b.Tie.KeepAlive();
        }
        finally
        {
            // back, or gone (also after a failure part-way: every record detached so far is restored or dropped)
            for (var b = first; b != null; b = b.Next)
                for (int k = 0; k < b.N; k++)
                {
                    if (!b.H[k].IsAllocated) continue;
                    var n = b.H[k].Target as NObj; b.H[k].Free();
                    if (n != null) { Objects.K13Restore(n, b.Idx[k]); continue; }
                    Objects.K13Drop(b.Idx[k], b.Ptr[k], null); rel++;
                }
        }
        sw.Stop();
        if (c == 0) return;
        LoosePasses++; LooseTested += c; LooseReleased += rel; _looseMs += sw.Elapsed.TotalMilliseconds;
        if (rel > 0) Log.Info($"[k15] loose objects: {c} run-time ScriptableObjects tested inside the collection, {rel} reached by nothing and released, {c - rel} still reached (back in place); tombstones {Objects.K13Tombs}");
    }
#else
    public static void Collect() => GC.Collect();
#endif
    // ---- TEST ONLY: SHEPHERD_K15_RELEASE_AT=<frame>[,<frame>...] -- the engine's full collection (K13Unload.Collect: the covered-frame cleanup's)
    // after those frames, wherever the frame is: a release point for a test run. ----
    static readonly HashSet<int> _at = ParseAt();
    static HashSet<int> ParseAt()
    {
        var v = Environment.GetEnvironmentVariable("SHEPHERD_K15_RELEASE_AT"); if (string.IsNullOrEmpty(v)) return null;
        var h = new HashSet<int>(); foreach (var p in v.Split(',')) if (int.TryParse(p, out var f)) h.Add(f);
        return h.Count > 0 ? h : null;
    }
    public static void After(int frame)
    {
        // the early release's second trigger: the level still at step 3 or above, 1,000 more records destroyed, 600 frames since the last
        if (LooseEarly && MemLadder.Level >= MemLadder.ImageCaches && Kills - _killsAtEarly >= 1000 && frame - _lastEarly >= 600 && _madeN > 0) Early("1,000 more records destroyed");
        if (_at == null || !_at.Contains(frame)) return;
        long u0 = GC.GetTotalMemory(false); var sw = System.Diagnostics.Stopwatch.StartNew();
        K9House.BeforeCollect();
#if !SHEPHERD_NO_K13WALKC
        var note = K13Unload.Collect();
#else
        string note = null; GC.Collect();
#endif
        Log.Info($"[k15] TEST release point after f{frame} (SHEPHERD_K15_RELEASE_AT): full collection {sw.Elapsed.TotalMilliseconds:F0} ms, GC heap in use {u0 / 1048576.0:F1} -> {GC.GetTotalMemory(false) / 1048576.0:F1} MiB{note}");
    }

    public static string Summary() =>
        $"[k15] dead references {(Refs ? "ON" : "off (SHEPHERD_K15_DEADREFS=0: kit 14.4)")}: {MemoRefs:N0} recycled memos forgot their parent, {Animators:N0} destroyed animators' runtimes dropped at once, {Prompts:N0} title prompt record(s) forgotten | " +
        $"loose objects {(Loose ? "ON" : "off (SHEPHERD_K15_LOOSE=0: kit 14.4)")}: {LooseMade:N0} run-time ScriptableObjects made, {LoosePasses} release(s) inside the engine's full collections, {LooseTested:N0} tested, {LooseReleased:N0} released ({_looseMs:F0} ms with the collections); early (under memory pressure) {(LooseEarly ? "ON (SHEPHERD_K15_LOOSE_EARLY=1)" : "off (opt-in: SHEPHERD_K15_LOOSE_EARLY=1)")}: {EarlyPasses} collection(s) of its own, {EarlyReleased:N0} released";
}
