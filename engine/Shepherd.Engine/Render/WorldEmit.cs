using Shepherd.Engine.Native;
using UnityEngine;
using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

/// <summary>The world pass's vertex build (menu-speed, stage "multicore render-prep pipeline"; was SceneRenderer's static EmitSprite /
/// EmitMesh / EmitGlow / ClipTriangles / ClipPoly / Lerp and the shared buffers, moved here unchanged, expression for expression). An
/// instance owns its scratch buffers and clip counters, so the vertex build can run on two threads:
/// - <see cref="SceneRenderer.Emit0"/>: the frame's own pass (single-threaded rendering, and every draw SHEPHERD_MT_RENDER=1 does not
///   defer); its <see cref="VBuf"/> / <see cref="IBuf"/> are also the UI pass's shared buffers, as before; its draws go to
///   SceneRenderer.SubmitIdx (texture handle, backend, counters, stream recorder), as before
/// - the MT replay's own instance (Render/MtRender.cs): the same code on inputs captured when the frame was recorded; its draws go to the
///   replay's sink (the texture handle was resolved at record time).
/// The arithmetic, the index filtering, the near/far clipping and the order of everything are the old code's; only where the buffers
/// live and where a finished draw goes are parameters.</summary>
internal sealed class WorldEmitter
{
    public Vertex[] VBuf; public int[] IBuf;
    Vector4[] _cvbuf;
    /// <summary>The clip positions of the current draw (RenderKit.ClipPositions: the owner-local code reads them, after ClipTriangles too).</summary>
    internal Vector4[] CBuf => _cvbuf;
    int[] _ctri;
    /// <summary>The frame's own emitter: the shared buffers' sizes as they always were (4096 vertices, 8192 indices).</summary>
    public WorldEmitter() : this(4096, 8192, 1024) { }
    /// <summary>The MT replay's: smaller to start (they grow like the others; one world draw at a time, ~500 vertices at the menu).</summary>
    public WorldEmitter(int verts, int indices, int clipTris) { VBuf = new Vertex[verts]; IBuf = new int[indices]; _cvbuf = new Vector4[verts]; _ctri = new int[clipTris]; }
    readonly int[] _polyA = new int[12], _polyB = new int[12];
    /// <summary>Triangles clipped / dropped against the near-far planes since the counters were last reset.</summary>
    public int ClipTris, DropTris;
    /// <summary>Null: finished draws go to SceneRenderer.SubmitIdx. Else the MT replay's sink.</summary>
    internal MtRender.Sink Rx;

    /// <summary>The scratch buffers' size (the [mt] lines).</summary>
    public long Bytes => VBuf.Length * 32L + IBuf.Length * 4L + _cvbuf.Length * 16L + _ctri.Length * 4L;
    public Vertex[] Verts(int n) { if (VBuf.Length < n) VBuf = new Vertex[Math.Max(n, VBuf.Length * 2)]; return VBuf; }
    internal Vector4[] ClipBuf(int n) { _band = false; if (_cvbuf.Length < n) _cvbuf = new Vector4[Math.Max(n, _cvbuf.Length * 2)]; return _cvbuf; }   // (kit 15 fixes: a new draw's build -- no band clip yet)

    void Out(Vertex[] v, int nv, int[] ib, int ni, NTexture tex, uint blend, bool sdf, bool world = false)
    {
#if !SHEPHERD_EBOOT
        if (_gPending) CensusOut(tex);   // kit 15 fixes: SHEPHERD_K15_GUARD_CENSUS (Mac only)
#endif
        if (_skip0 && !sdf)
        {   // kit #7 spine (Render/SpineSkip.cs): a Spine draw's triangles of colour 0 leave the GPU draw (none left: no draw call; the
            // black-frame watch still sees the draw, as SubmitIdx would show it)
            int nf = SpineSkip.Filter(v, ib, ni);
            if (nf < 3) { if (Rx == null) SceneRenderer.SkippedDraw(v, nv, ni, tex, blend); K11Rec?.Keep(v, nv, ib, ni, false); return; }
            ni = nf;
        }
        bool band = _band; _band = false;   // kit 15 fixes: this draw's polygons were clipped to the guard band (ClipTriangles) -- drawn with their w (below)
#if !SHEPHERD_EBOOT
        if (band && K15Guard.DumpOn(Runtime.Time.FrameCount)) K15Guard.DumpDraw(Runtime.Time.FrameCount, v, ib, ni - ni % 3);   // (Mac: SHEPHERD_K15_GUARD_DUMP)
#endif
        var pw = (world || band) && K13Looks.Persp && !sdf ? PerspW(nv) : null;   // kit #13 looks (off: no call)
        K11Rec?.Keep(v, nv, ib, ni, true, pw);   // kit #11 gpu1 (SHEPHERD_K11_REUSE=1): the finished draw, kept for the next frame (null: no call; kit #13 looks: with its w)
        if (pw != null) { if (Rx == null) SceneRenderer.SubmitIdxW(v, nv, ib, ni, tex, blend, pw); else Rx.DrawW(v, nv, ib, ni, blend, pw); return; }
        if (Rx == null) SceneRenderer.SubmitIdx(v, nv, ib, ni, tex, blend, sdf);
        else Rx.Draw(v, nv, ib, ni, blend, sdf);
    }
    /// <summary>Kit #13 looks (K13Looks.Persp): the current world draw's clip w per vertex (the clip positions Project / ClipTriangles left in
    /// _cvbuf[0..nv), clamped as Project clamps them), or null when every w is exactly 1 (an orthographic camera: the affine mapping is exact).</summary>
    float[] PerspW(int nv)
    {
        var cv = _cvbuf; if (nv <= 0 || cv.Length < nv) return null;
        bool any = false;
        for (int i = 0; i < nv; i++) if (cv[i].w != 1f) { any = true; break; }
        if (!any) return null;
        if (_wbuf == null || _wbuf.Length < nv) _wbuf = new float[Math.Max(nv, Math.Max(256, (_wbuf?.Length ?? 0) * 2))];
        for (int i = 0; i < nv; i++) { float w = cv[i].w; _wbuf[i] = w <= 1e-5f ? 1e-5f : w; }
        return _wbuf;
    }
    float[] _wbuf;
    /// <summary>Kit #11 gpu1 (SceneRenderer.K11Reuse.cs): while set, the draw Out finishes is copied into this entry (the frame's own emitter only).</summary>
    internal SceneRenderer.K11Entry K11Rec;
    /// <summary>kit #7 spine: set for the duration of an EmitMesh whose draw may leave out its colour-0 triangles (Render/SpineSkip.cs).</summary>
    bool _skip0;
    /// <summary>Emit's index filter (idx.Where(i => i >= 0 && i &lt; nv)), then the draw.</summary>
    public void Submit(Vertex[] v, int nv, int[] idx, NTexture tex, uint blend, bool sdf, bool world = false)
    {
        if (IBuf.Length < idx.Length) IBuf = new int[Math.Max(idx.Length, IBuf.Length * 2)];
        var ib = IBuf; int ni = 0; for (int k = 0; k < idx.Length; k++) { int ix = idx[k]; if (ix >= 0 && ix < nv) ib[ni++] = ix; }
        Out(v, nv, ib, ni, tex, blend, sdf, world);   // (world: kit #13 looks -- the world emitters' draws, never the UI pass's)
    }

    public void EmitSprite(Vector2[] verts, Vector2[] uvs, ushort[] tris, bool fx, bool fy, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, NTexture tex, Color tint, uint blend)
    {
        int nv = verts.Length;
        if (nv == 0 || tris.Length < 3) return;
        var v = Verts(nv); var cv = ClipBuf(nv); bool premul = blend == BLENDMODE_BLEND_PREMULTIPLIED, outside = false;
        for (int i = 0; i < nv; i++)
        {
            var p = verts[i];
            SceneRenderer.Project(in lw, in vp, in pr, gh, fx ? -p.x : p.x, fy ? -p.y : p.y, 0, out var sx, out var sy, ref cv[i], ref outside);
            ref var d = ref v[i];
            float cr = 1f * tint.r, cg = 1f * tint.g, cb = 1f * tint.b, ca = 1f * tint.a;   // Color.white * tint
            if (premul) { cr *= ca; cg *= ca; cb *= ca; }
            d.position.x = sx; d.position.y = sy; d.color.r = cr; d.color.g = cg; d.color.b = cb; d.color.a = ca;
            if (i < uvs.Length) { var u = uvs[i]; d.tex_coord.x = u.x; d.tex_coord.y = 1f - u.y; } else { d.tex_coord.x = 0f; d.tex_coord.y = 1f - 0f; }   // uv (u.x, u.y, 0, 0)
        }
        // the old (int) copy of the ushort triangles, then Emit's filter
        if (IBuf.Length < tris.Length) IBuf = new int[Math.Max(tris.Length, IBuf.Length * 2)];
        var ib = IBuf; int ni = 0; for (int k = 0; k < tris.Length; k++) { int ix = tris[k]; if (ix >= 0 && ix < nv) ib[ni++] = ix; }
        if (outside) { ni = ClipTriangles(ni, ref nv, in pr, gh); v = VBuf; }
        Out(v, nv, IBuf, ni, tex, blend, false, true);
    }

    public void EmitMesh(Vector3[] pos, Color32[] col, Vector4[] uv, int[] idx, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, NTexture tex, Color tint, uint blend, bool skipZero = false)
    {
        if (pos == null || idx == null || pos.Length == 0 || idx.Length < 3) return;
        _skip0 = skipZero && SpineSkip.On && SpineSkip.NoOpBlend(blend) && !RenderCheck.On;   // kit #7 spine: a Spine skeleton's unlit draw (SceneRenderer.DrawWorld decides)
        try { EmitMeshCore(pos, col, uv, idx, in lw, in vp, in pr, gh, tex, tint, blend); }
        finally { _skip0 = false; }
    }
    void EmitMeshCore(Vector3[] pos, Color32[] col, Vector4[] uv, int[] idx, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, NTexture tex, Color tint, uint blend)
    {
        var v = Verts(pos.Length); var cv = ClipBuf(pos.Length); bool premul = blend == BLENDMODE_BLEND_PREMULTIPLIED, outside = false;
        if (FpsCfg.InlineVertex)
        {   // kit #6 fps: SceneRenderer.Vertex's body written out here, its divisions read from SceneRenderer.B2F (the same values and stores)
            var b2f = SceneRenderer.B2F; float tr = tint.r, tg = tint.g, tb = tint.b, ta = tint.a;
            for (int i = 0; i < pos.Length; i++)
            {
                var p = pos[i];
                SceneRenderer.Project(in lw, in vp, in pr, gh, p.x, p.y, p.z, out var sx, out var sy, ref cv[i], ref outside);
                ref var d = ref v[i];
                float kr, kg, kb, ka;
                if (col != null && i < col.Length) { var k = col[i]; kr = b2f[k.r]; kg = b2f[k.g]; kb = b2f[k.b]; ka = b2f[k.a]; }   // = (float)(int)k.x / 255f
                else { kr = 1f; kg = 1f; kb = 1f; ka = 1f; }
                kr *= tr; kg *= tg; kb *= tb; ka *= ta;
                if (premul) { kr *= ka; kg *= ka; kb *= ka; }
                d.position.x = sx; d.position.y = sy; d.color.r = kr; d.color.g = kg; d.color.b = kb; d.color.a = ka;
                if (uv != null && i < uv.Length) { var u = uv[i]; d.tex_coord.x = u.x; d.tex_coord.y = 1f - u.y; } else { d.tex_coord.x = 0f; d.tex_coord.y = 1f - 0f; }
            }
        }
        else
            for (int i = 0; i < pos.Length; i++)
            {
                var p = pos[i];
                SceneRenderer.Project(in lw, in vp, in pr, gh, p.x, p.y, p.z, out var sx, out var sy, ref cv[i], ref outside);
                SceneRenderer.Vertex(ref v[i], sx, sy, col, uv, i, tint, premul);
            }
        if (!outside) { Submit(v, pos.Length, idx, tex, blend, false, true); return; }
        if (IBuf.Length < idx.Length) IBuf = new int[Math.Max(idx.Length, IBuf.Length * 2)];
        var ib = IBuf; int nv = pos.Length, ni = 0; for (int k = 0; k < idx.Length; k++) { int ix = idx[k]; if (ix >= 0 && ix < nv) ib[ni++] = ix; }
        ni = ClipTriangles(ni, ref nv, in pr, gh);
        Out(VBuf, nv, IBuf, ni, tex, blend, false, true);
    }

    /// <summary>Kit 14.2 world (K142World.NativeMesh): <see cref="EmitMesh"/> on a lit mesh capture's copy in the command list's native arena --
    /// pos[0..np), col[0..nc) (nc = -1: none), uv[0..nu) (nu = -1: none), idx[0..ni) -- the same early-out, the same SpineSkip rule, the same
    /// expressions in the same order, Submit's and the clipped branch's index filter, the same Out. The colour bytes as EmitMeshCore converts
    /// them: through SceneRenderer.B2F (FpsCfg.InlineVertex, the default) or, with SHEPHERD_FPS_VERTEX=0, by SceneRenderer.Vertex's own division
    /// (B2F is filled by that expression: the same bits either way; verify round: the native copies no longer depend on the vertex row).</summary>
    public unsafe void EmitMeshNative(Vector3* pos, int np, Color32* col, int nc, Vector4* uv, int nu, int* idx, int ni, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, Color tint, uint blend, bool skipZero)
    {
        if (np == 0 || ni < 3) return;
        _skip0 = skipZero && SpineSkip.On && SpineSkip.NoOpBlend(blend) && !RenderCheck.On;
        try
        {
            var v = Verts(np); var cv = ClipBuf(np); bool premul = blend == BLENDMODE_BLEND_PREMULTIPLIED, outside = false;
            var b2f = FpsCfg.InlineVertex ? SceneRenderer.B2F : null; float tr = tint.r, tg = tint.g, tb = tint.b, ta = tint.a;
            for (int i = 0; i < np; i++)
            {
                var p = pos[i];
                SceneRenderer.Project(in lw, in vp, in pr, gh, p.x, p.y, p.z, out var sx, out var sy, ref cv[i], ref outside);
                ref var d = ref v[i];
                float kr, kg, kb, ka;
                if (nc >= 0 && i < nc)
                {
                    var k = col[i];
                    if (b2f != null) { kr = b2f[k.r]; kg = b2f[k.g]; kb = b2f[k.b]; ka = b2f[k.a]; }
                    else { kr = (float)(int)k.r / 255f; kg = (float)(int)k.g / 255f; kb = (float)(int)k.b / 255f; ka = (float)(int)k.a / 255f; }   // (SHEPHERD_FPS_VERTEX=0: Vertex's Color32 -> Color)
                }
                else { kr = 1f; kg = 1f; kb = 1f; ka = 1f; }
                kr *= tr; kg *= tg; kb *= tb; ka *= ta;
                if (premul) { kr *= ka; kg *= ka; kb *= ka; }
                d.position.x = sx; d.position.y = sy; d.color.r = kr; d.color.g = kg; d.color.b = kb; d.color.a = ka;
                if (nu >= 0 && i < nu) { var u = uv[i]; d.tex_coord.x = u.x; d.tex_coord.y = 1f - u.y; } else { d.tex_coord.x = 0f; d.tex_coord.y = 1f - 0f; }
            }
            if (IBuf.Length < ni) IBuf = new int[Math.Max(ni, IBuf.Length * 2)];
            var ib = IBuf; int nv = np, n2 = 0; for (int k = 0; k < ni; k++) { int ix = idx[k]; if (ix >= 0 && ix < nv) ib[n2++] = ix; }
            if (!outside) { Out(v, nv, ib, n2, null, blend, false, true); return; }
            n2 = ClipTriangles(n2, ref nv, in pr, gh);
            Out(VBuf, nv, IBuf, n2, null, blend, false, true);
        }
        finally { _skip0 = false; }
    }

    /// <summary>Kit 14.2 world (K142World.ShapeMt): one SpriteShapeRenderer segment as SpriteShapes.Draw builds it on the main thread -- its vertices
    /// pos[0..nv) / uv[0..nv) (the controller's buffers from the segment's first vertex, or the command list's copy of them), its indices ix[0..ni)
    /// (kept when below nv), the colour tint x the draw blend's premultiplication, the same Project, the same near/far clipping -- then the draw as
    /// SubmitFiltered hands it on (no perspective w -- SpriteShapes.Draw never passes one -- unless the guard band clipped the draw: kit 15 fixes, Out).</summary>
    public unsafe void EmitShape(Vector3* pos, Vector2* uvs, ushort* ix, int nv, int nIdx, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, Color tint, uint blend)
    {
        var v = Verts(nv); var cv = ClipBuf(nv); bool outside = false, premul = blend == BLENDMODE_BLEND_PREMULTIPLIED;
        float cr = tint.r, cg = tint.g, cb = tint.b, ca = tint.a; if (premul) { cr *= ca; cg *= ca; cb *= ca; }
        for (int i = 0; i < nv; i++)
        {
            var p = pos[i]; var u = uvs[i];
            SceneRenderer.Project(in lw, in vp, in pr, gh, p.x, p.y, p.z, out var sx, out var sy, ref cv[i], ref outside);
            ref var o = ref v[i];
            o.position.x = sx; o.position.y = sy; o.color.r = cr; o.color.g = cg; o.color.b = cb; o.color.a = ca;
            o.tex_coord.x = u.x; o.tex_coord.y = 1f - u.y;
        }
        if (IBuf.Length < nIdx) IBuf = new int[Math.Max(nIdx, IBuf.Length * 2)];
        var ib = IBuf; int ni = 0; for (int k = 0; k < nIdx; k++) { int id = ix[k]; if (id < nv) ib[ni++] = id; }
        if (outside) { ni = ClipTriangles(ni, ref nv, in pr, gh); v = VBuf; }
        Out(v, nv, IBuf, ni, null, blend, false);
    }

    /// <summary>Glow: an additive mesh with no texture (the volumetric light spheres) as a soft disc: per vertex, the tint x f^2 where f is
    /// the cosine between the vertex's outward direction and the direction to the camera (bright where the sphere faces the camera,
    /// nothing at its rim), drawn with the white texture and the additive blend. The outward direction is the mesh normal when the
    /// mesh has normals (asset meshes are decoded without them), else the direction from the mesh's box centre -- exact for a sphere.
    /// (pos, nrm, cmn, cmx: the mesh's vertices, normals and culling box; white: Texture2D.whiteTexture, taken by the caller.)</summary>
    public void EmitGlow(Vector3[] pos, Vector3[] nrm, Vector3 cmn, Vector3 cmx, int[] idx, in Matrix4x4 lw, in Matrix4x4 vp, in RectF pr, float gh, Color tint, Vector3 cam, uint blend, NTexture white)
    {
        if (pos == null || idx == null || pos.Length == 0 || idx.Length < 3) return;
        // (the culling box is current: MeshOutside ran for this renderer this pass)
        var ctr = Um.Mid(cmn, cmx);   // (CullMin + CullMax) * 0.5f (hop fix: our own arithmetic)
        bool chk = HopCheck.On; if (chk) HopCheck.V3(HopCheck.Vec, ctr, (cmn + cmx) * 0.5f);
        int nv = pos.Length; var v = Verts(nv); var cv = ClipBuf(nv); bool outside = false;
        for (int i = 0; i < nv; i++)
        {
            var p = pos[i];
            SceneRenderer.Project(in lw, in vp, in pr, gh, p.x, p.y, p.z, out var sx, out var sy, ref cv[i], ref outside);
            float wx = lw.m00 * p.x + lw.m01 * p.y + lw.m02 * p.z + lw.m03, wy = lw.m10 * p.x + lw.m11 * p.y + lw.m12 * p.z + lw.m13, wz = lw.m20 * p.x + lw.m21 * p.y + lw.m22 * p.z + lw.m23;
            var n = nrm != null && i < nrm.Length ? nrm[i] : Um.Sub(p, ctr);   // (p - ctr)
            if (chk && !(nrm != null && i < nrm.Length)) HopCheck.V3(HopCheck.Vec, n, p - ctr);
            float nx = lw.m00 * n.x + lw.m01 * n.y + lw.m02 * n.z, ny = lw.m10 * n.x + lw.m11 * n.y + lw.m12 * n.z, nz = lw.m20 * n.x + lw.m21 * n.y + lw.m22 * n.z;
            float vx = cam.x - wx, vy = cam.y - wy, vz = cam.z - wz;
            float nl = MathF.Sqrt(nx * nx + ny * ny + nz * nz) * MathF.Sqrt(vx * vx + vy * vy + vz * vz);
            float f = nl > 1e-12f ? Math.Max(0f, (nx * vx + ny * vy + nz * vz) / nl) : 0f; f *= f;
            ref var d = ref v[i];
            d.position.x = sx; d.position.y = sy; d.color.r = tint.r * f; d.color.g = tint.g * f; d.color.b = tint.b * f; d.color.a = tint.a * f;
            d.tex_coord.x = 0.5f; d.tex_coord.y = 0.5f;
        }
        if (IBuf.Length < idx.Length) IBuf = new int[Math.Max(idx.Length, IBuf.Length * 2)];
        var ib = IBuf; int ni = 0; for (int k = 0; k < idx.Length; k++) { int ix = idx[k]; if (ix >= 0 && ix < nv) ib[ni++] = ix; }
        if (outside) ni = ClipTriangles(ni, ref nv, in pr, gh);
        Out(VBuf, nv, IBuf, ni, white, blend, false, true);
    }

    /// <summary>IBuf[0..ni) (whole triangles of the current draw, vertices VBuf/_cvbuf[0..nv)) clipped against the near and far planes:
    /// kept triangles keep their indices; crossing ones are replaced by their clipped polygon's fan over new vertices appended at nv;
    /// triangles entirely beyond one plane are dropped. Returns the new index count (written back into IBuf).</summary>
    internal int ClipTriangles(int ni, ref int nv, in RectF pr, float gh)
    {
        ni -= ni % 3;
        if (_ctri.Length < ni * 3) _ctri = new int[Math.Max(ni * 3, _ctri.Length * 2)];
        int w = 0, g0 = GuardTris;
#if !SHEPHERD_EBOOT
        if (_gPending) CensusOut(null);   // (a band-clipped draw that never reached Out: its line without a texture name)
        _gDraw = 0; int keptOut = 0;
#endif
        for (int k = 0; k < ni; k += 3)
        {
            int i0 = IBuf[k], i1 = IBuf[k + 1], i2 = IBuf[k + 2];
            Vector4 a = _cvbuf[i0], b = _cvbuf[i1], c = _cvbuf[i2];
            float n0 = a.z + a.w, n1 = b.z + b.w, n2 = c.z + c.w, f0 = a.w - a.z, f1 = b.w - b.z, f2 = c.w - c.z;
            if (n0 >= 0f && n1 >= 0f && n2 >= 0f && f0 >= 0f && f1 >= 0f && f2 >= 0f)
            {
                _ctri[w++] = i0; _ctri[w++] = i1; _ctri[w++] = i2;
#if !SHEPHERD_EBOOT
                if (_g > 0f) { _polyB[0] = i0; _polyB[1] = i1; _polyB[2] = i2; if (Beyond(_polyB, 3)) keptOut++; }   // (Mac census: kept as kit 14.4, counted)
#endif
                continue;
            }
            if ((n0 < 0f && n1 < 0f && n2 < 0f) || (f0 < 0f && f1 < 0f && f2 < 0f) || float.IsNaN(n0 + n1 + n2 + f0 + f1 + f2)) { DropTris++; continue; }
            _polyA[0] = i0; _polyA[1] = i1; _polyA[2] = i2;
            int np = ClipPoly(_polyA, 3, _polyB, true, ref nv, in pr, gh);
            np = ClipPoly(_polyB, np, _polyA, false, ref nv, in pr, gh);
            if (np >= 3 && _g > 0f && Beyond(_polyA, np))
            {
                np = ClipBand(np, ref nv, in pr, gh);   // kit 15 fixes: the guard band (Render/K15Guard.cs; off: no call)
#if !SHEPHERD_EBOOT
                if (np >= 3 && K15Guard.DumpOn(Runtime.Time.FrameCount)) K15Guard.DumpPoly(Runtime.Time.FrameCount, VBuf, _polyA, np, in pr, gh);   // (Mac: SHEPHERD_K15_GUARD_DUMP)
#endif
            }
            if (np < 3) { DropTris++; continue; }
            ClipTris++;
            if (_ctri.Length < w + (np - 2) * 3) Array.Resize(ref _ctri, Math.Max(_ctri.Length * 2, w + (np - 2) * 3));
            for (int j = 1; j + 1 < np; j++) { _ctri[w++] = _polyA[0]; _ctri[w++] = _polyA[j]; _ctri[w++] = _polyA[j + 1]; }
        }
        if (IBuf.Length < w) IBuf = new int[Math.Max(w, IBuf.Length * 2)];
        Array.Copy(_ctri, IBuf, w);
        if (GuardTris != g0) { GuardDraws++; _band = true; }
#if !SHEPHERD_EBOOT
        K15Guard.NoteOutsideKept(keptOut);
        if (GuardTris != g0 && K15Guard.Census) { _gPending = true; _gOutTris = w / 3; _gBand = GuardTris - g0; }
#endif
        return w;
    }
#if !SHEPHERD_EBOOT
    bool _gPending; int _gOutTris, _gBand;
    /// <summary>Mac census (SHEPHERD_K15_GUARD_CENSUS=1): the band-clipped draw's line, with its texture's name when Out has it.</summary>
    void CensusOut(NTexture tex)
    {
        _gPending = false;
        K15Guard.CensusDraw(Runtime.Time.FrameCount, (tex?.Name ?? "?") + (Rx != null ? " (render thread)" : ""), _gOutTris, _gBand, _gMinW, _gMaxR);
    }
#endif
    /// <summary>Kit 15 fixes (Render/K15Guard.cs): the guard band in multiples of w (0 = off: kit 14.4), and this emitter's band clips since the
    /// counters were last taken (GuardTris: polygons clipped to the band; GuardDraws: ClipTriangles calls with at least one).</summary>
    readonly float _g = K15Guard.G;
    public int GuardTris, GuardDraws;
    /// <summary>Kit 15 fixes (verify round): the draw being built had polygons clipped to the band (set by ClipTriangles, cleared by ClipBuf at the
    /// next draw's build, taken by Out / SceneRenderer.SubmitFiltered). Such a draw goes to the GPU WITH each vertex's clip w (K13Looks.Persp's
    /// perspective-correct uv and colour, as Unity's GPU interpolates them) even where the path draws affinely otherwise (sprite shapes, the
    /// owner-local RenderKit draws): an affine mapping between the band's new corners would make the picture depend on where the band cuts
    /// (Mac: G 4 / 16 / 64 gave different floors), the perspective one does not. Draws without a band clip are untouched.</summary>
    bool _band;
    /// <summary>Take (read and clear) the band flag: SceneRenderer.SubmitFiltered's draws (built on Emit0's buffers outside Out).</summary>
    internal bool TakeBand() { bool b = _band; _band = false; return b; }
    /// <summary>The current draw's clip w per vertex for a perspective draw (null: every w 1), as Out takes it.</summary>
    internal float[] PerspWOf(int nv) => PerspW(nv);
    /// <summary>Kit 15.1 (owner 28 Nov, the intro bridge's floor): true when the current draw's clip w (the positions Project / ClipTriangles left
    /// in _cvbuf[0..nv)) spans more than <paramref name="ratio"/> from its nearest corner to its farthest -- where an affine texture mapping
    /// visibly smears a piece close to the camera. Read-only.</summary>
    internal bool WSpanOver(int nv, float ratio)
    {
        var cv = _cvbuf; if (nv <= 0 || cv.Length < nv) return false;
        float lo = float.MaxValue, hi = 0f;
        for (int i = 0; i < nv; i++) { float w = cv[i].w; if (w <= 1e-5f) w = 1e-5f; if (w < lo) lo = w; if (w > hi) hi = w; }
        return hi > lo * ratio;
    }
#if !SHEPHERD_EBOOT
    int _gDraw; float _gMinW, _gMaxR;   // (Mac census: this draw's band clips and the corners' smallest w / largest |x|/w, |y|/w before the band)
#endif
    /// <summary>A corner of the polygon _cvbuf[p[0..n)] beyond the band (|x| > G w or |y| > G w; the comparisons written out: no Abs).</summary>
    bool Beyond(int[] p, int n)
    {
        for (int j = 0; j < n; j++)
        {
            var c = _cvbuf[p[j]]; float gw = _g * c.w;
            if (c.x > gw || -c.x > gw || c.y > gw || -c.y > gw) return true;
        }
        return false;
    }
    /// <summary>The polygon _polyA[0..n) (out of the near / far clip) clipped against the band's four planes (G w - x, G w + x, G w - y, G w + y
    /// >= 0) with ClipPoly's step; the result in _polyA. New corners at nv (Lerp: clip-space interpolation, projected as Project projects).</summary>
    int ClipBand(int n, ref int nv, in RectF pr, float gh)
    {
#if !SHEPHERD_EBOOT
        if (K15Guard.Census)
            for (int j = 0; j < n; j++)
            {
                var c = _cvbuf[_polyA[j]];
                if (_gDraw == 0 && j == 0) { _gMinW = float.MaxValue; _gMaxR = 0f; }
                if (c.w < _gMinW) _gMinW = c.w;
                float r = c.w > 0f ? Math.Max(Math.Max(c.x, -c.x), Math.Max(c.y, -c.y)) / c.w : float.PositiveInfinity;
                if (r > _gMaxR) _gMaxR = r;
            }
        _gDraw++;
#endif
        n = ClipBandStep(_polyA, n, _polyB, 0, ref nv, in pr, gh);
        n = ClipBandStep(_polyB, n, _polyA, 1, ref nv, in pr, gh);
        n = ClipBandStep(_polyA, n, _polyB, 2, ref nv, in pr, gh);
        n = ClipBandStep(_polyB, n, _polyA, 3, ref nv, in pr, gh);
        GuardTris++;
        return n;
    }
    /// <summary>One Sutherland-Hodgman step against a band plane: k 0 = x &lt;= G w, 1 = x >= -G w, 2 = y &lt;= G w, 3 = y >= -G w.</summary>
    int ClipBandStep(int[] src, int n, int[] dst, int k, ref int nv, in RectF pr, float gh)
    {
        int m = 0;
        for (int j = 0; j < n; j++)
        {
            int p = src[j], q = src[(j + 1) % n];
            Vector4 cp = _cvbuf[p], cq = _cvbuf[q];
            float dp = k == 0 ? _g * cp.w - cp.x : k == 1 ? _g * cp.w + cp.x : k == 2 ? _g * cp.w - cp.y : _g * cp.w + cp.y;
            float dq = k == 0 ? _g * cq.w - cq.x : k == 1 ? _g * cq.w + cq.x : k == 2 ? _g * cq.w - cq.y : _g * cq.w + cq.y;
            if (dp >= 0f) dst[m++] = p;
            if ((dp >= 0f) != (dq >= 0f)) dst[m++] = Lerp(p, q, dp / (dp - dq), ref nv, in pr, gh);
        }
        return m;
    }
    /// <summary>One Sutherland-Hodgman step of the polygon src[0..n) against the near (z + w >= 0) or far (w - z >= 0) plane.</summary>
    int ClipPoly(int[] src, int n, int[] dst, bool near, ref int nv, in RectF pr, float gh)
    {
        int m = 0;
        for (int j = 0; j < n; j++)
        {
            int p = src[j], q = src[(j + 1) % n];
            Vector4 cp = _cvbuf[p], cq = _cvbuf[q];
            float dp = near ? cp.z + cp.w : cp.w - cp.z, dq = near ? cq.z + cq.w : cq.w - cq.z;
            if (dp >= 0f) dst[m++] = p;
            if ((dp >= 0f) != (dq >= 0f)) dst[m++] = Lerp(p, q, dp / (dp - dq), ref nv, in pr, gh);
        }
        return m;
    }
    /// <summary>A new vertex at nv: p + t (q - p) in clip space, colour and uv likewise, projected like Project.</summary>
    int Lerp(int p, int q, float t, ref int nv, in RectF pr, float gh)
    {
        int i = nv++;
        if (VBuf.Length <= i) Array.Resize(ref VBuf, VBuf.Length * 2);
        if (_cvbuf.Length <= i) Array.Resize(ref _cvbuf, _cvbuf.Length * 2);
        // _cvbuf[p] + (_cvbuf[q] - _cvbuf[p]) * t as our own arithmetic (hop fix; Vector4 -, * float, + per component: a.x + (b.x - a.x) * t)
        var ca = _cvbuf[p]; var cb = _cvbuf[q];
        var c = Um.Lerp4(ca, cb, t);
        if (HopCheck.On) HopCheck.V4(HopCheck.Vec, c, _cvbuf[p] + (_cvbuf[q] - _cvbuf[p]) * t);
        _cvbuf[i] = c;
        ref var a = ref VBuf[p]; ref var b = ref VBuf[q]; ref var d = ref VBuf[i];
        d.color.r = a.color.r + (b.color.r - a.color.r) * t; d.color.g = a.color.g + (b.color.g - a.color.g) * t; d.color.b = a.color.b + (b.color.b - a.color.b) * t; d.color.a = a.color.a + (b.color.a - a.color.a) * t;
        d.tex_coord.x = a.tex_coord.x + (b.tex_coord.x - a.tex_coord.x) * t; d.tex_coord.y = a.tex_coord.y + (b.tex_coord.y - a.tex_coord.y) * t;
        float cw = c.w <= 1e-5f ? 1e-5f : c.w;
        d.position.x = pr.X + (c.x / cw * 0.5f + 0.5f) * pr.W; d.position.y = gh - (pr.Y + (c.y / cw * 0.5f + 0.5f) * pr.H);
        return i;
    }
}
