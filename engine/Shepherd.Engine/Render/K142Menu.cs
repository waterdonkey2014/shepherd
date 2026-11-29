namespace Shepherd.Engine.Render;

/// <summary>Kit 14.2 track menu (vita/notes/kit14-2-menu.md): the menus' frame rate rows. Every row is exact (the same pixels; the GL call record may
/// change by design where a row says so), ON by default, each with its own switch back, all under one master: <c>SHEPHERD_K142_MENU=0</c> = every
/// row off = kit 14.1 exactly (none of the rows' bookkeeping runs). Every arm writes one positive line at the first frame (<see cref="Describe"/>).
/// Rows:
/// <list type="bullet">
/// <item><c>SHEPHERD_K142_BATCH=0</c> off -- canvas batching, Unity's rule (GL backend): a draw that cannot join the batch before it may join an
/// EARLIER queued batch of the same state (texture, blend, program, wrap, clip, vertex chunk) when its pixels touch none of the batches queued
/// after that one. Draws whose pixels do not meet can be drawn in either order with the same result -- blending reads only the pixel it
/// writes -- so every pixel is the same; the GL call record changes (fewer draws). The pixels a draw can touch are bounded conservatively by its
/// vertices' box (floor / ceil to whole pixels, cut by its scissor and the target): a pixel centre outside a triangle's box is never covered.
/// Only between flushes (a stencil state, a render target, a grab, a GPU-mesh draw or a GPU-projected draw flushes first: nothing moves across
/// them); not for the grab program nor the programs with ids from 4 on (kit #13's perspective and exact-SDF programs: never moved, never passed); not with the kit #12 UI replay (SHEPHERD_K12_UIREPLAY=1), which keeps its own batch
/// records. <c>SHEPHERD_K142_BATCH_BACK=&lt;n&gt;</c>: how many queued batches a draw may look back over (default 32). It runs where the backend
/// runs: under the MT pipeline with the render thread submitting (Render/MtRender.cs), both its saving and its own cost (a box per draw: one
/// pass over the draw's vertices) are the render thread's time, not the main thread's.</item>
/// <item><c>SHEPHERD_K142_UIMOVE=0</c> off -- animated UI without rebuilds (the retained UI pass, SceneRenderer.UiCache.cs): a kept block whose
/// mesh, uvs, indices, premultiply flag and target height are its build's and whose only changed inputs are its matrix (a scale / rotation /
/// slide tween, a Screen Space - Camera canvas under a moving camera) and / or its colours gets new positions (and colours) written in place
/// with the build loop's own expressions on the same float32 values (a renderer that is rebuilt every pass, e.g. one fading in, has no kept
/// block and is not reached: how many blocks it patches depends on the screen, the [k142] lines count them); uvs, indices
/// and the block stay. Every byte is a rebuild's (<c>SHEPHERD_K142_UICHECK=1</c>, Mac tests: the whole build into a scratch block, compared).
/// The GPU-matrix form (the block in local space, the matrix applied by the vertex program) is NOT built: the GPU's float maths may round the
/// positions differently from the CPU's.</item>
/// </list></summary>
[ProfileOnly]
public static class K142Menu
{
    static string E(string k) => Environment.GetEnvironmentVariable(k);
    /// <summary>SHEPHERD_K142_MENU: unset / 1 = the rows as their own lines say; 0 = every row off (kit 14.1).</summary>
    public static readonly bool Master = E("SHEPHERD_K142_MENU") is not { } m || m.Trim() != "0";
    static bool Row(string k) => Master && (E(k) is not { } v || v.Trim() != "0");
    /// <summary>SHEPHERD_K142_BATCH: canvas batching in the GL backend (off with the kit #12 UI replay).</summary>
    public static readonly bool Batch = Row("SHEPHERD_K142_BATCH") && !K12Ui.UiReplay;
    /// <summary>SHEPHERD_K142_UIMOVE: a moved / recoloured kept UI block patched in place (needs the inline vertex build, SHEPHERD_FPS_VERTEX).</summary>
    public static readonly bool UiMove = Row("SHEPHERD_K142_UIMOVE") && FpsCfg.InlineVertex;
    /// <summary>SHEPHERD_K142_UICHECK=1 (Mac tests; not in the eboots): every patch also runs the whole build into a scratch block and compares the bytes.</summary>
#if !SHEPHERD_EBOOT
    public static readonly bool UiCheck = UiMove && E("SHEPHERD_K142_UICHECK") == "1";
#else
    public const bool UiCheck = false;
#endif
    public static long UiPatches, UiPatchVerts, UiChecked, UiCheckDiff;
    public static readonly int BatchBack = int.TryParse(E("SHEPHERD_K142_BATCH_BACK"), out var b) && b > 0 ? Math.Min(b, 4096) : 32;
#if !SHEPHERD_EBOOT
    /// <summary>Mac test only (never a kit line): SHEPHERD_K142_NEGCTL=batch -- the batching rule's negative control: a draw may join an earlier
    /// batch even when its pixels meet a batch in between (the overlap test skipped): the pictures must differ.</summary>
    public static readonly string NegCtl = Master ? E("SHEPHERD_K142_NEGCTL") ?? "" : "";
#else
    public const string NegCtl = "";
#endif
    // ---- the measurement window's line (SHEPHERD_SIMSTATS, Diag/SimStats.cs): what the rows did inside the window an A/B reads ----
    static long _w0Joined, _w0Looks, _w0Steps, _w0Box, _w0Patches, _w0PatchVerts;
    /// <summary>The [sim] window's first frame (SimStats.Before): the counters' start.</summary>
    public static void WindowStart()
    {
        if (!Batch && !UiMove) return;
        _w0Joined = GlBackend.K142Joined; _w0Looks = GlBackend.K142Looks; _w0Steps = GlBackend.K142Steps; _w0Box = GlBackend.K142BoxVerts;
        _w0Patches = UiPatches; _w0PatchVerts = UiPatchVerts;
    }
    /// <summary>The [sim] window's last frame (SimStats.After): one line with what the rows did inside the window (with the MT pipeline the
    /// backend's counts are the render thread's and lag by its one frame).</summary>
    public static void WindowEnd(int from, int to)
    {
        if (!Batch && !UiMove) return;
        int n = Math.Max(1, to - from + 1);
        var g = MtRender.Inner(SceneRenderer.G) as GlBackend;
        string mt = MtRender.Cur is { WorkerSubmits: true } ? " (MT: the render thread runs the backend, so these are render-thread work, not the frame's)" : "";
        Log.Info("[k142] window f" + from + ".." + to + ": canvas batching " + (Batch
                ? (GlBackend.K142Joined - _w0Joined) + " draws joined an earlier batch (" + ((GlBackend.K142Joined - _w0Joined) / (double)n).ToString("F1") + " a frame), " +
                  ((GlBackend.K142BoxVerts - _w0Box) / n) + " vertices boxed a frame, " + (GlBackend.K142Looks - _w0Looks) + " look-backs over " + (GlBackend.K142Steps - _w0Steps) +
                  " batches; held " + ((g?.K142HeldBytes ?? 0) / 1024.0).ToString("F1") + " KiB" + mt
                : "off") +
            "; animated UI " + (UiMove ? (UiPatches - _w0Patches) + " kept blocks patched in place (" + (UiPatchVerts - _w0PatchVerts) + " vertices)" : "off"));
    }

    static bool _said;
    /// <summary>The rows' line, once (every arm says which it is).</summary>
    public static void Say()
    {
        if (_said) return; _said = true;
        Log.Info("[k142] menu rows: master " + (Master ? "ON" : "OFF (SHEPHERD_K142_MENU=0: kit 14.1)") + "; canvas batching " + (Batch ? "ON (look back " + BatchBack + " batches)" : "off" + (K12Ui.UiReplay ? " (the kit #12 UI replay is on)" : "")) +
                 "; animated UI without rebuilds " + (UiMove ? "ON" + (UiCheck ? " + check" : "") : "off") +
                 (NegCtl.Length > 0 ? "; NEGATIVE CONTROL " + NegCtl : ""));
    }
}
