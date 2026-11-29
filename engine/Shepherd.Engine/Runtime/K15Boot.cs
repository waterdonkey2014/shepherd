using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 15 boot, row "Boot work during the logos" (vita/notes/kit15-boot.md; the host half: vita/shepherd/k15_boot.inc.c). On a launcher build
/// in kit 14.3's overlap the runtime no longer parks at Main's door: the engine's boot (its log, the switches' lines, the icall registry) runs behind
/// the launcher's logos up to <see cref="GlGate"/> (Boot.Run, right after the registry: before any mode touches the GL backend and before the boot's
/// questions to the host about its loading screen). On the way, <see cref="Checkpoint"/> stops the engine when the host asks (its hold word: set once
/// both clips have ended, cleared once vitaGL's init has returned) -- the host then measures, releases the launcher and brings vitaGL up with this
/// thread stopped, as kit 14.4 did. Everywhere else (the Mac, every other app, SHEPHERD_K15_LOGOS=0) the host hands back no hold word: every call
/// here is one field test. Touches no other engine class (the engine's static constructors run in kit 14.4's order in both arms).</summary>
[ProfileOnly]
public static unsafe class K15Boot
{
    static int* _hold;
    /// <summary>Boot.Run, first statement: the host's hold word (null = off).</summary>
    public static void Init()
    {
        if (Environment.GetEnvironmentVariable("SHEPHERD_VITA_HOST") != "1") return;
        try { _hold = (int*)shepherd_vita_k15b(0, 0); } catch (Exception) { _hold = null; }   // (a host without the export: off)
        if (_hold != null) NegCtl = Environment.GetEnvironmentVariable("SHEPHERD_K15_LOGOS_TEST_NEGCTL") == "1";
    }
    /// <summary>This start runs the engine's boot behind the logos (Boot.Run defers the loading screen's two lines past <see cref="GlGate"/>).</summary>
    public static bool On => _hold != null;
    /// <summary>TEST ONLY, the gates' negative control (the review's finding 4; <c>SHEPHERD_K15_LOGOS_TEST_NEGCTL=1</c>, read only when the row is on):
    /// Boot.Run asks the loading screen's two questions BEFORE <see cref="GlGate"/>, as if the row had not moved them -- before vitaGL the host answers
    /// "no boot screen" and the engine plays the game's own splash; the VLX records must then differ from the OFF arm's.</summary>
    public static bool NegCtl { get; private set; }
    /// <summary>A place between the boot's steps where the engine may stop: the host's hold asks for checkpoint <paramref name="id"/> or an earlier one.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static void Checkpoint(int id)
    {
        int* h = _hold;
        if (h == null) return;
        int v = Volatile.Read(ref *h);
        if (v != 0 && id >= v - 1) Stop(id);
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Stop(int id)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        shepherd_vita_k15b(1, id);
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        if (ms >= 1 && id >= 3) { _stopMs += ms; _stopId = id; }   // (the review's finding 5: only the registry's own checkpoints 3-9 -- 1 and 2 lie before its clock starts)
    }
    static double _stopMs; static int _stopId = -1;
    /// <summary>The icall registry's line: the time the engine stood at a checkpoint inside it (its checkpoints 3-9 only; counted in the part the checkpoint
    /// lies in) -- "" when none.</summary>
    public static string StopNote() => _stopMs < 1 ? "" : "; of it " + _stopMs.ToString("F0") + " ms stopped at kit 15 boot's checkpoint " + _stopId.ToString() + " while vitaGL came up";
    /// <summary>IcallManifest.ContentHashFile's per-piece call while the registry hashes icalls.json (checkpoint 4).</summary>
    public static void ManifestPiece() => Checkpoint(4);
    /// <summary>Boot.Run after the icall registry: waits until vitaGL and the boot screen are up (kit 14.3's gate, opened where it always was).</summary>
    public static void GlGate() { if (_hold != null) shepherd_vita_k15b(2, 99); }
    [DllImport("__Internal")] static extern IntPtr shepherd_vita_k15b(int op, int arg);
}
