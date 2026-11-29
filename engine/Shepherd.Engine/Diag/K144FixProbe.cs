using System.Reflection;
using Shepherd.Engine.Native;
using UObject = UnityEngine.Object;

namespace Shepherd.Engine.Diag;

#if !SHEPHERD_EBOOT
/// <summary>Kit 14.4 fixes (Mac tests only, not in the eboots): two more SHEPHERD_K6_PROBE actions (Diag/K6Probe.cs dispatches them).
///   rend &lt;part&gt;  -- every live renderer record whose GameObject path or sprite texture name contains the part (any case): its path,
///                     activeSelf / activeInHierarchy, the renderer's enabled flag, sprite + texture, colour, sorting, and per material:
///                     its name, shader, keywords, every property, the shader's parsed main-pass state and the FX policy's answer.
///   sel &lt;part&gt;   -- every live Selectable (UnityEngine.UI) whose GameObject path contains the part: m_Interactable, the groups' answer,
///                     the selection state, the transition and colour block, the target graphic(s) -- each one's colour and its
///                     CanvasRenderer colour -- and the TMP text's vertex colour when the graphic is a TMP text.</summary>
[ProfileOnly]
public static class K144FixProbe
{
    const BindingFlags All = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    static string PathOf(NTransform t) => t.Parent == null ? t.Go.Name : PathOf(t.Parent) + "/" + t.Go.Name;
    static string F(object v) => v switch { UObject u => u == null ? "null(destroyed)" : $"<{u.GetType().Name} '{u.name}'>", float f => f.ToString("0.#####"), null => "null", _ => v.ToString() };

    public static void Rend(int frame, string part)
    {
        int n = 0;
        foreach (var r in Objects.All.OfType<NRenderer>().ToList())
        {
            if (r.Destroyed || r.Go == null) continue;
            var path = PathOf(r.Go.Transform);
            var sv = r.Get("sprite"); var sp = sv as UnityEngine.Sprite ?? (sv is Assets.LazyRef ? null : Runtime.Conv.To(sv, typeof(UnityEngine.Sprite)) as UnityEngine.Sprite);
            var ns = sp == null ? null : Objects.Get(sp) as NSprite;
            string tex = ns?.Texture?.Name ?? "";
            if (path.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0 && tex.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
            n++;
            Log.Info($"[k144probe] f{frame}: rend '{path}' scene {r.Go.Scene} type={r.Managed?.GetType().Name} activeSelf={r.Go.ActiveSelf} activeInHierarchy={r.Go.ActiveInHierarchy} " +
                     $"enabled={F(r.Get("enabled"))} sprite={F(sp)} tex='{tex}' color={F(r.Get("color"))} layer={F(r.Get("sortingLayerID"))} order={F(r.Get("sortingOrder"))} pos={r.Go.Transform.Position}");
            var mats = Impl.RendererIcalls.Shared(r);
            for (int i = 0; i < mats.Length; i++)
            {
                var nm = mats[i] == null ? null : Objects.Get(mats[i]) as NMaterial;
                if (nm == null) { Log.Info($"[k144probe] f{frame}:   mat[{i}] null"); continue; }
                var props = string.Join(" ", nm.P.Select(kv => $"{Impl.ShaderIds.Name(kv.Key) ?? kv.Key.ToString()}={F(kv.Value)}"));
                var k = Render.ShaderPolicy.World(nm, ns?.Texture != null, false, out var fb);
                Log.Info($"[k144probe] f{frame}:   mat[{i}] '{nm.Name}' shader='{nm.ShaderName}' state=({nm.Shader?.State}) queue={nm.RenderQueue} kw=[{string.Join(",", nm.Keywords)}] fx={k} blend=0x{fb:X} {props}");
            }
        }
        Log.Info($"[k144probe] f{frame}: rend '{part}': {n} renderer(s)");
    }

    /// <summary>"mats &lt;part&gt;": the raw material slots of every live renderer record whose path contains the part: the bag's sharedMaterials /
    /// __instMats / sharedMaterial values, each element's managed liveness and its record (name, id, destroyed).</summary>
    public static void Mats(int frame, string part)
    {
        string One(object m)
        {
            if (m == null) return "null";
            if (m is not UObject u) return $"({m.GetType().Name})";
            var rec = Objects.Get(u);
            return $"<{u.GetType().Name} alive={(u != null)} rec={(rec == null ? "none" : $"{rec.Name}#{rec.InstanceId} destroyed={rec.Destroyed} type={rec.GetType().Name}")}>";
        }
        string Arr(object v) => v is System.Collections.IList l ? $"{v.GetType().Name}[{l.Count}]{{" + string.Join(", ", l.Cast<object>().Select(One)) + "}" : One(v);
        foreach (var r in Objects.All.OfType<NRenderer>().ToList())
        {
            if (r.Destroyed || r.Go == null) continue;
            var path = PathOf(r.Go.Transform);
            if (path.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
            Log.Info($"[k144probe] f{frame}: mats '{path}' scene {r.Go.Scene} active={r.Go.ActiveInHierarchy} rec#{r.InstanceId} sharedMaterials={Arr(r.Get("sharedMaterials"))} __instMats={Arr(r.Get("__instMats"))} sharedMaterial={Arr(r.Get("sharedMaterial"))}");
        }
    }

    /// <summary>"badmats": every live material object whose record is not a material record (a plain NObj: a loose clone), by name, and every
    /// renderer record (in a scene) whose material slots hold one -- active ones listed by path.</summary>
    public static void BadMats(int frame)
    {
        var byName = new Dictionary<string, int>();
        foreach (var n in Objects.All.ToList())
            if (!n.Destroyed && n.Managed is UnityEngine.Material && n is not NMaterial) byName[n.Name ?? "?"] = byName.GetValueOrDefault(n.Name ?? "?") + 1;
        Log.Info($"[k144probe] f{frame}: badmats: {byName.Values.Sum()} material object(s) with a plain record: " + string.Join(", ", byName.OrderByDescending(kv => kv.Value).Select(kv => $"'{kv.Key}' x{kv.Value}")));
        int act = 0, inact = 0;
        foreach (var r in Objects.All.OfType<NRenderer>().ToList())
        {
            if (r.Destroyed || r.Go == null || r.Go.Scene == 0) continue;
            if (r.Get("sharedMaterials") is not System.Collections.IList l) continue;
            bool bad = false; foreach (var m in l) if (m is UObject u && u != null && Objects.Get(u) is { } rec && rec is not NMaterial) bad = true;
            if (!bad) continue;
            if (r.Go.ActiveInHierarchy) { act++; Log.Info($"[k144probe] f{frame}: badmats active '{PathOf(r.Go.Transform)}' type={r.Managed?.GetType().Name} enabled={F(r.Get("enabled"))}"); } else inact++;
        }
        Log.Info($"[k144probe] f{frame}: badmats: renderers holding one: {act} active, {inact} inactive");
    }

    /// <summary>"anim &lt;part&gt;": every Animator (in a scene) whose GameObject path contains the part: per layer the current state (its name from the
    /// controller's table when known), time and the parameters' values; then every TMP text / Graphic under that GameObject: its colour, its
    /// CanvasRenderer colour and first vertex colour.</summary>
    public static void Anim(int frame, string part)
    {
        foreach (var b in Objects.All.OfType<NBehaviour>().ToList())
        {
            if (b.Destroyed || b.Go == null || b.Go.Scene == 0 || b.Managed is not UnityEngine.Animator) continue;
            var path = PathOf(b.Go.Transform);
            if (path.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
            var rt = Shepherd.Engine.Anim.AnimatorRuntime.For(b.Managed);
            string st = "";
            if (rt?.Ctrl != null)
                for (int l = 0; l < rt.Layers.Length; l++)
                {
                    var cur = rt.Current(l); string nm = cur == null ? "-" : rt.Ctrl.Tos.TryGetValue(cur.NameId, out var sn) ? sn : cur.NameId.ToString("x8");
                    st += $" L{l}={nm}@{rt.Layers[l].Time:0.###}";
                }
            var ps = rt?.Ctrl == null ? "" : string.Join(" ", rt.Ctrl.Params.Select(p => $"{p.Name}={F(rt.P.GetValueOrDefault(p.Id))}"));
            Log.Info($"[k144probe] f{frame}: anim '{path}' active={b.Go.ActiveInHierarchy} enabled={b.Enabled} disabled={rt?.Disabled} ctrl={F(rt?.CtrlObj)}{st} params[{ps}]");
            foreach (var g in Runtime.Scenes.Walk(b.Go))
                foreach (var c in g.Components)
                    if (!c.Destroyed && c.Managed is UnityEngine.UI.Graphic gr && Objects.Get(gr.canvasRenderer) is NCanvasRenderer cr)
                    {
                        string txt = ""; for (var ty = gr.GetType(); ty != null; ty = ty.BaseType) if (ty.FullName == "TMPro.TMP_Text") { txt = $" tmp='{ty.GetProperty("text")?.GetValue(gr)}'"; break; }
                        Log.Info($"[k144probe] f{frame}:   graphic '{PathOf(g.Transform)}' {gr.GetType().Name} active={g.ActiveInHierarchy} enabled={gr.enabled} color={gr.color} crColor={cr.Color} vtx0={(cr.Col != null && cr.Col.Length > 0 ? cr.Col[0].ToString() : "-")}{txt}");
                    }
        }
    }

    /// <summary>"animtargets &lt;part&gt;": every animator runtime with a bound target on an object whose path contains the part: the animator's path,
    /// its current base-layer state, the target's key, Last (the value it last wrote) and Default.</summary>
    public static void AnimTargets(int frame, string part)
    {
        var art = typeof(Shepherd.Engine.Anim.AnimatorRuntime);
        var all = art.GetField("All", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null) as System.Collections.IDictionary;
        var tf = art.GetField("_targets", All);
        if (all == null || tf == null) { Log.Warn($"[k144probe] f{frame}: animtargets: runtime fields not found"); return; }
        foreach (System.Collections.DictionaryEntry e in all)
        {
            var rt = (Shepherd.Engine.Anim.AnimatorRuntime)e.Value; var owner = (NObj)e.Key;
            if (owner.Destroyed || rt.Owner.Go == null) continue;
            if (tf.GetValue(rt) is not System.Collections.IDictionary targets) continue;
            foreach (System.Collections.DictionaryEntry te in targets)
            {
                if (te.Value is not Shepherd.Engine.Anim.AnimatorRuntime.Target t || t.Owner == null) continue;
                var go = t.Owner as NGameObject ?? (t.Owner as NComponent)?.Go; if (go == null) continue;
                var tp = PathOf(go.Transform);
                if (tp.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
                var cur = rt.Ctrl == null ? null : rt.Current(0); string nm = cur == null ? "-" : rt.Ctrl.Tos.TryGetValue(cur.NameId, out var sn) ? sn : cur.NameId.ToString("x8");
                Log.Info($"[k144probe] f{frame}: animtarget '{tp}' ({t.Owner.GetType().Name}) key={te.Key} last={t.Last} default={t.Default} <- animator '{PathOf(rt.Owner.Go.Transform)}' active={rt.Owner.Go.ActiveInHierarchy} enabled={rt.Owner.Enabled} state={nm}");
            }
        }
    }

    /// <summary>"clonemats": every active renderer record (in a scene) whose first material is a copy (its record's name ends "(Clone)"): path, the
    /// material and record type, shader, keywords, its colour-like and float properties.</summary>
    public static void CloneMats(int frame)
    {
        foreach (var r in Objects.All.OfType<NRenderer>().ToList())
        {
            var go = r.Go;
            if (r.Destroyed || go == null || go.Scene == 0 || !go.ActiveInHierarchy) continue;
            var mats = Impl.RendererIcalls.Shared(r);
            if (mats.Length == 0 || mats[0] == null || Objects.Get(mats[0]) is not { } rec || rec.Name == null || !rec.Name.EndsWith("(Clone)", StringComparison.Ordinal)) continue;
            var nm = rec as NMaterial;
            var props = nm == null ? "(plain record)" : string.Join(" ", nm.P.Where(kv => kv.Value is float or UnityEngine.Color).Select(kv => $"{Impl.ShaderIds.Name(kv.Key) ?? kv.Key.ToString()}={F(kv.Value)}"));
            Log.Info($"[k144probe] f{frame}: clonemat '{PathOf(r.Go.Transform)}' type={r.Managed?.GetType().Name} enabled={F(r.Get("enabled"))} color={F(r.Get("color"))} mpb={(r.Get("__mpb") is Dictionary<int, object> mpb ? string.Join(" ", mpb.Select(kv => $"{Impl.ShaderIds.Name(kv.Key)}={F(kv.Value)}")) : "-")} mat='{rec.Name}' shader='{nm?.ShaderName}' kw=[{(nm == null ? "" : string.Join(",", nm.Keywords))}] {props}");
        }
    }

    /// <summary>"loose": every live object made by Object.Instantiate of a single asset (not a GameObject / component / ScriptableObject) whose record
    /// is a plain one (the copy lost its type's record), by managed type and name.</summary>
    public static void Loose(int frame)
    {
        var by = new Dictionary<string, int>();
        foreach (var n in Objects.All.ToList())
        {
            if (n.Destroyed || n.Managed == null || n.GetType() != typeof(NObj) || n.Name == null || !n.Name.EndsWith("(Clone)", StringComparison.Ordinal)) continue;
            if (n.Managed is UnityEngine.ScriptableObject) continue;
            var k = $"{n.Managed.GetType().Name} '{n.Name}'"; by[k] = by.GetValueOrDefault(k) + 1;
        }
        Log.Info($"[k144probe] f{frame}: loose: {by.Values.Sum()} plain-record copies: " + string.Join(", ", by.OrderByDescending(kv => kv.Value).Select(kv => $"{kv.Key} x{kv.Value}")));
    }

    /// <summary>Verify round: "sharedinst": every live component record holding the "__instMats" mark (a renderer's OWN material copies,
    /// Icalls/RendererIcalls.cs Instances): how many hold a copy (by reference) that another record also holds as its own -- Unity: one owner per
    /// copy, so 0 (Runtime/K144Fixes.cs InstOwn) -- and, of those, the GameObject paths (12 at most) and each shared copy's name.</summary>
    public static void SharedInst(int frame)
    {
        var owner = new Dictionary<object, NComponent>(ReferenceEqualityComparer.Instance);
        int holders = 0, shared = 0, copies = 0; var names = new List<string>();
        foreach (var r in Objects.All.OfType<NComponent>().ToList())
        {
            if (r.Destroyed || r.Props == null || r.Get("__instMats") is not UnityEngine.Material[] a) continue;
            holders++; bool sh = false; string which = null;
            foreach (var m in a)
            {
                if (m is null) continue; copies++;
                if (owner.TryGetValue(m, out var o) && o != r) { sh = true; which ??= Objects.Get(m)?.Name; } else owner[m] = r;
            }
            if (sh) { shared++; if (names.Count < 12) names.Add($"'{(r.Go == null ? "?" : PathOf(r.Go.Transform))}' active={r.Go?.ActiveInHierarchy} copy '{which}'"); }
        }
        Log.Info($"[k144probe] f{frame}: sharedinst: {holders} record(s) hold their own material copies ({copies} copies); {shared} hold a copy another record holds as its own" + (names.Count > 0 ? ": " + string.Join(", ", names) : ""));
    }

    public static void Sel(int frame, string part)
    {
        int n = 0;
        foreach (var c in Objects.All.OfType<NBehaviour>().ToList())
        {
            if (c.Destroyed || c.Go == null || c.Managed is not UnityEngine.UI.Selectable s) continue;
            var path = PathOf(c.Go.Transform);
            if (path.IndexOf(part, StringComparison.OrdinalIgnoreCase) < 0) continue;
            n++;
            var st = typeof(UnityEngine.UI.Selectable);
            object Fld(Type t, object o, string name) { try { return t.GetField(name, All)?.GetValue(o); } catch (Exception e) { return "!" + e.GetType().Name; } }
            object Prop(Type t, object o, string name) { try { return t.GetProperty(name, All)?.GetValue(o); } catch (Exception e) { return "!" + e.GetType().Name; } }
            var cb = s.colors;
            string Gr(UnityEngine.UI.Graphic g)
            {
                if (g == null) return "null";
                var cr = Objects.Get(g.canvasRenderer) as NCanvasRenderer;
                string tmp = "";
                for (var ty = g.GetType(); ty != null; ty = ty.BaseType)
                    if (ty.FullName == "TMPro.TMP_Text")
                    {
                        var txt = Prop(ty, g, "text") as string ?? "";
                        tmp = $" tmp='{(txt.Length > 24 ? txt[..24] : txt)}' vtx0={(cr?.Col != null && cr.Col.Length > 0 ? cr.Col[0].ToString() : "-")} fontMat={F(Prop(ty, g, "fontSharedMaterial"))}";
                        break;
                    }
                return $"<{g.GetType().Name} '{(cr?.Go != null ? PathOf(cr.Go.Transform) : g.name)}' active={cr?.Go?.ActiveInHierarchy} color={g.color} crColor={(cr == null ? "-" : cr.Color.ToString())} enabled={g.enabled}{tmp}>";
            }
            var tg = new List<string> { "target=" + Gr(s.targetGraphic) };
            for (var ty = s.GetType(); ty != null && ty != st; ty = ty.BaseType)
                if (Fld(ty, s, "_targetGraphics") is UnityEngine.UI.MaskableGraphic[] arr)
                    for (int i = 0; i < arr.Length; i++) tg.Add($"_targetGraphics[{i}]=" + Gr(arr[i]));
            Log.Info($"[k144probe] f{frame}: sel '{path}' type={s.GetType().Name} active={c.Go.ActiveInHierarchy} enabled={c.Enabled} m_Interactable={F(Fld(st, s, "m_Interactable"))} " +
                     $"groupsAllow={F(Fld(st, s, "m_GroupsAllowInteraction"))} state={F(Prop(st, s, "currentSelectionState"))} hasSelection={F(Prop(st, s, "hasSelection"))} " +
                     $"transition={s.transition} normal={cb.normalColor} highlighted={cb.highlightedColor} pressed={cb.pressedColor} selected={cb.selectedColor} disabled={cb.disabledColor} mult={cb.colorMultiplier} fade={cb.fadeDuration} " +
                     string.Join(" ", tg));
        }
        Log.Info($"[k144probe] f{frame}: sel '{part}': {n} selectable(s)");
    }
}
#endif
