/* Kit 14.2 track gpu: THE BLEND PROBE (built with -DGLTEST_BLENDPROBE: "Shepherd Blend Probe", SHPP00007, ux0:data/shepherd-probes/gpu-blend.txt).
 * Included by gltest.c (it uses the gltest's GL mirror of GlBackend: the shepgl table, the batcher, the targets, the readback, ref.c).
 *
 * The question (vita/notes/kit14-2-gpu.md): does vitaGL draw every blend mode GlBackend.SetBlend uses as GL defines it? Kit 14.1's Settings panel
 * multiplies the frame under it (BLENDMODE_MOD = glBlendFuncSeparate(ZERO, SRC_COLOR, ZERO, ONE)) and the owner saw a flat colour; no device
 * log had ever read MOD or MUL back. For every mode: a known destination pattern (64x64, every channel and alpha varied), a known source
 * (a 64x64 texture x a tint) drawn over it, read back with glReadPixels and compared per pixel with the blend's arithmetic -- through both
 * of GlBackend's draw paths (the sprite batcher; a static-mesh program with vec4 attributes and two samplers, as DrawGpuMeshTex draws the
 * menus' backdrop) and two sources (on-grid: the texel itself, every value k/255; off-grid: x a tint, so the source falls between 8-bit
 * levels). Two references: "q" = the source rounded to 8 bits before the blend (the Vita's blend unit, DEVICE: kit #11 P4's fixed-function
 * model) and "f" = float. A result more than 1 level off at any pixel is WRONG and is named by the mode whose arithmetic it matches best.
 * Then SHEPHERD_K142_MODGRAB's grab path (the fallback: the frame copied, the draw over white with no blend, the 'k142-modgrab' program
 * multiplies) against the same reference and against the blend unit's own MOD result. A negative control (a reference made wrong on purpose)
 * must be caught. Synthetic data only. CASE lines are written as each case runs (a crash keeps them); the RESULT lines (what read-logs.sh
 * shows) follow at the end, the answer first. Last line: PASS (the probe ran; the answer is the RESULT answer line) or FAIL <reason>. */

#define BP_N 64
static progset *g_progs_bp;
static int g_bp_green;   /* every mode within 1 level, the fallback too: the final screen's colour */
static const struct { int mode; const char *factors; } k_bp_modes[] = {
	{ BL_NONE, "blend off" },
	{ BL_BLEND, "SRC_ALPHA,ONE_MINUS_SRC_ALPHA,ONE,ONE_MINUS_SRC_ALPHA" },
	{ BL_ADD, "SRC_ALPHA,ONE,ZERO,ONE" },
	{ BL_MOD, "ZERO,SRC_COLOR,ZERO,ONE" },
	{ BL_MUL, "DST_COLOR,ONE_MINUS_SRC_ALPHA,ZERO,ONE" },
	{ BL_PREMUL, "ONE,ONE_MINUS_SRC_ALPHA,ONE,ONE_MINUS_SRC_ALPHA" },
	{ BL_ADD_PREMUL, "ONE,ONE,ZERO,ONE" },   /* = ShaderPolicy.AddOne and the BlendModes added grab: the same call */
	{ BL_MUL2X, "DST_COLOR,SRC_COLOR,ZERO,ONE" },
	{ BL_SCREEN, "ONE_MINUS_DST_COLOR,ONE,ZERO,ONE" },
};
#define BP_NMODES ((int)(sizeof k_bp_modes / sizeof k_bp_modes[0]))
enum { BP_SPRITE, BP_MESH, BP_NPATHS };
static const char *const k_bp_path[BP_NPATHS] = { "sprite", "mesh" };
enum { BP_GRID, BP_OFFGRID, BP_NSRC };
static const char *const k_bp_src[BP_NSRC] = { "grid", "offgrid" };

typedef struct { int mode, path, src, maxq, overq, maxf, overf; char nearest[64]; } bpcase;
static bpcase g_bp[BP_NMODES * BP_NPATHS * BP_NSRC];
static int g_nbp;
static prog g_bpmesh, g_bpmg;
static GLuint g_bp_vbo, g_bp_ibo;
static GLint g_bp_up0 = -1;
static tex *g_bpT, *g_bpGd, *g_bpGs, *g_bpD, *g_bpS, *g_bpSp;
static rtex g_rD, g_rS, g_rSp;

static void bp_tint(int src, int pm, float c[4][4])
{
	float a = src == BP_GRID ? 1.0f : 0.8f;
	float r = src == BP_GRID ? 1.0f : 0.9f, g = src == BP_GRID ? 1.0f : 0.8f, b = src == BP_GRID ? 1.0f : 0.6f;
	if (pm) { r *= a; g *= a; b *= a; }
	solid4(c, r, g, b, a);
}
/* the static-mesh path, as GlBackend.DrawGpuMeshCore draws: a static buffer of 12-float vertices (a_pos, a_color, a_uv as vec4), a
 * sequential 16-bit index buffer, the program's samplers on units 0-2 (unit 1 and 2 white), u_p0 = 1, the blend, no clip */
static void bp_mesh(tex *t, int blend, const float c[4][4])
{
	flush();
	float xs[6] = { 0, BP_N, BP_N, 0, BP_N, 0 }, ys[6] = { 0, 0, BP_N, 0, BP_N, BP_N }, us[6] = { 0, 1, 1, 0, 1, 0 }, vs[6] = { 0, 0, 1, 0, 1, 1 };
	static const int ci[6] = { 0, 1, 2, 0, 2, 3 };   /* quad()'s colour corners TL, TR, BR, BL */
	float v[6][12];
	for (int k = 0; k < 6; k++) {
		const float *cc = c[ci[k]];
		float row[12] = { xs[k], ys[k], 0, 0, cc[0], cc[1], cc[2], cc[3], us[k], vs[k], 0, 0 };
		memcpy(v[k], row, sizeof row);
	}
	if (!g_bp_vbo) {
		G.GenBuffers(1, &g_bp_vbo); G.GenBuffers(1, &g_bp_ibo);
		uint16_t seq[6] = { 0, 1, 2, 3, 4, 5 };
		G.BindBuffer(GL_ELEMENT_ARRAY_BUFFER, g_bp_ibo); G.BufferData(GL_ELEMENT_ARRAY_BUFFER, sizeof seq, seq, GL_STATIC_DRAW);
	}
	G.BindBuffer(GL_ARRAY_BUFFER, g_bp_vbo); G.BufferData(GL_ARRAY_BUFFER, sizeof v, v, GL_STATIC_DRAW);
	use_prog(&g_bpmesh);
	if (g_bp_up0 >= 0) G.Uniform4f(g_bp_up0, 1, 1, 1, 1);
	G.ActiveTexture(GL_TEXTURE0 + 2); G.BindTexture(GL_TEXTURE_2D, white->id);
	G.ActiveTexture(GL_TEXTURE0 + 1); G.BindTexture(GL_TEXTURE_2D, white->id);
	G.ActiveTexture(GL_TEXTURE0); cur_tex = NULL; bind_tex0(t);
	set_blend(blend);
	set_clip(0, 0, 0, 0, 0);
	G.BindBuffer(GL_ARRAY_BUFFER, g_bp_vbo);
	for (GLuint a = 0; a < 3; a++) { G.EnableVertexAttribArray(a); G.VertexAttribPointer(a, 4, GL_FLOAT, 0, 48, (void *)(intptr_t)(a * 16)); }
	G.BindBuffer(GL_ELEMENT_ARRAY_BUFFER, g_bp_ibo);
	G.DrawElements(GL_TRIANGLES, 6, GL_UNSIGNED_SHORT, NULL);
	attr_base = INT_MIN;   /* the batcher re-points every attribute at its next flush */
	stt.draws++;
}
/* one source draw over the bound target through one path */
static void bp_draw_src(int path, tex *t, int blend, const float c[4][4])
{
	if (path == BP_MESH) bp_mesh(t, blend, c);
	else { quad(t, blend, &g_progs_bp->sprite, 0, 0, BP_N, BP_N, 0, 0, 1, 1, c, NOCLIP); flush(); }
}
/* the destination pattern into the case target, exactly (nearest, 1:1, white tint, no blend) */
static void bp_dst(void)
{
	float w[4][4];
	solid4(w, 1, 1, 1, 1);
	begin(g_bpT, 0, 0, 0, 0);
	quad(g_bpD, BL_NONE, &g_progs_bp->sprite, 0, 0, BP_N, BP_N, 0, 0, 1, 1, w, NOCLIP);
	flush();
}
/* the CPU model: D blended with the source quad (q = source rounded to 8 bits first, else float) */
static void bp_model(img *m, int mode, int pm, const float c[4][4], int quant)
{
	memcpy(m->p, g_rD.p, (size_t)BP_N * BP_N * 4);
	rquad q;
	memset(&q, 0, sizeof q);
	q.x1 = BP_N; q.y1 = BP_N; q.u1 = 1; q.v1 = 1;
	for (int k = 0; k < 4; k++) { q.tl[k] = c[0][k]; q.tr[k] = c[1][k]; q.bl[k] = c[3][k]; }
	q.tex = pm ? &g_rSp : &g_rS; q.shader = SH_SPRITE; q.blend = mode;
	ref_quantize_src = quant;
	ref_quad(m, &q);
	ref_quantize_src = 0;
}
static int bp_maxdiff(const img *a, const img *b, int *over1)
{
	cmpres r;
	ref_compare(a, b, 0, 0, BP_N, BP_N, 1, &r);
	if (over1) *over1 = (int)r.over;
	return r.maxd;
}
/* which arithmetic a result matches best: every mode's q model, and "the destination unchanged" */
static void bp_nearest(const img *gpu, int pm, const float c[4][4], char *out, int n)
{
	img m = img_new(BP_N, BP_N);
	double best = 1e30; char name[48] = "?";
	for (int i = -1; i < BP_NMODES; i++) {
		if (i < 0) memcpy(m.p, g_rD.p, (size_t)BP_N * BP_N * 4);
		else bp_model(&m, k_bp_modes[i].mode, pm, c, 1);
		cmpres r;
		ref_compare(gpu, &m, 0, 0, BP_N, BP_N, 0, &r);
		if (r.mean < best) { best = r.mean; snprintf(name, sizeof name, "%s", i < 0 ? "DST_UNCHANGED" : ref_blend_names[k_bp_modes[i].mode]); }
	}
	snprintf(out, n, "%s(mean %.2f)", name, best);
	img_free(&m);
}
/* SHEPHERD_K142_MODGRAB's grab path (GlBackend.K142.cs ModGrabBegin / ModGrabEnd) on the case target, which holds D: the frame copied to Gd
 * (copy program), Gs cleared white + the source drawn with no blend, then one quad through 'k142-modgrab' on the case target (unit 1 = Gd) */
static void bp_grabpath(int path, tex *src, const float c[4][4])
{
	float w[4][4];
	solid4(w, 1, 1, 1, 1);
	flush();
	bind_target(g_bpGd);
	quad(g_bpT, BL_NONE, &g_progs_bp->copy, 0, 0, BP_N, BP_N, 0, 0, 1, 1, w, NOCLIP);
	flush();
	bind_tex0(white);
	begin(g_bpGs, 1, 1, 1, 1);
	bp_draw_src(path, src, BL_NONE, c);
	bind_target(g_bpT);
	G.ActiveTexture(GL_TEXTURE0 + 1); G.BindTexture(GL_TEXTURE_2D, g_bpGd->id); G.ActiveTexture(GL_TEXTURE0);
	quad(g_bpGs, BL_NONE, &g_bpmg, 0, 0, BP_N, BP_N, 0, 0, 1, 1, w, NOCLIP);
	flush();
	bind_tex0(white);
	G.ActiveTexture(GL_TEXTURE0 + 1); G.BindTexture(GL_TEXTURE_2D, white->id); G.ActiveTexture(GL_TEXTURE0);
}

static int run_blend_probe(progset *ps)
{
	g_progs_bp = ps;
	g_tag = "probe";
	LOG("BEGIN blend probe (every GlBackend.SetBlend mode over a known pattern, read back; the MOD grab path)");
	int ok_build = build_program(&g_bpmesh, "probe-mesh (DrawGpuMeshTex stand-in)", CAND_probemesh_vert, CAND_probemesh_frag, 0, NULL);
	if (ok_build) g_bp_up0 = G.GetUniformLocation(g_bpmesh.id, "u_p0");
	int ok_mg = build_program(&g_bpmg, "k142-modgrab (SHEPHERD_K142_MODGRAB's composite)", k_probe_programs[1].vs, k_probe_programs[1].fs, 0, NULL);
	cur_prog = NULL;   /* build_program ends on glUseProgram(0): the batcher's cached program is stale */
	g_bpT = target_new(BP_N, BP_N, 0, "probe-case");
	g_bpGd = target_new(BP_N, BP_N, 0, "probe-grab-dst");
	g_bpGs = target_new(BP_N, BP_N, 0, "probe-grab-src");
	/* the data: D = the destination pattern (every byte varied, alpha too, plus a black and a white row); S = the source texture; Sp = S premultiplied */
	uint8_t *pd = (uint8_t *)malloc(BP_N * BP_N * 4), *psrc = (uint8_t *)malloc(BP_N * BP_N * 4), *pp = (uint8_t *)malloc(BP_N * BP_N * 4);
	synth_rgba(pd, BP_N, BP_N, 0xD5Du, 1);
	for (int x = 0; x < BP_N; x++) { memset(pd + (size_t)(3 * BP_N + x) * 4, 0, 4); memset(pd + (size_t)(5 * BP_N + x) * 4, 255, 4); }
	synth_rgba(psrc, BP_N, BP_N, 0x5A5u, 1);
	for (int x = 0; x < BP_N; x++) { memset(psrc + (size_t)(7 * BP_N + x) * 4, 255, 4); memset(psrc + (size_t)(9 * BP_N + x) * 4, 0, 4); }
	memcpy(pp, psrc, BP_N * BP_N * 4);
	premultiply(pp, BP_N * BP_N);
	g_rD = (rtex){ BP_N, BP_N, RT_RGBA8, pd }; g_rS = (rtex){ BP_N, BP_N, RT_RGBA8, psrc }; g_rSp = (rtex){ BP_N, BP_N, RT_RGBA8, pp };
	g_bpD = up_rgba(BP_N, BP_N, pd, 0, "probe-dst"); g_bpS = up_rgba(BP_N, BP_N, psrc, 0, "probe-src"); g_bpSp = up_rgba(BP_N, BP_N, pp, 0, "probe-src-pma");

	/* readback calibration: the destination pattern itself must read back byte for byte */
	bp_dst();
	img cal = readback(g_bpT);
	img dimg = { BP_N, BP_N, pd };
	int calover = 0, calmax = bp_maxdiff(&cal, &dimg, &calover);
	img_free(&cal);
	LOG("CASE readback pattern maxdiff=%d over1=%d (the destination pattern drawn with no blend and read back)", calmax, calover);

	img m = img_new(BP_N, BP_N), mf = img_new(BP_N, BP_N);
	g_nbp = 0;
	for (int mi = 0; mi < BP_NMODES; mi++)
		for (int path = 0; path < BP_NPATHS; path++)
			for (int src = 0; src < BP_NSRC; src++) {
				if (path == BP_MESH && !ok_build) continue;
				int mode = k_bp_modes[mi].mode, pm = mode == BL_PREMUL || mode == BL_ADD_PREMUL;
				float c[4][4];
				bp_tint(src, pm, c);
				bp_dst();
				bp_draw_src(path, pm ? g_bpSp : g_bpS, mode, c);
				img gpu = readback(g_bpT);
				bp_model(&m, mode, pm, c, 1);
				bp_model(&mf, mode, pm, c, 0);
				bpcase *k = &g_bp[g_nbp++];
				memset(k, 0, sizeof *k);
				k->mode = mode; k->path = path; k->src = src;
				k->maxq = bp_maxdiff(&gpu, &m, &k->overq);
				k->maxf = bp_maxdiff(&gpu, &mf, &k->overf);
				if (k->maxq > 1) bp_nearest(&gpu, pm, c, k->nearest, sizeof k->nearest);
				const uint8_t *g0 = img_px(&gpu, 20, 20), *e0 = img_px(&m, 20, 20), *d0 = img_px(&dimg, 20, 20);
				LOG("CASE blend mode=%s path=%s src=%s maxdiff_q=%d over1_q=%d maxdiff_f=%d over1_f=%d%s%s | px(20,20) dst %d,%d,%d,%d gpu %d,%d,%d,%d expected_q %d,%d,%d,%d",
				    ref_blend_names[mode], k_bp_path[path], k_bp_src[src], k->maxq, k->overq, k->maxf, k->overf, k->maxq > 1 ? " WRONG nearest=" : "", k->nearest,
				    d0[0], d0[1], d0[2], d0[3], g0[0], g0[1], g0[2], g0[3], e0[0], e0[1], e0[2], e0[3]);
				img_free(&gpu);
			}
	/* the negative control: the sprite path's MOD (grid) against two wrong references (blend off; the destination unchanged) */
	int neg_caught = 0;
	{
		float c[4][4];
		bp_tint(BP_GRID, 0, c);
		bp_dst();
		bp_draw_src(BP_SPRITE, g_bpS, BL_MOD, c);
		img gpu = readback(g_bpT);
		bp_model(&m, BL_NONE, 0, c, 1);
		int a = bp_maxdiff(&gpu, &m, NULL), b = bp_maxdiff(&gpu, &dimg, NULL);
		neg_caught = a > 1 && b > 1;
		LOG("CASE negative_control MOD-vs-NONE maxdiff=%d MOD-vs-DST_UNCHANGED maxdiff=%d caught=%s", a, b, neg_caught ? "yes" : "NO");
		img_free(&gpu);
	}
	/* the fallback: the grab path for MOD, both paths, both sources; against the q reference and against the blend unit's own result */
	int fb_max = -1, fb_vs_bu = -1, fb_cases = 0;
	if (ok_mg)
		for (int path = 0; path < BP_NPATHS; path++)
			for (int src = 0; src < BP_NSRC; src++) {
				if (path == BP_MESH && !ok_build) continue;
				float c[4][4];
				bp_tint(src, 0, c);
				bp_dst();
				bp_draw_src(path, g_bpS, BL_MOD, c);
				img bu = readback(g_bpT);
				bp_dst();
				bp_grabpath(path, g_bpS, c);
				img gp = readback(g_bpT);
				bp_model(&m, BL_MOD, 0, c, 1);
				int over = 0, d = bp_maxdiff(&gp, &m, &over), dv = 0, dvover = 0;
				cmpres r;
				ref_compare(&gp, &bu, 0, 0, BP_N, BP_N, 0, &r);
				dv = (int)r.over;
				dvover = bp_maxdiff(&gp, &bu, NULL);
				if (d > fb_max) fb_max = d;
				if (dv > fb_vs_bu) fb_vs_bu = dv;
				fb_cases++;
				LOG("CASE modgrab path=%s src=%s maxdiff_q=%d over1_q=%d vs_blend_unit_px=%d vs_blend_unit_maxdiff=%d", k_bp_path[path], k_bp_src[src], d, over, dv, dvover);
				img_free(&bu); img_free(&gp);
			}
	img_free(&m); img_free(&mf);

	/* the answer and the summary (RESULT lines: read-logs.sh shows them) */
	int wrong = 0, exact = 0, within1 = 0, n = g_nbp, mod_ok = 1, mul_ok = 1, mod_ex = 1, mul_ex = 1;
	for (int i = 0; i < n; i++) {
		bpcase *k = &g_bp[i];
		if (k->maxq > 1) wrong++; else if (k->maxq == 1) within1++; else exact++;
		if (k->mode == BL_MOD) { if (k->maxq > 1) mod_ok = 0; if (k->maxq) mod_ex = 0; }
		if (k->mode == BL_MUL) { if (k->maxq > 1) mul_ok = 0; if (k->maxq) mul_ex = 0; }
	}
	const char *fb = !ok_mg ? "NOT_BUILT" : fb_max < 0 ? "not_run" : fb_max == 0 ? "exact" : fb_max <= 1 ? "within1" : "WRONG";
	LOG("RESULT answer mod=%s mul=%s modes_ok=%d/%d (exact %d, within 1 level %d, WRONG %d) fallback=%s fallback_vs_blend_unit_px=%d readback=%s negative_control=%s",
	    mod_ok ? (mod_ex ? "exact" : "within1") : "WRONG", mul_ok ? (mul_ex ? "exact" : "within1") : "WRONG", n - wrong, n, exact, within1, wrong, fb,
	    fb_vs_bu, calmax == 0 ? "ok" : "BAD", neg_caught ? "caught" : "MISSED");
	for (int i = 0; i < n; i++) {
		bpcase *k = &g_bp[i];
		if (k->mode != BL_MOD && k->mode != BL_MUL) continue;   /* the two the question is about first */
		LOG("RESULT blend mode=%s factors=%s path=%s src=%s maxdiff=%d over1=%d verdict=%s%s%s", ref_blend_names[k->mode], k_bp_modes[k->mode == BL_MOD ? 3 : 4].factors,
		    k_bp_path[k->path], k_bp_src[k->src], k->maxq, k->overq, k->maxq == 0 ? "exact" : k->maxq <= 1 ? "within1" : "WRONG", k->maxq > 1 ? " nearest=" : "", k->nearest);
	}
	for (int mi = 0; mi < BP_NMODES; mi++) {
		int mode = k_bp_modes[mi].mode;
		if (mode == BL_MOD || mode == BL_MUL) continue;
		int mx = 0, ovr = 0; char nearest[64] = "";
		for (int i = 0; i < n; i++) if (g_bp[i].mode == mode) { if (g_bp[i].maxq > mx) { mx = g_bp[i].maxq; snprintf(nearest, sizeof nearest, "%s", g_bp[i].nearest); } ovr += g_bp[i].overq; }
		LOG("RESULT blend mode=%s factors=%s all_paths_sources maxdiff=%d over1=%d verdict=%s%s%s", ref_blend_names[mode], k_bp_modes[mi].factors, mx, ovr,
		    mx == 0 ? "exact" : mx <= 1 ? "within1" : "WRONG", mx > 1 ? " nearest=" : "", nearest);
	}
	LOG("RESULT modgrab cases=%d maxdiff=%d vs_blend_unit_px=%d verdict=%s", fb_cases, fb_max, fb_vs_bu, fb);
	g_bp_green = wrong == 0 && fb_max >= 0 && fb_max <= 1;
	free(pd); free(psrc); free(pp);
	g_tag = "primary";
	return calmax == 0 && neg_caught;
}
