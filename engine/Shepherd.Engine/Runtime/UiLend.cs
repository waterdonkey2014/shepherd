namespace Shepherd.Engine.Runtime;

/// <summary>A canvas renderer keeps the mesh's own channel arrays instead of a clone of each.
/// <para><c>SHEPHERD_K151_UISHARE</c> (default ON; <c>=0</c>: every SetMesh clones, as before). CanvasRenderer.SetMesh takes a snapshot of
/// the mesh's positions, colours, uv and tangents. A clone is one way to keep a snapshot; the other is to keep the mesh's array and make sure
/// the mesh never writes that array again. With the row on, a channel SetMesh would have cloned is handed over as it is and marked lent on
/// the mesh record (<see cref="Native.NMesh.Lent"/>); the mesh's next write to a lent channel goes to a new array (the only in-place writer
/// of a mesh's channel arrays is the channel setter's reuse of an array of the same length, which now skips a lent one; the mark is cleared
/// only once the new array is stored) and Clear forgets the mark with the arrays. The renderer's arrays were already never written in place.
/// So the renderer holds exactly the bytes the clone held, for exactly as long; a text or an image set once keeps one copy of its vertices
/// where it kept two, and SetMesh no longer allocates the clones. A channel whose incoming bytes equal the renderer's current array keeps
/// that array, as before (the text-mesh cache's rule, <see cref="Render.K12Ui.TextCache"/>: the row rides that path and is inert without
/// it) -- and the mesh, if it holds those bytes in an array of its own, takes the renderer's array (lent) and lets its own go. A write of
/// exactly the bits a lent array already holds stores nothing (a mesh sent again unchanged makes no new array). Indices and the second uv
/// set are copied as before.</para>
/// <para>Allocation accounting (the end line): the clones not made (<see cref="LentBytes"/>) minus the new arrays that writes to a lent
/// channel made where the clone path would have written in place (<see cref="RewriteBytes"/>: the same length) is exactly the channel
/// element bytes the clone path allocated and this path did not, over the run (array headers not counted).</para></summary>
[ProfileOnly]
public static class UiLend
{
    public static readonly bool Share = Environment.GetEnvironmentVariable("SHEPHERD_K151_UISHARE") != "0";
    /// <summary>Switched on AND reached: the row acts only inside SetMesh's text-mesh cache path.</summary>
    public static readonly bool Active = Share && Render.K12Ui.TextCache;
    /// <summary>Channel arrays handed over instead of cloned and their element bytes; writes to a lent channel that took a new array, and the
    /// element bytes of those where the clone path would have reused the array in place (the same length); writes of the bits a lent array
    /// already held (nothing stored); channels where the mesh took the renderer's array of the same bits.</summary>
    public static long Lent, LentBytes, Rewrites, RewriteBytes, SameWrites, Adopted;
    public const byte Pos = 1, Col = 2, Uv0 = 4, Tan = 8;

#if !SHEPHERD_EBOOT
    // ---- the check arm and its negative control (Mac only; never in an eboot) ----
    /// <summary>SHEPHERD_K151_UISHARE=check: every array handed over is remembered with a hash of its bytes and hashed again after every
    /// frame for as long as anything holds it: a lent array whose bytes changed is a snapshot the clone would not have changed with.
    /// =negctl (TEST ONLY): the same check with the lent mark never set, so the channel setter writes handed-over arrays in place.</summary>
    public static readonly bool Check = Share && Environment.GetEnvironmentVariable("SHEPHERD_K151_UISHARE") is "check" or "negctl";
    public static readonly bool NegCtl = Share && Environment.GetEnvironmentVariable("SHEPHERD_K151_UISHARE") == "negctl";
    static readonly List<(WeakReference<Array> a, ulong h)> Watch = new();
    public static long Checked, Changed; static int _firstChanged = -1;
    static ulong Hash(Array a)
    {
        ReadOnlySpan<byte> b = a switch
        {
            UnityEngine.Vector3[] v => System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan()),
            UnityEngine.Vector4[] v => System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan()),
            UnityEngine.Color32[] v => System.Runtime.InteropServices.MemoryMarshal.AsBytes(v.AsSpan()),
            _ => default
        };
        ulong h = 14695981039346656037UL; foreach (var x in b) { h ^= x; h *= 1099511628211UL; } return h;
    }
    public static void Lend(Array a) { if (Check) Watch.Add((new WeakReference<Array>(a), Hash(a))); }
    public static void After(int frame)
    {
        if (!Check) return;
        int w = 0;
        for (int i = 0; i < Watch.Count; i++)
        {
            var (r, h) = Watch[i];
            if (!r.TryGetTarget(out var a)) continue;
            Checked++;
            if (Hash(a) != h) { Changed++; if (_firstChanged < 0) { _firstChanged = frame; Log.Info($"[k151] CHECK: a lent {a.GetType().GetElementType().Name}[{a.Length}] changed after it was handed over (first seen f{frame})"); } continue; }   // (reported once, then dropped)
            Watch[w++] = Watch[i];
        }
        Watch.RemoveRange(w, Watch.Count - w);
    }
    static string CheckLine() => !Check ? "" : $"; CHECK{(NegCtl ? " (NEGATIVE CONTROL: no lent marks)" : "")}: {Checked:N0} lent-array checks, {Changed:N0} arrays changed after they were handed over{(Changed > 0 ? $" (first f{_firstChanged})" : "")}";
#else
    public const bool NegCtl = false;
    static string CheckLine() => "";
#endif

    /// <summary>The start line. "ON" only when the row is switched on AND its path is reached; switched on with the text-mesh cache off it
    /// says INERT (every SetMesh clones, the end line is absent).</summary>
    public static string Describe() => "[k151] canvas renderers keep the mesh's channel arrays " +
        (!Share ? "off (SHEPHERD_K151_UISHARE=0)"
         : Active ? "ON (SHEPHERD_K151_UISHARE=0 = a clone per channel)"
         : "INERT: switched on, but the text-mesh cache path it rides is off (SHEPHERD_K12_MENUSA=0 or SHEPHERD_K12_TEXTCACHE not 1): every SetMesh clones");
    static string MiB(long b) => (b / 1048576.0).ToString("F1");
    public static string Summary() => !Active ? null :
        $"[k151] canvas renderers: {Lent:N0} channel arrays kept instead of cloned ({MiB(LentBytes)} MiB of clones not made), {Rewrites:N0} later writes to a lent channel went to a new array ({MiB(RewriteBytes)} MiB of them where the clone path wrote in place): net {MiB(LentBytes - RewriteBytes)} MiB less allocated over the run (channel element bytes); {SameWrites:N0} writes of the bits a lent array already held (nothing stored), {Adopted:N0} times a mesh took the renderer's array of the same bits" + CheckLine();
}
