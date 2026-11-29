using System.Collections;
using System.Reflection;
using System.Security.Cryptography;
using Shepherd.Engine.Native;

namespace Shepherd.Engine.Diag;

#if !SHEPHERD_EBOOT
/// <summary>Kit 14.1 spine (read once; diagnostic only, Mac only, off unless SHEPHERD_SPINE_ONCE_POSE=&lt;frame&gt; is set): pictures and poses of
/// skeletons that two assets hold (the same skeleton file, both built), so a read-once copy is checked where the route never draws it. After
/// that frame, for every built SkeletonDataAsset whose skeleton file is 1 MiB or more and that shares its name and file length with another
/// built one (in source order: the first, then the second), each read by reflection (no library code compiled in):
/// <list type="bullet">
/// <item>audit: every object the second asset's SkeletonData reaches (spine-unity objects walked through; Unity objects, engine records and
/// strings / number arrays as leaves) that the first's also reaches, counted by type -- what the two assets share;</item>
/// <item>skins: each skin of the asset on a skeleton of its own, at the setup pose: the pose (every bone's world transform, every slot's
/// attachment, colour, deform) and the picture (spine-unity's MeshGenerator, as SkeletonRenderer runs it: vertices, UVs, colours, every
/// submesh's triangles and its material and texture by source object);</item>
/// <item>animations: each animation at four times on a skeleton wearing a combined skin (eight of its skins added into one), pose, picture
/// and the events it fires (name, values, and whether e.Data is skeleton.Data.FindEvent(name));</item>
/// <item>cross: each asset's animations played on the OTHER asset's skeleton, and each asset's skins worn by the other's skeleton (picture,
/// fired events against the wearer's FindEvent, clipping end slots against the wearer's slot data, constraint activity) -- how objects of
/// one asset meet the other's, which differs between "one shared graph" and "two parses".</item>
/// </list>
/// One line per suite and asset with its SHA-256 (16 hex): a run with SHEPHERD_SPINE_ONCE=0 (two parses) and one with read once must print the
/// same hashes. SHEPHERD_SPINE_ONCE_POSE_ANIMS=&lt;n&gt; limits the animations per suite (default all). Lazy skins are read as they are worn;
/// end the run soon after the frame (the suites wear every skin).</summary>
[ProfileOnly]
public static class SpineOncePose
{
    static readonly int At = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_POSE"), out var a) ? a : -1;
    static readonly int MaxAnims = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_SPINE_ONCE_POSE_ANIMS"), out var m) && m >= 0 ? m : int.MaxValue;
    const BindingFlags I = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    public static void After(int frame)
    {
        if (frame != At) return;
        try { Run(frame); } catch (Exception e) { Log.Exception(e, "SpineOncePose"); }
    }

    static string Src(object u) => u is UnityEngine.Object o && Objects.Get(o) is { } r ? $"{(r.SourceFile as Shepherd.Assets.SerializedFile)?.Name ?? "(runtime)"}#{r.PathId}" : "(no record)";
    static readonly Dictionary<(Type, string), FieldInfo> _f = new();
    static FieldInfo FI(Type t0, string n)
    {
        if (_f.TryGetValue((t0, n), out var fi)) return fi;
        for (var t = t0; t != null && fi == null; t = t.BaseType) fi = t.GetField(n, I | BindingFlags.DeclaredOnly);
        return _f[(t0, n)] = fi;
    }
    static object F(object o, string n) => o == null ? null : FI(o.GetType(), n)?.GetValue(o);
    static IEnumerable<object> Items(object exposedList)
    {
        if (exposedList == null) yield break;
        var items = (Array)F(exposedList, "Items"); int n = (int)F(exposedList, "Count");
        for (int i = 0; i < n; i++) yield return items.GetValue(i);
    }

    static void Run(int frame)
    {
        var assets = new List<(UnityEngine.Object asset, object data, string name, int len)>();
        foreach (var n in Objects.All.ToArray())
        {
            var o = n.Managed as UnityEngine.Object; if (o == null || o.GetType().Name != "SkeletonDataAsset") continue;
            var data = F(o, "skeletonData"); var json = F(o, "skeletonJSON") as UnityEngine.TextAsset;
            if (data == null || json == null) continue;
            int len = Objects.Get(json)?.Get("__bytes") switch { byte[] b => b.Length, Assets.PackAssets.PackBytes pb => pb.Length, _ => -1 };
            if (len >= 1 << 20) assets.Add((o, data, o.name, len));
        }
        var groups = assets.GroupBy(x => (x.name, x.len)).Where(g => g.Count() >= 2).ToList();
        Log.Info($"[spinepose] f{frame}: {groups.Count} skeleton(s) held by two or more built assets (files of 1 MiB and more)" + (groups.Count == 0 ? "" : ": " + string.Join(", ", groups.Select(g => $"'{g.Key.name}' x{g.Count()}"))));
        foreach (var g in groups)
        {
            var list = g.OrderBy(x => Src(x.asset), StringComparer.Ordinal).ToList();
            var first = list[0]; var second = list[1];
            Audit(frame, first, second);
            var ctx = new Ctx(first.data.GetType().Assembly);
            foreach (var x in list.Take(2))
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var (h1, n1) = ctx.Skins(x.data);
                var (h2, n2, ev2) = ctx.Animations(x.data, x.data);
                Log.Info($"[spinepose] f{frame} '{x.name}' ({Src(x.asset)}): skins {n1} poses + pictures {h1}; animations {n2} poses + pictures {h2}, {ev2} events fired; {Ms(t0):F0} ms");
            }
            {
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var (ha, na, eva) = ctx.Animations(first.data, second.data);   // the first's animations on the second's skeleton
                var (hb, nb, evb) = ctx.Animations(second.data, first.data);
                var (hc, nc) = ctx.CrossSkins(first.data, second.data);        // the first's skins worn by the second's skeleton
                var (hd, nd) = ctx.CrossSkins(second.data, first.data);
                Log.Info($"[spinepose] f{frame} '{first.name}' cross: first's animations on the second's skeleton {na} {ha} ({eva} events), second's on the first's {nb} {hb} ({evb} events); first's skins worn by the second's skeleton {nc} {hc}, second's by the first's {nd} {hd}; {Ms(t0):F0} ms");
            }
            Log.Info($"[spinepose] f{frame} '{first.name}' seen: {ctx.Clips} clipping attachment(s) worn ({ctx.ClipOwn} with the wearer's own end slot), {ctx.SkinCons} skin constraint(s), {ctx.EvSame} fired event(s) whose data is the wearer's FindEvent, {ctx.EvOther} not");
        }
    }
    static double Ms(long t0) => (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    // ---- the audit: what the second asset's data shares with the first's ----
    static void Audit(int frame, (UnityEngine.Object asset, object data, string name, int len) first, (UnityEngine.Object asset, object data, string name, int len) second)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var spine = first.data.GetType().Assembly;
        var seenA = Walk(first.data, spine, null, null);
        var shared = new Dictionary<string, int>();
        var seenB = Walk(second.data, spine, seenA, shared);
        var rows = shared.OrderByDescending(kv => kv.Value).ThenBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key} {kv.Value:N0}");
        Log.Info($"[spinepose] f{frame} '{first.name}' audit: the first ({Src(first.asset)}) reaches {seenA.Count:N0} objects, the second ({Src(second.asset)}) {seenB.Count:N0}; shared {shared.Values.Sum():N0}: {string.Join(", ", rows)} ({Ms(t0):F0} ms)");
    }
    /// <summary>Every object reachable from root: spine-unity objects, reference arrays, collections and structs walked through; Unity objects,
    /// engine and other library objects, strings and number arrays are leaves (Unity / engine leaves counted, strings and number arrays not).</summary>
    static HashSet<object> Walk(object root, Assembly spine, HashSet<object> other, Dictionary<string, int> shared)
    {
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance); var stack = new Stack<object>(); stack.Push(root);
        void Visit(object v)
        {
            if (v == null || v is string || v is Type || v is MemberInfo || v is Delegate || v is Pointer) return;
            var t = v.GetType();
            if (t.IsArray && t.GetElementType()!.IsPrimitive) return;   // number arrays: shared by the read-time array sharing by design
            if (t.IsValueType) { WalkFields(v, Visit); return; }
            if (!seen.Add(v)) return;
            if (other != null && other.Contains(v)) { var k = TypeName(t); shared[k] = shared.TryGetValue(k, out var c) ? c + 1 : 1; }
            if (v is UnityEngine.Object || !(t.Assembly == spine || t.IsArray || t.Namespace?.StartsWith("System.Collections", StringComparison.Ordinal) == true)) return;   // a leaf
            stack.Push(v);
        }
        seen.Add(root);
        while (stack.Count > 0)
        {
            var o = stack.Pop();
            if (o is Array arr) { foreach (var e in arr) Visit(e); continue; }
            WalkFields(o, Visit);
        }
        return seen;
    }
    static void WalkFields(object o, Action<object> visit)
    {
        for (var t = o.GetType(); t != null && t != typeof(object) && t != typeof(ValueType); t = t.BaseType)
            foreach (var f in t.GetFields(I | BindingFlags.DeclaredOnly))
                if (!f.FieldType.IsPrimitive && !f.FieldType.IsEnum && !f.FieldType.IsPointer) visit(f.GetValue(o));
    }
    static string TypeName(Type t) => t.IsGenericType ? t.Name.Split('`')[0] + "<" + string.Join(",", t.GetGenericArguments().Select(TypeName)) + ">" : t.Name;

    // ---- poses and pictures ----
    sealed class Ctx
    {
        readonly Type _skeleton, _skin, _mg, _instr, _evList, _blend, _dir;
        readonly MethodInfo _setSkin, _setup, _slotsSetup, _update, _updateCache, _apply, _gen, _build, _buildArr, _begin, _addSkin, _findEvent;
        public int Clips, ClipOwn, SkinCons, EvSame, EvOther;
        public Ctx(Assembly spine)
        {
            Type T(string n) => spine.GetType(n, true);
            _skeleton = T("Spine.Skeleton"); _skin = T("Spine.Skin"); _mg = T("Spine.Unity.MeshGenerator"); _instr = T("Spine.Unity.SkeletonRendererInstruction");
            _evList = T("Spine.ExposedList`1").MakeGenericType(T("Spine.Event")); _blend = T("Spine.MixBlend"); _dir = T("Spine.MixDirection");
            _setSkin = _skeleton.GetMethod("SetSkin", new[] { _skin }); _setup = _skeleton.GetMethod("SetToSetupPose", Type.EmptyTypes); _slotsSetup = _skeleton.GetMethod("SetSlotsToSetupPose", Type.EmptyTypes);
            _update = _skeleton.GetMethod("UpdateWorldTransform", Type.EmptyTypes); _updateCache = _skeleton.GetMethod("UpdateCache", Type.EmptyTypes);
            _apply = T("Spine.Animation").GetMethod("Apply", new[] { _skeleton, typeof(float), typeof(float), typeof(bool), _evList, typeof(float), _blend, _dir });
            _gen = _mg.GetMethod("GenerateSkeletonRendererInstruction", BindingFlags.Static | BindingFlags.Public);
            _build = _mg.GetMethod("BuildMesh"); _buildArr = _mg.GetMethod("BuildMeshWithArrays"); _begin = _mg.GetMethod("Begin");
            _addSkin = _skin.GetMethod("AddSkin", new[] { _skin }); _findEvent = T("Spine.SkeletonData").GetMethod("FindEvent", new[] { typeof(string) });
        }

        public (string, int) Skins(object data)
        {
            var h = new H(); int n = 0;
            foreach (var skin in Items(F(data, "skins")))
            {
                if (skin == null) continue;
                var sk = Activator.CreateInstance(_skeleton, data); _setSkin.Invoke(sk, new[] { skin }); _slotsSetup.Invoke(sk, null); _update.Invoke(sk, null);
                h.S((string)F(skin, "name")); Pose(sk, h); Picture(sk, h); n++;
            }
            return (h.Done(), n);
        }

        /// <summary>The animations of 'from' played on a skeleton of 'on' wearing a combined skin of 'on's skins.</summary>
        public (string, int, int) Animations(object from, object on)
        {
            var h = new H(); int n = 0, ev = 0;
            var sk = Activator.CreateInstance(_skeleton, on); _setSkin.Invoke(sk, new[] { Combined(on) });
            var events = Activator.CreateInstance(_evList); var blend = Enum.ToObject(_blend, 0); var dir = Enum.ToObject(_dir, 0);   // MixBlend.Setup, MixDirection.In
            var onData = F(sk, "data");
            foreach (var an in Items(F(from, "animations")).Take(MaxAnims))
            {
                float d = (float)F(an, "duration"); h.S((string)F(an, "name"));
                foreach (var t in new[] { 0f, d * 0.37f, d * 0.71f, d })
                {
                    _setup.Invoke(sk, null); FI(events.GetType(), "Count").SetValue(events, 0);
                    _apply.Invoke(an, new object[] { sk, -1f, t, false, events, 1f, blend, dir }); _update.Invoke(sk, null);
                    Pose(sk, h); Picture(sk, h);
                    foreach (var e in Items(events))
                    {
                        var ed = F(e, "data"); string name = (string)F(ed, "name"); bool same = ReferenceEquals(ed, _findEvent.Invoke(onData, new object[] { name }));
                        h.S(name); h.F((float)F(e, "time")); h.I((int)F(e, "intValue")); h.F((float)F(e, "floatValue")); h.S((string)F(e, "stringValue")); h.B(same);
                        if (same) EvSame++; else EvOther++; ev++;
                    }
                }
                n++;
            }
            return (h.Done(), n, ev);
        }
        object Combined(object data)
        {
            var skins = Items(F(data, "skins")).Where(x => x != null).ToList();
            var c = Activator.CreateInstance(_skin, "spinepose"); int k = Math.Min(8, skins.Count);
            for (int i = 0; i < k; i++) _addSkin.Invoke(c, new[] { skins[i * skins.Count / k] });
            return c;
        }

        /// <summary>The skins of 'from' worn by a skeleton of 'on', at the setup pose.</summary>
        public (string, int) CrossSkins(object from, object on)
        {
            var h = new H(); int n = 0;
            foreach (var skin in Items(F(from, "skins")))
            {
                if (skin == null) continue;
                var sk = Activator.CreateInstance(_skeleton, on); _setSkin.Invoke(sk, new[] { skin }); _updateCache.Invoke(sk, null); _slotsSetup.Invoke(sk, null); _update.Invoke(sk, null);
                h.S((string)F(skin, "name")); Pose(sk, h); Picture(sk, h); n++;
            }
            return (h.Done(), n);
        }

        void Pose(object sk, H h)
        {
            foreach (var b in Items(F(sk, "bones"))) { h.F((float)F(b, "a")); h.F((float)F(b, "b")); h.F((float)F(b, "c")); h.F((float)F(b, "d")); h.F((float)F(b, "worldX")); h.F((float)F(b, "worldY")); h.B((bool)F(b, "active")); }
            var slots = Items(F(sk, "slots")).ToList();
            foreach (var s in Items(F(sk, "drawOrder")))
            {
                var sd = F(s, "data"); h.S((string)F(sd, "name")); h.F((float)F(s, "r")); h.F((float)F(s, "g")); h.F((float)F(s, "b")); h.F((float)F(s, "a"));
                var at = F(s, "attachment"); h.S(at?.GetType().Name); h.S(at == null ? null : (string)F(at, "name"));
                if (at != null && FI(at.GetType(), "id") is { } idf) h.I((int)idf.GetValue(at));
                if (at?.GetType().Name == "ClippingAttachment")
                {
                    var end = F(at, "endSlot"); Clips++;
                    bool own = end != null && slots.Any(x => ReferenceEquals(F(x, "data"), end)); if (own) ClipOwn++;
                    h.S(end == null ? null : (string)F(end, "name")); h.B(own);
                }
                foreach (var v in Items(F(s, "deform"))) h.F((float)v);
            }
            foreach (var l in new[] { "ikConstraints", "transformConstraints", "pathConstraints" })
                foreach (var c in Items(F(sk, l))) { h.B((bool)F(c, "active")); if (F(F(c, "data"), "skinRequired") is true) SkinCons++; }
        }

        void Picture(object sk, H h)
        {
            var instr = Activator.CreateInstance(_instr);
            _gen.Invoke(null, new object[] { instr, sk, null, null, false, false });
            var mg = Activator.CreateInstance(_mg); _begin.Invoke(mg, null);
            bool clip = F(instr, "hasActiveClipping") is true;
            (clip ? _build : _buildArr).Invoke(mg, new object[] { instr, true });
            h.B(clip);
            var vb = F(mg, "vertexBuffer"); var uvb = F(mg, "uvBuffer"); var cb = F(mg, "colorBuffer");
            int nv = (int)F(vb, "Count"); h.I(nv);
            var vs = (UnityEngine.Vector3[])F(vb, "Items"); var uvs = (UnityEngine.Vector2[])F(uvb, "Items"); var cs = (UnityEngine.Color32[])F(cb, "Items");
            for (int i = 0; i < nv; i++) { h.F(vs[i].x); h.F(vs[i].y); h.F(vs[i].z); h.F(uvs[i].x); h.F(uvs[i].y); h.I(cs[i].r | cs[i].g << 8 | cs[i].b << 16 | cs[i].a << 24); }
            var subs = Items(F(mg, "submeshes")).ToList(); var si = Items(F(instr, "submeshInstructions")).ToList();
            h.I(si.Count);
            for (int k = 0; k < si.Count; k++)
            {
                var mat = F(si[k], "material") as UnityEngine.Material;
                h.S(mat == null ? null : mat.name + "@" + Src(mat)); h.S(Tex(mat));
                h.I((int)F(si[k], "startSlot")); h.I((int)F(si[k], "endSlot"));
                if (k < subs.Count) foreach (var x in Items(subs[k])) h.I((int)x);
            }
        }
    }

    static string Tex(UnityEngine.Material mat)
    {
        if (mat == null) return null;
        try { var t = mat.mainTexture; return t == null ? "(no texture)" : t.name + "@" + Src(t); } catch (Exception e) { return "(texture: " + e.GetType().Name + ")"; }
    }

    /// <summary>A SHA-256 over typed values (floats by their bits), fed 64 KiB at a time.</summary>
    sealed class H
    {
        readonly IncrementalHash _h = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); readonly byte[] _b = new byte[64 << 10]; int _n;
        public void I(int v) { if (_n + 4 > _b.Length) { _h.AppendData(_b, 0, _n); _n = 0; } BitConverter.TryWriteBytes(_b.AsSpan(_n), v); _n += 4; }
        public void F(float v) => I(BitConverter.SingleToInt32Bits(v));
        public void B(bool v) => I(v ? 1 : 0);
        public void S(string s) { if (s == null) { I(-1); return; } I(s.Length); foreach (var c in s) I(c); }
        public string Done() { _h.AppendData(_b, 0, _n); _n = 0; return Convert.ToHexString(_h.GetHashAndReset())[..16].ToLowerInvariant(); }
    }
}
#endif
