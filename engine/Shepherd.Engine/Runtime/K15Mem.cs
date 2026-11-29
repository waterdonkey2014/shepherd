namespace Shepherd.Engine.Runtime;

/// <summary>Kit 15 track mem (vita/notes/kit15-mem.md): the track's end line. Master switch SHEPHERD_K15_MEM=0 = every kit 15 mem row off (each row
/// reads it next to its own switch).</summary>
public static class K15Mem
{
    public static readonly bool Master = (Environment.GetEnvironmentVariable("SHEPHERD_K15_MEM") ?? "").Trim() != "0";

    public static string Summary() =>
        $"[k15 mem] the loading holds: black draws on a black cover {(Render.BlackFrame.BlackOnBlack ? $"not counted as drawn on top ({Render.BlackFrame.BlackOnTopTotal:N0} over the run)" : "counted as drawn on top (SHEPHERD_K15_COVERBLACK=0 or SHEPHERD_K15_MEM=0: kit 14.4)")}; " +
        $"one cleanup per loading hold: {(Impl.BundleIcalls.K15OneHoldOn ? $"{BlackFrameGc.K15Skipped} covered scene change(s) ran none ({BlackFrameGc.K15SkippedHeldMiB:F1} MiB of growth left to the next collection)" : "off (SHEPHERD_K15_ONEHOLD=0, SHEPHERD_K15_MEM=0, SHEPHERD_K13_GC_ONEHOLD=1 or no covered scene-change cleanups)")}";
}
