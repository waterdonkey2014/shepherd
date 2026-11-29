#if !SHEPHERD_EBOOT
using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Text;

namespace Shepherd.Engine.Diag;

/// <summary>Kit 14.2 gate track (Mac test hooks, like <see cref="TestWarp"/>: compiled into Mac / tools builds only, refused where TestWarp is
/// refused). A generic state probe: no game type is named in the engine; the spec file names what to read.
/// <para>SHEPHERD_TEST_PROBE=&lt;from&gt;:&lt;every&gt;[:&lt;to&gt;] + SHEPHERD_TEST_PROBE_SPEC=&lt;file&gt;: at frame from, from + every, ... (to at most), one log line per
/// object per spec line, "[probe] f&lt;frame&gt; &lt;label&gt;[i] &lt;path&gt;=&lt;value&gt; ...", read before the frame's game code (the state the previous frame
/// left). Spec lines: "&lt;label&gt; &lt;source&gt; &lt;path&gt; [&lt;path&gt; ...]" ('#' starts a comment). &lt;source&gt; = "Type::Member" (a static field or
/// property: one object, or every element of a collection) or "Type::*" (every active object of that component type, FindObjectsOfType).
/// &lt;path&gt; = members joined by '.', where a segment "[Type]" is GetComponent(Type) and "@path" the object's hierarchy path; e.g.
/// "gameObject.activeInHierarchy", "transform.position", "[UnityEngine.Collider2D].enabled". A value that cannot be read prints '?'.
/// A line "@frames &lt;f1&gt;,&lt;f2&gt;,..." adds single frames to the schedule.</para>
/// <para>Reads through fields and property getters, and a getter is game code: it can change the game (a singleton property that creates its
/// object when null, a property that caches or counts). Refused by name, '?copy': the members Unity documents as copy-on-read --
/// Renderer.material / materials (instantiate the renderer's materials and assign the copies) and MeshFilter.mesh (instantiates the mesh);
/// read sharedMaterial / sharedMaterials / sharedMesh instead. Anything else is not checked here: a spec is read-only only once a run with
/// the probe and the same run without it give the same physics hash and draw-stream hash (SHEPHERD_PHYS_HASH, SHEPHERD_STREAM_HASH) at the
/// same schedule.</para>
/// Unset: no call (TestWarp.Before is not called at all when no hook is set).</summary>
[ProfileOnly]   // reads no property-bag key; log text only
public static class TestProbe
{
    const BindingFlags All = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    static readonly (int from, int every, int to) Sched = ParseSched(Environment.GetEnvironmentVariable("SHEPHERD_TEST_PROBE"));
    static readonly string SpecFile = Environment.GetEnvironmentVariable("SHEPHERD_TEST_PROBE_SPEC");
    public static readonly bool Asked = Sched.every > 0 && !string.IsNullOrEmpty(SpecFile);
    static List<(string label, string type, string member, string[] paths)> _spec;
    static readonly HashSet<int> _extra = new();

    static (int, int, int) ParseSched(string v)
    {
        var p = (v ?? "").Split(':');
        if (p.Length < 2 || !int.TryParse(p[0], out var f) || !int.TryParse(p[1], out var e) || e <= 0) return (-1, 0, 0);
        return (f, e, p.Length > 2 && int.TryParse(p[2], out var t) ? t : int.MaxValue);
    }

    static void Load()
    {
        _spec = new();
        foreach (var raw in File.ReadAllLines(SpecFile))
        {
            var l = raw.Split('#')[0].Trim();
            if (l.Length == 0) continue;
            var w = l.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
            if (w[0] == "@frames") { foreach (var s in w.Skip(1).SelectMany(x => x.Split(','))) if (int.TryParse(s, out var f)) _extra.Add(f); continue; }
            if (w.Length < 3 || w[1].IndexOf("::", StringComparison.Ordinal) < 1) { Log.Info($"[probe] spec line ignored: '{l}'"); continue; }
            int c = w[1].IndexOf("::", StringComparison.Ordinal);
            _spec.Add((w[0], w[1][..c], w[1][(c + 2)..], w.Skip(2).ToArray()));
        }
        Log.Info($"[probe] {SpecFile}: {_spec.Count} probe(s), frames {Sched.from}.. every {Sched.every}" + (Sched.to < int.MaxValue ? $" to {Sched.to}" : "") + (_extra.Count > 0 ? $" + {_extra.Count} single frame(s)" : ""));
    }

    public static void Before(int frame)
    {
        if (_spec == null) Load();
        bool due = (frame >= Sched.from && frame <= Sched.to && (frame - Sched.from) % Sched.every == 0) || _extra.Contains(frame);
        if (!due) return;
        foreach (var (label, type, member, paths) in _spec)
        {
            var t = FindType(type);
            if (t == null) { Log.Info($"[probe] f{frame} {label}: type '{type}' not found"); continue; }
            IEnumerable items;
            if (member == "*") items = UnityEngine.Object.FindObjectsOfType(t);
            else
            {
                object v = null;
                try { v = t.GetField(member, All) is { } fi ? fi.GetValue(null) : t.GetProperty(member, All)?.GetValue(null); }
                catch (Exception e) { Log.Info($"[probe] f{frame} {label}: {type}::{member} threw {(e as TargetInvocationException)?.InnerException?.GetType().Name ?? e.GetType().Name}"); continue; }
                items = v is IEnumerable en && v is not string ? en : new[] { v };
            }
            int i = 0;
            foreach (var o in items)
            {
                var sb = new StringBuilder($"[probe] f{frame} {label}[{i++}]");
                foreach (var p in paths) sb.Append(' ').Append(p).Append('=').Append(Fmt(Eval(o, p)));
                Log.Info(sb.ToString());
            }
            if (i == 0) Log.Info($"[probe] f{frame} {label}: none");
        }
    }

    static readonly Dictionary<string, Type> _types = new();
    static Type FindType(string name)
    {
        if (_types.TryGetValue(name, out var t)) return t;
        t = AppDomain.CurrentDomain.GetAssemblies().Select(a => { try { return a.GetType(name); } catch { return null; } }).FirstOrDefault(x => x != null);
        _types[name] = t; return t;
    }

    static object Eval(object o, string path)
    {
        try
        {
            foreach (var seg in path.Split('.'))
            {
                if (o == null || (o is UnityEngine.Object uo && uo == null)) return null;
                if (seg == "@path") { o = o is UnityEngine.Component c ? PathOf(c.transform) : o is UnityEngine.GameObject g ? PathOf(g.transform) : "?"; continue; }
                if (seg.Length > 2 && seg[0] == '[' && seg[^1] == ']')
                {
                    var ct = FindType(seg[1..^1]); if (ct == null) return "?type";
                    o = o is UnityEngine.Component c ? c.GetComponent(ct) : o is UnityEngine.GameObject g ? g.GetComponent(ct) : null;
                    continue;
                }
                if (CopyOnRead(o, seg)) return "?copy";
                var ot = o.GetType();
                var fi = ot.GetField(seg, All);
                if (fi != null) { o = fi.GetValue(o); continue; }
                var pi = ot.GetProperty(seg, All);
                if (pi == null) return "?";
                o = pi.GetValue(o);
            }
            return o;
        }
        catch { return "?"; }
    }

    /// <summary>Unity's copy-on-read members (reading them instantiates and assigns a copy): never read by the probe.</summary>
    static bool CopyOnRead(object o, string seg) =>
        (o is UnityEngine.Renderer && (seg == "material" || seg == "materials")) || (o is UnityEngine.MeshFilter && seg == "mesh");

    static string Fmt(object v) => v switch
    {
        null => "null",
        UnityEngine.Object u when u == null => "null(destroyed)",
        UnityEngine.Vector3 p => string.Create(CultureInfo.InvariantCulture, $"({p.x:F3},{p.y:F3},{p.z:F3})"),
        UnityEngine.Vector2 p => string.Create(CultureInfo.InvariantCulture, $"({p.x:F3},{p.y:F3})"),
        UnityEngine.Bounds b => string.Create(CultureInfo.InvariantCulture, $"[c({b.center.x:F2},{b.center.y:F2}) e({b.extents.x:F2},{b.extents.y:F2})]"),
        float f => f.ToString("R", CultureInfo.InvariantCulture),
        double d => d.ToString("R", CultureInfo.InvariantCulture),
        UnityEngine.Object u => $"'{u.name}'",
        string s => $"'{s}'",
        ICollection c => $"n{c.Count}",
        _ => Convert.ToString(v, CultureInfo.InvariantCulture),
    };

    static string PathOf(UnityEngine.Transform t) => t.parent == null ? t.name : PathOf(t.parent) + "/" + t.name;
}

/// <summary>Kit 14.2 gate track (Mac test hook): replay a device's recorded frame times on the frame clock, so a Mac run sees the device's
/// deltaTime sequence (clamped to maximumDeltaTime by Time.BeginFrame exactly as the play clock clamps it) and its realtimeSinceStartup steps.
/// SHEPHERD_TEST_DTREPLAY=&lt;tsv&gt;:&lt;macFrom&gt;:&lt;devFrom&gt;[:&lt;addMs&gt;[:&lt;loopFrom&gt;-&lt;loopTo&gt;]]: the tsv = a run's simstats-frames.tsv (columns frame,
/// ms, ...). A row's ms is NOT the whole frame: it is SimStats.Before -> SimStats.After, which leaves out what the boot loop runs after
/// SimStats.After (the diagnostics after the frame, the present, the overlay, the log flush, the next frame's start) -- a few ms a frame that the
/// play clock's deltaTime does hold (sum the profiler's scene rows against the tsv rows of that scene to size it). Mac frame macFrom + k takes the
/// recorded ms of frame devFrom + k, + addMs (that missing part, a constant; 0 = none), as its raw frame time -- the play clock's deltaTime of a
/// frame is the previous frame's duration, so Mac frame macFrom + k lines up with device frame devFrom + 1 + k (devFrom is the frame BEFORE
/// the one that lines up with macFrom). With loopFrom-loopTo, a recorded frame past loopTo wraps to loopFrom (one scene's
/// frame times for as long as the Mac route stays in it). Frames before macFrom and after the table's end keep the frame clock (1/60 s, or
/// SHEPHERD_CAPTURE_DT). Frame clock only (refused on the wall clock: it has its own times). Unset: no call.</summary>
[ProfileOnly]
public static class TestDtReplay
{
    static readonly string Arg = Environment.GetEnvironmentVariable("SHEPHERD_TEST_DTREPLAY");
    public static readonly bool Asked = !string.IsNullOrEmpty(Arg);
    static float[] _ms; static int _macFrom, _devFrom, _loopFrom = -1, _loopTo = -1; static float _add; static bool _loaded, _bad;
    static float _restore; static long _n, _clamped; static double _raw, _game;

    static void Load()
    {
        _loaded = true;
        var p = Arg.Split(':');
        if (p.Length < 3 || !int.TryParse(p[1], out _macFrom) || !int.TryParse(p[2], out _devFrom)) { _bad = true; Log.Info($"[dtreplay] SHEPHERD_TEST_DTREPLAY='{Arg}': want <tsv>:<macFrom>:<devFrom>[:<addMs>[:<loopFrom>-<loopTo>]] -- ignored"); return; }
        if (p.Length > 3) float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out _add);
        if (p.Length > 4 && p[4].Split('-') is { Length: 2 } lp && int.TryParse(lp[0], out var lf) && int.TryParse(lp[1], out var lt) && lt >= lf) { _loopFrom = lf; _loopTo = lt; }
        if (Runtime.Time.Wall) { _bad = true; Log.Info("[dtreplay] refused on the wall clock (the play clock keeps its own times)"); return; }
        var rows = new Dictionary<int, float>(); int max = 0;
        foreach (var l in File.ReadLines(p[0]).Skip(1))
        {
            var c = l.Split('\t');
            if (c.Length > 1 && int.TryParse(c[0], out var f) && float.TryParse(c[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var ms)) { rows[f] = ms; if (f > max) max = f; }
        }
        _ms = new float[max + 1]; foreach (var kv in rows) _ms[kv.Key] = kv.Value;
        _restore = Runtime.Time.CaptureDeltaTime;
        Log.Info($"[dtreplay] {p[0]}: {rows.Count} recorded frames (last f{max}); Mac frame {_macFrom} + k takes the recorded duration of frame {_devFrom} + k" +
                 (_add != 0 ? $" + {_add:F2} ms" : "") + (_loopTo >= 0 ? $", frames past f{_loopTo} wrapping to f{_loopFrom}" : "") + $" as its raw frame time (deltaTime = min(raw, maximumDeltaTime) x timeScale, as the play clock); frame clock before f{_macFrom}");
    }

    public static void Before(int frame)
    {
        if (!_loaded) Load();
        if (_bad) return;
        if (frame < _macFrom) return;
        int d = _devFrom + (frame - _macFrom);
        if (_loopTo >= 0 && d > _loopTo) d = _loopFrom + (d - _loopFrom) % (_loopTo - _loopFrom + 1);
        if (d >= _ms.Length || _ms[d] <= 0)
        {
            if (Runtime.Time.CaptureDeltaTime != _restore)
            {
                Runtime.Time.CaptureDeltaTime = _restore;
                Log.Info($"[dtreplay] f{frame}: the table ends (device f{d}): back to the frame clock; replayed {_n} frames, raw {_raw:F2} s, game (clamped, before timeScale) {_game:F2} s, {_clamped} clamped");
            }
            return;
        }
        float raw = (_ms[d] + _add) / 1000f;
        Runtime.Time.CaptureDeltaTime = raw;
        _n++; _raw += raw; _game += Math.Min(raw, Runtime.Time.MaximumDeltaTime); if (raw > Runtime.Time.MaximumDeltaTime) _clamped++;
        if (frame == _macFrom || frame % 500 == 0) Log.Info($"[dtreplay] f{frame} = device f{d}: raw {raw * 1000:F1} ms; so far {_n} frames, raw {_raw:F2} s, game (clamped) {_game:F2} s, {_clamped} clamped");
    }
}
#endif
