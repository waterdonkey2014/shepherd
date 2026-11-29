using System.Reflection;
namespace Shepherd.Engine.Diag;

#if !SHEPHERD_EBOOT
/// <summary>Kit 14.3 spine (vita/notes/kit14-3-spine.md; Mac test runs only, off unless set): <c>SHEPHERD_K143_SPINE_LOG=&lt;file&gt;</c> -- the
/// poses and the Spine event log of every skeleton the Update loop updates (a Spine skeleton renderer, or a behaviour holding one in a field:
/// the game's LOD updaters), so two arms can be compared line for line.
/// <para>Per frame (at its end): <c>f&lt;frame&gt; &lt;skeletons&gt; &lt;hash&gt;</c> -- a 64-bit FNV-1a over, per skeleton in first-seen order: its sequence
/// number; the skeleton's position, scale, colour, time and skin name; every bone's world transform (a, b, c, d, worldX, worldY: the float
/// bits); every slot in draw order (its index, attachment name, colour, deform values); and every track of its animation state (animation
/// name, track time, mix time, last times, alpha). Every 50th frame each skeleton's own hash too (<c>p&lt;frame&gt; seq:hash ...</c>).</para>
/// <para>Events (the animation state's Start / Interrupt / End / Dispose / Complete / Event, as the game's listeners receive them, on the main
/// thread): <c>e&lt;frame&gt; &lt;seq&gt; &lt;kind&gt; &lt;track&gt; &lt;animation&gt; [&lt;event&gt; &lt;int&gt; &lt;float&gt; &lt;string&gt; &lt;time&gt;]</c> in delivery order. The listener only
/// records (added after the game's own; the state delivers to every listener in turn).</para></summary>
public static class K143SpineLog
{
    public static readonly bool On = Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_LOG") is { Length: > 0 };
    static StreamWriter _w;
    sealed class Sk { public int Seq; public object R; public object State; public ulong PrevPose, PrevTime; public bool HasPrev; }
    /// <summary>Kit 15 engine (row "Skip recalculating poses that can't have changed", NOT built: its opportunity measured): with
    /// SHEPHERD_K15_POSECENSUS=1 each frame also hashes every logged skeleton's POSE alone (the same fields as the pose line minus the skeleton's
    /// time and the tracks: position, scale, colour, skin, every bone's world transform, every slot's attachment / colour / deform in draw order)
    /// and counts the skeletons whose pose is bit-identical to their previous frame's -- an upper bound of what a static-pose skip could leave
    /// out (the skip must prove it BEFORE computing). One [k15-pose] line per scene and in the end summary.</summary>
    static readonly bool PoseCensus = On && Environment.GetEnvironmentVariable("SHEPHERD_K15_POSECENSUS") == "1";
    sealed class PoseRow { public string Scene; public int From, To; public long Frames, Skel, Same, Upd, UpdSame; }
    static readonly List<PoseRow> _poseRows = new(); static PoseRow _poseCur;
    static readonly List<Sk> _list = new();
    static readonly HashSet<object> _seen = new(ReferenceEqualityComparer.Instance);
    static readonly Dictionary<Type, FieldInfo[]> _holders = new();
    static readonly Dictionary<(Type, string), FieldInfo> _f = new();
    static Type _rT; static int _seq; static long _events, _frames;
    static int _frame;

    static FieldInfo F(Type t, string n)
    {
        if (_f.TryGetValue((t, n), out var f)) return f;
        for (var x = t; x != null && f == null; x = x.BaseType) f = x.GetField(n, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly);
        return _f[(t, n)] = f;
    }
    static object G(object o, string n) => o == null ? null : F(o.GetType(), n)?.GetValue(o);
    static bool IsR(Type t) { for (var x = t; x != null; x = x.BaseType) if (x.FullName == "Spine.Unity.SkeletonRenderer") { _rT ??= x; return true; } return false; }

    /// <summary>Lifecycle's Update loop (Mac only), before each callback: registers the skeleton the behaviour updates.</summary>
    public static void See(object b)
    {
        if (!On || b == null) return;
        try
        {
            var t = b.GetType();
            if (IsR(t)) { Add(b); return; }
            if (!_holders.TryGetValue(t, out var fs))
            {
                var l = new List<FieldInfo>();
                for (var x = t; x != null && x != typeof(object); x = x.BaseType)
                    foreach (var fi in x.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly)) if (IsR(fi.FieldType)) l.Add(fi);
                _holders[t] = fs = l.ToArray();
            }
            foreach (var fi in fs) if (fi.GetValue(b) is { } r) Add(r);
        }
        catch (Exception e) { Log.Warn("[k143-log] " + e.GetType().Name + ": " + e.Message); }
    }
    static void Add(object r)
    {
        if (!_seen.Add(r)) return;
        var s = new Sk { Seq = ++_seq, R = r }; _list.Add(s); Attach(s);
    }
    static void Attach(Sk s)
    {
        var st = G(s.R, "state"); if (st == null || ReferenceEquals(st, s.State)) return;
        s.State = st;
        foreach (var ev in st.GetType().GetEvents(BindingFlags.Instance | BindingFlags.Public))
        {
            var ps = ev.EventHandlerType!.GetMethod("Invoke")!.GetParameters();
            var h = new H { S = s, Kind = ev.Name };
            var m = typeof(H).GetMethod(ps.Length == 1 ? nameof(H.Entry) : nameof(H.Event));
            if (ps.Length is 1 or 2) ev.AddEventHandler(st, Delegate.CreateDelegate(ev.EventHandlerType, h, m!));
        }
    }
    sealed class H
    {
        public Sk S; public string Kind;
        public void Entry(object entry) => Write(Line(entry, null));
        public void Event(object entry, object e) => Write(Line(entry, e));
        string Line(object entry, object e)
        {
            var anim = G(entry, "animation"); var name = G(anim, "name") as string;
            string x = $"e{_frame}\t{S.Seq}\t{Kind}\t{G(entry, "trackIndex")}\t{name}";
            if (e != null) { var d = G(e, "data"); x += $"\t{G(d, "name")}\t{G(e, "intValue")}\t{Bits(G(e, "floatValue"))}\t{G(e, "stringValue")}\t{Bits(G(e, "time"))}"; }
            return x;
        }
    }
    static string Bits(object f) => f is float v ? BitConverter.SingleToInt32Bits(v).ToString("x8") : "-";
    static void Write(string line) { _w ??= new StreamWriter(Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_LOG")!) { AutoFlush = false }; _w.WriteLine(line); _events++; }

    /// <summary>Lifecycle's frame end (Mac only): the frame's pose line.</summary>
    public static void EndFrame(int frame)
    {
        if (!On) return;
        try
        {
            _frames++;
            ulong all = 1469598103934665603UL; int n = 0;
            if (PoseCensus)
            {
                string sc = Runtime.Scenes.All.TryGetValue(Runtime.Scenes.ActiveHandle, out var scn) ? scn.Name : "?";
                if (_poseCur == null || _poseCur.Scene != sc) { if (_poseCur != null) Log.Info(PoseLine(_poseCur)); _poseCur = new PoseRow { Scene = sc, From = frame }; _poseRows.Add(_poseCur); }
                _poseCur.Frames++; _poseCur.To = frame;
            }
            var detail = frame % 50 == 0 ? new System.Text.StringBuilder() : null;
            for (int i = 0; i < _list.Count; i++)
            {
                var s = _list[i];
                if (s.R is UnityEngine.Object u && Native.Objects.Get(u) is { Destroyed: true } or null) { _list.RemoveAt(i--); continue; }
                Attach(s);
                ulong h = Hash(s); n++;
                all = Mix(all, h);
                if (PoseCensus)
                {
                    ulong ph = PoseHash(s), th = TimeHash(s);
                    _poseCur.Skel++; if (s.HasPrev && ph == s.PrevPose) _poseCur.Same++;
                    if (s.HasPrev && th != s.PrevTime) { _poseCur.Upd++; if (ph == s.PrevPose) _poseCur.UpdSame++; }   // (an update ran: its time moved)
                    s.PrevPose = ph; s.PrevTime = th; s.HasPrev = true;
                }
                detail?.Append(' ').Append(s.Seq).Append(':').Append(h.ToString("x16"));
            }
            _w ??= new StreamWriter(Environment.GetEnvironmentVariable("SHEPHERD_K143_SPINE_LOG")!) { AutoFlush = false };
            _w.WriteLine($"f{frame}\t{n}\t{all:x16}");
            if (detail != null) _w.WriteLine($"p{frame}{detail}");
            _frame = frame + 1;   // (events delivered from here on belong to the next frame)
            if (frame % 500 == 0) _w.Flush();
        }
        catch (Exception e) { Log.Warn("[k143-log] " + e.GetType().Name + ": " + e.Message); }
    }
    public static string Summary()
    {
        if (!On) return null; _w?.Flush();
        if (PoseCensus) { long sk = 0, same = 0, u = 0, us = 0; foreach (var r in _poseRows) { Log.Info(PoseLine(r)); sk += r.Skel; same += r.Same; u += r.Upd; us += r.UpdSame; } Log.Info($"[k15-pose] all: {sk} skeleton-frames, {same} with the pose of their previous frame ({(sk > 0 ? 100.0 * same / sk : 0):F1} %); updated (time moved) {u}, of them the same pose {us} ({(u > 0 ? 100.0 * us / u : 0):F1} %)"); }
        return $"[k143-log] {_seq} skeletons seen, {_frames} frame lines, {_events} lines in all";
    }
    static string PoseLine(PoseRow r) => $"[k15-pose] scene '{r.Scene}' f{r.From}-f{r.To}: {r.Frames} frames, {r.Skel} skeleton-frames ({(r.Frames > 0 ? (double)r.Skel / r.Frames : 0):F1} a frame), {r.Same} with the pose of their previous frame ({(r.Skel > 0 ? 100.0 * r.Same / r.Skel : 0):F1} %); updated (time moved) {r.Upd} ({(r.Frames > 0 ? (double)r.Upd / r.Frames : 0):F1} a frame), of them the same pose {r.UpdSame} ({(r.Upd > 0 ? 100.0 * r.UpdSame / r.Upd : 0):F1} %)";
    static ulong TimeHash(Sk s)
    {
        ulong h = Mf(1469598103934665603UL, G(G(s.R, "skeleton"), "time"));
        return List(h, G(G(s.R, "state"), "tracks"), te => te == null ? 0x5UL : Mf(Mf(0, G(te, "trackTime")), G(te, "mixTime")));
    }
    static ulong PoseHash(Sk s)
    {
        ulong h = 1469598103934665603UL;
        var sk = G(s.R, "skeleton"); if (sk == null) return Mix(h, 0xabcUL);
        foreach (var n in new[] { "x", "y", "scaleX", "scaleY", "r", "g", "b", "a" }) h = Mf(h, G(sk, n));
        h = Ms(h, G(G(sk, "skin"), "name"));
        h = List(h, G(sk, "bones"), bone => { ulong x = 0; foreach (var n in new[] { "a", "b", "c", "d", "worldX", "worldY" }) x = Mf(x, G(bone, n)); return x; });
        h = List(h, G(sk, "drawOrder"), slot =>
        {
            ulong x = Mf(0, G(G(slot, "data"), "index"));
            var att = G(slot, "attachment"); x = Ms(x, att == null ? null : G(att, "name") ?? G(att, "<Name>k__BackingField"));
            foreach (var n in new[] { "r", "g", "b", "a" }) x = Mf(x, G(slot, n));
            if (G(slot, "deform") is { } df && G(df, "Items") is float[] it && G(df, "Count") is int c) { x = Mix(x, (ulong)c); for (int i = 0; i < c && i < it.Length; i++) x = Mf(x, it[i]); }
            return x;
        });
        return h;
    }

    static ulong Mix(ulong h, ulong v) { for (int i = 0; i < 8; i++) { h ^= (byte)(v >> (8 * i)); h *= 1099511628211UL; } return h; }
    static ulong Mf(ulong h, object f) => Mix(h, f is float v ? (ulong)(uint)BitConverter.SingleToInt32Bits(v) : f is int k ? (ulong)(uint)k : f is bool b ? (b ? 1UL : 0UL) : 0xfeedUL);
    static ulong Ms(ulong h, object s) { if (s is not string str) return Mix(h, 0xdeadUL); foreach (var c in str) h = Mix(h, c); return Mix(h, (ulong)str.Length); }
    static ulong Hash(Sk s)
    {
        ulong h = Mix(1469598103934665603UL, (ulong)s.Seq);
        var sk = G(s.R, "skeleton"); if (sk == null) return Mix(h, 0xabcUL);
        foreach (var n in new[] { "x", "y", "scaleX", "scaleY", "r", "g", "b", "a", "time" }) h = Mf(h, G(sk, n));
        h = Ms(h, G(G(sk, "skin"), "name"));
        h = List(h, G(sk, "bones"), bone => { ulong x = 0; foreach (var n in new[] { "a", "b", "c", "d", "worldX", "worldY" }) x = Mf(x, G(bone, n)); return x; });
        h = List(h, G(sk, "drawOrder"), slot =>
        {
            ulong x = Mf(0, G(G(slot, "data"), "index"));
            var att = G(slot, "attachment"); x = Ms(x, att == null ? null : G(att, "name") ?? G(att, "<Name>k__BackingField"));
            foreach (var n in new[] { "r", "g", "b", "a" }) x = Mf(x, G(slot, n));
            if (G(slot, "deform") is { } df && G(df, "Items") is float[] it && G(df, "Count") is int c) { x = Mix(x, (ulong)c); for (int i = 0; i < c && i < it.Length; i++) x = Mf(x, it[i]); }
            return x;
        });
        h = List(h, G(G(s.R, "state"), "tracks"), te =>
        {
            if (te == null) return 0x5UL;
            ulong x = Ms(0, G(G(te, "animation"), "name"));
            foreach (var n in new[] { "trackTime", "mixTime", "animationLast", "nextAnimationLast", "alpha", "trackEnd", "delay" }) x = Mf(x, G(te, n));
            return x;
        });
        return h;
    }
    static ulong List(ulong h, object el, Func<object, ulong> each)
    {
        if (el == null) return Mix(h, 0x7UL);
        var items = G(el, "Items") as Array; var cnt = G(el, "Count") is int c ? c : 0;
        h = Mix(h, (ulong)cnt);
        for (int i = 0; i < cnt && items != null && i < items.Length; i++) h = Mix(h, each(items.GetValue(i)));
        return h;
    }
}
#endif
