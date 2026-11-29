using System.Reflection;
using System.Security.Cryptography;
using Shepherd.Engine.Native;

namespace Shepherd.Engine.Diag;

#if !SHEPHERD_EBOOT
/// <summary>kit5 mem, lever L0 (diagnostic only, off unless set): SHEPHERD_SPINEDUP=&lt;frame&gt;[,&lt;frame&gt;...] -- after those frames, every live
/// Spine SkeletonDataAsset (found by type short name, read by reflection: no library-specific code is compiled in) is listed with its source
/// file / path id, whether it has built its SkeletonData (IsLoaded), its skeleton file (TextAsset: source, length, SHA-256), scale, atlas
/// assets and modifiers; assets with the same skeleton bytes and scale are grouped. It answers "why are there two 'Follower' SkeletonData
/// copies" (vita/notes/kit4-intro-plan.md section 0, L0): two assets of one name in two files, both built by the game, or one asset built twice.</summary>
[ProfileOnly]
public static class SpineDup
{
    static readonly int[] At = (Environment.GetEnvironmentVariable("SHEPHERD_SPINEDUP") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)
        .Select(x => int.TryParse(x, out var v) ? v : -1).Where(v => v > 0).ToArray();

    public static void After(int frame)
    {
        SpineOncePose.After(frame);   // kit 14.1 spine: SHEPHERD_SPINE_ONCE_POSE=<frame> (pictures and poses of the read-once pairs); no-op when unset
        if (At.Length == 0 || Array.IndexOf(At, frame) < 0) return;
        try { Run(frame); } catch (Exception e) { Log.Exception(e, "SpineDup"); }
    }

    static string Src(object u) => Objects.Get(u) is { } r ? $"{(r.SourceFile as Shepherd.Assets.SerializedFile)?.Name ?? "(runtime)"}#{r.PathId}" : "(no record)";
    static object F(object o, string name)
    {
        for (var t = o.GetType(); t != null; t = t.BaseType)
            if (t.GetField(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly) is { } fi) return fi.GetValue(o);
        return null;
    }

    static void Run(int frame)
    {
        var rows = new List<(string key, string line, bool loaded, long len)>();
        foreach (var n in Objects.All.ToArray())
        {
            var m = n.Managed; if (m == null || m.GetType().Name != "SkeletonDataAsset") continue;
            bool loaded = m.GetType().GetProperty("IsLoaded")?.GetValue(m) is true;
            var json = F(m, "skeletonJSON") as UnityEngine.TextAsset;
            string jsrc = "null", hash = "-"; long len = 0;
            if (json != null)
            {
                var b = json.bytes; len = b.Length;
                hash = Convert.ToHexString(SHA256.HashData(b))[..16].ToLowerInvariant();
                jsrc = $"'{json.name}'@{Src(json)} {len:N0} B sha256 {hash}";
            }
            var scale = F(m, "scale");
            var atlases = F(m, "atlasAssets") is Array aa ? string.Join(",", aa.Cast<object>().Select(a => a is UnityEngine.Object ua ? $"'{ua.name}'@{Src(ua)}" : "null")) : "-";
            var mods = F(m, "skeletonDataModifiers") is System.Collections.ICollection mc ? mc.Count : -1;
            rows.Add(($"{hash}|{scale}", $"'{n.Name}'@{Src(m)} loaded={loaded} json={jsrc} scale={scale} atlases=[{atlases}] modifiers={mods}", loaded, len));
        }
        Log.Info($"[spinedup] frame {frame}: {rows.Count} SkeletonDataAsset objects, {rows.Count(r => r.loaded)} with a built SkeletonData");
        foreach (var g in rows.GroupBy(r => r.key).OrderByDescending(g => g.Count()).ThenByDescending(g => g.First().len))
        {
            if (g.Count() < 2) continue;
            Log.Info($"[spinedup]   {g.Count()} assets share skeleton bytes + scale ({g.Count(r => r.loaded)} built, {g.First().len:N0} B each):");
            foreach (var r in g) Log.Info($"[spinedup]     {r.line}");
        }
        foreach (var r in rows.Where(r => r.loaded).OrderByDescending(r => r.len).Take(60)) Log.Info($"[spinedup]   built: {r.line}");
        if (Deep) foreach (var n in Objects.All.ToArray())
        {
            var m = n.Managed; if (m == null || m.GetType().Name != "SkeletonDataAsset") continue;
            var json = F(m, "skeletonJSON") as UnityEngine.TextAsset; if (json == null || json.bytes.Length < (1 << 20)) continue;   // the big ones only
            DeepAsset(n.Name, m);
        }
    }

    /// <summary>kit 14.1 spine (SHEPHERD_SPINEDUP_DEEP=1, with SHEPHERD_SPINEDUP): for each big SkeletonDataAsset, what else its parse reads -- the
    /// atlas assets (atlas file bytes, each material: shader, keywords, properties, each texture's source bytes), the modifier assets (every
    /// field; materials as above) -- and every live component that references the asset (who asks for it). A reading aid: no frame changes.</summary>
    static readonly bool Deep = Environment.GetEnvironmentVariable("SHEPHERD_SPINEDUP_DEEP") is "1";
    static string Sha(byte[] b) => b == null ? "null" : $"{b.Length:N0} B sha256 {Convert.ToHexString(SHA256.HashData(b))[..16].ToLowerInvariant()}";
    static string TexBytes(UnityEngine.Texture t)
    {
        var nt = Objects.Get(t) as NTexture; if (nt == null) return "(no record)";
        var s = nt.Src; string src;
        if (s == null) src = nt.Rgba != null ? "rgba " + Sha(nt.Rgba) : "no source";
        else if (s.Inline != null) src = $"inline {Sha(s.Inline)}";
        else
        {
            try { using var fs = File.OpenRead(s.StreamPath); fs.Position = s.StreamOffset; var b = new byte[s.StreamSize]; fs.ReadExactly(b); src = $"stream {Sha(b)}"; }
            catch (Exception e) { src = "stream unreadable (" + e.GetType().Name + ")"; }
        }
        return $"'{t.name}'@{Src(t)} {nt.Width}x{nt.Height} fmt {s?.Format ?? nt.Format} filter {nt.FilterMode} wrap {nt.WrapMode} {src}";
    }
    static string MatLine(UnityEngine.Material mat)
    {
        if (mat == null) return "null";
        var nm = Objects.Get(mat) as NMaterial; if (nm == null) return $"'{mat.name}' (no record)";
        var sb = new System.Text.StringBuilder($"'{mat.name}'@{Src(mat)} shader '{nm.ShaderName}'@{(nm.Shader != null ? Src(nm.Shader.Managed) : "-")} queue {nm.RenderQueue} kw=[{string.Join(" ", nm.Keywords.OrderBy(x => x, StringComparer.Ordinal))}]");
        foreach (var kv in nm.P.OrderBy(kv => Impl.ShaderIds.Name(kv.Key), StringComparer.Ordinal))
        {
            var v = kv.Value switch { float f => f.ToString("R"), UnityEngine.Color c => $"({c.r:R},{c.g:R},{c.b:R},{c.a:R})", UnityEngine.Vector4 q => $"({q.x:R},{q.y:R},{q.z:R},{q.w:R})", UnityEngine.Texture t => "tex " + TexBytes(t), null => "null", var o => o.ToString() };
            sb.Append($" {Impl.ShaderIds.Name(kv.Key)}={v}");
        }
        return sb.ToString();
    }
    static string Val(object v) => v switch
    {
        null => "null", UnityEngine.Material mt => "material " + MatLine(mt), UnityEngine.TextAsset ta => $"text '{ta.name}'@{Src(ta)} {Sha(ta.bytes)}",
        UnityEngine.Texture tx => "texture " + TexBytes(tx), UnityEngine.Object uo => $"'{uo.name}'@{Src(uo)} ({uo.GetType().Name})",
        Array a => "[" + string.Join("; ", a.Cast<object>().Select(Val)) + "]", System.Collections.IList l => "[" + string.Join("; ", l.Cast<object>().Select(Val)) + "]",
        float f => f.ToString("R"), _ => v.ToString()
    };
    static void Fields(string tag, object o)
    {
        for (var t = o.GetType(); t != null && t != typeof(UnityEngine.Object) && t != typeof(object); t = t.BaseType)
            foreach (var fi in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            {
                if (fi.Name.StartsWith("<Shepherd>")) continue;
                object v; try { v = fi.GetValue(o); } catch { continue; }
                if (v != null && v.GetType().Namespace is "Spine") continue;   // the asset's own runtime objects (its Atlas): compared below
                Log.Info($"[spinedup]       {tag} {t.Name}.{fi.Name} = {Val(v)}");
            }
    }
    static void DeepAsset(string name, object m)
    {
        Log.Info($"[spinedup]   DEEP '{name}'@{Src(m)} scale {Val(F(m, "scale"))} json {Val(F(m, "skeletonJSON"))}");
        Fields("asset", m);
        if (F(m, "atlasAssets") is Array aa) foreach (var a in aa) if (a != null)
        {
            Log.Info($"[spinedup]     atlas asset {Val(a)}");
            Fields("atlas", a);
            // the parsed Atlas: pages (name, size, formats, filters, wraps, the material each page draws with) and the regions' numbers
            try
            {
                var atlas = a.GetType().GetMethod("GetAtlas", Type.EmptyTypes)?.Invoke(a, null);
                if (F(atlas, "pages") is System.Collections.IList pages) foreach (var pg in pages)
                    Log.Info($"[spinedup]       page '{F(pg, "name")}' {F(pg, "width")}x{F(pg, "height")} {F(pg, "format")} {F(pg, "minFilter")}/{F(pg, "magFilter")} {F(pg, "uWrap")}/{F(pg, "vWrap")} pma {F(pg, "pma")} renderer {Val(F(pg, "rendererObject"))}");
                if (F(atlas, "regions") is System.Collections.IList regs)
                {
                    var h = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA256);
                    foreach (var r in regs)
                        for (var t = r.GetType(); t != null && t != typeof(object); t = t.BaseType)
                            foreach (var fi in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                            {
                                var v = fi.GetValue(r); if (v != null && v.GetType().Name == "AtlasPage") v = F(v, "name");
                                var s = v switch { float f => BitConverter.SingleToInt32Bits(f).ToString(), Array arr => string.Join(",", arr.Cast<object>()), _ => v?.ToString() ?? "null" };
                                h.AppendData(System.Text.Encoding.UTF8.GetBytes(fi.Name + "=" + s + ";"));
                            }
                    Log.Info($"[spinedup]       {regs.Count:N0} regions, content sha256 {Convert.ToHexString(h.GetHashAndReset())[..16].ToLowerInvariant()} (every field, a page by its name)");
                }
            }
            catch (Exception e) { Log.Info("[spinedup]       atlas read failed: " + e.GetType().Name + " " + e.Message); }
        }
        if (F(m, "skeletonDataModifiers") is System.Collections.IList mods) foreach (var md in mods) if (md != null)
        {
            Log.Info($"[spinedup]     modifier {Val(md)}");
            Fields("modifier", md);
        }
        // kit 14.1: the SkeletonData's own name lookups (a memo keyed case-insensitively in this spine-unity build): any names that collide
        if (F(m, "skeletonData") is { } sd)
            foreach (var list in new[] { "animations", "skins", "events", "bones", "slots" })
                if (F(sd, list) is { } el && F(el, "Items") is Array items && F(el, "Count") is int cnt)
                {
                    var names = Enumerable.Range(0, cnt).Select(i => items.GetValue(i)).Where(x => x != null).Select(x => F(x, "name") as string ?? "").ToList();
                    var dupCi = names.GroupBy(x => x, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => string.Join("/", g.Distinct())).ToList();
                    var dupExact = names.GroupBy(x => x, StringComparer.Ordinal).Count(g => g.Count() > 1);
                    Log.Info($"[spinedup]     {list}: {cnt:N0}, {dupExact} exact-name duplicates, {dupCi.Count} names equal ignoring case{(dupCi.Count > 0 ? ": " + string.Join(", ", dupCi.Take(8)) : "")}");
                }
        // who references it: every live component with a field holding this asset
        foreach (var n in Objects.All.ToArray())
        {
            var c = n.Managed; if (c == null || ReferenceEquals(c, m) || n is not NComponent nc) continue;
            for (var t = c.GetType(); t != null && t != typeof(UnityEngine.Object); t = t.BaseType)
                foreach (var fi in t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    if (!fi.FieldType.IsValueType && ReferenceEquals(fi.GetValue(c), m))
                        Log.Info($"[spinedup]     used by {c.GetType().Name}.{fi.Name} on '{GoPath(nc.Go)}' active={nc.Go?.ActiveInHierarchy} enabled={(nc as NBehaviour)?.Enabled} destroyed={n.Destroyed}");
        }
    }
    static string GoPath(NGameObject g) { if (g == null) return "?"; var s = g.Name; for (var p = g.Transform.Parent; p != null; p = p.Parent) s = (p.Go?.Name ?? "?") + "/" + s; return s; }
}
#else
/// <summary>kit5 mem, lever L0 diagnostic (off by default). kit #5 integration (vita/notes/kit5-integration.md "Eboot room"): not in the eboot (SHEPHERD_EBOOT); a build with SHEPHERD_ENGINE_TOOLS=1 keeps it. The Mac and vita-sim builds are unchanged.</summary>
[ProfileOnly]
public static class SpineDup
{
    public static void After(int frame)
    {
        if (frame == 1 && Environment.GetEnvironmentVariable("SHEPHERD_SPINEDUP") is { Length: > 0 }) Log.Warn("[spinedup] SHEPHERD_SPINEDUP ignored: the L0 diagnostic is not in this eboot (SHEPHERD_ENGINE_TOOLS=1 builds keep it)");
    }
}
#endif
