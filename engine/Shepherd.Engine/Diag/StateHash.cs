using Shepherd.Engine.Native;
namespace Shepherd.Engine.Diag;

/// <summary>Kit #7 tests track (vita/notes/kit7-tests.md): per-frame STATE checksums, the replay fixtures' and the lockstep rig's
/// signal (vita/tests/fixtures, vita/tests/lockstep). SHEPHERD_STATE_HASH=&lt;file&gt;: after every frame one line
///   frame  live  active  transforms  objects  behaviours  rng  time  total
/// -- live = live records (Objects.ById), active = enabled behaviours (Lifecycle.Active), then 64-bit hashes of: every live transform's
/// stored state (raw float bits of local position / rotation / scale, the RectTransform fields, its parent and its children in order),
/// every GameObject's active / layer / scene, every behaviour's enabled + lifecycle flags (Awoken, Started, OnEnable delivered), the
/// game's random number calls (UnityEngine.Random: call count and seed), the clocks (frame count, time, unscaled, fixed, deltaTime,
/// timeScale: raw bits); total = all of them. The per-record parts are sums of per-record hashes keyed by instance id, so they do not
/// depend on any enumeration order: two runs agree on a frame iff the same records hold the same state. Read-only: it reads stored
/// fields (no lazily computed world matrix is built, no icall, no game code), so a run with it on draws the same frames (checked:
/// kit7-tests.md). SHEPHERD_STATE_DUMP=&lt;frame&gt;[,...]: at those frames every record's hashed fields also go to
/// &lt;file&gt;.f&lt;frame&gt;.tsv (one line per record, sorted by instance id), so the first differing frame of two runs can be diffed
/// record by record. Kit 15 tools (vita/notes/kit15-tools.md, the P2 rig's DEVICE LEG): in the eboots too -- the device writes the same
/// lines (SHEPHERD_STATE_HASH=ux0:data/... in an env file), the Mac's VLX run of the same env + pad writes its own, and
/// vita/tests/lockstep/devleg.py compares them frame by frame. Unset: one static bool test a frame, nothing else (kit 14.4). In the eboots the
/// lines go out buffered (flushed every 30 lines and at the run's end, End()): the device's card takes one write a second, not one a frame;
/// the Mac flushes every line as kit #7 (SHEPHERD_STATE_HASH_FLUSH=&lt;n&gt; sets either).</summary>
[ProfileOnly]
public static class StateHash
{
    public static readonly string File = Environment.GetEnvironmentVariable("SHEPHERD_STATE_HASH") is { Length: > 0 } f ? f : null;
    public static readonly bool On = File != null;
    static readonly HashSet<int> DumpAt = Parse(Environment.GetEnvironmentVariable("SHEPHERD_STATE_DUMP"));
    static StreamWriter _w;
    static int _lines;
    static HashSet<int> Parse(string s) { var h = new HashSet<int>(); foreach (var p in (s ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) if (int.TryParse(p.Trim(), out var v)) h.Add(v); return h; }

#if SHEPHERD_EBOOT
    static readonly bool RngState = true;
    static long RngCallsNow => 0; static int RngSeedNow => Impl.UnityRandom.On ? Impl.UnityRandom.Seed : 0;
#else
    static readonly bool RngState = Environment.GetEnvironmentVariable("SHEPHERD_STATE_HASH_RNG") == "state";
    static long RngCallsNow => Impl.AppIcalls.RngCalls; static int RngSeedNow => Impl.AppIcalls.RngSeed;
#endif
    /// <summary>Kit 15 tools: SHEPHERD_STATE_HASH_EVERY=&lt;n&gt; -- a line every n-th frame only (default 1 = every frame, kit #7): the device leg
    /// hashes ~190,000 live records a frame in the intro (VLX t1dev1), so its step takes every 10th frame and a re-run of the window around a
    /// divergence takes every frame (SHEPHERD_STATE_HASH_FROM=&lt;frame&gt;: no line before it; a dump frame always writes its line).</summary>
    static readonly int Every = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_STATE_HASH_EVERY"), out var e) && e > 1 ? e : 1;
    static readonly int From = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_STATE_HASH_FROM"), out var fr) && fr > 0 ? fr : 0;
    /// <summary>Kit 15 tools (review): SHEPHERD_STATE_HASH_FLUSH=&lt;n&gt; -- the file is written every n lines (and at a dump frame and the run's
    /// end, End()). Default: the Mac every line (kit #7: rig.py follows two boots WHILE they run, through a FIFO, and stops both at the first
    /// differing frame -- buffered lines would reach it up to 29 frames late, and a Mac run that dies would lose them); the eboots every 30 lines
    /// (the device's card: one write a second, not one a frame; a run the host ends itself, a FAIL END, keeps only what was written). 1 = every
    /// line on either.</summary>
#if SHEPHERD_EBOOT
    static readonly int FlushEvery = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_STATE_HASH_FLUSH"), out var fe) && fe >= 1 ? fe : 30;
#else
    static readonly int FlushEvery = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_STATE_HASH_FLUSH"), out var fe) && fe >= 1 ? fe : 1;
#endif
    public static void After(int frame) { if (On && ((frame >= From && frame % Every == 0) || DumpAt.Contains(frame))) Write(frame); }
    /// <summary>Kit 15 tools: the run's end (Boot.Run after its frame loop): the last buffered lines written.</summary>
    public static void End() { if (On) _w?.Flush(); }

    const ulong K = 0x9E3779B97F4A7C15UL;
#if SHEPHERD_EBOOT
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]   // (kit 15 tools: one copy, not ~30 inlined: the eboot's text room)
#endif
    static ulong Mix(ulong h, ulong v) { h ^= v + K + (h << 6) + (h >> 2); h *= 0xBF58476D1CE4E5B9UL; return h ^ (h >> 31); }
    static ulong F(float x) => (ulong)BitConverter.SingleToUInt32Bits(x);
    static ulong D(double x) => (ulong)BitConverter.DoubleToInt64Bits(x);

#if SHEPHERD_EBOOT
    /// <summary>Kit 15 tools: an eboot's dump line -- kind, instance id, name, the record's hash (rig.py / devleg.py --dump compare records by
    /// their last column, the hash; the Mac's dump keeps every field). One small method instead of three wide interpolations (the eboot's text
    /// room before its data segment, kit15-tools.md).</summary>
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static string DumpLine(char kind, NObj n, ulong h) => string.Concat(kind.ToString(), "\t", n.InstanceId.ToString(), "\t", n.Name ?? "", "\t", h.ToString("x16"));
#endif
    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void Write(int frame)
    {
        bool dump = DumpAt.Contains(frame);
        var lines = dump ? new List<(int, string)>() : null;
        ulong tr = 0, go = 0, bh = 0;
        foreach (var n in Objects.ById.Values)
        {
            if (n.Destroyed) continue;
            ulong id = (ulong)(uint)n.InstanceId;
            switch (n)
            {
                case NTransform t:
                {
                    ulong h = Mix(id, (ulong)(uint)(t.Parent?.InstanceId ?? 0));
                    var lp = t.LocalPosition; var lr = t.LocalRotation; var ls = t.LocalScale;
                    h = Mix(h, F(lp.x)); h = Mix(h, F(lp.y)); h = Mix(h, F(lp.z));
                    h = Mix(h, F(lr.x)); h = Mix(h, F(lr.y)); h = Mix(h, F(lr.z)); h = Mix(h, F(lr.w));
                    h = Mix(h, F(ls.x)); h = Mix(h, F(ls.y)); h = Mix(h, F(ls.z));
                    if (t.IsRect)
                    {
                        h = Mix(h, 1); h = Mix(h, F(t.AnchorMin.x)); h = Mix(h, F(t.AnchorMin.y)); h = Mix(h, F(t.AnchorMax.x)); h = Mix(h, F(t.AnchorMax.y));
                        h = Mix(h, F(t.AnchoredPosition.x)); h = Mix(h, F(t.AnchoredPosition.y)); h = Mix(h, F(t.SizeDelta.x)); h = Mix(h, F(t.SizeDelta.y));
                        h = Mix(h, F(t.Pivot.x)); h = Mix(h, F(t.Pivot.y));
                    }
                    foreach (var c in t.Children) h = Mix(h, (ulong)(uint)c.InstanceId);   // (the children's order = the sibling indices)
                    tr += h;
                    #if SHEPHERD_EBOOT
                    if (dump) lines.Add((n.InstanceId, DumpLine('T', n, h)));   // (kit 15 tools: the eboots dump each record's hash + name only -- the code room, kit15-tools.md)
                    #else
                    if (dump) lines.Add((n.InstanceId, $"T\t{n.InstanceId}\t{n.Name}\tp={t.Parent?.InstanceId ?? 0}\tlp={F(lp.x):x8},{F(lp.y):x8},{F(lp.z):x8}\tlr={F(lr.x):x8},{F(lr.y):x8},{F(lr.z):x8},{F(lr.w):x8}\tls={F(ls.x):x8},{F(ls.y):x8},{F(ls.z):x8}\trect={(t.IsRect ? $"{F(t.AnchoredPosition.x):x8},{F(t.AnchoredPosition.y):x8},{F(t.SizeDelta.x):x8},{F(t.SizeDelta.y):x8}" : "-")}\tkids={t.Children.Count}\t{h:x16}"));
                    #endif
                    break;
                }
                case NGameObject g:
                {
                    ulong h = Mix(Mix(Mix(Mix(id, 2), g.ActiveSelf ? 1UL : 0UL), (ulong)(uint)g.Layer), (ulong)(uint)g.Scene);
                    go += h;
                    #if SHEPHERD_EBOOT
                    if (dump) lines.Add((n.InstanceId, DumpLine('G', n, h)));
                    #else
                    if (dump) lines.Add((n.InstanceId, $"G\t{n.InstanceId}\t{n.Name}\tactive={g.ActiveSelf}\tlayer={g.Layer}\tscene={g.Scene}\t{h:x16}"));
                    #endif
                    break;
                }
                case NBehaviour b:
                {
                    ulong h = Mix(Mix(id, 3), b.Enabled ? 1UL : 0UL);
                    if (b is NMono m) h = Mix(h, (m.Awoken ? 1UL : 0) | (m.Started ? 2UL : 0) | (m.IsEnabledCalled ? 4UL : 0));
                    bh += h;
                    #if SHEPHERD_EBOOT
                    if (dump) lines.Add((n.InstanceId, DumpLine('B', n, h)));
                    #else
                    if (dump) lines.Add((n.InstanceId, $"B\t{n.InstanceId}\t{n.Managed?.GetType().FullName}\t{n.Name}\ten={b.Enabled}\t{(b is NMono mm ? $"aw={mm.Awoken} st={mm.Started} oe={mm.IsEnabledCalled}" : "-")}\t{h:x16}"));
                    #endif
                    break;
                }
            }
        }
        // the game's random numbers: the Mac build counts the calls (kit #7: the fixtures' records); the eboots count none, so they hash the
        // generator's state instead (kit 15 tools; the Mac does too with SHEPHERD_STATE_HASH_RNG=state -- the device leg's form, comparable to VLX)
        ulong rngCol = RngState ? Impl.UnityRandom.StateMix() : (ulong)RngCallsNow;
        ulong rng = RngState ? Mix(4, rngCol) : Mix(Mix(4, rngCol), (ulong)(uint)RngSeedNow);
        ulong time = Mix(Mix(Mix(Mix(Mix(Mix(Mix(5, (ulong)(uint)Runtime.Time.FrameCount), D(Runtime.Time.Now)), D(Runtime.Time.UnscaledNow)), D(Runtime.Time.FixedNow)),
            F(Runtime.Time.DeltaTime)), F(Runtime.Time.TimeScale)), D(Runtime.Time.Realtime));
        int live = Objects.LiveCount, active = Runtime.Lifecycle.Active.Count;
        ulong total = Mix(Mix(Mix(Mix(Mix(Mix(Mix((ulong)(uint)live, (ulong)(uint)active), tr), go), bh), rng), time), 6);
        _w ??= new StreamWriter(File, false) { AutoFlush = false };   // (kit 15 tools: flushed every FlushEvery lines -- the Mac 1 = kit #7's AutoFlush, the eboots 30 -- and by End)
#if SHEPHERD_EBOOT
        _w.WriteLine(string.Join("\t", frame.ToString(), live.ToString(), active.ToString(), tr.ToString("x16"), go.ToString("x16"), bh.ToString("x16"),
                                 rngCol.ToString("x16"), time.ToString("x16"), total.ToString("x16")));   // (the eboots: the state form only, no interpolation)
#else
        _w.WriteLine(RngState ? $"{frame}\t{live}\t{active}\t{tr:x16}\t{go:x16}\t{bh:x16}\t{rngCol:x16}\t{time:x16}\t{total:x16}"
                              : $"{frame}\t{live}\t{active}\t{tr:x16}\t{go:x16}\t{bh:x16}\t{rngCol}\t{time:x16}\t{total:x16}");
#endif
        if (++_lines % FlushEvery == 0 || dump) _w.Flush();
        if (dump)
        {
            lines.Sort((a, b) => a.Item1.CompareTo(b.Item1));
            using var d = new StreamWriter($"{File}.f{frame}.tsv", false);
#if SHEPHERD_EBOOT
            d.WriteLine(string.Join(" ", "# frame", frame.ToString(), "live", live.ToString(), "active", active.ToString(), "rng state", rngCol.ToString("x16")));
#else
            d.WriteLine($"# frame {frame}: live {live} active {active} rng {(RngState ? "state" : "calls")} {rngCol} seed {RngSeedNow} time {Runtime.Time.FrameCount} {D(Runtime.Time.Now):x16} {D(Runtime.Time.FixedNow):x16} {F(Runtime.Time.DeltaTime):x8} {F(Runtime.Time.TimeScale):x8}");
#endif
            foreach (var (_, l) in lines) d.WriteLine(l);
        }
    }
}
