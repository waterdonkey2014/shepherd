namespace Shepherd.Engine.Render;

/// <summary>Kit 14.2 track world (vita/notes/kit14-2-world.md): the lit world draws built and shaded on the MT pipeline's render thread.
/// Before, with SHEPHERD_MT_RENDER=1 the render thread built only the unlit world draws; a lit draw (the owner-local lit model decides per draw,
/// SceneRenderer.LitBegin) was built, CPU-shaded and copied into the command list on the main thread, inside the world pass. With the row a lit
/// draw is captured like an unlit one (its arrays, matrix, tint, blend, texture handle) plus the lit model's state for it (ILitShadingMt: the
/// floats its shading reads), and the render thread builds it with the same WorldEmitter code, shades it with the same arithmetic and hands the
/// backend the same DrawAdd -- in the same place of the call sequence. The pictures and the draw stream are the same (the pipeline's one frame of
/// latency was already there). A lit draw stays on the main thread, as before, when its texture handle is not ready without side effects (the
/// upload happens there, in order), when the black-frame watch could see it (a cover seen earlier this frame, or a solid / no texture: what a
/// cover is drawn with), in a target camera's pass, and when the owner-local model has no render-thread shading (an older Derived DLL).
/// SHEPHERD_K142_LITMT=0 = kit 14.1 (the lit draws on the main thread; the lit model's colour memo as in 14.1).</summary>
[ProfileOnly]
public static class K142World
{
    /// <summary>SHEPHERD_K142_LITMT: unset / anything but "0" = on (with SHEPHERD_MT_RENDER=1; single-threaded rendering has no render thread).
    /// The owner-local lit model reads it too (its sRGB memo compares bits while the row is on: the same function on every thread).</summary>
    public static readonly bool LitMtRow = Environment.GetEnvironmentVariable("SHEPHERD_K142_LITMT") is not { } v || v.Trim() != "0";
    /// <summary>The row and the pipeline both asked for (the provider's rule; SceneRenderer also needs the provider's ILitShadingMt).</summary>
    public static readonly bool LitMt = LitMtRow && MtRender.Requested;
    /// <summary>SHEPHERD_K142_SHAPEMT: unset / anything but "0" = on (with the row): a SpriteShapeRenderer's Normal segment draws (ground and edge strips,
    /// lit or not) are captured too -- their positions, uvs and indices copied out of the controller's native buffers into the list -- and built
    /// (+ shaded) by the render thread with SpriteShapes.Draw's own vertex code (WorldEmitter.EmitShape). =0: the shapes on the main thread (14.1).</summary>
    public static readonly bool ShapeMt = LitMt && (Environment.GetEnvironmentVariable("SHEPHERD_K142_SHAPEMT") is not { } sv || sv.Trim() != "0");
    /// <summary>SHEPHERD_K142_NATIVEMESH: unset / anything but "0" = on (with the row): a lit MESH capture copies its four channels into the command
    /// list's native arena (outside the GC heap) instead of the pipeline's managed snapshot arrays -- the lit Spine meshes' copies otherwise held
    /// ~0.3 MiB of the GC heap and re-made large arrays whenever a mesh's length changed (VLX: +4-5 MiB of GC heap at collections in the walk).
    /// With either vertex body (verify round: SHEPHERD_FPS_VERTEX=0 no longer turns it off -- WorldEmitter.EmitMeshNative converts the colours
    /// both ways). =0: the managed snapshots (a Mac / question arm only: it costs that GC memory).</summary>
    public static readonly bool NativeMesh = LitMt && (Environment.GetEnvironmentVariable("SHEPHERD_K142_NATIVEMESH") is not { } nm || nm.Trim() != "0");
#if !SHEPHERD_EBOOT
    /// <summary>SHEPHERD_K142_LITMT=testadd (Mac negative control only): the render thread's shading flips the lowest bit of the first added
    /// colour's red of every 64th lit draw it shades -- a gate with SHEPHERD_STREAM_HASH_ADD=1 must FAIL.</summary>
    public static readonly bool TestAdd = LitMt && Environment.GetEnvironmentVariable("SHEPHERD_K142_LITMT") is { } t && t.Trim() == "testadd";
#endif
    /// <summary>SHEPHERD_STREAM_HASH_ADD=1 (Mac tests; with SHEPHERD_STREAM_HASH): a lit draw's added colours join its stream record (appended to
    /// its index list as float bits, as the perspective w is), on both paths -- the stream then covers what the lit model hands DrawAdd.</summary>
    public static readonly bool HashAdd = RenderCheck.HashFile != null && Environment.GetEnvironmentVariable("SHEPHERD_STREAM_HASH_ADD") == "1";
    // ---- verify round: the float rules on the thread that shades (the device check of 'the same FP rules on every thread') ----
    // (not readonly: no compiler may fold the test's products into constants)
    static float _fpA = 1e-30f, _fpB = 1e-10f, _fpOne = 1f; static int _fpNaN = 0x7FC00123;
    /// <summary>The host's float self-test (k10_fp.inc.c) computed on the calling thread: 1e-30 x 1e-10 (a denormal under FZ 0, 0 under FZ 1) and a
    /// quiet NaN with payload 0x123 plus 1 (the payload kept under DN 0, 0x7FC00000 under DN 1), as bits. No side effect.</summary>
    internal static (int Den, int NaN) FloatBits() => (BitConverter.SingleToInt32Bits(_fpA * _fpB), BitConverter.SingleToInt32Bits(BitConverter.Int32BitsToSingle(_fpNaN) + _fpOne));
    static string Rules((int Den, int NaN) b) => $"1e-30 x 1e-10 = 0x{b.Den:x8} ({(b.Den == 0x000116C2 ? "a denormal: kept, FZ 0" : b.Den == 0 ? "flushed to 0: FZ 1" : "?")}), NaN(0x123) + 1 = 0x{b.NaN:x8} ({(b.NaN == 0x7FC00123 ? "payload kept, DN 0" : b.NaN == 0x7FC00000 ? "default NaN: DN 1" : "?")})";
    /// <summary>The main thread's answer, taken when the MT pipeline starts (MtBackend's constructor, main thread).</summary>
    internal static (int Den, int NaN) MainFloat;
    static int _fpSaid;
    /// <summary>The row on: the first lit draw a thread other than the main one shades (the render thread's sink) runs the self-test there and logs it
    /// against the main thread's -- "the same FP rules on every thread" read back on the device instead of taken from the host's policy line. Twice
    /// at most (the render thread's first job, its first lit draw); nothing with the row off.</summary>
    internal static void FloatLine(string when)
    {
        if (System.Threading.Interlocked.Increment(ref _fpSaid) > 2) return;
        var b = FloatBits(); bool same = b == MainFloat;
        Log.Info($"[k142] float rules on thread '{System.Threading.Thread.CurrentThread.Name ?? "managed #" + Environment.CurrentManagedThreadId}' ({when}): {Rules(b)} -- " + (same ? "the same as the main thread's" : $"NOT the main thread's ({Rules(MainFloat)}): the render thread's shading may differ from 14.1's by bits -- report it"));
    }
    static bool _said;
    /// <summary>The row's line, once, at the first frame the lit model is active (every arm says what it is).</summary>
    internal static void Say(bool provider, bool mtOn)
    {
        if (_said) return; _said = true;
        Log.Info("[k142] lit draws on the render thread: " + (!LitMtRow ? "off (SHEPHERD_K142_LITMT=0: kit 14.1, built and shaded on the main thread)"
            : !mtOn ? "off (single-threaded rendering: no render thread)"
            : !provider ? $"off (the owner-local lit model has no render-thread shading: provider api {DerivedRender.ProviderApi})"
            : "ON (captured with the lit model's state, built + shaded + drawn by the render thread; SHEPHERD_K142_LITMT=0 = kit 14.1)"
              + (ShapeMt ? ", the sprite shapes' segments too (SHEPHERD_K142_SHAPEMT=0 = on the main thread)" : ", the sprite shapes on the main thread (SHEPHERD_K142_SHAPEMT=0)")
              + (NativeMesh ? ", lit meshes copied into native memory (SHEPHERD_K142_NATIVEMESH=0 = managed copies)" : ", lit meshes as MANAGED copies (SHEPHERD_K142_NATIVEMESH=0: a question arm -- VLX measured +5-7 MiB of GC heap at the fight's peak)"))
            + (HashAdd ? "; SHEPHERD_STREAM_HASH_ADD=1 (test): the added colours are in the stream" : "")
#if !SHEPHERD_EBOOT
            + (TestAdd ? "; SHEPHERD_K142_LITMT=testadd (NEGATIVE CONTROL: one added colour bit flipped every 64th lit draw)" : "")
#endif
            );
    }
}
