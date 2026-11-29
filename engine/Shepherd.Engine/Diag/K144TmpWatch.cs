#if !SHEPHERD_EBOOT   // a Mac measurement tool, never in an eboot
using System.Reflection;
using Shepherd.Engine.Native;
namespace Shepherd.Engine.Diag;

/// <summary>Kit 14.4 mem, row (c) (vita/notes/kit14-4-mem.md; Mac only): an OutOfMemoryException under VLX (the run and frame are in the
/// note) was TextMeshProUGUI.SetArraySizes growing a text's TMP_CharacterInfo[] (TMP_TextInfo.Resize, block-allocated).
/// SHEPHERD_K144_TMPWATCH=&lt;from&gt;-&lt;to&gt;: in that frame window, every live TMP_Text's character array length is
/// watched (the components re-listed every 25 frames); each growth to 256 elements or more (SHEPHERD_K144_TMPWATCH_MIN=<n>: n) is logged once per new length with the frame, the
/// component's GameObject path, the text's length and the array's 32-bit size (DERIVED: 16 + 356 B an element, the census's element size).</summary>
[ProfileOnly]
public static class K144TmpWatch
{
    static readonly (int From, int To) Win = Parse(Environment.GetEnvironmentVariable("SHEPHERD_K144_TMPWATCH"));
    static (int, int) Parse(string s)
    {
        if (string.IsNullOrEmpty(s)) return (-1, -1);
        var p = s.Split('-'); return p.Length == 2 && int.TryParse(p[0], out var a) && int.TryParse(p[1], out var b) ? (a, b) : (-1, -1);
    }
    static readonly List<(NObj n, object tmp)> Items = new();
    static readonly Dictionary<object, int> Max = new(ReferenceEqualityComparer.Instance);
    static PropertyInfo _textInfo, _text; static FieldInfo _chars;
    static int _logged;
    static readonly int MinLen = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K144_TMPWATCH_MIN"), out var m) ? m : 256;   // (23: every large object)

    public static void After(int frame)
    {
        if (Win.From < 0 || frame < Win.From || frame > Win.To) return;
        try { Run(frame); } catch (Exception e) { Log.Info($"[k144] tmp watch failed: {e.GetType().Name} {e.Message}"); }
    }
    static bool IsTmp(Type t) { for (; t != null; t = t.BaseType) if (t.FullName == "TMPro.TMP_Text") return true; return false; }
    static void Run(int frame)
    {
        if ((frame - Win.From) % 25 == 0)
        {
            Items.Clear();
            foreach (var n in Objects.ById.Values)
                if (!n.Destroyed && n.Managed is { } m && IsTmp(m.GetType())) Items.Add((n, m));
            if (frame == Win.From) Log.Info($"[k144] tmp watch from f{frame}: {Items.Count} live TMP texts");
        }
        foreach (var (n, m) in Items)
        {
            if (n.Destroyed) continue;
            _textInfo ??= m.GetType().GetProperty("textInfo"); _text ??= m.GetType().GetProperty("text");
            var ti = _textInfo?.GetValue(m); if (ti == null) continue;
            _chars ??= ti.GetType().GetField("characterInfo");
            int len = (_chars?.GetValue(ti) as Array)?.Length ?? 0;
            Max.TryGetValue(m, out var old);
            if (len <= old) continue;
            Max[m] = len;
            if (len < MinLen || _logged >= 200) continue;
            _logged++;
            string path = Path((n as NComponent)?.Go);
            string txt = _text?.GetValue(m) as string;
            Log.Info($"[k144] tmp watch f{frame}: '{path}' TMP_CharacterInfo[] {old} -> {len} elements ({16 + 356L * len:N0} B on the Vita, DERIVED; a large object from 23 elements), text {txt?.Length ?? -1} chars");
        }
    }
    static string Path(NGameObject g)
    {
        if (g == null) return "?";
        var parts = new List<string>();
        for (var t = g.Transform; t != null && parts.Count < 8; t = t.Parent) parts.Add(t.Go?.Name ?? "?");
        parts.Reverse(); return string.Join("/", parts);
    }
}
#endif
