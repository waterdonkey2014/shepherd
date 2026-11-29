namespace Shepherd.Engine.Runtime;

/// <summary>One-way exits inside a scene, named by DATA.
///
/// The host's JIT eviction hears an area handoff when a scene load starts (Icalls/BundleIcalls LoadSceneAsync) and when the game unloads
/// its unused assets: the area being left; its own compiled code goes a grace later. A game can also leave an area for good WITHOUT a
/// scene load -- it builds the next area inside the scene already loaded -- and then only the slow idle rule sees it. This lets the
/// port name such exits: a short table of the game's own announcements (lines the game writes with Debug.Log), each with a label. When
/// the game logs a line that starts with a table entry's text, the engine sends the host the same note a scene load sends
/// (Diag/VitaHost.K15Scene, checkpoint kind 15) with "exit: &lt;label&gt;" as its text. Nothing else: no game state is read or changed,
/// nothing is drawn, the note allocates nothing (its string is made once, when the table is read).
///
/// THE TABLE IS DATA, not engine code: <c>SHEPHERD_K151_EXITS=&lt;label&gt;=&lt;line start&gt;[;&lt;label&gt;=&lt;line start&gt;...]</c>
/// (a label: letters, digits, '-' or '_'; at most 16 entries; an entry that does not parse is left out and named on the Describe line).
/// The port's host sets it (in a JIT app with eviction on, unless SHEPHERD_K151_ONEWAY=0); the engine names no game's events and without
/// the variable there is no table. The note itself is sent only where a scene load's is (Runtime/K9Gc.JitNote: the Vita host, a JIT app,
/// eviction on); on any other build a match is counted and logged, nothing more -- that is what a Mac drive checks (the exits found at
/// their frames; every record and picture as without the table).
/// MAIN THREAD ONLY, enforced here: a matching line logged from any other thread (Environment.CurrentManagedThreadId is not the engine's
/// main thread, Impl/Core.MainThread) is counted and logged as such and sends no note -- the note stops the world from its caller's
/// thread, and the host's handoff code is the main thread's. The table's lines must be ones the game logs on its main thread.
/// [ProfileOnly]: reads no property-bag keys.</summary>
[ProfileOnly]
public static class AreaExits
{
    const int MaxEntries = 16;
    static readonly string[] _starts, _labels, _notes;
    static readonly int[] _hits;
    static int _offMain;   // (matching lines logged off the main thread: no note; Interlocked)
    static readonly string _bad = "";
    static readonly bool _off;
    /// <summary>True when a table was given (and the row not switched off): Internal_Log tests one bool otherwise.</summary>
    public static readonly bool On;

    static AreaExits()
    {
        _off = Environment.GetEnvironmentVariable("SHEPHERD_K151_ONEWAY") is "0" or "off" or "false" or "no";
        var raw = Environment.GetEnvironmentVariable("SHEPHERD_K151_EXITS");
        var starts = new List<string>(); var labels = new List<string>();
        if (!_off && !string.IsNullOrEmpty(raw))
            foreach (var e in raw.Split(';'))
            {
                if (e.Length == 0) continue;
                int eq = e.IndexOf('=');
                var label = eq > 0 ? e[..eq].Trim() : "";
                var start = eq > 0 ? e[(eq + 1)..] : "";
                bool ok = label.Length > 0 && label.Length <= 24 && start.Length >= 4 && starts.Count < MaxEntries;
                foreach (var c in label) ok &= char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_';
                if (ok) { labels.Add(label); starts.Add(start); }
                else _bad += (_bad.Length > 0 ? ", " : "") + "'" + e + "'";
            }
        _labels = labels.ToArray(); _starts = starts.ToArray(); _hits = new int[_starts.Length];
        _notes = new string[_starts.Length];
        for (int i = 0; i < _notes.Length; i++) _notes[i] = "exit: " + _labels[i];
        On = _starts.Length > 0;
    }

    /// <summary>A Debug.Log line of the game (Icalls/AppIcalls Internal_Log, any thread; the caller tested <see cref="On"/>).</summary>
    public static void OnGameLog(string msg)
    {
        if (msg == null) return;
        for (int i = 0; i < _starts.Length; i++)
        {
            if (!msg.StartsWith(_starts[i], StringComparison.Ordinal)) continue;
            if (Environment.CurrentManagedThreadId != Impl.Core.MainThread)
            {
                Interlocked.Increment(ref _offMain);
                Log.Info($"[k151 exits] f{Time.FrameCount} a line matching '{_labels[i]}' logged off the main thread (managed thread {Environment.CurrentManagedThreadId}): not an exit -- no note (main thread only)");
                return;
            }
            _hits[i]++;
            bool sent = K9Gc.JitNote;
            if (sent) Diag.VitaHost.K15Scene(_notes[i]);
            Log.Info($"[k151 exits] f{Time.FrameCount} one-way exit '{_labels[i]}' (the game's line starts '{_starts[i]}'): " +
                     (sent ? "the area handoff sent to the JIT's eviction" : "counted only (no JIT eviction in this build: no note sent)"));
            return;
        }
    }

    /// <summary>One line at the start of the log: the table as read.</summary>
    public static string Describe()
    {
        if (!On) return "[k151 exits] no row: no one-way exit table (" + (_off ? "SHEPHERD_K151_ONEWAY=0" : "SHEPHERD_K151_EXITS is not set" + (_bad.Length > 0 ? "; not usable: " + _bad : "")) + "): an area left without a scene load is seen by the idle rule only";
        var s = "";
        for (int i = 0; i < _starts.Length; i++) s += (i > 0 ? "; " : "") + _labels[i] + " = a game line starting '" + _starts[i] + "'";
        return $"[k151 exits] ON: {_starts.Length} one-way exit(s) named by SHEPHERD_K151_EXITS ({s})" + (_bad.Length > 0 ? "; left out (not label=text): " + _bad : "") +
               "; each is an area handoff for the JIT's eviction, as a scene load is (" + (K9Gc.JitNote ? "sent to the host" : "this build has no JIT eviction: counted only") + "; SHEPHERD_K151_ONEWAY=0 = none)";
    }

    /// <summary>One line at the end of the log: how often each exit was seen.</summary>
    public static string Summary()
    {
        if (!On) return "[k151 exits] none (no table)";
        var s = ""; int n = 0;
        for (int i = 0; i < _starts.Length; i++) { s += (i > 0 ? ", " : "") + _labels[i] + " " + _hits[i]; n += _hits[i]; }
        return $"[k151 exits] {n} one-way exit(s) seen ({s}); notes {(K9Gc.JitNote ? "sent" : "not sent (no JIT eviction in this build)")}" +
               (Volatile.Read(ref _offMain) > 0 ? $"; {Volatile.Read(ref _offMain)} matching line(s) logged off the main thread, not taken" : "");
    }
}
