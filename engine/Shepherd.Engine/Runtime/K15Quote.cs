using System.Reflection;
using Shepherd.Engine.Native;
using UnityEngine;
using UnityEngine.UI;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 15 fixes (vita/notes/kit15-fixes.md section 1): LOADING QUOTES ZOOMED IN -- the PS Vita settings row "Zoom the loading
/// quotes" (Settings > Game > PS Vita, default On). A game laid out for a 1920 x 1080 screen and shown on the Vita's 960 x 544 through a
/// canvas scaled 0.5 draws its text at half its designed size. With the row On, ONE named panel -- a text component (with any TMP sub-mesh
/// children it makes for fallback glyphs) and the images beside it whose names start with a given prefix -- is DRAWN bigger by one factor about
/// the screen's centre: the UI pass multiplies those renderers' canvas-to-screen matrix by the zoom (both UI passes,
/// SceneRenderer.DrawCanvasRenderer / DrawCanvasRendererFast). Nothing the game computes changes: the RectTransforms, the text's layout and
/// line breaks, the animator, the fades and timers are the game's own; every other renderer of the screen is untouched. TMP's exact distance
/// field (SHEPHERD_K13_SDF=1) is drawn with the glyphs' scale times the zoom (as TMP itself would see a transform scaled by it), so the bigger
/// letters keep their sharp edges. A documented readability change (charter rule 3: a Vita option): Off = exactly the PC's layout.
/// THE PANEL IS DATA, not engine code: <c>SHEPHERD_K15_QUOTE_PANEL=&lt;controller type&gt;:&lt;text field&gt;:&lt;image name prefix&gt;</c> -- the
/// MonoBehaviour type whose Start shows the screen, its public field holding the text, the prefix of the images drawn with it (empty: the text
/// alone). The port names its game's panel (the Vita host's defaults row, vita/shepherd/k15_fixes.inc.c; the Mac drives' env); unset or
/// malformed = no row, nothing zoomed (the engine knows no game's screens).
/// Switches (env file): <c>SHEPHERD_K15_QUOTE_ZOOM</c> unset = the row, On by default, factor 1.25 (ESTIMATE 1.2-1.3, the owner's LOOK fixes it);
/// <c>=0</c> = no row and no zoom (kit 14.4); <c>=&lt;factor&gt;</c> (1.05-2) = that factor. SHEPHERD_STRICT_ORIGINAL=1 (no PS Vita rows) = no zoom.
/// Mac / tools builds only: <c>SHEPHERD_K15_QUOTE_TEST=&lt;localisation term&gt;</c> puts that term's text (I2 Localization) in the panel at the
/// screen's start, or <c>longest:&lt;enum type&gt;:&lt;term prefix&gt;</c> the longest text of the terms &lt;term prefix&gt;&lt;each name of the enum&gt;
/// in the current language (every language's longest logged); <c>SHEPHERD_K15_QUOTE_STEPS=f:z,f:z,...</c> sets the factor from frame f on.</summary>
[ProfileOnly]
public static class K15Quote
{
    /// <summary>The panel (SHEPHERD_K15_QUOTE_PANEL "type:field:prefix"), or null: no row.</summary>
    static readonly string CtlType, TextField, ImgPrefix;
    static readonly bool _panel = ReadPanel(out CtlType, out TextField, out ImgPrefix);
    static bool ReadPanel(out string type, out string field, out string prefix)
    {
        type = field = prefix = null;
        var p = Environment.GetEnvironmentVariable("SHEPHERD_K15_QUOTE_PANEL")?.Split(':');
        if (p == null || p.Length != 3 || p[0].Trim().Length == 0 || p[1].Trim().Length == 0) return false;
        type = p[0].Trim(); field = p[1].Trim(); prefix = p[2].Trim();
        return true;
    }
    /// <summary>The factor the row's On applies (1 = none).</summary>
    public static readonly float Factor = ReadFactor(out _row);
    static readonly bool _row;
    /// <summary>The row exists (and the zoom may apply): a panel named, the Vita profile, the switch not 0, kit #6's rows not off (strict original turns them off).</summary>
    public static bool Row => _row;
    /// <summary>The owner's choice (vita-settings.txt "quote_zoom=on|off"; default On).</summary>
    public static bool Zoom = true;
    static float ReadFactor(out bool row)
    {
        var v = Environment.GetEnvironmentVariable("SHEPHERD_K15_QUOTE_ZOOM")?.Trim();
        row = _panel && Profile.Vita && v != "0" && Environment.GetEnvironmentVariable("SHEPHERD_K6_TOGGLES") != "0";
        if (!row) return 1f;
        return !string.IsNullOrEmpty(v) && float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var f) && f >= 1.05f && f <= 2f ? f : 1.25f;
    }
    /// <summary>The factor in force now (1 = the PC layout).</summary>
    public static float Now => _row && Zoom ? _test > 0f ? _test : Factor : _test > 0f ? _test : 1f;
    static float _test;

    // the panel's objects (engine records: identity compares only); null = no such screen up
    static NGameObject _text, _div0, _div1;
    static bool _live;
    static long _drawsZoomed, _screens;
    static float _lastLogged = -1f;

    /// <summary>Lifecycle.For (through VitaToggles.Watches): the named panel's controller type is watched while the row exists (or a Mac test).</summary>
    public static bool Watches(Type t) => (_row || (TestOn && _panel)) && t.FullName == CtlType;
    /// <summary>The controller's Start (Lifecycle, through VitaToggles.AfterStart): its text field's component and the panel's two prefixed images.</summary>
    public static void AfterStart(object o)
    {
        try
        {
            var ctl = (Component)o;
            var tmp = ctl.GetType().GetField(TextField, BindingFlags.Instance | BindingFlags.Public)?.GetValue(ctl) as Component;
            if (tmp == null) { Log.Warn($"[k15 quote] the panel's text ({CtlType}.{TextField}) not found: drawn as the PC's layout"); return; }
            var root = ctl.GetComponentInParent<Canvas>()?.rootCanvas?.transform ?? ctl.transform;
#if !SHEPHERD_EBOOT
            if (K12Dump.Dir != null) K12Dump.Dump(root, Path.Combine(K12Dump.Dir, "k15-panel.txt"));
#endif
            // the images: the two Images named '<prefix>*' under the text's parent (the panel), else anywhere under the root canvas (no prefix: none)
            Transform d0 = null, d1 = null;
            void Find(Transform t)
            {
                for (int i = 0; i < t.childCount && d1 == null; i++)
                {
                    var c = t.GetChild(i);
                    if (ImgPrefix.Length > 0 && c.name.StartsWith(ImgPrefix, StringComparison.Ordinal) && c.GetComponent<Image>() != null) { if (d0 == null) d0 = c; else d1 = c; }
                    if (d1 == null) Find(c);
                }
            }
            if (tmp.transform.parent != null) Find(tmp.transform.parent);
            if (d1 == null) { d0 = null; Find(root); }
            _text = Objects.Get<NGameObject>(tmp.gameObject); _div0 = d0 != null ? Objects.Get<NGameObject>(d0.gameObject) : null; _div1 = d1 != null ? Objects.Get<NGameObject>(d1.gameObject) : null;
            _live = _text != null; _screens++;
            Log.Info($"[k15 quote] the panel ({CtlType}): '{tmp.name}' + {(d1 != null ? "the images '" + d0.name + "' / '" + d1.name + "'" : d0 != null ? "one image '" + d0.name + "' (the second not found)" : ImgPrefix.Length > 0 ? "no '" + ImgPrefix + "*' image found" : "no image named")} -- " +
                     (_row && Zoom ? $"drawn x{Factor.ToString(System.Globalization.CultureInfo.InvariantCulture)} about the screen's centre (Settings > Game > PS Vita > Zoom the loading quotes: On)" : _row ? "the PC's layout (the row is Off)" : "the PC's layout") + (TestOn ? " [Mac test]" : ""));
#if !SHEPHERD_EBOOT
            TestStart(tmp);
#endif
        }
        catch (Exception e) { _live = false; Log.Warn("[k15 quote] " + e.GetBaseException().Message + " (the quote drawn as the PC's layout)"); }
    }

    /// <summary>The UI passes, per drawn CanvasRenderer: the zoom for this renderer now (1 = drawn as it is).</summary>
    internal static float Of(NCanvasRenderer cr, bool count = true)
    {
        if (!_live) return 1f;
        if (_text == null || _text.Destroyed) { _live = false; _text = _div0 = _div1 = null; return 1f; }
        var go = cr.Go;
        if (go == null || !(go == _text || go == _div0 || go == _div1 || go.Transform.Parent?.Go == _text)) return 1f;
        float z = Now;
        if (z != 1f && count) _drawsZoomed++;
        return z;
    }
    /// <summary>m (canvas -> screen pixels, y up) scaled by z about the screen's centre (w / 2, h / 2): rows 0 and 1 (what the UI passes read).</summary>
    internal static void Apply(ref Matrix4x4 m, float z, float w, float h)
    {
        float cx = w * 0.5f, cy = h * 0.5f;
        m.m00 *= z; m.m01 *= z; m.m02 *= z; m.m03 = m.m03 * z + cx * (1f - z);
        m.m10 *= z; m.m11 *= z; m.m12 *= z; m.m13 = m.m13 * z + cy * (1f - z);
    }

    // ---------------------------------------------------------------- the settings row's state (VitaToggles.K12: the Game tab, the file)
    public static void Set(bool on) { Zoom = on; Log.Info("[k15 quote] Zoom the loading quotes " + (on ? "On (x" + Factor.ToString(System.Globalization.CultureInfo.InvariantCulture) + ")" : "Off (the PC's layout)")); }

    public static string Describe() => !_row ? "[k15 quote] no row: the loading quotes as the PC's layout (" + (!_panel ? "no panel named: SHEPHERD_K15_QUOTE_PANEL unset or not type:field:prefix" : Profile.Vita ? Environment.GetEnvironmentVariable("SHEPHERD_K6_TOGGLES") == "0" ? "kit #6's rows off / strict original" : "SHEPHERD_K15_QUOTE_ZOOM=0" : "not the Vita profile") + ")"
        : $"[k15 quote] Zoom the loading quotes: the row in Settings > Game > PS Vita, the panel ({CtlType}.{TextField} + '{ImgPrefix}*' images) drawn x{Factor.ToString(System.Globalization.CultureInfo.InvariantCulture)} while On (default On; SHEPHERD_K15_QUOTE_ZOOM=0 = kit 14.4)";
    public static string Summary() => $"[k15 quote] {_screens} panel screen(s), {_drawsZoomed:N0} draw(s) zoomed" + (_row ? $" (x{Factor.ToString(System.Globalization.CultureInfo.InvariantCulture)}, the row {(Zoom ? "On" : "Off")} at the end)" : " (no row)");

    // ---------------------------------------------------------------- Mac test: the longest quote, the factor steps
#if !SHEPHERD_EBOOT
    static readonly string TestTerm = Environment.GetEnvironmentVariable("SHEPHERD_K15_QUOTE_TEST");
    static readonly string TestSteps = Environment.GetEnvironmentVariable("SHEPHERD_K15_QUOTE_STEPS");
    static bool TestOn => !string.IsNullOrEmpty(TestTerm) || !string.IsNullOrEmpty(TestSteps);
    static int[] _stepF; static float[] _stepZ;
    static object _tmp; static string _testText;
    static void TestStart(Component tmp)
    {
        if (!string.IsNullOrEmpty(TestSteps))
        {
            var parts = TestSteps.Split(','); _stepF = new int[parts.Length]; _stepZ = new float[parts.Length];
            for (int i = 0; i < parts.Length; i++) { var kv = parts[i].Split(':'); _stepF[i] = int.Parse(kv[0]); _stepZ[i] = float.Parse(kv[1], System.Globalization.CultureInfo.InvariantCulture); }
        }
        if (string.IsNullOrEmpty(TestTerm)) return;
        _tmp = tmp;
        var lm = tmp.GetType().Assembly.GetType("I2.Loc.LocalizationManager") ?? AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType("I2.Loc.LocalizationManager")).FirstOrDefault(t => t != null);
        var get = lm?.GetMethods(BindingFlags.Static | BindingFlags.Public).FirstOrDefault(mi => mi.Name == "GetTranslation" && mi.GetParameters().Length >= 1 && mi.GetParameters()[0].ParameterType == typeof(string));
        string Tr(string term, string lang = null)
        {
            var ps = get.GetParameters(); var args = new object[ps.Length]; args[0] = term;
            for (int i = 1; i < ps.Length; i++) args[i] = ps[i].Name == "overrideLanguage" ? lang : ps[i].HasDefaultValue ? ps[i].DefaultValue : null;
            return get.Invoke(null, args) as string;
        }
        if (get == null) { Log.Warn("[k15 quote] TEST: I2.Loc.LocalizationManager.GetTranslation not found"); return; }
        if (TestTerm.StartsWith("longest:", StringComparison.Ordinal))
        {   // longest:<enum type>:<term prefix> -- the terms <prefix><each name of the enum>
            var lp = TestTerm.Split(':'); string enumType = lp.Length > 1 ? lp[1] : "", termPrefix = lp.Length > 2 ? lp[2] : "";
            var qt = AppDomain.CurrentDomain.GetAssemblies().Select(a => a.GetType(enumType)).FirstOrDefault(t => t != null);
            if (qt == null || !qt.IsEnum) Log.Warn($"[k15 quote] TEST: the enum type '{enumType}' not found");
            var names = qt != null && qt.IsEnum ? Enum.GetNames(qt) : Array.Empty<string>();
            string Longest(string lang, out string term, out int lines)
            {
                string best = null; term = null; lines = 0;
                foreach (var n in names) { var s = Tr(termPrefix + n, lang); if (!string.IsNullOrEmpty(s) && (best == null || s.Length > best.Length)) { best = s; term = termPrefix + n; } }
                if (best != null) lines = best.Split('\n').Length;
                return best;
            }
            var cur = lm.GetProperty("CurrentLanguage", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) as string;
            if (lm.GetMethod("GetAllLanguages", BindingFlags.Static | BindingFlags.Public, null, new[] { typeof(bool) }, null)?.Invoke(null, new object[] { true }) is System.Collections.IEnumerable all)
                foreach (string l in all) { var s = Longest(l, out var t, out var ln); Log.Info($"[k15 quote] TEST language '{l}': the longest text {t} ({s?.Length ?? 0} chars, {ln} line break(s)+1): {s?.Replace("\n", " / ")}"); }
            _testText = Longest(null, out var bestTerm, out _);
            Log.Info($"[k15 quote] TEST the longest text of the current language '{cur}': {bestTerm} ({_testText?.Length ?? 0} chars)");
        }
        else _testText = Tr(TestTerm);
    }
    /// <summary>Boot loop, every frame (Mac test only): the factor steps and the test text (written while the screen shows another).</summary>
    public static void TestFrame()
    {
        if (_stepF != null) for (int i = 0; i < _stepF.Length; i++) if (Time.FrameCount >= _stepF[i]) _test = _stepZ[i];
        if (_test != _lastLogged && _stepF != null) { _lastLogged = _test; Log.Info($"[k15 quote] TEST f{Time.FrameCount}: the factor is now {_test}"); }
        if (_tmp is Component c && c != null && _testText != null)
        {
            var p = c.GetType().GetProperty("text", BindingFlags.Instance | BindingFlags.Public);
            if (p != null && !Equals(p.GetValue(c), _testText)) p.SetValue(c, _testText);
        }
    }
#else
    const bool TestOn = false;
#endif
}
