using System.Linq.Expressions;
using System.Reflection;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.2 logic (BRIEF-14-2 item 6; vita/notes/kit14-2-logic.md): <b>Rewired polls only what a Vita has.</b> A Vita has its pad (the
/// Unity-input joystick of Icalls/VitaPad.cs) and its front touch (the mouse of Icalls/VitaTouch.cs) -- no keyboard. Rewired still kept its
/// Keyboard controller enabled: every update (Update and every FixedUpdate) it ran the keyboard's element updaters and, per player, the
/// keyboard maps' action evaluation and their modifier-key checks -- the largest single share of Rewired's per-frame IL (Mac IL block
/// counts, the intro room) for a device that can never press a key. This sets Rewired's own per-platform switch for keyboard-less platforms,
/// ConfigVars.PlatformVars.disableKeyboard, on every platform entry before the InputManager's Awake reads it: Rewired then builds its
/// Keyboard controller with enabled = false and skips it in its own update loop (its documented console set-up; the game's code is not
/// touched, the controller and its maps stay assigned, hasKeyboard stays true). The mouse (touch) and the joysticks are polled as before.
/// <para>Exact where no keyboard key can be down: under the Vita profile the pad is a joystick (Joystick1Button codes, never a keyboard key)
/// unless SHEPHERD_VITA_PAD_KEYS=1 (the pad pressed as keyboard keys), and nothing else presses keyboard keys unless SHEPHERD_PRESS (Mac test
/// presses) is set -- either one keeps the keyboard enabled (logged). The proof is the check below: every action value of every player,
/// every frame, ON vs OFF, on the pad routes.</para>
/// <para><c>SHEPHERD_K142_REWIRED=0</c>: kit 14.1 exactly (the keyboard enabled). <c>SHEPHERD_K142_REWIRED_HASH=&lt;file&gt;</c> (Mac / tools builds):
/// one line per frame (Rewired's Update loop, at the frame end) and one per fixed step (its FixedUpdate loop, after the step's FixedUpdate
/// messages), the hash of every player's every action (GetButton / Down / Up / Prev, the single / double / short / long press and
/// repeating states, GetAxis / Raw / Prev / RawPrev, the button and axis times) and of each player's and ReInput's last active controller --
/// the arms' lines must be equal line for line.</para>
/// <para>Where a game's own code reads <c>Controller.enabled</c> (a scan of its assemblies' call sites tells): a joystick search or a mouse
/// test reads the same value either way; Rewired's glyph add-on (Rewired.Glyphs.GlyphTools) reads the keyboard's -- with the mouse or the
/// keyboard last active it takes the keyboard only while enabled, and every lookup drops the maps of disabled controllers -- and is reached
/// only from the add-on's two components (UnityUIPlayerControllerElementGlyphBase.Update, UnityUITextMeshProGlyphHelper). Where one of them
/// is alive the keyboard's state can change a glyph, so <see cref="SeeType"/> names every Rewired.Glyphs behaviour type that comes alive.</para></summary>
[ProfileOnly]   // switch names and log text only: no property-bag key is read here (Assets/Diet.cs)
public static class K142Rewired
{
    static readonly string Mode = Environment.GetEnvironmentVariable("SHEPHERD_K142_REWIRED");
    /// <summary>The row asked for (Vita profile, not switched off).</summary>
    public static readonly bool Asked = Profile.Vita && Mode != "0";
    static readonly bool PressKeys = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SHEPHERD_PRESS"));
    static int _set, _logged;

    /// <summary>Icalls/VitaPad.cs BeforeAwake, after alwaysUseUnityInput: the InputManager's ConfigVars, before its Awake.</summary>
    public static void Configure(object configVars)
    {
        if (!Asked || configVars == null) return;
        if (Impl.VitaPad.AsKeys || PressKeys)
        {
            if (_logged++ == 0) Log.Info("[k142] rewired: the keyboard stays enabled -- " + (Impl.VitaPad.AsKeys ? "SHEPHERD_VITA_PAD_KEYS=1 presses the pad as keyboard keys" : "SHEPHERD_PRESS presses keyboard keys"));
            return;
        }
        const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
        int n = 0, already = 0; var set = new List<string>();
        try
        {
            foreach (var f in configVars.GetType().GetFields(I))
            {
                var pv = f.GetValue(configVars);
                var dk = pv?.GetType().GetField("disableKeyboard", I);
                if (dk == null || dk.FieldType != typeof(bool)) continue;
                if ((bool)dk.GetValue(pv)) { already++; set.Add(f.Name); }
                dk.SetValue(pv, true); n++;
            }
        }
        catch (Exception e) { Log.Warn("[k142] rewired: the keyboard stays enabled (" + e.GetBaseException().Message + ")"); return; }
        if (n == 0) { Log.Warn("[k142] rewired: no ConfigVars platform entry with disableKeyboard: the keyboard stays enabled"); return; }
        _set++;
        if (_logged++ == 0) Log.Info("[k142] rewired: polls only what a Vita has -- PlatformVars.disableKeyboard set on " + n + " platform entries (" + already +
                                      " already set by the game's data" + (set.Count > 0 ? ": " + string.Join(" ", set) : "") + "); pad (joystick) and touch (mouse) as before; SHEPHERD_K142_REWIRED=0 = the keyboard enabled (kit 14.1)");
    }
    /// <summary>Review fix (kit 14.2 logic v2): Lifecycle.For(type), once per behaviour type that comes alive. A Rewired.Glyphs component reads
    /// the keyboard's enabled state in its glyph lookups (see the class summary): named once ("!!": a picture the row could change), counted
    /// for the exit line. Cost: one namespace test per behaviour type, once.</summary>
    public static void SeeType(Type t)
    {
        if (!Asked) return;
        var ns = t.Namespace;
        if (ns == null || !ns.StartsWith(GlyphNs, StringComparison.Ordinal)) return;
        if (_glyphTypes++ == 0) _firstGlyph = t.FullName;
        if (_set > 0) Log.Warn("[k142] rewired: !! a Rewired.Glyphs component came alive (" + t.FullName + "): its glyph lookups read the keyboard's enabled state -- " +
                               "with the touch (the mouse) last active its glyph can differ from kit 14.1's; SHEPHERD_K142_REWIRED=0 = the keyboard enabled");
    }
    static int _glyphTypes; static string _firstGlyph;
#if !SHEPHERD_EBOOT
    // (Mac / tools builds: SHEPHERD_K142_GLYPHNS=<namespace> -- the detector's negative control, e.g. a Rewired namespace whose components ARE alive)
    static readonly string GlyphNs = Environment.GetEnvironmentVariable("SHEPHERD_K142_GLYPHNS") is { Length: > 0 } g ? g : "Rewired.Glyphs";
#else
    const string GlyphNs = "Rewired.Glyphs";
#endif
    /// <summary>The exit summary's line (null: the row never acted).</summary>
    public static string Summary() => _set == 0 ? null : "[k142] rewired: " + _set + " InputManager(s) set up without the keyboard" + KeyboardNow() +
        "; Rewired.Glyphs components alive: " + (_glyphTypes == 0 ? "none (nothing on screen reads the keyboard's state)" : "!! " + _glyphTypes + " type(s), first " + _firstGlyph);
    static string KeyboardNow()
    {
        try
        {
            var re = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Rewired_Core")?.GetType("Rewired.ReInput");
            var ctl = re?.GetProperty("controllers", BindingFlags.Static | BindingFlags.Public)?.GetValue(null);
            var kb = ctl?.GetType().GetProperty("Keyboard")?.GetValue(ctl);
            var en = kb?.GetType().GetProperty("enabled")?.GetValue(kb);
            return en == null ? "" : "; ReInput.controllers.Keyboard.enabled = " + en;
        }
        catch (Exception) { return ""; }
    }

#if !SHEPHERD_EBOOT
    // ---------------------------------------------------------------- the check: every action value, every frame (Mac / tools builds)
    static readonly string HashPath = Environment.GetEnvironmentVariable("SHEPHERD_K142_REWIRED_HASH");
    public static readonly bool HashOn = !string.IsNullOrEmpty(HashPath);
    static StreamWriter _hw;
    static bool _hashBroken;
    static Func<object, int, bool>[] _bools;
    static Func<object, int, float>[] _floats;
    static Func<object, int, double>[] _doubles;
    static Func<object, object> _lastActive;
    static Func<object> _reLastActive;
    static PropertyInfo _ctlType, _playersAll, _actions, _actId;
    static FieldInfo _ctlIdF; static PropertyInfo _ctlIdP;   // (Rewired.Controller.id is a public field in this Rewired; a property elsewhere)
    static object _playerHelper, _mapping;
    static readonly List<object> _players = new();
    static readonly List<int> _actionIds = new();
    public static long HashedFrames;

    /// <summary>Lifecycle's frame end: one line "frame \t players \t actions \t hash" -- Rewired's Update-loop state (the InputManager's Update
    /// ran last). Rewired keeps a separate state per update loop: <see cref="HashFixed"/> hashes the FixedUpdate loop's.</summary>
    public static void HashFrame(int frame) { Hash(frame, -1); _fixedFrame = -1; }
    /// <summary>Review fix (kit 14.2 logic v2): Lifecycle's fixed step, right after the step's FixedUpdate messages (the InputManager's own
    /// FixedUpdate among them, so Rewired's current loop is FixedUpdate: the values the game's FixedUpdate code read this step) -- one line
    /// "frame.f&lt;k&gt; \t players \t actions \t hash" for the frame's k-th fixed step.</summary>
    public static void HashFixed(int frame)
    {
        if (_fixedFrame != frame) { _fixedFrame = frame; _fixedK = 0; }
        Hash(frame, _fixedK++);
    }
    static int _fixedFrame = -1, _fixedK;
    public static long HashedFixed;
    static void Hash(int frame, int fixedK)
    {
        if (_hashBroken) return;
        try
        {
            if (_bools == null && !Bind()) return;
            _players.Clear();
            if (_playersAll.GetValue(_playerHelper) is System.Collections.IEnumerable ps) foreach (var p in ps) _players.Add(p);
            if (_actionIds.Count == 0 && _actions.GetValue(_mapping) is System.Collections.IEnumerable acts) foreach (var a in acts) _actionIds.Add((int)_actId.GetValue(a));
            ulong h = 14695981039346656037UL;
            void Mix(ulong v) { h ^= v; h *= 1099511628211UL; }
            foreach (var p in _players)
            {
                foreach (var id in _actionIds)
                {
                    foreach (var f in _bools) Mix(f(p, id) ? 1UL : 0UL);
                    foreach (var f in _floats) Mix((uint)BitConverter.SingleToInt32Bits(f(p, id)));
                    foreach (var f in _doubles) Mix((ulong)BitConverter.DoubleToInt64Bits(f(p, id)));
                }
                Ctl(_lastActive(p), Mix);
            }
            Ctl(_reLastActive(), Mix);
            _hw ??= new StreamWriter(HashPath, false);
            _hw.Write(frame); if (fixedK >= 0) { _hw.Write(".f"); _hw.Write(fixedK); }
            _hw.Write('\t'); _hw.Write(_players.Count); _hw.Write('\t'); _hw.Write(_actionIds.Count); _hw.Write('\t'); _hw.WriteLine(h.ToString("x16"));
            if (fixedK >= 0) HashedFixed++; else HashedFrames++;
        }
        catch (Exception e) { _hashBroken = true; Log.Warn("[k142] rewired hash: off (" + e.GetBaseException().Message + " at " + (e.GetBaseException().StackTrace ?? "").Replace("\n", " / ") + ")"); }
    }
    static void Ctl(object c, Action<ulong> mix)
    {
        if (c == null) { mix(0xffffffffUL); return; }
        mix((ulong)Convert.ToInt32(_ctlType.GetValue(c))); mix((ulong)(uint)Convert.ToInt32(_ctlIdF != null ? _ctlIdF.GetValue(c) : _ctlIdP.GetValue(c)));
    }
    public static void HashEnd() { _hw?.Flush(); _hw?.Dispose(); _hw = null; if (HashOn) Log.Info("[k142] rewired hash: " + HashedFrames + " frames (the Update loop) + " + HashedFixed + " fixed steps (the FixedUpdate loop) hashed (" + _players.Count + " players x " + _actionIds.Count + " actions) -> " + HashPath); }

    static bool Bind()
    {
        var asm = AppDomain.CurrentDomain.GetAssemblies().FirstOrDefault(a => a.GetName().Name == "Rewired_Core");
        var re = asm?.GetType("Rewired.ReInput"); var player = asm?.GetType("Rewired.Player"); var ctl = asm?.GetType("Rewired.Controller");
        if (re == null || player == null || ctl == null) return false;   // (not loaded yet: try again next frame)
        if (!(re.GetProperty("isReady", BindingFlags.Static | BindingFlags.Public)?.GetValue(null) is true)) return false;
        _playerHelper = re.GetProperty("players", BindingFlags.Static | BindingFlags.Public).GetValue(null);
        _playersAll = _playerHelper.GetType().GetProperty("AllPlayers");
        _mapping = re.GetProperty("mapping", BindingFlags.Static | BindingFlags.Public).GetValue(null);
        _actions = _mapping.GetType().GetProperty("Actions");
        _actId = asm.GetType("Rewired.InputAction").GetProperty("id");
        _ctlType = ctl.GetProperty("type"); _ctlIdF = ctl.GetField("id"); _ctlIdP = _ctlIdF == null ? ctl.GetProperty("id") : null;
        if (_ctlType == null || (_ctlIdF == null && _ctlIdP == null) || _playersAll == null || _actions == null || _actId == null) { _hashBroken = true; Log.Warn("[k142] rewired hash: off (a Rewired member this check reads is missing)"); return false; }
        string[] b = { "GetButton", "GetButtonDown", "GetButtonUp", "GetButtonPrev", "GetButtonSinglePressHold", "GetButtonSinglePressDown", "GetButtonSinglePressUp",
                       "GetButtonDoublePressHold", "GetButtonDoublePressDown", "GetButtonDoublePressUp", "GetButtonShortPress", "GetButtonShortPressDown", "GetButtonShortPressUp",
                       "GetButtonLongPress", "GetButtonLongPressDown", "GetButtonLongPressUp", "GetButtonRepeating", "GetNegativeButton", "GetNegativeButtonDown" };
        string[] f = { "GetAxis", "GetAxisRaw", "GetAxisPrev", "GetAxisRawPrev" };
        string[] d = { "GetButtonTimePressed", "GetButtonTimeUnpressed", "GetAxisTimeActive", "GetAxisTimeInactive" };
        _bools = b.Select(n => Make<bool>(player, n)).Where(x => x != null).ToArray();
        _floats = f.Select(n => Make<float>(player, n)).Where(x => x != null).ToArray();
        _doubles = d.Select(n => Make<double>(player, n)).Where(x => x != null).ToArray();
        var po = Expression.Parameter(typeof(object));   // (Player.controllers: a public field in this Rewired, a property elsewhere)
        var chf = player.GetField("controllers"); var chp = chf == null ? player.GetProperty("controllers") : null;
        Expression chx = chf != null ? Expression.Field(Expression.Convert(po, player), chf) : Expression.Property(Expression.Convert(po, player), chp);
        var gla = NonGeneric(chx.Type, "GetLastActiveController");
        _lastActive = Expression.Lambda<Func<object, object>>(Expression.Convert(Expression.Call(chx, gla), typeof(object)), po).Compile();
        var rch = re.GetProperty("controllers", BindingFlags.Static | BindingFlags.Public); var rgla = NonGeneric(rch.PropertyType, "GetLastActiveController");
        _reLastActive = Expression.Lambda<Func<object>>(Expression.Convert(Expression.Call(Expression.Property(null, rch), rgla), typeof(object))).Compile();
        Log.Info($"[k142] rewired hash: {_bools.Length} bool + {_floats.Length} float + {_doubles.Length} time getters per action, every frame -> {HashPath}");
        return true;
    }
    static MethodInfo NonGeneric(Type t, string name) => t.GetMethods(BindingFlags.Instance | BindingFlags.Public).First(m => m.Name == name && !m.IsGenericMethodDefinition && m.GetParameters().Length == 0);
    static Func<object, int, T> Make<T>(Type player, string name)
    {
        var mi = player.GetMethod(name, new[] { typeof(int) });
        if (mi == null || mi.ReturnType != typeof(T)) return null;
        var po = Expression.Parameter(typeof(object)); var pi = Expression.Parameter(typeof(int));
        return Expression.Lambda<Func<object, int, T>>(Expression.Call(Expression.Convert(po, player), mi, pi), po, pi).Compile();
    }
#endif
}
