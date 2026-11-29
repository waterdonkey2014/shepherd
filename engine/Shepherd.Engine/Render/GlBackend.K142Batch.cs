using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

// Kit 14.2 menu (Render/K142Menu.cs, SHEPHERD_K142_BATCH): canvas batching in the GL backend. A queued batch keeps the box of the pixels its draws
// can touch; a draw that cannot join the last batch looks back over the queue for a batch of its state, passing only batches whose boxes its own
// box does not meet, and joins it. Its indices are written after the queue's as before and recorded as a segment of that batch; the flush puts
// every batch's indices together (its own range, then its segments in order) before the upload, so each batch is still one glDrawElements.
// With the row off nothing here runs and nothing here is allocated (DrawCore's merge is the one it always was): the arrays below are made at
// the row's first queued draw. The repack works in place in the queue's own index list; its only scratch holds the joined draws' indices.
public sealed unsafe partial class GlBackend
{
    /// <summary>The row's switch and the Mac negative control for this backend (the k142batchtest runs both arms in one process).</summary>
    internal bool K142On = K142Menu.Batch; internal string K142Neg = K142Menu.NegCtl; internal int K142LastFlushBatches;
    /// <summary>The negative control "batch" / "batchfront" (Mac tests): the overlap test skipped (read once, not per draw).</summary>
    internal bool K142NegOverlap = K142Menu.NegCtl is "batch" or "batchfront";
    // per batch: its pixel box (half-open), where its own index range ends, its place after the repack (made at the row's first draw; 6 x 256 ints)
    int[] _kbX0, _kbY0, _kbX1, _kbY1, _kbEnd, _kbOut;
    int[] _ksB, _ksI0, _ksNi; int _kns;   // the segments of this flush: batch, first index, count (made at the first joined draw; 3 x 64 ints)
    ushort[] _kSeg;                        // the repack's scratch: the joined draws' indices only (made at the first repack, grown to the largest flush's)
    /// <summary>Kit 14.2 menu: draws that joined an earlier batch, look-backs and the batches they passed, vertices boxed (run totals; under the MT
    /// pipeline with the render thread submitting they are written on that thread and read on the main thread: counts, one frame late at most).</summary>
    internal static long K142Joined, K142Frames, K142NegPassed, K142Looks, K142Steps, K142BoxVerts; internal static int K142LastJoined; int _kJoinedFrame;
    /// <summary>Kit 14.2 menu (the memory line): bytes this row holds in this backend now (0 with the row off: nothing made).</summary>
    /// <summary>(the k142batchtest) GL draws and vertex-chunk starts of the frame so far.</summary>
    internal int CurDrawsOut => _cur.DrawsOut; internal int CurChunks => _cur.Chunks;
    internal long K142HeldBytes => (_kbX0 == null ? 0 : 6L * _kbX0.Length * 4) + (_ksB == null ? 0 : 3L * _ksB.Length * 4) + (_kSeg == null ? 0 : 2L * _kSeg.Length);

    /// <summary>The pixels a draw can touch: its vertices' box to whole pixels, cut by the scissor and the target (empty: x0 >= x1). A vertex that
    /// is NaN, infinite or beyond +-1e7 makes the box the whole target. (Per vertex: 4 compares and 2 adds -- the two running sums catch a NaN /
    /// infinite coordinate after the loop, the min / max catch a huge one: the same box as testing every vertex's range, for half the compares.)</summary>
    void K142Box(Span<Vertex> v, Tex view, out int x0, out int y0, out int x1, out int y1)
    {
        float mnx = float.PositiveInfinity, mny = float.PositiveInfinity, mxx = float.NegativeInfinity, mxy = float.NegativeInfinity, sx = 0f, sy = 0f;
        foreach (ref readonly var q in v)
        {
            float x = q.position.x, y = q.position.y;
            sx += x; sy += y;
            if (x < mnx) mnx = x; if (x > mxx) mxx = x; if (y < mny) mny = y; if (y > mxy) mxy = y;
        }
        K142BoxVerts += v.Length;
        // (a NaN or infinity makes its sum NaN or infinite -- x - x is then not 0; finite values within +-1e7 never overflow a float sum)
        bool bad = !(sx - sx == 0f && sy - sy == 0f && mnx >= -1e7f && mxx <= 1e7f && mny >= -1e7f && mxy <= 1e7f);
        var tg = _target; int tw = tg?.W ?? W, th = tg?.H ?? H;
        if (bad) { x0 = 0; y0 = 0; x1 = tw; y1 = th; }
        else { x0 = Fl(mnx); y0 = Fl(mny); x1 = Ce(mxx); y1 = Ce(mxy); if (x1 == x0) x1++; if (y1 == y0) y1++; }
        if (x0 < 0) x0 = 0; if (y0 < 0) y0 = 0; if (x1 > tw) x1 = tw; if (y1 > th) y1 = th;
        if (view.ClipOn)
        {
            int cx1 = view.Cx + (view.Cw > 0 ? view.Cw : 0), cy1 = view.Cy + (view.Ch > 0 ? view.Ch : 0);
            if (x0 < view.Cx) x0 = view.Cx; if (y0 < view.Cy) y0 = view.Cy; if (x1 > cx1) x1 = cx1; if (y1 > cy1) y1 = cy1;
        }
    }
    // floor / ceil of a float in [-1e7, 1e7] by integer arithmetic (no CoreLib call in the per-draw path: a trimmed CoreLib method may run
    // interpreted on the device -- the kit #11 lesson)
    static int Fl(float x) { int i = (int)x; return x < i ? i - 1 : i; }
    static int Ce(float x) { int i = (int)x; return x > i ? i + 1 : i; }
    static bool Meet(int ax0, int ay0, int ax1, int ay1, int bx0, int by0, int bx1, int by1) =>
        ax0 < ax1 && ay0 < ay1 && bx0 < bx1 && by0 < by1 && ax0 < bx1 && bx0 < ax1 && ay0 < by1 && by0 < ay1;
    void K142Grow(int need)
    {
        if (_kbX0 == null) { int n0 = Math.Max(256, need); _kbX0 = new int[n0]; _kbY0 = new int[n0]; _kbX1 = new int[n0]; _kbY1 = new int[n0]; _kbEnd = new int[n0]; _kbOut = new int[n0]; return; }
        if (_kbX0.Length >= need) return;
        int n = Math.Max(need, _kbX0.Length * 2);
        Array.Resize(ref _kbX0, n); Array.Resize(ref _kbY0, n); Array.Resize(ref _kbX1, n); Array.Resize(ref _kbY1, n); Array.Resize(ref _kbEnd, n); Array.Resize(ref _kbOut, n);
    }
    void K142Union(int k, int x0, int y0, int x1, int y1)
    {
        if (x0 >= x1 || y0 >= y1) return;
        if (_kbX0[k] >= _kbX1[k] || _kbY0[k] >= _kbY1[k]) { _kbX0[k] = x0; _kbY0[k] = y0; _kbX1[k] = x1; _kbY1[k] = y1; return; }
        if (x0 < _kbX0[k]) _kbX0[k] = x0; if (y0 < _kbY0[k]) _kbY0[k] = y0; if (x1 > _kbX1[k]) _kbX1[k] = x1; if (y1 > _kbY1[k]) _kbY1[k] = y1;
    }
    void K142Seg(int k, int n)
    {
        if (_ksB == null) { _ksB = new int[64]; _ksI0 = new int[64]; _ksNi = new int[64]; }
        if (_kns > 0 && _ksB[_kns - 1] == k && _ksI0[_kns - 1] + _ksNi[_kns - 1] == _ni) { _ksNi[_kns - 1] += n; return; }   // (the same batch's segment, continued)
        if (_kns == _ksB.Length) { Array.Resize(ref _ksB, _kns * 2); Array.Resize(ref _ksI0, _kns * 2); Array.Resize(ref _ksNi, _kns * 2); }
        _ksB[_kns] = k; _ksI0[_kns] = _ni; _ksNi[_kns] = n; _kns++;
    }

    /// <summary>DrawCore's queue step with the row on: join the last batch, or an earlier one by the rule, or start a batch. True = joined.</summary>
    bool K142Queue(Tex bt, uint bl, byte prog, bool wrap, Tex view, Span<Vertex> v, int ni)
    {
        if (_kbX0 == null) K142Grow(_b.Length);
        // The grab program and the programs from 4 on never look back, and a look-back stops at their batches whatever their boxes say (the
        // loop below): their boxes are never read, so they are not computed (an empty box).
        bool movable = prog != PGrab && prog < PPersp;
        int x0 = 0, y0 = 0, x1 = 0, y1 = 0;
        if (movable) K142Box(v, view, out x0, out y0, out x1, out y1);
        if (_nb > 0)
        {
            int last = _nb - 1;
            if (K142Same(in _b[last], bt, bl, prog, wrap, view))
            {   // the last batch: its own range when it ends at the queue's end, else a segment (a later draw joined an earlier batch)
                if (_kbEnd[last] == _ni) { _b[last].Ni += ni; _kbEnd[last] += ni; } else K142Seg(last, ni);   // (a batch's Ni is its own range until the repack)
                K142Union(last, x0, y0, x1, y1); return true;
            }
            if (movable)
            {
                bool neg = K142NegOverlap;
                int stop = _nb - 1 - K142Menu.BatchBack; if (stop < 0) stop = 0;
#if !SHEPHERD_EBOOT
                if (K142Neg == "batchfront")
                {   // (Mac test: the FIRST queued batch of the state, overlaps ignored -- the most reordering)
                    for (int k = 0; k < last; k++) if (K142Same(in _b[k], bt, bl, prog, wrap, view) && _b[k].Prog != PGrab) { K142Seg(k, ni); K142Union(k, x0, y0, x1, y1); K142Joined++; K142NegPassed++; return true; }
                }
#endif
                K142Looks++;
                for (int k = last; k >= stop; k--)
                {
                    K142Steps++;
                    if (k != last && K142Same(in _b[k], bt, bl, prog, wrap, view))
                    {
                        K142Seg(k, ni); K142Union(k, x0, y0, x1, y1);
                        K142Joined++; if (_kJoinedFrame != _frame) { _kJoinedFrame = _frame; K142LastJoined = 0; } K142LastJoined++;
                        return true;
                    }
                    if (_b[k].Prog == PGrab || _b[k].Prog >= PPersp) break;   // (never across those programs' batches; their boxes are not kept)
                    if (Meet(x0, y0, x1, y1, _kbX0[k], _kbY0[k], _kbX1[k], _kbY1[k])) { if (!neg) break; K142NegPassed++; }   // its pixels meet this batch's: it cannot be drawn before it (the negative control passes it: counted)
                }
            }
        }
        if (_nb == _b.Length) Array.Resize(ref _b, _b.Length * 2);
        K142Grow(_nb + 1);
        _b[_nb] = new Batch { Tex = bt, Blend = bl, Prog = prog, Wrap = wrap, ClipOn = view.ClipOn, Cx = view.Cx, Cy = view.Cy, Cw = view.Cw, Ch = view.Ch, Base = _chunkBase, I0 = _ni, Ni = ni };
        _kbX0[_nb] = x0; _kbY0[_nb] = y0; _kbX1[_nb] = x1; _kbY1[_nb] = y1; _kbEnd[_nb] = _ni + ni;
        _nb++;
        return false;
    }
    bool K142Same(in Batch b, Tex bt, uint bl, byte prog, bool wrap, Tex view) =>
        b.Base == _chunkBase && b.Tex == bt && b.Blend == bl && b.Prog == prog && b.Wrap == wrap && b.ClipOn == view.ClipOn
        && (!view.ClipOn || (b.Cx == view.Cx && b.Cy == view.Cy && b.Cw == view.Cw && b.Ch == view.Ch));

    /// <summary>Flush, before the upload: every batch's indices together (its own range, then its segments in queue order); each batch is one
    /// range again. Nothing to do when no draw joined an earlier batch in this flush. In place: (1) the segments' indices go to the scratch;
    /// (2) each batch's new start = the sum of the earlier batches' own ranges and segments; (3) the own ranges move there, the last batch first --
    /// a batch's new start is never before its old one and never before the end of the batch before it (a segment written before a batch's own
    /// range always belongs to an earlier batch), so a move never overwrites an own range still to be moved (Array.Copy within one array is a
    /// memmove); (4) the segments are written after their batches' own ranges, in queue order.</summary>
    void K142Repack()
    {
        if (_kns == 0) return;
#if !SHEPHERD_EBOOT
        if (K142Neg == "batchdrop") { _kns = 0; return; }   // (Mac test: the joined draws never drawn -- the pictures must differ)
#endif
        int segs = 0;
        for (int s = 0; s < _kns; s++) segs += _ksNi[s];
        if (_kSeg == null || _kSeg.Length < segs) _kSeg = new ushort[Math.Max(segs, _kSeg == null ? 1024 : _kSeg.Length * 2)];
        for (int s = 0, w = 0; s < _kns; s++) { Array.Copy(_i, _ksI0[s], _kSeg, w, _ksNi[s]); w += _ksNi[s]; }
        Array.Clear(_kbOut, 0, _nb);
        for (int s = 0; s < _kns; s++) _kbOut[_ksB[s]] += _ksNi[s];   // (each batch's segments' total, then its new start)
        for (int k = 0, w = 0; k < _nb; k++) { int t = _kbOut[k]; _kbOut[k] = w; w += _kbEnd[k] - _b[k].I0 + t; }
        for (int k = _nb - 1; k >= 0; k--)
        {
            ref var b = ref _b[k];
            int own = _kbEnd[k] - b.I0, to = _kbOut[k];
            if (to != b.I0) Array.Copy(_i, b.I0, _i, to, own);
            b.I0 = to; _kbEnd[k] = to + own;   // (from here _kbEnd = where the batch's next segment goes)
        }
        for (int s = 0, r = 0; s < _kns; s++)
        {
            int k = _ksB[s], n = _ksNi[s];
            Array.Copy(_kSeg, r, _i, _kbEnd[k], n); _kbEnd[k] += n; r += n;
        }
        for (int k = 0; k < _nb; k++) _b[k].Ni = _kbEnd[k] - _b[k].I0;
        _kns = 0;
    }
}
