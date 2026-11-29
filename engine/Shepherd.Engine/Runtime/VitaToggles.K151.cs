using System.Reflection;
using UnityEngine;
using UnityEngine.UI;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 15.1, two menu locks (vita/notes/kit15-1-integ.md), greyed the game's own way (the row's Interactable, as kit #6 greys
/// FullScreen Mode), again at every show and every frame while the menu is open:
/// <list type="bullet">
/// <item><b>Settings &gt; Graphics: VSync fixed On, Target Frame Rate fixed at 60</b> (owner 26 Nov: "keep it 60"). The engine already
/// paces every frame by the panel's vblank and clamps a target above 60 (Runtime/NativeDisplay.cs); the menu now shows it: the VSync row
/// greyed and On, Target Frame Rate greyed at 60 (the game's own rule greys it while VSync is On), the setting stored as VSync On / 60 and
/// applied through the game's own ScreenUtilities.ApplyVSyncSettings / GraphicsSettingsUtilities.SetTargetFramerate when it was anything
/// else (a 30 cap from a saved file is lifted to 60). Both controls' change handlers are replaced by guards (a released dialog relights a
/// row for up to a frame). <c>SHEPHERD_K151_GFXLOCK=0</c> = kit 15 (the PC rows).</item>
/// <item><b>The Pause Menu's Settings, Photo Mode and Twitch greyed</b> (owner 25 Nov: "greyed out is fine for now"): Settings from the
/// Pause Menu in a fight runs the GC heap into its cap (kit 15 STEP 2 and STEP 6); Photo Mode is not built yet; Twitch needs the
/// internet. The Main Menu's Settings stays (it fits). <c>SHEPHERD_K151_PAUSEGREY=0</c> = kit 15 (the game's buttons).</item>
/// </list>
/// Neither changes a picture or the game's state beyond these settings values: frames are only ever paced by the panel (no dt cap).</summary>
public static partial class VitaToggles
{
    /// <summary>VSync On / Target Frame Rate 60, greyed (on by default under the Vita profile).</summary>
    public static readonly bool GfxLock = Profile.Vita && Environment.GetEnvironmentVariable("SHEPHERD_K151_GFXLOCK") != "0";
    /// <summary>The Pause Menu's Settings / Photo Mode / Twitch greyed (on by default under the Vita profile).</summary>
    public static readonly bool PauseGrey = Profile.Vita && Environment.GetEnvironmentVariable("SHEPHERD_K151_PAUSEGREY") != "0";

    const string PauseType = "Lamb.UI.PauseMenu.UIPauseMenuController";
    const int Tfr60 = 1;   // the game's Target Frame Rate items: 0 "30", 1 "60", 2 unlimited (GraphicsSettingsUtilities.SetTargetFramerate)
    static readonly string[] PauseGreyFields = { "_settingsButton", "_photoModeButton", "_twitchSettingsButton" };
    static readonly Selectable[] _pauseGreyed = new Selectable[3];
    static Component _vsTog, _tfrSel;
    static Selectable _vsRow, _tfrRow;
    static FieldInfo _vsValue;
    static bool _gfxLogged, _pauseLogged, _pauseSeen;

    static bool PauseWatched(Type t) => PauseGrey && t.FullName == PauseType;
    /// <summary>A Pause Menu with greyed buttons is (or was until this frame) open: <see cref="PauseTick"/> runs every frame (Boot's loop).</summary>
    public static bool PauseLive => _pauseSeen;
    /// <summary>Every frame while <see cref="PauseLive"/> and the Settings menu is not open (its Tick does the same).</summary>
    public static void PauseTick() => K151Tick();

    /// <summary>SettingsData.Graphics: VSync On, Target Frame Rate 60; when either was something else, applied the game's own way.</summary>
    static void FixGfxData()
    {
        try
        {
            var g = GraphicsData();
            if (g == null) return;
            var fv = g.GetType().GetField("VSync"); var ft = g.GetType().GetField("TargetFrameRate");
            string was = "";
            if (fv != null && fv.GetValue(g) is bool v && !v) { fv.SetValue(g, true); was = "VSync Off"; }
            if (ft != null && ft.GetValue(g) is int t && t != Tfr60) { ft.SetValue(g, Tfr60); was += (was.Length > 0 ? ", " : "") + "Target Frame Rate " + (t == 0 ? "30" : t == 2 ? "unlimited" : t.ToString()); }
            if (was.Length == 0) return;
            GameStatic("ScreenUtilities", "ApplyVSyncSettings", null);
            GameStatic("GraphicsSettingsUtilities", "SetTargetFramerate", Tfr60);
            Log.Info("[k151] Graphics: the saved " + was + " shown and applied as VSync On / 60 (the Vita's panel; SHEPHERD_K151_GFXLOCK=0: the PC rows)");
        }
        catch (Exception e) { Log.Warn("[k151] Graphics: VSync / Target Frame Rate not fixed (" + e.GetBaseException().Message + ")"); }
    }

    static void GameStatic(string type, string method, object arg)
    {
        var m = _gameAsm?.GetType(type)?.GetMethod(method, BindingFlags.Static | BindingFlags.Public, null, arg == null ? Type.EmptyTypes : new[] { arg.GetType() }, null);
        m?.Invoke(null, arg == null ? null : new[] { arg });
    }

    /// <summary>The Graphics tab's Start (after the game's Configure): both rows shown fixed and greyed, their handlers guarded.</summary>
    static void FixGfxRows(MonoBehaviour gs)
    {
        try
        {
            _gameAsm ??= gs.GetType().Assembly;
            if (_menu == null) { _menu = gs; _next = Time.Realtime + 1.0; Live = true; }
            FixGfxData();
            var content = (Get(gs, "_scrollRect") as ScrollRect)?.content;
            _vsTog = Get(gs, "_vSyncSwitch") as Component;
            _tfrSel = Get(gs, "_targetFpsSelector") as Component;
            _vsRow = RowOf(_vsTog, content)?.GetComponent<Selectable>();
            _tfrRow = Get(gs, "_targetFpsSelectable") as Selectable;
            if (_vsTog == null || _tfrSel == null || _vsRow == null || _tfrRow == null) throw new InvalidOperationException("the VSync / Target Frame Rate rows not found");
            _vsValue = _vsTog.GetType().GetField("_value", I);
            SetToggleOf(_vsTog, true, true);
            if (_tfrSel.GetType().GetProperty("ContentIndex", I)?.GetValue(_tfrSel) is int ci && ci != Tfr60) SetProp(_tfrSel, "ContentIndex", Tfr60);
            GreyGfx();
            _vsTog.GetType().GetField("OnValueChanged").SetValue(_vsTog, new Action<bool>(OnVsChanged));
            _tfrSel.GetType().GetField("OnSelectionChanged").SetValue(_tfrSel, new Action<int>(OnTfrChanged));
            var onShow = gs.GetType().GetField("OnShow", BindingFlags.Instance | BindingFlags.Public);
            onShow?.SetValue(gs, Delegate.Combine((Delegate)onShow.GetValue(gs), new Action(GreyGfx)));
            if (!_gfxLogged) { _gfxLogged = true; Log.Info("[k151] Settings > Graphics: VSync greyed and fixed On, Target Frame Rate greyed at 60 (the Vita's panel; SHEPHERD_K151_GFXLOCK=0: the PC rows)"); }
        }
        catch (Exception e) { K151Forget(); Log.Warn("[k151] Settings > Graphics: VSync / Target Frame Rate left as the game shows them (" + e.GetBaseException().Message + ")"); }
    }

    static void GreyGfx() { SetInteractable(_vsRow, false); SetInteractable(_tfrRow, false); }

    /// <summary>The VSync toggle's handler in place of the game's (MMToggle flips its value, then raises this): back On at once.</summary>
    static void OnVsChanged(bool on)
    {
        if (!on && _vsTog != null) SetToggleOf(_vsTog, true, true);
        FixGfxData(); GreyGfx();
        if (!on) Log.Info("[k151] VSync Off refused (a released dialog had made the row selectable): back On (the Vita's panel)");
    }

    /// <summary>The Target Frame Rate selector's handler in place of the game's: back to 60 at once.</summary>
    static void OnTfrChanged(int index)
    {
        if (index != Tfr60 && _tfrSel != null) SetProp(_tfrSel, "ContentIndex", Tfr60);
        FixGfxData(); GreyGfx();
        if (index != Tfr60) Log.Info("[k151] Target Frame Rate " + (index == 0 ? "30" : "unlimited") + " refused: back to 60 (the Vita's panel)");
    }

    /// <summary>The Pause Menu's Start: Settings, Photo Mode and Twitch greyed.</summary>
    static void PauseStart(Component pause)
    {
        string done = "";
        for (int i = 0; i < PauseGreyFields.Length; i++)
        {
            try
            {
                var b = Get(pause, PauseGreyFields[i]) as Selectable;
                _pauseGreyed[i] = b;
                if (b == null) continue;
                SetInteractable(b, false);
                done += (done.Length > 0 ? ", " : "") + PauseGreyFields[i].Substring(1);
            }
            catch (Exception e) { _pauseGreyed[i] = null; Log.Warn("[k151] Pause Menu: " + PauseGreyFields[i] + " left as the game shows it (" + e.GetBaseException().Message + ")"); }
        }
        _pauseSeen = true;
        if (!_pauseLogged) { _pauseLogged = true; Log.Info("[k151] Pause Menu: " + done + " greyed (Settings does not fit a fight's memory yet; Photo Mode not built; Twitch needs the internet; SHEPHERD_K151_PAUSEGREY=0: the game's buttons)"); }
    }

    /// <summary>Every frame (VitaToggles.Tick): the rows and buttons greyed again (a pushed dialog's release or a menu's show relights
    /// them), the VSync toggle back On after the game's Reset All (its Configure sets the new default, Off). Only ever greys.</summary>
    static void K151Tick()
    {
        if (_vsRow != null)
        {
            if (_vsRow.interactable) SetInteractable(_vsRow, false);
            if (_tfrRow != null && _tfrRow.interactable) SetInteractable(_tfrRow, false);
            if (_vsValue != null && _vsValue.GetValue(_vsTog) is bool v && !v) { SetToggleOf(_vsTog, true, true); FixGfxData(); }
        }
        if (!_pauseSeen) return;
        bool any = false;
        for (int i = 0; i < _pauseGreyed.Length; i++)
        {
            var b = _pauseGreyed[i];
            if (b == null) { _pauseGreyed[i] = null; continue; }   // (destroyed with its menu)
            any = true;
            if (b.interactable) SetInteractable(b, false);
        }
        _pauseSeen = any;
    }

    static void K151Forget() { _vsTog = _tfrSel = null; _vsRow = _tfrRow = null; _vsValue = null; }
}
