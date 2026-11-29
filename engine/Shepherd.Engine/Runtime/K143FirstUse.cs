using System.Diagnostics;

namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.3 ui (measurement only, changes nothing): the time the engine spends building its per-type tables the first time a type
/// reaches them -- Lifecycle's message table (Awake / OnEnable / Update ... looked up by reflection, the type's attributes read, and the three
/// per-type watchers it calls), the clone's field plan and its deep-copy decision, the constructor lookup. A menu opened for the first time
/// meets dozens of new types at once; this says how much of that frame these first uses were. One line per frame whose first uses took 2 ms or
/// more in all (the first 200 such frames), printed at the NEXT frame's start (Lifecycle.Frame, right after Time.BeginFrame):
/// `[k143] f&lt;N&gt; first-use type tables: &lt;n&gt; type(s) new to the messages table (&lt;ms&gt;), &lt;n&gt; clone plan(s) (&lt;ms&gt;), &lt;n&gt; deep-copy kind(s)
/// (&lt;ms&gt;), &lt;n&gt; constructor(s) (&lt;ms&gt;); in all &lt;ms&gt; (nested first uses counted once)`. A kind's time includes the first uses nested in it
/// (a deep-copy kind that builds a clone plan); "in all" counts each moment once. It is an upper bound of what building the tables ahead of
/// time would save: the watchers in the message table's time have side effects and cannot be run ahead. A miss costs two timestamp reads; a
/// hit nothing. SHEPHERD_K143_FIRSTUSE=0: no lines.</summary>
[ProfileOnly]
public static class K143FirstUse
{
    public static readonly bool On = K143Settings.Master && Environment.GetEnvironmentVariable("SHEPHERD_K143_FIRSTUSE") != "0";
    public const int Msgs = 0, Plan = 1, Deep = 2, Ctor = 3;
    /// <summary>A frame's tallies wait to be printed at the next frame start (one bool test there).</summary>
    public static bool Pending;
    static readonly int[] _n = new int[4]; static readonly long[] _t = new long[4];
    static long _all;   // the frame's first-use time with nested ones counted once
    static readonly List<(long s, long e)> _spans = new();   // this frame's counted spans (a nested span ends before its parent)
    static int _frame = -1, _lines;
    public static long Start() => On && Environment.CurrentManagedThreadId == Impl.Core.MainThread ? Stopwatch.GetTimestamp() : 0;
    public static void Done(int kind, long t0)
    {
        if (!On || t0 == 0 || Environment.CurrentManagedThreadId != Impl.Core.MainThread) return;
        long now = Stopwatch.GetTimestamp(), dt = now - t0;
        int f = Time.FrameCount;
        if (f != _frame) { Flush(); _frame = f; }
        _n[kind]++; _t[kind] += dt;
        // the spans that began after t0 are nested in this one (single thread: they ended before it): their time leaves "in all", this one's enters
        long inner = 0; int i = _spans.Count;
        while (i > 0 && _spans[i - 1].s >= t0) { i--; inner += _spans[i].e - _spans[i].s; }
        _spans.RemoveRange(i, _spans.Count - i);
        _spans.Add((t0, now)); _all += dt - inner;
        Pending = true;
    }
    /// <summary>Lifecycle.Frame, right after Time.BeginFrame (main thread): the last frame's tallies printed.</summary>
    public static void FrameStart() { Pending = false; if (Environment.CurrentManagedThreadId != Impl.Core.MainThread) return; Flush(); _frame = -1; }
    static void Flush()
    {
        if (_frame >= 0 && _all * 1000.0 / Stopwatch.Frequency >= 2.0 && _lines < 200)
        {
            _lines++;
            static string Ms(long t) => (t * 1000.0 / Stopwatch.Frequency).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms";
            Log.Info($"[k143] f{_frame} first-use type tables: {_n[0]} type(s) new to the messages table ({Ms(_t[0])}), {_n[1]} clone plan(s) ({Ms(_t[1])}), {_n[2]} deep-copy kind(s) ({Ms(_t[2])}), {_n[3]} constructor(s) ({Ms(_t[3])}); in all {Ms(_all)} (nested first uses counted once)");
        }
        Array.Clear(_n); Array.Clear(_t); _all = 0; _spans.Clear();
    }
}
