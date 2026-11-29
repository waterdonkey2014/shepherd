using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Shepherd.Engine.Native;
using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.2 pics (vita/notes/kit14-2-pics.md): the device-only picture faults of kit 14.1 -- textures uploaded in a burst came out scrambled
/// or missing on the Vita, never on the Mac. Most of them map to power-of-two DXT images, which vitaGL does not write on the CPU: it copies the
/// blocks into its frame's data pool and queues a GPU transfer (the host's vita/shepherd/k142_pics.c says how, and fences it). Two test arms, both
/// off by default, both game-neutral:
///
/// SHEPHERD_K142_TEXVERIFY=1 -- every DXT pack upload checked on the device: the blocks read from the pack hashed right after a create that took
/// them (a create that failed -- the RGBA fallback follows -- is not paired with anything), the texture's own memory (vglGetTexDataPointer; CPU
/// reads of video memory) hashed 4 frames later and compared with the blocks laid out in vitaGL's swizzled order (the layout model: power-of-two
/// images; the self-test proves the model first); a re-upload's blocks compared with its first upload's (the same pack image must give the same
/// bytes); at every checkpoint every tracked texture's memory hashed again (anything that wrote it after its upload). A mismatch is logged with the
/// texture's name and, re-read from the pack, the count of wrong / all-zero / unswizzled blocks. Lines "[k142] texverify". NPOT images are not
/// checked: vitaGL swizzles them on the CPU into a power-of-two padded block whose padding it never writes.
///
/// SHEPHERD_K142_PICTEST=1 | &lt;frame&gt;[,quit] -- the self-test (from frame 150 by default): the main target's read-back calibrated first (row
/// order and byte order from three marker squares; no calibration = no screen checks, the memory checks decide), the host's probes (the transfer
/// unit's latency with its source reused at once, sources not 16-byte aligned; sceClibMspace across two threads), then synthetic DXT textures
/// (blocks whose decode is exact on any decoder: endpoint colours 0 / 255 only, endpoint indices only, position-dependent) uploaded through the
/// engine's own path (SceneRenderer.G: the MT pipeline when it is on, native blocks freed right after each call as PackAssets does):
/// - layout: one per frame at the frame's start, nothing else in flight (the layout model's proof; must pass);
/// - burst: kit 14.1's device frame (39 textures, 16.1 MiB) in the condition a pack upload ships in -- inside the frame's draws (a vitaGL scene
///   open on the main target, a render-target scene kicked before it), paced like the device frame (its logged per-upload times), after a
///   GPU-busy frame, with a load on vitaGL's collector core at sgen's priority across the swaps that follow (the stand-in for a concurrent mark);
/// - re-upload: those textures released 10+ frames after their last draw (vitaGL frees the data at once, as row A's idle releases), then the
///   same sizes with other blocks the next frame as the burst; how many landed in memory a released texture held is logged (0 = reuse untested);
/// - full: vitaGL's pools filled so the uploads land in newlib (mechanism E, which no mitigation covers): a diagnostic, never a FAIL.
/// The burst, the re-upload and the full pools each with the host's arms OFF (fence, GC wait, the collector's own priority), then ON (the env's).
/// Each texture checked in memory (the device) and on screen: drawn with nearest sampling onto the frame, read back, compared texel for texel with
/// the exact decode. "[k142] pictest ..." lines, one per case, and an END line; a failure of the layout or of an ON arm of burst / re-upload is a
/// FAIL line (red end); an OFF arm's or the full pools' failure is the finding it looks for (logged, not a FAIL). An exception ends the test with
/// the host's arms back to the env's, the pools given back, a FAIL line and the END line. ",quit" ends the run after.
/// Off the Vita (the Mac's GL) only the screen checks run (no texture memory, no host switches): the test's own proof.
/// (Plain loops and arrays: no LINQ, no value tuples -- every new generic instantiation is AOT code in the eboot.)</summary>
[ProfileOnly]
public static unsafe class K142Pics
{
    static readonly string TestSpec = (Environment.GetEnvironmentVariable("SHEPHERD_K142_PICTEST") ?? "").Trim();
    /// <summary>SHEPHERD_K142_TEXVERIFY=1: the DXT uploads' memory checks (the Vita GL host only: it needs the texture memory).</summary>
    public static readonly bool Verify = Environment.GetEnvironmentVariable("SHEPHERD_K142_TEXVERIFY") == "1";
    static readonly bool TestOn = TestSpec.Length > 0 && TestSpec != "0";
    static readonly int TestFrame = int.TryParse(TestSpec.Split(',')[0], out var tf) && tf > 1 ? tf : 150;
    static readonly bool TestQuit = TestSpec.EndsWith(",quit", StringComparison.Ordinal);
    /// <summary>SceneRenderer.Frame calls <see cref="FrameStart"/> only when this is true.</summary>
    public static readonly bool On = Verify || TestOn;
    /// <summary>SceneRenderer.Frame calls <see cref="FrameEndDraws"/> (and binds the main target for it) only while this is true: the self-test running.</summary>
    public static bool Drawing => TestOn && _phase >= 0 && Runtime.Time.FrameCount >= TestFrame;
    static readonly HashSet<int> CheckpointAt = Frames("SHEPHERD_CHECKPOINTS");
    static HashSet<int> Frames(string name)
    {
        var s = new HashSet<int>();
        foreach (var p in (Environment.GetEnvironmentVariable(name) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(p, out var f) && f >= 0) s.Add(f);
        return s;
    }
    static bool Native => ShepGl.On;

    // ---------------------------------------------------------------- the host's helpers (vita/shepherd/k142_pics.c; never bound off the Vita GL host)
    [DllImport("__Internal")] static extern int shepgl_k142_get(int what);
    [DllImport("__Internal")] static extern void shepgl_k142_set(int what, int value);
    [DllImport("__Internal")] static extern int shepgl_k142_texinfo(uint name, uint* out2);
    [DllImport("__Internal")] static extern uint shepgl_k142_hash(void* p, uint len);
    [DllImport("__Internal")] static extern uint shepgl_k142_expect(void* src, uint wb, uint hb, uint bb);
    [DllImport("__Internal")] static extern int shepgl_k142_compare(void* src, void* mem, uint wb, uint hb, uint bb, uint* out4);
    [DllImport("__Internal")] static extern int shepgl_k142_fill(int keepKib);
    [DllImport("__Internal")] static extern void shepgl_k142_unfill();
    [DllImport("__Internal")] static extern int shepgl_k142_probe(int what, byte* out_, int cap);
    [MethodImpl(MethodImplOptions.NoInlining)] internal static int Get(int what) => shepgl_k142_get(what);   // (kit 14.3: K143Xfer reads the host's counters too)
    [MethodImpl(MethodImplOptions.NoInlining)] static void Set(int what, int value) => shepgl_k142_set(what, value);
    /// <summary>A texture's memory: o[0] its address, o[1] its block's usable size; returns vitaGL's pool (-1 none).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)] static int TexInfo(IntPtr name, uint* o) => shepgl_k142_texinfo((uint)name, o);
    [MethodImpl(MethodImplOptions.NoInlining)] static uint HashN(IntPtr p, int len) => shepgl_k142_hash((void*)p, (uint)len);
    [MethodImpl(MethodImplOptions.NoInlining)] static uint ExpectN(IntPtr src, int wb, int hb, int bb) => shepgl_k142_expect((void*)src, (uint)wb, (uint)hb, (uint)bb);
    /// <summary>Block by block: o[0] wrong, o[1] of them all-zero, o[2] the first wrong swizzled index, o[3] = the unswizzled source.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)] static int CompareN(IntPtr src, IntPtr mem, int wb, int hb, int bb, uint* o) => shepgl_k142_compare((void*)src, (void*)mem, (uint)wb, (uint)hb, (uint)bb, o);
    [MethodImpl(MethodImplOptions.NoInlining)] static int Fill(int keep) => shepgl_k142_fill(keep);
    [MethodImpl(MethodImplOptions.NoInlining)] static void Unfill() => shepgl_k142_unfill();
    [MethodImpl(MethodImplOptions.NoInlining)] static int Probe(int what, byte[] b) { fixed (byte* p = b) return shepgl_k142_probe(what, p, b.Length); }
    static readonly string[] PoolNames = { "VRAM", "RAM", "PHYCONT", "CDLG", "newlib" };
    static string Pool(int t) => t >= 0 && t <= 4 ? PoolNames[t] : "?";
    static bool Pot(int v) => v > 0 && (v & (v - 1)) == 0;
    /// <summary>vitaGL's GPU transfer path (libvitaGL gpu_utils.o): a DXT image whose width and height are powers of two, at most 2048.</summary>
    static bool TransferPath(int w, int h) => Pot(w) && Pot(h) && w <= 2048 && h <= 2048;
    static int Bytes(int w, int h, int fmt) => ((w + 3) / 4) * ((h + 3) / 4) * DxtBlocks.BlockBytes(fmt);
    static string Dxt(int fmt) => fmt == DxtBlocks.UnityDXT1 ? "DXT1" : "DXT5";
    static string X8(uint v) => v.ToString("x8");
    static double Ms(long t0) => (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;

    // ================================================================ SHEPHERD_K142_TEXVERIFY: the game's own DXT uploads
    sealed class Up
    {
        public NTexture T; public bool Sdf, Checked, Reupload; public IntPtr H; public string Name; public Shepherd.Assets.PackImage Img;
        public int W, H2, Fmt, Bb, Frame; public uint Src, Expect, Mem; public long Offset;
    }
    /// <summary>One per pack image: its first upload's blocks' hash (nothing else kept: no texture record or pack image held for the run).</summary>
    sealed class First { public long Offset; public uint Src; }
    static readonly List<Up> _ups = new();
    static readonly List<First> _firsts = new();
    static uint _lastSrc, _lastExpect; static int _lastFmt; static IntPtr _lastHandle;
    static int _vChecked, _vBad, _vSkipNpot, _vReups, _vSrcDiff, _vRechecks, _vChanged, _vNoMem; static long _vBytes; static double _vMs;
    static string _vBadNames = "";

    /// <summary>PackAssets.UploadDxtNative, right after the create (the blocks still in native memory): their hash and, for the transfer path, the
    /// hash the texture's memory must have -- kept for <see cref="Uploaded"/> only when the create returned a texture (TEXVERIFY on the Vita GL host
    /// only; else no call).</summary>
    internal static void SourceRead(IntPtr blocks, int length, int w, int h, int fmt, IntPtr handle)
    {
        _lastHandle = IntPtr.Zero;   // (a create that failed: the caller's RGBA fallback follows, nothing to pair with)
        if (!Verify || !Native || handle == IntPtr.Zero) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        int bb = DxtBlocks.BlockBytes(fmt);
        _lastSrc = HashN(blocks, length); _lastFmt = fmt; _lastHandle = handle;
        _lastExpect = bb > 0 && TransferPath(w, h) && length == Bytes(w, h, fmt) ? ExpectN(blocks, (w + 3) / 4, (h + 3) / 4, bb) : 0;
        _vMs += Ms(t0);
    }

    /// <summary>SceneRenderer.Handle, after a pack upload: the texture joins the checks when it is the very texture <see cref="SourceRead"/> saw made.</summary>
    internal static void Uploaded(NTexture t, bool sdf, IntPtr h, bool reupload, Shepherd.Assets.PackImage img)
    {
        if (!Verify || !Native) return;
        bool paired = h != IntPtr.Zero && h == _lastHandle;
        _lastHandle = IntPtr.Zero;
        if (!paired || img == null) return;
        var u = new Up { T = t, Sdf = sdf, H = h, Name = t.Name ?? "?", Img = img, W = img.Width, H2 = img.Height, Fmt = _lastFmt, Bb = DxtBlocks.BlockBytes(_lastFmt), Frame = Runtime.Time.FrameCount, Src = _lastSrc, Expect = _lastExpect, Reupload = reupload, Offset = img.Offset };
        First first = null;
        for (int i = 0; i < _firsts.Count; i++) if (_firsts[i].Offset == u.Offset) { first = _firsts[i]; break; }
        if (first == null) _firsts.Add(new First { Offset = u.Offset, Src = u.Src });
        else
        {
            if (reupload) _vReups++;
            if (first.Src != u.Src) { _vSrcDiff++; Log.Info("[k142] texverify f" + u.Frame + ": '" + u.Name + "' " + img + ": the pack gave DIFFERENT bytes than at its first upload (hash " + X8(u.Src) + ", first " + X8(first.Src) + ") -- the upload's source is wrong"); }
        }
        _ups.Add(u);
    }

    static void VerifyStep(int f)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        bool cp = CheckpointAt.Contains(f);
        for (int i = _ups.Count - 1; i >= 0; i--)
        {
            var u = _ups[i];
            bool live = !u.T.Destroyed && (u.Sdf ? u.T.CachedSdf && u.T.CacheHSdf == u.H : u.T.Cached && u.T.CacheH == u.H);
            if (!live) { _ups.RemoveAt(i); continue; }
            if (!u.Checked && f - u.Frame >= 4) CheckOne(u, f, false);
            else if (u.Checked && cp && u.Mem != 0) CheckOne(u, f, true);
        }
        _vMs += Ms(t0);
        if (cp) Log.Info("[k142] CP" + f + " texverify: " + VerifyStatus());
    }

    static void CheckOne(Up u, int f, bool again)
    {
        u.Checked = true;
        if (u.Expect == 0 && !again) { _vSkipNpot++; return; }   // (not the transfer path: vitaGL swizzles it on the CPU at once into a padded block; no model here)
        uint* o = stackalloc uint[2];
        int pool = TexInfo(u.H, o);
        if (pool < 0 || o[0] == 0) { _vNoMem++; return; }
        int bytes = Bytes(u.W, u.H2, u.Fmt);
        uint mem = HashN((IntPtr)o[0], bytes); _vBytes += bytes;
        string where = Pool(pool) + " " + X8(o[0]);
        if (again)
        {
            _vRechecks++;
            if (mem != u.Mem) { _vChanged++; Log.Info("[k142] texverify f" + f + ": '" + u.Name + "' " + u.Img + " (" + where + "): its memory CHANGED since its check 4 frames after its upload (hash " + X8(mem) + ", was " + X8(u.Mem) + "; uploaded f" + u.Frame + (u.Reupload ? ", a re-upload" : "") + ") -- something wrote it after its upload"); Detail(u, (IntPtr)o[0], f); }
            u.Mem = mem; return;
        }
        u.Mem = mem; _vChecked++;
        if (mem == u.Expect) return;
        _vBad++; if (_vBad <= 24) _vBadNames += (_vBad > 1 ? ", " : "") + u.Name;
        Log.Info("[k142] texverify f" + f + ": '" + u.Name + "' " + u.Img + " (" + where + "; uploaded f" + u.Frame + (u.Reupload ? ", a re-upload" : ", a first upload") + "): its memory is NOT its pack image in vitaGL's layout (hash " + X8(mem) + ", expected " + X8(u.Expect) + ")");
        Detail(u, (IntPtr)o[0], f);
    }

    /// <summary>A mismatch: the image read again from the pack, block by block against the memory.</summary>
    static void Detail(Up u, IntPtr mem, int f)
    {
        int wb = (u.W + 3) / 4, hb = (u.H2 + 3) / 4, len = wb * hb * u.Bb;
        if (u.Img.Length != len || u.Fmt != u.Img.Format) return;   // (row B, opt-in, converted the stored blocks: no re-read compare)
        IntPtr b = Marshal.AllocHGlobal(len);
        try
        {
            u.Img.ReadRange(0, new Span<byte>((void*)b, len));
            uint again = HashN(b, len);
            uint* o = stackalloc uint[4];
            int bad = CompareN(b, mem, wb, hb, u.Bb, o);
            Log.Info("[k142] texverify f" + f + ":   '" + u.Name + "': " + bad + " of " + wb * hb + " blocks differ from the model (" + o[1] + " all-zero, " + o[3] + " = the unswizzled source at that offset" + (bad > 0 ? ", the first at swizzled block " + o[2] : "") + "); the pack read again " + (again == u.Src ? "gives the upload's bytes" : "gives OTHER bytes (hash " + X8(again) + " vs " + X8(u.Src) + ")"));
        }
        catch (Exception e) { Log.Warn("[k142] texverify: re-read of '" + u.Name + "' failed: " + e.Message); }
        finally { Marshal.FreeHGlobal(b); }
    }

    static string VerifyStatus() => _vChecked + " DXT uploads checked in memory (" + (_vBytes / 1048576.0).ToString("F1") + " MiB read), " + _vBad + " NOT their pack image" + (_vBad > 0 ? " (" + _vBadNames + ")" : "") +
        "; " + _vSkipNpot + " not on the transfer path (not checked), " + _vNoMem + " without memory; re-uploads " + _vReups + ", " + _vSrcDiff + " with other bytes from the pack; re-checks at checkpoints " + _vRechecks + ", " + _vChanged + " changed after their upload; " + _vMs.ToString("F0") + " ms in the checks";

    // ================================================================ the frame hooks
    /// <summary>SceneRenderer.Frame, after the MT pipeline's FrameStart (the render thread is idle) and K141TexMem's.</summary>
    public static void FrameStart()
    {
        int f = Runtime.Time.FrameCount;
        try
        {
            if (Verify && Native) VerifyStep(f);
            if (TestOn) TestStart(f);
        }
        catch (Exception e) { Abort(f, "the frame's start", e); }
    }
    /// <summary>SceneRenderer.Frame, before EndFrame: the self-test's draws, mid-frame uploads and read-backs on the main target.</summary>
    public static void FrameEndDraws(IRenderBackend g)
    {
        if (!TestOn || _phase < 0) return;
        try { TestDraws(g); }
        catch (Exception e) { Abort(Runtime.Time.FrameCount, "the frame's end draws", e); }
    }
    /// <summary>The end of the run (PackAssets.Report): the verifier's totals.</summary>
    public static void Report() { if (Verify && Native) Log.Info("[k142] texverify at the end: " + VerifyStatus()); }

    // ================================================================ SHEPHERD_K142_PICTEST: the self-test
    sealed class TT { public int W, H, Fmt, Seed, ScrBad = -1, ScrCmp, MemBad = -1, Pool = -1; public IntPtr Handle; public string Case; }
    /// <summary>Kind 0 = must pass (the layout, the ON arms of burst / re-upload); 1 = an OFF arm (a failure is its finding); 2 = the full pools
    /// (mechanism E, covered by no mitigation: a diagnostic either way).</summary>
    sealed class Pending { public string Case; public int Kind; public List<TT> List; public int MemBad, MemChecked, Zero, Lin, Npot, Newlib, Reused = -1, Names = -1, Released; public string Pools; }
    /// <summary>A released test texture: its GL name and (the Vita) the memory it held.</summary>
    sealed class Rng { public uint A, B; public IntPtr N; }
    sealed class Mid { public string Case; public int Seed0; }
    static int _phase, _phaseFrame, _layoutI, _failLines, _drawRound;
    static readonly List<TT> _tex = new();
    static readonly List<Rng> _released = new();
    static readonly List<string> _summary = new();
    static Pending _pending;
    static Mid _mid;
    static IntPtr _white, _tgt;
    static string _arm = "env";
    static bool _await, _filled, _probesDue, _gpuLoad, _calibDue, _scrOk, _rowsUp, _bgra, _loadOn;

    // kit 14.1's device frame: STEP 1 f4774's 39 re-uploads (16.1 MiB in one frame; the 29 logged sizes, the 10 not logged as 256 x 256 DXT5): w, h, format
    static readonly int[] Burst =
    {
        256, 256, 10, 4, 4, 10, 144, 144, 12, 56, 44, 12, 512, 16, 12, 512, 512, 12, 100, 72, 12, 512, 512, 12, 512, 1024, 12, 224, 224, 12,
        1024, 1024, 12, 56, 56, 12, 1024, 256, 12, 512, 512, 12, 128, 4, 10, 1024, 512, 12, 200, 200, 12, 1024, 1024, 12, 1024, 1024, 12, 256, 128, 12,
        1024, 1024, 12, 512, 512, 12, 256, 256, 12, 1024, 1024, 12, 1024, 512, 12, 256, 256, 12, 256, 256, 12, 2048, 1024, 12, 2048, 2048, 12, 1024, 512, 12,
        256, 256, 12, 256, 256, 12, 256, 256, 12, 256, 256, 12, 256, 256, 12, 256, 256, 12, 256, 256, 12, 256, 256, 12, 1024, 1024, 12,
    };
    // ... and the device's time for each of them (DEVICE: STEP 1's texmem lines, the pack read + the upload; the 10 not logged: 12 ms, ESTIMATE from
    // the logged 256 x 256 DXT5): the burst's uploads are paced to it, as the pack reads spread them over the device frame (1,870 ms in all)
    static readonly int[] BurstMs =
    {
        9, 6, 9, 6, 6, 31, 6, 31, 56, 12, 108, 8, 31, 31, 6, 56, 12, 107, 108, 9, 108, 31, 12, 109, 55, 12, 12, 209, 412, 56, 12, 12, 12, 12, 12, 12, 12, 12, 110,
    };
    // one of each shape class, DXT1 and DXT5: the layout model's proof (one upload per frame, nothing else in flight)
    static readonly int[] Layout =
    {
        4, 4, 12, 8, 8, 12, 64, 64, 12, 128, 4, 10, 512, 16, 12, 256, 128, 12, 128, 256, 12, 1024, 256, 12, 256, 1024, 12, 512, 1024, 12,
        2048, 1024, 12, 1024, 2048, 12, 2048, 2048, 12, 256, 256, 10, 1024, 512, 10, 512, 2048, 10, 144, 144, 12, 100, 72, 12,
    };
    // the re-upload case's frames: the burst's textures were last drawn at its check (its frame 7); released at frame 8 of the re-upload case (10
    // frames later -- the case starts 2 frames after the check; MEASURED-M f184 -> f194: vitaGL's glDeleteTextures frees a texture's data at once only when it was last sampled more than 4 of its frames ago), re-uploaded
    // the next frame, checked 6 frames after
    const int ReRelease = 8, ReUpload = 9, ReCheck = 15;

    static void TestStart(int f)
    {
        if (_phase < 0 || f < TestFrame) return;
        if (_phase == 0)
        {
            _phase = 1; _phaseFrame = f;
            Log.Info("[k142] pictest f" + f + ": the picture self-test starts (" + (Native ? "the Vita GL host: memory checks, the host's probes and arms" : "no Vita GL host: the screen checks only") + "; the backend " + SceneRenderer.G?.Name + "; MT " + (MtRender.Cur != null ? "on" : "off") + ")");
            if (Native) Log.Info("[k142] pictest: the host's switches from the env: fence " + (Get(10) == 1 ? "ON" : "off") + ", GC wait " + (Get(11) == 1 ? "ON" : "off") + ", collector priority arm " + (Get(15) == 1 ? "ON (158)" : "off") + " (vitaGL's collector at " + Get(14) + ", " + Get(16) + " before the first swap); vitaGL's data pool slice " + Get(13) + " KiB a frame");
            _calibDue = true; _gpuLoad = true; _probesDue = Native;   // (the read-back calibrated in this frame's draws; the probes run next frame, right after this busy frame's swap)
            return;
        }
        if (_probesDue)
        {
            _probesDue = false;
            MtRender.SyncForRead();   // (SHEPHERD_MT_RENDER=1: the busy frame's recorded swap runs now, as before a frame's first upload; the render thread is then idle)
            RunProbe(1); RunProbe(2);   // (probe 3, the mspace across two threads, runs last: an mspace that is not thread-safe may not survive it)
            return;
        }
        if (_pending != null) return;   // (a case's screen check still running at the frames' ends: the next case waits)
        if (_await) { _await = false; Next(_phase == 1 ? 2 : _phase == 3 && !Native ? 5 : _phase == 6 && !Native ? 8 : _phase + 1, f); return; }
        int rel = f - _phaseFrame;
        bool off = _phase >= 2 && _phase <= 4;
        string cs = _phase == 1 ? "layout" : _phase == 2 || _phase == 5 ? (off ? "burst OFF" : "burst ON") : _phase == 3 || _phase == 6 ? (off ? "re-upload OFF" : "re-upload ON") : off ? "full OFF" : "full ON";
        switch (_phase)
        {
            case 1:   // the layout: one texture per frame, nothing else of the test in flight
                if (_layoutI < Layout.Length / 3) { Upload(cs, Layout[3 * _layoutI], Layout[3 * _layoutI + 1], Layout[3 * _layoutI + 2], 1000 + _layoutI); _layoutI++; }
                else if (rel >= Layout.Length / 3 + 7) { Verdict(cs, 0); _await = true; }
                break;
            case 2: case 5:   // kit 14.1's device frame: the burst inside the frame's draws (TestDraws), paced, after a frame that keeps the GPU busy
                if (rel == 0) { ReleaseAll(false); Unfill0(); Arm(off ? 0 : -1, f); _gpuLoad = true; }
                if (rel == 1) { _gpuLoad = true; _mid = new Mid { Case = cs, Seed0 = 2000 + _phase * 100 }; }
                if (rel == 7) { LoadEnd(f); Verdict(cs, off ? 1 : 0); _await = true; }
                break;
            case 3: case 6:   // the burst's textures released with their data freed at once (as row A's), the same sizes uploaded the next frame with
                              // other blocks, as the burst (the freed memory is the allocator's to hand out again: the case counts how much it did)
                if (rel == ReRelease) { ReleaseAll(true); _gpuLoad = true; }
                if (rel == ReUpload) { _gpuLoad = true; _mid = new Mid { Case = cs, Seed0 = 3000 + _phase * 100 }; }
                if (rel == ReCheck) { LoadEnd(f); Verdict(cs, off ? 1 : 0); _await = true; }
                break;
            case 4: case 7:   // vitaGL's pools filled: the uploads land in newlib (the spill), as in kit 14.1's STEP 2 -- mechanism E, a diagnostic
                if (rel == 0) { ReleaseAll(false); Arm(off ? 0 : -1, f); int k = Fill(96); _filled = true; Log.Info("[k142] pictest f" + f + ": vitaGL's pools filled (" + k + " KiB taken, each pool left under ~100 KiB free): the next GPU allocations go to newlib"); }
                if (rel == 1) for (int i = 0; i < 8; i++) Upload(cs, i < 4 ? 1024 : 200, i < 4 ? 512 : 200, DxtBlocks.UnityDXT5, 4000 + _phase * 100 + i);
                if (rel == 7) { Verdict(cs, 2); _await = true; }
                break;
            case 8:
                ReleaseAll(false); Unfill0(); LoadEnd(f);
                if (Native) RunProbe(3);
                if (Native) Arm(-1, f);
                DestroyOwn();
                Log.Info("[k142] pictest END f" + f + ": " + string.Join("; ", _summary) + " -- " + (_failLines == 0 ? "PASS (the layout model and the ON arms of burst / re-upload exact; the OFF arms' and the full pools' FINDINGs are the device's answer)" : "FAIL (" + _failLines + " case(s))"));
                _phase = -1;
                if (TestQuit) Boot.QuitRequested = true;
                break;
        }
    }
    /// <summary>An exception anywhere in the test: the run goes on as the env set it (arms back, pools given back, the load stopped), a FAIL line, the END line.</summary>
    static void Abort(int f, string where, Exception e)
    {
        Log.Exception(e, "K142Pics (" + where + ")");
        if (!TestOn || _phase < 0) return;
        _phase = -1; _pending = null; _mid = null; _failLines++;
        try { ReleaseAll(false); } catch (Exception) { }
        try { Unfill0(); } catch (Exception) { }
        try { if (Native) { Set(11, 0); _loadOn = false; Arm(-1, f); } } catch (Exception) { }
        try { DestroyOwn(); } catch (Exception) { }
        Log.Info("[k142] pictest END f" + f + ": ABORTED in " + where + " (" + e.GetType().Name + ": " + e.Message + "); the host's arms back to the env's, the pools given back -- " + string.Join("; ", _summary) + " -- FAIL");
        try { Diag.VitaHost.Fail("k142 pictest: aborted by an exception (vita/notes/kit14-2-pics.md)"); } catch (Exception) { }
        if (TestQuit) Boot.QuitRequested = true;
    }
    static void DestroyOwn()
    {
        if (_white != IntPtr.Zero) { SceneRenderer.G.DestroyTexture(_white); _white = IntPtr.Zero; }
        if (_tgt != IntPtr.Zero) { SceneRenderer.G.DestroyTexture(_tgt); _tgt = IntPtr.Zero; }
    }
    static void RunProbe(int p)
    {
        var b = new byte[1400];
        int r = Probe(p, b), n = Array.IndexOf(b, (byte)0);
        string res = r == 1 ? "PASS" : r == 2 ? "MEASURED" : r == 0 ? "FINDING" : "not run";
        Log.Info("[k142] pictest probe " + p + " (" + (p == 1 ? "the transfer's latency after a GPU-busy frame, its source reused at once" : p == 2 ? "transfer sources off a 16-byte boundary" : "sceClibMspace across two threads") + "): " + res + " -- " + System.Text.Encoding.UTF8.GetString(b, 0, n < 0 ? b.Length : n));
        _summary.Add("probe " + p + " " + res);
    }
    static void Unfill0() { if (_filled) { Unfill(); _filled = false; } }
    static void Next(int phase, int f) { _phase = phase; _phaseFrame = f + 1; }
    /// <summary>The host's arms for a case: 0 = OFF (the fence, the GC wait, vitaGL's collector at its own priority; kit 14.3: and the staging of misaligned
    /// sources -- the OFF arm is kit 14.1's calls), -1 = the env's (test only, logged).</summary>
    static void Arm(int v, int f)
    {
        if (!Native) { _arm = "env"; return; }
        Set(8, v); Set(9, v); Set(10, v); Set(12, v); _arm = v < 0 ? "env" : v == 0 ? "OFF" : "ON";
        Log.Info("[k142] pictest f" + f + ": the host's arms now fence " + (Get(8) == 1 ? "ON" : "off") + ", GC wait " + (Get(9) == 1 ? "ON" : "off") + ", vitaGL's collector at priority " + Get(14) +
                 ", the staging of misaligned sources " + (Get(26) == 1 ? "ON" : Get(26) == 2 ? "ON (the CPU write only)" : Get(26) == 0 ? "off" : "absent (an older host)") + " (" + (v < 0 ? "back to the env's settings" : "test only") + ")");
    }
    /// <summary>The USER_2 load (the host's stand-in for sgen's concurrent mark on the collector's core) stopped, its run time logged.</summary>
    static void LoadEnd(int f)
    {
        if (!_loadOn || !Native) return;
        _loadOn = false; Set(11, 0);
        Log.Info("[k142] pictest f" + f + ": the USER_2 load ended after " + Get(17) + " ms (vitaGL's collector held behind it when its priority is below 159; " + Get(4) + " swaps so far, rounds pending at a swap max " + Get(6) + ", GC wait timeouts " + Get(7) + ")");
    }

    // ---------------- the synthetic blocks: exact on any decoder (endpoint colours with channels 0 / max only, endpoint indices only)
    static uint Mix(uint a) { a ^= a >> 16; a *= 0x7feb352du; a ^= a >> 15; a *= 0x846ca68bu; a ^= a >> 16; return a; }
    static uint BlockKey(int seed, int bx, int by) => Mix((uint)seed * 0x9E3779B9u ^ Mix((uint)bx * 0x85EBCA6Bu ^ (uint)by * 0xC2B2AE35u));
    static ushort C565(int code) => (ushort)(((code & 1) != 0 ? 31 << 11 : 0) | ((code & 2) != 0 ? 63 << 5 : 0) | ((code & 4) != 0 ? 31 : 0));
    /// <summary>One block (8 or 16 bytes) at (bx, by).</summary>
    static void Block(byte* p, int fmt, int seed, int bx, int by)
    {
        uint k = BlockKey(seed, bx, by), ki = Mix(k + 1), ka = Mix(k + 2);
        int a = (int)(k & 7), b = (a + 1 + (int)((k >> 3) % 7)) & 7;
        ushort c0 = C565(a), c1 = C565(b);
        if (fmt == DxtBlocks.UnityDXT5)
        {   // alpha: a0 = 255, a1 = 0 (8-value mode), each texel index 0 or 1
            p[0] = 255; p[1] = 0; ulong bits = 0;
            for (int i = 0; i < 16; i++) if (((ka >> i) & 1) != 0) bits |= 1ul << (3 * i);
            for (int i = 0; i < 6; i++) p[2 + i] = (byte)(bits >> (8 * i));
            p += 8;
        }
        p[0] = (byte)c0; p[1] = (byte)(c0 >> 8); p[2] = (byte)c1; p[3] = (byte)(c1 >> 8);
        uint idx = 0; for (int i = 0; i < 16; i++) if (((ki >> i) & 1) != 0) idx |= 1u << (2 * i);
        p[4] = (byte)idx; p[5] = (byte)(idx >> 8); p[6] = (byte)(idx >> 16); p[7] = (byte)(idx >> 24);
    }
    /// <summary>The exact decode of texel (x, y) as RGBA bytes in one uint (r in the low byte).</summary>
    static uint Texel(int fmt, int seed, int x, int y)
    {
        int bx = x >> 2, by = y >> 2, i = (y & 3) * 4 + (x & 3);
        uint k = BlockKey(seed, bx, by), ki = Mix(k + 1), ka = Mix(k + 2);
        int a = (int)(k & 7), b = (a + 1 + (int)((k >> 3) % 7)) & 7, code = ((ki >> i) & 1) != 0 ? b : a;
        uint al = fmt == DxtBlocks.UnityDXT5 && ((ka >> i) & 1) != 0 ? 0u : 255u;
        return ((code & 1) != 0 ? 0xFFu : 0) | ((code & 2) != 0 ? 0xFF00u : 0) | ((code & 4) != 0 ? 0xFF0000u : 0) | (al << 24);
    }
    static IntPtr Make(int w, int h, int fmt, int seed)
    {
        int wb = (w + 3) / 4, hb = (h + 3) / 4, bb = DxtBlocks.BlockBytes(fmt);
        IntPtr m = Marshal.AllocHGlobal(wb * hb * bb); byte* p = (byte*)m;
        for (int by = 0; by < hb; by++) for (int bx = 0; bx < wb; bx++) Block(p + (by * wb + bx) * bb, fmt, seed, bx, by);
        return m;
    }

    /// <summary>Test only: SHEPHERD_K142_PICTEST_NEGCTL=1 -- in every case the first power-of-two texture goes up with other blocks than the ones its
    /// checks expect: each case must then FAIL (memory and screen), or the checks prove nothing.</summary>
    static readonly bool NegCtl = Environment.GetEnvironmentVariable("SHEPHERD_K142_PICTEST_NEGCTL") == "1";
    static string _negDone = "|";
    /// <summary>Through the engine's own upload path (SceneRenderer.G: the MT pipeline when on), the native blocks freed right after the call.</summary>
    static void Upload(string cs, int w, int h, int fmt, int seed)
    {
        var g = SceneRenderer.G;
        int dataSeed = seed;
        if (NegCtl && TransferPath(w, h) && w >= 16 && h >= 16 && !_negDone.Contains("|" + cs + "|")) { _negDone += cs + "|"; dataSeed = seed + 7777; }
        IntPtr m = Make(w, h, fmt, dataSeed), hnd = IntPtr.Zero;
        try { if (g is ICompressedUploadPtr cp && g is ICompressedUpload { Dxt: true }) hnd = cp.CreateCompressedTexture(w, h, fmt, m, Bytes(w, h, fmt), false); }
        finally { Marshal.FreeHGlobal(m); }
        K143Xfer.After("k142 pictest " + cs, w, h, fmt, Bytes(w, h, fmt), hnd);   // kit 14.3 pics: this test upload's copy named, not blamed on the next asset
        _tex.Add(new TT { W = w, H = h, Fmt = fmt, Seed = seed, Handle = hnd, Case = cs });
        if (hnd == IntPtr.Zero) Log.Info("[k142] pictest " + cs + ": " + w + "x" + h + " " + Dxt(fmt) + " was not uploaded (the backend takes no DXT)");
    }

    /// <summary>Every test texture released; <paramref name="record"/>: their names and (the Vita) their memory's ranges kept first (the re-upload case
    /// counts how many of the next uploads get them back).</summary>
    static void ReleaseAll(bool record)
    {
        if (record) _released.Clear();
        uint* o = stackalloc uint[2];
        for (int i = 0; i < _tex.Count; i++)
        {
            var t = _tex[i];
            if (t.Handle == IntPtr.Zero) continue;
            if (record)
            {
                var r = new Rng { N = t.Handle };
                if (Native && TexInfo(t.Handle, o) >= 0 && o[0] != 0) { r.A = o[0]; r.B = o[0] + Math.Max(o[1], (uint)Bytes(t.W, t.H, t.Fmt)); }
                _released.Add(r);
            }
            SceneRenderer.G.DestroyTexture(t.Handle);
        }
        _tex.Clear();
    }

    /// <summary>A case's textures: memory now (FrameStart: the render thread idle), the screen over the next frames' ends; then the verdict line.</summary>
    static void Verdict(string cs, int kind)
    {
        var pd = new Pending { Case = cs, Kind = kind, List = new List<TT>() };
        bool re = cs.StartsWith("re-upload", StringComparison.Ordinal);
        if (re) { pd.Names = 0; pd.Released = _released.Count; if (Native) pd.Reused = 0; }
        int[] inPool = new int[6];
        uint* o = stackalloc uint[4];
        for (int i = 0; i < _tex.Count; i++)
        {
            var t = _tex[i];
            if (t.Case != cs || t.Handle == IntPtr.Zero) continue;
            pd.List.Add(t);
            if (re) for (int j = 0; j < _released.Count; j++) if (_released[j].N == t.Handle) { pd.Names++; break; }
            if (!Native) continue;
            int pool = TexInfo(t.Handle, o); t.Pool = pool; inPool[pool >= 0 && pool <= 4 ? pool : 5]++;
            if (pool == 4) pd.Newlib++;
            if (re && o[0] != 0) for (int j = 0; j < _released.Count; j++) if (_released[j].B != 0 && o[0] >= _released[j].A && o[0] < _released[j].B) { pd.Reused++; break; }
            if (!TransferPath(t.W, t.H)) { pd.Npot++; continue; }
            IntPtr mem = (IntPtr)o[0];
            if (mem == IntPtr.Zero) continue;
            IntPtr m = Make(t.W, t.H, t.Fmt, t.Seed);
            try { t.MemBad = CompareN(m, mem, (t.W + 3) / 4, (t.H + 3) / 4, DxtBlocks.BlockBytes(t.Fmt), o); }
            finally { Marshal.FreeHGlobal(m); }
            pd.MemChecked++;
            if (t.MemBad != 0) { pd.MemBad++; pd.Zero += (int)o[1]; pd.Lin += (int)o[3]; Log.Info("[k142] pictest " + cs + ": " + t.W + "x" + t.H + " " + Dxt(t.Fmt) + " (" + Pool(pool) + " " + X8((uint)mem) + "): " + t.MemBad + " of " + (t.W + 3) / 4 * ((t.H + 3) / 4) + " blocks wrong in memory (" + o[1] + " all-zero, " + o[3] + " unswizzled)"); }
        }
        string pools = "";
        for (int k = 0; k < 6; k++) if (inPool[k] > 0) pools += (pools.Length > 0 ? ", " : "") + inPool[k] + " " + (k < 5 ? PoolNames[k] : "?");
        pd.Pools = pools;
        _pending = pd; _drawRound = 0;
    }

    const int Q = 64, Cols = 14, Rows = 8;   // 64 x 64 per texture, 14 x 8 on the 960 x 544 target

    static void TestDraws(IRenderBackend g)
    {
        if (_white == IntPtr.Zero) _white = g.CreateTexture(1, 1, new byte[] { 255, 255, 255, 255 }, false, false, true);
        if (_calibDue) { _calibDue = false; Calibrate(g); }
        if (_gpuLoad)
        {   // the GPU kept busy into the next frame (the uploads after the swap then queue behind it): full-screen translucent quads
            _gpuLoad = false;
            var c = new FColor { r = 0.2f, g = 0.2f, b = 0.25f, a = 0.02f };
            for (int i = 0; i < 120; i++) Quad(g, _white, BLENDMODE_BLEND, 0, 0, g.W, g.H, c, 0, 0);
        }
        if (_mid != null) { var m = _mid; _mid = null; MidUploads(g, m); }
        var pd = _pending;
        if (pd == null) return;
        var list = pd.List;
        byte[] px = null; int W = 0, H = 0;
        if (_scrOk)
        {
            int per = Cols * Rows, from = _drawRound * per, n = Math.Min(per, list.Count - from);
            var white = new FColor { r = 1, g = 1, b = 1, a = 1 };
            // each texture over a 64 x 64 square; when W / 64 is an even whole number the uvs move by half a texel, so that the pixel centres land on texel
            // centres (u * W = s + (x + 0.5) * W / 64, s = Shift(W)); sample points within 0.02 texel of an edge make no claim (below)
            for (int k = 0; k < n; k++) { var t = list[from + k]; Quad(g, t.Handle, BLENDMODE_NONE, (k % Cols) * (Q + 4) + 4, (k / Cols) * (Q + 4) + 4, Q, Q, white, (float)(Shift(t.W) / t.W), (float)(Shift(t.H) / t.H)); }
            px = Read(g, out W, out H);
            for (int k = 0; k < n; k++)
            {
                var t = list[from + k]; int rx = (k % Cols) * (Q + 4) + 4, ry = (k / Cols) * (Q + 4) + 4, bad = 0, cmp = 0;
                if (px == null) { t.ScrBad = -1; continue; }
                for (int y = 0; y < Q; y++)
                {
                    double vy = Shift(t.H) + (y + 0.5) * t.H / Q; int ty = (int)Math.Floor(vy); if (vy - ty < 0.02 || ty + 1 - vy < 0.02 || ty >= t.H) continue;   // (a texel edge: no exact claim)
                    for (int x = 0; x < Q; x++)
                    {
                        double vx = Shift(t.W) + (x + 0.5) * t.W / Q; int tx = (int)Math.Floor(vx); if (vx - tx < 0.02 || tx + 1 - vx < 0.02 || tx >= t.W) continue;
                        cmp++;
                        if (Px(px, W, H, rx + x, ry + y, _rowsUp, _bgra) != Texel(t.Fmt, t.Seed, tx, ty)) bad++;
                    }
                }
                t.ScrBad = bad; t.ScrCmp = cmp;
            }
            _drawRound++;
            if (_drawRound * per < list.Count) return;
        }
        // the verdict
        int scrBad = 0, scrPx = 0, scrCmp = 0, noUp = 0; long bytes = 0;
        for (int i = 0; i < list.Count; i++) { var t = list[i]; if (t.ScrBad > 0) { scrBad++; scrPx += t.ScrBad; } scrCmp += t.ScrCmp; bytes += Bytes(t.W, t.H, t.Fmt); }
        for (int i = 0; i < _tex.Count; i++) if (_tex[i].Case == pd.Case && _tex[i].Handle == IntPtr.Zero) noUp++;
        bool scrDone = _scrOk && px != null && scrCmp > 0, memDone = Native && pd.MemChecked > 0;
        bool pass = pd.MemBad == 0 && scrBad == 0 && noUp == 0 && (scrDone || memDone) && (!_scrOk || px != null);
        string res = pass ? (pd.Kind == 1 ? "pass (no fault without the mitigations in this case's conditions)" : "PASS")
            : pd.Kind == 0 ? "FAIL" : pd.Kind == 1 ? "a FINDING (this arm is off: the fault it looks for)" : "a FINDING (E, newlib-backed memory: covered by no mitigation)";
        string reuse = (pd.Names < 0 ? "" : "; " + pd.Names + " of " + list.Count + " got the name of one of the " + pd.Released + " released textures") +
            (pd.Reused < 0 ? "" : pd.Reused > 0 ? ", " + pd.Reused + " landed in memory one of them held" : ", NONE landed in memory one of them held: memory reuse NOT tested by this run");
        Log.Info("[k142] pictest " + pd.Case + " (arm " + _arm + "): " + list.Count + " textures (" + (bytes / 1048576.0).ToString("F1") + " MiB" + (pd.Pools.Length > 0 ? "; in " + pd.Pools : "") + reuse + ") -- in memory " +
            (Native ? pd.MemBad + " of " + pd.MemChecked + " wrong (" + pd.Zero + " all-zero blocks, " + pd.Lin + " unswizzled; " + pd.Npot + " on the CPU swizzle path, not checked" + (pd.Newlib > 0 ? "; " + pd.Newlib + " in newlib: the CPU's view of CPU-cached memory, the screen is the GPU's" : "") + ")" : "not checked (no Vita GL host)") +
            "; on screen " + (_scrOk ? scrBad + " of " + list.Count + " wrong (" + scrPx + " of " + scrCmp + " compared texels wrong)" + (px == null ? " (no read-back: no pixels from this backend)" : "") : "not checked (the read-back did not calibrate)") + (noUp > 0 ? "; " + noUp + " NOT uploaded" : "") +
            (!scrDone && !memDone ? "; NOTHING checked" : "") + " -> " + res + (NegCtl ? " [negative control: one texture of the case has other blocks -- this case must not pass]" : "") + (ReadFlip ? " [read-back flipped by the test: the calibration maps it back]" : ""));
        int shown = 0;
        for (int i = 0; i < list.Count && shown < 8; i++)
        {
            var t = list[i]; if (t.ScrBad <= 0) continue; shown++;
            Log.Info("[k142] pictest " + pd.Case + ":   " + t.W + "x" + t.H + " " + Dxt(t.Fmt) + (t.Pool >= 0 ? " " + Pool(t.Pool) : "") + ": " + t.ScrBad + " texels wrong on screen" + (t.MemBad >= 0 ? " (in memory " + t.MemBad + " blocks)" : ""));
        }
        _summary.Add(pd.Case + " " + (pass ? "pass" : pd.Kind == 0 ? "FAIL" : "FINDING") + (pd.Names >= 0 ? " (names " + pd.Names + "/" + list.Count + (pd.Reused >= 0 ? ", memory " + pd.Reused + "/" + list.Count : "") + ")" : ""));
        if (!pass && pd.Kind == 0) { _failLines++; Diag.VitaHost.Fail("k142 pictest: " + pd.Case + " not exact (vita/notes/kit14-2-pics.md)"); }
        _pending = null;
    }

    /// <summary>The burst (and the re-upload) the way a pack upload ships: inside the frame's draws -- vitaGL's scene on the main target open, a
    /// render-target scene ended (kicked) before it, as after the frame's recorded commands run ahead of a pack upload -- paced like the device frame,
    /// with the USER_2 load at sgen's priority from the first upload on.</summary>
    static void MidUploads(IRenderBackend g, Mid m)
    {
        int f = Runtime.Time.FrameCount, n = Burst.Length / 3, total = 0;
        for (int i = 0; i < n; i++) total += BurstMs[i];
        var grey = new FColor { r = 0.5f, g = 0.5f, b = 0.5f, a = 1 }; var faint = new FColor { r = 1, g = 1, b = 1, a = 0.02f };
        g.SetTarget(_tgt); Quad(g, _white, BLENDMODE_NONE, 0, 0, 16, 16, grey, 0, 0);   // a render-target scene ...
        g.SetTarget(IntPtr.Zero); Quad(g, _white, BLENDMODE_BLEND, 0, 0, 8, 8, faint, 0, 0);   // ... ended by a draw on the main target
        g.SetTarget(_tgt); g.SetTarget(IntPtr.Zero);   // (each switch flushes the backend's batch: that draw reaches vitaGL, its scene on the main target stays open)
        int loadMs = total + 1000, fenced0 = 0, fenceMs0 = 0;
        if (Native) { Set(11, loadMs); _loadOn = true; fenced0 = Get(19); fenceMs0 = Get(20); }
        Log.Info("[k142] pictest f" + f + " " + m.Case + ": " + n + " uploads inside the frame's draws (vitaGL's scene on the main target open, a render-target scene before it), paced like kit 14.1's f4774 (" + total + " ms)" +
            (Native ? "; the USER_2 load at priority 159 for up to " + loadMs + " ms (" + (Get(18) == 1 ? "started" : "NOT started: 0x" + X8((uint)Get(18))) + ")" : "") + " -- starting (a hang here = a fenced upload that never returns)");
        Log.Flush();
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        for (int i = 0; i < n; i++)
        {
            long ti = System.Diagnostics.Stopwatch.GetTimestamp();
            Upload(m.Case, Burst[3 * i], Burst[3 * i + 1], Burst[3 * i + 2], m.Seed0 + i);
            int wait = BurstMs[i] - (int)Ms(ti);
            if (wait > 0) System.Threading.Thread.Sleep(wait);
        }
        Log.Info("[k142] pictest f" + f + " " + m.Case + ": the uploads done in " + Ms(t0).ToString("F0") + " ms" + (Native ? "; the fence: " + (Get(19) - fenced0) + " DXT uploads fenced, " + (Get(20) - fenceMs0) + " ms waited in all (longest wait of the run " + (Get(21) / 1000.0).ToString("F2") + " ms)" : ""));
    }

    /// <summary>The main target's read-back mapped once: three marker squares (red top-left, green bottom-left, blue top-right) drawn and read back;
    /// rows top-down or bottom-up, bytes RGBA or BGRA -- the one that puts all three where they were drawn. None = no screen checks (the memory
    /// checks decide on the Vita; the Mac has nothing else, so its cases then check NOTHING and fail).</summary>
    static void Calibrate(IRenderBackend g)
    {
        if (_tgt == IntPtr.Zero) _tgt = g.CreateTarget(64, 64);   // (the mid-frame cases' render target, made here: no create in their frames)
        int w = g.W, h = g.H, s = 32;
        Quad(g, _white, BLENDMODE_NONE, 0, 0, s, s, new FColor { r = 1, g = 0, b = 0, a = 1 }, 0, 0);
        Quad(g, _white, BLENDMODE_NONE, 0, h - s, s, s, new FColor { r = 0, g = 1, b = 0, a = 1 }, 0, 0);
        Quad(g, _white, BLENDMODE_NONE, w - s, 0, s, s, new FColor { r = 0, g = 0, b = 1, a = 1 }, 0, 0);
        var px = Read(g, out int rw, out int rh);
        _scrOk = false;
        if (px != null && rw >= 2 * s && rh >= 2 * s && px.Length >= rw * rh * 4)
            for (int up = 0; up < 2 && !_scrOk; up++)
                for (int sw = 0; sw < 2 && !_scrOk; sw++)
                    if (Near(Px(px, rw, rh, s / 2, s / 2, up == 1, sw == 1), 0xFF0000FFu) && Near(Px(px, rw, rh, s / 2, rh - 1 - s / 2, up == 1, sw == 1), 0xFF00FF00u)
                        && Near(Px(px, rw, rh, rw - 1 - s / 2, s / 2, up == 1, sw == 1), 0xFFFF0000u)) { _scrOk = true; _rowsUp = up == 1; _bgra = sw == 1; }
        string seen = px == null || px.Length < rw * rh * 4 || rw < 2 * s || rh < 2 * s ? "no pixels" :
            "first row's left " + X8(Px(px, rw, rh, s / 2, s / 2, false, false)) + ", last row's left " + X8(Px(px, rw, rh, s / 2, rh - 1 - s / 2, false, false)) + ", first row's right " + X8(Px(px, rw, rh, rw - 1 - s / 2, s / 2, false, false)) + ", as RGBA bytes";
        Log.Info("[k142] pictest: the main target's read-back (" + rw + "x" + rh + ") " + (_scrOk ? "calibrated: rows " + (_rowsUp ? "bottom-up" : "top-down") + ", bytes " + (_bgra ? "BGRA" : "RGBA") :
            "did NOT calibrate: the screen checks are skipped" + (Native ? ", the memory checks decide (the CPU swizzle path's textures go unchecked)" : " and nothing is checked")) + " (the markers read: " + seen + ")");
    }
    /// <summary>Test only: SHEPHERD_K142_PICTEST_READFLIP=1 -- every read-back handed to the test with its rows in the other order and red / blue
    /// swapped (a backend that reads bottom-up BGRA): the calibration must find that and every case must still pass, or it maps nothing.</summary>
    static readonly bool ReadFlip = Environment.GetEnvironmentVariable("SHEPHERD_K142_PICTEST_READFLIP") == "1";
    static byte[] Read(IRenderBackend g, out int w, out int h)
    {
        var px = g.ReadPixels(out w, out h);
        if (!ReadFlip || px == null || px.Length < w * h * 4) return px;
        var o = new byte[px.Length];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) { int a = (y * w + x) * 4, b = ((h - 1 - y) * w + x) * 4; o[b] = px[a + 2]; o[b + 1] = px[a + 1]; o[b + 2] = px[a]; o[b + 3] = px[a + 3]; }
        return o;
    }
    /// <summary>Pixel (x, y) of a read-back, y counted from the top of what was drawn, as RGBA bytes in one uint (r in the low byte).</summary>
    static uint Px(byte[] px, int w, int h, int x, int y, bool rowsUp, bool bgra)
    {
        int q = ((rowsUp ? h - 1 - y : y) * w + x) * 4;
        uint r = px[q], gg = px[q + 1], b = px[q + 2], a = px[q + 3];
        if (bgra) { uint t = r; r = b; b = t; }
        return r | gg << 8 | b << 16 | a << 24;
    }
    static bool Near(uint a, uint b)
    {
        for (int i = 0; i < 32; i += 8) { int d = (int)((a >> i) & 255) - (int)((b >> i) & 255); if (d < -2 || d > 2) return false; }
        return true;
    }

    static double Shift(int w) => w >= 2 * Q && w % (2 * Q) == 0 ? 0.5 : 0.0;
    static void Quad(IRenderBackend g, IntPtr tex, uint blend, float x, float y, float w, float h, FColor c, float du, float dv)
    {
        Span<Vertex> v = stackalloc Vertex[4];
        v[0] = new Vertex { position = new FPoint { x = x, y = y }, color = c, tex_coord = new FPoint { x = du, y = dv } };
        v[1] = new Vertex { position = new FPoint { x = x + w, y = y }, color = c, tex_coord = new FPoint { x = 1 + du, y = dv } };
        v[2] = new Vertex { position = new FPoint { x = x + w, y = y + h }, color = c, tex_coord = new FPoint { x = 1 + du, y = 1 + dv } };
        v[3] = new Vertex { position = new FPoint { x = x, y = y + h }, color = c, tex_coord = new FPoint { x = du, y = 1 + dv } };
        Span<int> i = stackalloc int[6] { 0, 1, 2, 0, 2, 3 };
        g.Draw(tex, blend, false, v, i);
    }
}
