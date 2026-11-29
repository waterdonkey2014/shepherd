using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Shepherd.Engine.Native;
using UnityEngine;
using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

// menu-speed, stage "multicore render-prep pipeline" (PLAN V10b; vita/notes/engine-pass-speed.md section 14). SHEPHERD_MT_RENDER=1, default off.
//
// Frame N is recorded on the main thread exactly as before -- layout, NotifyRectChanges, the uGUI rebuild (game code), the world pass's
// scan (registry walk, property reads, culling, sort keys, sort), the FX policy, texture handles, the Stylizer's parameter lookup and the UI
// pass all run where and when they ran -- but the backend calls go into a command list (MtBackend, the proxy SceneRenderer.G points at), and
// each screen-camera world draw is captured as its inputs instead of being built: the sprite's geometry arrays (the engine only ever
// replaces them; a sprite whose arrays game code holds is copied), a copy of the mesh's channel arrays (Spine rewrites them in place every
// frame), the world matrix, view-projection, pixel rect, tint, blend and the texture handle (taken now when taking it has no side effects;
// otherwise the draw is built now, in order). At the end of the frame the list goes to the render thread, which builds those draws (the same
// WorldEmitter code: projection, colour, uv, index filter, near/far clipping) while the main thread runs frame N+1's logic. The next frame's
// render starts by waiting for it (FrameStart).
//
// Who calls the backend (SHEPHERD_MT_SUBMIT, default by backend):
// - worker (the null backend): the render thread also replays the whole list into the backend (its batching, vertex copy, index
//   rebasing, Stylizer pass, end of frame) -- the PLAN's shape, a render thread that owns the GPU API (vitaGL on USER_1, after the device test)
// - main (SDL and GL on the Mac: SDL3 says SDL_GL_MakeCurrent / SDL_GL_SwapWindow / SDL_RenderGeometry "should only be called on the main
//   thread"): the render thread only builds the vertices into the list; the main thread hands the finished list to the API at FrameStart
// Any call that needs the backend's answer or its pixels now (CreateTexture / CreateTarget / the compressed and alpha8 uploads, ReadPixels,
// Screenshot, Finish, SDL's CPU Stylizer) first waits for the render thread and runs everything recorded before it, in order, then itself:
// the backend sees exactly the single-threaded call sequence (SHEPHERD_MT_CHECK=1 proves it per frame, Render/MtCheck.cs).
//
// Invariants: nothing the render thread reads is written by the main thread before FrameStart (the captured arrays are the list's own or
// never written in place -- the first time game code is handed a sprite's arrays, NSprite.Share waits for the render thread; the replay's
// WorldEmitter, the list being replayed and, submit=worker, the backend belong to the render thread until FrameStart); the render thread runs
// no game code and touches no engine record. LastDraws / LastTris / LastClipTris / LastDropTris and the SHEPHERD_STREAM_HASH line of frame N
// are completed by the replay (read them after a sync point: Screenshot does one).
// Exceptions: one when a recorded call runs (a captured build, or the backend) is logged and drops the rest of the SceneRenderer.Frame try
// block it was recorded in (a screen camera's DrawWorld, the Stylizer, the UI pass), as the single-threaded pass stops there; the calls after
// it run. What the main thread did while recording the rest of that block (counters, texture uploads for draws it built itself) has happened.
// The vertex builds have no throwing path for the inputs captured (non-null arrays; every index and channel access is bounds-checked).
// Memory: the commands, the captures' values and the copies of the UI pass's vertices (and of the draws built on the main thread) are native,
// per list (CmdList), outside the GC heap; the managed part is the captures' reference slots, the mesh snapshots (Pool) and the replay's build
// buffers, ~100 KiB at the Main Menu (the [mt] window memory line).
// One frame of latency: frame N reaches the backend while frame N+1's logic runs (submit=worker), or at frame N+1's render (submit=main);
// the sequence of images is unchanged. Unity's own multithreaded rendering has the same one-frame offset.
[ProfileOnly]
public static class MtRender
{
    /// <summary>SHEPHERD_MT_RENDER=1: the pipeline (default off until the owner's device test).</summary>
    public static readonly bool Requested = Environment.GetEnvironmentVariable("SHEPHERD_MT_RENDER") == "1";
    /// <summary>SHEPHERD_MT_CHECK=1 (check runs only; slow): MtCheck compares the calls the backend received with the single-threaded sequence.</summary>
    public static readonly bool CheckOn = Requested && Environment.GetEnvironmentVariable("SHEPHERD_MT_CHECK") == "1";
    /// <summary>SHEPHERD_MT_CPU=1 (macOS): per-thread CPU time over the SimStats window ([mt] lines; also with the pipeline off).</summary>
    public static readonly bool CpuOn = Environment.GetEnvironmentVariable("SHEPHERD_MT_CPU") == "1" && OperatingSystem.IsMacOS();
    /// <summary>The proxy while the pipeline runs (null: single-threaded rendering, the default).</summary>
    internal static MtBackend Cur;

    /// <summary>Boot: the backend SceneRenderer draws through. The pipeline wraps the null, GL and SDL backends (not compare mode).</summary>
    public static IRenderBackend Wrap(IRenderBackend g)
    {
        if (!Requested || g == null) return g;
        if (g is not (NullBackend or GlBackend or Gfx)) { Log.Info($"[mt] SHEPHERD_MT_RENDER=1: not for the '{g.Name}' backend (compare mode); rendering stays single-threaded"); return g; }
        // who calls the backend: the render thread where the API allows it -- the null backend, and GL on the shepgl host (vitaGL: one global
        // context, usable from any thread one at a time; the Mac rehearsal's CGL context is made current on the render thread) -- else the main
        // thread (SDL3's GL context and SDL_Renderer: "should only be called on the main thread")
        var env = Environment.GetEnvironmentVariable("SHEPHERD_MT_SUBMIT");
        bool can = g is NullBackend || (g is GlBackend && ShepGl.On);
        bool worker = can && env != "main";
        if (env == "worker" && !can) Log.Info($"[mt] SHEPHERD_MT_SUBMIT=worker is not available for '{g.Name}' here (SDL3: its GL context and renderer are main-thread only): the main thread submits");
        var m = g is IGpuStylizer ? new MtBackendGpu(g, worker) : new MtBackend(g, worker);
        Cur = m;
        Log.Info($"[mt] multicore render pipeline ON: backend {g.Name}, the render thread builds the world vertices{(worker ? " and runs the backend" : "; the main thread submits to the backend")}; one frame of latency" + (CheckOn ? "; SHEPHERD_MT_CHECK=1" : ""));
        return m;
    }

    /// <summary>The real backend behind <paramref name="g"/> (no sync: for read-only counters on the main thread).</summary>
    public static IRenderBackend Inner(IRenderBackend g) => g is MtBackend m ? m.R : g;
    /// <summary>Before the main thread reads the backend's own state (a heartbeat's texture census, vitaGL's pools): with submit=worker the
    /// render thread may be using it, so wait for it (a sync point).</summary>
    public static void SyncForRead() { if (Cur is { WorkerSubmits: true } m) m.Sync(); }

    // ---------------- per-thread CPU (SHEPHERD_MT_CPU=1, macOS) and the window summary ----------------
    [DllImport("/usr/lib/libSystem.B.dylib", EntryPoint = "clock_gettime_nsec_np")] static extern ulong ClockNs(uint clock);
    const uint CLOCK_THREAD_CPUTIME_ID = 16;   // macOS <time.h>
    [MethodImpl(MethodImplOptions.NoInlining)] internal static long ThreadCpuNs() => CpuOn ? (long)ClockNs(CLOCK_THREAD_CPUTIME_ID) : 0;
    static long _winMainCpu0, _winFrames;
    /// <summary>SimStats: the window's first frame starts.</summary>
    public static void WindowStart() { _winMainCpu0 = ThreadCpuNs(); Cur?.WindowStart(); _winFrames = 0; }
    public static void WindowFrame() => _winFrames++;
    /// <summary>SimStats: the window's last frame ended: [mt] lines.</summary>
    public static void WindowEnd()
    {
        long n = Math.Max(1, _winFrames);
        double mainCpu = CpuOn ? (ThreadCpuNs() - _winMainCpu0) / 1e6 / n : double.NaN;
        if (Cur != null) Cur.WindowEnd(n, mainCpu);
        else if (CpuOn) Log.Info($"[mt] window ({n} frames): single-threaded rendering; CPU main thread {mainCpu:F3} ms/frame");
    }

    /// <summary>The replay's sink: a built world draw goes to the backend (direct) or into the list (submit=main).</summary>
    internal sealed class Sink
    {
        internal MtBackend B; internal CmdList L; internal int I; internal bool Direct;
        /// <summary>SHEPHERD_MT_CHECK=1: the single-threaded reference build of a captured draw, recorded into L.Ref with this texture handle.</summary>
        internal bool Capture; internal IntPtr CapTex;
        /// <summary>Kit 14.2 world (K142World): the draw being built is a lit capture -- the lit model, this sink's own scratch for it (one context
        /// per sink: the render thread's, or the check's on the main thread), the capture's camera-pass floats and its draw floats (L's colour
        /// arena at LitAt), the emitter whose clip positions it shades from. LitFog: the counts Shade returned (SceneRenderer.ShadingStats).</summary>
        internal bool LitOn; internal ILitShadingMt LitM; internal object LitCtx; internal float[] LitPass; internal int LitAt; internal WorldEmitter Em; internal long LitFog, LitShaded;
        FColor[] _add = new FColor[64], _addEnc = new FColor[64]; float[] _litDraw = new float[8]; bool _fpSaid;
        // kit 14.3 lit (K143Lit): the lit model's GPU form -- a draw's per-vertex stream followed by its tail (the draw's vec4, the camera pass's
        // uniforms); LitGpu = the draws this sink handed the lit program
        FColor[] _gps = new FColor[64], _gpu = new FColor[K143Lit.MaxTail]; internal long LitGpu;
        public void Draw(Vertex[] v, int nv, int[] ib, int ni, uint blend, bool sdf)
        {
            if (ni - ni % 3 < 3) return;   // SubmitIdx's early-out (whole triangles only)
            ni -= ni % 3;
            if (LitOn && !sdf) { DrawLit(v, nv, ib, ni, blend, null); return; }   // kit 14.2 world: SubmitIdx's lit branch (LitDraw)
            var vs = new Span<Vertex>(v, 0, nv); var ix = new Span<int>(ib, 0, ni);
            if (Capture) { L.Ref.Add(MtCheck.Draw, CapTex, blend, sdf, v: vs, idx: ix); return; }
            ref var c = ref L[I];
            if (Direct) B.Call(L, MtCheck.Draw, c.Tex, blend, sdf, vs, ix);
            else { c.Out = true; c.A = L.PutV(vs); c.B = nv; c.C = L.PutI(ix); c.D = ni; }
            SceneRenderer.LastDraws++; SceneRenderer.LastTris += ni / 3;
            if (c.Live >= 0) L.Live.Fill(c.Live, c.Tex, blend, sdf, vs, ix);
        }
        /// <summary>Kit #13 looks (K13Looks.Persp, WorldEmitter.Out): a world draw built here with each vertex's clip w. The check mode's reference
        /// (SHEPHERD_MT_CHECK) records it as a plain draw, as the executed side does (the w is not compared there).</summary>
        public void DrawW(Vertex[] v, int nv, int[] ib, int ni, uint blend, float[] w)
        {
            if (LitOn) { if (ni - ni % 3 < 3) return; ni -= ni % 3; DrawLit(v, nv, ib, ni, blend, w); return; }   // kit 14.2 world: SubmitIdxW's lit branch
            if (Capture || B.R is not IK13Persp) { K13Looks.PerspFallback++; Draw(v, nv, ib, ni, blend, false); return; }
            if (ni - ni % 3 < 3) return;
            ni -= ni % 3;
            var vs = new Span<Vertex>(v, 0, nv); var ix = new Span<int>(ib, 0, ni);
            if (_enc.Length < nv) _enc = new FColor[Math.Max(nv, _enc.Length * 2)];
            var enc = new Span<FColor>(_enc, 0, nv); K13Looks.EncW(new ReadOnlySpan<float>(w, 0, nv), enc);
            ref var c = ref L[I];
            if (Direct) B.CallEnc(L, c.Tex, blend, vs, ix, enc, false);
            else { c.Out = true; c.A = L.PutV(vs); c.B = nv; c.C = L.PutI(ix); c.D = ni; c.E = L.PutF(enc) + 1; }
            SceneRenderer.LastDraws++; SceneRenderer.LastTris += ni / 3;
            if (c.Live >= 0) { L.Live.Fill(c.Live, c.Tex, blend, false, vs, ix); L.Live.Persp(new ReadOnlySpan<float>(w, 0, nv), c.Live); }
        }
        FColor[] _enc = new FColor[64];
        /// <summary>Kit 14.2 world: a lit capture's draw (whole triangles, ni a multiple of 3, at least 3) -- what SubmitIdx / SubmitIdxW's lit branch
        /// did on the main thread: the lit model shades v[0..nv) in place (ILitShading.Draw's arithmetic, from the captured floats) and the draw goes
        /// to the backend as its DrawAdd did -- the perspective form when the draw has clip w (w != null; MtBackendGpu.DrawAdd's rule: K13Looks.Persp,
        /// an IK13Persp backend, EncAddW accepting the stream), else DrawAdd with the added colours; the counters and the stream record (kind 6, then
        /// the added colours under SHEPHERD_STREAM_HASH_ADD, then the w) as LitDraw and SubmitIdxW left them.</summary>
        void DrawLit(Vertex[] v, int nv, int[] ib, int ni, uint blend, float[] w)
        {
            var vs = new Span<Vertex>(v, 0, nv); var ix = new Span<int>(ib, 0, ni);
            if (_add.Length < nv) _add = new FColor[Math.Max(nv, _add.Length * 2)];
            var add = new Span<FColor>(_add, 0, nv);
            if (!_fpSaid && !Capture && B.OnRenderThread) { _fpSaid = true; K142World.FloatLine("its first lit draw"); }   // (verify round: the float rules where the shading runs; once, on the render thread -- submit=main also builds at sync points on the main thread)
            int nd = LitM.DrawFloats; if (_litDraw.Length < nd) _litDraw = new float[nd];
            L.GetFloats(LitAt, _litDraw, nd);
            if (K143Lit.Model is { } gm && ReferenceEquals(gm, LitM)) { DrawLitGpu(gm, v, nv, ib, ni, blend, w); return; }   // kit 14.3 lit: shaded by the lit program (off / refused: null)
            int fog = LitM.Shade(LitCtx ??= LitM.NewContext(), LitPass, _litDraw, v, nv, Em.CBuf, blend, _add);
            if (!Capture) { LitFog += fog; LitShaded++; }
#if !SHEPHERD_EBOOT
            if (K142World.TestAdd && !Capture && (LitShaded & 63) == 1) add[0].r = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(add[0].r) ^ 1);   // (Mac negative control only)
#endif
            Span<FColor> enc = default; bool persp = false;
            if (w != null && K13Looks.Persp && B?.R is IK13Persp && w.Length >= nv)
            {
                if (_addEnc.Length < nv) _addEnc = new FColor[Math.Max(nv, _addEnc.Length * 2)];
                enc = new Span<FColor>(_addEnc, 0, nv); persp = K13Looks.EncAddW(add, new ReadOnlySpan<float>(w, 0, nv), enc);
            }
            if (Capture) { L.Ref.Add(MtCheck.DrawAdd, CapTex, blend, false, v: vs, idx: ix, add: persp ? enc : add); return; }   // (as DrawAddRec / DrawEncRec record it)
            ref var c = ref L[I];
            if (Direct) { if (persp) B.CallEnc(L, c.Tex, blend, vs, ix, enc, true); else B.CallAdd(L, c.Tex, blend, vs, ix, add); }
            else { c.Out = true; c.A = L.PutV(vs); c.B = nv; c.C = L.PutI(ix); c.D = ni; c.E = persp ? -(L.PutF(enc) + 1) : L.PutF(add) + 1; }   // (E: the added colours' / the folded stream's offset + 1)
            SceneRenderer.LastDraws++; SceneRenderer.LastTris += ni / 3;
            if (c.Live >= 0)
            {
                L.Live.FillLit(c.Live, c.Tex, blend, vs, ix);
                if (K142World.HashAdd) L.Live.PerspF(add, c.Live);
                if (w != null) L.Live.Persp(new ReadOnlySpan<float>(w, 0, nv), c.Live);
            }
        }
        /// <summary>Kit 14.3 lit (K143Lit, vita/notes/kit14-3-lit.md): DrawLit's GPU form. The lit model prepares the vertices and fills one vec4 a
        /// vertex + the draw's vec4 (ILitShadingGpu.GpuDraw) -- with the draw's clip w where DrawLit takes the perspective form, else w = 1 --, the
        /// camera pass's uniforms follow, and the draw goes to the backend's lit program (ILitGpuDraw) in DrawLit's place of the call sequence:
        /// the same counters, the same stream record (kind 6; under SHEPHERD_STREAM_HASH_ADD the stream + tail instead of the added colours; the w).
        /// (verify round) <c>persp</c> goes to the backend with the draw: where its perspective programs are refused it draws the lit program
        /// without w, as DrawEnc's lit form falls back on the CPU path (GlBackend.DrawLitGpu). EncAddW's own refusal (a vertex's premultiplied mark
        /// neither 0 nor 1) has no counterpart here: the GPU form carries the mark once a draw, in its tail, not per vertex.</summary>
        void DrawLitGpu(ILitShadingGpu gm, Vertex[] v, int nv, int[] ib, int ni, uint blend, float[] w)
        {
            int np = gm.GpuPassVec4, n = nv + 1 + np;
            if (_gps.Length < n) _gps = new FColor[Math.Max(n, _gps.Length * 2)];
            bool persp = w != null && K13Looks.Persp && B?.R is IK13Persp && w.Length >= nv;
            gm.GpuDraw(LitCtx ??= LitM.NewContext(), LitPass, _litDraw, v, nv, Em.CBuf, blend, persp ? w : null, _gps);
            gm.GpuPass(LitPass, _gpu);
            for (int k = 0; k < np; k++) _gps[nv + 1 + k] = _gpu[k];
            var vs = new Span<Vertex>(v, 0, nv); var ix = new Span<int>(ib, 0, ni); var s = new Span<FColor>(_gps, 0, n);
            if (!Capture) { LitShaded++; LitGpu++; }
#if !SHEPHERD_EBOOT
            if (K142World.TestAdd && !Capture && (LitGpu & 63) == 1)
            {   // (Mac negative control only, verify round: kit 14.2's testadd for the GPU form -- one bit of the first vertex's vec4 on the odd 64ths, of the draw's own tail vec4 on the even ones)
                ref var f = ref ((LitGpu & 64) == 0 ? ref _gps[0] : ref _gps[nv]);
                f.r = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(f.r) ^ 1);
            }
#endif
            if (Capture) { L.Ref.Add(MtCheck.DrawAdd, CapTex, blend, false, v: vs, idx: ix, add: s); return; }
            ref var c = ref L[I];
            if (Direct) B.CallLitGpu(L, c.Tex, blend, vs, ix, s, persp);
            else { c.Out = true; c.Sdf = true; c.A = L.PutV(vs); c.B = nv; c.C = L.PutI(ix); c.D = ni; c.E = persp ? -(L.PutF(s) + 1) : L.PutF(s) + 1; }   // (Sdf on a lit Out draw: the GPU form; E: the stream's offset + 1, negative = the stream carries the clip w)
            SceneRenderer.LastDraws++; SceneRenderer.LastTris += ni / 3;
            if (c.Live >= 0)
            {
                L.Live.FillLit(c.Live, c.Tex, blend, vs, ix);
                if (K142World.HashAdd) L.Live.PerspF(s, c.Live);
                if (w != null) L.Live.Persp(new ReadOnlySpan<float>(w, 0, nv), c.Live);
            }
        }
    }

    internal enum K : byte { Begin, Clear, Clip, NoClip, Target, Draw, Destroy, EndWorld, Stylize, EndFrame, Present, Sprite, Mesh, Glow, Dropped, DrawAdd, Lut, GpuMesh, GpuRelease, Stencil /* kit #12 boot: last, the others keep their values */, DrawW, DrawAddW /* kit #13 looks: perspective draws (X / E: the folded w stream in the colour arena) */, DrawSdfX /* kit #13 looks: a TMP text's exact draw (X / E: its parameters) */, Shape /* kit 14.2 world: a sprite shape segment (A / B: its copied geometry in the colour arena, vertices; C: indices) */ }

    /// <summary>One recorded backend call or captured world draw (48 bytes, native). No references: a captured draw's inputs are in
    /// <see cref="Cap"/> and its arrays in <see cref="CmdList.Refs"/>.</summary>
    internal struct Cmd
    {
        public K K; public bool Sdf, Out; public uint Blend; public IntPtr Tex;
        /// <summary>Clip: x, y, w, h. Begin / Clear: the colour (float bits). Draw, and a captured draw built for the main thread to submit
        /// (Out): vertex offset / count, index offset / count in the list's arena. EndFrame: frame, the main thread's clip / drop counters, hash (1).</summary>
        public int A, B, C, D;
        /// <summary>The draw's slot in the frame's stream-hash recorder (-1: none). X: a captured draw's inputs (CmdList.Cap / Refs index).</summary>
        public int Live, X;
        /// <summary>The try block of SceneRenderer.Frame the call was made in (a screen camera's DrawWorld, the Stylizer, the UI pass; 0: none):
        /// an exception in it drops the rest of that block's calls, as the single-threaded pass would have stopped there.</summary>
        public int Scope;
        /// <summary>Integration with fidelity round 1: DrawAdd: the added colours' count (their offset in the list's colour arena is X). Lut: the
        /// answer RunLut gave the main thread (1 = true; the replay checks the backend's own answer against it).</summary>
        public int E;
    }
    /// <summary>A captured world draw's inputs, apart from its arrays (native, with the commands; the arrays are in CmdList's reference
    /// slots: sprite verts, uvs, tris / mesh pos, col, uv, idx / glow pos, nrm, idx).</summary>
    internal struct Cap
    {
        public Matrix4x4 Lw; public Color Tint; public Vector3 Cam, CMin, CMax; public bool Fx, Fy, SkipZero; public int Pass;   // (SkipZero: kit #7 spine, a mesh draw's colour-0 triangles may leave it)
        /// <summary>Kit 14.2 world: 0 = an unlit capture; else a lit one, its draw floats (ILitShadingMt.CaptureDraw) at Lit - 1 in the colour arena.</summary>
        public int Lit;
        /// <summary>Kit 14.2 world (K142World.NativeMesh): 0 = a mesh capture's channels are the managed snapshot arrays (Refs); else they were copied
        /// into the colour arena at Geo - 1 (CmdList.PutMesh): Np positions, Nc colours (-1 = none), Nu uvs (-1 = none), Ni indices.</summary>
        public int Geo, Np, Nc, Nu, Ni;
    }
    /// <summary>A capture's arrays (sprite verts, uvs, tris / mesh pos, col, uv, idx / glow pos, nrm, idx), in the order the capture methods
    /// store them (the replay reads them back as those types).</summary>
    internal struct Ref4 { public object A, B, C, D; }
    /// <summary>A camera pass's view-projection, pixel rect and target height (its captured draws hold its index).</summary>
    internal struct PassData
    {
        public Matrix4x4 Vp; public RectF Pr; public float Gh;
        /// <summary>Kit 14.2 world: the lit model's camera-pass floats (ILitShadingMt.CapturePass), taken at the pass's first lit capture (LitOk);
        /// the array is the slot's own, reused from frame to frame.</summary>
        public float[] LitP; public bool LitOk;
    }

    /// <summary>A frame's command list (two of them alternate: one recorded, one replayed) with its arena of copied vertices / indices and
    /// the snapshot arrays it holds.
    /// Memory: the arena (the UI pass's draws and the world draws built on the main thread are copied into it: their buffers are reused at
    /// once) is native memory, outside the GC heap: a screen that hands the backend ~1.3 MB of UI vertices a frame (Credits) grows it, and
    /// growing it, and giving the memory back after the peak, cost no garbage-collector work (managed arrays there were large-object-space
    /// allocations that brought a major collection forward). The commands and the captures' values are native too; the managed part is the
    /// captures' reference slots (small chunks, grown on demand, kept) and the mesh snapshots (Pool): ~100 KiB at the Main Menu.</summary>
    internal sealed unsafe class CmdList
    {
        /// <summary>The commands (native, CLen allocated, N used).</summary>
        Cmd* C; int CLen; public int N, Done, JobFrom;
        public ref Cmd this[int i] => ref C[i];
        /// <summary>The captures (native: WLen allocated, NW used) and their arrays (Ref4, in chunks of 32 captures: 1 KB each, small objects -- a
        /// few long-lived arrays in the large-object space keep its 1 MB sections from being given back), allocated on demand and kept.</summary>
        Cap* W; int WLen; public int NW;
        Ref4[][] _wr = new Ref4[16][]; int _wrN;
        public ref Cap Cap(int x) => ref W[x];
        /// <summary>Capture x's arrays.</summary>
        public ref Ref4 Refs(int x) => ref _wr[x >> 5][x & 31];
        public PassData[] P = new PassData[4]; public int NP;
        public readonly List<GlBackend.StylizeArgs> Sty = new();
        /// <summary>The grading passes recorded (RunLut's arguments; fidelity round 1, owner-local post effects).</summary>
        public readonly List<LutArgs> Lut = new();
        /// <summary>The arena (native): VLen vertices / ILen indices allocated, NV / NI used.</summary>
        public Vertex* V; public int VLen, NV;
        public int* I; public int ILen, NI;
        /// <summary>The added colours of the lit draws (IAddDraw.DrawAdd; fidelity round 1): FLen allocated, NF used (at most one per copied vertex).</summary>
        public FColor* F; public int FLen, NF;
        /// <summary>What a list may hold before it is run up to that point and its arrays reused (MtBackend.Spill): 4096 commands, 65536
        /// copied vertices (2 MiB), 196608 indices -- a bound for pathological frames, above every menu screen (the Credits screen's ~1.3 MB
        /// of UI vertices a frame is ~40K vertices). A spill is a sync point: that frame's draws reach the backend early, in order, and its
        /// overlap is lost (a 4096-vertex cap spilled on most menu-tour frames and made the tour slower than single-threaded; 16384 still
        /// spilled ~2.4 times per Credits frame). After a peak, Shrink gives the arena's memory back.</summary>
        public const int CCap = 4096, VCap = 65536, ICap = 196608;
        const int CMin = 1024, WMin = 256, VMin = 1024, IMin = 4096, FMin = 64;
        /// <summary>The highest NW since the list was last retired (a spill restarts it at 0: Retire clears up to here).</summary>
        public int HighW;
        public RenderCheck.Rec Live;
        public MtCheck.Rec Ref, Exec;
        /// <summary>The snapshot arrays this list holds (returned to their pool when it is retired).</summary>
        public readonly Pool<Vector2>.Held H2 = new(); public readonly Pool<ushort>.Held HU = new(); public readonly Pool<Vector3>.Held H3 = new();
        public readonly Pool<Color32>.Held HC = new(); public readonly Pool<Vector4>.Held H4 = new(); public readonly Pool<int>.Held HI = new();
        public bool Ended;
        public int Frame = -1, Emits;
        /// <summary>An exception dropped the rest of this scope (Cmd.Scope): in the build (captured draws) / in the backend calls.</summary>
        public int BuildFailed, BackFailed;
        /// <summary>The most the arena held since it was last sized, and how many times the list was retired since (Shrink).</summary>
        public int PeakV, PeakI, PeakF, Uses;
        /// <summary>The list's largest native size so far (commands, captures, arena; bytes; the [mt] lines).</summary>
        public long ArenaHigh;

        public CmdList()
        {
            C = (Cmd*)NativeMemory.Alloc((nuint)CMin, (nuint)sizeof(Cmd)); CLen = CMin;
            W = (Cap*)NativeMemory.Alloc((nuint)WMin, (nuint)sizeof(Cap)); WLen = WMin;
            V = (Vertex*)NativeMemory.Alloc((nuint)VMin, (nuint)sizeof(Vertex)); VLen = VMin;
            I = (int*)NativeMemory.Alloc((nuint)IMin, sizeof(int)); ILen = IMin;
            F = (FColor*)NativeMemory.Alloc((nuint)FMin, (nuint)sizeof(FColor)); FLen = FMin;
            ArenaHigh = ArenaBytes;
        }
        /// <summary>Native memory held: commands, captures, arena.</summary>
        public long ArenaBytes => (long)CLen * sizeof(Cmd) + (long)WLen * sizeof(Cap) + (long)VLen * sizeof(Vertex) + (long)ILen * sizeof(int) + (long)FLen * sizeof(FColor);
        /// <summary>MtBackend.Dispose, once the render thread has stopped.</summary>
        public void Free() { NativeMemory.Free(C); NativeMemory.Free(W); NativeMemory.Free(V); NativeMemory.Free(I); NativeMemory.Free(F); C = null; W = null; V = null; I = null; F = null; CLen = WLen = VLen = ILen = FLen = 0; }
        public Span<Vertex> Vs(int at, int n) => new(V + at, n);
        public Span<int> Is(int at, int n) => new(I + at, n);
        public Span<FColor> Fs(int at, int n) => new(F + at, n);
        /// <summary>At a spill and when the list is retired: the arena's peak for Shrink.</summary>
        public void NotePeak() { PeakV = Math.Max(PeakV, NV); PeakI = Math.Max(PeakI, NI); PeakF = Math.Max(PeakF, NF); }
        /// <summary>After a peak (the Credits screen hands the UI pass ~1.3 MB of vertices a frame) the arena shrinks back once it has stayed
        /// under a quarter full for 120 uses, so the pipeline does not keep a screen's worth of copies for the rest of the run.</summary>
        public void Shrink()
        {
            NotePeak();
            if (++Uses < 120) return;
            if (VLen > VMin && PeakV * 4 < VLen) ResizeV(Math.Max(VMin, PeakV * 2));
            if (ILen > IMin && PeakI * 4 < ILen) ResizeI(Math.Max(IMin, PeakI * 2));
            if (FLen > FMin && PeakF * 4 < FLen) ResizeF(Math.Max(FMin, PeakF * 2));
            Uses = PeakV = PeakI = PeakF = 0;
        }
        /// <summary>The arena's next size: a quarter more (not double: the Credits screen's ~40K vertices would take 2 MiB a list), in steps of
        /// 4096 elements.</summary>
        static int Grow(int len, int need) => (int)((Math.Max(need, len + len / 4) + 4095L) & ~4095L);
        void ResizeV(int n) { V = (Vertex*)NativeMemory.Realloc(V, (nuint)n * (nuint)sizeof(Vertex)); VLen = n; ArenaHigh = Math.Max(ArenaHigh, ArenaBytes); }
        void ResizeI(int n) { I = (int*)NativeMemory.Realloc(I, (nuint)n * sizeof(int)); ILen = n; ArenaHigh = Math.Max(ArenaHigh, ArenaBytes); }
        void ResizeF(int n) { F = (FColor*)NativeMemory.Realloc(F, (nuint)n * (nuint)sizeof(FColor)); FLen = n; ArenaHigh = Math.Max(ArenaHigh, ArenaBytes); }
        public ref Cmd Add(K k)
        {
            if (N == CLen) { C = (Cmd*)NativeMemory.Realloc(C, (nuint)CLen * 2 * (nuint)sizeof(Cmd)); CLen *= 2; ArenaHigh = Math.Max(ArenaHigh, ArenaBytes); }
            ref var c = ref C[N++]; c = default; c.K = k; c.Live = -1; return ref c;
        }
        /// <summary>A captured draw's inputs (Cmd.X = its index).</summary>
        public ref Cap AddCap(out int x, object r0, object r1, object r2, object r3)
        {
            if (NW == WLen) { W = (Cap*)NativeMemory.Realloc(W, (nuint)WLen * 2 * (nuint)sizeof(Cap)); WLen *= 2; ArenaHigh = Math.Max(ArenaHigh, ArenaBytes); }
            if (NW == _wrN * 32)
            {
                if (_wrN == _wr.Length) Array.Resize(ref _wr, _wrN * 2);
                _wr[_wrN++] = new Ref4[32]; MtRender.ManagedGrowth += 32L * 4 * IntPtr.Size;
            }
            x = NW++; ref var r = ref _wr[x >> 5][x & 31]; r.A = r0; r.B = r1; r.C = r2; r.D = r3;
            return ref W[x];
        }
        /// <summary>The managed memory this list holds: capture chunks, snapshot arrays (the [mt] lines).</summary>
        public long CapBytes => (long)_wrN * 32 * 4 * IntPtr.Size;
        public long SnapBytes => Pool<Vector2>.Bytes(H2) + Pool<ushort>.Bytes(HU) + Pool<Vector3>.Bytes(H3) + Pool<Color32>.Bytes(HC) + Pool<Vector4>.Bytes(H4) + Pool<int>.Bytes(HI);
        /// <summary>Retire: the captures' references dropped (keep nothing alive).</summary>
        public void ClearCaps() { int n = Math.Max(NW, HighW); for (int k = 0; k * 32 < n; k++) Array.Clear(_wr[k], 0, Math.Min(32, n - k * 32)); HighW = 0; }
        public int PutV(ReadOnlySpan<Vertex> v)
        {
            if (NV + v.Length > VLen) ResizeV(Grow(VLen, NV + v.Length));
            v.CopyTo(new Span<Vertex>(V + NV, v.Length)); int o = NV; NV += v.Length; return o;
        }
        public int PutI(ReadOnlySpan<int> v)
        {
            if (NI + v.Length > ILen) ResizeI(Grow(ILen, NI + v.Length));
            v.CopyTo(new Span<int>(I + NI, v.Length)); int o = NI; NI += v.Length; return o;
        }
        /// <summary>Kit 14.2 world (K142World.NativeMesh): a lit mesh capture's channels into the colour arena -- positions (12 B a vertex), colours
        /// (4 B), uvs (16 B), indices (4 B), copied as their bits; returns the first colour's offset (MtBackend.ReplayMesh reads them back in that layout).</summary>
        public int PutMesh(Vector3[] pos, Color32[] col, Vector4[] uv, int[] idx)
        {
            int np = pos.Length, nc = col?.Length ?? 0, nu = uv?.Length ?? 0, ni = idx.Length;
            long words = np * 3L + nc + nu * 4L + ni; int ncol = (int)((words + 3) >> 2);
            if (NF + ncol > FLen) ResizeF(Grow(FLen, NF + ncol));
            uint* d = (uint*)(F + NF);
            fixed (Vector3* p = pos) { uint* s = (uint*)p; for (long i = 0, n = np * 3L; i < n; i++) *d++ = s[i]; }
            if (nc > 0) fixed (Color32* p = col) { uint* s = (uint*)p; for (int i = 0; i < nc; i++) *d++ = s[i]; }
            if (nu > 0) fixed (Vector4* p = uv) { uint* s = (uint*)p; for (long i = 0, n = nu * 4L; i < n; i++) *d++ = s[i]; }
            fixed (int* p = idx) { uint* s = (uint*)p; for (int i = 0; i < ni; i++) *d++ = s[i]; }
            int o = NF; NF += ncol; return o;
        }
        /// <summary>Kit 14.2 world: a sprite shape segment's geometry into the colour arena -- positions (12 B a vertex), uvs (8 B), indices (2 B) --
        /// returns the first colour's offset (MtBackend.ReplayShape reads it back in that layout).</summary>
        public int PutShape(Vector3* pos, Vector2* uv, ushort* ix, int nv, int ni)
        {
            long bytes = nv * 20L + ni * 2L; int nc = (int)((bytes + 15) >> 4);
            if (NF + nc > FLen) ResizeF(Grow(FLen, NF + nc));
            byte* d = (byte*)(F + NF);
            uint* fp = (uint*)pos, fu = (uint*)uv, df = (uint*)d; ushort* di = (ushort*)(d + nv * 20);   // (plain loops, the floats as their bits: no CoreLib call the trimmed image may lack)
            for (int i = 0, n3 = nv * 3; i < n3; i++) df[i] = fp[i];
            for (int i = 0, n2 = nv * 2; i < n2; i++) df[nv * 3 + i] = fu[i];
            for (int i = 0; i < ni; i++) di[i] = ix[i];
            int o = NF; NF += nc; return o;
        }
        /// <summary>Kit 14.2 world: src[0..n) into the colour arena as floats (four a colour); returns the first colour's offset.</summary>
        public int PutFloats(float[] src, int n)
        {
            int nc = (n + 3) >> 2;
            if (NF + nc > FLen) ResizeF(Grow(FLen, NF + nc));
            float* d = (float*)(F + NF); for (int i = 0; i < n; i++) d[i] = src[i];
            int o = NF; NF += nc; return o;
        }
        /// <summary>Kit 14.2 world: n floats from colour offset <paramref name="at"/> (PutFloats) into dst.</summary>
        public void GetFloats(int at, float[] dst, int n) { float* s = (float*)(F + at); for (int i = 0; i < n; i++) dst[i] = s[i]; }
        public int PutF(ReadOnlySpan<FColor> v)
        {
            if (NF + v.Length > FLen) ResizeF(Grow(FLen, NF + v.Length));
            v.CopyTo(new Span<FColor>(F + NF, v.Length)); int o = NF; NF += v.Length; return o;
        }
    }

    /// <summary>Main thread counters for the [mt] window lines: bytes of managed arrays the pipeline allocated (capture reference chunks, new
    /// snapshot arrays), bytes copied into snapshot arrays.</summary>
    internal static long ManagedGrowth, SnapBytes;

    // ---------------- snapshot arrays: exact-length arrays, reused from frame to frame (main thread only) ----------------
    internal static Vector2[] Take(Vector2[] a, CmdList L) => Pool<Vector2>.Take(a, L.H2);
    internal static ushort[] Take(ushort[] a, CmdList L) => Pool<ushort>.Take(a, L.HU);
    internal static Vector3[] Take(Vector3[] a, CmdList L) => Pool<Vector3>.Take(a, L.H3);
    internal static Color32[] Take(Color32[] a, CmdList L) => Pool<Color32>.Take(a, L.HC);
    internal static Vector4[] Take(Vector4[] a, CmdList L) => Pool<Vector4>.Take(a, L.H4);
    internal static int[] Take(int[] a, CmdList L) => Pool<int>.Take(a, L.HI);
    internal static void Give(CmdList L) { Pool<Vector2>.Give(L.H2); Pool<ushort>.Give(L.HU); Pool<Vector3>.Give(L.H3); Pool<Color32>.Give(L.HC); Pool<Vector4>.Give(L.H4); Pool<int>.Give(L.HI); }
}

/// <summary>A command list's snapshot arrays of one element type, reused by position: the k-th copy a list takes reuses the k-th array it took
/// the last time it was recorded when the length is the same (the same meshes are captured in the same order frame after frame), so the
/// steady state allocates nothing and looks nothing up. A list's arrays are only written while it is recorded (main thread), after the render
/// thread is done with it.</summary>
[ProfileOnly]
internal static class Pool<T>
{
    internal sealed class Held { public readonly List<T[]> A = new(); public int N; }
    public static T[] Take(T[] src, Held held)
    {
        int n = src.Length, k = held.N++; var l = held.A; T[] a;
        if (k < l.Count && l[k].Length == n) a = l[k];
        else { a = new T[n]; if (k < l.Count) l[k] = a; else l.Add(a); MtRender.ManagedGrowth += (long)n * Unsafe.SizeOf<T>(); }
        Array.Copy(src, a, n); MtRender.SnapBytes += (long)n * Unsafe.SizeOf<T>(); return a;
    }
    public static long Bytes(Held held) { long b = 0; foreach (var a in held.A) b += (long)a.Length * Unsafe.SizeOf<T>(); return b; }
    public static void Give(Held held)
    {
        var l = held.A;
        if (l.Count > held.N * 2 + 16) l.RemoveRange(held.N * 2 + 16, l.Count - (held.N * 2 + 16));   // (the scene shrank: let the extra arrays go)
        held.N = 0;
    }
}

/// <summary>The proxy backend of the multicore pipeline (see the notes at the top of this file).</summary>
[ProfileOnly]
internal class MtBackend : IRenderBackend, IK12Stencil
{
    internal readonly IRenderBackend R;
    /// <summary>True: the render thread calls the backend. False: it builds the world vertices only; the main thread calls the backend.</summary>
    internal readonly bool WorkerSubmits;
    readonly IWorldPassSplit _split;
    MtRender.CmdList _rec = new(), _busy, _spare = new();
    readonly WorldEmitter _rep = new(128, 512, 64);   // (small to start: under the large-object threshold; they grow to the largest world draw)
    readonly MtRender.Sink _sink;
    readonly Thread _thread;
    readonly ManualResetEventSlim _go = new(false, 1), _done = new(true);
    volatile bool _quit;
    Exception _jobError, _callError;
    Action _call;   // a call the render thread makes for the main thread (submit=worker: it is the only thread that calls the backend)
    readonly RenderStats _stats = new();
    readonly Queue<(int frame, int din, int dout)> _frameStats = new();
    int _pass, _scope, _scopes;
    // window counters (main thread; the worker's are written before _done is set and read after the wait)
    long _waitTicks, _waitCount, _syncs, _workerTicks, _workerCpuNs, _jobs, _deferred, _declined, _copiedSprites, _spills, _copiedV, _copiedI, _arenaHigh;
    readonly bool _k142Fp;   // kit 14.2 world (verify round): the row on (read on the main thread, at construction)
    /// <summary>Kit 14.2 world (verify round): the caller is the render thread (the float rules' line).</summary>
    internal bool OnRenderThread => Thread.CurrentThread == _thread;
    long _litCaps, _litKept, _w0LitCaps, _w0LitKept, _w0Shapes, _w0LitGpu;   // kit 14.2 world: lit draws captured / kept on the main thread by the capture's own tests; shape segments
    /// <summary>Kit #7 (Render/K7Overlay.cs): the render thread's busy time and the main thread's waits for it so far, Stopwatch ticks.</summary>
    internal long WorkerTicksK7 => _workerTicks; internal long WaitTicksK7 => _waitTicks;
    long _w0Wait, _w0Count, _w0Syncs, _w0WorkerTicks, _w0WorkerCpu, _w0Jobs, _w0Deferred, _w0Declined, _w0Copied, _w0Spills, _w0CopiedV, _w0CopiedI, _w0Growth, _w0Snap;

    // integration with fidelity round 1: RunLut (the owner-local grading pass) must answer when it is recorded; the backend refuses it only
    // without its program (GL: a constant from construction) or when a LUT handle is not one of its textures. The proxy sees every handle
    // the backend hands out and every DestroyTexture, in call order, so it keeps that set itself and answers exactly; the replay compares the
    // backend's own answer with it (a difference: an [mt] line, and a mismatch under SHEPHERD_MT_CHECK=1).
    readonly HashSet<IntPtr> _handles = new();
    readonly bool _lutProg;
    long _lutWrong;
    IntPtr Handed(IntPtr h) { if (h != IntPtr.Zero) _handles.Add(h); return h; }

    internal MtBackend(IRenderBackend r, bool workerSubmits)
    {
        R = r; WorkerSubmits = workerSubmits; _split = r as IWorldPassSplit;
        _lutProg = r is GlBackend gl ? gl.HasLutProgram : r is IGpuPost;
        _sink = new MtRender.Sink { B = this, Em = _rep };
        _k142Fp = K142World.LitMt; if (_k142Fp) K142World.MainFloat = K142World.FloatBits();   // kit 14.2 world (verify round): the main thread's float self-test, for the render thread's line
        _rep.Rx = _sink;
        if (MtRender.CheckOn) { _rec.Ref = new(); _rec.Exec = new(); _spare.Ref = new(); _spare.Exec = new(); }
        _thread = new Thread(Loop, RenderStackBytes()) { IsBackground = true, Name = "shepherd-render" };
#if !SHEPHERD_EBOOT
        Shepherd.Assets.Sched.Spawn("shepherd-render");   // (kit #7 tests: the seeded-schedule hooks, Mac only; Shepherd.Assets/Sched.cs)
#endif
        _thread.Start();
        if (workerSubmits && r is GlBackend && ShepGl.On) OnApi(AttachGl);   // the GL context moves to the render thread (vitaGL: any thread, one at a time; the Mac rehearsal's CGL context: current per thread)
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    static void AttachGl() { if (!ShepGl.Attach()) Log.Warn("[mt] shepgl_attach failed on the render thread"); }
    /// <summary>kit #5 review (track mem): under the Vita host this thread asks for kit #4's 1 MiB stack itself. Kit #5's M3 made 256 KiB the
    /// size of Mono's threads that ask for none; this one runs all of real vitaGL / GXM in the MT apps (draws, texture uploads, the GXM
    /// shader patcher building fragment programs, swaps), a depth vlx has measured only with its GL recorder standing in. The host's STK
    /// lines report its deepest use on the device. SHEPHERD_RENDER_STACK_KB=&lt;KiB&gt; (64..8192; 0 = the runtime's default) overrides; the
    /// Mac keeps the runtime's default (0), as before.</summary>
    /// Kit #6 integration (host.c "M3 stack shrink from the device STK lines"): kit #5's device run measured this thread's deepest use at
    /// 9 KiB of its 1 MiB with real vitaGL (STK end, 4 MT starts); it now asks for 512 KiB (9.7x the 53 KiB SceShaccCg took on the Mono
    /// thread, should a GL program -- the gpulight sphere program, built on first use -- compile here). SHEPHERD_STACKS=kit5 / kit4 =
    /// kit #5's / kit #4's 1 MiB.
    static int RenderStackBytes()
    {
        if (!Diag.VitaHost.On) return 0;
        var e = Environment.GetEnvironmentVariable("SHEPHERD_RENDER_STACK_KB");
        if (e is { Length: > 0 } && int.TryParse(e, out var kb) && (kb == 0 || kb is >= 64 and <= 8192)) return kb * 1024;
        return Runtime.ThreadStacks.RenderDefault;   // kit 14.3 mem (c): 512 KiB (kit 14.2's), kit5 / kit4 = 1 MiB; the test set SHEPHERD_STACKS=k143 = 128 (not ready)
    }

    // ---------------- IRenderBackend: recorded calls ----------------
    public string Name => R.Name;
    public int W => R.W;
    public int H => R.H;
    /// <summary>The counters of the last frame the backend completed, as of the last sync point (main thread).</summary>
    public RenderStats Stats => _stats;
    public void Begin(float r, float g, float b, float a) { Colour(ref Rec(MtRender.K.Begin), r, g, b, a); Ref(MtCheck.Begin, colour: (r, g, b, a)); }
    public void ClearTarget(float r, float g, float b, float a) { Colour(ref Rec(MtRender.K.Clear), r, g, b, a); Ref(MtCheck.Clear, colour: (r, g, b, a)); }
    /// <summary>Begin / ClearTarget: the colour in the command's A..D (float bits, exact).</summary>
    static void Colour(ref MtRender.Cmd c, float r, float g, float b, float a) { c.A = BitConverter.SingleToInt32Bits(r); c.B = BitConverter.SingleToInt32Bits(g); c.C = BitConverter.SingleToInt32Bits(b); c.D = BitConverter.SingleToInt32Bits(a); }
    static (float, float, float, float) Colour(in MtRender.Cmd c) => (BitConverter.Int32BitsToSingle(c.A), BitConverter.Int32BitsToSingle(c.B), BitConverter.Int32BitsToSingle(c.C), BitConverter.Int32BitsToSingle(c.D));
    public void Clip(int x, int y, int w, int h) { ref var c = ref Rec(MtRender.K.Clip); c.A = x; c.B = y; c.C = w; c.D = h; Ref(MtCheck.Clip, x, y, w, h); }
    public void NoClip() { Rec(MtRender.K.NoClip); Ref(MtCheck.NoClip); }
    /// <summary>Kit #12 boot (IK12Stencil, SHEPHERD_K12_STENCIL=1): the UI draws' stencil state, recorded like a clip and handed to the backend in order
    /// (a backend without it ignores it). Not in MtCheck's reference stream (its compare mode with the stencil switch on does not see these calls).</summary>
    public void Stencil(in K12StencilState s) { ref var c = ref Rec(MtRender.K.Stencil); c.A = s.Pack1(); c.B = s.Pack2(); }
    public void SetTarget(IntPtr target) { ref var c = ref Rec(MtRender.K.Target); c.Tex = target; Ref(MtCheck.Target, tex: target); }
    public void DestroyTexture(IntPtr tex) { ref var c = ref Rec(MtRender.K.Destroy); c.Tex = tex; Ref(MtCheck.Destroy, tex: tex); _handles.Remove(tex); }
    public void Draw(IntPtr tex, uint blend, bool sdf, Span<Vertex> v, Span<int> idx)
    {
        if ((_rec.NV + v.Length > MtRender.CmdList.VCap || _rec.NI + idx.Length > MtRender.CmdList.ICap) && _rec.NV + _rec.NI > 0) Spill();
        ref var c = ref Rec(MtRender.K.Draw); var L = _rec; c.Tex = tex; c.Blend = blend; c.Sdf = sdf;
        c.A = L.PutV(v); c.B = v.Length; c.C = L.PutI(idx); c.D = idx.Length;
        _copiedV += v.Length; _copiedI += idx.Length;
        if (L.Ref != null) L.Ref.Add(MtCheck.Draw, tex, blend, sdf, v: v, idx: idx);
    }
    public void EndWorldPass()
    {
        if (_split != null && this is IGpuStylizer gs)
        {   // the flush and the counters are recorded; the owner-local post effects' and Stylizer's lookups (live component fields, LUT uploads)
            // run now, their passes (RunLut, RunStylizer) are recorded -- the order of the backends' own EndWorldPass
            Rec(MtRender.K.EndWorld); Ref(MtCheck.EndWorld);
            if (this is IGpuPost gp) DerivedRender.Post?.ApplyGpu(gp);
            DerivedRender.Stylizer?.ApplyGpu(gs);
        }
        else { Ref(MtCheck.EndWorldFull); Sync(); Exec(MtCheck.EndWorldFull); R.EndWorldPass(); }   // SDL: the CPU Stylizer reads the world pass back now
    }
    /// <summary>IAddDraw (MtBackendGpu): a lit draw, recorded with copies of its vertices, indices and added colours.</summary>
    protected void DrawAddRec(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> add)
    {
        if ((_rec.NV + v.Length > MtRender.CmdList.VCap || _rec.NI + idx.Length > MtRender.CmdList.ICap) && _rec.NV + _rec.NI > 0) Spill();
        ref var c = ref Rec(MtRender.K.DrawAdd); var L = _rec; c.Tex = tex; c.Blend = blend;
        c.A = L.PutV(v); c.B = v.Length; c.C = L.PutI(idx); c.D = idx.Length; c.X = L.PutF(add); c.E = add.Length;
        _copiedV += v.Length; _copiedI += idx.Length;
        if (L.Ref != null) L.Ref.Add(MtCheck.DrawAdd, tex, blend, false, v: v, idx: idx, add: add);
    }
    /// <summary>IGpuPost (MtBackendGpu): the grading pass, recorded; the answer is the backend's own rule on the handles it holds at this
    /// point of the call sequence (see _handles).</summary>
    protected bool RunLutRec(in LutArgs a)
    {
        bool ok = _lutProg && _handles.Contains(a.Lut1) && _handles.Contains(a.Lut2);
        var L = _rec; ref var c = ref Rec(MtRender.K.Lut); c.A = L.Lut.Count; c.E = ok ? 1 : 0; L.Lut.Add(a);
        if (L.Ref != null) L.Ref.AddLut(a, ok);
        return ok;
    }
    /// <summary>Kit #6 gpulight (IGpuMesh, MtBackendGpu): the program is built where the backend runs (a sync point, once per program; the answer
    /// is remembered here); a draw is recorded with its arguments, the uniforms copied (the colour arena: one FColor per vec4) and the data
    /// array held (a capture slot: the caller never writes it); a release is recorded in order.</summary>
    List<string> _gpuNames; List<int> _gpuIds;   // (made on the first call)
    protected int GpuProgramRec(string name, string vs, string fs)
    {
        _gpuNames ??= new(); _gpuIds ??= new();
        int k = _gpuNames.IndexOf(name); if (k >= 0) return _gpuIds[k];
        Ref(MtCheck.GpuProgram); Sync(); Exec(MtCheck.GpuProgram);
        int id = WorkerSubmits ? ApiGpuProgram(name, vs, fs) : ((IGpuMesh)R).GpuProgram(name, vs, fs);
        _gpuNames.Add(name); _gpuIds.Add(id); return id;
    }
    int ApiGpuProgram(string name, string vs, string fs) { int r = 0; OnApi(() => r = ((IGpuMesh)R).GpuProgram(name, vs, fs)); return r; }
    protected void GpuMeshRec(int program, float[] data, int stride, int first, int count, ReadOnlySpan<FColor> uniforms, IntPtr tex, uint blend, IntPtr[] more = null)
    {
        ref var c = ref Rec(MtRender.K.GpuMesh); var L = _rec; c.Tex = tex; c.Blend = blend; c.A = program; c.B = first; c.C = count; c.D = stride;
        c.E = uniforms.Length; c.Live = L.PutF(uniforms);   // (Live: the uniforms' offset in the colour arena; this command has no stream-hash slot)
        L.AddCap(out c.X, data, more, null, null);   // (kit #11 gpu2: DrawGpuMeshTex's two textures + wrap bits ride in the second slot)
        if (L.Ref != null) L.Ref.AddGpu(program, data, stride, first, count, uniforms, tex, blend, more);
    }
    protected void GpuReleaseRec(float[] data)
    {
        ref var c = ref Rec(MtRender.K.GpuRelease); var L = _rec; L.AddCap(out c.X, data, null, null, null); c.Live = -1;
        if (L.Ref != null) L.Ref.AddGpu(-1, data, 0, 0, 0, default, IntPtr.Zero, 0);
    }
    public void EndFrame() { ref var c = ref Rec(MtRender.K.EndFrame); c.A = -1; Ref(MtCheck.EndFrame); }
    public void Present() { Rec(MtRender.K.Present); Ref(MtCheck.Present); }
    protected void Stylize(in GlBackend.StylizeArgs a) { var L = _rec; ref var c = ref Rec(MtRender.K.Stylize); c.A = L.Sty.Count; L.Sty.Add(a); if (L.Ref != null) L.Ref.AddSty(a); }

    // ---------------- calls that need the backend now: sync, then call ----------------
    // (submit=worker: the call itself is made by the render thread, the main thread waits for its answer -- the lambdas live in their own
    //  methods, so nothing is allocated for them in the submit=main case)
    public IntPtr CreateTexture(int w, int h, byte[] rgba, bool linear, bool sdf = false, bool owned = false)
    {
        Ref(MtCheck.CreateTexture, w, h, linear ? 1 : 0, (sdf ? 2 : 0) | (owned ? 4 : 0), bytes: rgba); Sync(); Exec(MtCheck.CreateTexture, w, h, linear ? 1 : 0, (sdf ? 2 : 0) | (owned ? 4 : 0), rgba);
        return Handed(WorkerSubmits ? ApiCreateTexture(w, h, rgba, linear, sdf, owned) : R.CreateTexture(w, h, rgba, linear, sdf, owned));
    }
    IntPtr ApiCreateTexture(int w, int h, byte[] rgba, bool linear, bool sdf, bool owned) { IntPtr r = default; OnApi(() => r = R.CreateTexture(w, h, rgba, linear, sdf, owned)); return r; }
    public IntPtr CreateTarget(int w, int h) { Ref(MtCheck.CreateTarget, w, h); Sync(); Exec(MtCheck.CreateTarget, w, h); return Handed(WorkerSubmits ? ApiCreateTarget(w, h) : R.CreateTarget(w, h)); }
    IntPtr ApiCreateTarget(int w, int h) { IntPtr r = default; OnApi(() => r = R.CreateTarget(w, h)); return r; }
    public void Finish() { Ref(MtCheck.Finish); Sync(); Exec(MtCheck.Finish); if (WorkerSubmits) OnApi(R.Finish); else R.Finish(); }
    public byte[] ReadPixels(out int w, out int h) { Ref(MtCheck.ReadPixels); Sync(); Exec(MtCheck.ReadPixels); if (WorkerSubmits) return ApiReadPixels(out w, out h); return R.ReadPixels(out w, out h); }
    byte[] ApiReadPixels(out int w, out int h) { byte[] r = null; int rw = 0, rh = 0; OnApi(() => r = R.ReadPixels(out rw, out rh)); w = rw; h = rh; return r; }
    public void Screenshot(string path) { Ref(MtCheck.Screenshot); Sync(); Exec(MtCheck.Screenshot); if (WorkerSubmits) ApiScreenshot(path); else R.Screenshot(path); }
    void ApiScreenshot(string path) => OnApi(() => R.Screenshot(path));
    protected IntPtr CreateCompressed(int w, int h, int fmt, byte[] blocks, bool linear, Func<byte[]> rgba)
    {
        Ref(MtCheck.CreateCompressed, w, h, fmt, linear ? 1 : 0, bytes: blocks); Sync(); Exec(MtCheck.CreateCompressed, w, h, fmt, linear ? 1 : 0, blocks);
        return Handed(WorkerSubmits ? ApiCreateCompressed(w, h, fmt, blocks, linear, rgba) : ((ICompressedUpload)R).CreateCompressedTexture(w, h, fmt, blocks, linear, rgba));
    }
    IntPtr ApiCreateCompressed(int w, int h, int fmt, byte[] blocks, bool linear, Func<byte[]> rgba) { IntPtr r = default; OnApi(() => r = ((ICompressedUpload)R).CreateCompressedTexture(w, h, fmt, blocks, linear, rgba)); return r; }
    protected IntPtr CreateAlpha8(int w, int h, byte[] a8, bool linear)
    {
        Ref(MtCheck.CreateAlpha8, w, h, linear ? 1 : 0, bytes: a8); Sync(); Exec(MtCheck.CreateAlpha8, w, h, linear ? 1 : 0, 0, a8);
        return Handed(WorkerSubmits ? ApiCreateAlpha8(w, h, a8, linear) : ((IAlphaUpload)R).CreateSdfAlpha8Texture(w, h, a8, linear));
    }
    IntPtr ApiCreateAlpha8(int w, int h, byte[] a8, bool linear) { IntPtr r = default; OnApi(() => r = ((IAlphaUpload)R).CreateSdfAlpha8Texture(w, h, a8, linear)); return r; }
#if !SHEPHERD_NO_K8VIDEO
    /// <summary>Kit #8 (IVideoTexture): the video texture, in order like the other creations (SHEPHERD_MT_CHECK=1 records it as a creation
    /// with no pixels).</summary>
    protected IntPtr CreateVideoRec(int w, int h, out IntPtr data)
    {
        Ref(MtCheck.CreateTexture, w, h, 1, 8); Sync(); Exec(MtCheck.CreateTexture, w, h, 1, 8);
        IntPtr d = IntPtr.Zero, t;
        if (WorkerSubmits) { IntPtr r = default; OnApi(() => r = ((IVideoTexture)R).CreateVideoTexture(w, h, out d)); t = r; }
        else t = ((IVideoTexture)R).CreateVideoTexture(w, h, out d);
        data = d; return Handed(t);
    }
#endif
    /// <summary>Kit #6 (c): the native-memory compressed upload, in order like the array one (the caller frees the blocks after this
    /// returns). SHEPHERD_MT_CHECK=1 records a managed copy of the blocks (check runs only).</summary>
    protected unsafe IntPtr CreateCompressedPtr(int w, int h, int fmt, IntPtr blocks, int length, bool linear)
    {
        var chk = _rec.Ref != null || _rec.Exec != null ? new ReadOnlySpan<byte>((void*)blocks, length).ToArray() : null;
        Ref(MtCheck.CreateCompressed, w, h, fmt, linear ? 1 : 0, bytes: chk); Sync(); Exec(MtCheck.CreateCompressed, w, h, fmt, linear ? 1 : 0, chk);
        if (!WorkerSubmits) return Handed(((ICompressedUploadPtr)R).CreateCompressedTexture(w, h, fmt, blocks, length, linear));
        IntPtr r = default; OnApi(() => r = ((ICompressedUploadPtr)R).CreateCompressedTexture(w, h, fmt, blocks, length, linear)); return Handed(r);
    }
    /// <summary>Kit #6 (c): the native-memory alpha8 upload, in order like the array one (the caller frees the bytes after this returns:
    /// the call runs before it does). SHEPHERD_MT_CHECK=1 records a managed copy of the bytes (check runs only).</summary>
    protected unsafe IntPtr CreateAlpha8Ptr(int w, int h, IntPtr a8, bool linear)
    {
        var chk = _rec.Ref != null || _rec.Exec != null ? new ReadOnlySpan<byte>((void*)a8, w * h).ToArray() : null;
        Ref(MtCheck.CreateAlpha8, w, h, linear ? 1 : 0, bytes: chk); Sync(); Exec(MtCheck.CreateAlpha8, w, h, linear ? 1 : 0, 0, chk);
        if (!WorkerSubmits) return Handed(((IAlphaUploadPtr)R).CreateSdfAlpha8Texture(w, h, a8, linear));
        IntPtr r = default; OnApi(() => r = ((IAlphaUploadPtr)R).CreateSdfAlpha8Texture(w, h, a8, linear)); return Handed(r);
    }
    public void Dispose()
    {
        Sync();
        if (WorkerSubmits) OnApi(R.Dispose);
#if SHEPHERD_EBOOT
        _quit = true; _done.Reset(); _go.Set();
        bool stopped = _done.Wait(1000);
#else
        _quit = true; Shepherd.Assets.Sched.EvReset(_done); Shepherd.Assets.Sched.EvSet(_go);
        bool stopped = Shepherd.Assets.Sched.EvWait(_done, 1000);
#endif
        if (!stopped)
        {
            // kit #3 review: Sync() above already waited for the last job, so this is a render thread that does not answer; give it 9 s more,
            // then tell the Vita host, which then makes no vitaGL call after Main (its END pool line and the green/red screen would share
            // vitaGL's one context with a thread that may still be inside it)
            Log.Warn("[mt] the render thread did not stop within 1 s of the end: waiting up to 9 s more");
#if SHEPHERD_EBOOT
            stopped = _done.Wait(9000);
#else
            stopped = Shepherd.Assets.Sched.EvWait(_done, 9000);
#endif
            if (!stopped) { Log.Error("[mt] the render thread did not stop within 10 s: it may still be inside the backend"); Diag.VitaHost.RenderThreadAlive("render thread did not stop within 10 s"); }
            else Log.Info("[mt] the render thread stopped late");
        }
        if (MtRender.Cur == this) MtRender.Cur = null;
        if (!WorkerSubmits) R.Dispose();
        if (stopped) { _rec?.Free(); _spare?.Free(); }   // the arenas (native); a render thread that did not stop may still read them
    }
    /// <summary>submit=worker: the render thread makes the call (it is idle: Sync has joined it); exceptions come back to the caller.</summary>
    void OnApi(Action a)
    {
        long t0 = Diag.K7.Master ? Stopwatch.GetTimestamp() : 0;   // kit #7 review fix (the overlay; SHEPHERD_K7=0: no clock read, kit #6)
#if SHEPHERD_EBOOT
        _call = a; _done.Reset(); _go.Set(); _done.Wait();
#else
        _call = a; Shepherd.Assets.Sched.EvReset(_done); Shepherd.Assets.Sched.EvSet(_go); Shepherd.Assets.Sched.EvWait(_done);   // kit #7 tests: the PCT hooks (Mac builds only)
#endif
        if (t0 != 0) _apiTicks += Stopwatch.GetTimestamp() - t0;
        if (_callError is { } e) { _callError = null; System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(e).Throw(); }
    }
    long _apiTicks;
    /// <summary>Kit #7 review fix (Render/K7Overlay.cs): the main thread's time blocked in <see cref="OnApi"/> so far, Stopwatch ticks -- the
    /// render thread making a call for it outside a frame job (a sync point's pending commands, among them a recorded Present: the swap;
    /// texture uploads during loads). Not main-thread work; render-thread time (its swaps are in the GPU column).</summary>
    internal long ApiTicksK7 => _apiTicks;

    // ---------------- the world draws (SceneRenderer's emit loop, main thread) ----------------
    /// <summary>Capture a sprite draw (EmitSprite's inputs). False: build it now (its texture handle needs work with side effects).</summary>
    /// <summary>Capture a sprite draw (EmitSprite's inputs). False: build it now (its texture handle needs work with side effects). Kit 14.2 world:
    /// <paramref name="lit"/> = the lit model of a lit draw (its Begin returned true): the capture also keeps the model's state for it (LitCapture),
    /// or declines where the black-frame watch could see the draw (LitKeep).</summary>
    internal bool Sprite(Vector2[] verts, Vector2[] uvs, ushort[] tris, bool fx, bool fy, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, NTexture tex, Color tint, uint blend, bool shared, ILitShadingMt lit = null)
    {
        if (verts == null || uvs == null || tris == null) return false;   // (EmitSprite would throw: let it, in order)
        if (verts.Length == 0 || tris.Length < 3) return true;            // EmitSprite draws nothing
        if (lit != null && LitKeep(tex)) return false;
        if (!SceneRenderer.TryHandle(tex, false, out var h)) { if (lit != null) _litKept++; else _declined++; return false; }
        ref var c = ref Rec(MtRender.K.Sprite); var L = _rec;
        Vector2[] sv = verts, su = uvs; ushort[] st = tris;
        if (shared) { sv = MtRender.Take(verts, L); su = MtRender.Take(uvs, L); st = MtRender.Take(tris, L); _copiedSprites++; }
        ref var w = ref L.AddCap(out c.X, sv, su, st, null);
        w.Fx = fx; w.Fy = fy; w.Lw = lw; c.Tex = h; w.Tint = tint; c.Blend = blend; w.Pass = _pass; w.Geo = 0;   // (vp, pr, gh: the pass's, NextPass)
        w.Lit = lit != null ? LitCapture(L, lit) : 0;
        Captured(L, L.N - 1);
        if (L.Ref != null) { MtCheck.HandleAgrees(tex, h); RefSprite(L, h, verts, uvs, tris, fx, fy, lw, vp, pr, gh, tint, blend, w.Lit, w.Lit != 0 ? L.P[_pass].LitP : null); }
        return true;
    }
    /// <summary>Kit 14.2 world (K142World.ShapeMt): may a sprite shape segment drawn with <paramref name="tex"/> be captured -- the black-frame watch
    /// would not see it (the lit draws' rule: every shape draw goes through SubmitIdx) and its texture handle is ready without side effects.</summary>
    internal bool ShapeOk(NTexture tex) => !BlackFrame.CoveredSoFar && !BlackFrame.CoverTexture(tex) && SceneRenderer.TryHandle(tex, false, out _);
    /// <summary>Kit 14.2 world: capture one shape segment (after ShapeOk; SceneRenderer.SpriteShapes.Draw, its Normal draws): the segment's vertices
    /// (positions, uvs) and indices copied from the controller's native buffers into the colour arena (the controller rebakes them in place when
    /// game code changes the shape), its world matrix, tint and blend, the texture handle and, for a lit one, the lit model's floats.</summary>
    internal unsafe void Shape(IntPtr pos, IntPtr uvs, IntPtr ix, int v0, int nv, int i0, int ni, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, NTexture tex, Color tint, uint blend, ILitShadingMt lit)
    {
        SceneRenderer.TryHandle(tex, false, out var h);   // (ShapeOk said ready: the same answer, no side effect but the texture's drawn frame)
        ref var c = ref Rec(MtRender.K.Shape); var L = _rec;
        c.A = L.PutShape((Vector3*)pos + v0, (Vector2*)uvs + v0, (ushort*)ix + i0, nv, ni); c.B = nv; c.D = ni; c.Tex = h; c.Blend = blend;
        ref var w = ref L.AddCap(out c.X, null, null, null, null);
        w.Lw = lw; w.Tint = tint; w.Pass = _pass; w.Geo = 0;
        w.Lit = lit != null ? LitCapture(L, lit) : 0;
        Captured(L, L.N - 1); _shapes++;
        if (L.Ref != null) { MtCheck.HandleAgrees(tex, h); RefShape(L, h, pos, uvs, ix, v0, nv, i0, ni, lw, vp, pr, gh, tint, blend, w.Lit, w.Lit != 0 ? L.P[_pass].LitP : null); }
    }
    static unsafe void RefShape(MtRender.CmdList L, IntPtr h, IntPtr pos, IntPtr uvs, IntPtr ix, int v0, int nv, int i0, int ni, Matrix4x4 lw, Matrix4x4 vp, RectF pr, float gh, Color tint, uint blend, int lit, float[] litPass)
        => MtCheck.Reference(L, h, e => ShapeFrom(e, pos, uvs, ix, v0, nv, i0, ni, lw, vp, pr, gh, tint, blend), lit, litPass);
    static unsafe void ShapeFrom(WorldEmitter e, IntPtr pos, IntPtr uvs, IntPtr ix, int v0, int nv, int i0, int ni, Matrix4x4 lw, Matrix4x4 vp, RectF pr, float gh, Color tint, uint blend)
        => e.EmitShape((Vector3*)pos + v0, (Vector2*)uvs + v0, (ushort*)ix + i0, nv, ni, in lw, in vp, in pr, gh, tint, blend);
    /// <summary>The render thread (or a sync point): a captured shape segment built from the list's copy of its geometry.</summary>
    unsafe void ReplayShape(MtRender.CmdList L, ref MtRender.Cmd c, ref MtRender.Cap w, ref MtRender.PassData p)
    {
        int nv = c.B, ni = c.D; byte* b = (byte*)(L.F + c.A);
        _rep.EmitShape((Vector3*)b, (Vector2*)(b + nv * 12), (ushort*)(b + nv * 20), nv, ni, in w.Lw, in p.Vp, in p.Pr, p.Gh, w.Tint, c.Blend);
    }
    long _shapes, _litNative;
    /// <summary>The render thread (or a sync point): a lit mesh capture built from the list's native copy of its channels (CmdList.PutMesh's layout).</summary>
    unsafe void ReplayMesh(MtRender.CmdList L, ref MtRender.Cmd c, ref MtRender.Cap w, ref MtRender.PassData p)
    {
        uint* b = (uint*)(L.F + (w.Geo - 1)); int np = w.Np, nc = w.Nc, nu = w.Nu;
        var pos = (Vector3*)b; b += np * 3;
        var col = nc >= 0 ? (Color32*)b : null; if (nc > 0) b += nc;
        var uv = nu >= 0 ? (Vector4*)b : null; if (nu > 0) b += nu * 4;
        _rep.EmitMeshNative(pos, np, col, nc, uv, nu, (int*)b, w.Ni, in w.Lw, in p.Vp, in p.Pr, p.Gh, w.Tint, c.Blend, w.SkipZero);
    }
    /// <summary>Kit 14.2 world: a lit draw stays on the main thread when the black-frame watch could see it there -- a cover was seen earlier this
    /// frame (every later screen draw adds its box), or its texture is one a cover is drawn with (none, or a solid colour: BlackFrame.Draw's own
    /// test). Otherwise BlackFrame.Draw returns at once for it, so leaving it out of the main thread's draws changes nothing there.</summary>
    bool LitKeep(NTexture tex)
    {
        if (!BlackFrame.CoveredSoFar && !BlackFrame.CoverTexture(tex)) return false;
        _litKept++; return true;
    }
    /// <summary>Kit 14.2 world: the lit model's floats for this capture -- the camera pass's once per pass (PassData.LitP), the draw's into the
    /// colour arena; returns Cap.Lit (1 + the draw floats' offset).</summary>
    int LitCapture(MtRender.CmdList L, ILitShadingMt lit)
    {
        LitModel ??= lit; _litCaps++;
        ref var p = ref L.P[_pass];
        if (!p.LitOk) { int np = lit.PassFloats; if (p.LitP == null || p.LitP.Length != np) p.LitP = new float[np]; lit.CapturePass(p.LitP); p.LitOk = true; }
        int nd = lit.DrawFloats; if (_litScratch.Length < nd) _litScratch = new float[nd];
        lit.CaptureDraw(_litScratch);
        return L.PutFloats(_litScratch, nd) + 1;
    }
    float[] _litScratch = new float[8];
    /// <summary>Kit 14.2 world: the lit model whose captures the render thread shades (the provider's one Lighting object; set at the first lit capture).</summary>
    internal ILitShadingMt LitModel;
    /// <summary>Kit 14.2 world: SceneRenderer.Frame, after FrameStart (the render thread is idle): the counts the render thread's shading returned
    /// for the frame before (the lit model's second LastStats number), taken.</summary>
    internal long TakeLitFog() { long f = _sink.LitFog; _sink.LitFog = 0; return f; }
    long _litGpuProf;
    /// <summary>Kit 14.3 lit (the profiler's count row; main thread, after a join): the draws the render thread handed the lit program since the last call.</summary>
    internal long TakeLitGpu() { long t = _sink.LitGpu, d = t - _litGpuProf; _litGpuProf = t; return d; }
    long _rtProf;
    /// <summary>Kit 14.2 world (the profiler's count row; main thread, after a join): the render thread's frame-job time since the last call, us.</summary>
    internal long RtBusyUs() { long t = _workerTicks, d = t - _rtProf; _rtProf = t; return d * 1000000 / Stopwatch.Frequency; }
    /// <summary>Capture a mesh draw (EmitMesh's inputs; the channel arrays are copied: Spine rewrites them in place).</summary>
    internal bool Mesh(Vector3[] pos, Color32[] col, Vector4[] uv, int[] idx, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, NTexture tex, Color tint, uint blend, bool skipZero = false, ILitShadingMt lit = null)
    {
        if (pos == null || idx == null || pos.Length == 0 || idx.Length < 3) return true;   // EmitMesh draws nothing
        if (lit != null && LitKeep(tex)) return false;
        if (!SceneRenderer.TryHandle(tex, false, out var h)) { if (lit != null) _litKept++; else _declined++; return false; }
        ref var c = ref Rec(MtRender.K.Mesh); var L = _rec;
        if (lit != null && K142World.NativeMesh)
        {   // kit 14.2 world: a lit mesh's channels copied into the native arena (no managed snapshot arrays: no large-object churn when a mesh's
            // length changes, nothing held in the GC heap between frames); the render thread builds it with WorldEmitter.EmitMeshNative
            int at = L.PutMesh(pos, col, uv, idx);
            ref var wn = ref L.AddCap(out c.X, null, null, null, null);
            wn.Geo = at + 1; wn.Np = pos.Length; wn.Nc = col == null ? -1 : col.Length; wn.Nu = uv == null ? -1 : uv.Length; wn.Ni = idx.Length;
            wn.Lw = lw; c.Tex = h; wn.Tint = tint; c.Blend = blend; wn.Pass = _pass; wn.SkipZero = skipZero;
            wn.Lit = LitCapture(L, lit); _litNative++;
            Captured(L, L.N - 1);
            if (L.Ref != null) { MtCheck.HandleAgrees(tex, h); RefMesh(L, h, pos, col, uv, idx, lw, vp, pr, gh, tint, blend, skipZero, wn.Lit, L.P[_pass].LitP); }
            return true;
        }
        ref var w = ref L.AddCap(out c.X, MtRender.Take(pos, L), col == null ? null : MtRender.Take(col, L), uv == null ? null : MtRender.Take(uv, L), MtRender.Take(idx, L));
        w.Lw = lw; c.Tex = h; w.Tint = tint; c.Blend = blend; w.Pass = _pass; w.SkipZero = skipZero; w.Geo = 0;
        w.Lit = lit != null ? LitCapture(L, lit) : 0;
        Captured(L, L.N - 1);
        if (L.Ref != null) { MtCheck.HandleAgrees(tex, h); RefMesh(L, h, pos, col, uv, idx, lw, vp, pr, gh, tint, blend, skipZero, w.Lit, w.Lit != 0 ? L.P[_pass].LitP : null); }
        return true;
    }
    /// <summary>Capture a glow draw (EmitGlow's inputs; pos / nrm / idx copied).</summary>
    internal bool Glow(Vector3[] pos, Vector3[] nrm, Vector3 cmn, Vector3 cmx, int[] idx, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, Color tint, Vector3 cam, uint blend, NTexture white)
    {
        if (!SceneRenderer.TryHandle(white, false, out var h)) { _declined++; return false; }
        ref var c = ref Rec(MtRender.K.Glow); var L = _rec;
        ref var w = ref L.AddCap(out c.X, MtRender.Take(pos, L), nrm == null ? null : MtRender.Take(nrm, L), MtRender.Take(idx, L), null); w.CMin = cmn; w.CMax = cmx;
        w.Lw = lw; c.Tex = h; w.Tint = tint; w.Cam = cam; c.Blend = blend; w.Pass = _pass; w.Lit = 0; w.Geo = 0;
        Captured(L, L.N - 1);
        if (L.Ref != null) { MtCheck.HandleAgrees(white, h); RefGlow(L, h, pos, nrm, cmn, cmx, idx, lw, vp, pr, gh, tint, cam, blend); }
        return true;
    }
    // SHEPHERD_MT_CHECK=1: the single-threaded builds from the original inputs (own methods: a lambda in the capture methods would allocate
    // its closure on every call, check or not)
    static void RefSprite(MtRender.CmdList L, IntPtr h, Vector2[] verts, Vector2[] uvs, ushort[] tris, bool fx, bool fy, Matrix4x4 lw, Matrix4x4 vp, RectF pr, float gh, Color tint, uint blend, int lit, float[] litPass)
        => MtCheck.Reference(L, h, e => e.EmitSprite(verts, uvs, tris, fx, fy, in lw, in vp, in pr, gh, null, tint, blend), lit, litPass);
    static void RefMesh(MtRender.CmdList L, IntPtr h, Vector3[] pos, Color32[] col, Vector4[] uv, int[] idx, Matrix4x4 lw, Matrix4x4 vp, RectF pr, float gh, Color tint, uint blend, bool skipZero, int lit, float[] litPass)
        => MtCheck.Reference(L, h, e => e.EmitMesh(pos, col, uv, idx, in lw, in vp, in pr, gh, null, tint, blend, skipZero), lit, litPass);
    static void RefGlow(MtRender.CmdList L, IntPtr h, Vector3[] pos, Vector3[] nrm, Vector3 cmn, Vector3 cmx, int[] idx, Matrix4x4 lw, Matrix4x4 vp, RectF pr, float gh, Color tint, Vector3 cam, uint blend)
        => MtCheck.Reference(L, h, e => e.EmitGlow(pos, nrm, cmn, cmx, idx, in lw, in vp, in pr, gh, tint, cam, blend, null));
    /// <summary>A captured draw: its stream-hash slot.</summary>
    void Captured(MtRender.CmdList L, int i)
    {
        _deferred++; L.Emits++;
        if (RenderCheck.Live != null) { L.Live = RenderCheck.Live; L[i].Live = L.Live.Placeholder(); }
    }
    /// <summary>SceneRenderer: a new camera pass (its captured draws hold its index).</summary>
    internal void NextPass(in Matrix4x4 vp, in RectF pr, float gh)
    {
        var L = _rec; if (L.NP == L.P.Length) Array.Resize(ref L.P, L.NP * 2);
        ref var p = ref L.P[L.NP]; p.Vp = vp; p.Pr = pr; p.Gh = gh; p.LitOk = false; _pass = L.NP++;
    }
    /// <summary>SceneRenderer.Frame: the calls recorded until <see cref="EndScope"/> belong to one of its try blocks (a screen camera's DrawWorld,
    /// the Stylizer, the UI pass). An exception when one of them runs (a captured build on the render thread, or the backend) drops the rest
    /// of that block's calls, as the single-threaded pass stops at the exception; the calls after the block run (EndFrame, Present).</summary>
    internal void BeginScope() => _scope = ++_scopes;
    internal void EndScope() => _scope = 0;

    // ---------------- the frame boundary (main thread) ----------------
    /// <summary>SceneRenderer.Frame's start: the render thread is done with the previous frame (submit=main: the main thread hands that frame,
    /// then what was recorded since -- Present, calls game code made -- to the backend). Submit=worker: what was recorded since stays in the
    /// list, in order, ahead of this frame.</summary>
    internal void FrameStart() { Join(); if (!WorkerSubmits) RunPending(); }
    /// <summary>The end of SceneRenderer.Frame: G.EndFrame, recorded with what the replay completes; the list goes to the render thread.</summary>
    internal void FrameEnd(int frame, int mainClip, int mainDrop, bool hash)
    {
        ref var c = ref Rec(MtRender.K.EndFrame); var L = _rec; c.A = frame; c.B = mainClip; c.C = mainDrop; c.D = hash ? 1 : 0; Ref(MtCheck.EndFrame);
        if (hash) { L.Live = RenderCheck.Live; RenderCheck.Live = new RenderCheck.Rec(); }   // the frame's stream; what game code issues next counts into the next frame
        L.Frame = frame; L.Ended = true;
        L.JobFrom = L.Done; _busy = L; _rec = _spare; _spare = null;   // (EndFrame was just recorded: the list always has something to run)
#if SHEPHERD_EBOOT
        _done.Reset(); _go.Set();
#else
        Shepherd.Assets.Sched.EvReset(_done); Shepherd.Assets.Sched.EvSet(_go);
#endif
    }

    /// <summary>A sync point (a call that needs the backend now): the render thread is done, and everything recorded before has reached the
    /// backend, in order.</summary>
    internal void Sync()
    {
        _syncs++;
        if (!Diag.K7Prof.Sub) { Join(); RunPending(); return; }
        // kit 14.2 world (verify round; the profiler only): a sync point's cost, counted where it happens -- the main thread's wait for the frame job in
        // flight (FrameStart's join has its own zone; this one falls inside whatever zone is open: a lit draw's upload, the pass's texture creations)
        // and the commands recorded before it, run now (submit=worker: by the render thread while the main thread waits; not in its busy time)
        long w0 = _waitTicks; Join(); long t1 = Stopwatch.GetTimestamp(); RunPending(); long t2 = Stopwatch.GetTimestamp();
        Diag.K7Prof.Count(Diag.K7Prof.CSyncs, 1);
        Diag.K7Prof.Count(Diag.K7Prof.CSyncWaitUs, (_waitTicks - w0) * 1000000 / Stopwatch.Frequency);
        Diag.K7Prof.Count(Diag.K7Prof.CSyncRunUs, (t2 - t1) * 1000000 / Stopwatch.Frequency);
    }
    /// <summary>A new command in the list being recorded (a full list spills first: CmdList.CCap).</summary>
    ref MtRender.Cmd Rec(MtRender.K k)
    {
        if (_rec.N >= MtRender.CmdList.CCap) Spill();
        ref var c = ref _rec.Add(k); c.Scope = _scope; return ref c;
    }
    /// <summary>The list is full (CmdList.CCap / VCap / ICap): run what is recorded so far (a sync point), then reuse its commands and arena
    /// from the start (nothing in them is needed once they have run; the camera passes, Stylizer arguments and snapshot arrays stay).</summary>
    void Spill()
    {
        _spills++; Sync();
        var L = _rec;
        if (L.Done == L.N) { L.NotePeak(); L.HighW = Math.Max(L.HighW, L.NW); L.N = L.Done = 0; L.NV = 0; L.NI = 0; L.NF = 0; L.NW = 0; }
    }
    /// <summary>Wait for the render thread's frame; submit=main: hand it to the backend.</summary>
    void Join()
    {
        if (_busy == null) return;
#if SHEPHERD_EBOOT
        if (!_done.IsSet) { long w0 = Stopwatch.GetTimestamp(); _done.Wait(); _waitTicks += Stopwatch.GetTimestamp() - w0; _waitCount++; }
#else
        Shepherd.Assets.Sched.Point(Shepherd.Assets.Sched.MtJoin);
        if (!_done.IsSet) { long w0 = Stopwatch.GetTimestamp(); Shepherd.Assets.Sched.EvWait(_done); _waitTicks += Stopwatch.GetTimestamp() - w0; _waitCount++; }
#endif
        var L = _busy; _busy = null;
        if (_jobError is { } e) { _jobError = null; Log.Exception(e, "render thread"); }
        if (!WorkerSubmits) RunLogged(L, L.JobFrom, L.N, backend: true, build: false);
        L.Done = L.N;
        Retire(L); _spare = L;
    }
    /// <summary>The commands recorded since the last kick / sync point (submit=worker: run by the render thread).</summary>
    void RunPending()
    {
        var L = _rec; int from = L.Done, to = L.N;
        if (from >= to) return;
        if (WorkerSubmits) RunOnApi(L, from, to); else RunLogged(L, from, to, backend: true, build: true);
        L.Done = to;
    }
    void RunOnApi(MtRender.CmdList L, int from, int to) => OnApi(() => RunLogged(L, from, to, backend: true, build: true));
    /// <summary>A replay outside the render thread's job: a backend exception is logged (as the job's are), not thrown into whatever call
    /// happened to need the sync point.</summary>
    void RunLogged(MtRender.CmdList L, int from, int to, bool backend, bool build)
    {
        try { Run(L, from, to, backend, build); } catch (Exception e) { Log.Exception(e, "render thread"); }
    }

    /// <summary>A completed list: counters, the check, its arrays back to the pool, ready for reuse.</summary>
    void Retire(MtRender.CmdList L)
    {
        if (L.Ended) { R.Stats.CopyTo(_stats); _frameStats.Enqueue((L.Frame, _stats.DrawsIn, _stats.DrawsOut)); while (_frameStats.Count > 64) _frameStats.Dequeue(); }
        if (L.Ref != null) MtCheck.Compare(L);
        L.ClearCaps();
        _arenaHigh = Math.Max(_arenaHigh, L.ArenaHigh); L.ArenaHigh = L.ArenaBytes;
        L.Shrink();
        L.N = L.Done = L.JobFrom = L.NV = L.NI = L.NF = L.Emits = L.NP = L.NW = L.BuildFailed = L.BackFailed = 0; L.Sty.Clear(); L.Lut.Clear(); L.Live = null; L.Ended = false; L.Frame = -1;
        MtRender.Give(L);
    }
    /// <summary>FrameTimes: (frame, draws in, draws out) of the frames the backend completed since the last call.</summary>
    internal bool TryTakeFrameStats(out (int frame, int din, int dout) s) => _frameStats.TryDequeue(out s);

    // ---------------- the render thread ----------------
    void Loop()
    {
        Diag.VitaHost.PinRender();   // the Vita: USER_1 when pinning is on (SHEPHERD_VITA_PIN, default = this pipeline on); else nothing
        while (true)
        {
#if SHEPHERD_EBOOT
            _go.Wait(); _go.Reset();
            if (_quit) { _done.Set(); return; }
            if (_call != null) CallOnce(); else Job();
            _done.Set();
#else
            Shepherd.Assets.Sched.EvWait(_go); Shepherd.Assets.Sched.EvReset(_go);
            if (_quit) { Shepherd.Assets.Sched.EvSet(_done); Shepherd.Assets.Sched.Leave(); return; }
            if (_call != null) CallOnce(); else Job();
            Shepherd.Assets.Sched.EvSet(_done);
#endif
        }
    }
    // (own methods: what they referenced does not stay in the render thread's frame while it waits -- the last call's closure kept there
    //  kept that texture upload's pixels alive until the next call)
    [MethodImpl(MethodImplOptions.NoInlining)]
    void CallOnce() { var a = _call; _call = null; try { a(); } catch (Exception e) { _callError = e; } }
    [MethodImpl(MethodImplOptions.NoInlining)]
    void Job()
    {
        var L = _busy;
        long t0 = Stopwatch.GetTimestamp(), c0 = MtRender.ThreadCpuNs();
        if (_jobs == 0 && _k142Fp) K142World.FloatLine("its first frame job");   // kit 14.2 world (verify round): the float rules on the render thread, once
        Diag.K7Prof.RtBegin();   // kit #7: the render thread's zone (the sampler / the Chrome trace); off: one bool test
        try { Run(L, L.JobFrom, L.N, backend: WorkerSubmits, build: true); }
        catch (Exception e) { _jobError = e; }
        Diag.K7Prof.RtEnd();
        _workerTicks += Stopwatch.GetTimestamp() - t0; _workerCpuNs += MtRender.ThreadCpuNs() - c0; _jobs++;
    }

    /// <summary>Commands [from, to) of L: build the captured draws (build) and / or make the backend calls (backend). An exception is logged
    /// and drops the rest of its scope (Cmd.Scope: the try block of SceneRenderer.Frame it was recorded in), as the single-threaded pass would
    /// have stopped there; outside a scope only the call itself is lost. A build failure marks the scope's later commands Dropped, so the
    /// main thread's submit pass (submit=main) skips them too; the calls after the scope always run (EndFrame, Present, the stream hash).</summary>
    void Run(MtRender.CmdList L, int from, int to, bool backend, bool build)
    {
        for (int i = from; i < to; i++)
        {
            ref var c = ref L[i];
            if (c.K == MtRender.K.Dropped) continue;
            if (c.Scope != 0)
            {
                if (build && c.Scope == L.BuildFailed) { c.K = MtRender.K.Dropped; continue; }
                if (backend && !build && c.Scope == L.BackFailed) continue;
            }
            try
            {
                switch (c.K)
                {
                    case MtRender.K.Sprite: case MtRender.K.Mesh: case MtRender.K.Glow: case MtRender.K.Shape:
                        if (build)
                        {
                            _sink.L = L; _sink.I = i; _sink.Direct = backend;
                            ref var w = ref L.Cap(c.X); ref var p = ref L.P[w.Pass]; ref var r = ref L.Refs(c.X);   // (the types the capture methods stored)
                            if (w.Lit != 0) { _sink.LitOn = true; _sink.LitM = LitModel; _sink.LitPass = p.LitP; _sink.LitAt = w.Lit - 1; }   // kit 14.2 world: a lit capture
                            try
                            {
                                if (c.K == MtRender.K.Sprite) _rep.EmitSprite(Unsafe.As<Vector2[]>(r.A), Unsafe.As<Vector2[]>(r.B), Unsafe.As<ushort[]>(r.C), w.Fx, w.Fy, in w.Lw, in p.Vp, in p.Pr, p.Gh, null, w.Tint, c.Blend);
                                else if (c.K == MtRender.K.Mesh && w.Geo != 0) ReplayMesh(L, ref c, ref w, ref p);   // kit 14.2 world: a lit mesh's native copy
                                else if (c.K == MtRender.K.Mesh) _rep.EmitMesh(Unsafe.As<Vector3[]>(r.A), Unsafe.As<Color32[]>(r.B), Unsafe.As<Vector4[]>(r.C), Unsafe.As<int[]>(r.D), in w.Lw, in p.Vp, in p.Pr, p.Gh, null, w.Tint, c.Blend, w.SkipZero);
                                else if (c.K == MtRender.K.Shape) ReplayShape(L, ref c, ref w, ref p);
                                else _rep.EmitGlow(Unsafe.As<Vector3[]>(r.A), Unsafe.As<Vector3[]>(r.B), w.CMin, w.CMax, Unsafe.As<int[]>(r.C), in w.Lw, in p.Vp, in p.Pr, p.Gh, w.Tint, w.Cam, c.Blend, null);
                            }
                            finally { _sink.LitOn = false; _sink.LitPass = null; }
                        }
                        else if (backend && c.Out)
                        {
                            if (L.Cap(c.X).Lit != 0)
                            {   // kit 14.2 world: a lit capture the render thread built and shaded (E > 0: DrawAdd with the added colours at E - 1; E < 0: the
                                // perspective form, the folded stream at -E - 1) -- the calls the main thread's DrawAdd / DrawAddW recorded before
                                if (c.Sdf) CallLitGpu(L, c.Tex, c.Blend, L.Vs(c.A, c.B), L.Is(c.C, c.D), L.Fs((c.E < 0 ? -c.E : c.E) - 1, c.B + 1 + K143Lit.Model.GpuPassVec4), c.E < 0);   // kit 14.3 lit: the GPU form (the stream + its tail; E < 0: it carries the clip w)
                                else if (c.E > 0) CallAdd(L, c.Tex, c.Blend, L.Vs(c.A, c.B), L.Is(c.C, c.D), L.Fs(c.E - 1, c.B));
                                else CallEnc(L, c.Tex, c.Blend, L.Vs(c.A, c.B), L.Is(c.C, c.D), L.Fs(-c.E - 1, c.B), true);
                            }
                            else if (c.E > 0) CallEnc(L, c.Tex, c.Blend, L.Vs(c.A, c.B), L.Is(c.C, c.D), L.Fs(c.E - 1, c.B), false); else Call(L, MtCheck.Draw, c.Tex, c.Blend, c.Sdf, L.Vs(c.A, c.B), L.Is(c.C, c.D));   // (kit #13 looks: E = a perspective draw's w)
                        }
                        break;
                    default:
                        if (backend) Do(L, ref c);
                        break;
                }
            }
            catch (Exception e)
            {
                bool built = build && c.K is MtRender.K.Sprite or MtRender.K.Mesh or MtRender.K.Glow or MtRender.K.Shape;
                Log.Exception(e, built ? "DrawWorld (render thread)" : $"render backend ({c.K}, {(build ? "build + submit" : "submit")})");
                if (c.Scope != 0) { if (build) L.BuildFailed = c.Scope; else L.BackFailed = c.Scope; }
            }
        }
    }

    void Do(MtRender.CmdList L, ref MtRender.Cmd c)
    {
        var X = L.Exec;
        switch (c.K)
        {
            case MtRender.K.Begin: { var (r, g, b, a) = Colour(in c); X?.Add(MtCheck.Begin, IntPtr.Zero, 0, false, 0, 0, 0, 0, (r, g, b, a)); R.Begin(r, g, b, a); break; }
            case MtRender.K.Clear: { var (r, g, b, a) = Colour(in c); X?.Add(MtCheck.Clear, IntPtr.Zero, 0, false, 0, 0, 0, 0, (r, g, b, a)); R.ClearTarget(r, g, b, a); break; }
            case MtRender.K.Clip: X?.Add(MtCheck.Clip, IntPtr.Zero, 0, false, c.A, c.B, c.C, c.D); R.Clip(c.A, c.B, c.C, c.D); break;
            case MtRender.K.NoClip: X?.Add(MtCheck.NoClip); R.NoClip(); break;
            case MtRender.K.Stencil: (R as IK12Stencil)?.Stencil(K12StencilState.Unpack(c.A, c.B)); break;   // kit #12 boot
            case MtRender.K.DrawW: case MtRender.K.DrawAddW: CallEnc(L, c.Tex, c.Blend, L.Vs(c.A, c.B), L.Is(c.C, c.D), L.Fs(c.X, c.E), c.K == MtRender.K.DrawAddW); break;   // kit #13 looks
            case MtRender.K.DrawSdfX:
            {   // kit #13 looks: the exact draw (X: its parameters, then the colours it had before the provider rewrote them; E: its blend before);
                // refused at replay (no program) = the SDF draw as before: those colours put back, that blend
                var v = L.Vs(c.A, c.B); var ix = L.Is(c.C, c.D); var pa = L.Fs(c.X, c.B);
                L.Exec?.Add(MtCheck.Draw, c.Tex, c.Blend, true, v: v, idx: ix);
                if (R is IK13Sdf rs && rs.DrawSdfX(c.Tex, c.Blend, v, ix, pa, default, (uint)c.E)) break;
                var bc = L.Fs(c.X + c.B, c.B);
                for (int i = 0; i < v.Length; i++) v[i].color = bc[i];
                R.Draw(c.Tex, (uint)c.E, true, v, ix);
                break;
            }
            case MtRender.K.Target: X?.Add(MtCheck.Target, c.Tex); R.SetTarget(c.Tex); break;
            case MtRender.K.Destroy: X?.Add(MtCheck.Destroy, c.Tex); R.DestroyTexture(c.Tex); break;
            case MtRender.K.Draw: Call(L, MtCheck.Draw, c.Tex, c.Blend, c.Sdf, L.Vs(c.A, c.B), L.Is(c.C, c.D)); break;
            case MtRender.K.EndWorld: X?.Add(MtCheck.EndWorld); _split.EndWorldPassBase(); break;
            case MtRender.K.Stylize: { var a = L.Sty[c.A]; X?.AddSty(a); ((IGpuStylizer)R).RunStylizer(in a); break; }
            case MtRender.K.DrawAdd:
            {
                var v = L.Vs(c.A, c.B); var ix = L.Is(c.C, c.D); var add = L.Fs(c.X, c.E);
                X?.Add(MtCheck.DrawAdd, c.Tex, c.Blend, false, v: v, idx: ix, add: add);
                ((IAddDraw)R).DrawAdd(c.Tex, c.Blend, v, ix, add);
                break;
            }
            case MtRender.K.Lut:
            {
                var a = L.Lut[c.A]; bool ok = ((IGpuPost)R).RunLut(in a);
                X?.AddLut(a, ok);
                if (ok != (c.E == 1) && ++_lutWrong <= 5) Log.Warn($"[mt] RunLut answered {ok} where the main thread was told {c.E == 1} (frame {L.Frame}): only FrameTimes' lut= counter differs");
                break;
            }
            case MtRender.K.GpuMesh:
            {
                ref var rr = ref L.Refs(c.X); var data = Unsafe.As<float[]>(rr.A); var u = L.Fs(c.Live, c.E);
                X?.AddGpu(c.A, data, c.D, c.B, c.C, u, c.Tex, c.Blend, rr.B as IntPtr[]);
                if (rr.B is IntPtr[] more) ((IGpuMesh)R).DrawGpuMeshTex(c.A, data, c.D, c.B, c.C, u, c.Tex, more[0], more[1], (int)more[2], c.Blend);
                else ((IGpuMesh)R).DrawGpuMesh(c.A, data, c.D, c.B, c.C, u, c.Tex, c.Blend);
                break;
            }
            case MtRender.K.GpuRelease: { var data = Unsafe.As<float[]>(L.Refs(c.X).A); X?.AddGpu(-1, data, 0, 0, 0, default, IntPtr.Zero, 0); ((IGpuMesh)R).ReleaseGpuMesh(data); break; }
            case MtRender.K.Present: X?.Add(MtCheck.Present); R.Present(); break;
            case MtRender.K.EndFrame:
                X?.Add(MtCheck.EndFrame);
                if (c.A >= 0 && c.D == 1 && L.Live != null) RenderCheck.HashRec(c.A, L.Live);   // the frame's stream hash (single-threaded: hashed before G.EndFrame)
                R.EndFrame();
                if (c.A >= 0)
                {   // SceneRenderer.Frame's end, completed: the counters it left for the replay (single-threaded: set after G.EndFrame)
                    SceneRenderer.LastClipTris = c.B + _rep.ClipTris; SceneRenderer.LastDropTris = c.C + _rep.DropTris; _rep.ClipTris = _rep.DropTris = 0;
                    if (_rep.GuardDraws != 0) { K15Guard.Note(c.A, _rep.GuardTris, _rep.GuardDraws); _rep.GuardTris = _rep.GuardDraws = 0; }   // kit 15 fixes: the guard band's census (the replayed draws)
                }
                break;
        }
    }
    internal void Call(MtRender.CmdList L, int kind, IntPtr tex, uint blend, bool sdf, Span<Vertex> v, Span<int> idx)
    {
        L.Exec?.Add(kind, tex, blend, sdf, v: v, idx: idx);
        R.Draw(tex, blend, sdf, v, idx);
    }
    /// <summary>Kit 14.2 world: a lit draw the render thread shaded -- the K.DrawAdd replay's call (the backend is an IAddDraw: lit draws exist only
    /// when it supports them, ILitShading's rule).</summary>
    internal void CallAdd(MtRender.CmdList L, IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> add)
    {
        L.Exec?.Add(MtCheck.DrawAdd, tex, blend, false, v: v, idx: idx, add: add);
        ((IAddDraw)R).DrawAdd(tex, blend, v, idx, add);
    }
    /// <summary>Kit 14.3 lit: a lit draw for the backend's lit program (the check mode records the stream + tail as the added colours' slot;
    /// <paramref name="persp"/>: the stream carries the clip w, not compared there, as CallEnc's w is not).</summary>
    internal void CallLitGpu(MtRender.CmdList L, IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> s, bool persp)
    {
        L.Exec?.Add(MtCheck.DrawAdd, tex, blend, false, v: v, idx: idx, add: s);
        ((ILitGpuDraw)R).DrawLitGpu(tex, blend, v, idx, s, persp);
    }
    /// <summary>Kit #13 looks: a perspective draw with its folded w stream (the check mode's executed stream records it as a plain draw / lit draw).</summary>
    internal void CallEnc(MtRender.CmdList L, IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> enc, bool add)
    {
        L.Exec?.Add(add ? MtCheck.DrawAdd : MtCheck.Draw, tex, blend, false, v: v, idx: idx, add: add ? enc : default);   // (kit 14.2 world: a lit one's folded stream compared too)
        if (R is IK13Persp p) p.DrawEnc(tex, blend, v, idx, enc, add); else R.Draw(tex, blend, false, v, idx);
    }
    /// <summary>Kit #13 looks (IK13Persp, MtBackendGpu): a perspective draw recorded with copies of its vertices, indices and folded w stream.</summary>
    protected void DrawEncRec(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> enc, bool add)
    {
        if ((_rec.NV + v.Length > MtRender.CmdList.VCap || _rec.NI + idx.Length > MtRender.CmdList.ICap) && _rec.NV + _rec.NI > 0) Spill();
        ref var c = ref Rec(add ? MtRender.K.DrawAddW : MtRender.K.DrawW); var L = _rec; c.Tex = tex; c.Blend = blend;
        c.A = L.PutV(v); c.B = v.Length; c.C = L.PutI(idx); c.D = idx.Length; c.X = L.PutF(enc); c.E = enc.Length;
        _copiedV += v.Length; _copiedI += idx.Length;
        if (L.Ref != null) L.Ref.Add(add ? MtCheck.DrawAdd : MtCheck.Draw, tex, blend, false, v: v, idx: idx, add: add ? enc : default);   // (kit 14.2 world: + a lit draw's folded stream)
    }
    protected bool SdfRec(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> param, Span<Vertex> before, uint beforeBlend)
    {
        if (before.Length < v.Length) return false;   // (no draw as before to fall back on: the caller draws it now)
        if ((_rec.NV + v.Length > MtRender.CmdList.VCap || _rec.NI + idx.Length > MtRender.CmdList.ICap) && _rec.NV + _rec.NI > 0) Spill();
        ref var c = ref Rec(MtRender.K.DrawSdfX); var L = _rec; c.Tex = tex; c.Blend = blend; c.Sdf = true;
        var bc = EncRec(v.Length); for (int i = 0; i < v.Length; i++) bc[i] = before[i].color;   // (the colours before: the replay's fallback)
        c.A = L.PutV(v); c.B = v.Length; c.C = L.PutI(idx); c.D = idx.Length; c.X = L.PutF(param.Slice(0, v.Length)); L.PutF(bc); c.E = (int)beforeBlend;
        _copiedV += v.Length; _copiedI += idx.Length;
        if (L.Ref != null) L.Ref.Add(MtCheck.Draw, tex, blend, true, v: v, idx: idx);
        return true;
    }
    protected FColor[] _encRec = new FColor[64];
    protected Span<FColor> EncRec(int n) { if (_encRec.Length < n) _encRec = new FColor[Math.Max(n, _encRec.Length * 2)]; return new Span<FColor>(_encRec, 0, n); }

    // ---------------- SHEPHERD_MT_CHECK=1 recording ----------------
    void Ref(int kind, int a = 0, int b = 0, int c = 0, int d = 0, IntPtr tex = default, (float, float, float, float) colour = default, byte[] bytes = null)
    { if (_rec.Ref != null) _rec.Ref.Add(kind, tex, 0, false, a, b, c, d, colour, bytes: bytes); }
    void Exec(int kind, int a = 0, int b = 0, int c = 0, int d = 0, byte[] bytes = null)
    { if (_rec.Exec != null) _rec.Exec.Add(kind, IntPtr.Zero, 0, false, a, b, c, d, bytes: bytes); }

    // ---------------- window summary (SimStats) ----------------
    internal void WindowStart()
    {
        _w0Wait = _waitTicks; _w0Count = _waitCount; _w0Syncs = _syncs; _w0WorkerTicks = _workerTicks; _w0WorkerCpu = _workerCpuNs; _w0Jobs = _jobs;
        _w0Deferred = _deferred; _w0Declined = _declined; _w0Copied = _copiedSprites; _w0Spills = _spills;
        _w0CopiedV = _copiedV; _w0CopiedI = _copiedI; _w0Growth = MtRender.ManagedGrowth; _w0Snap = MtRender.SnapBytes; _w0LitCaps = _litCaps; _w0LitKept = _litKept; _w0Shapes = _shapes; _w0LitGpu = _sink.LitGpu;
        _arenaHigh = Math.Max(_rec.ArenaBytes, _spare?.ArenaBytes ?? 0);
    }
    internal void WindowEnd(long n, double mainCpu)
    {
        // the worker's counters are complete for every job joined so far (the window's last frame is still in flight: it is not counted)
        double ms(long t) => t * 1000.0 / Stopwatch.Frequency / n;
        Log.Info($"[mt] window ({n} frames): backend {R.Name}, {(WorkerSubmits ? "render thread builds + submits" : "render thread builds, main thread submits")}; " +
                 $"captured world draws {(double)(_deferred - _w0Deferred) / n:F1}/frame (built on the main thread: {(double)(_declined - _w0Declined) / n:F1}, sprites copied {(double)(_copiedSprites - _w0Copied) / n:F1}; " +
                 $"kit 14.2 lit draws among them {(double)(_litCaps - _w0LitCaps) / n:F1}/frame, lit draws kept on the main thread by the capture's tests {(double)(_litKept - _w0LitKept) / n:F1}/frame, sprite shape segments {(double)(_shapes - _w0Shapes) / n:F1}/frame; kit 14.3 lit draws shaded by the GPU {(double)(_sink.LitGpu - _w0LitGpu) / n:F1}/frame); " +
                 $"render thread busy {ms(_workerTicks - _w0WorkerTicks):F3} ms/frame over {_jobs - _w0Jobs} jobs; main thread waited {ms(_waitTicks - _w0Wait):F3} ms/frame ({_waitCount - _w0Count} waits, {_syncs - _w0Syncs} sync points, {_spills - _w0Spills} arena spills)");
        Log.Info($"[mt] window memory: copied into the arena {(double)(_copiedV - _w0CopiedV) / n:F0} vertices + {(double)(_copiedI - _w0CopiedI) / n:F0} indices/frame " +
                 $"({((_copiedV - _w0CopiedV) * 32.0 + (_copiedI - _w0CopiedI) * 4.0) / 1024 / n:F1} KiB/frame; the UI pass and the draws built on the main thread), world snapshots {(MtRender.SnapBytes - _w0Snap) / 1024.0 / n:F1} KiB/frame; " +
                 $"native memory (commands, captures, arena) high-water {_arenaHigh / 1024.0:F0} KiB a list, now {(_rec.ArenaBytes + (_spare?.ArenaBytes ?? 0) + (_busy?.ArenaBytes ?? 0)) / 1024.0:F0} KiB in all; " +
                 $"the pipeline's managed allocations {(MtRender.ManagedGrowth - _w0Growth) / 1024.0 / n:F2} KiB/frame (capture chunks, new snapshot arrays); " +
                 $"managed memory held: captures {(_rec.CapBytes + (_spare?.CapBytes ?? 0) + (_busy?.CapBytes ?? 0)) / 1024.0:F0} KiB, snapshots {(_rec.SnapBytes + (_spare?.SnapBytes ?? 0) + (_busy?.SnapBytes ?? 0)) / 1024.0:F0} KiB, " +
                 $"the render thread's build buffers {_rep.Bytes / 1024.0:F0} KiB");
        if (MtRender.CpuOn) Log.Info($"[mt] window CPU: main thread {mainCpu:F3} ms/frame, render thread {(_workerCpuNs - _w0WorkerCpu) / 1e6 / n:F3} ms/frame, total {mainCpu + (_workerCpuNs - _w0WorkerCpu) / 1e6 / n:F3} ms/frame");
    }
}

/// <summary>The proxy for the backends with the GPU Stylizer and the compressed / alpha8 uploads (null, GL).</summary>
[ProfileOnly]
internal sealed class MtBackendGpu : MtBackend, ICompressedUpload, ICompressedUploadPtr, IGpuStylizer, IAlphaUpload, IAlphaUploadPtr, IGpuPost, IAddDraw, IGpuMesh, IK13Persp, IK13Sdf
#if !SHEPHERD_NO_K8VIDEO
    , IVideoTexture
#endif
{
#if !SHEPHERD_NO_K8VIDEO
    /// <summary>Kit #8 (Runtime/K8Video.cs): made where the backend runs, at a sync point like every texture creation (the decoder then
    /// writes the texture's memory from the main thread, a ring of textures apart from what the render thread draws).</summary>
    public IntPtr CreateVideoTexture(int w, int h, out IntPtr data) { data = IntPtr.Zero; return R is IVideoTexture ? CreateVideoRec(w, h, out data) : IntPtr.Zero; }
#endif
    internal MtBackendGpu(IRenderBackend r, bool workerSubmits) : base(r, workerSubmits) { }
    /// <summary>Fidelity round 1 (owner-local lit model): the backend's own answer (a constant: its program set is built with the backend).</summary>
    public bool SupportsAdd => R is IAddDraw a && a.SupportsAdd;
    public void DrawAdd(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> add)
    {
        if (K142World.HashAdd) { if (SceneRenderer.HashAddBuf.Length < add.Length) SceneRenderer.HashAddBuf = new FColor[add.Length * 2]; add.CopyTo(SceneRenderer.HashAddBuf); SceneRenderer.HashAddN = add.Length; }   // (kit 14.2 world, Mac tests)
        if (SceneRenderer.LitW is { } lw && K13Looks.Persp && R is IK13Persp) { DrawAddW(tex, blend, v, idx, add, lw); return; }   // kit #13 looks (null: as before)
        DrawAddRec(tex, blend, v, idx, add);
    }
    /// <summary>Kit #13 looks (IK13Persp): recorded with the w folded into a copy of the stream; refused by the backend at replay = drawn without w.</summary>
    public void DrawW(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, ReadOnlySpan<float> w)
    {
        if (R is not IK13Persp || w.Length < v.Length) { Draw(tex, blend, false, v, idx); return; }
        var enc = EncRec(v.Length); K13Looks.EncW(w.Slice(0, v.Length), enc); DrawEncRec(tex, blend, v, idx, enc, false);
    }
    public void DrawAddW(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> add, ReadOnlySpan<float> w)
    {
        var enc = EncRec(v.Length);
        if (R is not IK13Persp || w.Length < v.Length || add.Length < v.Length || !K13Looks.EncAddW(add.Slice(0, v.Length), w.Slice(0, v.Length), enc)) { DrawAddRec(tex, blend, v, idx, add); return; }
        DrawEncRec(tex, blend, v, idx, enc, true);
    }
    public void DrawEnc(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> enc, bool add) => DrawEncRec(tex, blend, v, idx, enc, add);
    /// <summary>Kit #13 looks (IK13Sdf): recorded with copies of its vertices, indices and parameters (the backend decides at replay).</summary>
    public bool DrawSdfX(IntPtr tex, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> param, Span<Vertex> before, uint beforeBlend) => R is IK13Sdf && SdfRec(tex, blend, v, idx, param, before, beforeBlend);
    public bool RunLut(in LutArgs a) => RunLutRec(in a);
    public bool Dxt => R is ICompressedUpload c && c.Dxt;
    public IntPtr CreateCompressedTexture(int w, int h, int unityFormat, byte[] topDownBlocks, bool linear, Func<byte[]> rgba) => CreateCompressed(w, h, unityFormat, topDownBlocks, linear, rgba);
    public IntPtr CreateSdfAlpha8Texture(int w, int h, byte[] a8, bool linear) => CreateAlpha8(w, h, a8, linear);
    public IntPtr CreateSdfAlpha8Texture(int w, int h, IntPtr a8, bool linear) => R is IAlphaUploadPtr ? CreateAlpha8Ptr(w, h, a8, linear) : IntPtr.Zero;
    public IntPtr CreateCompressedTexture(int w, int h, int unityFormat, IntPtr blocks, int length, bool linear) => R is ICompressedUploadPtr ? CreateCompressedPtr(w, h, unityFormat, blocks, length, linear) : IntPtr.Zero;
    public void RunStylizer(in GlBackend.StylizeArgs a) => Stylize(in a);
    /// <summary>Kit #6 gpulight: only when the backend behind it has static-mesh programs (GL, null).</summary>
    public int GpuProgram(string name, string vertexFile, string fragmentFile) => R is IGpuMesh ? GpuProgramRec(name, vertexFile, fragmentFile) : 0;
    public void DrawGpuMesh(int program, float[] data, int stride, int first, int count, ReadOnlySpan<FColor> uniforms, IntPtr tex, uint blend) => GpuMeshRec(program, data, stride, first, count, uniforms, tex, blend);
    public void DrawGpuMeshTex(int program, float[] data, int stride, int first, int count, ReadOnlySpan<FColor> uniforms, IntPtr tex, IntPtr tex1, IntPtr tex2, int wrap, uint blend)
        => GpuMeshRec(program, data, stride, first, count, uniforms, tex, blend, new[] { tex1, tex2, (IntPtr)wrap });
    public void ReleaseGpuMesh(float[] data) => GpuReleaseRec(data);
}
