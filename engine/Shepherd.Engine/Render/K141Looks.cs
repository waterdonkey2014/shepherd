using Shepherd.Engine.Native;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.1 track looks (vita/notes/kit14-1-looks.md): fidelity rows of the UI pass, each behind its own env-file line, all under one
/// master. SHEPHERD_K141_LOOKS=0 = every row off = kit 14's behaviour (no new GL call, no new program, no new id registered). Every engine
/// default here is OFF, so the Mac fixtures and every kit 14 record stay as they are; the kit's defaults table turns the rows on (the owner's
/// rule: what matches the original goes on, each with its switch back).
/// Rows:
/// - SHEPHERD_K141_WORLDBLEND=1: world sprites drawn by an owner-local program blend as their shader's pass does (premultiplied where it says
///   One OneMinusSrcAlpha), not by the engine's name rule.
/// - SHEPHERD_K141_BACKDROP=1: a ramp panel (a UI material whose colour is a ramp texture looked up by its own program: the menus' full-screen
///   backdrop) drawn by the owner-local program (IRampLooks) with its shader pass's own blend. Before, the engine drew the ramp's colour per
///   vertex with the alpha blend: an opaque panel where the shader's pass multiplies the frame under it, and a straight wall where the program
///   makes a noisy edge.
/// Mac only (not in the eboots): SHEPHERD_K141_SCREEN=&lt;w&gt;x&lt;h&gt; -- a test screen size for the Vita profile (the picture checks at
/// the PC capture's 1920x1080), see Icalls/AppIcalls.cs.</summary>
[ProfileOnly]
public static class K141Looks
{
    /// <summary>SHEPHERD_K141_LOOKS: unset / 1 = the rows as their own lines say; 0 = every kit 14.1 looks row off (kit 14).</summary>
    public static readonly bool Master = Environment.GetEnvironmentVariable("SHEPHERD_K141_LOOKS") is not { } m || m.Trim() != "0";
    /// <summary>A row: the master on and its env line "1" (or unset with <paramref name="dflt"/> true); "0" turns it off.</summary>
    public static bool Row(string name, bool dflt)
    {
        if (!Master) return false;
        var v = Environment.GetEnvironmentVariable(name);
        return v is { Length: > 0 } ? v.Trim() == "1" : dflt;
    }
    /// <summary>SHEPHERD_K141_BACKDROP=1: a ramp panel drawn by its owner-local program with its pass's blend (IRampLooks).</summary>
    public static readonly bool Backdrop = Row("SHEPHERD_K141_BACKDROP", false);
    /// <summary>SHEPHERD_K141_WORLDBLEND=1: a world sprite drawn by an owner-local program (IWorldLooks) blends with the factors of its shader's
    /// own pass (ShaderPolicy.PassBlend: One OneMinusSrcAlpha = the premultiplied blend), not with the engine's name rule (the alpha blend). A
    /// program that outputs premultiplied colour under the alpha blend applies its alpha twice: edges and see-through parts come out darker.</summary>
    public static readonly bool WorldBlend = Row("SHEPHERD_K141_WORLDBLEND", false);
#if !SHEPHERD_EBOOT
    /// <summary>Mac only: SHEPHERD_K141_SCREEN=&lt;w&gt;x&lt;h&gt; (e.g. 1920x1080) -- the Vita profile's screen, render target and native display at that
    /// size instead of the panel's 960x544 (a picture check at a PC capture's own size: what the resolution alone changes). Unset: nulls.</summary>
    public static readonly (int? w, int? h) TestScreen = ParseScreen(Environment.GetEnvironmentVariable("SHEPHERD_K141_SCREEN"));
    /// <summary>Mac only: SHEPHERD_K141_WORLDSHOT=1 -- each boot screenshot also writes the frame's world pass as the image effects read it
    /// (f&lt;n&gt;-world.png: before the dithering effect, the UI and the overlay canvases).</summary>
    public static readonly bool WorldShot = Environment.GetEnvironmentVariable("SHEPHERD_K141_WORLDSHOT") == "1";
    static (int?, int?) ParseScreen(string v)
    {
        if (string.IsNullOrWhiteSpace(v)) return (null, null);
        var p = v.Trim().ToLowerInvariant().Split('x');
        if (p.Length == 2 && int.TryParse(p[0], out var w) && int.TryParse(p[1], out var h) && w >= 64 && h >= 64 && w <= 4096 && h <= 4096)
        { Log.Info($"[k141] test screen {w}x{h} (SHEPHERD_K141_SCREEN; Mac only)"); return (w, h); }
        Log.Warn($"[k141] SHEPHERD_K141_SCREEN='{v}' is not <w>x<h> (64..4096): the panel's size");
        return (null, null);
    }
    /// <summary>Mac only: SHEPHERD_K141_FIELDDUMP=&lt;type&gt;:&lt;member&gt;[.&lt;member&gt;...],...[;&lt;type&gt;:...] -- at the end-of-run dump, every
    /// component whose managed type's name is &lt;type&gt; logs those members (fields or properties, public or not; a dotted path reads
    /// through, e.g. an image effect's nested settings). The type and member names come from the env line (a work dir's script), so the
    /// engine names no game's types.</summary>
    internal static void FieldDump()
    {
        if (Environment.GetEnvironmentVariable("SHEPHERD_K141_FIELDDUMP") is not { Length: > 0 } spec) return;
        foreach (var part in spec.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int c = part.IndexOf(':');
            if (c <= 0) { Log.Warn($"[k141] SHEPHERD_K141_FIELDDUMP: '{part}' is not <type>:<member>,..."); continue; }
            var tn = part[..c].Trim(); var paths = part[(c + 1)..].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            int found = 0;
            foreach (var m in Objects.All.OfType<NMono>().Where(m => !m.Destroyed && m.Managed?.GetType().Name == tn))
            {
                found++;
                var sb = new System.Text.StringBuilder();
                foreach (var p in paths) sb.Append(' ').Append(p).Append('=').Append(Member(m.Managed, p));
                Log.Info($"    [k141] fields of {tn} on '{m.Go?.Name}' (scene {m.Go?.Scene}, active {m.Go?.ActiveInHierarchy}, enabled {m.Enabled}):{sb}");
            }
            if (found == 0) Log.Info($"    [k141] fields of {tn}: no such component");
        }
    }
    static string Member(object o, string path)
    {
        const System.Reflection.BindingFlags bf = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic;
        foreach (var n in path.Split('.'))
        {
            if (o == null) return "null";
            var t = o.GetType();
            try
            {
                if (t.GetField(n, bf) is { } f) o = f.GetValue(o);
                else if (t.GetProperty(n, bf) is { } pr && pr.GetIndexParameters().Length == 0) o = pr.GetValue(o);
                else return "(no member " + n + ")";
            }
            catch (Exception e) { return "EXC " + (e.InnerException ?? e).Message; }
        }
        return o is UnityEngine.Object uo ? $"'{uo.name}'" : o?.ToString() ?? "null";
    }
#endif
    /// <summary>Ramp panels drawn by the provider / handed back to the engine's ramp rule (declined or refused) since start.</summary>
    internal static long RampDraws, RampDeclined;
    // The device's proof that the rows ran (with the row on only; no line with it off). A panel handed back draws as kit 14 did, so without
    // these lines a refused program and the OFF arm look the same in the logs.
    static readonly long[] _rampWhy = new long[3];
    static long _rampNext = 1;
    static readonly string[] RampWhy = { "the provider declined it or its draw was refused: its own [k141] line says why", "a frame under a black hold", "no triangle" };
    /// <summary>One ramp panel: <paramref name="why"/> &lt; 0 = drawn by the provider's program, else handed back to the ramp rule (0 = the
    /// provider declined or its draw was refused, 1 = a frame already covered by a black hold, 2 = no triangle). Logs the first panel of each
    /// reason, and a count line at the 1st, 10th, 100th, ... panel: "[k141] backdrop f&lt;n&gt;: N panel(s) by its program, M handed back (...)".</summary>
    internal static void RampCount(int why)
    {
        if (why < 0) RampDraws++;
        else
        {
            RampDeclined++;
            if (_rampWhy[why]++ == 0) Log.Info($"[k141] backdrop f{Runtime.Time.FrameCount}: a panel handed back to the ramp rule ({RampWhy[why]}) -- the first such panel");
        }
        long n = RampDraws + RampDeclined;
        if (n < _rampNext) return;
        _rampNext = n * 10;
        Log.Info($"[k141] backdrop f{Runtime.Time.FrameCount}: {RampDraws} panel(s) by its program, {RampDeclined} handed back to the ramp rule (provider {_rampWhy[0]}, black hold {_rampWhy[1]}, no triangle {_rampWhy[2]})");
    }
    /// <summary>World sprites whose blend <see cref="WorldBlendOf"/> changed since start.</summary>
    internal static long WorldBlendChanged;
    static string _wbLast;
    static readonly HashSet<string> _wbNames = new();
    /// <summary>SHEPHERD_K141_WORLDBLEND=1: a claimed world sprite's blend = its shader pass's (ShaderPolicy.PassBlend), else
    /// <paramref name="nameRule"/>. Counts the sprites it changes; the first changed sprite of each shader is logged ("[k141] worldblend
    /// f&lt;n&gt;: '&lt;shader&gt;' ..."), so a run's log names every shader the row acted on, and from which frame.</summary>
    internal static uint WorldBlendOf(NMaterial mat, uint nameRule)
    {
        uint b = ShaderPolicy.PassBlend(mat, nameRule);
        if (b == nameRule) return b;
        WorldBlendChanged++;
        var n = mat.ShaderName;
        if (!ReferenceEquals(n, _wbLast))
        {
            _wbLast = n;
            if (_wbNames.Add(n ?? "")) Log.Info($"[k141] worldblend f{Runtime.Time.FrameCount}: '{n}' sprites blend as their shader's pass (0x{b:X}), not by the name rule (0x{nameRule:X}) -- the first one (changed sprites so far {WorldBlendChanged})");
        }
        return b;
    }
}
