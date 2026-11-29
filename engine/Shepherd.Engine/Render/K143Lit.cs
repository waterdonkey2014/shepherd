using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.3 track lit (vita/notes/kit14-3-lit.md): the lit world draws' per-vertex lighting computed by the GPU.
/// Since kit 14.2 a lit world draw is captured on the main thread and built + shaded by the MT pipeline's render thread: the owner-local lit
/// model's per-vertex arithmetic ran on the CPU there (ILitShadingMt.Shade), and its results went to the backend as vertex colours and added
/// colours. With this row the render thread still builds the draw, but hands the backend the model's INPUTS: the lit model fills one vec4 per
/// vertex and one vec4 per draw (ILitShadingGpu.GpuDraw) and a few vec4 per camera pass (GpuPass), and the model's own vertex program (an
/// owner-local shader file, built with the backend's boot set) computes the per-vertex factors the CPU loop computed, in the same order, as
/// 32-bit floats. The fragment stage is the lit draws' own (sprite.frag's ADD variant): unchanged. A GPU's float functions are not the C
/// library's, so the factors may differ in their last bits; what the owner decides on is the picture (the track note's pixel comparison).
/// The draw's place in the call sequence, its texture, blend, batch rules and perspective w are the same. A draw is shaded on the CPU as before
/// (in order, with the same program as before) when the row is off, the lit model has no GPU form (an older owner-local DLL), the backend has no
/// program for it (refused by the shader compiler: one FALLBACK line), or the draw was kept on the main thread by the capture's own tests.
/// OFF by default: SHEPHERD_K143_LITGPU=1 turns it on; unset / 0 = kit 14.2 (the render thread's CPU shading, the same pictures as 14.2). Why off:
/// the Mac comparison (track note, section 3) found the pictures NOT identical -- isolated single pixels, some by more than one level (largest
/// 22); their cause is not established -- and the row's rule was: on only if identical or at most one level apart.</summary>
[ProfileOnly]
public static class K143Lit
{
    /// <summary>SHEPHERD_K143_LITGPU: "1" = on (needs the kit 14.2 row SHEPHERD_K142_LITMT and SHEPHERD_MT_RENDER=1: the captured lit draws are the
    /// ones the GPU shades); unset / anything else = off (kit 14.2: the lit program is not in the boot set, no new GL call, no new uniform).</summary>
    public static readonly bool GpuRow = Environment.GetEnvironmentVariable("SHEPHERD_K143_LITGPU") is { } v && v.Trim() == "1";
    public static readonly bool Gpu = GpuRow && K142World.LitMt;
    /// <summary>The lit program's name in the backend's boot set and the most vec4 a draw's tail may carry (1 per draw + the camera pass's).</summary>
    public const string Program = "lit-gpu", VertexFile = "k143_lit.vert"; public const int MaxTail = 8;
    /// <summary>SHEPHERD_K143_LITSPLIT=1 (a question arm, with the profiler's sub-zones: SHEPHERD_K7_PROF=time): the main thread's lit-draw zone
    /// split into three count rows -- the lit model's per-draw decision (ILitShading.Begin), the capture (the texture handle, the command, the
    /// model's floats, a mesh's channel copies) and, by subtraction, the per-item work between lit draws. Costs three timestamps a lit draw
    /// (inside the zone it splits), so it is off unless asked for.</summary>
    public static readonly bool Split = Environment.GetEnvironmentVariable("SHEPHERD_K143_LITSPLIT") == "1";
    /// <summary>The lit model's GPU form while the row is usable (set once, at the first frame the lit model is active; read by the render thread).</summary>
    internal static volatile ILitShadingGpu Model;
    static bool _said;
#if !SHEPHERD_EBOOT
    static bool NegCtl => K142World.TestAdd;   // (verify round: MtRender.Sink.DrawLitGpu flips the bits; Mac only)
#else
    static bool NegCtl => false;
#endif
    /// <summary>The row's line, once, at the first frame the lit model is active (every arm says what it is), and the model for the render thread.</summary>
    internal static void Frame(ILitShading lit, bool litMt, IRenderBackend inner)
    {
        if (_said) return; _said = true;
        var m = DerivedRender.ProviderApi >= 9 ? lit as ILitShadingGpu : null;
        var g = inner as ILitGpuDraw;
        string s;
        if (!GpuRow) s = "off (the default: kit 14.2, shaded on the CPU by the render thread; SHEPHERD_K143_LITGPU=1 = the lit model's vertex program)";
        else if (!litMt) s = "off (needs the lit draws on the render thread: SHEPHERD_MT_RENDER=1 and SHEPHERD_K142_LITMT)";
        else if (m == null) s = $"off (the owner-local lit model has no GPU form: provider api {DerivedRender.ProviderApi})";
        else if (g == null) s = $"off (the '{inner?.Name}' backend has no lit program)";
        else if (!g.LitGpuReady) s = "off (FALLBACK: the lit program is not available on this backend -- shaded on the CPU as in kit 14.2)";
        else if (m.GpuPassVec4 + 1 > MaxTail) s = $"off (the lit model asks for {m.GpuPassVec4} camera-pass uniforms, more than {MaxTail - 1})";
        else { Model = m; s = $"ON (the render thread hands the '{Program}' vertex program each vertex's inputs, {1 + m.GpuPassVec4} uniforms a batch; SHEPHERD_K143_LITGPU=1; unset / 0 = kit 14.2's CPU shading)"; }
        Log.Info("[k143] lit draws shaded by the GPU: " + s + (Split ? "; SHEPHERD_K143_LITSPLIT=1: the lit zone's split rows (3 timestamps a lit draw)" : "")
            + (Model != null && NegCtl ? "; SHEPHERD_K142_LITMT=testadd (NEGATIVE CONTROL for the GPU form: one bit flipped every 64th GPU-shaded lit draw -- the first vertex's vec4, then the draw's tail vec4, in turn)" : ""));
    }
}

/// <summary>Kit 14.3 lit (K143Lit): a backend that draws a lit world draw with the lit model's own vertex program. <paramref name="s"/> holds
/// v.Length per-vertex vec4 -- the fourth component's magnitude is the vertex's clip w (1 = no perspective), as the perspective draws carry it;
/// its sign and the other three are the model's -- followed by the draw's tail: the model's per-draw vec4, then its camera-pass vec4s (the
/// program's uniforms u_p0, u_p1, ... in that order). Consecutive draws batch as lit draws always did while their tails are bit-for-bit equal.
/// The fragment stage is IAddDraw's (the vertex program writes the same two colours the CPU shading handed DrawAdd). (verify round)
/// <paramref name="persp"/> = the stream carries the clip w (the CPU path hands this draw to IK13Persp.DrawEnc's lit form); a backend whose
/// perspective programs are refused draws it as that fallback does: without w (every |a| = 1, its sign kept), counted as K13Looks.PerspFallback.</summary>
public interface ILitGpuDraw
{
    /// <summary>The program was built (a constant after the backend's start; false: the caller shades on the CPU as before).</summary>
    bool LitGpuReady { get; }
    void DrawLitGpu(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> s, bool persp);
}
