using Shepherd.Engine.Native;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.1 render, SHEPHERD_K141_SCENEWALK (Render/K141Render.cs): the world pass's renderer walk over the records that can be drawn.
/// <para>The walk visits Registry.WorldRenderers' snapshot in Objects.All order and first drops every record that is not a component, is
/// destroyed, has no GameObject, whose GameObject is in no scene (asset space: the prefabs and assets the bundles loaded) or is inactive in the
/// hierarchy. Those tests have no side effects. In the intro ~52 % of the ~15,300 records walked a frame are in no scene and ~35 % inactive
/// (MEASURED-M).</para>
/// <para>Two lists, each the snapshot's records (with their snapshot index) that passed the tests up to a point, taken by a walk during which
/// nothing they depend on moved: L1 = past the scene test, valid while the registry's member set (its Version) and the scene of every
/// GameObject that carries a member (NGameObject.SceneEpoch) are unchanged; L2 = also active in the hierarchy, valid while, in addition, no
/// activeSelf and no parent link that can reach a member changed (NGameObject.ActiveEpoch: a change at a GameObject with children or a member
/// component; activeInHierarchy is a function of exactly the activeSelf and parent links of a member's GameObject and its ancestors). A record
/// left out keeps failing its tests while its list is valid: its type never changes, a destroyed record never comes back, its scene /
/// activeness cannot change without the epoch. A component with no GameObject yet stays IN both lists (a component is bound before its
/// GameObject is set; a classification in between -- the bind log's 262,144 cut -- would see it so). The walk takes L2 when valid, else L1
/// (and builds L2), else the full snapshot (and builds both). When an epoch moves under a list walk (game code inside the walk: a SpriteShape's
/// OnWillRenderObject), the walk goes on from the same place in the snapshot, every test as before, and that pass builds nothing. The pass
/// still takes the registry's snapshot as before (the same drain, the same pooled copy, the same disposal): the lists only decide which of its
/// records are read -- by index, never through a second enumerator (an enumerator's Dispose gives the pooled array back: the row's first check
/// run caught a walk reading a re-rented array). The records skipped are exactly those the full walk would have dropped at those tests: the
/// items, their order, the sequence numbers and the culling are the full walk's. SHEPHERD_K141_SCENEWALK=check compares, at every pass that
/// uses a list, the list with the full walk's tests before the walk and, after it, that every record those tests pass was read (Mac test
/// SHEPHERD_K141_SWFALL=1 forces the fallback on every list walk; vita/notes/kit14-1-render.md has the runs).</para>
/// <para>Memory: two arrays a list (the references, the snapshot indices: 8 bytes an entry on the Vita), grown by doubling from 256 entries as
/// a build fills them (never sized from the snapshot): the intro's ~7,400 + ~2,000 entries sit in 8,192 + 2,048..4,096 slots, ~80-96 KiB of GC
/// heap (DERIVED; the [k141] line prints the slots held). The slots are kept for the session, as a List's are (at most twice the largest list
/// built); the references are cleared at the next frame's start once a list is stale, so a scene change never keeps the old scene's records
/// alive.</para></summary>
public static partial class SceneRenderer
{
    static NObj[] _l1, _l2; static int[] _p1, _p2; static int _n1, _n2;
    static int _v1, _se1, _v2, _se2, _ae2; static bool _ok1, _ok2;
    static bool _b1, _b2; static int _bv, _bse, _bae;   // a build in progress
    static bool _swSaid;
    /// <summary>Counts (the [k141] line every 1000 frames; the profiler's count rows): passes that walked L2 / L1, lists built, builds dropped,
    /// walks that went on in the snapshot, records skipped, check differences.</summary>
    internal static long SwUsed2, SwUsed1, SwBuilt1, SwBuilt2, SwDropped, SwFell, SwSkipped, SwCheckDiff, SwWhyV, SwWhyS, SwWhyA, SwGrown;
    /// <summary>SHEPHERD_K141_SCENEWALK=check, after the walk: list walks checked (those that took the fallback among them), records the full
    /// walk's tests pass that the walk did not read, walks not checked (game code moved an epoch inside the walk: the full walk's tests at its
    /// end are not the ones it ran); the fallbacks the Mac test forced (SHEPHERD_K141_SWFALL=1).</summary>
    internal static long SwReadChecks, SwReadChecksFell, SwReadMiss, SwReadSkipped, SwFallForced;
    static bool[] _swRead;

    /// <summary>The first world pass of the run, in every arm: the rows' line (Render/K141Render.cs).</summary>
    internal static void K141Say() { if (_swSaid) return; _swSaid = true; Log.Info(K141Render.Describe()); }

    /// <summary>The pass's walk: 2 = L2, 1 = L1, 0 = the full snapshot (after the snapshot was taken: the registry is drained).</summary>
    static int SwMode()
    {
        int v = Registry.WorldRenderers.RawVersion, se = NGameObject.SceneEpoch;
        if (_ok2 && _v2 == v && _se2 == se && _ae2 == NGameObject.ActiveEpoch) return 2;
        if (_ok2) { if (_v2 != v) SwWhyV++; else if (_se2 != se) SwWhyS++; else SwWhyA++; }   // (why the active list could not be used)
        if (_ok1 && _v1 == v && _se1 == se) return 1;
        return 0;
    }
    /// <summary>A walk starts: mode 0 builds L1 and L2, mode 1 builds L2 (into the list not being read).</summary>
    static void SwBegin(int mode, int count)
    {
        _b1 = mode == 0; _b2 = mode <= 1; _bv = Registry.WorldRenderers.RawVersion; _bse = NGameObject.SceneEpoch; _bae = NGameObject.ActiveEpoch;
        if (_b1) { if (_l1 == null) { _l1 = new NObj[256]; _p1 = new int[256]; } else Array.Clear(_l1, 0, _n1); _n1 = 0; _ok1 = false; }
        if (_b2) { if (_l2 == null) { _l2 = new NObj[256]; _p2 = new int[256]; } else Array.Clear(_l2, 0, _n2); _n2 = 0; _ok2 = false; }
    }
    static void SwAdd1(NObj o, int i) { if (_b1) { if (_n1 == _l1.Length) SwGrow(ref _l1, ref _p1, _n1); _l1[_n1] = o; _p1[_n1++] = i; } }
    static void SwAdd2(NObj o, int i) { if (_b2) { if (_n2 == _l2.Length) SwGrow(ref _l2, ref _p2, _n2); _l2[_n2] = o; _p2[_n2++] = i; } }
    /// <summary>A full list's arrays doubled (its n entries copied; non-generic Array.Copy: no new generic instantiation on the device path).</summary>
    static void SwGrow(ref NObj[] l, ref int[] p, int n)
    {
        var nl = new NObj[n * 2]; var np = new int[n * 2]; Array.Copy(l, nl, n); Array.Copy(p, np, n); l = nl; p = np; SwGrown++;
    }
    /// <summary>The walk ended: a list is kept when nothing it depends on moved during the walk (and the walk did not go on in the snapshot).</summary>
    static void SwEnd(bool fell)
    {
        bool same = !fell && Registry.WorldRenderers.RawVersion == _bv && NGameObject.SceneEpoch == _bse;
        if (_b1) { if (same) { _ok1 = true; _v1 = _bv; _se1 = _bse; SwBuilt1++; } else { SwDropped++; Array.Clear(_l1, 0, _n1); _n1 = 0; } }
        if (_b2) { if (same && NGameObject.ActiveEpoch == _bae) { _ok2 = true; _v2 = _bv; _se2 = _bse; _ae2 = _bae; SwBuilt2++; } else { SwDropped++; Array.Clear(_l2, 0, _n2); _n2 = 0; } }
        _b1 = _b2 = false;
    }
    /// <summary>Every frame's start: a list that can no longer be used is let go (its records are not kept alive through a scene change).</summary>
    internal static void SwDropStale()
    {
        int v = Registry.WorldRenderers.RawVersion, se = NGameObject.SceneEpoch;
        if (_n1 > 0 && (!_ok1 || _v1 != v || _se1 != se)) { Array.Clear(_l1, 0, _n1); _n1 = 0; _ok1 = false; }
        if (_n2 > 0 && (!_ok2 || _v2 != v || _se2 != se || _ae2 != NGameObject.ActiveEpoch))
        {
            if (_ok2) { if (_v2 != v) SwWhyV++; else if (_se2 != se) SwWhyS++; else SwWhyA++; }
            Array.Clear(_l2, 0, _n2); _n2 = 0; _ok2 = false;
        }
    }
    /// <summary>SHEPHERD_K141_SCENEWALK=check: the list about to be walked against the full walk's tests over the snapshot (counted, logged).</summary>
    static void SwCheck(in Objects.Snap snap, int mode)
    {   // (a record the list holds that the tests now drop -- destroyed since -- is harmless: the walk reads it and drops it; one MISSING is not)
        NObj[] l = mode == 2 ? _l2 : _l1; int[] p = mode == 2 ? _p2 : _p1; int n = mode == 2 ? _n2 : _n1, k = 0, miss = 0; string first = null;
        for (int i = 0; i < snap.Count; i++)
        {
            var o = snap[i];
            bool pass = o is NComponent r && !r.Destroyed && (r.Go == null || (r.Go.Scene != 0 && (mode != 2 || r.Go.ActiveInHierarchy)));
            bool held = k < n && p[k] == i && ReferenceEquals(l[k], o);
            if (k < n && p[k] == i) k++;
            if (pass && !held) { miss++; first ??= $"'{(o as NComponent)?.Go?.Name}' (snapshot {i})"; }
        }
        if (miss > 0) { SwCheckDiff += miss; Log.Warn($"[k141] scene walk CHECK (L{mode}): {miss} records the full walk reads are missing from the list (f{Runtime.Time.FrameCount}): first {first}"); }
    }
#if !SHEPHERD_EBOOT
    /// <summary>The after-walk check's marks (one per snapshot record: read by this walk), cleared for each checked walk.</summary>
    static bool[] SwReadMarks(int count) { if (_swRead == null || _swRead.Length < count) _swRead = new bool[Math.Max(256, count * 2)]; else Array.Clear(_swRead, 0, count); return _swRead; }
    /// <summary>SHEPHERD_K141_SCENEWALK=check, after a list walk: every record the full walk's first tests pass (a component, not destroyed, and
    /// no GameObject yet or in a scene and active) was read by the walk -- through its list or, after a fallback, the rest of the snapshot.</summary>
    static void SwCheckRead(in Objects.Snap snap, bool[] read, int mode, bool fell, bool natural)
    {
        if (natural) { SwReadSkipped++; return; }   // (game code moved a scene / an activeness inside the walk: the tests now are not the walk's)
        SwReadChecks++; if (fell) SwReadChecksFell++;
        int miss = 0; string first = null;
        for (int i = 0; i < snap.Count; i++)
        {
            if (read[i] || snap[i] is not NComponent r || r.Destroyed) continue;
            if (r.Go == null || (r.Go.Scene != 0 && r.Go.ActiveInHierarchy)) { miss++; first ??= $"'{r.Go?.Name}' (snapshot {i})"; }
        }
        if (miss > 0) { SwReadMiss += miss; Log.Warn($"[k141] scene walk CHECK after the walk (L{mode}{(fell ? ", fallback" : "")}): {miss} records the full walk reads were not read (f{Runtime.Time.FrameCount}): first {first}"); }
    }
#endif
    internal static string SwStats() => $"walk lists: {SwUsed2} passes walked the active list, {SwUsed1} the in-scene list; built {SwBuilt1} in-scene / {SwBuilt2} active, {SwDropped} builds dropped (a scene / activeness moved during the walk), {SwFell} walks went on in the snapshot, {SwSkipped} records skipped; the active list stale by the member set {SwWhyV}, a scene {SwWhyS}, an activeness {SwWhyA}; the lists hold {_n1} / {_n2} entries in {(_l1?.Length ?? 0)} / {(_l2?.Length ?? 0)} slots ({((_l1?.Length ?? 0) + (_l2?.Length ?? 0)) * 8 / 1024} KiB at 8 bytes a slot, grown {SwGrown} times)"
        + (K141Render.SceneWalkCheck ? $", check: {SwCheckDiff} differ before the walk; after the walk {SwReadMiss} not read in {SwReadChecks} walks checked ({SwReadChecksFell} with the fallback, {SwReadSkipped} not checked: game code moved an epoch), {SwFallForced} fallbacks forced (test)" : "");
}
