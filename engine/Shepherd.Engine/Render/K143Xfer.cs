using System.Runtime.InteropServices;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.3 pics (vita/notes/kit14-3-pics.md): DXT copies from an aligned source. On the Vita, vitaGL copies a power-of-two DXT image's
/// blocks into its frame's data pool (reserved with no alignment) and has the GPU's transfer unit swizzle them into the texture; the unit refuses
/// a source that breaks its format's alignment (16 bytes for 16-byte blocks, 8 for 8-byte blocks: kit 14.2's device run, 43 copies per walk) and
/// vitaGL ignores the answer, so the texture keeps what its memory held (zeros: invisible; old blocks: smeared). The host's transfer wrapper
/// (vita/shepherd/k142_pics.c, SHEPHERD_K143_XFERALIGN) moves such a source to an aligned block first. This class is the engine's side:
///
/// - On the Vita GL host (always: three reads of the host's counters -- shepgl_k142_get 1, 22, 23 -- after each DXT upload the engine makes: both
///   pack paths in PackAssets, GlTextures' asset path, the 14.2 self-test's own uploads): when the counters moved during the upload, one line names
///   the asset -- "[k143] xfer f&lt;n&gt;: 'name' ... copied through an aligned GPU block" (or written on the CPU, or REFUSED) -- the first 200; the
///   totals at the end (PackAssets.Report), with a flag when the host counted more than the engine named (a copy made outside these creates).
///   The host knows only the GL texture; this is how a device log names what the owner saw. The host's counters start at 0 with the host, so
///   the first upload is compared with 0 (its own copy is named too).
/// - SHEPHERD_K143_XFERMODEL (test only, any backend but the Vita host -- not compiled into the eboot; off by default): the device's mechanism modelled on the Mac's GL route.
///   vitaGL's rules (DISASSEMBLY, libvitaGL.a 2b0d4ad5...): gpu_alloc_compressed_texture takes the transfer path for DXT1 when both sides are
///   powers of two and the height is at most 2048, for DXT5 when both are powers of two and at most 2048 (0x4ed6, 0x52b8); its source is
///   vgl_reserve_data_pool(image size) (vgl.o 0xaa8): the next bytes of this frame's slice (32 MiB / 3 = 11,184,810 bytes, the device's
///   "10922 KiB a frame"; vglSwapBuffers starts the next slice at its base, gxm.o 0xb84) -- once a reservation passes the slice's end, it and
///   every later one of the frame get blocks of their own, 16-byte aligned. The engine's draws reserve nothing there (every attribute is in a
///   buffer object: custom_shaders.o 0x2b5c), so in Shepherd only these uploads move the pool. "1" / "log": every upload the device would
///   refuse is logged with its name and the totals kept, nothing changed (what 14.3 does on the device: the same bytes); "refuse": such an upload
///   gets zero blocks instead (what 14.2 did on the device in fresh memory), so the Mac's pictures show the device's fault.
/// (Plain fields and loops: no LINQ, no value tuples -- every new generic instantiation is AOT code in the eboot.)</summary>
[ProfileOnly]
public static unsafe class K143Xfer
{
    // ---------------- the Vita host: the asset names of the copies the host moved or saw refused ----------------
    static int _refused, _staged, _cpu, _lines;   // the host's counters at the last read (they start at 0 with the host)
    static bool _read;
    static int _nRefused, _nStaged, _nCpu;
    /// <summary>Right after a DXT upload's create returned (PackAssets' two pack paths, GlTextures, the 14.2 self-test; the MT pipeline's create is a
    /// sync point: the render thread did it and is idle now). Three reads of the host's counters; nothing else unless they moved.</summary>
    public static void After(string name, int w, int h, int unityFormat, int bytes, IntPtr handle)
    {
        if (!ShepGl.On) return;
        int r = K142Pics.Get(1), s = K142Pics.Get(22), c = K142Pics.Get(23);
        if (r < 0) return;   // (no host layer: VLX without the host's transfer object)
        if (s < 0) s = 0; if (c < 0) c = 0;   // (a kit 14.2 host: no kit 14.3 counters)
        _read = true;
        int dr = r - _refused, ds = s - _staged, dc = c - _cpu;
        _refused = r; _staged = s; _cpu = c;
        if (dr <= 0 && ds <= 0 && dc <= 0) return;
        _nRefused += Math.Max(0, dr); _nStaged += Math.Max(0, ds); _nCpu += Math.Max(0, dc);
        if (_lines++ >= 200) return;
        string what = dr > 0 && dc > 0 ? $"its source broke the transfer's alignment rule; the transfer unit REFUSED the copy (refusal #{r}{(ds > 0 ? ", made from an aligned GPU block" : "")}) and the host wrote it on the CPU (#{c}): exact"
                    : dr > 0 ? $"REFUSED by the GPU's transfer unit (refusal #{r}): it draws as what its memory held (the host's 'K143 xfer REFUSED' line says why)"
                    : ds > 0 ? $"its source broke the transfer's alignment rule: copied through an aligned GPU block (#{s})"
                    : $"its source broke the transfer's alignment rule: written on the CPU (#{c}; the host's 'K143 xfer swizzled on the CPU' line says why)";
        Log.Info($"[k143] xfer f{Runtime.Time.FrameCount}: '{name}' DXT{(unityFormat == DxtBlocks.UnityDXT1 ? 1 : 5)} {w}x{h} ({bytes / 1024} KiB, GL texture {(long)handle}): {what}");
    }

#if !SHEPHERD_EBOOT   // (the Mac model is test code: out of the eboot -- AOT code is eboot span)
    // ---------------- SHEPHERD_K143_XFERMODEL: the device's data pool and alignment rule on another backend (test only) ----------------
    static readonly string ModelSpec = (Environment.GetEnvironmentVariable("SHEPHERD_K143_XFERMODEL") ?? "").Trim().ToLowerInvariant();
    /// <summary>0 off, 1 count + name (the bytes unchanged), 2 refuse (zero blocks where the device's unit refuses), 3 trace (as 1 + one line for EVERY upload on
    /// vitaGL's transfer path: the sequence a device frame's reservations are compared with).</summary>
    public static readonly int Model = ShepGl.On ? 0 : ModelSpec is "1" or "log" ? 1 : ModelSpec == "refuse" ? 2 : ModelSpec == "trace" ? 3 : 0;
    /// <summary>The asset a pack upload is for (PackAssets sets it around the create; the create runs while the main thread waits).</summary>
    public static string Pending;
    const long Slice = 33554432L / 3;   // vitaGL's 32 MiB circular pool over 3 display buffers (vgl.o: __aeabi_uidiv, the device's 10922 KiB)
    static long _off;                    // the frame's slice: bytes reserved so far (vitaGL keeps the sum even past the end)
    static int _frameUploads, _swaps;
    static long _nUp, _nPath, _nMis, _nMisBytes, _nOver, _modelLines, _traceLines;
    static byte* _zeros; static int _zeroCap;   // native (never moves): the "refuse" arm's zero blocks
    static bool Pot(int v) => v > 0 && (v & (v - 1)) == 0;

    /// <summary>GlBackend.CompressedUpload, just before glCompressedTexImage2D: the reservation vitaGL would make and the unit's answer. Returns the
    /// blocks to hand over (Model 2 and a refused copy: zeros of the same size).</summary>
    public static byte* ModelUpload(int w, int h, int unityFormat, byte* blocks, int size, uint glName)
    {
        _nUp++;
        int bb = DxtBlocks.BlockBytes(unityFormat);
        bool path = bb == 8 ? Pot(w) && Pot(h) && h <= 2048 : bb == 16 && Pot(w) && Pot(h) && w <= 2048 && h <= 2048;
        if (!path) return blocks;   // (vitaGL swizzles it on the CPU at once: no data pool, no transfer)
        _nPath++; _frameUploads++;
        long at = _off; _off += size;
        if (Model == 3 && _traceLines++ < 4000)
            Log.Info($"[k143] xfertrace f{Runtime.Time.FrameCount} (swap {_swaps}) #{_frameUploads}: '{Pending ?? "?"}' DXT{(bb == 8 ? 1 : 5)} {w}x{h} {size} B, GL name {glName}, data pool offset {at} (+{at % 16}){(_off > Slice ? " PAST THE SLICE (a block of its own)" : "")}");
        if (_off > Slice) { _nOver++; return blocks; }   // a block of its own, 16-byte aligned (gpu_alloc_mapped_aligned_for_cpu(16, size))
        if (at % bb == 0) return blocks;                  // the rule: RAW128 16, RAW64 8 (the slice's base is aligned)
        _nMis++; _nMisBytes += size;
        if (_modelLines++ < 500)
            Log.Info($"[k143] xfermodel f{Runtime.Time.FrameCount} (swap {_swaps}): '{Pending ?? "?"}' DXT{(bb == 8 ? 1 : 5)} {w}x{h} ({size / 1024} KiB, GL name {glName}) at data pool offset {at} (+{at % 16} past 16, its rule {bb}): " +
                     (Model == 2 ? "REFUSED on the device -> zero blocks here (SHEPHERD_K143_XFERMODEL=refuse)" : "the device's unit refuses this copy (kit 14.3 moves it to an aligned block: the same bytes here)"));
        if (Model != 2) return blocks;
        if (_zeroCap < size) { if (_zeros != null) NativeMemory.Free(_zeros); _zeros = (byte*)NativeMemory.AllocZeroed((nuint)size); _zeroCap = size; }
        return _zeros;
    }
    /// <summary>GlBackend.EndFrame (the frame's end: on the Vita the present's vglSwapBuffers follows it; a headless Mac run presents nothing): vitaGL's swap
    /// starts the next slice at its base.</summary>
    public static void ModelSwap() { _off = 0; _frameUploads = 0; _swaps++; }

#endif
    /// <summary>PackAssets.Report (the end): the totals.</summary>
    public static void Report()
    {
        if (ShepGl.On && _read)
        {
            int r = K142Pics.Get(1), s = K142Pics.Get(22), c = K142Pics.Get(23);   // (the host's totals now: a copy after the last upload shows here)
            if (s < 0) s = 0; if (c < 0) c = 0;
            int un = Math.Max(0, r - _nRefused) + Math.Max(0, s - _nStaged) + Math.Max(0, c - _nCpu);
            Log.Info($"[k143] xfer END: DXT uploads the host moved to an aligned GPU block {_nStaged}, wrote on the CPU {_nCpu}, saw REFUSED {_nRefused} (host totals: refused {r}, staged {s}, CPU {c}" +
                     (un > 0 ? $"; {un} NOT NAMED: made outside the engine's DXT creates" : "; every one named") + "; SHEPHERD_K143_XFERALIGN on the host's 'K143 xfer align' line)");
        }
#if !SHEPHERD_EBOOT
        if (Model != 0)
            Log.Info($"[k143] xfermodel END ({(Model == 2 ? "refuse" : Model == 3 ? "trace" : "log")}): {_nUp} compressed uploads, {_nPath} on vitaGL's transfer path, {_nOver} in a block of their own (past the frame's slice), " +
                     $"{_nMis} from a source that breaks the rule ({_nMisBytes / 1048576.0:F1} MiB) over {_swaps} swaps");
#endif
    }
}
