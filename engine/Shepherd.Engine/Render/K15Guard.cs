using Shepherd.Engine.Native;
using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

/// <summary>Kit 15 fixes (vita/notes/kit15-fixes.md section 2): THE GUARD BAND. A world triangle that crosses the camera's near (or far) plane is
/// clipped against it in clip space (WorldEmitter.ClipTriangles, polish round 2). With a perspective camera whose near plane is close (0.01 units
/// is common), a corner made there has clip w ~0.01 and lands hundreds of thousands of pixels off screen; a rasterizer handed such a triangle
/// draws it black or with its texture stretched (seen on the Mac and the Vita alike). Unity's GPU clips the same triangle in clip space with a
/// guard band, so only pixels on screen are ever made. With this row on, a polygon that came out of the near / far clip with a corner beyond the
/// band |x| &lt;= G w, |y| &lt;= G w (G = 4: four times the screen's half size each way) is clipped against the band's four planes too (the same
/// Sutherland-Hodgman step, the same clip-space interpolation of position, colour and uv); the new corners land a few thousand pixels out at most.
/// In exact arithmetic the polygon covers the same region of the screen with the same interpolated attributes (the screen lies inside the
/// band) -- but only if the attributes are interpolated perspective-correctly: a draw drawn affinely (sprite shapes, owner-local draws) would
/// take its uv between whatever corners the clip made, so its picture would depend on where the band cuts. So a draw that had a band-clipped
/// polygon goes to the GPU WITH each vertex's clip w (WorldEmitter.Out / SceneRenderer.SubmitFiltered; K13Looks.Persp's path, Unity's GPU rule);
/// what is left is float rounding (edges, fan seams), a few levels (Mac: section 2 of the note -- every changed pixel lies inside a draw the
/// band clipped; G 4 / 16 / 64 agree). What changes: only triangles
/// that cross the near or far plane AND have a corner beyond the band after that clip -- every other triangle keeps its vertices, indices and
/// order bit for bit (a crossing triangle whose clipped polygon lies inside the band is kit 14.4's too). Triangles that do not cross the near /
/// far planes are never band-clipped (their corners are their own vertices, as kit 14.4 draws them; the census counts the ones beyond the band:
/// <see cref="Summary"/>). Every path: the frame's own emitter, the render thread's replay emitter (the same class), sprite shapes on either
/// thread, the owner-local code's RenderKit.ClipTriangles; kit 14.4's native prep (k144_cprep.c) only walks and culls renderers -- it builds
/// no vertex and clips nothing.
/// <c>SHEPHERD_K15_GUARD</c>: unset / 1 = ON (G 4); 0 = kit 14.4 (near / far only); a number 1.5-64 = the band at that many w (test).
/// Mac / tools builds only: <c>SHEPHERD_K15_GUARD_CENSUS=1</c> one line per band-clipped draw (the first 400), its frame and texture;
/// <c>SHEPHERD_K15_GUARD_DUMP=&lt;file&gt;[:&lt;every&gt;]</c> the screen polygon of every band-clipped polygon ("f" lines) and every triangle of the
/// draws that had one ("d" lines) on the frames f with f % every in {every - 1, 0, 1} (default every 50: the shots of a drive) -- the footprints
/// the pixel classification reads (vita/notes/kit15-fixes.md section 2).</summary>
[ProfileOnly]
public static class K15Guard
{
    /// <summary>The band in multiples of w (0 = off: kit 14.4).</summary>
    public static readonly float G = Read();
    public static bool On => G > 0f;
    static float Read()
    {
        var v = Environment.GetEnvironmentVariable("SHEPHERD_K15_GUARD")?.Trim();
        if (string.IsNullOrEmpty(v) || v == "1") return 4f;
        if (v == "0") return 0f;
        return float.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var g) && g >= 1.5f && g <= 64f ? g : 4f;
    }
#if !SHEPHERD_EBOOT
    /// <summary>SHEPHERD_K15_GUARD_CENSUS=1 (Mac / tools only): a line per band-clipped draw.</summary>
    public static readonly bool Census = Environment.GetEnvironmentVariable("SHEPHERD_K15_GUARD_CENSUS") == "1";
    static int _censusLines;
    internal static void CensusDraw(int frame, string tex, int tris, int bandTris, float minW, float maxR)
    {
        if (++_censusLines > 400) return;
        Log.Info($"[k15 guard] f{frame} draw '{tex ?? "?"}': {tris} triangle(s) out, {bandTris} polygon(s) clipped to the band; their corners before the band: smallest w {minW:G4}, largest |x|/w or |y|/w {maxR:G4}");
    }
    // SHEPHERD_K15_GUARD_DUMP (Mac only): "f<frame> x,y x,y ... | prX prY prW prH gh" per band-clipped polygon (its corners after the band, in the
    // emitter's pixel space: Lerp's / Project's position), on the frames near every <every>-th
    static readonly System.IO.StreamWriter _dump = OpenDump(out _dumpEvery);
    static readonly int _dumpEvery;
    static System.IO.StreamWriter OpenDump(out int every)
    {
        every = 50;
        var v = Environment.GetEnvironmentVariable("SHEPHERD_K15_GUARD_DUMP");
        if (string.IsNullOrEmpty(v)) return null;
        int c = v.LastIndexOf(':');
        if (c > 0 && int.TryParse(v.Substring(c + 1), out var e) && e >= 3) { every = e; v = v.Substring(0, c); }
        return new System.IO.StreamWriter(v, false);
    }
    internal static bool DumpOn(int frame) { if (_dump == null) return false; int r = frame % _dumpEvery; return r == 0 || r == 1 || r == _dumpEvery - 1; }
    internal static void DumpPoly(int frame, Vertex[] vb, int[] p, int n, in RectF pr, float gh)
    {
        var sb = new System.Text.StringBuilder(32 + n * 24);
        sb.Append('f').Append(frame);
        for (int j = 0; j < n; j++) sb.Append(' ').Append(vb[p[j]].position.x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(vb[p[j]].position.y.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
        sb.Append(" | ").Append(pr.X).Append(' ').Append(pr.Y).Append(' ').Append(pr.W).Append(' ').Append(pr.H).Append(' ').Append(gh);
        lock (_lk) _dump.WriteLine(sb.ToString());
    }
    /// <summary>Every triangle of a draw the band clipped ("d<frame> x,y x,y x,y" per triangle): the draw goes with its w, so all of it may change.</summary>
    internal static void DumpDraw(int frame, Vertex[] vb, int[] ib, int ni)
    {
        var sb = new System.Text.StringBuilder(64 + ni * 12);
        for (int k = 0; k + 2 < ni; k += 3)
        {
            sb.Append('d').Append(frame);
            for (int j = 0; j < 3; j++) { var p = vb[ib[k + j]].position; sb.Append(' ').Append(p.x.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(',').Append(p.y.ToString("R", System.Globalization.CultureInfo.InvariantCulture)); }
            sb.Append('\n');
        }
        lock (_lk) _dump.Write(sb.ToString());
    }
    static void DumpFlush() { if (_dump != null) lock (_lk) _dump.Flush(); }
#endif
    // the census (both threads report at their frame's end: the main thread for its own draws, the render thread for the replayed ones)
    static readonly object _lk = new();
    static long _tris, _draws, _outsideKept;
    // the frames with a band clip as up to 64 ranges [start, end] (fixed: 512 bytes, nothing grows over a long session); the two threads can report out of
    // order (the main thread's frame N + 1 before the render thread's N): a frame next to two ranges joins them. Full: the frame joins the last range (_approx)
    static readonly int[] _rs = new int[64], _re = new int[64];
    static int _nr; static bool _approx;
    /// <summary>A frame's band clips (<paramref name="frame"/>: the frame the draws belong to; 0 / 0: nothing to note).</summary>
    internal static void Note(int frame, int tris, int draws)
    {
        if (tris <= 0 && draws <= 0) return;
        lock (_lk)
        {
            _tris += tris; _draws += draws;
            for (int i = _nr - 1; i >= 0 && i >= _nr - 4; i--)   // (the last few ranges: the reports come in frame order but for a frame or two)
            {
                if (frame >= _rs[i] && frame <= _re[i]) return;
                if (frame == _re[i] + 1) { _re[i] = frame; if (i + 1 < _nr && _rs[i + 1] == frame + 1) { _re[i] = _re[i + 1]; Remove(i + 1); } return; }
                if (frame == _rs[i] - 1) { _rs[i] = frame; if (i > 0 && _re[i - 1] == frame - 1) { _re[i - 1] = _re[i]; Remove(i); } return; }
            }
            int at = _nr; while (at > 0 && _rs[at - 1] > frame) at--;   // (a new range, kept in order)
            if (_nr == _rs.Length) { _approx = true; int j = Math.Max(0, at - 1); if (frame < _rs[j]) _rs[j] = frame; if (frame > _re[j]) _re[j] = frame; return; }
            for (int k = _nr; k > at; k--) { _rs[k] = _rs[k - 1]; _re[k] = _re[k - 1]; }
            _rs[at] = frame; _re[at] = frame; _nr++;
        }
    }
    static void Remove(int i) { for (int k = i; k + 1 < _nr; k++) { _rs[k] = _rs[k + 1]; _re[k] = _re[k + 1]; } _nr--; }
    /// <summary>Triangles inside the near / far planes with a corner beyond the band (kept as kit 14.4 draws them: counted only, Mac / tools builds).</summary>
    internal static void NoteOutsideKept(int n) { if (n > 0) lock (_lk) _outsideKept += n; }
    /// <summary>The end line.</summary>
    public static string Summary()
    {
#if !SHEPHERD_EBOOT
        DumpFlush();
#endif
        if (!On) return "[k15 guard] OFF (SHEPHERD_K15_GUARD=0): near / far clipping only (kit 14.4)";
        lock (_lk)
        {
            long frames = 0; var sb = new System.Text.StringBuilder();
            for (int i = 0; i < _nr; i++)
            {
                frames += _re[i] - _rs[i] + 1L;
                if (i < 40) { sb.Append(i == 0 ? "" : ", ").Append(_rs[i]); if (_re[i] != _rs[i]) sb.Append('-').Append(_re[i]); }
                else if (i == 40) sb.Append(", ...");
            }
            return $"[k15 guard] ON (G {G:G4} w): {_tris:N0} triangle(s) of {_draws:N0} draw(s) clipped to the guard band in {(_approx ? "about " : "")}{frames:N0} frame(s){(_nr > 0 ? $" (f{_rs[0]}..f{_re[_nr - 1]}: {sb})" : "")}; " +
                   $"triangles inside the near / far planes with a corner beyond the band in the draws that clip, kept as kit 14.4 draws them: {(Counted ? _outsideKept.ToString("N0") : "not counted on the Vita")} (SHEPHERD_K15_GUARD=0 = kit 14.4)";
        }
    }
#if SHEPHERD_EBOOT
    const bool Counted = false;
#else
    const bool Counted = true;
#endif
    public static string Describe() => On ? $"[k15 guard] ON: a triangle that crosses the near / far plane is clipped to the guard band |x|, |y| <= {G:G4} w too (SHEPHERD_K15_GUARD=0 = kit 14.4)" : "[k15 guard] OFF (SHEPHERD_K15_GUARD=0): kit 14.4";
}
