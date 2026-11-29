// Kit 15 route (vita/notes/kit15-route.md): the order of Awake / OnEnable inside ONE activation, Unity's player as the model. Each case
// builds a random hierarchy of up to 7 GameObjects under an inactive holder (so nothing wakes while it is built), each object with 1-3
// probe scripts drawn from six types with execution orders -5, -2, 0, 0, +3 and +200 ([DefaultExecutionOrder]), some scripts disabled,
// some child objects inactive, and then wakes it in ONE of three ways:
//   act   SetActive(true) on the (inactive) root, taken out of the holder first
//   inst  Instantiate of the root while it sits active under the inactive holder (a prefab's shape: active itself, not in hierarchy)
//   par   SetParent(null) of the root (active itself) out of the inactive holder
// and writes every callback in the order it came: "A <object>.<script id>" (Awake), "E ..." (OnEnable), "D ..." (OnDisable), then the
// end state of every script (awoken, enabled-called). Suites:
//   life-order   no script does anything in its callbacks: the plain order (execution order, the order among equal orders)
//   life-deact   one script's Awake deactivates its own object, its first child or its parent, or disables a sibling script; after the
//                activation every object it deactivated is activated again (a deferred Awake shows there)
//   life-phys    some objects carry a 2D box collider at their own place; one script's Awake asks Physics2D.OverlapPointAll at every
//                collider's place: does a collider of the same activation already exist for a script's Awake (built-in components first)?
//   life-ties    every object made first, then the scripts added in a shuffled order, most of one execution order: the order among
//                EQUAL orders against creation order, hierarchy order and instance ids (whose ranks are written too)
// The oracle player also wakes probe hierarchies LOADED from a scene file (vita/tests/oracle: OracleBuild's LifeScene, OracleMain
// -lifescene 1 -> life-scene.tsv; Unity side only: this engine does not read that player's scene format).
// Both sides run the same source; Shepherd's engine must write the same lines. C# 9 / .NET Standard 2.1 (Unity 2022.3's compiler).
using System;
using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace ShepherdOracle
{
    public static class LifeLog
    {
        public static bool On;
        public static readonly List<string> Lines = new List<string>();
        /// <summary>id ("object.script") -> what that script does in its Awake (cleared per case).</summary>
        public static readonly Dictionary<string, string> Act = new Dictionary<string, string>();
        public static readonly List<GameObject> Reactivate = new List<GameObject>();
        public static readonly List<Vector2> Points = new List<Vector2>();
        public static readonly List<string> PointNames = new List<string>();
        public static string Strip(string n) => n != null && n.EndsWith("(Clone)", StringComparison.Ordinal) ? n.Substring(0, n.Length - 7) : n;
    }

    public static class ProbesLifecycle
    {
        public static void Register() { Suites.All["life-order"] = (r, o) => Case(r, o, 0); Suites.All["life-deact"] = (r, o) => Case(r, o, 1); Suites.All["life-phys"] = (r, o) => Case(r, o, 2); Suites.All["life-ties"] = (r, o) => Case(r, o, 3); }

        static readonly string[] Letters = { "m5", "m2", "za", "zb", "p3", "p200" };
        static LifeProbe Add(GameObject g, int k)
        {
            switch (k)
            {
                case 0: return g.AddComponent<LifeProbeM5>();
                case 1: return g.AddComponent<LifeProbeM2>();
                case 2: return g.AddComponent<LifeProbeZa>();
                case 3: return g.AddComponent<LifeProbeZb>();
                case 4: return g.AddComponent<LifeProbeP3>();
                default: return g.AddComponent<LifeProbeP200>();
            }
        }

        /// <summary>kind 0 life-order, 1 life-deact, 2 life-phys, 3 life-ties (every object made first, then the scripts added in a shuffled order:
        /// the order among EQUAL execution orders against creation order, hierarchy order and instance ids).</summary>
        static void Case(Rng r, Out o, int kind)
        {
            LifeLog.Lines.Clear(); LifeLog.Act.Clear(); LifeLog.Reactivate.Clear(); LifeLog.Points.Clear(); LifeLog.PointNames.Clear(); LifeLog.On = false;
            var holder = new GameObject("holder"); holder.SetActive(false);
            var objs = new List<GameObject>(); var probes = new List<LifeProbe>(); GameObject woke = null;
            try
            {
                int n = kind == 3 ? 2 + r.Int(6) : 1 + r.Int(7);
                var spec = new StringBuilder();
                if (kind == 3)
                {
                    for (int i = 0; i < n; i++)
                    {
                        var g = new GameObject("o" + i); int parent = i == 0 ? -1 : r.Int(i);
                        g.transform.SetParent(i == 0 ? holder.transform : objs[parent].transform, false); objs.Add(g);
                        spec.Append("o").Append(i).Append("<").Append(parent < 0 ? "-" : "o" + parent).Append(";");
                    }
                    var adds = new List<int>(); for (int i = 0; i < n; i++) { int ns = 1 + r.Int(3); for (int k = 0; k < ns; k++) adds.Add(i); }
                    for (int i = adds.Count - 1; i > 0; i--) { int j = r.Int(i + 1); int t0 = adds[i]; adds[i] = adds[j]; adds[j] = t0; }
                    var per = new int[n]; int[] tieTypes = { 0, 2, 2, 3, 3 };
                    spec.Append(" adds:");
                    foreach (var i in adds)
                    {
                        int t = tieTypes[r.Int(tieTypes.Length)]; var p = Add(objs[i], t); p.Id = per[i]++ + Letters[t]; probes.Add(p);
                        spec.Append(" o").Append(i).Append('.').Append(p.Id);
                    }
                }
                for (int i = 0; i < (kind == 3 ? 0 : n); i++)
                {
                    var g = new GameObject("o" + i);
                    int parent = i == 0 ? -1 : r.Int(i);
                    g.transform.SetParent(i == 0 ? holder.transform : objs[parent].transform, false);
                    if (i > 0 && r.Chance(10)) g.SetActive(false);
                    objs.Add(g);
                    spec.Append("o").Append(i).Append("<").Append(parent < 0 ? "-" : "o" + parent).Append(g.activeSelf ? "" : " inactive").Append(":");
                    int ns = 1 + r.Int(3);
                    for (int k = 0; k < ns; k++)
                    {
                        int t = r.Int(Letters.Length); var p = Add(g, t); p.Id = k + Letters[t];
                        if (r.Chance(15)) { p.enabled = false; spec.Append(" ").Append(p.Id).Append("(off)"); } else spec.Append(" ").Append(p.Id);
                        probes.Add(p);
                    }
                    if (kind == 2 && r.Chance(50))
                    {
                        var pos = new Vector2(i * 4f, 0f); g.transform.position = new Vector3(pos.x, pos.y, 0f);
                        var bc = g.AddComponent<BoxCollider2D>(); bc.size = new Vector2(1f, 1f);
                        LifeLog.Points.Add(pos); LifeLog.PointNames.Add(g.name); spec.Append(" box");
                    }
                    else if (kind == 2) g.transform.position = new Vector3(i * 4f, 0f, 0f);
                    spec.Append(";");
                }
                if (kind == 1 && probes.Count > 0)
                {
                    var p = probes[r.Int(probes.Count)]; string[] acts = { "self", "child", "parent", "sib" }; var a = acts[r.Int(acts.Length)];
                    LifeLog.Act[p.gameObject.name + "." + p.Id] = a; spec.Append(" act ").Append(p.gameObject.name).Append('.').Append(p.Id).Append('=').Append(a);
                }
                if (kind == 2 && probes.Count > 0)
                {
                    var p = probes[r.Int(probes.Count)];
                    LifeLog.Act[p.gameObject.name + "." + p.Id] = "overlap"; spec.Append(" overlap at ").Append(p.gameObject.name).Append('.').Append(p.Id);
                }
                int mode = r.Int(3);
                o.S("build", spec.ToString());
                o.S("mode", mode == 0 ? "act" : mode == 1 ? "inst" : "par");
                var root = objs[0];
                LifeLog.On = true;
                if (mode == 0) { root.SetActive(false); root.transform.SetParent(null, false); LifeLog.Lines.Add("-- activate"); root.SetActive(true); woke = root; }
                else if (mode == 1) { LifeLog.Lines.Add("-- instantiate"); woke = UnityEngine.Object.Instantiate(root); }
                else { LifeLog.Lines.Add("-- reparent"); root.transform.SetParent(null, false); woke = root; }
                if (LifeLog.Reactivate.Count > 0)
                {
                    LifeLog.Lines.Add("-- reactivate");
                    var again = new List<GameObject>(LifeLog.Reactivate); LifeLog.Reactivate.Clear();
                    foreach (var g in again) if (g != null) { LifeLog.Lines.Add("  " + LifeLog.Strip(g.name) + ".SetActive(true)"); g.SetActive(true); }
                }
                LifeLog.On = false;
                o.S("seq", string.Join(" | ", LifeLog.Lines));
                var st = new StringBuilder();
                foreach (var p in woke.GetComponentsInChildren<LifeProbe>(true))
                    st.Append(LifeLog.Strip(p.gameObject.name)).Append('.').Append(p.Id).Append('=').Append(p.Woke ? "a" : "-").Append(p.EnabledCalled ? "e" : "-").Append(' ');
                o.S("state", st.ToString());
                if (kind == 3)
                {   // the instance ids' order (ranks only: the values differ between runtimes): scripts and objects of the woken hierarchy
                    var ps = new List<LifeProbe>(woke.GetComponentsInChildren<LifeProbe>(true)); ps.Sort((x, y) => x.GetInstanceID().CompareTo(y.GetInstanceID()));
                    var ids = new StringBuilder(); foreach (var p in ps) ids.Append(LifeLog.Strip(p.gameObject.name)).Append('.').Append(p.Id).Append(p.GetInstanceID() < 0 ? "(-) " : "(+) ");
                    o.S("ids", ids.ToString());
                    var gs = new List<Transform>(woke.GetComponentsInChildren<Transform>(true)); gs.Sort((x, y) => x.gameObject.GetInstanceID().CompareTo(y.gameObject.GetInstanceID()));
                    var gids = new StringBuilder(); foreach (var t in gs) gids.Append(LifeLog.Strip(t.gameObject.name)).Append(' ');
                    o.S("goids", gids.ToString());
                }
            }
            finally
            {
                LifeLog.On = false;
                if (woke != null && woke != objs[0]) UnityEngine.Object.DestroyImmediate(woke);
                UnityEngine.Object.DestroyImmediate(holder);
                if (objs.Count > 0 && objs[0] != null) UnityEngine.Object.DestroyImmediate(objs[0]);
            }
        }
    }
}
