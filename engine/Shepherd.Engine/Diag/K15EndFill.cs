namespace Shepherd.Engine.Diag;

/// <summary>Kit 15 memdive, TEST ONLY (vita/notes/kit15-memdive.md, "End-of-run reports never run out of memory"): SHEPHERD_K15_ENDFILL=&lt;bytes&gt;
/// fills the GC heap right after the session's end checkpoint and before the end reports, so the reports run at the cap however short the
/// run was. Blocks of 1 MiB, then half that, ... down to &lt;bytes&gt; (at least 16), each size until the runtime refuses it; every block is kept
/// until the process ends. 65536 = the large-object space and the free sections are gone but small allocations still work (the state
/// the device run ended in: a 1 MiB request refused) -- but the large-object sections keep free runs just under 64 KiB, where an 8 KB or
/// 26 KB object still fits; 8192 = no free run of 8 KiB is left either, so NO large object (over sgen's 8,000-byte limit) can be made while
/// small ones still can (the strict form of "a report never makes a large object"); 16 = to the brim (then a report can only say that it was
/// not made). ",probe" after the number (verify round): Boot then asks for ONE large object (a 4,096-character string, the size of kit 14.4's
/// frame-table pieces) inside a guarded end report of its own -- the negative control (the fill state refuses what kit 14.4's reports asked
/// for) and the "[k15] end report NOT MADE" path run on the Vita runtime. Unset: nothing. Never set in a kit's env files.</summary>
[ProfileOnly]
public static class K15EndFill
{
    static object[] _keep; static bool _probe;
    public static void Run()
    {
        var v = Environment.GetEnvironmentVariable("SHEPHERD_K15_ENDFILL");
        if (string.IsNullOrEmpty(v)) return;
        int c = v.IndexOf(','); _probe = c > 0 && v.Substring(c + 1) == "probe"; if (c > 0) v = v.Substring(0, c);
        if (!int.TryParse(v, out int min)) return;
        min = Math.Max(16, min);
        _keep = new object[1 << 18]; int n = 0; long bytes = 0; int refusals = 0;
        for (int size = 1 << 20; size >= min && n < _keep.Length; size >>= 1)
        {
            int tries = 0;
            while (n < _keep.Length)
            {
                try { _keep[n] = new byte[size - 16]; n++; bytes += size; tries = 0; }
                catch (OutOfMemoryException) { refusals++; if (++tries >= 2) break; }   // (twice: the first refusal collects)
            }
        }
        try { Log.Info($"[k15] TEST end fill (SHEPHERD_K15_ENDFILL={min}): {bytes / 1048576.0:F1} MiB in {n:N0} blocks kept, {refusals} refusal(s) on the way; the end reports run now, at the cap"); }
        catch (OutOfMemoryException) { }
    }
    /// <summary>",probe": one large object asked for (Boot calls this inside a guarded end report). Made = the fill left room for it: said so.</summary>
    public static void Probe()
    {
        if (!_probe) return;
        var s = new string('p', 4096);
        Log.Info("[k15] TEST probe: a large object (" + s.Length + " characters) WAS made -- the fill left a free run for it; this run does not show the reports at a full large-object space");
    }
}
