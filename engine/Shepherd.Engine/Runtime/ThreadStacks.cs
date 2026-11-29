namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.3 mem, row (c) (vita/notes/kit14-3-mem.md): the engine's own threads' stack sizes. NOT READY, NOT THE DEFAULT (verify
/// round): by default every thread keeps kit 14.2's size (the render thread 512 KiB, kit #5 / #4's sets 1 MiB; the helpers 128 KiB).
/// <c>SHEPHERD_STACKS=k143</c> = the row's TEST set (never in a kit env): the render thread 128 KiB (2.35x the deepest use measured, 55.7 KiB on
/// the device with real vitaGL / GXM -- a reading with no named cause), the helpers 64 KiB (the runtime's floor; the deepest use measured
/// 6.3 / 11.0 / 7.1 / 5.3 KiB, device and vlx). The host reads SHEPHERD_STACKS once (vita/shepherd/host.c, stacks_set: blanks around the name
/// ignored, an unknown name = the default) and rewrites the environment to the set in force before the engine starts, so this class reads
/// what the host decided. A thread's own knob (e.g. <c>SHEPHERD_RENDER_STACK_KB</c>) wins over any set. Under no host (the Mac) every
/// thread keeps the size it asked for before: Mac threads have guard pages and other bounds.</summary>
[ProfileOnly]
public static class ThreadStacks
{
    static readonly string Set = (Environment.GetEnvironmentVariable("SHEPHERD_STACKS") ?? "").Trim();
    /// <summary>The row's test set (SHEPHERD_STACKS=k143) under the Vita host; false = the sizes before kit 14.3 (the default).</summary>
    public static readonly bool Test = Diag.VitaHost.On && Set == "k143";

    /// <summary>A helper thread's stack (the catalog's early read, the cache writer, the preloader): kit 14.2's 128 KiB; the test set's 64 KiB.</summary>
    public static int Helper => Test ? 64 * 1024 : 128 * 1024;

    /// <summary>The MT render thread's default stack (MtRender; SHEPHERD_RENDER_STACK_KB wins): kit 14.2's 512 KiB (kit #5 / #4: 1 MiB);
    /// the test set's 128 KiB.</summary>
    public static int RenderDefault => Set is "kit5" or "kit4" ? 1 << 20 : Test ? 128 << 10 : 512 << 10;

    /// <summary>One line for the engine's mode lines (VitaMemory), only under the test set (the default prints nothing: kit 14.2's lines).</summary>
    public static string ModeLine() => !Test ? null
        : $"[stacks] the engine's threads: render {RenderDefault / 1024} KiB (SHEPHERD_RENDER_STACK_KB wins), helpers {Helper / 1024} KiB"
          + " (SHEPHERD_STACKS=k143: kit 14.3's TEST set, not ready; the default = kit 14.2's 512 / 128 KiB)";
}
