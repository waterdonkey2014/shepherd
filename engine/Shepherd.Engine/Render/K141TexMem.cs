using System.Diagnostics;
using Shepherd.Engine.Native;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.1 texmem: video memory for the textures a pack serves (vita/notes/kit14-1-texmem.md).
///
/// Row A, video copies only for textures that are drawn (SHEPHERD_K141_TEXIDLE=&lt;frames&gt;, default 300; 0 = off). A pack texture's GPU copy is made
/// at its first draw (SceneRenderer.Handle) and, until now, kept for as long as the asset lives -- and the game keeps nearly every asset it ever
/// loaded (the menus' prefabs hold theirs). Here a texture whose handle no draw has asked for in the last N frames gives its GPU copy back; its
/// next draw uploads it again from the pack: the same image, the same bytes, the same GL calls as its first upload (the release keeps the pack
/// source and the Version: a texture the game read or wrote on the CPU since, without an Apply, still gets that same copy -- ReleasedSrc). Only textures with nothing
/// but the pack behind them: never a render target, never a texture the game wrote (SetPixels / Apply / Reinitialize / ReadPixels leave CPU
/// pixels or no source), never a solid or video texture, never one whose upload is not current. The check runs at the start of a frame, after
/// the render thread has finished the previous one (SHEPHERD_MT_RENDER=1), every 30 frames and at each change of the active scene (then with
/// SHEPHERD_K141_TEXIDLE_SCENE frames, default 30: what the old scene drew in its last frames stays). The free itself is the backend's
/// DestroyTexture, in draw order (the MT pipeline records it like a draw); a texture idle for 30 frames or more is past every frame the GPU
/// can still be reading (vitaGL's own rule frees a texture sampled more than 4 frames ago at once, and the GPU runs at most two behind).
/// With SHEPHERD_K13_UNLOAD=1 (kit 13's opt-in asset release) the list's strong references keep a tracked texture record from kit 13's release
/// (from its upload until the scan after its copy is released; one line says so).
///
/// Row B, opaque DXT5 as DXT1 (SHEPHERD_K141_DXT1=1 = on; OFF by default: no image on the intro's route qualifies). A DXT5 (BC3) image whose alpha is 255 at every texel by every decoder's rules is
/// uploaded as DXT1 (BC1): half the video memory, the same colours. BC3's colour block is always read in four-colour mode; BC1's is four-colour
/// only when c0 &gt; c1. So: c0 &gt; c1 -&gt; the block as it is; c0 &lt; c1 -&gt; the endpoints swapped and every index XOR 1 (the two interpolated
/// colours are the same two formulas with their operands swapped); c0 == c1 -&gt; every index 0 (all four BC3 entries are that colour, and
/// index 3 would be BC1's transparent black). "Alpha 255 by every decoder" = each texel's alpha index names an endpoint equal to 255, or the
/// six-value mode's constant 255; an interpolated alpha counts only between two endpoints of 255 (no rounding rule can move it). Done at upload
/// time, in the upload's own read buffer: the pack (card space, its hash, the boot) is unchanged and the switch needs no second pack.
/// SHEPHERD_K141_DXT1_CHECK=1 (Mac / tools builds) decodes every converted image both ways and compares every RGBA byte.
///
/// The census (SHEPHERD_K141_TEXCENSUS=&lt;frame,frame,...&gt;, any build, off by default): at those frames one line per texture the backend holds --
/// size, format, bytes, the asset's name and pack image, the frame and scene of its first upload, the last frame a draw asked for it and the last
/// frame the backend drew it -- then the totals by kind and by "drawn in the last 300 frames or not".
///
/// Master switch: SHEPHERD_K141_TEXMEM=0 = both rows off (kit 14). Lines: "[k141] texmem" (engine.log; at the frames of SHEPHERD_CHECKPOINTS one
/// "[k141] CP&lt;frame&gt; texmem" status line).</summary>
[ProfileOnly]
public static class K141TexMem
{
    static readonly bool Master = Environment.GetEnvironmentVariable("SHEPHERD_K141_TEXMEM") != "0";
    /// <summary>Row A: frames without a draw after which a pack texture's GPU copy is released (0 = row A off).</summary>
    public static readonly int Idle = Master ? Int("SHEPHERD_K141_TEXIDLE", 300) : 0;
    /// <summary>Row A at a change of the active scene: the shorter rule (never under 6: vitaGL's purge rule + the pipeline's frame).</summary>
    public static readonly int SceneIdle = Math.Max(6, Math.Min(Idle, Int("SHEPHERD_K141_TEXIDLE_SCENE", 30)));
    const int ScanEvery = 30;
    /// <summary>Row B: opaque DXT5 images uploaded as DXT1 -- OFF unless SHEPHERD_K141_DXT1=1 (kit 14.1: on the intro's route no DXT5 image is opaque,
    /// 0 of 145; the row saves nothing there, so the kit carries no arm for it).</summary>
    public static readonly bool Dxt1 = Master && Environment.GetEnvironmentVariable("SHEPHERD_K141_DXT1") == "1";
    /// <summary>Row B check (test only): every converted image decoded as BC3 and as BC1 on the CPU and compared, RGBA byte for byte.</summary>
    public static readonly bool Dxt1Check = Environment.GetEnvironmentVariable("SHEPHERD_K141_DXT1_CHECK") == "1";
    /// <summary>Negative control (test only): the first converted block's c0 has its lowest bit flipped after the conversion: the check and a
    /// picture compare must fail.</summary>
    public static readonly bool Dxt1NegCtl = Environment.GetEnvironmentVariable("SHEPHERD_K141_DXT1_NEGCTL") == "1";
    /// <summary>Negative control (test only): row A frees a GPU copy and points the texture's handle cache at a name the backend never made, for
    /// good: the scan lets go of the texture (never freed twice, never repaired), so every later draw of it draws nothing (the backend skips an
    /// unknown name) and nothing is uploaded again -- a picture compare must fail wherever a released texture is drawn again.</summary>
    static readonly bool IdleNegCtl = Environment.GetEnvironmentVariable("SHEPHERD_K141_TEXIDLE_NEGCTL") == "1";
    static uint _negName = 0x7E000000u;
    /// <summary>Test only: SHEPHERD_K141_TEXLOG=1 logs every re-upload (default: the first 40 and every one over 50 ms).</summary>
    static readonly bool LogAll = Environment.GetEnvironmentVariable("SHEPHERD_K141_TEXLOG") == "1";
    static readonly HashSet<int> CensusAt = Frames("SHEPHERD_K141_TEXCENSUS");
    static readonly HashSet<int> CheckpointAt = Frames("SHEPHERD_CHECKPOINTS");
    /// <summary>SceneRenderer.Frame calls <see cref="FrameStart"/> only when this is true.</summary>
    public static readonly bool On = Idle > 0 || CensusAt.Count > 0 || Dxt1;

    static int Int(string name, int def) => int.TryParse(Environment.GetEnvironmentVariable(name), out var v) && v >= 0 ? v : def;
    static HashSet<int> Frames(string name)
    {
        var s = new HashSet<int>();
        foreach (var p in (Environment.GetEnvironmentVariable(name) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            if (int.TryParse(p, out var f) && f >= 0) s.Add(f);
        return s;
    }

    // ---------------- row A ----------------
    static readonly List<NTexture> _tracked = new();
    static int _lastScan = int.MinValue, _lastScene = int.MinValue, _said; static bool _saidK13, _mtSeen;
    public static int Releases, Reuploads, ReleaseBatches; public static long ReleasedBytes, ReuploadBytes; public static double ReuploadMs, ReuploadMaxMs, ReuploadSyncMs;
    static string _maxName;

    /// <summary>SceneRenderer.Handle, before its pack upload: the pack source this copy (plain or SDF) comes back from when row A released it and the
    /// game has not changed the texture since (its Version), else null (Handle's own rules). The copy then comes from the SAME pack image whatever
    /// CPU pixels the game read or wrote since the release (GetPixels keeps CPU pixels, SetPixel without Apply drops the source, and neither
    /// changes the Version): kit 14 kept serving that copy until the next Apply, so the texture shows what it showed in kit 14.</summary>
    internal static Shepherd.Assets.TextureDecoder.TextureSource ReleasedSrc(NTexture t, bool sdf)
    {
        if (!(sdf ? t.TmRelS : t.TmRelP)) return null;
        if (t.TmVer != t.Version) { t.TmRelP = t.TmRelS = false; t.TmSrc = null; return null; }   // (changed since the release: Handle's own path, as in kit 14)
        return t.TmSrc;
    }

    /// <summary>SceneRenderer.Handle, before a re-upload (<see cref="ReleasedSrc"/> not null) with the MT pipeline (SHEPHERD_MT_RENDER=1): a create
    /// waits for the render thread and runs the commands this frame recorded so far (MtBackend.Sync) before it uploads; that sync is made here,
    /// first, so the re-upload's time is the pack read + the upload alone. The same commands run in the same order before the same create (the
    /// create's own sync then finds nothing to run). Returns the sync's ticks (0: single-threaded).</summary>
    internal static long SyncBeforeReupload()
    {
        if (MtRender.Cur is not { } m) return 0;
        _mtSeen = true;
        long t0 = Stopwatch.GetTimestamp(); m.Sync(); return Stopwatch.GetTimestamp() - t0;
    }

    /// <summary>SceneRenderer.Handle, after a pack upload (the GPU-image path): the texture joins the list row A scans; a copy row A released
    /// (<paramref name="src"/> = <see cref="ReleasedSrc"/>) counts as a re-upload (its time: the pack read + the upload, measured around
    /// PackAssets.Upload; <paramref name="syncTicks"/> = the MT pipeline's commands run before it, not counted).</summary>
    internal static void Uploaded(NTexture t, IntPtr h, bool sdf, Shepherd.Assets.TextureDecoder.TextureSource src, long ticks, long syncTicks)
    {
        if (h == IntPtr.Zero) return;
        if (t.TmDrawn == int.MinValue) t.TmDrawn = Runtime.Time.FrameCount;
        if (!t.TmTracked) { t.TmTracked = true; _tracked.Add(t); }
        if (t.TmUpFrame < 0) { t.TmUpFrame = Runtime.Time.FrameCount; t.TmUpScene = SceneName(); }
        if (src == null) return;
        if (sdf) t.TmRelS = false; else t.TmRelP = false;
        if (!t.TmRelP && !t.TmRelS) t.TmSrc = null;
        t.TmReuploads++; Reuploads++;
        MtRender.SyncForRead();   // (SHEPHERD_MT_RENDER=1: the render thread may be running this frame's commands -- a recorded release removes a backend entry -- while the size is read)
        double ms = ticks * 1000.0 / Stopwatch.Frequency, sms = syncTicks * 1000.0 / Stopwatch.Frequency; long b = Bytes(h);
        ReuploadMs += ms; ReuploadBytes += b; ReuploadSyncMs += sms; if (ms > ReuploadMaxMs) { ReuploadMaxMs = ms; _maxName = t.Name; }
        if (Reuploads <= 40 || ms > 50 || LogAll) Log.Info($"[k141] f{Runtime.Time.FrameCount} texmem: '{t.Name}'{(sdf ? " [sdf]" : "")} {src.Image} uploaded again from the pack in {ms:F2} ms ({b / 1024} KiB; its copy was released {t.TmReleases} time(s); re-uploads so far {Reuploads}, {ReuploadBytes / 1048576.0:F1} MiB, {ReuploadMs:F0} ms{(MtRender.Cur != null ? $"; the frame's recorded commands run first: {sms:F2} ms, not counted" : "")})");
    }

    static string SceneName() => Runtime.Scenes.All.TryGetValue(Runtime.Scenes.ActiveHandle, out var s) ? s.Name : "?";

    /// <summary>A texture row A may release: a live asset texture whose only source is a pack GPU image, not a render target, not solid, never
    /// written by the game (no CPU pixels, its source kept), with a current upload.</summary>
    static bool Releasable(NTexture t) =>
        !t.IsRenderTexture && !t.Solid && t.Rgba == null && t.Src?.Image is { TopDown: true } && !t.DecodeFailed;

    static long Bytes(IntPtr h) => h != IntPtr.Zero && MtRender.Inner(SceneRenderer.G) is GlBackend gl ? gl.K141Bytes(h) : 0;

    /// <summary>The start of SceneRenderer.Frame, after the MT pipeline's FrameStart (the render thread has finished the previous frame).</summary>
    public static void FrameStart()
    {
        int f = Runtime.Time.FrameCount;
        if (CensusAt.Contains(f)) Census(f);
        if (Idle > 0) Scan(f);
        if (CheckpointAt.Contains(f)) { MtRender.SyncForRead(); Log.Info($"[k141] CP{f} texmem: {Status()}"); }
    }

    static void Scan(int f)
    {
        bool scene = Runtime.Scenes.ActiveHandle != _lastScene;
        if (!scene && f - _lastScan < ScanEvery) return;
        _lastScan = f; _lastScene = Runtime.Scenes.ActiveHandle;
        int idle = scene ? SceneIdle : Idle, n = 0; long bytes = 0;
        MtRender.SyncForRead();   // (the backend's sizes are read below; SHEPHERD_MT_RENDER=1: the render thread is between frames here)
        if (!_saidK13 && Runtime.K13Unload.Active) { _saidK13 = true; Log.Info("[k141] texmem: SHEPHERD_K13_UNLOAD=1 with row A ON -- row A's list holds the texture records it tracks (from their upload until the scan after their GPU copy is released), so kit 13's release keeps any of them it finds unreached in that time"); }
        for (int i = _tracked.Count - 1; i >= 0; i--)
        {
            var t = _tracked[i];
            if (f - t.TmDrawn < idle) continue;
            bool live = !t.Destroyed && Releasable(t);
            if (!t.Destroyed && !live) continue;   // (written since its upload, or a target now: Handle's own rules own it)
            if (IdleNegCtl && !t.Destroyed)
            {   // (test only: each copy freed once, its handle a name the backend never made, the texture out of the list for good)
                bool hit = false;
                if (t.Cached && t.CacheH != IntPtr.Zero && t.CacheV == t.Version) { SceneRenderer.G.DestroyTexture(t.CacheH); t.CacheH = (IntPtr)(long)_negName++; hit = true; }
                if (t.CachedSdf && t.CacheHSdf != IntPtr.Zero && t.CacheVSdf == t.Version) { SceneRenderer.G.DestroyTexture(t.CacheHSdf); t.CacheHSdf = (IntPtr)(long)_negName++; hit = true; }
                if (hit) { n++; t.TmReleases++; t.TmTracked = false; _tracked.RemoveAt(i); }
                continue;
            }
            bool p = false, s = false;
            if (t.Cached && t.CacheH != IntPtr.Zero && (t.Destroyed || t.CacheV == t.Version)) { bytes += Bytes(t.CacheH); SceneRenderer.G.DestroyTexture(t.CacheH); t.Cached = false; t.CacheH = IntPtr.Zero; p = true; }
            if (t.CachedSdf && t.CacheHSdf != IntPtr.Zero && (t.Destroyed || t.CacheVSdf == t.Version)) { bytes += Bytes(t.CacheHSdf); SceneRenderer.G.DestroyTexture(t.CacheHSdf); t.CachedSdf = false; t.CacheHSdf = IntPtr.Zero; s = true; }
            if (p || s)
            {
                n++; t.TmReleases++;
                if (!t.Destroyed)
                {   // (which copies come back from which pack source: ReleasedSrc; a copy released at an older Version no longer counts)
                    if (t.TmVer != t.Version) t.TmRelP = t.TmRelS = false;
                    t.TmRelP |= p; t.TmRelS |= s; t.TmSrc = t.Src; t.TmVer = t.Version;
                }
            }
            if (t.Destroyed || !(p || s)) { if (!t.Cached && !t.CachedSdf) { t.TmTracked = false; _tracked.RemoveAt(i); } }   // (re-joins at its next upload)
        }
        if (n == 0) return;
        Releases += n; ReleasedBytes += bytes; ReleaseBatches++;
        if (++_said <= 60 || scene) Log.Info($"[k141] f{f} texmem: released the GPU copies of {n} pack textures not drawn for {idle}+ frames ({bytes / 1048576.0:F2} MiB{(scene ? $", the active scene is now '{SceneName()}'" : "")}) -- {Status()}");
    }

    static string Status()
    {
        long res = 0; int nr = 0;
        foreach (var t in _tracked) { if (t.Cached) { res += Bytes(t.CacheH); nr++; } if (t.CachedSdf) { res += Bytes(t.CacheHSdf); nr++; } }
        return $"row A {(Idle > 0 ? $"ON (idle {Idle}, scene change {SceneIdle} frames)" : "off")}, row B {(Dxt1 ? "ON" : "off")}; pack textures with a GPU copy {nr} ({res / 1048576.0:F1} MiB); released {Releases} ({ReleasedBytes / 1048576.0:F1} MiB in {ReleaseBatches} scans); uploaded again {Reuploads} ({ReuploadBytes / 1048576.0:F1} MiB, {ReuploadMs:F0} ms, slowest {ReuploadMaxMs:F1} ms{(_maxName != null ? $" '{_maxName}'" : "")}{(_mtSeen ? $"; the MT pipeline's commands run before them {ReuploadSyncMs:F0} ms, not counted" : "")}); DXT5 uploaded as DXT1 {Dxt1Images} ({Dxt1Saved / 1048576.0:F1} MiB saved), DXT5 kept {Dxt5Kept} ({Dxt5KeptNotOpaque} with alpha, {Dxt5KeptInterp} opaque only by rounding), conversion {Dxt1Ms:F0} ms";
    }

    /// <summary>PackAssets.Report (the end).</summary>
    public static void Report() { if (On) Log.Info($"[k141] texmem at the end: {Status()}{(Dxt1Check ? $"; DXT1 check: {Dxt1Checked} images compared, {Dxt1Mismatch} with differing texels" : "")}"); }

    // ---------------- row B ----------------
    public static int Dxt1Images, Dxt5Kept, Dxt5KeptNotOpaque, Dxt5KeptInterp, Dxt1Checked, Dxt1Mismatch; public static long Dxt1Saved; public static double Dxt1Ms;

    /// <summary>Row B on a DXT5 image's mip-0 blocks (16 bytes each, <paramref name="length"/> bytes): true = every texel's alpha is 255 by every
    /// decoder's rules, and the image is now BC1 blocks in the first length / 2 bytes (the rest is left as it was). False = nothing written.</summary>
    public static unsafe bool OpaqueDxt5ToDxt1(byte* b, int length)
    {
        if (length <= 0 || length % 16 != 0) return false;
        long t0 = Stopwatch.GetTimestamp();
        int n = length / 16, why = 0;
        for (int i = 0; i < n && why == 0; i++) why = AlphaAll255(b + i * 16);
        if (why != 0)
        {
            Dxt5Kept++; if (why == 1) Dxt5KeptNotOpaque++; else Dxt5KeptInterp++;
            Dxt1Ms += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            return false;
        }
        for (int i = 0; i < n; i++)
        {
            byte* s = b + i * 16 + 8, d = b + i * 8;   // (d <= s: forward in place)
            uint c0 = (uint)(s[0] | (s[1] << 8)), c1 = (uint)(s[2] | (s[3] << 8));
            uint idx = (uint)(s[4] | (s[5] << 8) | (s[6] << 16) | (s[7] << 24));
            if (c0 < c1) { (c0, c1) = (c1, c0); idx ^= 0x55555555u; }
            else if (c0 == c1) idx = 0;
            d[0] = (byte)c0; d[1] = (byte)(c0 >> 8); d[2] = (byte)c1; d[3] = (byte)(c1 >> 8);
            d[4] = (byte)idx; d[5] = (byte)(idx >> 8); d[6] = (byte)(idx >> 16); d[7] = (byte)(idx >> 24);
        }
        if (Dxt1NegCtl) b[0] ^= 1;   // (test only: c0's lowest blue bit in the first block)
        Dxt1Images++; Dxt1Saved += length / 2;
        Dxt1Ms += (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        return true;
    }

    /// <summary>0 = every texel of this BC3 alpha block is 255 by every decoder's rules; 1 = some texel is below 255; 2 = 255 only through an
    /// interpolated value (a rounding rule decides it: kept as DXT5).</summary>
    static unsafe int AlphaAll255(byte* a)
    {
        int a0 = a[0], a1 = a[1];
        ulong bits = (ulong)a[2] | ((ulong)a[3] << 8) | ((ulong)a[4] << 16) | ((ulong)a[5] << 24) | ((ulong)a[6] << 32) | ((ulong)a[7] << 40);
        int r = 0;
        for (int i = 0; i < 16; i++)
        {
            int k = (int)((bits >> (3 * i)) & 7);
            bool sure = k == 0 ? a0 == 255 : k == 1 ? a1 == 255 : a0 <= a1 ? (k == 7 || (k < 6 && a0 == 255 && a1 == 255)) : false;
            if (sure) continue;
            int v = a0 > a1 ? (k == 0 ? a0 : k == 1 ? a1 : ((8 - k) * a0 + (k - 1) * a1 + 3) / 7) : (k == 0 ? a0 : k == 1 ? a1 : k == 6 ? 0 : k == 7 ? 255 : ((6 - k) * a0 + (k - 1) * a1 + 2) / 5);
            if (v < 255) return 1;
            r = 2;
        }
        return r;
    }

#if !SHEPHERD_EBOOT
    /// <summary>SHEPHERD_K141_DXT1_CHECK=1: the converted BC1 blocks decoded against the original BC3 blocks (the engine's CPU decoders), every RGBA byte.</summary>
    public static void Check(string name, ReadOnlySpan<byte> bc3, ReadOnlySpan<byte> bc1, int w, int h)
    {
        var a = Shepherd.Assets.TextureDecoder.Decode(bc3.ToArray(), w, h, Shepherd.Assets.TextureFormat.DXT5);
        var c = Shepherd.Assets.TextureDecoder.Decode(bc1.ToArray(), w, h, Shepherd.Assets.TextureFormat.DXT1);
        int bad = 0, first = -1; for (int i = 0; i < a.Length; i++) if (a[i] != c[i]) { bad++; if (first < 0) first = i; }
        Dxt1Checked++; if (bad > 0) Dxt1Mismatch++;
        Log.Info($"[k141] DXT1 check '{name}' {w}x{h}: {bad} of {a.Length} RGBA bytes differ{(bad > 0 ? $" (first at texel {first / 4}: BC3 {a[first & ~3]},{a[(first & ~3) + 1]},{a[(first & ~3) + 2]},{a[(first & ~3) + 3]} vs BC1 {c[first & ~3]},{c[(first & ~3) + 1]},{c[(first & ~3) + 2]},{c[(first & ~3) + 3]}) -- FAIL" : " -- identical")}");
    }
#endif

#if !SHEPHERD_EBOOT
    /// <summary>SHEPHERD_K141_DXT1_CHECK=1, a DXT5 image row B kept: how far from opaque it is (the CPU decoder's alpha: texels under 255, under 128,
    /// zero; blocks with every texel 255).</summary>
    public static void AlphaStats(string name, ReadOnlySpan<byte> bc3, int w, int h)
    {
        var a = Shepherd.Assets.TextureDecoder.Decode(bc3.ToArray(), w, h, Shepherd.Assets.TextureFormat.DXT5);
        long under = 0, half = 0, zero = 0; int n = w * h;
        for (int i = 0; i < n; i++) { int v = a[i * 4 + 3]; if (v < 255) under++; if (v < 128) half++; if (v == 0) zero++; }
        int blocks = bc3.Length / 16, op = 0; unsafe { fixed (byte* p = bc3) for (int i = 0; i < blocks; i++) if (AlphaAll255(p + i * 16) == 0) op++; }
        Log.Info($"[k141] DXT5 kept '{name}' {w}x{h}: {under} of {n} texels have alpha < 255 ({100.0 * under / n:F2} %), {half} < 128, {zero} = 0; {op} of {blocks} blocks opaque");
        // the converter on this image's real colour blocks: a copy whose alpha blocks say 255 everywhere (a0 = a1 = 255, every index 0), converted and
        // decoded both ways -- the colour remap (as is / swapped / one colour) exercised on every block kind the game's images hold
        var c = bc3.ToArray(); int sw = 0, eq = 0;
        for (int i = 0; i < blocks; i++)
        {
            c[i * 16] = 255; c[i * 16 + 1] = 255; for (int k = 2; k < 8; k++) c[i * 16 + k] = 0;
            int c0 = c[i * 16 + 8] | (c[i * 16 + 9] << 8), c1 = c[i * 16 + 10] | (c[i * 16 + 11] << 8); if (c0 < c1) sw++; else if (c0 == c1) eq++;
        }
        var opq = (byte[])c.Clone(); bool ok; unsafe { fixed (byte* p = c) ok = OpaqueDxt5ToDxt1(p, c.Length); }
        Dxt1Images--; Dxt1Saved -= c.Length / 2;   // (a self-test: not an upload)
        if (!ok) { Log.Info($"[k141] DXT1 self-test '{name}': the opaque copy was refused -- FAIL"); Dxt1Checked++; Dxt1Mismatch++; return; }
        Log.Info($"[k141] DXT1 self-test '{name}' (an opaque copy: {sw} of {blocks} colour blocks with c0 < c1, {eq} with c0 == c1):");
        Check(name + " [opaque copy]", opq, c.AsSpan(0, c.Length / 2), w, h);
        // and the swap path, which the game's encoder never needs (its BC3 colour blocks have c0 >= c1): every c0 > c1 block of the opaque copy written
        // the other way round (endpoints swapped, indices XOR 1 -- the same BC3 colours), converted, compared with the opaque copy's own decode
        var sc = (byte[])opq.Clone(); int nsw = 0;
        for (int i = 0; i < blocks; i++)
        {
            int o = i * 16 + 8, c0 = sc[o] | (sc[o + 1] << 8), c1 = sc[o + 2] | (sc[o + 3] << 8); if (c0 <= c1) continue;
            (sc[o], sc[o + 1], sc[o + 2], sc[o + 3]) = (sc[o + 2], sc[o + 3], sc[o], sc[o + 1]);
            for (int k = 4; k < 8; k++) sc[o + k] ^= 0x55;
            nsw++;
        }
        if (nsw == 0) return;
        bool ok2; unsafe { fixed (byte* p = sc) ok2 = OpaqueDxt5ToDxt1(p, sc.Length); }
        Dxt1Images--; Dxt1Saved -= sc.Length / 2;
        if (!ok2) { Log.Info($"[k141] DXT1 self-test '{name}': the swapped copy was refused -- FAIL"); Dxt1Checked++; Dxt1Mismatch++; return; }
        Log.Info($"[k141] DXT1 self-test '{name}' (the swapped copy: {nsw} blocks written with c0 < c1):");
        Check(name + " [swapped copy]", opq, sc.AsSpan(0, sc.Length / 2), w, h);
    }
#endif

    // ---------------- the census ----------------
    /// <summary>One texture of the backend for the census (a class, not a value tuple: no new generic instantiation in the AOT image).</summary>
    public sealed class TexRow { public uint Id; public int W, H, Kind, Seen; public long Bytes; public NTexture T; public bool Sdf; }
    static void Census(int f)
    {
        if (MtRender.Inner(SceneRenderer.G) is not GlBackend gl) { Log.Info($"[k141] census f{f}: not a GL backend"); return; }
        MtRender.SyncForRead();
        var all = new List<TexRow>(); gl.K141Textures(all);
        int bframe = gl.K141Frame;
        var byH = new Dictionary<uint, TexRow>(); foreach (var r in all) byH[r.Id] = r;
        foreach (var o in Objects.All)
            if (o is NTexture t)
            {
                if (t.Cached && t.CacheH != IntPtr.Zero && byH.TryGetValue((uint)t.CacheH, out var r1)) { r1.T = t; r1.Sdf = false; }
                if (t.CachedSdf && t.CacheHSdf != IntPtr.Zero && byH.TryGetValue((uint)t.CacheHSdf, out var r2)) { r2.T = t; r2.Sdf = true; }
                if (t.RtTarget != IntPtr.Zero && byH.TryGetValue((uint)t.RtTarget, out var r3)) { r3.T = t; r3.Sdf = false; }
            }
        all.Sort((x, y) => y.Bytes.CompareTo(x.Bytes));
        Log.Info($"[k141] census f{f} (backend frame {bframe}) scene '{SceneName()}': {all.Count} textures in the backend; columns: id w x h kind KiB | asset name | pack image | first upload f@scene | last handle f (ago) | last drawn backend f (ago) | releases / re-uploads");
        var keys = new List<string>(); var sum = new Dictionary<string, long[]>(); long total = 0;
        foreach (var x in all)
        {
            string kind = x.Kind == 0 ? "RGBA8" : x.Kind == 1 ? "A8" : x.Kind == 2 ? "DXT" : x.Kind == 3 ? "target" : "?";
            string name = "-", img = "-", up = "-", drawn = "-", rel = "-", cls;
            bool recent = x.Seen >= 0 && bframe - x.Seen < 300;
            var t = x.T;
            if (t != null)
            {
                name = (t.Name ?? "") + (x.Sdf ? " [sdf]" : "") + (t.Destroyed ? " [destroyed]" : "") + (t.IsRenderTexture ? " [RT]" : "");
                img = t.Src?.Image?.ToString() ?? (t.Rgba != null ? "CPU pixels" : "no source");
                up = t.TmUpFrame >= 0 ? "f" + t.TmUpFrame + "@" + t.TmUpScene : "-";
                drawn = t.TmDrawn == int.MinValue ? "never" : "f" + t.TmDrawn + " (" + (f - t.TmDrawn) + ")";
                rel = t.TmReleases + "/" + t.TmReuploads;
                cls = t.IsRenderTexture ? "render texture" : t.Src?.Image is { TopDown: true } ? (t.Rgba == null ? "pack" : "pack + CPU pixels") : t.Rgba != null ? "CPU pixels (runtime / written)" : "other asset";
                if (t.TmUpScene != null) cls += " from " + t.TmUpScene;
            }
            else cls = x.Kind == 3 ? "backend target" : "backend-only (white, video, grab, solid)";
            cls += recent ? ", drawn in the last 300 frames" : ", NOT drawn in the last 300 frames";
            string k = kind + " | " + cls;
            if (!sum.TryGetValue(k, out var c)) { sum[k] = c = new long[2]; keys.Add(k); }
            c[0]++; c[1] += x.Bytes; total += x.Bytes;
            Log.Info($"[k141] tex {x.Id} {x.W}x{x.H} {kind} {x.Bytes / 1024} | {name} | {img} | {up} | {drawn} | {(x.Seen < 0 ? "never" : "f" + x.Seen + " (" + (bframe - x.Seen) + ")")} | {rel}");
        }
        keys.Sort((x, y) => sum[y][1].CompareTo(sum[x][1]));
        foreach (var k in keys) Log.Info($"[k141] census f{f} total: {k}: {sum[k][0]} textures, {sum[k][1] / 1048576.0:F2} MiB");
        Log.Info($"[k141] census f{f} all: {all.Count} textures, {total / 1048576.0:F2} MiB");
    }
}
