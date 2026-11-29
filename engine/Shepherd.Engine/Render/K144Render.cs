namespace Shepherd.Engine.Render;

/// <summary>Kit 14.4 track render (vita/notes/kit14-4-render.md): the main thread's lit draws and post-effect pass made cheaper, the pictures and the
/// draw stream unchanged.
/// <para>(a) <b>The lit model's per-draw decision kept per material</b> (SHEPHERD_K144_LITMEMO). Since kit 14.2 a lit world draw is built and shaded by the
/// render thread, but the main thread still asks the owner-local lit model before every normal world draw whether it is lit and with what per-draw
/// values (ILitShading.Begin) -- the device's kit 14.3 STEP 3 split put ~14 ms a frame of the intro room there. With the row the lit model keeps its
/// answer per material (<see cref="Native.NMaterial.LitMemo"/>: the provider's own slot, opaque to the engine) and gives it again while every input of
/// that answer is unchanged: the frame's light (the provider compares its frame values' bits), the material's properties, keywords and shader
/// (<see cref="Native.NMaterial.PVer"/>: every engine write to them moves it), the sprite / mesh kind, and where the answer reads the draw's matrix,
/// the bits it reads. The same inputs give the same floats only where every colour conversion is a function of its input's bits -- the kit 14.2
/// row's colour memo (K142World.LitMt: SHEPHERD_MT_RENDER=1 with SHEPHERD_K142_LITMT); elsewhere (single-threaded rendering) the row is off and the
/// line says so. unset / 1 = on; 0 = kit 14.3 (a decision per draw); <c>check</c> = on, and every kept answer is also decided in full and compared
/// bit for bit (counted; the first differences logged: a device / Mac question arm); <c>negctl</c> (Mac only) = on, and every 64th kept lit answer's
/// multiplier has one bit flipped (a picture / stream gate must FAIL).</para></summary>
[ProfileOnly]
public static class K144Render
{
    /// <summary>(b) <b>The post path's calls into the UnityEngine module removed</b> (SHEPHERD_K144_POST). On the device the game's UnityEngine module runs in
    /// the interpreter, so every Vector3 / Color / Rect operator, constructor or getter the owner-local post code calls is an AOT -> interpreter transition
    /// (the engine's own code avoids them since menu-speed's hop fix: Native/Um.cs). The light mask's sphere drawn on the CPU (a sphere crossing the near
    /// or far plane) made five of them per triangle; the others are a few a draw. With the row the owner-local code computes the same IEEE single
    /// operations on the structs' fields, in the module's own order (read from its IL), so the values are bit-identical. unset / 1 = on; 0 = kit 14.3's
    /// calls; <c>check</c> = on, and each replaced operation is also made the old way and compared bit for bit (counted; the first differences logged).</summary>
    public static readonly int PostHop = Environment.GetEnvironmentVariable("SHEPHERD_K144_POST") is not { } pv ? 1 : pv.Trim() switch
    {
        "0" => 0, "check" => 2,
#if !SHEPHERD_EBOOT
        "checkneg" => 3,   // (Mac only: the check's NEGATIVE CONTROL -- every 64th comparison counted as a difference; the end line must say FAIL)
#endif
        _ => 1
    };
    public static long PostChecked, PostDiffer;
    static int _postSaid;
    /// <summary>The provider's check mode (SHEPHERD_K144_POST=check): one replaced operation compared.</summary>
    public static void PostCompare(bool same, string what)
    {
        PostChecked++;
#if !SHEPHERD_EBOOT
        if (PostHop == 3 && (PostChecked & 63) == 0) same = false;
#endif
        if (same) return;
        PostDiffer++;
        if (++_postSaid <= 8) Log.Warn($"[k144] post check f{Runtime.Time.FrameCount}: {what} differ from the UnityEngine module's (#{PostDiffer})");
    }
    /// <summary>The row as asked for: 0 = off, 1 = on, 2 = check, 3 = negctl, 4 = checkneg (3 / 4 Mac only; on an eboot they read as on).</summary>
    public static readonly int LitMemoAsked = Mode(Environment.GetEnvironmentVariable("SHEPHERD_K144_LITMEMO"));
    /// <summary>The row as it runs: <see cref="LitMemoAsked"/> where the lit model's colour conversions are bit-exact functions (K142World.LitMt), else 0.
    /// The provider reads it once (its own memo also needs a provider of render api 10 or later).</summary>
    public static readonly int LitMemo = K142World.LitMt ? LitMemoAsked : 0;
    static int Mode(string v)
    {
        switch (v?.Trim())
        {
            case null: case "": case "1": return 1;
            case "0": return 0;
            case "check": return 2;
#if !SHEPHERD_EBOOT
            case "negctl": return 3;
            case "checkneg": return 4;   // (Mac only: the check's own negative control -- every 64th kept answer is compared with one bit flipped)
#endif
            default: return 1;
        }
    }
    /// <summary>The provider's counts (main thread only): answers given again, answers decided (by why the kept one could not be given: none kept yet,
    /// the material changed, the frame's light changed, Classify's table was cleared, the draw's matrix column differs), and in check mode the
    /// answers compared and those that differed.</summary>
    public static long LitHits, LitMissNew, LitMissMat, LitMissFrame, LitMissGen, LitMissCol, LitChecked, LitDiffer, LitNegFlips;
    public static long LitMisses => LitMissNew + LitMissMat + LitMissFrame + LitMissGen + LitMissCol;
    /// <summary>The provider's answer kept per material (true once a provider of api 10 or later said it runs the row; its line).</summary>
    public static bool LitMemoProvider;
    static bool _said; static long _ph, _pm;
    /// <summary>The row's line, once, at the first frame the lit model is active (SceneRenderer.K142Frame).</summary>
    internal static void Say()
    {
        if (_said) return; _said = true;
        string s;
        if (LitMemoAsked == 0) s = "off (SHEPHERD_K144_LITMEMO=0: kit 14.3, the lit model decides every normal world draw)";
        else if (LitMemo == 0) s = "off (needs the lit draws' bit-exact colour memo of kit 14.2: SHEPHERD_MT_RENDER=1 with SHEPHERD_K142_LITMT; single-threaded rendering decides every draw as kit 14.3)";
        else if (DerivedRender.ProviderApi < 10) s = $"off (the owner-local lit model has no kept answers: provider api {DerivedRender.ProviderApi}, 10 needed)";
        else s = "ON (the lit model's answer kept per material while its inputs are unchanged; SHEPHERD_K144_LITMEMO=0 = kit 14.3)"
            + (LitMemo == 2 ? "; =check: every kept answer also decided in full and compared bit for bit" : LitMemo == 3 ? "; =negctl: NEGATIVE CONTROL, every 64th kept lit answer's multiplier has one bit flipped"
               : LitMemo == 4 ? "; =checkneg: the check's NEGATIVE CONTROL, every 64th kept answer compared with one bit flipped (the check must FAIL)" : "");
        Log.Info("[k144] lit decisions kept per material: " + s);
        Log.Info("[k144] the post path's calls into the UnityEngine module: " + (PostHop == 0 ? "kept (SHEPHERD_K144_POST=0: kit 14.3)"
            : DerivedRender.ProviderApi < 10 ? $"kept (provider api {DerivedRender.ProviderApi}: its own code)" : "replaced by the same arithmetic on the structs' fields (SHEPHERD_K144_POST=0 = kit 14.3)" + (PostHop == 2 ? "; =check: each also made the old way and compared bit for bit" : PostHop == 3 ? "; =checkneg: the check's NEGATIVE CONTROL (must FAIL)" : "")));
    }
    /// <summary>Kit 14.4 render (profiler on): the kept / decided answers since the last call (DrawWorld, after a camera pass's draw loop).</summary>
    internal static void ProfCounts()
    {
        long h = LitHits, m = LitMisses;
        Diag.K7Prof.Count(Diag.K7Prof.CLitKept, h - _ph); Diag.K7Prof.Count(Diag.K7Prof.CLitDecided, m - _pm); _ph = h; _pm = m;
    }
    /// <summary>The run's end line (Boot), when a row ran.</summary>
    public static string Summary()
    {
        string post = PostHop >= 2 ? $"[k144] post check: {PostChecked} replaced operations compared, {PostDiffer} differ" + (PostChecked == 0 ? " -- NOT CHECKED (none ran)" : PostDiffer == 0 ? " -- PASS" : " -- FAIL") : null;
        string lit = LitSummary();
        return post == null ? lit : lit == null ? post : lit + "\n" + post;
    }
    static string LitSummary()
    {
        if (!_said || LitMemo == 0 || !LitMemoProvider) return null;
        long m = LitMisses, n = LitHits + m;
        return $"[k144] lit decisions kept per material: {LitHits} of {n} answers given again ({(n > 0 ? 100.0 * LitHits / n : 0):F1} %), {m} decided (none kept yet {LitMissNew}, material changed {LitMissMat}, the frame's light changed {LitMissFrame}, the model's table cleared {LitMissGen}, another matrix column {LitMissCol})"
            + (LitMemo == 2 || LitMemo == 4 ? $"; check: {LitChecked} kept answers decided again, {LitDiffer} differ" + (LitDiffer == 0 && LitChecked > 0 ? " -- PASS" : LitChecked == 0 ? " -- NOT CHECKED (no kept answer)" : " -- FAIL") + (LitMemo == 4 ? " (checkneg: must FAIL)" : "") : "")
            + (LitMemo == 3 ? $"; NEGATIVE CONTROL: {LitNegFlips} answers flipped" : "");
    }
}
