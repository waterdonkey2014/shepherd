using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

// Kit 14.3 track lit (Render/K143Lit.cs, vita/notes/kit14-3-lit.md): the GL backend's lit draws shaded by the lit model's own vertex program.
// The program 'lit-gpu' = the owner-local vertex file K143Lit.VertexFile + sprite.frag's ADD variant, built with the boot set (so it comes from
// the gxp cache on every start after the first; without the owner-local file it is not in the set). A draw arrives as DrawEnc's lit form does --
// the engine's vertices plus one vec4 per vertex in the added-colour stream's slot (attribute 3: the same binding every program already has, so
// the attribute bindings, part of the gxp cache's key, are unchanged) -- followed by its tail of uniforms (u_p0 ..). Batches as before; a batch
// also ends where the tail changes (a lit draw with its own per-draw value, a new camera pass). Only GL entry points the backend already uses.
public sealed unsafe partial class GlBackend : ILitGpuDraw
{
    const byte PLitGpu = 7;
    Prog _litGpu;
    /// <summary>The boot set built the program (GlBackend's constructor; refused or absent: null, and the callers shade on the CPU).</summary>
    void LitGpuBuilt(Prog p)
    {
        p.UP = new int[K143Lit.MaxTail];
        for (int k = 0; k < K143Lit.MaxTail; k++) p.UP[k] = Gl.UniformLoc(p.Id, "u_p" + k);
        _litGpu = p;
    }
    public bool LitGpuReady => _litGpu != null && _add != null;
    internal static long LitGpuDraws, LitGpuBatches;
    // the tails of this flush's lit-gpu batches: [n, n x 4 floats] each, a batch's U = its offset + 1
    float[] _lu = new float[0]; int _nlu;
    public void DrawLitGpu(IntPtr texH, uint blend, Span<Vertex> v, Span<int> idx, Span<FColor> s, bool persp)
    {
        int nv = v.Length, nt = s.Length - nv;
        if (_litGpu == null || nt < 1 || nt > K143Lit.MaxTail) { DrawCore(texH, blend, false, v, idx, default); return; }   // (never: the callers ask LitGpuReady and build the tail)
        var st = s.Slice(0, nv);
        if (persp)
        {   // (verify round) DrawEnc's lit form decides the same draw on the CPU path: its perspective programs refused ('sprite+PERSP' /
            // 'sprite+ADD+PERSP', one verdict for both) -> the draw without w. Here: every |a| = 1 with its sign kept -- bit for bit what the
            // model's GpuDraw gives with w = null (the sign is its own mark; |a| = w is the only use of w) -- and the same counters
            if (!PerspProgs() || _addPersp == null)
            {
                K13Looks.PerspFallback++;
                var a1 = K13Enc(nv);
                for (int k = 0; k < nv; k++) { var e = st[k]; e.a = BitConverter.SingleToInt32Bits(e.a) < 0 ? -1f : 1f; a1[k] = e; }
                st = a1;
            }
            else K13Looks.PerspDraws++;
        }
        LitGpuDraws++;
        DrawCore(texH, blend, false, v, idx, st, PLitGpu, s.Slice(nv, nt));
    }
    bool LitTailSame(int u, Span<FColor> tail)
    {
        if (u == 0) return false;
        int at = u - 1, n = (int)_lu[at];
        if (n != tail.Length) return false;
        for (int k = 0; k < n; k++)
        {   // (bits: -0 / NaN payloads are different uniforms. Plain indexers: no pinned span, no generic helper the device's trimmed images might lack)
            var t = tail[k]; int o = at + 1 + k * 4;
            if (BitConverter.SingleToInt32Bits(t.r) != BitConverter.SingleToInt32Bits(_lu[o]) || BitConverter.SingleToInt32Bits(t.g) != BitConverter.SingleToInt32Bits(_lu[o + 1])
                || BitConverter.SingleToInt32Bits(t.b) != BitConverter.SingleToInt32Bits(_lu[o + 2]) || BitConverter.SingleToInt32Bits(t.a) != BitConverter.SingleToInt32Bits(_lu[o + 3])) return false;
        }
        return true;
    }
    int LitTailPut(Span<FColor> tail)
    {
        int n = tail.Length, need = _nlu + 1 + n * 4;
        if (_lu.Length < need) Array.Resize(ref _lu, Math.Max(need, Math.Max(256, _lu.Length * 2)));
        int at = _nlu; _lu[at] = n;
        for (int k = 0; k < n; k++) { var t = tail[k]; int o = at + 1 + k * 4; _lu[o] = t.r; _lu[o + 1] = t.g; _lu[o + 2] = t.b; _lu[o + 3] = t.a; }
        _nlu = need; LitGpuBatches++;
        return at + 1;
    }
    /// <summary>Flush: the batch's uniforms (the program is in use). U4 skips a value the location already holds (SHEPHERD_K11_UNIFORMS).</summary>
    void LitTailSend(int u)
    {
        if (u == 0) return;
        int at = u - 1, n = (int)_lu[at]; var p = _litGpu;
        for (int k = 0; k < n; k++) { int o = at + 1 + k * 4; U4(p, p.UP[k], _lu[o], _lu[o + 1], _lu[o + 2], _lu[o + 3]); }
    }
    /// <summary>DrawCore's queue step for a lit-gpu draw while kit 14.2's canvas batching is on (K142Queue's first half: the last batch when its
    /// state and tail are the same, else a new batch; these programs never look back and their boxes are never read: an empty box).</summary>
    void LitGpuQueue(Tex bt, uint bl, bool wrap, Tex view, int ni, Span<FColor> tail)
    {
        if (_kbX0 == null) K142Grow(_b.Length);
        if (_nb > 0)
        {
            int last = _nb - 1;
            if (K142Same(in _b[last], bt, bl, PLitGpu, wrap, view) && LitTailSame(_b[last].U, tail))
            {
                if (_kbEnd[last] == _ni) { _b[last].Ni += ni; _kbEnd[last] += ni; } else K142Seg(last, ni);
                return;
            }
        }
        if (_nb == _b.Length) Array.Resize(ref _b, _b.Length * 2);
        K142Grow(_nb + 1);
        _b[_nb] = new Batch { Tex = bt, Blend = bl, Prog = PLitGpu, Wrap = wrap, ClipOn = view.ClipOn, Cx = view.Cx, Cy = view.Cy, Cw = view.Cw, Ch = view.Ch, Base = _chunkBase, I0 = _ni, Ni = ni, U = LitTailPut(tail) };
        _kbX0[_nb] = 0; _kbY0[_nb] = 0; _kbX1[_nb] = 0; _kbY1[_nb] = 0; _kbEnd[_nb] = _ni + ni;
        _nb++;
    }
}
