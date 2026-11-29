using UnityEngine;
using UnityEngine.UI;
using Shepherd.Engine.Native;

namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.3 ui (SHEPHERD_K143_SETTINGS, default on; =0 = kit 14.2): the engine's own work inside a Settings open made cheaper, the
/// result unchanged. The PS Vita tab's build (VitaToggles.K12MenuStart) found two things by asking for EVERY component of the menu's
/// hierarchy as an array -- GetComponentsInChildren&lt;MonoBehaviour&gt;(true) for the tab navigator, GetComponentsInChildren&lt;Image&gt;(true)
/// for the title's two divider flourishes -- i.e. one array element written by reflection per behaviour of a ~2,800-object menu, then
/// scanned. Here the same hierarchy is walked in the same order GetComponentsInChildren collects it (Lifecycle.Walk: the object, then
/// each child's subtree in order; each object's components in order; destroyed ones left out) and the walk stops at the matches: the
/// first behaviour whose type is named so; the first Image whose sprite is named TileDivider_Left and the first named
/// TileDivider_Right (the old loop kept the first of each with ??= and read every image's sprite to the end).</summary>
[ProfileOnly]
public static class K143Settings
{
    /// <summary>SHEPHERD_K143_UI=0: every kit 14.3 ui row off (= kit 14.2): the late-binding atlases, these walks, the first-use timer.</summary>
    public static readonly bool Master = Environment.GetEnvironmentVariable("SHEPHERD_K143_UI") != "0";
    public static readonly bool On = Master && Environment.GetEnvironmentVariable("SHEPHERD_K143_SETTINGS") != "0";

    /// <summary>The first live MonoBehaviour under (and on) <paramref name="root"/> whose runtime type's Name is <paramref name="typeName"/>.</summary>
    public static Component FirstNamed(Component root, string typeName)
    {
        var g = Objects.Get(root) is NComponent rc ? rc.Go : null;
        return g == null ? null : Find(g, typeName);
        static Component Find(NGameObject go, string name)
        {
            var cs = go.Components;
            for (int i = 0; i < cs.Count; i++) { var c = cs[i]; if (!c.Destroyed && c.Managed is MonoBehaviour mb && mb.GetType().Name == name) return mb; }
            var ch = go.Transform.Children;
            for (int i = 0; i < ch.Count; i++) if (Find(ch[i].Go, name) is { } r) return r;
            return null;
        }
    }

    /// <summary>The first Image (in GetComponentsInChildren order) whose sprite is named TileDivider_Left, and the first TileDivider_Right.</summary>
    public static void Ornaments(Component root, out Transform left, out Transform right)
    {
        Transform l = null, r = null;
        if (Objects.Get(root) is NComponent rc && rc.Go != null) Walk(rc.Go);
        left = l; right = r;
        bool Walk(NGameObject go)
        {
            var cs = go.Components;
            for (int i = 0; i < cs.Count; i++)
            {
                var c = cs[i];
                if (c.Destroyed || c.Managed is not Image im || im == null) continue;
                var sp = im.sprite; if (sp == null) continue;
                var n = sp.name;
                if (n == "TileDivider_Left") l ??= im.transform; else if (n == "TileDivider_Right") r ??= im.transform;
                if (l != null && r != null) return true;
            }
            var ch = go.Transform.Children;
            for (int i = 0; i < ch.Count; i++) if (Walk(ch[i].Go)) return true;
            return false;
        }
    }
}
