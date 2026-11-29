/* vita/vlx/xfercheck.inc.c (kit 14.3 pics, vita/notes/kit14-3-pics.md): vitaGL's DXT upload path and the GPU transfer unit's alignment rule,
 * modelled under vlx -- ON by default in every GL app (VLX_XFERCHECK=0 in the app's env file = off: kit 14.2's stand-in, no line).
 *
 * Why it exists. Kit 14.2's device run found why some DXT textures drew as nothing (alpha 0) or as stale blocks: vitaGL copies a power-of-two
 * DXT image's blocks into its frame's data pool -- reserved with no alignment -- and has the transfer unit swizzle them into the texture; the
 * unit REFUSES a source that breaks its format's alignment (0x805B0005; 43 copies per walk) and vitaGL ignores the answer. The recording
 * stand-in (glrec_vlx.c) replaced vitaGL whole, so vlx never saw it. This file gives vlx the path, read from the libvitaGL.a every GL eboot
 * links (sha256 2b0d4ad5...):
 *
 *  - which uploads take it (gpu_utils.o gpu_alloc_compressed_texture 0x4ed6 / 0x52b8): DXT1 with both sides powers of two and the height at
 *    most 2048 (RAW64 texels = 8-byte blocks); DXT3 / DXT5 with both sides powers of two and at most 2048 (RAW128 = 16-byte blocks); any other
 *    size is swizzled on the CPU at once (no pool, no transfer: nothing modelled);
 *  - the data pool (vgl.o vgl_reserve_data_pool 0xaa8, vglInitWithCustomSizes 0x450-0x4f8, gxm.o vglSwapBuffers 0xb84): 32 MiB over the 3
 *    display buffers, one separately allocated (aligned) slice each of 11,184,810 bytes (the device's "10922 KiB a frame"); a reservation is
 *    the next bytes of the frame's slice, NO alignment; the sum is stored even past the slice's end, and that reservation and every later one
 *    of the frame get a block of their own, 16-byte aligned; vglSwapBuffers moves to the next slice and starts it at its base. In Shepherd
 *    nothing else reserves there in a frame (every draw's attributes and indices are in buffer objects: custom_shaders.o 0x2b5c; the legacy
 *    pool is 0, gxm.o scene_reset 0x7b4): only these uploads move the pool -- a one-block DXT1 image (8 bytes) puts every later 16-byte source
 *    of the frame 8 off;
 *  - the copy: sceGxmTransferCopy(w/4, h/4, ..., RAW64 / RAW128, LINEAR, the pool's bytes, 0, 0, stride, the same format, SWIZZLED, the
 *    texture, 0, 0, stride, no sync object), its answer ignored. The call goes through the host's transfer wrapper when the build's
 *    k142_pics.o is linked (link.sh does that for a build that has one: the same --wrap flags as the eboot), else straight to the unit;
 *  - the unit (the stand-in below, which the wrapper reaches as __real_sceGxmTransferCopy): a RAW128 source not 16-byte aligned or a RAW64
 *    source not 8-byte aligned is REFUSED with 0x805B0005 and writes nothing (RAW128: DEVICE 14.2; RAW64's 8: INFERRED from the same run's
 *    2 accepted sources at 8 past 16); any other copy is made at once (the device's is queued: the host's fence finishes it), swizzled in
 *    vitaGL's order (texture_swizzler.o's loop = the layout model of k142_pics.c, model_test.c);
 *  - the texture's memory: one scratch block per upload, zeroed first (fresh memory: a refused DXT5 then reads alpha 0, invisible), compared
 *    after the copy with the blocks laid out as the texture unit reads them -- exact or WRONG. (On the device a re-used block can hold old
 *    blocks instead of zeros: smeared, not invisible; either way not the picture.)
 *  - vitaGL's GPU pools for the host's staging block (k142_pics.c: vglAlloc PHYCONT, RAM, VRAM, CDLG): one 8 MiB block outside vlx's
 *    budgets, one allocation at a time (the wrapper frees it before the next), whose memory kind (sceKernelGetMemBlockInfoByAddr, the
 *    wrapper's check) reads as vitaGL's PHYCONT pool is allocated, uncached; test arms in the app's env file: VLX_XFERCHECK_NOSTAGE=1 = no GPU
 *    memory (the wrapper's CPU path), VLX_XFERCHECK_REFUSE_STAGED=1 = the unit refuses the staging block too (the wrapper's CPU fall-through),
 *    VLX_XFERCHECK_CACHED=1 = the block's memory kind reads CPU-cached (the wrapper must not stage there: the CPU path). No collector
 *    under vlx (gc_mutex 0): the wrapper's wait for it is not reached.
 *
 * Nothing here is recorded and no GL record changes (the wrapper's own glGetIntegerv, which names the texture being created, is answered
 * without a record); the memory is anonymous mappings outside vlx's budgets (vlx_host_map), so no memory figure moves either.
 * Lines on the console (a driver greps them): "XFERCHECK REFUSED" (each, the first 100: the GL texture, its size, the source's offset),
 * "XFERCHECK WRONG" (each texture whose memory is not its blocks, the first 100), "XFERCHECK END" at every 300th swap (the counters; the
 * last one is the run's). The host's own lines (K143 xfer ...) and the engine's ([k143] xfer ...) name the same events from their side. */

extern void *vlx_host_map (unsigned size);
extern int __wrap_sceGxmTransferCopy (uint32_t, uint32_t, uint32_t, uint32_t, int, int, int, const void *, uint32_t, uint32_t, int32_t,
                                      int, int, void *, uint32_t, uint32_t, int32_t, void *, uint32_t, const void *) __attribute__ ((weak));
extern void __wrap_vglSwapBuffers (GLboolean) __attribute__ ((weak));

#define XC_SLICE (33554432u / 3u)     /* vitaGL's 32 MiB circular pool over 3 display buffers */
#define XC_MAXTEX (4u << 20)          /* the largest copy: 2048 x 2048 DXT5 */
#define XC_STAGE (8u << 20)
#define XC_LINES 100u

static int g_xc = -1, g_xc_nostage, g_xc_refuse_stage, g_xc_cached;   /* -1 unread, 0 off, 1 on; the staging arms (VLX_XFERCHECK_NOSTAGE / _REFUSE_STAGED / _CACHED) */
/* vitaGL's globals that the host's k142_pics.o reads (its 'vgl swaps' line): the slices, the frame, no collector under vlx (gc_mutex 0: never read) */
void *circular_data_pool [3], *circular_data_pool_ptr [3], *circular_data_pool_limit [3];
volatile uint32_t vgl_circular_idx, vgl_framecount, frame_elem_purge_idx;
SceUID gc_mutex [2], gc_thread;
static uint8_t *g_xc_over, *g_xc_dst, *g_xc_stage;   /* a block of its own past the slice's end; the texture's memory; the GPU pools' block */
static int g_xc_stage_used;
static uint32_t g_xc_swaps;
static struct { uint32_t up, path, over, mis_given, unit, unit_ref, unit_ref_rule [2], unit_ref_stage, from_stage, exact, wrong, wrong_zero, nocall_exact, lines; uint64_t path_kib, mis_kib; } XC;

static int xc_on (void)
{
	if (g_xc >= 0) return g_xc;
	const char *e = getenv ("VLX_XFERCHECK");
	g_xc = !(e && e [0] == '0');
	if (!g_xc) return 0;
	const char *ns = getenv ("VLX_XFERCHECK_NOSTAGE"), *rs = getenv ("VLX_XFERCHECK_REFUSE_STAGED"), *cs = getenv ("VLX_XFERCHECK_CACHED");
	g_xc_nostage = ns && ns [0] == '1';
	g_xc_refuse_stage = rs && rs [0] == '1';   /* test arm: the unit refuses every copy from the host's staging block too (the wrapper's CPU fall-through) */
	g_xc_cached = cs && cs [0] == '1';         /* test arm: the staging block's memory kind reads CPU-cached (the wrapper must not use it) */
	uint8_t *pool = vlx_host_map (3u * ((XC_SLICE + 4095u) & ~4095u));
	g_xc_over = vlx_host_map (XC_MAXTEX + 4096u); g_xc_dst = vlx_host_map (XC_MAXTEX + 4096u); g_xc_stage = vlx_host_map (XC_STAGE);
	if (!pool || !g_xc_over || !g_xc_dst || !g_xc_stage) { sceClibPrintf ("XFERCHECK: no host memory for the model: off\n"); g_xc = 0; return 0; }
	for (int i = 0; i < 3; i++) {   /* each slice its own aligned block (vitaGL: gpu_alloc_mapped_aligned_for_cpu per slice) */
		circular_data_pool [i] = circular_data_pool_ptr [i] = pool + (size_t) i * ((XC_SLICE + 4095u) & ~4095u);
		circular_data_pool_limit [i] = (uint8_t *) circular_data_pool [i] + XC_SLICE;
	}
	vgl_circular_idx = 0;
	sceClibPrintf ("XFERCHECK on (kit 14.3 pics; VLX_XFERCHECK=0 = off): vitaGL's DXT upload path through its data pool (3 slices of %u bytes, no alignment) and the transfer unit's rule "
	               "(RAW128 sources 16-byte aligned, RAW64 8; else 0x805B0005, nothing written); the host's transfer wrapper %s; GPU memory for its staging block: %s\n", XC_SLICE,
	               __wrap_sceGxmTransferCopy ? "LINKED (the build's k142_pics.o)" : "not linked (vitaGL's calls as they are)", g_xc_nostage ? "NONE (VLX_XFERCHECK_NOSTAGE=1)"
	               : g_xc_cached ? "one 8 MiB block whose memory kind reads CPU-cached (VLX_XFERCHECK_CACHED=1)" : g_xc_refuse_stage ? "one 8 MiB block the unit REFUSES (VLX_XFERCHECK_REFUSE_STAGED=1)"
	               : "one 8 MiB block (memory kind: vitaGL's PHYCONT, 0x0D808060 uncached)");
	return 1;
}
static void xc_summary (void)
{
	sceClibPrintf ("XFERCHECK END swap %u: %u compressed uploads, %u on vitaGL's transfer path (%.1f MiB; %u in a block of their own past the frame's slice), %u handed to the transfer "
	               "with a source that breaks its format's rule (%.1f MiB); the unit: %u copies asked, %u REFUSED (RAW128 %u, RAW64 %u, from the staging block by the test arm %u), %u from the host's "
	               "staging block; textures exact %u, WRONG %u (%u all zero), exact with no copy asked (the host wrote them) %u\n", g_xc_swaps, XC.up, XC.path, XC.path_kib / 1024.0, XC.over,
	               XC.mis_given, XC.mis_kib / 1024.0, XC.unit, XC.unit_ref, XC.unit_ref_rule [0], XC.unit_ref_rule [1], XC.unit_ref_stage, XC.from_stage, XC.exact, XC.wrong, XC.wrong_zero,
	               XC.nocall_exact);
}
/* vgl_reserve_data_pool, as disassembled */
static uint8_t *xc_reserve (uint32_t size, int *own)
{
	uint32_t i = vgl_circular_idx % 3u;
	uint8_t *p = circular_data_pool_ptr [i], *np = p + size;
	circular_data_pool_ptr [i] = np;
	*own = np > (uint8_t *) circular_data_pool_limit [i];
	return *own ? (uint8_t *) (((uintptr_t) g_xc_over + 15u) & ~(uintptr_t) 15u) : p;   /* (its own block lives only through this call: the copy is made at once) */
}
static uint32_t xc_compact (uint32_t v) { v &= 0x55555555u; v = (v | (v >> 1)) & 0x33333333u; v = (v | (v >> 2)) & 0x0F0F0F0Fu; v = (v | (v >> 4)) & 0x00FF00FFu; v = (v | (v >> 8)) & 0x0000FFFFu; return v; }
static void xc_xy (uint32_t i, uint32_t wb, uint32_t hb, uint32_t *x, uint32_t *y)
{
	uint32_t m = wb < hb ? wb : hb, sq = m * m, tile = i / sq, r = i % sq, yy = xc_compact (r), xx = xc_compact (r >> 1);
	if (wb >= hb) { *x = tile * m + xx; *y = yy; } else { *x = xx; *y = tile * m + yy; }
}
static int xc_pot (uint32_t v) { return v && !(v & (v - 1)); }

/* the transfer unit (the device's rule; the copy at once). The host's wrapper reaches it as __real_sceGxmTransferCopy (--wrap). */
int sceGxmTransferCopy (uint32_t width, uint32_t height, uint32_t ckv, uint32_t ckm, SceGxmTransferColorKeyMode ckmode, SceGxmTransferFormat sf, SceGxmTransferType st,
                        const void *src, uint32_t sx, uint32_t sy, int32_t ss, SceGxmTransferFormat df, SceGxmTransferType dt, void *dst, uint32_t dx, uint32_t dy, int32_t ds,
                        SceGxmSyncObject *so, uint32_t sfl, const SceGxmNotification *nt);
int sceGxmTransferCopy (uint32_t width, uint32_t height, uint32_t ckv, uint32_t ckm, SceGxmTransferColorKeyMode ckmode, SceGxmTransferFormat sf, SceGxmTransferType st,
                        const void *src, uint32_t sx, uint32_t sy, int32_t ss, SceGxmTransferFormat df, SceGxmTransferType dt, void *dst, uint32_t dx, uint32_t dy, int32_t ds,
                        SceGxmSyncObject *so, uint32_t sfl, const SceGxmNotification *nt)
{
	(void) ckv; (void) ckm; (void) ckmode; (void) so; (void) sfl; (void) nt;
	XC.unit++;
	uint32_t f = (uint32_t) sf, bb = f == 0x00130000u ? 16u : f == 0x00120000u ? 8u : 4u;
	if ((f == 0x00130000u && ((uintptr_t) src & 15u)) || (f == 0x00120000u && ((uintptr_t) src & 7u))) {
		XC.unit_ref++; XC.unit_ref_rule [f == 0x00120000u]++;
		return (int) 0x805B0005u;   /* SCE_GXM_ERROR_INVALID_ALIGNMENT: nothing written */
	}
	if ((const uint8_t *) src >= g_xc_stage && (const uint8_t *) src < g_xc_stage + XC_STAGE) {
		XC.from_stage++;
		if (g_xc_refuse_stage) { XC.unit_ref++; XC.unit_ref_stage++; return (int) 0x805B0005u; }   /* (test arm: nothing written) */
	}
	if (!src || !dst || ss <= 0 || ds <= 0) return 0;
	const uint8_t *s = (const uint8_t *) src + (size_t) sy * (uint32_t) ss + (size_t) sx * bb;
	if (dt == SCE_GXM_TRANSFER_SWIZZLED && st == SCE_GXM_TRANSFER_LINEAR && df == sf && !dx && !dy && xc_pot (width) && xc_pot (height)) {
		uint8_t *d = (uint8_t *) dst;
		for (uint32_t i = 0, n = width * height; i < n; i++) { uint32_t x, y; xc_xy (i, width, height, &x, &y); memcpy (d + (size_t) i * bb, s + (size_t) y * (uint32_t) ss + (size_t) x * bb, bb); }
	} else
		for (uint32_t y = 0; y < height; y++) memcpy ((uint8_t *) dst + (size_t) (dy + y) * (uint32_t) ds + (size_t) dx * bb, s + (size_t) y * (uint32_t) ss, (size_t) width * bb);
	return 0;
}
int sceGxmTransferFinish (void) { return 0; }   /* (every copy above is already made) */
/* vitaGL's GPU pools, for the host's staging block only (k142_pics.c): one block at a time; type 4 (newlib) never asked by it */
void *vglAlloc (uint32_t size, vglMemType type)
{
	if (!xc_on () || g_xc_nostage || g_xc_stage_used || type > VGL_MEM_BUDGET || size > XC_STAGE) return NULL;
	g_xc_stage_used = 1;
	return g_xc_stage;
}
void vglFree (void *p) { if (p && p == g_xc_stage) g_xc_stage_used = 0; }
/* the host's check of the staging pool's memory kind (k142_pics.c pool_usable): the staging block answers as vitaGL's PHYCONT pool is allocated
 * (DISASSEMBLY: mem_utils.o vgl_mem_init, 0x0D808060 USER_MAIN_PHYCONT_NC_RW, uncached) -- or CPU-cached with VLX_XFERCHECK_CACHED=1; any other
 * address: not a block this model knows (weak: a vlx.c that grows its own wins) */
__attribute__ ((weak)) int sceKernelGetMemBlockInfoByAddr (void *base, SceKernelMemBlockInfo *info)
{
	if (!info || !g_xc_stage || (uint8_t *) base < g_xc_stage || (uint8_t *) base >= g_xc_stage + XC_STAGE) return (int) 0x800201BEu;
	info->mappedBase = g_xc_stage; info->mappedSize = XC_STAGE; info->memoryType = 0; info->access = 6;
	info->type = g_xc_cached ? 0x0C80D060u : 0x0D808060u;
	return 0;
}
size_t vglMemFree (vglMemType type) { (void) type; return 0; }
void *vglGetTexDataPointer (GLenum target) { (void) target; return NULL; }   /* (no texture memory kept: the host's texinfo answers "none") */
size_t vgl_malloc_usable_size (void *p) { (void) p; return 0; }
int vgl_mem_get_type_by_addr (void *p) { (void) p; return -1; }
/* the rest of what k142_pics.o imports, for its test arms only (the probes: refused here) */
int sceKernelGetSemaInfo (SceUID s, SceKernelSemaInfo *i) { (void) s; (void) i; return (int) 0x80020001u; }
void *sceClibMspaceCreate (void *base, SceSize size) { (void) base; (void) size; return NULL; }
void sceClibMspaceDestroy (void *m) { (void) m; }
void *sceClibMspaceMalloc (void *m, SceSize size) { (void) m; (void) size; return NULL; }
void sceClibMspaceFree (void *m, void *p) { (void) m; (void) p; }
int sceClibMspaceIsHeapEmpty (void *m) { (void) m; return 1; }
/* vglSwapBuffers, the part the model needs: the next slice, from its base (gxm.o 0xb84); the frame counter */
void vglSwapBuffers (GLboolean has_commondialog)
{
	(void) has_commondialog;
	uint32_t i = (vgl_circular_idx + 1u) % 3u;
	vgl_circular_idx = i;
	circular_data_pool_ptr [i] = circular_data_pool [i];
	vgl_framecount++;
}
/* shepgl_swap / shepgl_boot_frame: vitaGL's swap, through the host's wrapper when it is linked (as the eboot's shepgl_swap calls it) */
static void xc_swap (void)
{
	if (!xc_on ()) return;
	if (__wrap_vglSwapBuffers) __wrap_vglSwapBuffers (GL_FALSE); else vglSwapBuffers (GL_FALSE);
	if (++g_xc_swaps % 300 == 0) xc_summary ();
}
/* (g_xc_quiet, declared before glrec's glGetIntegerv: while set it holds the thread id of the upload being modelled, and that thread's
 * glGetIntegerv -- the wrapper's query of the texture being created -- is answered without a record; any other thread's is recorded as always) */
static GLuint xc_bound2d (void) { return g_bound [g_active_unit & 3]; }
/* glCompressedTexImage2D's model (after the record): vitaGL's transfer path for this upload, the unit's answer, the texture's memory checked */
static void xc_upload (GLenum target, GLint level, GLenum ifmt, GLsizei w, GLsizei h, GLsizei size, const void *data)
{
	if (!xc_on ()) return;
	XC.up++;
	if (target != GL_TEXTURE_2D || level != 0 || !data || size <= 0 || w <= 0 || h <= 0) return;
	uint32_t bb = ifmt == 0x83F0 || ifmt == 0x83F1 ? 8u : ifmt == 0x83F2 || ifmt == 0x83F3 ? 16u : 0u, uw = (uint32_t) w, uh = (uint32_t) h;
	if (!bb || !xc_pot (uw) || !xc_pot (uh) || uh > 2048u || (bb == 16u && uw > 2048u) || uw < 4u || uh < 4u) return;
	uint32_t wb = uw / 4u, hb = uh / 4u, row = wb * bb, bytes = row * hb;
	if ((uint32_t) size < bytes || bytes > XC_MAXTEX) return;
	XC.path++; XC.path_kib += (uint32_t) size >> 10;
	int own;
	uint8_t *src = xc_reserve ((uint32_t) size, &own);
	XC.over += own;
	memcpy (src, data, (size_t) size);
	if ((uintptr_t) src & (bb - 1u)) { XC.mis_given++; XC.mis_kib += (uint32_t) size >> 10; }
	uint8_t *dst = (uint8_t *) (((uintptr_t) g_xc_dst + 15u) & ~(uintptr_t) 15u);
	memset (dst, 0, bytes);
	uint32_t unit0 = XC.unit, ref0 = XC.unit_ref;
	SceGxmTransferFormat f = (SceGxmTransferFormat) (bb == 16u ? 0x00130000u : 0x00120000u);
	g_xc_quiet = (int) sceKernelGetThreadId ();
	if (__wrap_sceGxmTransferCopy)
		__wrap_sceGxmTransferCopy (wb, hb, 0, 0, SCE_GXM_TRANSFER_COLORKEY_NONE, (int) f, SCE_GXM_TRANSFER_LINEAR, src, 0, 0, (int32_t) row, (int) f, SCE_GXM_TRANSFER_SWIZZLED, dst, 0, 0, (int32_t) row, NULL, 0, NULL);
	else
		sceGxmTransferCopy (wb, hb, 0, 0, SCE_GXM_TRANSFER_COLORKEY_NONE, f, SCE_GXM_TRANSFER_LINEAR, src, 0, 0, (int32_t) row, f, SCE_GXM_TRANSFER_SWIZZLED, dst, 0, 0, (int32_t) row, NULL, 0, NULL);
	g_xc_quiet = 0;
	/* the texture's memory against its blocks in the texture unit's layout */
	const uint8_t *b = (const uint8_t *) data;
	uint32_t bad = 0, zero = 0;
	for (uint32_t i = 0, n = wb * hb; i < n; i++) {
		uint32_t x, y; xc_xy (i, wb, hb, &x, &y);
		const uint8_t *m = dst + (size_t) i * bb;
		if (memcmp (m, b + (size_t) y * row + (size_t) x * bb, bb)) { bad++; int z = 1; for (uint32_t k = 0; k < bb; k++) z &= m [k] == 0; zero += z; }
	}
	if (XC.unit_ref > ref0 && XC.lines < XC_LINES) {
		XC.lines++;
		sceClibPrintf ("XFERCHECK REFUSED swap %u: GL texture %u, %ux%u DXT%u (%u KiB), its source at +%u past 16 in the frame's slice (offset %u) -> rc 0x805b0005 (%u refusal(s) in this upload)\n", g_xc_swaps,
		               g_bound [g_active_unit & 3], uw, uh, bb == 8u ? 1u : 5u, (unsigned) size >> 10, (unsigned) ((uintptr_t) src & 15u),
		               own ? 0u : (unsigned) (src - (uint8_t *) circular_data_pool [vgl_circular_idx % 3u]), XC.unit_ref - ref0);
	}
	if (bad) {
		XC.wrong++; XC.wrong_zero += zero == wb * hb;
		if (XC.lines < XC_LINES) { XC.lines++; sceClibPrintf ("XFERCHECK WRONG swap %u: GL texture %u, %ux%u DXT%u: %u of %u blocks are not its own (%u zero): the picture is not the texture\n", g_xc_swaps,
		                                                     g_bound [g_active_unit & 3], uw, uh, bb == 8u ? 1u : 5u, bad, wb * hb, zero); }
	} else { XC.exact++; if (XC.unit == unit0) XC.nocall_exact++; }
}
