using System.Reflection;
using Shepherd.Engine.Native;

namespace Shepherd.Engine.Diag;

#if !SHEPHERD_EBOOT
/// <summary>Kit 14.3 mem, row (b)'s measurement (vita/notes/kit14-3-mem.md; Mac only, never in an eboot; off unless set): what a Spine
/// skeleton's animations hold, and how much of it a route ever plays. SHEPHERD_K143_ANIMCENSUS=&lt;from&gt;-&lt;to&gt;: every frame in the range, the
/// animation of every track entry (and each entry's mixing-from chain) of the AnimationStates found at the last re-listing is marked PLAYED,
/// and so is every animation an AnimationReferenceAsset holds -- the list of live AnimationStates is re-made only every 20 frames (a skeleton
/// that lives less than that between two listings, or an animation set and replaced within one frame, is not seen), and an animation only
/// looked up (SkeletonData.FindAnimation: AnimationStateData.SetMix, a start animation, a Duration read) without being played is not counted:
/// "played" is a LOWER bound, "never played" an UPPER bound (verify round); at &lt;to&gt;, for every SkeletonData that a SkeletonDataAsset holds: its animations, and per
/// animation the objects its timelines (and its timeline id set) reach that nothing else of any skeleton reaches -- each sized by the
/// Mac census's projected 32-bit Mono rules (Diag/MemReport.Census.cs). An object two or more animations reach (and nothing else) is
/// "shared among animations". One line per skeleton, a total line; read-only (nothing changes).</summary>
[ProfileOnly]
public static class SpineAnimCensus
{
    static readonly int From = -1, To = -1;
    public static readonly bool On;
    /// <summary>SHEPHERD_K143_ANIMCENSUS_TABLE=0: the sharing table's kept arrays are NOT counted as held elsewhere (the first measurement's view).</summary>
    static readonly bool TableHeld = Environment.GetEnvironmentVariable("SHEPHERD_K143_ANIMCENSUS_TABLE") != "0";
    static SpineAnimCensus()
    {
        var s = Environment.GetEnvironmentVariable("SHEPHERD_K143_ANIMCENSUS");
        if (string.IsNullOrEmpty(s)) return;
        var p = s.Split('-');
        if (p.Length == 2 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b) && b >= a)
        {
            From = a; To = b; On = true;
            // kit 14.4 spine (b): with the --spine-lazyanim spine-unity.dll every animation a SkeletonData answers is marked LOOKED UP from the
            // session's start (any thread): what a form that builds an animation when it is first asked for would have built.
            Shepherd.Hooks.SpineAnim.OnFound = (an, sd) => { if (an != null) lock (_looked) { _looked.Add(an); _lookups++; } };
            Shepherd.Hooks.SpineAnim.OnAll = sd => { lock (_looked) { _allAsked.Add(sd); _lookups++; } };
        }
        else Log.Warn($"[animcensus14] SHEPHERD_K143_ANIMCENSUS={s}: want <from>-<to>");
    }
    const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static readonly Dictionary<(Type, string), FieldInfo> _f = new();
    static object F(object o, string n)
    {
        if (o == null) return null;
        var t = o.GetType();
        if (!_f.TryGetValue((t, n), out var fi)) { for (var c = t; c != null && fi == null; c = c.BaseType) fi = c.GetField(n, I | BindingFlags.DeclaredOnly); _f[(t, n)] = fi; }
        return fi?.GetValue(o);
    }
    static IEnumerable<object> Items(object exposedList)
    {
        if (exposedList == null) yield break;
        int n = F(exposedList, "Count") is int c ? c : 0; var a = F(exposedList, "Items") as Array;
        for (int i = 0; i < n && a != null && i < a.Length; i++) { var x = a.GetValue(i); if (x != null) yield return x; }
    }
    static bool Is(object o, string name) { for (var t = o?.GetType(); t != null; t = t.BaseType) if (t.Name == name) return true; return false; }

    static readonly HashSet<object> _played = new(ReferenceEqualityComparer.Instance);
    static readonly HashSet<object> _looked = new(ReferenceEqualityComparer.Instance), _allAsked = new(ReferenceEqualityComparer.Instance);
    static long _lookups;
    static readonly List<object> _states = new();
    static int _frames, _scans;

    public static void After(int frame)
    {
        if (!On || frame < From || frame > To) return;
        try
        {
            _frames++;
            if ((frame - From) % 20 == 0 || frame == To)
            {   // the live AnimationStates (and every AnimationReferenceAsset's animation), refreshed every 20 frames: the object list is long
                _scans++; _states.Clear();
                foreach (var n in Objects.All.ToArray())
                {
                    var m = n.Managed; if (m == null) continue;
                    var tn = m.GetType().Name;
                    if (tn == "AnimationReferenceAsset") { if (F(m, "animation") is { } ra) _played.Add(ra); continue; }
                    if (F(m, "state") is { } st && Is(st, "AnimationState")) _states.Add(st);
                }
            }
            foreach (var st in _states)
                foreach (var te in Items(F(st, "tracks")))
                    for (var e = te; e != null; e = F(e, "mixingFrom")) if (F(e, "animation") is { } an) _played.Add(an);
            if (frame == To) Finish(frame);
        }
        catch (Exception e) { Log.Warn($"[animcensus14] f{frame}: {e.GetBaseException().Message}"); }
    }

    static void Finish(int frame)
    {
        MemReport.EnsureCensusInit();
        // every SkeletonData a SkeletonDataAsset holds (two assets of one skeleton file each hold their own: kit 14.1's read once)
        var datas = new List<(string asset, object data)>();
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var n in Objects.All.ToArray())
        {
            var m = n.Managed; if (m == null || m.GetType().Name != "SkeletonDataAsset") continue;
            if (F(m, "skeletonData") is { } sd && seen.Add(sd)) datas.Add(((m as UnityEngine.Object)?.name ?? "?", sd));
        }
        var anims = new List<(int data, object anim)>();
        var animSet = new HashSet<object>(ReferenceEqualityComparer.Instance);
        for (int d = 0; d < datas.Count; d++) foreach (var a in Items(F(datas[d].data, "animations"))) if (animSet.Add(a)) anims.Add((d, a));
        // everything the skeletons reach with every animation's timelines and id set cut off (the animation objects themselves and their names count here)
        var other = new HashSet<object>(ReferenceEqualityComparer.Instance);
        var stack = new Stack<object>(); var refs = new List<object>();
        foreach (var (_, sd) in datas) if (other.Add(sd)) stack.Push(sd);
        // the read-time array sharing's table (Runtime/SpineReadShare.cs) holds every array it kept for the rest of the session: those arrays stay
        // whatever happens to the animations, so they count as held by something else (TableHeld: the same walk without this root, for the line)
        var tableHeld = new HashSet<object>(ReferenceEqualityComparer.Instance);
        if (TableHeld && typeof(Runtime.SpineReadShare).GetField("_a", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) is object[] kept)
            foreach (var k in kept) if (k != null) { tableHeld.Add(k); if (other.Add(k)) stack.Push(k); }
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            refs.Clear();
            if (animSet.Contains(o)) { if (F(o, "name") is { } nm) refs.Add(nm); }
            else MemReport.RefsOf(o, refs);
            foreach (var x in refs) if (x is not UnityEngine.Object && other.Add(x)) stack.Push(x);
        }
        // per animation: what its timelines reach outside 'other'; an object reached by two animations is shared among them
        var owner = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);   // object -> the animation index that reached it first; -1 = shared
        var reach = new List<object>[anims.Count];
        for (int i = 0; i < anims.Count; i++)
        {
            var mine = reach[i] = new List<object>();
            var local = new HashSet<object>(ReferenceEqualityComparer.Instance);
            foreach (var start in new[] { F(anims[i].anim, "timelines"), F(anims[i].anim, "timelineIds") })
                if (start != null && !other.Contains(start) && local.Add(start)) stack.Push(start);
            while (stack.Count > 0)
            {
                var o = stack.Pop(); mine.Add(o);
                refs.Clear(); MemReport.RefsOf(o, refs);
                foreach (var x in refs) if (x is not UnityEngine.Object && !other.Contains(x) && local.Add(x)) stack.Push(x);
            }
            foreach (var o in mine) owner[o] = owner.TryGetValue(o, out var w) && w != i ? -1 : i;
        }
        // kit 14.4 spine (b): "played" below = seen played by the listing OR answered by a lookup (FindAnimation / an Animations getter's data)
        int seenPlayed = 0, lookedUp = 0, lookedOnly = 0; long lookups;
        lock (_looked)
        {
            lookups = _lookups;
            foreach (var (d, an) in anims)
            {
                bool lk = _looked.Contains(an) || _allAsked.Contains(datas[d].data), pl = _played.Contains(an);
                if (pl) seenPlayed++; if (lk) lookedUp++; if (lk && !pl) lookedOnly++;
                if (lk) _played.Add(an);
            }
        }
        long allOwn = 0, allShared = 0, unOwn = 0, allOther = 0; int allN = 0, allPlayed = 0; long allObjs = 0, unObjs = 0;
        var sharedUnplayedOnly = new HashSet<object>(ReferenceEqualityComparer.Instance); var sharedPlayed = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var o in other) allOther += MemReport.Size32Of(o);
        var per = new (long own, long shared, long unOwn, int n, int played, long objs)[datas.Count];
        for (int i = 0; i < anims.Count; i++)
        {
            bool played = _played.Contains(anims[i].anim); int d = anims[i].data;
            long own = 0, sh = 0; long objs = 0;
            foreach (var o in reach[i])
            {
                long s = MemReport.Size32Of(o); objs++;
                if (owner[o] == i) own += s;
                else { sh += s; if (played) sharedPlayed.Add(o); else sharedUnplayedOnly.Add(o); }
            }
            per[d].own += own; per[d].shared += sh; per[d].n++; per[d].objs += objs; if (played) per[d].played++; else { per[d].unOwn += own; unObjs += objs; }
            allOwn += own; allN++; allObjs += objs; if (played) allPlayed++; else unOwn += own;
        }
        sharedUnplayedOnly.ExceptWith(sharedPlayed);
        long shAll = 0, shUn = 0; foreach (var o in owner.Keys) if (owner[o] == -1) shAll += MemReport.Size32Of(o); foreach (var o in sharedUnplayedOnly) shUn += MemReport.Size32Of(o);
        allShared = shAll;
        static string M(long b) => $"{b / 1048576.0:F2} MiB";
        for (int d = 0; d < datas.Count; d++)
            if (per[d].n > 0)
                Log.Info($"[animcensus14] f{frame} '{datas[d].asset}': {per[d].n} animations, {per[d].played} played over f{From}-f{To}; the animations' own objects {M(per[d].own)} ({per[d].objs:N0} objects incl. shared), of them the never-played {M(per[d].unOwn)}");
        Log.Info($"[animcensus14] f{frame} LOOKUPS (kit 14.4; 0 unless spine-unity.dll is the --spine-lazyanim rewrite): {lookups} hook calls since the start, {lookedUp} of {anims.Count} animations answered by a lookup ({_allAsked.Count} skeleton data(s) asked for every animation), {seenPlayed} seen played by the listing, {lookedOnly} looked up but never seen played; 'played' in the lines here = either");
        Log.Info($"[animcensus14] f{frame} TOTAL over {datas.Count} skeleton datas, {_frames} frames sampled ({_scans} scans for AnimationStates): {allN} animations, {allPlayed} played; their timelines hold {M(allOwn)} of their own + {M(allShared)} shared among animations "
               + $"({allObjs:N0} object visits); the never-played animations' own {M(unOwn)} + shared only among never-played ones {M(shUn)} = {M(unOwn + shUn)} (32-bit Mono, projected); "
               + $"everything else the skeleton datas reach {M(allOther)}" + (TableHeld ? $" (with the read-time sharing table's {tableHeld.Count:N0} kept arrays, held for the session: counted as held elsewhere)" : " (the sharing table's kept arrays NOT counted as held elsewhere: SHEPHERD_K143_ANIMCENSUS_TABLE=0)"));
    }
}
#else
[ProfileOnly]
public static class SpineAnimCensus { public static readonly bool On = false; public static void After(int frame) { } }
#endif
