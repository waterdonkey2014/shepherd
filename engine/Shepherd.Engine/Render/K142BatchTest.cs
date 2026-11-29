using static Shepherd.Engine.Render.Sdl;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.2 menu: <c>k142batchtest</c> (Mac / tools builds only) -- canvas batching's gate without the game. Seeded random scenes are
/// drawn headless through the GL backend with the row on and off; the read-back pixels must be equal byte for byte in every scene, and the row
/// must have saved batches. Three families:
/// <list type="bullet">
/// <item>quads: overlapping and separate axis-aligned quads (three textures with see-through texels, the alpha / premultiplied / additive /
/// multiply blends, scissor rects on and off, random vertex alpha) -- the first round's 200 scenes, unchanged;</item>
/// <item>mixed: the same plus arbitrary triangles and rotated quads (fractional, sliver and off-target corners, negative coordinates), repeating
/// uvs (the wrap state), distance-field draws (the SDF program), added-colour draws (the ADD program and its parallel colour stream), uGUI-style
/// stencil masks (a mask written, draws tested against it, the mask cleared: each state change flushes) and render targets (draws into a
/// smaller target, the target then drawn to the screen);</item>
/// <item>chunk: one scene of ~17,000 small quads, so the queue crosses the 65,536-vertex chunk (a batch never joins across chunks).</item>
/// </list>
/// The negative control (the overlap test skipped: a draw joins an earlier batch across batches its pixels meet) must give other pixels in at
/// least one scene of the quads and of the mixed family, and a fixed scene built to need the order (red under green over red) must differ under
/// it. Exit 0 = PASS.</summary>
[ProfileOnly]
public static class K142BatchTest
{
#if !SHEPHERD_EBOOT
    public static bool Handles(string mode) => mode == "k142batchtest";
    const int W = 320, H = 200;

    public static int Run()
    {
        bool pass = true;
        foreach (var fam in new[] { "quads", "mixed" })
        {
            int fails = 0, scenes = 200; long bOnSum = 0, bOffSum = 0, drawsSum = 0; int negDiff = 0;
            for (int s = 0; s < scenes; s++)
            {
                var off = Scene(fam, s, false, null, out int bOff, out int nOff);
                var on = Scene(fam, s, true, null, out int bOn, out _);
                var neg = Scene(fam, s, true, "batch", out _, out _);
                if (!Same(off, on)) { fails++; if (fails <= 5) Log.Warn($"[k142batchtest] {fam} scene {s}: the pixels differ with the row on"); }
                if (!Same(off, neg)) negDiff++;
                bOnSum += bOn; bOffSum += bOff; drawsSum += nOff;
            }
            bool ok = fails == 0 && bOnSum < bOffSum && negDiff > 0;
            Log.Info($"[k142batchtest] {fam}: {scenes} random scenes, {scenes - fails} equal with the row on ({drawsSum} draws: {bOffSum} GL draws with the row off, {bOnSum} on); negative control differs in {negDiff} scenes -- {(ok ? "ok" : "FAIL")}");
            pass &= ok;
        }
        {   // the chunk scene: more vertices than one 16-bit index chunk
            var off = Big(false, out int bOff, out int chOff); var on = Big(true, out int bOn, out int chOn);
            bool ok = Same(off, on) && bOn < bOff && chOn == chOff && chOn >= 1;
            Log.Info($"[k142batchtest] chunk: {(Same(off, on) ? "equal" : "DIFFERS")} with the row on ({bOff} -> {bOn} GL draws; chunk starts {chOff} / {chOn}) -- {(ok ? "ok" : "FAIL")}");
            pass &= ok;
        }
        // the fixed order scene: q1 red, q2 green over it, q3 red over q2 (not q1): q3 must not join q1's batch
        var fo = Fixed(false, null, out int fbOff); var fn = Fixed(true, null, out int fbOn); var fg = Fixed(true, "batch", out _);
        bool fixedOk = Same(fo, fn), fixedNeg = !Same(fo, fg);
        Log.Info($"[k142batchtest] fixed scene: on {(fixedOk ? "equal" : "DIFFERS")} ({fbOff} -> {fbOn} batches), negative control {(fixedNeg ? "differs (as it must)" : "EQUAL (the control failed)")}");
        pass &= fixedOk && fixedNeg && fbOn < fbOff;
        Log.Info("[k142batchtest] " + (pass ? "PASS" : "FAIL"));
        return pass ? 0 : 1;
    }
    static bool Same(byte[] a, byte[] b) => a != null && b != null && a.AsSpan().SequenceEqual(b);
    static IntPtr[] Textures(GlBackend g)
    {
        var t = new IntPtr[3];
        for (int k = 0; k < 3; k++)
        {
            var px = new byte[16 * 16 * 4];
            for (int i = 0; i < 256; i++) { int x = i % 16, y = i / 16; bool hole = k == 2 && ((x / 4) + (y / 4)) % 2 == 0; px[i * 4] = (byte)(k == 0 ? 230 : 40 + x * 8); px[i * 4 + 1] = (byte)(k == 1 ? 210 : 30 + y * 9); px[i * 4 + 2] = (byte)(90 + k * 50); px[i * 4 + 3] = (byte)(hole ? 0 : k == 1 ? 140 : 255); }
            t[k] = g.CreateTexture(16, 16, px, false);
        }
        return t;
    }
    static void Quad(GlBackend g, IntPtr tex, uint blend, float x0, float y0, float x1, float y1, float a)
    {
        var v = new Vertex[4]; float[,] q = { { x0, y0, 0, 0 }, { x1, y0, 1, 0 }, { x1, y1, 1, 1 }, { x0, y1, 0, 1 } };
        for (int i = 0; i < 4; i++) { v[i].position.x = q[i, 0]; v[i].position.y = q[i, 1]; v[i].color.r = v[i].color.g = v[i].color.b = 1f; v[i].color.a = a; v[i].tex_coord.x = q[i, 2]; v[i].tex_coord.y = q[i, 3]; }
        g.Draw(tex, blend, false, v, new[] { 0, 1, 2, 0, 2, 3 });
    }
    static readonly uint[] Blends = { BLENDMODE_BLEND, BLENDMODE_BLEND, BLENDMODE_BLEND, BLENDMODE_BLEND_PREMULTIPLIED, BLENDMODE_ADD, BLENDMODE_MOD };
    static byte[] Scene(string fam, int seed, bool on, string neg, out int batches, out int draws)
    {
        using var g = new GlBackend(W, H, headless: true) { K142On = on, K142Neg = neg ?? "", K142NegOverlap = neg is "batch" or "batchfront" };
        var t = Textures(g); var rnd = new Random((fam == "quads" ? 1000 : 5000) + seed);
        g.Begin(0.1f, 0.2f, 0.3f, 1);
        draws = 0; batches = 0;
        if (fam == "quads")
        {
            int n = 20 + rnd.Next(40); draws = n;
            for (int i = 0; i < n; i++)
            {
                if (rnd.Next(10) == 0) g.Clip(rnd.Next(W / 2), rnd.Next(H / 2), 40 + rnd.Next(W / 2), 30 + rnd.Next(H / 2)); else if (rnd.Next(6) == 0) g.NoClip();
                float x = (float)(rnd.NextDouble() * (W - 20)), y = (float)(rnd.NextDouble() * (H - 20)), w = 6 + (float)(rnd.NextDouble() * 70), h = 6 + (float)(rnd.NextDouble() * 50);
                Quad(g, t[rnd.Next(3)], Blends[rnd.Next(Blends.Length)], x, y, x + w, y + h, rnd.Next(4) == 0 ? (float)rnd.NextDouble() : 1f);
            }
            var px0 = g.ReadPixels(out _, out _); batches = (int)g.CurDrawsOut; return px0;
        }
        // mixed: a render target first (its own random draws, later drawn to the screen), then the screen's draws with masks in between
        IntPtr rt = IntPtr.Zero;
        if (rnd.Next(3) > 0)
        {
            rt = g.CreateTarget(96 + rnd.Next(64), 64 + rnd.Next(48));
            g.SetTarget(rt); g.ClearTarget(0.3f, 0.1f, 0.2f, 1f);
            int nr = 8 + rnd.Next(16);
            for (int i = 0; i < nr; i++) { Any(g, t, rnd, 160, 112); draws++; }
            g.SetTarget(IntPtr.Zero);
        }
        int n2 = 20 + rnd.Next(40), mask = -1;
        for (int i = 0; i < n2; i++)
        {
            int r = rnd.Next(40);
            if (r == 0 && mask < 0) { g.Stencil(new K12StencilState(8, 2, 1, 255, 255, (byte)(rnd.Next(2) == 0 ? 0 : 15), false)); Any(g, t, rnd, W, H); draws++; g.Stencil(new K12StencilState(3, 0, 1, 255, 0, 15, false)); mask = 6 + rnd.Next(10); continue; }
            if (mask == 0) { g.Stencil(K12StencilState.None); mask = -1; }
            if (mask > 0) mask--;
            if (r == 1 && rt != IntPtr.Zero) { float x = (float)(rnd.NextDouble() * 200), y = (float)(rnd.NextDouble() * 120); Quad(g, rt, Blends[rnd.Next(3)], x, y, x + 60 + rnd.Next(60), y + 40 + rnd.Next(40), 1f); draws++; continue; }
            if (rnd.Next(10) == 0) g.Clip(rnd.Next(W / 2), rnd.Next(H / 2), 40 + rnd.Next(W / 2), 30 + rnd.Next(H / 2)); else if (rnd.Next(6) == 0) g.NoClip();
            Any(g, t, rnd, W, H); draws++;
        }
        if (mask >= 0) g.Stencil(K12StencilState.None);
        var px = g.ReadPixels(out _, out _); batches = (int)g.CurDrawsOut; return px;
    }
    /// <summary>One random draw of the mixed family: a quad, a rotated quad or a triangle fan; plain, wrap (uvs past 1), SDF or ADD.</summary>
    static void Any(GlBackend g, IntPtr[] t, Random rnd, int tw, int th)
    {
        int shape = rnd.Next(4), kind = rnd.Next(6);
        float cx = (float)(rnd.NextDouble() * (tw + 40) - 20), cy = (float)(rnd.NextDouble() * (th + 40) - 20), r = 3 + (float)(rnd.NextDouble() * 50), uvs = kind == 1 ? 1 + rnd.Next(3) + 0.5f : 1f;
        int nv = shape == 3 ? 3 : 4; var v = new Vertex[nv];
        double rot = shape == 1 ? rnd.NextDouble() * Math.PI : 0;
        for (int i = 0; i < nv; i++)
        {
            float x, y, u, w;
            if (shape == 3) { x = cx + (float)(rnd.NextDouble() * 2 - 1) * r; y = cy + (float)(rnd.NextDouble() * 2 - 1) * r * (rnd.Next(5) == 0 ? 0.02f : 1f); u = i == 1 ? uvs : 0; w = i == 2 ? uvs : 0; }   // (a fifth of the triangles are slivers)
            else
            {
                float qx = i == 1 || i == 2 ? 1 : -1, qy = i >= 2 ? 1 : -1, hx = r, hy = r * (0.3f + (float)rnd.NextDouble());
                double ax = qx * hx, ay = qy * hy;
                x = cx + (float)(ax * Math.Cos(rot) - ay * Math.Sin(rot)); y = cy + (float)(ax * Math.Sin(rot) + ay * Math.Cos(rot));
                u = qx > 0 ? uvs : 0; w = qy > 0 ? uvs : 0;
            }
            v[i].position.x = x; v[i].position.y = y; v[i].tex_coord.x = u; v[i].tex_coord.y = w;
            v[i].color.r = 0.5f + (float)rnd.NextDouble() * 0.5f; v[i].color.g = 1f; v[i].color.b = 1f; v[i].color.a = rnd.Next(4) == 0 ? (float)rnd.NextDouble() : 1f;
        }
        int[] idx = nv == 3 ? new[] { 0, 1, 2 } : new[] { 0, 1, 2, 0, 2, 3 };
        var tex = t[rnd.Next(3)]; var bl = Blends[rnd.Next(Blends.Length)];
        if (kind == 2) g.Draw(tex, bl, true, v, idx);   // the SDF program (the texture's alpha read as a distance)
        else if (kind == 3)
        {   // the ADD program: a colour added per vertex (its parallel stream)
            var add = new FColor[nv];
            for (int i = 0; i < nv; i++) { add[i].r = (float)rnd.NextDouble() * 0.4f; add[i].g = (float)rnd.NextDouble() * 0.3f; add[i].b = 0.1f; add[i].a = 0f; }
            g.DrawAdd(tex, bl, v, idx, add);
        }
        else g.Draw(tex, bl, false, v, idx);
    }
    static byte[] Big(bool on, out int batches, out int chunks)
    {
        using var g = new GlBackend(W, H, headless: true) { K142On = on };
        var t = Textures(g); var rnd = new Random(77);
        g.Begin(0, 0, 0, 1);
        for (int i = 0; i < 17000; i++) { float x = (float)(rnd.NextDouble() * (W - 4)), y = (float)(rnd.NextDouble() * (H - 4)); Quad(g, t[i % 3], Blends[(i / 3) % 3], x, y, x + 1 + (float)rnd.NextDouble() * 3, y + 1 + (float)rnd.NextDouble() * 3, 1f); }
        var px = g.ReadPixels(out _, out _); batches = (int)g.CurDrawsOut; chunks = g.CurChunks; return px;
    }
    static byte[] Fixed(bool on, string neg, out int batches)
    {
        using var g = new GlBackend(W, H, headless: true) { K142On = on, K142Neg = neg ?? "", K142NegOverlap = neg is "batch" or "batchfront" };
        var t = Textures(g);
        g.Begin(0, 0, 0, 1);
        Quad(g, t[0], BLENDMODE_BLEND, 10, 10, 60, 60, 1f);      // q1 red
        Quad(g, t[1], BLENDMODE_BLEND, 40, 40, 90, 90, 1f);      // q2 green (see-through) over q1
        Quad(g, t[0], BLENDMODE_BLEND, 70, 70, 120, 120, 1f);    // q3 red over q2, not q1: may not join q1
        Quad(g, t[1], BLENDMODE_BLEND, 200, 10, 250, 60, 1f);    // q4 alone: joins q2's batch
        Quad(g, t[0], BLENDMODE_BLEND, 260, 10, 300, 60, 1f);    // q5 alone: joins q3's batch (the last)
        var px = g.ReadPixels(out _, out _); batches = g.K142LastFlushBatches; return px;
    }
#else
    public static bool Handles(string mode) => false;
    public static int Run() => 1;
#endif
}
