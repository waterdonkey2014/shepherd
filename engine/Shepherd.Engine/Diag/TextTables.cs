#if !SHEPHERD_EBOOT   // a Mac measurement tool, never in an eboot
using System.Reflection;
using System.Text;
using Shepherd.Engine.Native;
namespace Shepherd.Engine.Diag;

/// <summary>Mac only: what each live text component of the text library holds in its own tables.
/// SHEPHERD_K151_TEXTTABLES=&lt;frame&gt;[,&lt;frame&gt;...] with SHEPHERD_K151_TEXTTABLES_OUT=&lt;dir&gt;: after each named frame one file
/// text-tables-f&lt;frame&gt;.tsv, a row per live TMP_Text: its GameObject path, active in the hierarchy, enabled, the text's length, the
/// processing array's length, the character table's capacity and the characters in use, the mesh tables' capacity (quads) and the quads in
/// use, and the 32-bit size (the heap census's projection + SGen's size classes) of the character table(s), the mesh arrays, the cached mesh
/// arrays and every other array the component and its text info hold. A summary line goes to the engine log. Reads only; allocates only its
/// own report.</summary>
[ProfileOnly]
public static class TextTables
{
    static readonly int[] Frames = Parse(Environment.GetEnvironmentVariable("SHEPHERD_K151_TEXTTABLES"));
    static readonly string OutDir = Environment.GetEnvironmentVariable("SHEPHERD_K151_TEXTTABLES_OUT");
    static int[] Parse(string s) => string.IsNullOrEmpty(s) ? Array.Empty<int>() : s.Split(',').Select(x => int.TryParse(x, out var v) ? v : -1).Where(v => v >= 0).ToArray();
    const BindingFlags Inst = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;

    public static void After(int frame)
    {
        if (Frames.Length == 0 || Array.IndexOf(Frames, frame) < 0) return;
        try { Run(frame); } catch (Exception e) { Log.Info($"[k151] text tables failed: {e.GetType().Name} {e.Message}"); }
    }
    static bool IsTmp(Type t) { for (; t != null; t = t.BaseType) if (t.FullName == "TMPro.TMP_Text") return true; return false; }
    static IEnumerable<FieldInfo> Fields(Type t) { for (; t != null && t != typeof(object) && t.Namespace == "TMPro"; t = t.BaseType) foreach (var f in t.GetFields(Inst)) yield return f; }
    static object Get(object o, string name) { for (var t = o.GetType(); t != null; t = t.BaseType) { var f = t.GetField(name, Inst); if (f != null) return f.GetValue(o); } return null; }
    static int Int(object o, string name) => Get(o, name) is int v ? v : -1;

    static void Run(int frame)
    {
        MemReport.EnsureCensusInit();
        var sb = new StringBuilder();
        sb.Append("path\tactive\tenabled\ttextLen\tprocLen\tcharCap\tcharCount\tcharB\tinternalCharCap\tinternalCharB\tmeshes\tquadCap\tquadUsed\tmeshB\tcachedMeshB\totherB\ttotalB\n");
        int n = 0, act = 0; long tChar = 0, tInt = 0, tMesh = 0, tCached = 0, tOther = 0, usedChar = 0, capChar = 0, usedQuad = 0, capQuad = 0;
        var seen = new HashSet<object>(ReferenceEqualityComparer.Instance);
        foreach (var o in Objects.ById.Values)
        {
            if (o.Destroyed || o.Managed is not { } m || !IsTmp(m.GetType())) continue;
            var go = (o as NComponent)?.Go; bool active = go?.ActiveInHierarchy ?? false; bool enabled = (o as NBehaviour)?.Enabled ?? true;
            long charB = 0, intB = 0, meshB = 0, cachedB = 0, otherB = 0; int charCap = 0, charCount = -1, intCap = 0, meshes = 0, quadCap = 0, quadUsed = 0;
            long Sz(object a) => a != null && seen.Add(a) ? MemReport.Size32Of(a) : 0;
            long MeshArrays(Array infos, bool count)
            {
                long b = 0; if (infos == null) return 0;
                b += Sz(infos);
                foreach (var mi in infos)
                {
                    if (mi == null) continue;
                    foreach (var f in mi.GetType().GetFields(Inst))
                    {
                        if (f.GetValue(mi) is Array a) { b += Sz(a); if (count && f.Name == "vertices") quadCap += a.Length / 4; }
                    }
                    if (count) { meshes++; if (mi.GetType().GetField("vertexCount")?.GetValue(mi) is int vc) quadUsed += vc / 4; }
                }
                return b;
            }
            var ti = Get(m, "m_textInfo");
            if (ti != null)
            {
                foreach (var f in ti.GetType().GetFields(Inst))
                {
                    var v = f.GetValue(ti);
                    if (f.Name == "characterInfo") { if (v is Array a) { charCap = a.Length; charB += Sz(a); } }
                    else if (f.Name == "meshInfo") meshB += MeshArrays(v as Array, true);
                    else if (f.Name == "m_CachedMeshInfo") cachedB += MeshArrays(v as Array, false);
                    else if (f.Name == "characterCount") charCount = v is int c ? c : -1;
                    else if (v is Array a2) otherB += Sz(a2);
                }
                otherB += Sz(ti);
            }
            foreach (var f in Fields(m.GetType()))
            {
                if (f.Name == "m_textInfo") continue;
                object v; try { v = f.GetValue(m); } catch { continue; }
                if (f.Name == "m_internalCharacterInfo") { if (v is Array a) { intCap = a.Length; intB += Sz(a); } }
                else if (v is Array a2) otherB += Sz(a2);
                else if (v is string s2) otherB += Sz(s2);
            }
            string text = Get(m, "m_text") as string;
            long total = charB + intB + meshB + cachedB + otherB;
            sb.Append(Path(go)).Append('\t').Append(active ? 1 : 0).Append('\t').Append(enabled ? 1 : 0).Append('\t').Append(text?.Length ?? -1).Append('\t')
              .Append(Int(m, "m_InternalTextProcessingArraySize")).Append('\t').Append(charCap).Append('\t').Append(charCount).Append('\t').Append(charB).Append('\t')
              .Append(intCap).Append('\t').Append(intB).Append('\t').Append(meshes).Append('\t').Append(quadCap).Append('\t').Append(quadUsed).Append('\t')
              .Append(meshB).Append('\t').Append(cachedB).Append('\t').Append(otherB).Append('\t').Append(total).Append('\n');
            n++; if (active) act++; tChar += charB; tInt += intB; tMesh += meshB; tCached += cachedB; tOther += otherB;
            capChar += charCap; usedChar += Math.Max(0, charCount); capQuad += quadCap; usedQuad += quadUsed;
        }
        double MiB(long b) => b / 1048576.0;
        Log.Info($"[k151] text tables f{frame}: {n} live texts ({act} active in the hierarchy): character tables {MiB(tChar):F2} MiB ({usedChar:N0} of {capChar:N0} elements in use), " +
                 $"preferred-size character tables {MiB(tInt):F2}, mesh arrays {MiB(tMesh):F2} ({usedQuad:N0} of {capQuad:N0} quads in use), cached mesh arrays {MiB(tCached):F2}, other arrays {MiB(tOther):F2} " +
                 $"= {MiB(tChar + tInt + tMesh + tCached + tOther):F2} MiB (32-bit sizes, MEASURED-M)");
        Geometry(frame);
        if (!string.IsNullOrEmpty(OutDir)) { Directory.CreateDirectory(OutDir); File.WriteAllText(System.IO.Path.Combine(OutDir, $"text-tables-f{frame}.tsv"), sb.ToString()); }
    }
    /// <summary>The engine's own copies of UI geometry: every live mesh record's channel arrays and every live canvas renderer's, and how
    /// much of the renderers' position / uv / colour data is byte-for-byte what a live mesh record also holds (the same vertices kept twice).</summary>
    static void Geometry(int frame)
    {
        static ulong H(ReadOnlySpan<byte> b) { ulong h = 14695981039346656037UL; foreach (var x in b) { h ^= x; h *= 1099511628211UL; } return h ^ ((ulong)b.Length << 48); }
        static ulong HP(UnityEngine.Vector3[] a) => H(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()));
        static ulong HU(UnityEngine.Vector4[] a) => H(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()));
        static ulong HC(UnityEngine.Color32[] a) => H(System.Runtime.InteropServices.MemoryMarshal.AsBytes(a.AsSpan()));
        var mp = new HashSet<ulong>(); var mu = new HashSet<ulong>(); var mc = new HashSet<ulong>();
        int meshes = 0, crs = 0, crDrawn = 0; long mPos = 0, mUv = 0, mCol = 0, mNrm = 0, mTan = 0, mIdx = 0, cPos = 0, cUv = 0, cCol = 0, cTan = 0, cIdx = 0, dPos = 0, dUv = 0, dCol = 0;
        var once = new HashSet<object>(ReferenceEqualityComparer.Instance); long shared = 0;   // an array a mesh and a renderer both hold is counted once, under the mesh
        long S(Array a) { if (a == null || a.Length == 0) return 0; long b = MemReport.Size32Of(a); if (once.Add(a)) return b; shared += b; return 0; }
        foreach (var o in Objects.ById.Values)
        {
            if (o.Destroyed || o is not NMesh m) continue;
            meshes++; mPos += S(m.Pos); mUv += S(m.Uv0); mCol += S(m.Col); mNrm += S(m.Normals); mTan += S(m.Tan); foreach (var sub in m.Sub) mIdx += S(sub);
            if (m.Pos.Length > 0) mp.Add(HP(m.Pos)); if (m.Uv0 is { Length: > 0 }) mu.Add(HU(m.Uv0)); if (m.Col is { Length: > 0 }) mc.Add(HC(m.Col));
        }
        foreach (var o in Objects.ById.Values)
        {
            if (o.Destroyed || o is not NCanvasRenderer c) continue;
            crs++; if (c.Pos.Length == 0) continue;
            crDrawn++; long p1 = S(c.Pos), u1 = S(c.Uv0), c1 = S(c.Col); cPos += p1; cUv += u1; cCol += c1; cTan += S(c.Tan); cIdx += S(c.Idx);
            if (p1 > 0 && mp.Contains(HP(c.Pos))) dPos += p1; if (u1 > 0 && mu.Contains(HU(c.Uv0))) dUv += u1; if (c1 > 0 && mc.Contains(HC(c.Col))) dCol += c1;
        }
        double MiB(long b) => b / 1048576.0;
        Log.Info($"[k151] geometry f{frame}: {meshes} live mesh records: positions {MiB(mPos):F2} MiB, uv {MiB(mUv):F2}, colours {MiB(mCol):F2}, normals {MiB(mNrm):F2}, tangents {MiB(mTan):F2}, indices {MiB(mIdx):F2}; " +
                 $"{crs} live canvas renderers, {crDrawn} with vertices: positions {MiB(cPos):F2} MiB, uv {MiB(cUv):F2}, colours {MiB(cCol):F2}, tangents {MiB(cTan):F2}, indices {MiB(cIdx):F2}; " +
                 $"of the renderers' OWN arrays the same bytes as a live mesh record's: positions {MiB(dPos):F2}, uv {MiB(dUv):F2}, colours {MiB(dCol):F2}; arrays a mesh and a renderer both hold (counted once, under the mesh): {MiB(shared):F2} (32-bit sizes, MEASURED-M)");
    }
    static string Path(NGameObject g)
    {
        if (g == null) return "?";
        var parts = new List<string>();
        for (var t = g.Transform; t != null && parts.Count < 10; t = t.Parent) parts.Add(t.Go?.Name ?? "?");
        parts.Reverse(); return string.Join("/", parts);
    }
}
#endif
