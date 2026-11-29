using Shepherd.Engine.Runtime;
namespace Shepherd.Engine.Diag;

/// <summary>Kit 14.2 menu: the profiler's windows anchored on what the game does, not on a frame number. On the play clock the frame a room is
/// reached differs from run to run (a device frame is 50-400 ms, the Mac's ~2), so a fixed frame window lands in a different screen from one
/// run to the next. <c>SHEPHERD_K7_PROF=time,win=...</c> now also takes, each as its own comma item (several windows allowed; each gets its own
/// "[window ...]" rows; a frame inside two of them counts in the first one listed, the plain frame window included):
/// <list type="bullet">
/// <item><c>win=scene:&lt;name&gt;[#k]+&lt;from&gt;:&lt;to&gt;</c> -- the anchor = the first frame that starts with that scene active (#k: the k-th time it
/// becomes the active scene; default the first);</item>
/// <item><c>win=log:&lt;text&gt;+&lt;from&gt;:&lt;to&gt;</c> -- the anchor = the frame of the first game log line (Debug.Log) containing the text;</item>
/// <item><c>win=@&lt;Screen&gt;+&lt;from&gt;:&lt;to&gt;</c> -- the anchor = the frame the game first announced that screen (the pad scripts' @Screen names);</item>
/// <item><c>win=press:&lt;button&gt;[#k]+&lt;from&gt;:&lt;to&gt;</c> -- the anchor = the frame the k-th press of that pad button (Cross, Circle, Start ...;
/// default the first) reaches the game (the native pad or a pad script);</item>
/// <item><c>win=&lt;from&gt;:&lt;to&gt;</c> with frame numbers or m+N, as before (the first such item is the old window; a later one is an extra window).</item>
/// </list>
/// The rows are the frames anchor+from .. anchor+to. +0 is the anchor's own frame: for a log line, a screen or a press the rows begin at the moment it
/// comes in (what that frame ran before it stays in the rows before: a press reaches the game in the frame's input step, before its Update), so a
/// menu's open frame is inside a press: window. The engine log says where each window landed (<c>[k7] window ...: anchor at f&lt;N&gt; ..., rows
/// f&lt;a&gt;..f&lt;b&gt;</c>) and, at the end, names a window whose anchor never came or whose frames the run never reached (no rows: a check that could not
/// run says so). A log line or a press that comes in on another thread than the main one (a game's worker logging) is only noted there: the
/// main thread anchors the window at the next frame start, with the frame the line came in as its anchor (the rows then begin at that frame
/// start; the line says so) -- the profiler's rows are the main thread's and are never touched from another thread. Nothing here runs without
/// such a window (one bool test a frame). The anchors are names and texts from the env line: nothing game-specific lives in the engine.</summary>
public static partial class K7Prof
{
    static int _curFrame;
    /// <summary>A window's anchor came in mid-frame: the rows so far close and this frame's rest goes to the window's key (its whole length is
    /// counted there at the next frame start).</summary>
    static void ReKeyNow()
    {
        if (!_init || _scene == null) return;
        var key = SceneKey(_curFrame);
        if (key == _scene) return;
        Flush(_curFrame - 1); _scene = key; _sceneFrom = _curFrame; Snapshot();
    }

    static class K142Wins
    {
        sealed class W
        {
            public string Spec, Kind, Name; public int K = 1, From, To, Seen, Anchor = -1, PendAt; public MenuClock.At A, B; public bool Said, Ended, Pend;
            public string LastScene, LastKey;
            public int Lo => Kind == "frames" ? A.Frame : Anchor < 0 ? int.MaxValue : Anchor + From;
            public int Hi => Kind == "frames" ? B.Frame : Anchor < 0 ? int.MinValue : Anchor + To;
        }
        static readonly List<W> _w = new();
        static bool _haveOld, _logs, _presses;
        static int _oldAt = -1;   // where the plain (kit 14.1) window stands in the list: a frame inside it and an earlier-listed window counts in the earlier one
        static readonly object _lk = new();   // a log line / press from another thread: noted under it, anchored by the main thread
        static volatile bool _pend;
#if !SHEPHERD_EBOOT
        /// <summary>Mac test only (never a kit line): SHEPHERD_K142_WINDEFER=1 -- every log line and press takes the other-thread path.</summary>
        static readonly bool ForceDefer = Environment.GetEnvironmentVariable("SHEPHERD_K142_WINDEFER") == "1";
#else
        const bool ForceDefer = false;
#endif
        static bool Main => !ForceDefer && _mainTid != 0 && Environment.CurrentManagedThreadId == _mainTid;
        public static bool Any;
        public static bool Presses => _presses;
        static string _prevScene;

        /// <summary>One win= value; false = the old form (the first frames window, kept as kit 14.1 parsed it).</summary>
        public static bool Parse(string v)
        {
            v = v.Trim();
            int c = v.LastIndexOf(':');
            string kind = v.StartsWith("scene:") ? "scene" : v.StartsWith("log:") ? "log" : v.StartsWith("press:") ? "press" : v.StartsWith("@") ? "screen" : null;
            if (kind == null)
            {
                if (!_haveOld) { _haveOld = true; _oldAt = _w.Count; return false; }   // the first plain window: the old field (its rows are named as before)
                if (c <= 0 || !MenuClock.Parse(v[..c], out var a0) || !MenuClock.Parse(v[(c + 1)..], out var b0)) return Bad(v);
                _w.Add(new W { Spec = v, Kind = "frames", A = a0, B = b0 }); Any = true; return true;
            }
            string left = c > 0 ? v[..c] : "";
            int p = left.LastIndexOf('+');
            if (c <= 0 || p < 0 || !int.TryParse(v[(c + 1)..], out var to) || !int.TryParse(left[(p + 1)..], out var from) || from < 0 || to < from) return Bad(v);
            var w = new W { Spec = v, From = from, To = to, Kind = kind, Name = kind == "screen" ? left[1..p] : left[(kind.Length + 1)..p] };
            if (kind is "scene" or "press") { int h = w.Name.LastIndexOf('#'); if (h > 0 && int.TryParse(w.Name[(h + 1)..], out var k) && k >= 1) { w.K = k; w.Name = w.Name[..h]; } }
            if (w.Name.Length == 0) return Bad(v);
            if (kind == "press" && !Enum.TryParse<Impl.VitaPad.B>(w.Name, true, out _)) return Bad(v);
            if (kind == "screen") { w.Name = w.Name.Replace(" ", ""); MenuClock.ParseAt("@" + w.Name, out _); }   // (MenuClock keeps the screens' frames from now on)
            if (kind is "log" or "screen") _logs = true;
            if (kind == "press") _presses = true;
            _w.Add(w); Any = true; return true;
        }
        static bool Bad(string v) { Log.Warn("[k7] window '" + v + "' not understood: no rows for it (forms: N:M, m+N:m+M, scene:<name>[#k]+N:M, log:<text>+N:M, @<Screen>+N:M, press:<button>[#k]+N:M)"); return true; }

        public static string Describe()
        {
            if (!Any) return "";
            var sb = new System.Text.StringBuilder();
            foreach (var w in _w) sb.Append(", window ").Append(w.Spec);
            return sb.ToString();
        }

        /// <summary>Every frame start (and a re-key): the anchors noted on other threads land, the scene anchors move, and the first window this
        /// frame is in, in the order listed, names its rows. <paramref name="oldKey"/> = the plain window's key when this frame is inside it (else
        /// null); null back = no window.</summary>
        public static string Key(int frame, string scene, string oldKey)
        {
            if (_pend) Pending(frame);
            bool entered = scene != _prevScene; _prevScene = scene;
            string key = null;
            for (int i = 0; i < _w.Count; i++)
            {
                if (i == _oldAt && key == null) key = oldKey;
                var w = _w[i];
                if (w.Kind == "scene" && w.Anchor < 0 && entered && scene == w.Name && ++w.Seen == w.K) Anchored(w, frame);
                if (w.Kind == "frames" && !w.Said && w.A.Frame != int.MaxValue) { w.Said = true; Log.Info("[k7] window " + w.Spec + ": rows f" + w.A.Frame + ".." + w.B.Frame); }
                if (key == null && frame >= w.Lo && frame <= w.Hi)
                {
                    if (!ReferenceEquals(scene, w.LastScene)) { w.LastScene = scene; w.LastKey = "[window " + w.Spec + "] " + scene; }
                    key = w.LastKey;
                }
            }
            if (_oldAt >= _w.Count && key == null) key = oldKey;
            return key;
        }
        /// <summary>The main thread, at a frame start: the anchors a log line or a press on another thread noted.</summary>
        static void Pending(int frame)
        {
            lock (_lk)
            {
                _pend = false;
                foreach (var w in _w)
                    if (w.Pend) { w.Pend = false; if (w.Anchor < 0) Anchored(w, w.PendAt, frame); }
            }
        }
        static void Anchored(W w, int at, int late = -1)
        {
            w.Anchor = at;
            Log.Info("[k7] window " + w.Spec + ": anchor at f" + at + (w.Kind switch { "scene" => " ('" + w.Name + "' active" + (w.K > 1 ? ", time " + w.K : "") + ")", "press" => " (the press)", "screen" => " (the screen shown)", _ => " (the game's log line)" }) +
                     ", rows f" + w.Lo + ".." + w.Hi + (late >= 0 ? " (it came in on another thread: the rows begin at the frame start f" + Math.Max(late, w.Lo) + ")" : ""));
        }
        /// <summary>A game log line (Debug.Log), after MenuClock saw it: the log and screen anchors (only with such a window).</summary>
        public static void OnGameLog(string msg)
        {
            if (!_logs || msg == null) return;
            bool main = Main, hit = false;
            lock (_lk)
                foreach (var w in _w)
                {
                    if (w.Anchor >= 0 || w.Pend) continue;
                    if (w.Kind == "log" && msg.Contains(w.Name, StringComparison.Ordinal) || w.Kind == "screen" && MenuClock.ScreenFrame(w.Name) >= 0) Hit(w, main, ref hit);
                }
            if (hit) ReKeyNow();
        }
        /// <summary>A pad button's press reached the game (Icalls/VitaPad.cs).</summary>
        public static void OnPress(string button)
        {
            bool main = Main, hit = false;
            lock (_lk)
                foreach (var w in _w)
                    if (w.Kind == "press" && w.Anchor < 0 && !w.Pend && string.Equals(w.Name, button, StringComparison.OrdinalIgnoreCase) && ++w.Seen == w.K) Hit(w, main, ref hit);
            if (hit) ReKeyNow();
        }
        /// <summary>The main thread anchors now (and re-keys after); another thread only notes the frame (the main thread anchors at its next frame start).</summary>
        static void Hit(W w, bool main, ref bool hit)
        {
            if (main) { Anchored(w, _curFrame); hit = true; }
            else { w.Pend = true; w.PendAt = _curFrame; _pend = true; }
        }
        public static void EndLines()
        {
            foreach (var w in _w)
            {
                if (w.Ended) continue; w.Ended = true;
                bool none = w.Kind == "frames" ? w.A.Frame == int.MaxValue : w.Anchor < 0;
                if (none) Log.Warn("[k7] window " + w.Spec + ": its anchor never came -- NO rows for it (not measured)");
                else if (Time.FrameCount < w.Lo) Log.Warn("[k7] window " + w.Spec + ": the run ended at f" + Time.FrameCount + ", before its first frame f" + w.Lo + " -- NO rows for it (not measured)");
                else if (Time.FrameCount < w.Hi) Log.Info("[k7] window " + w.Spec + ": the run ended at f" + Time.FrameCount + " inside it (rows to that frame)");
            }
        }
    }
    /// <summary>Kit 14.2 menu: every game log line (Icalls/AppIcalls.cs) -- the log: and @Screen windows' anchors (nothing without one).</summary>
    public static void OnGameLog(string msg) { if (K142Wins.Any) K142Wins.OnGameLog(msg); }
    /// <summary>Kit 14.2 menu: a pad press reached the game (Icalls/VitaPad.cs) -- the press: windows' anchors (nothing without one).</summary>
    public static void OnPress(string button) { if (K142Wins.Presses) K142Wins.OnPress(button); }
    /// <summary>Kit 14.2 menu: any press: window (VitaPad asks before it names the button).</summary>
    public static bool WantsPresses => K142Wins.Presses;
}
