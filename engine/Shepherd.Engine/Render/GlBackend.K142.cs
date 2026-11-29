using System.Diagnostics;
using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

// Kit 14.2 track gpu (Render/K142Gpu.cs, vita/notes/kit14-2-gpu.md): a static-mesh draw's multiply blend (BLENDMODE_MOD) through the grab
// path, and the auto rule's self-test. Nothing here runs with SHEPHERD_K142_MODGRAB unset / 0: DrawGpuMeshCore asks ModGrabRoute only for a
// MOD draw with the row on, and 'k142-modgrab' joins the boot set only with the row on.
public sealed unsafe partial class GlBackend
{
    const string K142ModGrabName = "k142-modgrab";
    Prog _mgProg;                        // the composite program (boot set with the row on); null = refused or row off: the blend unit
    Tex _mgDst, _mgSrc;                  // the frame under the draw (copied) / the draw's own output over white; the bound target's size
    int _mgFrame;                        // the last frame the two targets were used (released 60 frames later)
    uint _mgVbo;
    readonly Vertex[] _mgQuad = new Vertex[4];
    Tex _mgSource; int _mgX0, _mgY0, _mgX1, _mgY1;   // the grab draw in progress: its target and box
    bool _mgStOff;                       // the grab draw in progress switched the stencil test off for its first half (on again for the composite)
    bool _mgPoolsAfter;                  // the two targets were made this frame: the frame end logs vitaGL's pools once (their hidden depth-stencil surfaces included)
    // the auto rule: 0 = not decided yet, 1 = the blend unit multiplies (within 1 level; the self-test line says exact or not), 2 = the grab
    // path, 3 = the blend unit (the check could not decide)
    byte _mgVerdict; int _mgTries, _mgUndecided; double _mgTestMs;
    bool _mgInTest, _mgTestGrab, _mgNarrowSaid; float _mgWx, _mgWy; Tex _mgNoClip, _mgT;
    byte[] _mgS, _mgP, _mgR, _mgG, _mgE;  // the self-test's readbacks, one allocation for every try (dropped at the verdict)
    long _mgGrabDraws, _mgBlendDraws, _mgStencilDraws, _mgWriterDraws; int _mgLogFrame = -1, _mgLastDraw = -1; byte _mgLogVerdict; bool _mgOpen, _mgWriterSaid;
    const int MgTestH = 8, MgTestMaxW = 1024, MgMaxTries = 60, MgIdleFrames = 60, MgMinDisc = 64;
    int _mgTestW = 32;                  // the self-test's window: the draw's box width (at most the target's, 1024) x 8 rows at its vertical centre

    /// <summary>A MOD static-mesh draw about to be drawn on the bound target (DrawGpuMeshCore, after its Flush): true = draw it with no blend
    /// into _mgSrc (ModGrabBegin has copied the frame under it and cleared its box to white) and call ModGrabEnd after the draw; false = the
    /// blend unit draws it (as kit 14.1). In auto mode the first such draws of the run run the self-test first. A draw whose stencil state
    /// WRITES (the draw is itself a mask) stays on the blend unit: the composite covers the whole box, so it would write the stencil outside
    /// the mesh's own pixels.</summary>
    bool ModGrabRoute(Prog p, int program, float[] data, int stride, int first, int count, ReadOnlySpan<FColor> uniforms, IntPtr texH, Tex x1, Tex x2, int wrap)
    {
        bool grab;
        if (_mgInTest) grab = _mgTestGrab;
        else
        {
            if (K142Gpu.ModGrab == K142Gpu.Mode.Auto && _mgVerdict == 0) ModGrabSelfTest(p, program, data, stride, first, count, uniforms, texH, x1, x2, wrap);
            grab = K142Gpu.ModGrab == K142Gpu.Mode.Grab || _mgVerdict == 2;
            if (grab && _stOn && _st.Writes)
            {
                grab = false; _mgWriterDraws++;
                if (!_mgWriterSaid) { _mgWriterSaid = true; Log.Warn($"[k142] modgrab: a MOD mesh draw whose stencil state writes (a mask: op {_st.Op}, write mask {_st.WriteMask}): drawn by the blend unit (the grab path's composite would mark its whole box); counted in the modgrab lines"); }
            }
        }
        bool on = grab && ModGrabBegin(p, data, stride, first, count);
        if (!_mgInTest)
        {
            if (on) _mgGrabDraws++; else _mgBlendDraws++;
            if (_stOn) _mgStencilDraws++;
            _mgLastDraw = _frame; _mgOpen = true;
            if (_mgLogFrame < 0 || _frame - _mgLogFrame >= 600 || _mgVerdict != _mgLogVerdict)   // (the first draw, every 600 frames, and the draw that follows a verdict)
            {
                _mgLogFrame = _frame; _mgLogVerdict = _mgVerdict;
                Log.Info($"{MgCounts()}{(on ? $"; this one: program '{p.Name}', box {_mgX0},{_mgY0} {_mgX1 - _mgX0}x{_mgY1 - _mgY0} of {_mgSource.W}x{_mgSource.H}" : "")}");
            }
        }
        return on;
    }
    string MgCounts() => $"[k142] modgrab: verdict {VerdictName()}; MOD mesh draws so far: {_mgGrabDraws} by the grab path, {_mgBlendDraws} by the blend unit"
        + $" ({_mgStencilDraws} under a stencil mask, {_mgWriterDraws} writing the stencil: blend unit) (SHEPHERD_K142_MODGRAB={(K142Gpu.ModGrab == K142Gpu.Mode.Grab ? "2 grab" : "1 auto")})";
    string VerdictName() => K142Gpu.ModGrab == K142Gpu.Mode.Grab ? "the grab path (forced)" : _mgVerdict switch { 0 => "not decided yet", 1 => "the blend unit multiplies: it draws MOD", 2 => "the blend unit is wrong: the grab path", _ => "undecided: the blend unit" };

    /// <summary>The grab path's first half: the draw's box (from attribute 0 when the program takes target pixels through u_xform, else the whole
    /// target; cut to the clip and the target), the frame under it copied to _mgDst, _mgSrc bound with the box cleared to white. False = an
    /// empty box (the draw changes no pixel: the blend unit's call draws nothing either). The stencil test and a partial colour mask (uGUI's
    /// Masks, K12 stencil) are off for this half -- the copy and the draw's own output are the whole box, as the blend unit reads its
    /// inputs -- and back for the composite, which the mask then limits exactly as it limits the blend unit's draw.</summary>
    bool ModGrabBegin(Prog p, float[] data, int stride, int first, int count)
    {
        var src = _target; if (src == null || _copy == null) return false;
        int x0 = 0, y0 = 0, x1 = src.W, y1 = src.H;
        if (p.UXform >= 0 && !_mgInTest)
        {
            float fx0 = float.MaxValue, fy0 = float.MaxValue, fx1 = float.MinValue, fy1 = float.MinValue;
            for (int i = 0; i < count; i++) { int o = (first + i) * stride; float x = data[o], y = data[o + 1]; if (x < fx0) fx0 = x; if (x > fx1) fx1 = x; if (y < fy0) fy0 = y; if (y > fy1) fy1 = y; }
            x0 = Math.Max(0, (int)MathF.Floor(fx0)); y0 = Math.Max(0, (int)MathF.Floor(fy0)); x1 = Math.Min(src.W, (int)MathF.Ceiling(fx1)); y1 = Math.Min(src.H, (int)MathF.Ceiling(fy1));
        }
        var view = _view;
        if (view.ClipOn) { x0 = Math.Max(x0, view.Cx); y0 = Math.Max(y0, view.Cy); x1 = Math.Min(x1, view.Cx + Math.Max(0, view.Cw)); y1 = Math.Min(y1, view.Cy + Math.Max(0, view.Ch)); }
        if (!(x1 > x0 && y1 > y0)) return false;
        if (!_mgInTest)
        {   // (the self-test has switched both off for its whole run)
            _mgStOff = _stOn; if (_stOn) Gl.Disable(Gl.STENCIL_TEST);
            if (_st.ColorMask != 15) Gl.ColorMask(1, 1, 1, 1);
        }
        if (_mgDst == null || _mgDst.W != src.W || _mgDst.H != src.H)
        {
            ModGrabRelease(quiet: _mgInTest); _mgDst = Target(src.W, src.H, linear: false); _mgSrc = Target(src.W, src.H, linear: false);
            if (!_mgInTest)
            {   // the device's video memory at the moment they are made (vitaGL adds a hidden depth-stencil surface to each at its first scene:
                // align32(w) x align32(h) x 4 B, DERIVED from the linked libvitaGL.a -- the frame end logs the pools once more with those in)
                long c = 4L * src.W * src.H, ds = 4L * ((src.W + 31) & ~31) * ((src.H + 31) & ~31);
                Log.Info($"[k142] modgrab: the grab path's two targets made: {src.W}x{src.H} RGBA8, 2 x {c} B (+ on the Vita 2 x {ds} B of hidden depth-stencil: {2 * (c + ds) / 1048576.0:F2} MiB in all, DERIVED){(ShepGl.On ? $"; vitaGL before: {ShepGl.Pools()}" : "")}");
                _mgPoolsAfter = ShepGl.On;
            }
        }
        if (_mgVbo == 0) { uint b; Gl.GenBuffers(1, &b); _mgVbo = b; }
        _mgSource = src; _mgX0 = x0; _mgY0 = y0; _mgX1 = x1; _mgY1 = y1; _mgFrame = _frame;
        // 1. the frame under the draw -> _mgDst (as GrabBackdrop: one quad through the copy program)
        Gl.BindFramebuffer(Gl.FRAMEBUFFER, _mgDst.Fbo); Gl.Viewport(0, 0, src.W, src.H);
        SetClip(false, 0, 0, 0, 0); _clipDirty = true; SetBlend(BLENDMODE_NONE);
        if (_curProg != _copy) { Gl.UseProgram(_copy.Id); _curProg = _copy; }
        U4(_copy, _copy.UXform, 2f / src.W, 2f / src.H, -1f, -1f); _copy.Tw = _copy.Th = -2;
        BindTex0(src);
        MgQuad(src);
        BindTex0(_white);   // never leave a render target bound on unit 0 while drawing into it
        // 2. _mgSrc: the box white, then the caller draws the mesh with no blend
        _target = null; BindTarget(_mgSrc);
        SetClip(true, x0, y0, x1 - x0, y1 - y0); Gl.ClearColor(1f, 1f, 1f, 1f); Gl.Clear(Gl.COLOR_BUFFER_BIT); _clipDirty = true;
        _cur.TargetSwitches++; _cur.PassPixels += 2L * (x1 - x0) * (y1 - y0);   // (the copy's switch; BindTarget counted _mgSrc's)
        return true;
    }
    /// <summary>The grab path's second half, after the mesh drew into _mgSrc: back on the draw's target, one quad over the box through
    /// 'k142-modgrab' (src.rgb x dst.rgb, dst's alpha), no blend; the stencil test and the colour mask as the UI pass set them.</summary>
    void ModGrabEnd()
    {
        var src = _mgSource; _mgSource = null;
        BindTarget(src);
        if (!_mgInTest)
        {
            if (_mgStOff) Gl.Enable(Gl.STENCIL_TEST);
            if (_st.ColorMask != 15) Gl.ColorMask((byte)((_st.ColorMask >> 3) & 1), (byte)((_st.ColorMask >> 2) & 1), (byte)((_st.ColorMask >> 1) & 1), (byte)(_st.ColorMask & 1));
            _mgStOff = false;
        }
        SetClip(false, 0, 0, 0, 0); _clipDirty = true; SetBlend(BLENDMODE_NONE);
        if (_curProg != _mgProg) { Gl.UseProgram(_mgProg.Id); _curProg = _mgProg; }
        U4(_mgProg, _mgProg.UXform, 2f / src.W, 2f / src.H, -1f, -1f); _mgProg.Tw = _mgProg.Th = -2;
        Gl.ActiveTexture(Gl.TEXTURE0 + 1); Gl.BindTexture(Gl.TEXTURE_2D, _mgDst.Id); Gl.ActiveTexture(Gl.TEXTURE0);
        BindTex0(_mgSrc);
        MgQuad(src);
        BindTex0(_white);
        Gl.ActiveTexture(Gl.TEXTURE0 + 1); Gl.BindTexture(Gl.TEXTURE_2D, _white.Id); Gl.ActiveTexture(Gl.TEXTURE0);
        _cur.DrawsOut += 2; _cur.PassPixels += (long)(_mgX1 - _mgX0) * (_mgY1 - _mgY0);
    }
    /// <summary>One quad over the box (_mgX0.._mgY1), uv = target pixel / size (texel centres at pixel centres), through the program in use.</summary>
    void MgQuad(Tex src)
    {
        float[] qx = { _mgX0, _mgX1, _mgX1, _mgX0 }, qy = { _mgY0, _mgY0, _mgY1, _mgY1 };
        for (int k = 0; k < 4; k++)
        {
            ref var q = ref _mgQuad[k];
            q.position.x = qx[k]; q.position.y = qy[k]; q.color.r = q.color.g = q.color.b = q.color.a = 1f;
            q.tex_coord.x = qx[k] / src.W; q.tex_coord.y = qy[k] / src.H;
        }
        Gl.BindBuffer(Gl.ARRAY_BUFFER, _mgVbo); fixed (Vertex* pq = _mgQuad) Gl.BufferData(Gl.ARRAY_BUFFER, 4 * Stride, pq, Gl.STREAM_DRAW);
        Gl.BindBuffer(Gl.ELEMENT_ARRAY_BUFFER, _quadIdx);
        Attribs(0); _attrBase = int.MinValue;
        Gl.DrawElements(Gl.TRIANGLES, 6, Gl.UNSIGNED_SHORT, null);
    }
    void ModGrabRelease(bool quiet = false)   // (quiet: the self-test's window-size pair)
    {
        bool real = _mgDst != null && !quiet;
        foreach (var t in new[] { _mgDst, _mgSrc })
            if (t != null) { uint id = t.Id; FreeTarget(id, t.Fbo); _tex.Remove(id); _kEpoch++; if (_curTex == t) _curTex = null; }   // (kit #13 fix: held a few frames)
        if (real) Log.Info($"[k142] modgrab: the grab path's two targets released ({MgIdleFrames} frames after their last use; deleted {TargetHold} frames later){(ShepGl.On ? $"; vitaGL now: {ShepGl.Pools()}" : "")}");
        _mgDst = _mgSrc = null; _mgPoolsAfter = false;
    }
    /// <summary>EndFrame (while the two targets exist, or MOD draws were seen): the pools once after the targets' first frame; the two targets go 60
    /// frames after their last use (a menu with a backdrop keeps them while it is open); one counts line when the MOD draws stop (the menu closed),
    /// and an undecided check's window target is freed then.</summary>
    void ModGrabIdle()
    {
        if (_mgPoolsAfter) { _mgPoolsAfter = false; Log.Info($"[k142] modgrab: vitaGL after the two targets' first frame: {ShepGl.Pools()}"); }
        if (_mgDst != null && _frame - _mgFrame > MgIdleFrames) ModGrabRelease();
        if (_mgOpen && _frame - _mgLastDraw > MgIdleFrames) { _mgOpen = false; MgFreeT(); Log.Info($"{MgCounts()}; the MOD draws stopped (the last one {_frame - _mgLastDraw} frames before this line)"); }   // (an undecided check's window target goes too)
    }

    // ---------------- the auto rule's self-test ----------------
    static readonly byte[][] MgPattern =
    {   // 8 stripes of 4 x 8 px, repeated across the window (vertical: a readback's row order does not matter), on-grid values, alpha varied
        new byte[] { 200, 30, 90, 255 }, new byte[] { 12, 180, 240, 128 }, new byte[] { 255, 255, 255, 64 }, new byte[] { 90, 90, 90, 255 },
        new byte[] { 240, 120, 10, 200 }, new byte[] { 33, 66, 99, 17 }, new byte[] { 128, 64, 192, 255 }, new byte[] { 5, 250, 130, 90 },
    };
    void MgFillPattern()
    {
        for (int x = 0; x < _mgTestW; x += 4)
        {
            var c = MgPattern[(x / 4) % 8];
            SetClip(true, x, 0, Math.Min(4, _mgTestW - x), MgTestH); Gl.ClearColor(c[0] / 255f, c[1] / 255f, c[2] / 255f, c[3] / 255f); Gl.Clear(Gl.COLOR_BUFFER_BIT); _clipDirty = true;
        }
        SetClip(false, 0, 0, 0, 0); _clipDirty = true;
    }
    void MgRead(byte[] b)
    {
        Flush();
        fixed (byte* pb = b) Gl.ReadPixels(0, 0, _mgTestW, MgTestH, Gl.RGBA, Gl.UNSIGNED_BYTE, pb);
    }
    /// <summary>The window's pixels where the multiply can be told apart: E = round(pattern x S / 255) differs by more than 1 level from both the
    /// pattern (a multiply that did not take) and S (the draw opaque, no blend), in some colour channel. Read from S and the pattern as written:
    /// the same count the full try makes once the pattern reads back as written (which the full try checks).</summary>
    int MgDecisive(byte[] S)
    {
        int n = _mgTestW * MgTestH, disc = 0;
        for (int i = 0; i < n; i++)
        {
            var c = MgPattern[((i % _mgTestW) / 4) % 8];
            bool dP = false, dS = false;
            for (int k = 0; k < 3; k++) { byte e = (byte)((2 * c[k] * S[i * 4 + k] + 255) / 510); if (Ad(e, c[k]) > 1) dP = true; if (Ad(e, S[i * 4 + k]) > 1) dS = true; }
            if (dP && dS) disc++;
        }
        return disc;
    }
    /// <summary>The auto rule's check, on this draw (its program, textures, uniforms and vertices): a target of the draw's box width (at most
    /// 1024) x 8 rows shows the draw's pixels of that width at the box's vertical centre (u_xform moved there). S = the draw over white with no
    /// blend (its own output), read first: fewer than 64 pixels that tell the multiply apart (E differs by more than 1 level from both the
    /// pattern and S) = this try stops there and the next MOD draw tries again (at most 60 tries, then 3) -- an undecided try costs one draw and
    /// one readback. Else P = a known pattern (8 stripes, which must read back byte for byte, else 3); R = P, then the draw with the blend unit's
    /// MOD; G = P, then the draw through the grab path; expected E = round(P x S / 255) per colour channel, P's alpha. R within 1 level of E
    /// everywhere = the blend unit multiplies (verdict 1; the line says exact = 0 levels, or how many pixels are 1 level off); else G within 1 =
    /// the grab path (2); else the blend unit (3, WRN). The stencil test and a partial colour mask are off for the check, back after it.</summary>
    void ModGrabSelfTest(Prog p, int program, float[] data, int stride, int first, int count, ReadOnlySpan<FColor> uniforms, IntPtr texH, Tex x1, Tex x2, int wrap)
    {
        if (_mgProg == null) { _mgVerdict = 3; Log.Warn("[k142] modgrab self-test: no composite program (refused): the blend unit draws MOD"); return; }
        if (p.UXform < 0) { _mgVerdict = 3; Log.Warn($"[k142] modgrab self-test: program '{p.Name}' has no u_xform (its positions are not target pixels): not tested, the blend unit draws MOD"); return; }
        var src = _target;
        int maxW = Math.Min(MgTestMaxW, src.W) & ~3;
        if (maxW < 4)
        {   // (a target under 4 px wide: this draw is not tested and not counted; the next MOD draw tries)
            if (!_mgNarrowSaid) { _mgNarrowSaid = true; Log.Info($"[k142] modgrab self-test: a MOD draw into a {src.W}x{src.H} target is too narrow to test (under 4 px): the blend unit draws it, the next MOD draw tries"); }
            return;
        }
        _mgTries++;
        long t0 = Stopwatch.GetTimestamp();
        var savedView = _view;
        float fx0 = float.MaxValue, fy0 = float.MaxValue, fx1 = float.MinValue, fy1 = float.MinValue;
        for (int i = 0; i < count; i++) { int o = (first + i) * stride; float x = data[o], y = data[o + 1]; if (x < fx0) fx0 = x; if (x > fx1) fx1 = x; if (y < fy0) fy0 = y; if (y > fy1) fy1 = y; }
        float bx0 = Math.Max(fx0, 0f), bx1 = Math.Min(fx1, src.W), cy = (Math.Max(fy0, 0f) + Math.Min(fy1, src.H)) * 0.5f;
        _mgTestW = Math.Clamp((int)MathF.Ceiling(bx1) - (int)MathF.Floor(bx0), Math.Min(32, maxW), maxW) & ~3;   // (min <= max: maxW >= 4, both multiples of 4)
        float wx = MathF.Floor(Math.Clamp(bx0, 0f, Math.Max(0, src.W - _mgTestW))), wy = MathF.Floor(Math.Clamp(cy - MgTestH / 2, 0f, Math.Max(0, src.H - MgTestH)));
        int n = _mgTestW * MgTestH;
        if (_mgS == null || _mgS.Length != n * 4) { _mgS = new byte[n * 4]; _mgP = new byte[n * 4]; _mgR = new byte[n * 4]; _mgG = new byte[n * 4]; _mgE = new byte[n * 4]; }
        if (_mgT == null || _mgT.W != _mgTestW) { MgFreeT(); _mgT = Target(_mgTestW, MgTestH, linear: false); }   // (kept from try to try while the width holds)
        var T = _mgT;
        _mgNoClip ??= new Tex();
        bool stOn = _stOn; byte cm = _st.ColorMask;
        int disc;
        _mgInTest = true; _mgWx = wx; _mgWy = wy;
        try
        {
            if (stOn) Gl.Disable(Gl.STENCIL_TEST);
            if (cm != 15) Gl.ColorMask(1, 1, 1, 1);
            BindTarget(T); _view = _mgNoClip;
            SetClip(false, 0, 0, 0, 0);   // (a scissor left on by the frame's last clipped draw would clip the clear)
            Gl.ClearColor(1f, 1f, 1f, 1f); Gl.Clear(Gl.COLOR_BUFFER_BIT);
            DrawGpuMeshCore(program, data, stride, first, count, uniforms, texH, x1, x2, wrap, BLENDMODE_NONE); MgRead(_mgS);
            disc = MgDecisive(_mgS);
            if (disc >= MgMinDisc)
            {
                MgFillPattern(); MgRead(_mgP);
                DrawGpuMeshCore(program, data, stride, first, count, uniforms, texH, x1, x2, wrap, BLENDMODE_MOD); MgRead(_mgR);
                MgFillPattern();
                _mgTestGrab = true; DrawGpuMeshCore(program, data, stride, first, count, uniforms, texH, x1, x2, wrap, BLENDMODE_MOD); _mgTestGrab = false;
                BindTarget(T); MgRead(_mgG);
            }
        }
        finally
        {
            _mgInTest = false; _mgTestGrab = false; _view = savedView;
            _target = null; BindTarget(src);
            if (stOn) Gl.Enable(Gl.STENCIL_TEST);
            if (cm != 15) Gl.ColorMask((byte)((cm >> 3) & 1), (byte)((cm >> 2) & 1), (byte)((cm >> 1) & 1), (byte)(cm & 1));
            if (_mgDst != null && _mgDst.W == _mgTestW && _mgDst.H == MgTestH) ModGrabRelease(quiet: true);   // (the grab half's window-sized pair)
            p.Tw = p.Th = -3;   // u_xform is set again for the real target
        }
        double ms = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency; _mgTestMs += ms;
        string head = $"[k142] modgrab self-test try {_mgTries}";
        string where = $"program '{p.Name}', the draw's pixels {wx},{wy} {_mgTestW}x{MgTestH}{(stOn || cm != 15 ? $", stencil test {(stOn ? "on" : "off")} / colour mask {cm} switched off for the check" : "")}";
        string cost = $"this try {ms:F1} ms, all {_mgTries} tries {_mgTestMs:F1} ms";
        if (disc < MgMinDisc)   // (of n: the window's pixels) -- this try read S only
        {
            _mgUndecided++;
            if (_mgTries >= MgMaxTries) { _mgVerdict = 3; MgFreeT(); Log.Warn($"{head}: VERDICT undecided: the blend unit draws MOD for this run -- only {disc} of {n} px tell the multiply apart after {_mgTries} tries ({where}; {cost})"); }
            else if (_mgTries == 1) Log.Info($"{head}: not decided yet -- only {disc} of {n} px tell the multiply apart (the draw is white or black there): the next MOD draw tries again, up to {MgMaxTries} ({where}; {cost}: one draw + one readback)");
            return;
        }
        MgFreeT();
        if (K142Gpu.FakeWrong) Array.Copy(_mgP, _mgR, _mgR.Length);   // Mac only: the negative control (as if the multiply had not taken)
        byte[] S = _mgS, P = _mgP, R = _mgR, G = _mgG, E = _mgE;
        _mgS = _mgP = _mgR = _mgG = _mgE = null;   // (dropped: the verdict is final)
        // the readback: the pattern as written?
        int patBad = 0;
        for (int i = 0; i < n; i++) { var c = MgPattern[((i % _mgTestW) / 4) % 8]; for (int k = 0; k < 4; k++) if (P[i * 4 + k] != c[k]) { patBad++; break; } }
        if (patBad > 0)
        {
            _mgVerdict = 3;
            Log.Warn($"{head}: VERDICT readback not usable: the blend unit draws MOD for this run -- the pattern read back wrong at {patBad} of {n} px (first {P[0]},{P[1]},{P[2]},{P[3]} for {MgPattern[0][0]},{MgPattern[0][1]},{MgPattern[0][2]},{MgPattern[0][3]}) ({where}; {cost})");
            return;
        }
        int rMax = 0, rOne = 0, rOver = 0, gMax = 0, gOne = 0, gOver = 0;
        for (int i = 0; i < n; i++)
        {
            for (int k = 0; k < 3; k++) E[i * 4 + k] = (byte)((2 * P[i * 4 + k] * S[i * 4 + k] + 255) / 510);
            E[i * 4 + 3] = P[i * 4 + 3];
            int rm = 0, gm = 0;
            for (int k = 0; k < 4; k++) { int dr = Ad(R[i * 4 + k], E[i * 4 + k]), dg = Ad(G[i * 4 + k], E[i * 4 + k]); if (dr > rm) rm = dr; if (dg > gm) gm = dg; }
            if (rm > rMax) rMax = rm; if (gm > gMax) gMax = gm;
            if (rm == 1) rOne++; else if (rm > 1) rOver++;
            if (gm == 1) gOne++; else if (gm > 1) gOver++;
        }
        _mgVerdict = rMax <= 1 ? (byte)1 : gMax <= 1 ? (byte)2 : (byte)3;
        string like = rMax <= 1 ? "" : $", looks like {MgModel(R, P, S)}";
        string msg = $"{head}: VERDICT {VerdictName()} for this run | the blend unit's MOD: {MgExact(rMax, rOne, rOver)}{like}; the grab path: {MgExact(gMax, gOne, gOver)}"
            + $" | {disc} of {n} px tell it apart ({_mgUndecided} earlier tries undecided; {where}; {cost})"
            + $"{(K142Gpu.FakeWrong ? " (SHEPHERD_K142_MODGRAB_FAKE=wrong: the blend unit's pixels replaced by the pattern -- a test)" : "")}"
            + $" | sample px 0: S {S[0]},{S[1]},{S[2]},{S[3]} P {P[0]},{P[1]},{P[2]},{P[3]} -> MOD {R[0]},{R[1]},{R[2]},{R[3]} grab {G[0]},{G[1]},{G[2]},{G[3]} expected {E[0]},{E[1]},{E[2]},{E[3]}";
        if (_mgVerdict == 3) Log.Warn(msg); else Log.Info(msg);
    }
    void MgFreeT() { if (_mgT == null) return; uint id = _mgT.Id; FreeTarget(id, _mgT.Fbo); _tex.Remove(id); _kEpoch++; if (_curTex == _mgT) _curTex = null; _mgT = null; }
    /// <summary>A path's result against the expected multiply: "exact" only at 0 levels everywhere; "within 1 level (N px 1 off)"; else "WRONG".</summary>
    static string MgExact(int max, int one, int over) => max == 0 ? "exact (0 levels at every pixel)" : max == 1 ? $"within 1 level ({one} px 1 level off, 0 over)" : $"WRONG (max diff {max}: {over} px over 1 level, {one} px 1 off)";
    /// <summary>|a - b| of two bytes, inline (no System.Math call in the per-pixel loops: a trimmed CoreLib may run it interpreted on the device).</summary>
    static int Ad(byte a, byte b) => a > b ? a - b : b - a;
    /// <summary>What a wrong multiply looks like: the nearest of a few models (mean absolute difference over every channel).</summary>
    static string MgModel(byte[] R, byte[] P, byte[] S)
    {
        var names = new[] { "the frame unchanged (the multiply did not take)", "the draw's colour, opaque (no blend)", "the alpha blend", "src x src", "dst x dst" };
        double best = double.MaxValue; int bi = 0;
        for (int m = 0; m < names.Length; m++)
        {
            double sum = 0;
            for (int i = 0; i < R.Length; i += 4)
                for (int k = 0; k < 4; k++)
                {
                    double pv = P[i + k], sv = S[i + k], sa = S[i + 3] / 255.0, v = m switch
                    {
                        0 => pv, 1 => sv, 2 => k == 3 ? sv + pv * (1 - sa) : sv * sa + pv * (1 - sa),   // (the engine's BLEND: alpha One OneMinusSrcAlpha)
                        3 => k == 3 ? pv : sv * sv / 255.0, _ => k == 3 ? pv : pv * pv / 255.0,
                    };
                    sum += Math.Abs(R[i + k] - v);
                }
            if (sum < best) { best = sum; bi = m; }
        }
        return $"{names[bi]} (mean diff {best / R.Length:F1})";
    }
}
