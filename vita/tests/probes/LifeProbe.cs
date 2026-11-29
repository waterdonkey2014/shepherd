// Kit 15 route: one of the life-* probe suites' scripts (ProbesLifecycle.cs). One class per file, the file named after it: Unity takes a
// script's execution order ([DefaultExecutionOrder]) from the MonoScript of the file that holds the class of the same name.
using System;
using System.Text;
using UnityEngine;

namespace ShepherdOracle
{
    public abstract class LifeProbe : MonoBehaviour
    {
        public string Id;      // "<script index on its object><type letter>", set when it is added (serialised: an Instantiate copies it)
        [NonSerialized] public bool Woke, EnabledCalled;
        string Key => LifeLog.Strip(gameObject.name) + "." + Id;
        void Awake()
        {
            Woke = true; if (!LifeLog.On) return;
            LifeLog.Lines.Add("A " + Key);
            string act;
            if (!LifeLog.Act.TryGetValue(Key, out act)) return;
            switch (act)
            {
                case "self": LifeLog.Lines.Add("  " + Key + " deactivates its object"); LifeLog.Reactivate.Add(gameObject); gameObject.SetActive(false); break;
                case "child":
                    if (transform.childCount > 0) { var c = transform.GetChild(0).gameObject; LifeLog.Lines.Add("  " + Key + " deactivates " + c.name); if (c.activeSelf) LifeLog.Reactivate.Add(c); c.SetActive(false); }
                    break;
                case "parent":
                    if (transform.parent != null && transform.parent.GetComponent<LifeProbe>() != null) { var p = transform.parent.gameObject; LifeLog.Lines.Add("  " + Key + " deactivates " + LifeLog.Strip(p.name)); if (p.activeSelf) LifeLog.Reactivate.Add(p); p.SetActive(false); }
                    break;
                case "sib":
                    foreach (var s in GetComponents<LifeProbe>()) if (s != this && s.enabled) { LifeLog.Lines.Add("  " + Key + " disables " + LifeLog.Strip(s.gameObject.name) + "." + s.Id); s.enabled = false; break; }
                    break;
                case "overlap":
                    {
                        var sb = new StringBuilder("  " + Key + " overlap:");
                        for (int i = 0; i < LifeLog.Points.Count; i++)
                        {
                            var hits = Physics2D.OverlapPointAll(LifeLog.Points[i]);
                            sb.Append(' ').Append(LifeLog.PointNames[i]).Append('=').Append(hits == null ? 0 : hits.Length);
                        }
                        LifeLog.Lines.Add(sb.ToString());
                        break;
                    }
            }
        }
        void OnEnable() { EnabledCalled = true; if (LifeLog.On) LifeLog.Lines.Add("E " + Key); }
        void OnDisable() { EnabledCalled = false; if (LifeLog.On) LifeLog.Lines.Add("D " + Key); }
    }
}
