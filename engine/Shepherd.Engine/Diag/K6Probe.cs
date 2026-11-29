using System.Reflection;
using Shepherd.Engine.Native;
using UObject = UnityEngine.Object;

namespace Shepherd.Engine.Diag;

#if !SHEPHERD_EBOOT
/// <summary>Kit #6 engine track, a test driver (off unless set; not in the eboots): SHEPHERD_K6_PROBE="&lt;frame&gt;:&lt;action&gt;[;...]" runs
/// game code at a frame, by reflection only (no game type is compiled in), so the intro's later stages can be reached without the
/// Lamb walking (physics is off in this track's runs). Actions:
///   call &lt;Type&gt;.&lt;Method&gt;   -- a parameterless method on the first live object of that type (inactive ones too), or a static one
///   hit                      -- Health.DealDamage(1, &lt;an enemy swordsman&gt;, its position) on the player (PlayerFarming.Instance):
///                               what an enemy's first hit on the Lamb does (the dodge tutorial on a new save)
///   watch &lt;n&gt;                -- every frame for n frames: Time.timeScale, MMTransition.IsPlaying, the active scene, the player
///   state                    -- one such line now
/// Frame numbers may be m+N (after the Main Menu scene's arrival) as in the pad script.</summary>
[ProfileOnly]
public static class K6Probe
{
    static readonly List<(string at, string action)> Items = Parse(Environment.GetEnvironmentVariable("SHEPHERD_K6_PROBE"));
    static int _watchUntil = -1;
    static List<(string, string)> Parse(string s)
    {
        var l = new List<(string, string)>();
        foreach (var part in (s ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            int c = part.IndexOf(':'); if (c > 0) l.Add((part[..c].Trim(), part[(c + 1)..].Trim()));
        }
        return l;
    }
    static int FrameOf(string at) => at.StartsWith("m+") ? (MenuClock.MenuFrame >= 0 && int.TryParse(at[2..], out var m) ? MenuClock.MenuFrame + m : -1) : int.TryParse(at, out var f) ? f : -1;

    /// <summary>Kit 14.3 ui verify round (Mac tests): SHEPHERD_STREAM_HASH_LOCAL_TEX="&lt;part&gt;|..." -- the live textures named 'sactx-...' containing
    /// one of the parts (the late-binding atlases' textures), found at every frame's end; RenderCheck's third local column leaves their draws out in
    /// both runs (a run that never loads them has none).</summary>
    static readonly string[] _lateTexParts = (Environment.GetEnvironmentVariable("SHEPHERD_STREAM_HASH_LOCAL_TEX") ?? "").Split('|', StringSplitOptions.RemoveEmptyEntries);
    static volatile NTexture[] _lateTex = Array.Empty<NTexture>();
    internal static NTexture[] LateTex => _lateTex;
    public static void After(int frame)
    {
        if (_lateTexParts.Length > 0)
            _lateTex = Objects.All.OfType<NTexture>().Where(t => !t.Destroyed && t.Name != null && t.Name.StartsWith("sactx-", StringComparison.Ordinal) && _lateTexParts.Any(x => t.Name.Contains(x, StringComparison.Ordinal))).ToArray();
        if (Items.Count == 0) return;
        foreach (var (at, action) in Items)
            if (FrameOf(at) == frame)
                try { Run(frame, action); } catch (Exception e) { Log.Exception(e, "[k6probe] " + action); }
        if (frame <= _watchUntil) State(frame);
    }

    static Type FindType(string name)
    {
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            var t = a.GetType(name, false); if (t != null) return t;
            if (a.GetName().Name == "Assembly-CSharp") foreach (var x in a.GetTypes()) if (x.Name == name) return x;
        }
        return null;
    }
    static object FirstOf(Type t)
    {
        foreach (var n in Objects.All.ToArray()) if (!n.Destroyed && n.Managed != null && t.IsInstanceOfType(n.Managed)) return n.Managed;
        return null;
    }
    const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.FlattenHierarchy;

    static void Run(int frame, string action)
    {
        var w = action.Split(' ', 2, StringSplitOptions.TrimEntries);
        switch (w[0])
        {
            case "call":
            {
                int dot = w[1].LastIndexOf('.'); var t = FindType(w[1][..dot]); var name = w[1][(dot + 1)..];
                var m = t?.GetMethod(name, Any, null, Type.EmptyTypes, null);
                if (m == null) { Log.Warn($"[k6probe] f{frame}: no method {w[1]}"); return; }
                var target = m.IsStatic ? null : FirstOf(t);
                if (!m.IsStatic && target == null) { Log.Warn($"[k6probe] f{frame}: no live {t.Name}"); return; }
                Log.Info($"[k6probe] f{frame}: call {w[1]}" + (target is UObject u ? $" on '{u.name}'" : ""));
                m.Invoke(target, null);
                break;
            }
            case "hit": Hit(frame); break;
            case "watch": _watchUntil = frame + (w.Length > 1 && int.TryParse(w[1], out var n) ? n : 60); State(frame); break;
            case "state": State(frame); break;
            case "ui": Ui(frame, w.Length > 1 ? w[1] : ""); break;
            case "mesh": Mesh(frame, w.Length > 1 ? w[1] : ""); break;
            case "tex": Tex(frame, w.Length > 1 ? w[1] : ""); break;
            case "uiall": UiAll(frame, w.Length > 1 ? w[1] : ""); break;
            case "sprite": SpriteOut(frame, w.Length > 1 ? w[1] : ""); break;
            case "uinull": UiNull(frame); break;
            case "objs": Objs(frame, w.Length > 1 ? w[1] : ""); break;
            case "heap": Heap(frame); break;
            case "latebind": LateBind(frame, w.Length > 1 ? w[1] : ""); break;
            case "rend": K144FixProbe.Rend(frame, w.Length > 1 ? w[1] : ""); break;   // kit 14.4 fixes (Diag/K144FixProbe.cs)
            case "sel": K144FixProbe.Sel(frame, w.Length > 1 ? w[1] : ""); break;
            case "mats": K144FixProbe.Mats(frame, w.Length > 1 ? w[1] : ""); break;
            case "badmats": K144FixProbe.BadMats(frame); break;
            case "anim": K144FixProbe.Anim(frame, w.Length > 1 ? w[1] : ""); break;
            case "animtargets": K144FixProbe.AnimTargets(frame, w.Length > 1 ? w[1] : ""); break;
            case "clonemats": K144FixProbe.CloneMats(frame); break;
            case "loose": K144FixProbe.Loose(frame); break;
            case "sharedinst": K144FixProbe.SharedInst(frame); break;   // kit 14.4 fixes, verify round
            default: Log.Warn($"[k6probe] f{frame}: unknown action '{action}'"); break;
        }
    }

    /// <summary>The player's Health.DealDamage from an enemy swordsman (the intro's first fight): Health's own rule then shows the dodge
    /// tutorial on a save that has not shown it (UIDodgePromptTutorial.Play with that attacker).</summary>
    static void Hit(int frame)
    {
        var pf = FindType("PlayerFarming"); var inst = pf?.GetField("Instance", Any)?.GetValue(null) ?? pf?.GetProperty("Instance", Any)?.GetValue(null);
        if (inst is not UnityEngine.Component player) { Log.Warn($"[k6probe] f{frame}: hit: no PlayerFarming.Instance"); return; }
        var es = FindType("EnemySwordsman"); var enemy = es == null ? null : FirstOf(es) as UnityEngine.Component;
        if (enemy == null) { Log.Warn($"[k6probe] f{frame}: hit: no EnemySwordsman"); return; }
        var ht = FindType("Health"); var health = player.GetComponent(ht);
        var deal = ht.GetMethods(BindingFlags.Instance | BindingFlags.Public).First(m => m.Name == "DealDamage" && m.GetParameters().Length == 7);
        var args = deal.GetParameters().Select(p => p.HasDefaultValue ? p.DefaultValue : null).ToArray();
        args[0] = 1f; args[1] = enemy.gameObject; args[2] = enemy.transform.position;
        Log.Info($"[k6probe] f{frame}: hit: '{player.name}' Health.DealDamage(1, '{enemy.gameObject.name}') ...");
        var r = deal.Invoke(health, args);
        Log.Info($"[k6probe] f{frame}: hit: DealDamage returned {r}; Time.timeScale {UnityEngine.Time.timeScale}");
    }

    /// <summary>"ui &lt;root canvas name&gt;": every CanvasRenderer under it (active ones), its size, colour, alpha, texture and material (shader,
    /// keywords, properties by id -> name where the shader id table knows it).</summary>
    static void Ui(int frame, string canvas)
    {
        foreach (var cv in Objects.All.OfType<NBehaviour>().Where(b => b.Managed is UnityEngine.Canvas && !b.Destroyed && b.Go?.Name == canvas).ToList())
            foreach (var g in Runtime.Scenes.Walk(cv.Go))
            {
                if (!g.ActiveInHierarchy) continue;
                foreach (var c in g.Components.OfType<NCanvasRenderer>())
                {
                    var t = g.Transform; var mat = c.Materials.Length > 0 ? c.Materials[0] : null;
                    var props = mat == null ? "" : string.Join(" ", mat.P.Select(kv => $"{Impl.ShaderIds.Name(kv.Key) ?? kv.Key.ToString()}={Fmt(kv.Value)}"));
                    Log.Info($"[k6probe] f{frame}: ui '{canvas}' {PathOf(t)} size={t.Size} tris={c.Idx.Length / 3} color={c.Color} alpha={Impl.RenderIcalls.UiAlpha(g):F2} tex={c.Texture?.Name}({c.Texture?.Width}x{c.Texture?.Height}) " +
                             $"mat='{mat?.Name}' shader={mat?.ShaderName} kw=[{(mat == null ? "" : string.Join(",", mat.Keywords))}] {props}");
                }
            }
    }
    /// <summary>Kit 14.3 ui: "uiall [x0,y0,x1,y1]": every active CanvasRenderer with a mesh under any screen-space root canvas, with its box on the
    /// screen (top-left origin pixels, as the shots), texture, material, shader, the TMP text / font of its object (or of the TMP parent of a
    /// sub-mesh); with a box only the renderers whose screen box meets it.</summary>
    static void UiAll(int frame, string box)
    {
        float bx0 = float.MinValue, by0 = float.MinValue, bx1 = float.MaxValue, by1 = float.MaxValue;
        var bs = box.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (bs.Length == 4) { bx0 = float.Parse(bs[0]); by0 = float.Parse(bs[1]); bx1 = float.Parse(bs[2]); by1 = float.Parse(bs[3]); }
        int gh = Render.SceneRenderer.G.H;
        foreach (var c in Objects.All.OfType<NCanvasRenderer>().Where(c => !c.Destroyed && c.Go != null && c.Go.ActiveInHierarchy && c.Pos != null && c.Pos.Length > 0).ToList())
        {
            if (!Render.SceneRenderer.UiScreenMatrix(c.Go.Transform, out var m)) continue;
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            foreach (var p in c.Pos) { var w = m.MultiplyPoint3x4(p); float sy = gh - w.y; x0 = Math.Min(x0, w.x); x1 = Math.Max(x1, w.x); y0 = Math.Min(y0, sy); y1 = Math.Max(y1, sy); }
            if (x1 < bx0 || x0 > bx1 || y1 < by0 || y0 > by1) continue;
            var mat = c.Materials.Length > 0 ? c.Materials[0] : null;
            var mtex = mat != null && mat.P.TryGetValue(Impl.ShaderIds.MainTex, out var mt) ? Impl.RenderIcalls.Tex(mt) : null;
            string tmp = "";
            foreach (var g in new[] { c.Go, c.Go.Transform.Parent?.Go })
            {
                if (g == null) continue;
                foreach (var comp in g.Components)
                {
                    var mo = comp.Managed; bool isTmp = false;
                    for (var ty = mo?.GetType(); ty != null; ty = ty.BaseType) if (ty.FullName == "TMPro.TMP_Text") { isTmp = true; break; }
                    if (!isTmp) continue;
                    string txt = mo.GetType().GetProperty("text")?.GetValue(mo) as string ?? "";
                    var esc = string.Concat(txt.Take(80).Select(ch => ch < 32 || ch > 126 ? $"\\u{(int)ch:X4}" : ch.ToString()));
                    var font = mo.GetType().GetProperty("font")?.GetValue(mo) as UObject;
                    var atlas = font?.GetType().GetProperty("atlasTexture")?.GetValue(font) as UObject;
                    var fmat = mo.GetType().GetProperty("fontSharedMaterial")?.GetValue(mo) as UObject;
                    tmp = $" tmp{(g == c.Go ? "" : "(parent)")}='{esc}' font='{font?.name}' atlas='{atlas?.name}' fontMat='{fmat?.name}'";
                    break;
                }
                if (tmp.Length > 0) break;
            }
            string gr = "";
            foreach (var comp in c.Go.Components)
            {
                var mo = comp.Managed; if (mo is not UnityEngine.UI.Graphic) continue;
                var ty = mo.GetType(); gr = $" graphic={ty.Name}";
                object Get(string n) { try { return ty.GetProperty(n)?.GetValue(mo); } catch (Exception e) { return "!" + e.GetType().Name; } }
                if (ty.GetProperty("sprite") != null)
                {
                    var sp = Get("sprite") as UnityEngine.Sprite; var osp = Get("overrideSprite") as UnityEngine.Sprite;
                    gr += $" sprite='{(sp == null ? "null" : sp.name)}' spriteTex='{(sp == null ? "-" : sp.texture?.name)}' override='{(osp == null ? "null" : osp.name)}' type={Get("type")}";
                    if ((sp == null ? null : Objects.Get(sp)) is NSprite ns)
                    {
                        Shepherd.Assets.TypeTreeObject st = null; try { st = ns.SourceTree(transient: true); } catch (Exception e) { gr += $" src!{e.GetType().Name}"; }
                        string Tv(object o) => o is System.Collections.IList l ? "[" + string.Join(",", l.Cast<object>().Select(Tv)) + "]" : o is Shepherd.Assets.TypeTreeObject t ? "{" + string.Join(" ", t.Keys.Select(k => k + "=" + Tv(t[k]))) + "}" : o?.ToString() ?? "null";
                        if (st != null) gr += $" nsTex={ns.Texture?.Name} rect={ns.Rect} texRect={ns.TextureRect} packed={ns.Packed} m_SpriteAtlas={Tv(st["m_SpriteAtlas"])} m_AtlasTags={Tv(st["m_AtlasTags"])} m_RenderDataKey={Tv(st["m_RenderDataKey"])} rd.texture={Tv((st["m_RD"] as Shepherd.Assets.TypeTreeObject)?["texture"])}";
                    }
                    if (comp is NComponent nc) { var raw = nc.Get("m_Sprite"); gr += $" m_Sprite={Fmt(raw)}({raw?.GetType().Name})"; }
                }
                var mtx = Get("mainTexture") as UnityEngine.Texture; gr += $" mainTexture='{(mtx == null ? "null" : mtx.name)}'";
                break;
            }
            Log.Info($"[k6probe] f{frame}: uiall {PathOf(c.Go.Transform)} box=({x0:F0},{y0:F0})-({x1:F0},{y1:F0}) verts={c.Pos.Length} tris={c.Idx.Length / 3} color={c.Color} alpha={Impl.RenderIcalls.UiAlpha(c.Go):F2} " +
                     $"crtex={c.Texture?.Name}({c.Texture?.Width}x{c.Texture?.Height}) mattex={mtex?.Name} mat='{mat?.Name}' shader={mat?.ShaderName} kw=[{(mat == null ? "" : string.Join(",", mat.Keywords))}]{tmp}{gr}");
        }
    }
    /// <summary>Kit 14.3 ui: "uinull": every active, drawn Image (alpha above 0) whose sprite is set but has no texture (drawn as a solid box of
    /// its vertex colour), and every live sprite with atlas tags and no texture; one summary line.</summary>
    static void UiNull(int frame)
    {
        int n = 0;
        foreach (var c in Objects.All.OfType<NCanvasRenderer>().Where(c => !c.Destroyed && c.Go != null && c.Go.ActiveInHierarchy && c.Pos != null && c.Pos.Length > 0).ToList())
            foreach (var comp in c.Go.Components)
                if (!comp.Destroyed && comp.Managed is UnityEngine.UI.Image im && im != null && im.enabled && im.sprite != null && im.sprite.texture == null && Impl.RenderIcalls.UiAlpha(c.Go) > 0)
                { n++; Log.Info($"[k6probe] f{frame}: uinull {PathOf(c.Go.Transform)} sprite='{im.sprite.name}' crtex={c.Texture?.Name}"); }
        int late = 0;
        foreach (var sp in Objects.All.OfType<NSprite>().Where(x => !x.Destroyed && x.Texture == null).ToList())
        {
            Shepherd.Assets.TypeTreeObject st = null; try { st = sp.SourceTree(transient: true); } catch { }
            if (st != null && st["m_AtlasTags"] is System.Collections.IList tl && tl.Count > 0) { late++; Log.Info($"[k6probe] f{frame}: uinull late sprite '{sp.Name}' tags [{string.Join(",", tl.Cast<object>())}] still without a texture"); }
        }
        Log.Info($"[k6probe] f{frame}: uinull summary: {n} drawn Image(s) with a textureless sprite; {late} live atlas-tagged sprite(s) without a texture");
    }
    /// <summary>Kit 14.3 ui: "sprite &lt;name&gt;|&lt;dir&gt;": every live sprite of that name -- its texture's pixels inside its texture rect (decoded from
    /// the game's data on the Mac: the loader's decoder), written as &lt;dir&gt;/&lt;name&gt;-&lt;i&gt;.png, top row first, with its fields logged.</summary>
    static void SpriteOut(int frame, string arg)
    {
        var parts = arg.Split('|'); string name = parts[0], dir = parts.Length > 1 ? parts[1] : ".";
        int i = 0;
        foreach (var sp in Objects.All.OfType<NSprite>().Where(x => !x.Destroyed && x.Name == name).ToList())
        {
            var t = sp.Texture; string fn = Path.Combine(dir, $"{name}-{i++}.png");
            Log.Info($"[k6probe] f{frame}: sprite '{name}' tex={t?.Name}({t?.Width}x{t?.Height}) rect={sp.Rect} texRect={sp.TextureRect} offset={sp.TextureRectOffset} packed={sp.Packed} rot={sp.PackingRotation} border={sp.Border} -> {fn}");
            if (t == null) continue;
            Impl.RenderIcalls.LoadPixels?.Invoke(t);
            var px = t.Rgba; if (px == null || px.Length < t.Width * t.Height * 4) { Log.Warn($"[k6probe] f{frame}: sprite '{name}': no CPU pixels"); continue; }
            Directory.CreateDirectory(dir);
            var whole = Path.Combine(dir, $"{t.Name}.png");
            if (!File.Exists(whole)) Render.Png.Write(whole, t.Width, t.Height, px);   // (the decoded texture as the decoder's rows: the crop is made from it off line)
        }
    }
    /// <summary>"mesh &lt;GameObject name&gt;": the CanvasRenderer mesh of every active object of that name (positions, colours, uv0).</summary>
    static void Mesh(int frame, string go)
    {
        foreach (var c in Objects.All.OfType<NCanvasRenderer>().Where(c => !c.Destroyed && c.Go != null && c.Go.Name == go && c.Go.ActiveInHierarchy).ToList())
            for (int i = 0; i < c.Pos.Length; i++)
                Log.Info($"[k6probe] f{frame}: mesh '{PathOf(c.Go.Transform)}' v{i} pos={c.Pos[i]} col={(c.Col != null && i < c.Col.Length ? c.Col[i].ToString() : "-")} uv0={(c.Uv0 != null && i < c.Uv0.Length ? c.Uv0[i].ToString() : "-")}");
    }
    /// <summary>"tex &lt;texture name&gt;": size and the first row of pixels (RGBA hex), when the texture has CPU pixels.</summary>
    static void Tex(int frame, string name)
    {
        foreach (var t in Objects.All.OfType<NTexture>().Where(t => !t.Destroyed && t.Name == name).ToList())
        {
            Impl.RenderIcalls.LoadPixels?.Invoke(t);
            var px = t.Rgba; int n = px == null ? 0 : Math.Min(t.Width, 256);
            Log.Info($"[k6probe] f{frame}: tex '{name}' {t.Width}x{t.Height} row0 " + (px == null ? "(no CPU pixels)" : string.Join(" ", Enumerable.Range(0, n).Select(i => $"{px[i * 4]:x2}{px[i * 4 + 1]:x2}{px[i * 4 + 2]:x2}{px[i * 4 + 3]:x2}"))));
        }
    }
    /// <summary>"objs &lt;Type&gt;": every live behaviour of that type: its object path, active/enabled, world position, and its serialized fields.</summary>
    static void Objs(int frame, string type)
    {
        var t = FindType(type); if (t == null) { Log.Warn($"[k6probe] f{frame}: no type {type}"); return; }
        foreach (var n in Objects.All.ToArray())
        {
            if (n.Destroyed || n.Managed == null || !t.IsInstanceOfType(n.Managed) || n is not NComponent c || c.Go == null) continue;
            var fields = string.Join(" ", t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).Select(f => { object v; try { v = f.GetValue(n.Managed); } catch { v = "?"; } return $"{f.Name}={Fmt(v)}"; }));
            Log.Info($"[k6probe] f{frame}: {type} '{PathOf(c.Go.Transform)}' scene {c.Go.Scene} active={c.Go.ActiveInHierarchy} enabled={(n as NBehaviour)?.Enabled} pos={c.Go.Transform.Position} {fields}");
        }
    }
    /// <summary>Kit 14.3 ui verify round: "heap": a full blocking collection, then the managed heap in use, the main thread's allocated bytes so
    /// far, the engine's live records and the late-binding atlases' counters (Mac CoreCLR, 64-bit: sizes are this Mac's, ON vs OFF deltas comparable).</summary>
    static void Heap(int frame)
    {
        long alloc = GC.GetAllocatedBytesForCurrentThread();
        GC.Collect(2, GCCollectionMode.Forced, true, true); GC.WaitForPendingFinalizers(); GC.Collect(2, GCCollectionMode.Forced, true, true);
        Log.Info($"[k6probe] f{frame}: heap in use after a full collection {GC.GetTotalMemory(false)} B; main thread allocated so far {alloc} B; live records {Objects.All.Count(o => !o.Destroyed)}; " +
                 $"sprites {Objects.All.OfType<NSprite>().Count(o => !o.Destroyed)}, textures {Objects.All.OfType<NTexture>().Count(o => !o.Destroyed)}; atlases: {(Assets.K143Atlas.On ? Assets.K143Atlas.TestCounts() : "off")}");
    }

    // ---- kit 14.3 ui verify round: "latebind ..." (Assets/K143Atlas.cs's paths that the routes never take) ----
    static readonly List<(NSprite sp, UnityEngine.Vector2[] v, UnityEngine.Vector2[] uv, ushort[] tri)> _lbDrawn = new();
    static readonly List<UnityEngine.GameObject> _lbGos = new();
    static void LateBind(int frame, string arg)
    {
        var w = arg.Split(' ', 2, StringSplitOptions.TrimEntries); string what = w[0], rest = w.Length > 1 ? w[1] : "";
        switch (what)
        {
            case "draw":   // a draw before the bind: every waiting sprite's geometry derived now (as a SpriteRenderer or a sprite.uv read would)
            {
                var l = Assets.K143Atlas.TestWaiting();
                foreach (var sp in l) { sp.EnsureGeometry(); _lbDrawn.Add((sp, sp.Vertices, sp.Uv, sp.Triangles)); }
                Log.Info($"[k6probe] f{frame}: latebind draw: {l.Count} waiting sprite(s) given a derived geometry before their bind ({string.Join(", ", l.Take(4).Select(x => "'" + x.Name + "'"))}{(l.Count > 4 ? ", ..." : "")})");
                break;
            }
            case "world":   // a world SpriteRenderer showing a waiting sprite before its bind (the real draw path), in front of the main camera
            {
                var sp = Assets.K143Atlas.TestWaiting().FirstOrDefault(x => rest.Length == 0 || x.Name == rest);
                var cam = UnityEngine.Camera.main;
                if (sp == null || cam == null) { Log.Warn($"[k6probe] f{frame}: latebind world: no waiting sprite '{rest}' or no main camera"); break; }
                var go = new UnityEngine.GameObject("k143-latebind-probe"); _lbGos.Add(go);
                var sr = go.AddComponent<UnityEngine.SpriteRenderer>(); sr.sprite = sp.Managed as UnityEngine.Sprite; sr.sortingOrder = 32000;
                var ct = cam.transform; go.transform.position = ct.position + ct.forward * 6f; go.transform.rotation = ct.rotation; go.transform.localScale = new UnityEngine.Vector3(2f, 2f, 2f);
                Log.Info($"[k6probe] f{frame}: latebind world: '{sp.Name}' (texture {(sp.Texture == null ? "none" : sp.Texture.Name)}) on a SpriteRenderer at {go.transform.position} before its bind");
                _lbDrawn.Add((sp, null, null, null));
                break;
            }
            case "check":   // after the bind: bound; the geometry dropped (or derived again by a draw) and equal to one derived from the bound fields
            {
                int ok = 0, bad = 0, dropped = 0, rederived = 0;
                foreach (var (sp, v0, uv0, t0) in _lbDrawn)
                {
                    bool wasDerived = v0 != null;
                    if (sp.Vertices == null) dropped++; else if (!ReferenceEquals(sp.Vertices, v0)) rederived++;
                    sp.EnsureGeometry();
                    var fresh = new NSprite { Rect = sp.Rect, Pivot = sp.Pivot, PixelsPerUnit = sp.PixelsPerUnit, TextureRect = sp.TextureRect, Texture = sp.Texture }; fresh.EnsureGeometry();
                    bool same = sp.Vertices.SequenceEqual(fresh.Vertices) && sp.Uv.SequenceEqual(fresh.Uv) && sp.Triangles.SequenceEqual(fresh.Triangles);
                    bool posKept = !wasDerived || sp.Vertices.SequenceEqual(v0);
                    bool uvMoved = !wasDerived || !sp.Uv.SequenceEqual(uv0);
                    if (sp.Texture != null && same && posKept && uvMoved) ok++;
                    else { bad++; Log.Warn($"[k6probe] f{frame}: latebind check: '{sp.Name}' texture {sp.Texture?.Name ?? "none"}, geometry {(same ? "=" : "!=")} the bound fields', positions {(posKept ? "kept" : "MOVED")}, uvs {(uvMoved ? "re-derived" : "STALE")}"); }
                }
                Log.Info($"[k6probe] f{frame}: latebind check: {_lbDrawn.Count} sprite(s) drawn before their bind: {ok} bound with the geometry derived from the bound fields, {bad} not; {dropped} dropped at the bind, {rederived} derived again since (a draw); {Assets.K143Atlas.TestCounts()}");
                break;
            }
            case "load":   // every late sprite of <tag> in the loaded files that is not loaded yet, loaded now (a screen of late sprites after the register), each checked
            {
                var atlas = Assets.K143Atlas.TestAtlas(rest);
                if (atlas == null) { Log.Warn($"[k6probe] f{frame}: latebind load: no atlas registered under '{rest}'"); break; }
                var cand = new List<(Shepherd.Assets.SerializedFile f, Shepherd.Assets.ObjectInfo o)>();
                foreach (var f in Assets.Loader.Db.LoadedFiles.ToList())
                    foreach (var o in f.ObjectsOfClass(213).ToList())
                    {
                        Shepherd.Assets.TypeTreeObject d; try { d = Shepherd.Assets.TypeTreeReader.Read(f, o); } catch { continue; }
                        if (d["m_AtlasTags"] is System.Collections.IList tl && tl.Contains(rest) && !(d["m_SpriteAtlas"] is Shepherd.Assets.PPtr ap && !ap.IsNull)) cand.Add((f, o));
                    }
                var before = Assets.K143Atlas.TestCounts(); long a0 = GC.GetAllocatedBytesForCurrentThread(), c0 = System.Diagnostics.Stopwatch.GetTimestamp();
                var got = new List<NSprite>();
                foreach (var (f, o) in cand) if (Assets.Loader.Get(f, o) is NSprite ns) got.Add(ns);
                double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - c0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; long a1 = GC.GetAllocatedBytesForCurrentThread();
                int ok = 0, bad = 0;
                var at = Assets.K143Atlas.TestTree(atlas);
                foreach (var ns in got)
                {
                    var key = Assets.K143Atlas.TestKeyOf(ns);
                    var rd = key == null ? null : Assets.K143Atlas.TestFind(at, key, walk: true, out _);
                    var tr = rd?["textureRect"] as Shepherd.Assets.TypeTreeObject;
                    bool good = ns.Texture != null && tr != null && ns.TextureRect.x == Convert.ToSingle(tr["x"]) && ns.TextureRect.y == Convert.ToSingle(tr["y"]) && ns.TextureRect.width == Convert.ToSingle(tr["width"]) && ns.TextureRect.height == Convert.ToSingle(tr["height"]);
                    if (good) ok++; else { bad++; if (bad <= 8) Log.Warn($"[k6probe] f{frame}: latebind load: '{ns.Name}' texture {ns.Texture?.Name ?? "none"} rect {ns.TextureRect} vs the walk's entry {(tr == null ? "none" : $"({tr["x"]}, {tr["y"]}, {tr["width"]}, {tr["height"]})")} (noted {key != null})"); }
                }
                Log.Info($"[k6probe] f{frame}: latebind load '{rest}': {cand.Count} late sprite record(s) of the tag in the loaded files, {got.Count} got ({ms:F1} ms, {a1 - a0} B allocated for the loads), {ok} bound with the KeyEq walk's texture rect, {bad} not");
                Log.Info($"[k6probe] f{frame}: latebind load '{rest}': atlases before: {before}");
                Log.Info($"[k6probe] f{frame}: latebind load '{rest}': atlases after:  {Assets.K143Atlas.TestCounts()}");
                break;
            }
            case "keys":   // Find by the index rule = the KeyEq walk for every key of the map; a key of another form (its own key list) falls back to the walk
            {
                var atlas = Assets.K143Atlas.TestAtlas(rest);
                if (atlas == null) { Log.Warn($"[k6probe] f{frame}: latebind keys: no atlas registered under '{rest}'"); break; }
                var at = Assets.K143Atlas.TestTree(atlas); var keys = Assets.K143Atlas.TestKeys(at);
                int same = 0, diff = 0, mixSame = 0, mixDiff = 0; bool indexed = false;
                var add = typeof(Shepherd.Assets.TypeTreeObject).GetMethod("Add", BindingFlags.Instance | BindingFlags.NonPublic);
                Shepherd.Assets.TypeTreeObject Copy(Shepherd.Assets.TypeTreeObject o)
                {
                    var c = new Shepherd.Assets.TypeTreeObject(o.TypeName, o.Count);
                    for (int i = 0; i < o.Count; i++) add.Invoke(c, new[] { o.Keys[i], o.Values[i] is Shepherd.Assets.TypeTreeObject x ? Copy(x) : o.Values[i] });
                    return c;
                }
                foreach (var k in keys)
                {
                    var byIndex = Assets.K143Atlas.TestFind(at, k, walk: false, out var ix); indexed |= ix;
                    var byWalk = Assets.K143Atlas.TestFind(at, k, walk: true, out _);
                    if (byIndex != null && ReferenceEquals(byIndex, byWalk)) same++; else diff++;
                    var mixed = Assets.K143Atlas.TestFind(at, Copy(k), walk: false, out _);
                    if (mixed != null && ReferenceEquals(mixed, byWalk)) mixSame++; else mixDiff++;
                }
                Log.Info($"[k6probe] f{frame}: latebind keys '{rest}': {keys.Count} map key(s), map indexed {indexed}: index rule = walk for {same}, differ {diff}; a copy of each key with its own key list (another source's form): found by the walk's fallback {mixSame}, not found / different {mixDiff}");
                break;
            }
            default: Log.Warn($"[k6probe] f{frame}: latebind: unknown '{arg}'"); break;
        }
    }
    static string PathOf(NTransform t) => t.Parent == null ? t.Go.Name : PathOf(t.Parent) + "/" + t.Go.Name;
    static string Fmt(object v) => v switch { UObject u => $"<{u.GetType().Name} '{u.name}'>", float f => f.ToString("0.###"), _ => v?.ToString() };

    static void State(int frame)
    {
        var mmt = FindType("MMTools.MMTransition"); var pf = FindType("PlayerFarming");
        var inst = pf?.GetField("Instance", Any)?.GetValue(null) ?? pf?.GetProperty("Instance", Any)?.GetValue(null);
        Log.Info($"[k6probe] f{frame}: timeScale {UnityEngine.Time.timeScale} MMTransition.IsPlaying {mmt?.GetField("IsPlaying", Any)?.GetValue(null)} " +
                 $"scene '{Runtime.Scenes.Active.Name}' player {(inst is UObject u && u != null ? "'" + u.name + "'" : "none")}");
    }
}
#else
[ProfileOnly]
public static class K6Probe
{
    public static void After(int frame)
    {
        if (frame == 1 && Environment.GetEnvironmentVariable("SHEPHERD_K6_PROBE") is { Length: > 0 }) Log.Warn("[k6probe] SHEPHERD_K6_PROBE ignored: the test driver is not in this eboot (SHEPHERD_ENGINE_TOOLS=1 builds keep it)");
    }
}
#endif
