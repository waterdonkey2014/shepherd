using Shepherd.Engine.Native;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.2 track gpu (vita/notes/kit14-2-gpu.md): the multiply blend (BLENDMODE_MOD, "DstColor Zero") of a static-mesh draw
/// (IGpuMesh.DrawGpuMeshTex -- the menus' full-screen backdrop, drawn by its own program) done by the backend's grab path instead of the
/// GPU's blend unit, when the blend unit does not multiply. Every engine default here is OFF (SHEPHERD_K142_GPU=0 or the row's line unset
/// = kit 14.1: the blend unit draws it), so the Mac fixtures and the earlier records stay as they are; the kit's defaults table turns the row on.
///
/// SHEPHERD_K142_MODGRAB:
/// - 0 / unset: the blend unit (glBlendFuncSeparate(ZERO, SRC_COLOR, ZERO, ONE)), as kit 14.1.
/// - 1 (auto, the kit's default): at the first MOD mesh draw of the run the backend checks the multiply on this GPU with that draw's own
///   program, textures and uniforms (a target of the draw's box width x 8 rows at its vertical centre: the draw over white = its output, a
///   known pattern multiplied by the blend unit, the same pattern multiplied by the grab path; each read back and compared with the multiply's
///   arithmetic, round(dst x src / 255) per channel, the destination's alpha kept). The draw's own output is read first: a try where too few
///   pixels tell the multiply apart (a white or black panel there) stops after that one readback and the next MOD draw tries again. Blend unit
///   within 1 level = it keeps drawing MOD (no other cost for the rest of the run; the line says "exact" only at 0 levels everywhere); blend
///   unit wrong and the grab path within 1 = every MOD mesh draw of the run goes through the grab path; neither, an unusable readback or no
///   decision after 60 tries = the blend unit (one WRN line). One "[k142] modgrab self-test ... VERDICT" line says what it read, decided and cost.
/// - 2 (grab): every MOD mesh draw goes through the grab path (the fallback's own arm: its picture and cost on the device).
/// The grab path: the draw's box of the bound target copied to a texture (one quad through the copy program), the draw itself into a second
/// target cleared to white over the box with no blend (its output; white where it draws nothing), then one quad over the box through the
/// 'k142-modgrab' program (output = src.rgb x dst.rgb, alpha = dst's) with no blend. White leaves the frame as it was (x 1.0 is exact), so
/// the result is the multiply at every pixel. Both inputs are 8-bit texels, as the Vita's blend unit quantizes the source before it
/// multiplies (DEVICE: the framebuffer-fetch probe, kit #11 P4, raw GXM; on vitaGL the blend probe checks it). A uGUI Mask's stencil test and
/// colour mask are off for the copy and the draw's own output and back for the composite (so the mask limits it as it limits the blend unit);
/// a MOD draw whose stencil state writes stays on the blend unit. Costs: the box's pixels about four times (copy, white, the draw, the
/// composite) and three render-target switches per MOD mesh draw; two targets of the frame's size, made on the first use and released 60
/// frames after the last (on the Vita vitaGL gives each a hidden depth-stencil surface of the same size: ~8 MiB for a 960x544 pair, DERIVED).
/// 'k142-modgrab' joins the boot set (and the gxp cache) with the row on; refused = the row acts as 0.</summary>
[ProfileOnly]
public static class K142Gpu
{
    /// <summary>SHEPHERD_K142_GPU: unset / 1 = the rows as their own lines say; 0 = every kit 14.2 gpu row off (kit 14.1).</summary>
    public static readonly bool Master = Environment.GetEnvironmentVariable("SHEPHERD_K142_GPU") is not { } m || m.Trim() != "0";
    public enum Mode : byte { Off, Auto, Grab }
    /// <summary>SHEPHERD_K142_MODGRAB (0 / 1 = auto / 2 = grab; also "auto", "grab"): see the class summary.</summary>
    public static readonly Mode ModGrab = ParseMode(Environment.GetEnvironmentVariable("SHEPHERD_K142_MODGRAB"));
    static Mode ParseMode(string v)
    {
        if (!Master || v is null) return Mode.Off;
        switch (v.Trim().ToLowerInvariant())
        {
            case "" or "0" or "off": return Mode.Off;
            case "1" or "auto" or "on": return Mode.Auto;
            case "2" or "grab": return Mode.Grab;
        }
        Log.Warn($"[k142] SHEPHERD_K142_MODGRAB='{v}' is not 0, 1 (auto) or 2 (grab): 0 (the blend unit)");
        return Mode.Off;
    }
#if !SHEPHERD_EBOOT
    /// <summary>Mac only (a negative control of the auto rule, never in the eboots): SHEPHERD_K142_MODGRAB_FAKE=wrong -- the self-test reads the
    /// blend unit's result as if the multiply had not taken (the pattern unchanged), so auto must pick the grab path.</summary>
    public static readonly bool FakeWrong = Environment.GetEnvironmentVariable("SHEPHERD_K142_MODGRAB_FAKE") == "wrong";
#else
    public static readonly bool FakeWrong;   // (the eboots: always false)
#endif
}
