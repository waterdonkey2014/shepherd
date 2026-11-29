namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.4 fixes (vita/notes/kit14-4-fixes.md): two engine rules made Unity's, each with its own switch; SHEPHERD_K144_FIXES=0 turns
/// every row of this file off (= kit 14.3).
/// <list type="bullet">
/// <item>MatClone (SHEPHERD_K144_MATCLONE, default on): Object.Instantiate of a Material -- also what Renderer.material / materials do to make
/// a renderer's own copies (Icalls/RendererIcalls.cs Instances) -- makes a MATERIAL record: the source's shader, every property value, its
/// keywords and its render queue, as Unity's copy has them (the same copy Material(Material) makes: RenderIcalls CreateWithMaterial). Kit 14.3
/// made a plain record (Cloner.CloneLoose): the renderer then drew with no material at all (texture x colour, no shader rule) and every
/// property the game set or read on its copy was lost (reads answered 0 / white).</item>
/// <item>AnimWrite (SHEPHERD_K144_ANIMWRITE, default on; =count: Mac measurement, counts without writing): an Animator writes every property
/// it animates at every evaluation (Unity). The engine skips the write of a value equal to the one IT wrote last (AnimatorRuntime.Target.Last);
/// when another writer -- game code, another component -- changed the property since, the skipped write left that writer's value in place,
/// where Unity's animator puts its own back. With the row on, a skipped write is made after all when the property's CURRENT value differs
/// from the animator's (a script field, a component property kept in the record's bag, a behaviour's enabled flag, a GameObject's active
/// flag: the kinds whose current value reads back exactly). Transform channels keep the old skip (their read-back is not the written value
/// for Euler channels; no case is known); so do a RectTransform's channels (RectTarget: anchored position, size, anchors, pivot) -- not
/// checked here, no case is known.</item>
/// <item>InstOwn (SHEPHERD_K144_INSTOWN, default on, part of MatClone: off with it): a renderer's own material copies belong to THAT renderer.
/// Unity (Material::GetInstantiatedMaterial, read from the game's UnityPlayer: a material is returned as the renderer's own only when its
/// owner id is the renderer's instance id; a new copy is stamped with it) gives an Instantiate'd renderer the source's copies as its shared
/// materials, and the clone's first Renderer.material makes the clone's OWN copy of them. The engine marks a renderer's own copies with its
/// bag key "__instMats" (Icalls/RendererIcalls.cs Instances), and Cloner copied every bag key: the clone's Renderer.material answered the
/// SOURCE's copy, so with MatClone's live copies one renderer's SetFloat / SetColor changed the other's draw. With the row on, a clone keeps the
/// shared materials and drops that key (Cloner.CopyStateCore). With MatClone off (kit 14.3's plain-record copies) nothing changes.</item>
/// </list></summary>
[ProfileOnly]
public static class K144Fixes
{
    static readonly bool Master = Environment.GetEnvironmentVariable("SHEPHERD_K144_FIXES") != "0";
    public static readonly bool MatClone = Master && Environment.GetEnvironmentVariable("SHEPHERD_K144_MATCLONE") != "0";
    static readonly string AnimMode = Master ? Environment.GetEnvironmentVariable("SHEPHERD_K144_ANIMWRITE")?.Trim() : "0";
    /// <summary>The animator's re-check runs (on, or counting only).</summary>
    public static readonly bool AnimCheck = AnimMode != "0";
    static readonly bool AnimCount = AnimMode == "count";
    /// <summary>InstOwn (class comment): an Instantiate'd renderer does not inherit its source's own material copies.</summary>
    public static readonly bool InstOwn = MatClone && Environment.GetEnvironmentVariable("SHEPHERD_K144_INSTOWN") != "0";
    /// <summary>The owner-local row's switch AS THE ENGINE READS IT (SHEPHERD_K144_REVEAL0, default on; for the summary line only): the Derived
    /// provider reads the same two variables itself (it needs no engine member) and reports what it did in its own lines and in the end line
    /// (<see cref="Summary"/>: the world-looks provider's report).</summary>
    public static readonly bool ProviderSkip = Master && Environment.GetEnvironmentVariable("SHEPHERD_K144_REVEAL0") != "0";

    static long _matClones, _instDropped, _animChecks, _animStale, _animTicks;   // (_animTicks: the re-check's own time, the timer included -- on the device too)
#if !SHEPHERD_EBOOT
    static readonly Dictionary<string, int> _staleBy = new(StringComparer.Ordinal);   // (Mac: who was re-written, for the summary)
#endif
    internal static void MatCloned() => _matClones++;
    internal static void InstDropped() => _instDropped++;
    /// <summary>The animator would skip writing <paramref name="v"/> (it wrote that value last): true = write it after all (the property's current
    /// value differs). Count mode: counts and answers false (kit 14.3's skip).</summary>
    internal static bool AnimRewrite(Anim.AnimatorRuntime.Target t, float v, Anim.AnimatorRuntime rt)
    {
        _animChecks++;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();   // (verify round: timed on the device too -- its own end-line number, apart from any other row)
        bool d; try { d = t.Differs(v); } catch { d = false; }   // (a read that throws: the old skip -- the write itself would have thrown too)
        _animTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        if (!d) return false;
        _animStale++;
#if !SHEPHERD_EBOOT
        var who = (t.Owner as Native.NComponent)?.Go?.Name ?? (t.Owner as Native.NGameObject)?.Name ?? "?";
        var key = $"'{who}' ({t.Owner?.GetType().Name}) by '{rt.Owner.Go?.Name}'";
        _staleBy[key] = _staleBy.GetValueOrDefault(key) + 1;
#endif
        return !AnimCount;
    }

    public static string Summary()
    {
        if (!Master) return "[k144 fixes] off (SHEPHERD_K144_FIXES=0: kit 14.3)";
        var by = "";
        if (_animChecks > 0) by += $" ({_animTicks * 1e3 / System.Diagnostics.Stopwatch.Frequency:0.00} ms in all, {_animTicks * 1e9 / System.Diagnostics.Stopwatch.Frequency / _animChecks:0} ns a check, the timer included)";
#if !SHEPHERD_EBOOT
        if (_staleBy.Count > 0) by += " -- " + string.Join(", ", _staleBy.OrderByDescending(kv => kv.Value).Take(12).Select(kv => $"{kv.Key} x{kv.Value}"));
#endif
        return $"[k144 fixes] material copies made as material records: {(MatClone ? _matClones.ToString() : "off")}; renderer clones that left their source's own copies to it: {(InstOwn ? _instDropped.ToString() : "off")}; animator re-checks: {(AnimCheck ? $"{_animChecks} skipped writes checked, {_animStale} found the property changed by another writer{(AnimCount ? " (count only: not written)" : " (written)")}" : "off")}{by}; provider row (SHEPHERD_K144_REVEAL0, the engine's read): {(ProviderSkip ? "on" : "off")} -- {ProviderReport()}";
    }
    /// <summary>The world-looks provider's own report (its ToString, when its class gives one; asked only while the world-looks rows are on, as
    /// the world pass asks it, and only once the Derived provider was loaded: the end line never loads it). A provider without a report (a
    /// Derived DLL older than this row) answers its type name: said so.</summary>
    static string ProviderReport()
    {
        try
        {
            if (Render.DerivedRender.Status == "not loaded yet") return "the Derived provider was never loaded (no world pass asked for it): nothing taken";
            var wl = Render.DerivedRender.WorldLooks;
            if (wl == null) return "no world-looks provider (the kit-13 world-looks rows off, or no Derived DLL): nothing taken";
            var r = wl.ToString();
            return r == null || r == wl.GetType().FullName ? $"the world-looks provider ({wl.GetType().Name}) gives no report: a Derived DLL without this row" : "the provider: " + r;
        }
        catch (Exception e) { return $"the world-looks provider's report failed ({e.GetType().Name})"; }
    }
}
