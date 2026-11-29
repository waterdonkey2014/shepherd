/* SHEPHERD-VITA kit 14.2, track pics (vita/notes/kit14-2-pics.md): vitaGL's texture upload path, watched and fenced.
 *
 * Linked into every GL eboot / engine module (vita/shepherd/build.sh: this object + -Wl,--wrap=sceGxmTransferCopy,--wrap=vglSwapBuffers; the
 * link fails without the flags: __real_ references). VLX links its recording GL stand-in instead (vita/vlx/glrec_vlx.c answers the shepgl_k142_*
 * imports with "not on this host"): no gate under VLX sees what this file is for; the device run decides. (Kit 14.3: vita/vlx/link.sh links this
 * object under VLX too, against xfercheck.inc.c's model of vitaGL's data pool and the transfer unit's alignment rule -- no collector there.)
 *
 * What this libvitaGL.a does (DISASSEMBLY of the archive the builds link, sha256 2b0d4ad5f225...):
 * - glCompressedTexImage2D of a DXT1 / DXT5 image whose width and height are powers of two and at most 2048 (gpu_utils.o
 *   gpu_alloc_compressed_texture, 0x4ed6 / 0x52b8) does NOT write the texture on the CPU: it copies the blocks into this frame's data pool
 *   (vgl_reserve_data_pool, vgl.o 0xaa8: the frame's slice of a 32 MiB circular pool split over the display buffers; once the slice is full,
 *   a separate block per call -- gpu_alloc_mapped_aligned_for_cpu, RAM -> PHYCONT -> CDLG -> VRAM -> newlib -- put on the frame's purge list)
 *   and queues sceGxmTransferCopy (RAW64 / RAW128 texels, linear -> SWIZZLED, no sync object, no notification, the return value ignored).
 *   The transfer runs on the GPU later; any other size is swizzled on the CPU at once (SwizzleTexData64Bpp / 128Bpp).
 * - The purge list is freed by vitaGL's garbage collector thread, one round per vglSwapBuffers, 3 rounds after it was filled (gxm.o
 *   garbage_collector: 4 lists, frame_purge_clean_idx = frame_purge_idx + 1). The swap waits for a free slot (gc_mutex[1], created with count 4,
 *   max 4) and signals a round (gc_mutex[0]); the collector frees, then moves frame_purge_idx / frame_elem_purge_idx on, with no lock against the
 *   GL thread's pushes. The collector runs on its own core (USER_2 here, shared with Mono's sgen worker and the audio threads): when it is
 *   held up, up to 4 rounds wait and then run back to back, so a list can be freed less than 3 swaps after it was filled.
 *
 * The kit 14.1 device faults (vita/notes/kit14-2-pics.md section 1): every texture named scrambled or missing on the device is such a
 * power-of-two DXT image (the GPU transfer path); the scrambles came at a burst (54 re-uploads, ~20 MiB, in one frame: past the frame's data
 * pool slice), the MT pipeline makes its uploads right after the deferred swap (while the collector runs), and the Mac (desktop GL) has neither.
 * No single cause is proven off the device. This file ships ONE exact mitigation, with a switch back, two more as opt-in test arms, and the
 * counters that decide on the device:
 *
 * (1) SHEPHERD_K142_XFERFENCE (default ON): every sceGxmTransferCopy of DXT blocks (RAW64 / RAW128: vitaGL's compressed texture uploads) is
 *     followed by sceGxmTransferFinish -- the copy is complete before vitaGL returns from glCompressedTexImage2D, so its source (the data pool
 *     slice or its own block) can be reused or freed at any time after, and no draw can sample a half-written texture. A refused transfer
 *     (rc < 0) is retried once after the finish (the same call, the same arguments) and counted. The same bytes, the same calls: only a wait.
 *     Transfers of other formats pass unfenced (counted): vitaGL's glReadPixels finishes its own (framebuffers.o 0x25c / 0x320), and the
 *     measurement app's K7 transfer probe (RGBA8, 16 transfers then one finish) keeps measuring what it measured in kit 14.1.
 *     Measured device rate of the transfer unit: 1608-1624 MiB/s linear -> swizzled (kit #7 probe): ~2.5 ms per 4 MiB (DERIVED).
 * (2) SHEPHERD_K142_GCWAIT=1 (test arm, default OFF): after each vglSwapBuffers, wait until vitaGL's collector has finished every round
 *     signalled so far (gc_mutex[1] back at 4) -- no vitaGL allocation, free or purge-list push of the GL thread runs while the collector frees
 *     its list or moves the list indices. Only a wait (timeout 1 s: then the swap goes on as before and the timeout is counted).
 * (3) SHEPHERD_K142_GCPRIO=1 (test arm, default OFF): at the first swap vitaGL's collector thread goes to priority 158, above Mono's sgen worker
 *     (159) that shares its core (USER_2). Scheduling only.
 *     (2) and (3) are not shipped ON: the collector-collapse mechanism they target is argued against by the kit 14.1 device frames (a bigger
 *     burst with 2 major GCs came out right, a lone 1 MiB re-upload with no GC came out wrong), and the fence alone already makes a source
 *     freed early harmless (vita/notes/kit14-2-pics.md section 3). They stay as arms for the device's own check of the allocator race.
 * SHEPHERD_K142_PICS=0 = all three off: kit 14.1's vitaGL / GXM calls; the counters stay (reads of vitaGL's globals and one
 * sceKernelGetSemaInfo per swap, a few microseconds).
 *
 * Kit 14.3 pics (vita/notes/kit14-3-pics.md), (4) SHEPHERD_K143_XFERALIGN (default ON, =0 off; its own switch, not under SHEPHERD_K142_PICS):
 *     the kit 14.2 device run's counters found the cause of the invisible / smeared textures: the transfer unit REFUSES a copy whose source
 *     is not aligned to its texel (DEVICE 14.2 STEP 1 + 2: 43 RAW128 copies per walk, rc 0x805B0005 SCE_GXM_ERROR_INVALID_ALIGNMENT, sources
 *     8 past a 16-byte boundary; 45 sources not 16-aligned, 43 refused, every transfer a DXT one: the 2 accepted are RAW64 sources at 8 --
 *     INFERRED: RAW64's rule is 8), the retry is refused again, and vitaGL ignores the rc: the texture keeps what its memory held. The
 *     sources are vitaGL's data pool, which reserves with no alignment (vgl.o 0xaa8): a DXT1 image of one block (8 bytes) moves every later
 *     reservation of the frame 8 off. Now a source that breaks its format's rule (RAW128 16, RAW64 8) is first copied, byte for byte, to a
 *     16-byte-aligned block of vitaGL's own GPU-mapped, uncached memory (vglAlloc: PHYCONT, then RAM, then VRAM, then CDLG -- never newlib,
 *     which is CPU-cached) and the same transfer is made from there (the same width / height / formats / destination; the source's rows
 *     packed at width x texel bytes); the copy is finished (sceGxmTransferFinish) before the block is freed, whatever the fence says. No GPU
 *     block free: the copy is written on the CPU instead, in the layout the transfer would give (the layout model below = vitaGL's own CPU
 *     swizzle loop, the one it uses for every other texture size; only for the shape vitaGL's uploads have: LINEAR -> SWIZZLED, one format,
 *     no offsets, no sync object). Neither possible: the copy goes as before (refused, logged). Exact either way: the same bytes in the same
 *     places. Counted ('vgl xfer': misaligned by the rule, staged, swizzled on the CPU, not staged); every refusal is logged at once with
 *     the GL texture being created (vitaGL's 2D binding) and its size (K143 xfer REFUSED); the engine names the asset (Render/K143Xfer.cs).
 *     (verify round, 13 Nov) Three guards, each exact: (a) a staged copy the unit STILL refuses (after the retry) is written on the CPU in
 *     the same layout (vitaGL's upload shape) -- the device's one open question (does the unit take a 16-aligned block of these pools?)
 *     then costs no picture, and its REFUSED line says how it ended; SHEPHERD_K143_XFERALIGN=cpu (test arm) writes every such copy on the
 *     CPU with no GPU block asked. (b) The pools are uncached (DISASSEMBLY: mem_utils.o vgl_mem_init allocates RAM / PHYCONT / CDLG as
 *     0x0C208060 / 0x0D808060 / 0x0CA08060 and VRAM as CDRAM 0x09408060; the cached kinds 0x0C20D060 / 0x0C80D060 / 0x0CA0D060 only when
 *     has_cached_mem is set, which only vglUseCachedMem (vgl.o 0xeac) does -- the host never calls it): checked on the device once per pool
 *     (sceKernelGetMemBlockInfoByAddr on the first staging block, logged: 'K143 xfer staging pool'); a pool whose block is CPU-cached is
 *     not used (the unit reads DRAM: a cached write may not have reached it). (c) vitaGL's collector frees its purge lists on its own thread
 *     with no lock against the GL thread's mspace calls: before the staging's vglAlloc every collector round signalled so far has finished
 *     (gc_mutex[1] back at 4); only the GL thread signals a round (vglSwapBuffers, gxm.o 0xc56; the unsafe allocators, gpu_utils.o 0x2f6a /
 *     0x302a) and the staging calls neither before its vglFree, so the collector is idle through the staging's alloc and free. A wait over
 *     100 ms: no GPU block (the CPU path).
 *
 * The counters, at every checkpoint ("CP<n> vgl xfer: ..."; host.c gl_pools_line): the transfers (count, MiB, sources not 16-byte aligned,
 * refusals with their codes), the fence's time, and per swap: the frame's data pool use and overflow, the transfers queued in it, the
 * purge-list entries, the collector's rounds still pending, the GC wait's time. The engine's self-test (Render/K142Pics.cs,
 * SHEPHERD_K142_PICTEST / _TEXVERIFY) reads them and uses the helpers at the end of this file (texture memory, hashes, the layout model,
 * the pool fill, the probes). */
#include <stdarg.h>
#include <stdint.h>
#include <stdlib.h>
#include <stdio.h>
#include <string.h>
#include <malloc.h>
#include <psp2/gxm.h>
#include <psp2/kernel/threadmgr.h>
#include <psp2/kernel/processmgr.h>
#include <psp2/kernel/sysmem.h>
#include <psp2/kernel/clib.h>
#include <vitaGL.h>

/* libvitaGL.a internals (global symbols of gxm.o / vgl.o / mem_utils.o; not in vitaGL.h) */
extern SceUID gc_mutex[2];                    /* [0] a round to run (the swap signals 1), [1] free round slots (created 4, max 4; each round gives 1 back) */
extern SceUID gc_thread;                      /* the collector's thread (created by vglInit) */
extern volatile uint32_t frame_elem_purge_idx; /* entries in the purge list being filled */
extern volatile uint32_t vgl_framecount;
extern void *circular_data_pool[];            /* per display buffer: the data pool slice's base, next free byte, end */
extern void *circular_data_pool_ptr[];
extern void *circular_data_pool_limit[];
extern volatile uint32_t vgl_circular_idx;
int vgl_mem_get_type_by_addr(void *p);
size_t vgl_malloc_usable_size(void *p);       /* (linked through k10_vglmem.c's wrapper) */

int __real_sceGxmTransferCopy(uint32_t width, uint32_t height, uint32_t colorKeyValue, uint32_t colorKeyMask, SceGxmTransferColorKeyMode colorKeyMode,
                              SceGxmTransferFormat srcFormat, SceGxmTransferType srcType, const void *srcAddress, uint32_t srcX, uint32_t srcY, int32_t srcStride,
                              SceGxmTransferFormat destFormat, SceGxmTransferType destType, void *destAddress, uint32_t destX, uint32_t destY, int32_t destStride,
                              SceGxmSyncObject *syncObject, uint32_t syncFlags, const SceGxmNotification *notification);
void __real_vglSwapBuffers(GLboolean has_commondialog);

static void (*g_log)(const char *line);
static int g_fence = 1, g_gcwait, g_env_fence = 1, g_env_gcwait, g_gcprio, g_inited, g_prio_done, g_prio_before = -1;
static int g_align = 1, g_env_align = 1;   /* kit 14.3: SHEPHERD_K143_XFERALIGN (the staging of misaligned sources): 0 off, 1 staged (default), 2 =cpu (test arm) */
static void say(const char *fmt, ...) __attribute__((format(printf, 1, 2)));
static void say(const char *fmt, ...)
{
	if (!g_log) return;
	char b[400];
	va_list ap;
	va_start(ap, fmt);
	vsnprintf(b, sizeof b, fmt, ap);
	va_end(ap);
	g_log(b);
}
static int env_is(const char *k, const char *want) { const char *v = getenv(k); return v && !strcmp(v, want); }

/* host.c gl_start, before vglInit (no vitaGL thread exists yet): the switches + the log */
void shepherd_k142_pics_init(void (*log)(const char *line));
void shepherd_k142_pics_init(void (*log)(const char *line))
{
	g_log = log;
	int master = !env_is("SHEPHERD_K142_PICS", "0");
	g_env_fence = g_fence = master && !env_is("SHEPHERD_K142_XFERFENCE", "0");
	g_env_gcwait = g_gcwait = master && env_is("SHEPHERD_K142_GCWAIT", "1");
	g_gcprio = master && env_is("SHEPHERD_K142_GCPRIO", "1");
	g_env_align = g_align = env_is("SHEPHERD_K143_XFERALIGN", "0") ? 0 : env_is("SHEPHERD_K143_XFERALIGN", "cpu") ? 2 : 1;
	g_inited = 1;
	say("K143 xfer align: a GPU transfer whose source breaks its format's alignment (RAW128 16 bytes, RAW64 8) is %s",
	    g_align == 1 ? "copied to an aligned GPU block first and made from there; a copy the unit still refuses is written on the CPU (SHEPHERD_K143_XFERALIGN=0 = off, =cpu = the CPU "
	                   "write only; vita/notes/kit14-3-pics.md)"
	    : g_align == 2 ? "written on the CPU in vitaGL's swizzle order, no GPU block asked (SHEPHERD_K143_XFERALIGN=cpu: test arm; vita/notes/kit14-3-pics.md)"
	                   : "made as vitaGL gives it (SHEPHERD_K143_XFERALIGN=0: kit 14.2's calls -- the transfer unit refuses it)");
	say("K142 pics: the GPU transfer fence for DXT texture uploads %s; test arms: the wait for vitaGL's collector after each swap %s, the collector above sgen's priority %s%s "
	    "(vita/notes/kit14-2-pics.md; the counters at every checkpoint: 'vgl xfer', 'vgl swaps')",
	    g_fence ? "ON (SHEPHERD_K142_XFERFENCE=0 = off)" : "off", g_gcwait ? "ON (SHEPHERD_K142_GCWAIT=1)" : "off (SHEPHERD_K142_GCWAIT=1 = on)",
	    g_gcprio ? "ON (SHEPHERD_K142_GCPRIO=1)" : "off (SHEPHERD_K142_GCPRIO=1 = on)", master ? "" : " -- SHEPHERD_K142_PICS=0: all off (kit 14.1's vitaGL calls; the counters stay)");
}

/* ---------------------------------------------------------------- the counters */
typedef struct {
	uint32_t n, err, err2, retried, misaligned, max_frame_n, max_frame_kib, frame_n, frame_kib, last_rc, first_err_frame, unfenced;
	uint64_t kib;
	uint64_t fence_us; uint32_t fence_max_us, fenced;
	/* per swap */
	uint32_t swaps, pool_cap_kib, pool_max_kib, over_frames, over_max_kib, over_max_swap, purge_max, purge_max_swap;
	uint32_t pend_max, pend_max_swap, pend_hist[5];
	uint64_t gc_us; uint32_t gc_max_us, gc_timeouts, gc_waits;
	/* kit 14.3: sources (and destinations) that break their format's alignment rule; what was done with the sources */
	uint32_t mis_rule, dst_mis, staged, staged_fail, cpu, cpu_dst_newlib, nostage, staged_max_us, cpu_max_us, logged, named;
	uint64_t staged_kib, staged_us, cpu_kib, cpu_us;
	uint32_t pool_n[4];   /* staging blocks per vitaGL pool (0 VRAM, 1 RAM, 2 PHYCONT, 3 CDLG) */
	/* (verify round) staged copies the unit refused again (after the retry) and of them written on the CPU; the CPU writes by why (0 no GPU
	 * block, 1 the staged copy refused, 2 =cpu, 3 the collector busy); the collector waits; pools not used because their memory is cached */
	uint32_t staged_ref, staged_ref_cpu, cpu_why[4], quiet_waits, quiet_timeouts, quiet_max_us, pool_cached_skips;
	uint64_t quiet_us;
} k142_stats;
static k142_stats S;
static struct { uint32_t w, h, fmt, rc, frame, gl; uintptr_t src, dst; } g_errs[4];

/* DXT blocks (vitaGL's compressed texture uploads): the transfers the fence is for */
static int dxt_blocks(SceGxmTransferFormat f) { return (uint32_t)f == 0x00130000u /* RAW128 */ || (uint32_t)f == 0x00120000u /* RAW64 */; }
static uint32_t texel_bytes(SceGxmTransferFormat f)
{
	switch ((uint32_t)f) {
	case 0x00130000u: return 16;   /* RAW128 (DXT5 blocks) */
	case 0x00120000u: return 8;    /* RAW64 (DXT1 blocks) */
	case 0x00000000u: return 1;
	default: return 4;
	}
}

int __wrap_sceGxmTransferCopy(uint32_t width, uint32_t height, uint32_t colorKeyValue, uint32_t colorKeyMask, SceGxmTransferColorKeyMode colorKeyMode,
                              SceGxmTransferFormat srcFormat, SceGxmTransferType srcType, const void *srcAddress, uint32_t srcX, uint32_t srcY, int32_t srcStride,
                              SceGxmTransferFormat destFormat, SceGxmTransferType destType, void *destAddress, uint32_t destX, uint32_t destY, int32_t destStride,
                              SceGxmSyncObject *syncObject, uint32_t syncFlags, const SceGxmNotification *notification);
/* kit 14.3: the source alignment the transfer unit wants for a format, 0 = no rule known (not checked, passed on as given).
 * RAW128 16 (DEVICE 14.2: refused at 8 with 0x805B0005); RAW64 8 (INFERRED from the same run: 2 sources at 8 past 16 accepted, every transfer a DXT one). */
static uint32_t src_rule(SceGxmTransferFormat f) { return (uint32_t)f == 0x00130000u ? 16u : (uint32_t)f == 0x00120000u ? 8u : 0u; }
static void model_xy(uint32_t i, uint32_t wb, uint32_t hb, uint32_t *x, uint32_t *y);
static int pot(uint32_t v);
/* the GL texture being created: vitaGL's 2D binding of the active unit (a plain read of texture_units[], get_info.o 0x1304; called only on the
 * rare paths below, inside vitaGL's glCompressedTexImage2D on the GL thread) */
static uint32_t gl_name_now(void) { GLint n = 0; glGetIntegerv(GL_TEXTURE_BINDING_2D, &n); return (uint32_t)n; }
static const char *fmt_name(SceGxmTransferFormat f) { return (uint32_t)f == 0x00130000u ? "RAW128 (DXT3/5 blocks)" : (uint32_t)f == 0x00120000u ? "RAW64 (DXT1 blocks)" : "other"; }
#define K143_LOG_MAX 64u   /* host lines per run for refusals (each) and the first copies staged / swizzled on the CPU */

/* (4) the misaligned source: an aligned GPU block, else the CPU, else nothing (0 = not done: the caller makes the call as given).
 * *rc0 = the transfer's first answer, *rc = what vitaGL gets back; *how = 1 staged, 2 written on the CPU (no GPU block / =cpu / the collector
 * busy), 3 staged, the unit refused it again, then written on the CPU (*rc0 = the unit's refusal, *rc = 0). */
static const char *pool_name(int pool) { return pool == 2 ? "PHYCONT" : pool == 1 ? "RAM" : pool == 0 ? "VRAM" : pool == 3 ? "CDLG" : "?"; }
/* vitaGL's upload shape (LINEAR -> SWIZZLED, one format, no offsets, the destination's stride = the row, power-of-two sides, no sync object,
 * notification or colour key; 8- or 16-byte texels): the CPU can write the copy in the layout the transfer gives */
static int cpu_shape(uint32_t width, uint32_t height, uint32_t tb, SceGxmTransferColorKeyMode colorKeyMode, SceGxmTransferFormat srcFormat, SceGxmTransferType srcType,
                     SceGxmTransferFormat destFormat, SceGxmTransferType destType, void *destAddress, uint32_t destX, uint32_t destY, int32_t destStride,
                     SceGxmSyncObject *syncObject, const SceGxmNotification *notification)
{
	return srcType == SCE_GXM_TRANSFER_LINEAR && destType == SCE_GXM_TRANSFER_SWIZZLED && destFormat == srcFormat && !destX && !destY && destStride > 0
	       && (uint32_t)destStride == width * tb && !syncObject && !notification && !colorKeyMode && pot(width) && pot(height) && (tb == 8 || tb == 16) && destAddress;
}
/* the copy written on the CPU in the layout model's order (= vitaGL's own CPU swizzle loop, 14.2's model test: 200 shapes); why: 0 no GPU block,
 * 1 the staged copy refused again, 2 SHEPHERD_K143_XFERALIGN=cpu, 3 the collector did not go idle within 100 ms */
static void cpu_write(const uint8_t *s, int32_t srcStride, uint32_t width, uint32_t height, uint32_t tb, SceGxmTransferFormat srcFormat, const void *srcAddress,
                      void *destAddress, SceUInt64 t0, int why)
{
	static const char *const whys[4] = { "no GPU block of that size in vitaGL's pools", "the unit refused the copy from the aligned block too",
	                                     "SHEPHERD_K143_XFERALIGN=cpu (test arm)", "vitaGL's collector still busy after 100 ms" };
	sceGxmTransferFinish();   /* nothing queued may still write the destination */
	uint8_t *d = (uint8_t *)destAddress;
	const uint32_t n = width * height, bytes = n * tb;
	for (uint32_t i = 0; i < n; i++) { uint32_t x, y; model_xy(i, width, height, &x, &y); sceClibMemcpy(d + (size_t)i * tb, s + (size_t)y * (uint32_t)srcStride + (size_t)x * tb, tb); }
	uint32_t us = (uint32_t)(sceKernelGetProcessTimeWide() - t0);
	S.cpu++; S.cpu_kib += bytes >> 10; S.cpu_us += us; if (us > S.cpu_max_us) S.cpu_max_us = us;
	if (why >= 0 && why < 4) S.cpu_why[why]++;
	const int newlib = vgl_mem_get_type_by_addr(destAddress) == 4;
	if (newlib) S.cpu_dst_newlib++;
	if (S.logged < K143_LOG_MAX) {
		S.logged++;
		say("K143 xfer swizzled on the CPU #%u (vitaGL frame %u): GL texture %u, %ux%u texels %s, %u KiB, source %p (+%u past 16): %s; %.2f ms%s",
		    (unsigned)S.cpu, (unsigned)vgl_framecount, (unsigned)gl_name_now(), (unsigned)width, (unsigned)height, fmt_name(srcFormat), (unsigned)(bytes >> 10), srcAddress,
		    (unsigned)((uintptr_t)srcAddress & 15u), whys[why & 3], us / 1000.0, newlib ? " (the texture is in newlib: CPU-cached)" : "");
	}
}
/* (c) every round of vitaGL's collector signalled so far finished (gc_mutex[1] back at 4 free slots, the slots given back at once): the collector is
 * then idle until the GL thread signals again (only vglSwapBuffers and the unsafe allocators do, both on the GL thread; the staging calls neither
 * before its vglFree). 1 = idle (or no collector: before vglInit, VLX), 0 = still busy after 100 ms. */
static int collector_quiet(void)
{
	if (gc_mutex[1] <= 0) return 1;
	SceUInt64 t0 = sceKernelGetProcessTimeWide();
	SceUInt to = 100000;
	const int ok = sceKernelWaitSema(gc_mutex[1], 4, &to) >= 0;
	if (ok) sceKernelSignalSema(gc_mutex[1], 4);
	uint32_t us = (uint32_t)(sceKernelGetProcessTimeWide() - t0);
	S.quiet_waits++; S.quiet_us += us; if (us > S.quiet_max_us) S.quiet_max_us = us;
	if (!ok) S.quiet_timeouts++;
	return ok;
}
/* (b) the staging pool's memory kind, read once per pool from its first block (0 not yet read, 1 uncached: used, 2 cached: not used, 3 not
 * readable: used -- DISASSEMBLY says uncached); the kind is the memblock type's cache nibble (bits 12-15: 0x8 non-cached, 0x0 device; 0xD / 0x4
 * write-back) */
static uint8_t g_pool_kind[4];
static int pool_usable(int pool, void *block)
{
	if (pool < 0 || pool > 3) return 0;
	if (!g_pool_kind[pool]) {
		SceKernelMemBlockInfo mi;
		memset(&mi, 0, sizeof mi);
		mi.size = sizeof mi;
		const int rc = sceKernelGetMemBlockInfoByAddr(block, &mi);
		const uint32_t c = ((uint32_t)mi.type >> 12) & 0xFu;
		g_pool_kind[pool] = rc < 0 ? 3 : c == 0x8u || c == 0x0u ? 1 : 2;
		if (S.logged < K143_LOG_MAX) {
			S.logged++;
			if (rc < 0) say("K143 xfer staging pool %s: its memory kind is not readable (rc 0x%08x): used (vitaGL allocates it uncached unless vglUseCachedMem is called; the host never calls it)",
			                pool_name(pool), (unsigned)rc);
			else say("K143 xfer staging pool %s: memblock type 0x%08x (%s)", pool_name(pool), (unsigned)mi.type,
			         g_pool_kind[pool] == 1 ? "uncached: the transfer unit reads what the CPU wrote" : "CPU-CACHED: not used for the staging -- the unit could read DRAM the cache has not written yet");
		}
	}
	return g_pool_kind[pool] != 2;
}
static int stage_copy(int *rc0, int *rc, int *how, uint32_t width, uint32_t height, uint32_t colorKeyValue, uint32_t colorKeyMask, SceGxmTransferColorKeyMode colorKeyMode,
                      SceGxmTransferFormat srcFormat, SceGxmTransferType srcType, const void *srcAddress, uint32_t srcX, uint32_t srcY, int32_t srcStride,
                      SceGxmTransferFormat destFormat, SceGxmTransferType destType, void *destAddress, uint32_t destX, uint32_t destY, int32_t destStride,
                      SceGxmSyncObject *syncObject, uint32_t syncFlags, const SceGxmNotification *notification)
{
	const uint32_t tb = texel_bytes(srcFormat), row = width * tb;
	if (!width || !height || srcStride <= 0 || (uint32_t)srcStride < row) return 0;
	const uint8_t *s = (const uint8_t *)srcAddress + (size_t)srcY * (uint32_t)srcStride + (size_t)srcX * tb;
	const uint32_t bytes = row * height;
	const int cpu_ok = cpu_shape(width, height, tb, colorKeyMode, srcFormat, srcType, destFormat, destType, destAddress, destX, destY, destStride, syncObject, notification);
	SceUInt64 t0 = sceKernelGetProcessTimeWide();
	if (g_align == 2 && cpu_ok) { cpu_write(s, srcStride, width, height, tb, srcFormat, srcAddress, destAddress, t0, 2); *rc0 = *rc = 0; *how = 2; return 1; }
	/* (c) the collector idle before the staging's mspace calls; still busy: the CPU (no mspace call) */
	if (!collector_quiet() && cpu_ok) { cpu_write(s, srcStride, width, height, tb, srcFormat, srcAddress, destAddress, t0, 3); *rc0 = *rc = 0; *how = 2; return 1; }
	/* the GPU block: vitaGL's pools in this order (PHYCONT is idle in the kit's walks; VRAM last: it holds the textures), never newlib; (b) a pool
	 * whose memory is CPU-cached is skipped */
	static const vglMemType order[4] = { VGL_MEM_SLOW, VGL_MEM_RAM, VGL_MEM_VRAM, VGL_MEM_BUDGET };
	void *raw = NULL; int pool = -1;
	for (int i = 0; i < 4 && !raw; i++) {
		const int p = (int)order[i];
		if (p >= 0 && p < 4 && g_pool_kind[p] == 2) { S.pool_cached_skips++; continue; }
		void *blk = vglAlloc(bytes + 16u, order[i]);
		if (blk && !pool_usable(p, blk)) { vglFree(blk); blk = NULL; S.pool_cached_skips++; }
		if (blk) { raw = blk; pool = p; }
	}
	if (raw) {
		uint8_t *b = (uint8_t *)(((uintptr_t)raw + 15u) & ~(uintptr_t)15u);
		if ((uint32_t)srcStride == row) sceClibMemcpy(b, s, bytes);
		else for (uint32_t y = 0; y < height; y++) sceClibMemcpy(b + (size_t)y * row, s + (size_t)y * (uint32_t)srcStride, row);
		*rc0 = *rc = __real_sceGxmTransferCopy(width, height, colorKeyValue, colorKeyMask, colorKeyMode, srcFormat, srcType, b, 0, 0, (int32_t)row,
		                                       destFormat, destType, destAddress, destX, destY, destStride, syncObject, syncFlags, notification);
		sceGxmTransferFinish();   /* the block is freed next: its copy must be done (with or without the fence) */
		if (*rc < 0) {   /* (as the fence's retry: the same call once more, the queue empty) */
			S.retried++;
			*rc = __real_sceGxmTransferCopy(width, height, colorKeyValue, colorKeyMask, colorKeyMode, srcFormat, srcType, b, 0, 0, (int32_t)row,
			                                destFormat, destType, destAddress, destX, destY, destStride, syncObject, syncFlags, notification);
			if (*rc < 0) S.err2++;
			sceGxmTransferFinish();
		}
		vglFree(raw);
		uint32_t us = (uint32_t)(sceKernelGetProcessTimeWide() - t0);
		S.staged++; S.staged_kib += bytes >> 10; S.staged_us += us; if (us > S.staged_max_us) S.staged_max_us = us;
		if (pool >= 0 && pool < 4) S.pool_n[pool]++;
		*how = 1;
		if (S.staged <= 8 && S.logged < K143_LOG_MAX) {
			S.logged++;
			say("K143 xfer staged #%u (vitaGL frame %u): GL texture %u, %ux%u texels %s, %u KiB, source %p (+%u past 16) -> an aligned block from vitaGL's %s pool, rc 0x%08x, %.2f ms%s",
			    (unsigned)S.staged, (unsigned)vgl_framecount, (unsigned)gl_name_now(), (unsigned)width, (unsigned)height, fmt_name(srcFormat), (unsigned)(bytes >> 10), srcAddress,
			    (unsigned)((uintptr_t)srcAddress & 15u), pool_name(pool), (unsigned)*rc, us / 1000.0,
			    S.staged == 8 ? " (the first 8 are logged; the 'vgl xfer' line counts them all)" : "");
		}
		if (*rc < 0) {   /* (a) the unit refused the aligned block too: the CPU writes the same layout (vitaGL's upload shape) */
			S.staged_ref++;
			if (cpu_ok) { cpu_write(s, srcStride, width, height, tb, srcFormat, srcAddress, destAddress, sceKernelGetProcessTimeWide(), 1); S.staged_ref_cpu++; *rc = 0; *how = 3; }
		}
		return 1;
	}
	S.staged_fail++;
	/* no GPU block: the CPU writes the copy in the layout the transfer gives -- only for vitaGL's upload shape */
	if (cpu_ok) { cpu_write(s, srcStride, width, height, tb, srcFormat, srcAddress, destAddress, t0, 0); *rc0 = *rc = 0; *how = 2; return 1; }
	return 0;
}

int __wrap_sceGxmTransferCopy(uint32_t width, uint32_t height, uint32_t colorKeyValue, uint32_t colorKeyMask, SceGxmTransferColorKeyMode colorKeyMode,
                              SceGxmTransferFormat srcFormat, SceGxmTransferType srcType, const void *srcAddress, uint32_t srcX, uint32_t srcY, int32_t srcStride,
                              SceGxmTransferFormat destFormat, SceGxmTransferType destType, void *destAddress, uint32_t destX, uint32_t destY, int32_t destStride,
                              SceGxmSyncObject *syncObject, uint32_t syncFlags, const SceGxmNotification *notification)
{
	/* kit 14.3 (4): the alignment rule of the source's format (and of the destination: counted only) */
	const uint32_t rule = src_rule(srcFormat);
	const int mis = rule && ((uintptr_t)srcAddress & (rule - 1u));
	if (mis) S.mis_rule++;
	if (rule && ((uintptr_t)destAddress & (rule - 1u))) S.dst_mis++;
	int rc = 0, rc0 = 0, how = 0;
	if (mis && g_align && !stage_copy(&rc0, &rc, &how, width, height, colorKeyValue, colorKeyMask, colorKeyMode, srcFormat, srcType, srcAddress, srcX, srcY, srcStride,
	                                  destFormat, destType, destAddress, destX, destY, destStride, syncObject, syncFlags, notification))
		S.nostage++;
	if (!how)
		rc0 = rc = __real_sceGxmTransferCopy(width, height, colorKeyValue, colorKeyMask, colorKeyMode, srcFormat, srcType, srcAddress, srcX, srcY, srcStride,
		                                     destFormat, destType, destAddress, destX, destY, destStride, syncObject, syncFlags, notification);
	uint32_t kib = (uint32_t)(((uint64_t)width * height * texel_bytes(srcFormat)) >> 10);
	S.n++; S.kib += kib; S.frame_n++; S.frame_kib += kib;
	if ((uintptr_t)srcAddress & 15u) S.misaligned++;
	uint32_t gl = 0;
	if (rc0 < 0) {
		gl = dxt_blocks(srcFormat) ? gl_name_now() : 0;
		if (S.err < 4) { g_errs[S.err].w = width; g_errs[S.err].h = height; g_errs[S.err].fmt = (uint32_t)srcFormat; g_errs[S.err].rc = (uint32_t)rc0;
		                 g_errs[S.err].frame = vgl_framecount; g_errs[S.err].src = (uintptr_t)srcAddress; g_errs[S.err].dst = (uintptr_t)destAddress; g_errs[S.err].gl = gl; }
		if (!S.err) S.first_err_frame = vgl_framecount;
		S.err++; S.last_rc = (uint32_t)rc0;
	}
	if (how) { /* (staged: finished and retried inside; the CPU path made no transfer) */ }
	else if (g_fence && !dxt_blocks(srcFormat)) S.unfenced++;   /* (glReadPixels finishes its own; the K7 probe measures the unit's queue as in kit 14.1) */
	else if (g_fence) {
		SceUInt64 t0 = sceKernelGetProcessTimeWide();
		sceGxmTransferFinish();
		if (rc < 0) {   /* the same call again once the queue is empty (counted; a second refusal is returned as vitaGL would have seen it) */
			S.retried++;
			rc = __real_sceGxmTransferCopy(width, height, colorKeyValue, colorKeyMask, colorKeyMode, srcFormat, srcType, srcAddress, srcX, srcY, srcStride,
			                               destFormat, destType, destAddress, destX, destY, destStride, syncObject, syncFlags, notification);
			if (rc < 0) S.err2++;
			sceGxmTransferFinish();
		}
		uint32_t us = (uint32_t)(sceKernelGetProcessTimeWide() - t0);
		S.fence_us += us; S.fenced++; if (us > S.fence_max_us) S.fence_max_us = us;
	}
	/* kit 14.3: every refusal, at once, with the GL texture being created and its size, and how it ended (vitaGL ignores the rc) */
	if (rc0 < 0 && S.logged < K143_LOG_MAX) {
		S.logged++;
		say("K143 xfer REFUSED #%u (vitaGL frame %u): rc 0x%08x, GL texture %u, %ux%u texels %s = %u KiB, source %p (+%u past 16; its rule %u), destination %p%s; %s",
		    (unsigned)S.err, (unsigned)vgl_framecount, (unsigned)rc0, (unsigned)gl, (unsigned)width, (unsigned)height, fmt_name(srcFormat), (unsigned)kib, srcAddress,
		    (unsigned)((uintptr_t)srcAddress & 15u), (unsigned)rule, destAddress,
		    how == 1 || how == 3 ? " -- made from the aligned block" : mis ? (g_align ? " -- NOT moved (no GPU block and not vitaGL's upload shape)" : " -- not moved (SHEPHERD_K143_XFERALIGN=0)") : " -- its source meets the rule",
		    how == 3 ? "the unit refused it again: written on the CPU instead in vitaGL's swizzle order (the texture is exact; the unit does not take these blocks: report it)"
		    : rc >= 0 ? "the retry took it" : rc != rc0 || how || g_fence ? "STILL REFUSED: the texture keeps what its memory held" : "not retried (the fence is off): the texture keeps what its memory held");
	}
	return rc;
}

/* the collector's priority now (-1: not readable) */
static int gc_prio_now(SceKernelThreadInfo *ti)
{
	memset(ti, 0, sizeof *ti);
	ti->size = sizeof *ti;
	return gc_thread > 0 && sceKernelGetThreadInfo(gc_thread, ti) >= 0 ? ti->currentPriority : -1;
}

void __wrap_vglSwapBuffers(GLboolean has_commondialog);
void __wrap_vglSwapBuffers(GLboolean has_commondialog)
{
	/* the frame that ends here: its data pool slice, its transfers, its purge entries, the collector's pending rounds (reads only) */
	uint32_t idx = vgl_circular_idx;
	if (idx < 6 && circular_data_pool[idx]) {
		uintptr_t b = (uintptr_t)circular_data_pool[idx], p = (uintptr_t)circular_data_pool_ptr[idx], l = (uintptr_t)circular_data_pool_limit[idx];
		uint32_t cap = (uint32_t)((l - b) >> 10), used = (uint32_t)((p - b) >> 10);
		S.pool_cap_kib = cap;
		if (used > S.pool_max_kib) S.pool_max_kib = used;
		if (p > l) { S.over_frames++; uint32_t o = (uint32_t)((p - l) >> 10); if (o > S.over_max_kib) { S.over_max_kib = o; S.over_max_swap = S.swaps; } }
	}
	if (S.frame_n > S.max_frame_n) S.max_frame_n = S.frame_n;
	if (S.frame_kib > S.max_frame_kib) S.max_frame_kib = S.frame_kib;
	S.frame_n = S.frame_kib = 0;
	uint32_t pe = frame_elem_purge_idx;
	if (pe > S.purge_max) { S.purge_max = pe; S.purge_max_swap = S.swaps; }
	SceKernelSemaInfo si;
	memset(&si, 0, sizeof si);
	si.size = sizeof si;
	if (gc_mutex[1] > 0 && sceKernelGetSemaInfo(gc_mutex[1], &si) >= 0 && si.currentCount >= 0 && si.currentCount <= 4) {
		uint32_t pend = 4u - (uint32_t)si.currentCount;
		S.pend_hist[pend]++;
		if (pend > S.pend_max) { S.pend_max = pend; S.pend_max_swap = S.swaps; }
	}
	__real_vglSwapBuffers(has_commondialog);
	S.swaps++;
	if (!g_prio_done && gc_thread > 0) {
		/* (3) once, at the first swap (vglInit made the thread): its priority read (logged: what a held-up collector competes with) and, with
		 * SHEPHERD_K142_GCPRIO=1 only, moved to 158 -- above Mono's sgen worker (159) on the same core (USER_2); sceAudioOut's thread (64) still first. */
		g_prio_done = 1;
		SceKernelThreadInfo ti;
		int before = gc_prio_now(&ti), rc = 0;
		g_prio_before = before;
		if (g_gcprio) rc = sceKernelChangeThreadPriority(gc_thread, 158);
		int after = gc_prio_now(&ti);
		say("K142 pics: vitaGL's collector (thread 0x%08x, cpu mask 0x%x) priority %d -> %d%s", (unsigned)gc_thread, (unsigned)ti.currentCpuAffinityMask, before, after,
		    g_gcprio ? (rc < 0 ? " (REFUSED: the kernel's answer below)" : " (SHEPHERD_K142_GCPRIO=1)") : " (left as vitaGL made it; SHEPHERD_K142_GCPRIO=1 = 158)");
		if (rc < 0) say("K142 pics: sceKernelChangeThreadPriority (vitaGL's collector, 158) = 0x%08x", (unsigned)rc);
	}
	if (g_gcwait && gc_mutex[1] > 0) {   /* every round signalled so far finished (4 free slots), then the slots given back as they were */
		SceUInt64 t0 = sceKernelGetProcessTimeWide();
		SceUInt to = 1000000;
		if (sceKernelWaitSema(gc_mutex[1], 4, &to) >= 0) sceKernelSignalSema(gc_mutex[1], 4);
		else S.gc_timeouts++;
		uint32_t us = (uint32_t)(sceKernelGetProcessTimeWide() - t0);
		S.gc_us += us; S.gc_waits++; if (us > S.gc_max_us) S.gc_max_us = us;
	}
}

/* host.c gl_pools_line, three parts: 0 = "CP<n> vgl xfer: ..." (the transfers, the fence), 1 = "CP<n> vgl swaps: ..." (per frame: the data pool, the
 * purge list, the collector, the GC wait), 2 = "CP<n> vgl xfer refusals: ..." (empty without one). Returns the length (0: nothing to log). */
int shepherd_k142_pics_line(char *out, unsigned n, int part);
int shepherd_k142_pics_line(char *out, unsigned n, int part)
{
	int o = 0;
	out[0] = 0;
	if (part == 0)
		o = snprintf(out, n, "%u GPU transfers (%.1f MiB; source not 16-byte aligned %u; refused %u, retried %u, still refused %u); most in one frame %u (%u KiB); "
		             "fence %s (%u DXT uploads fenced, %.1f ms in all, max %.2f ms; %u other transfers not fenced); kit 14.3 aligned sources %s: %u sources broke their format's rule "
		             "(RAW128 16, RAW64 8; destinations %u), %u copied to an aligned GPU block first (%.1f MiB, %.1f ms, max %.2f ms; from VRAM/RAM/PHYCONT/CDLG %u/%u/%u/%u; "
		             "the unit refused %u of them: CPU %u), %u written on the CPU (%.1f MiB, %.1f ms, max %.2f ms; %u into newlib; no GPU block/refused/=cpu/collector busy %u/%u/%u/%u), "
		             "%u not moved; collector waits %u (%.1f ms, max %.2f ms, %u over 100 ms); cached pools skipped %u",
		             S.n, S.kib / 1024.0, S.misaligned, S.err, S.retried, S.err2,
		             S.max_frame_n, S.max_frame_kib, g_fence ? "ON" : "off", S.fenced, S.fence_us / 1000.0, S.fence_max_us / 1000.0, S.unfenced,
		             g_align == 1 ? "ON" : g_align == 2 ? "=cpu (the CPU write only)" : "off (SHEPHERD_K143_XFERALIGN=0)", S.mis_rule, S.dst_mis, S.staged,
		             S.staged_kib / 1024.0, S.staged_us / 1000.0, S.staged_max_us / 1000.0, S.pool_n[0], S.pool_n[1], S.pool_n[2], S.pool_n[3], S.staged_ref, S.staged_ref_cpu,
		             S.cpu, S.cpu_kib / 1024.0, S.cpu_us / 1000.0, S.cpu_max_us / 1000.0, S.cpu_dst_newlib, S.cpu_why[0], S.cpu_why[1], S.cpu_why[2], S.cpu_why[3], S.nostage,
		             S.quiet_waits, S.quiet_us / 1000.0, S.quiet_max_us / 1000.0, S.quiet_timeouts, S.pool_cached_skips);
	else if (part == 1)
		o = snprintf(out, n, "%u swaps; vitaGL's data pool slice %u KiB a frame, most used %u KiB, overflowed in %u frames (max %u KiB over, at swap %u); purge entries in a frame max %u "
		             "(swap %u); its collector's rounds pending at a swap max %u (swap %u; swaps with 0/1/2/3/4 pending: %u/%u/%u/%u/%u); GC wait %s (%u waits, %.1f ms in all, max %.2f ms, %u timeouts)",
		             S.swaps, S.pool_cap_kib, S.pool_max_kib, S.over_frames, S.over_max_kib, S.over_max_swap, S.purge_max, S.purge_max_swap, S.pend_max, S.pend_max_swap,
		             S.pend_hist[0], S.pend_hist[1], S.pend_hist[2], S.pend_hist[3], S.pend_hist[4], g_gcwait ? "ON" : "off", S.gc_waits, S.gc_us / 1000.0, S.gc_max_us / 1000.0, S.gc_timeouts);
	else if (part == 2)
		for (uint32_t i = 0; i < S.err && i < 4 && o >= 0 && (unsigned)o < n; i++)
			o += snprintf(out + o, n - (unsigned)o, "%srefusal %u (vitaGL frame %u): rc 0x%08x, %ux%u texels fmt 0x%08x, src %p dst %p, GL texture %u", i ? "; " : "", i + 1, (unsigned)g_errs[i].frame,
			              (unsigned)g_errs[i].rc, (unsigned)g_errs[i].w, (unsigned)g_errs[i].h, (unsigned)g_errs[i].fmt, (void *)g_errs[i].src, (void *)g_errs[i].dst, (unsigned)g_errs[i].gl);
	return o > 0 ? o : 0;
}

/* ---------------------------------------------------------------- the engine's self-test helpers (Render/K142Pics.cs; GL-thread calls:
 * the engine makes them with its render thread idle, SHEPHERD_MT_RENDER=1 included) */
/* the self-test's load on USER_2 (shepgl_k142_set 11): one thread pinned to vitaGL's collector core at the priority of Mono's sgen worker (159,
 * the device's PIN line), spinning until stopped or its time is up -- the stand-in for a concurrent mark that holds the collector up (its
 * rounds pile up behind it, up to 4, then run back to back when it ends). Test only. */
static volatile int g_load_stop;
static volatile uint32_t g_load_ran_ms;
static SceUID g_load_t = -1;
static int g_load_rc;
static int load_body(SceSize argc, void *argv)
{
	uint32_t ms = argc >= sizeof(uint32_t) ? *(const uint32_t *)argv : 0;
	SceUInt64 t0 = sceKernelGetProcessTimeWide();
	while (!g_load_stop && sceKernelGetProcessTimeWide() - t0 < (SceUInt64)ms * 1000u)
		for (volatile int i = 0; i < 2000; i++) { }
	g_load_ran_ms = (uint32_t)((sceKernelGetProcessTimeWide() - t0) / 1000u);
	return 0;
}
static void load_end(void)
{
	if (g_load_t < 0) return;
	g_load_stop = 1;
	sceKernelWaitThreadEnd(g_load_t, NULL, NULL);
	sceKernelDeleteThread(g_load_t);
	g_load_t = -1;
}
static void load_begin(uint32_t ms)
{
	load_end();
	g_load_stop = 0; g_load_ran_ms = 0;
	SceUID t = sceKernelCreateThread("shepherd-k142-load", load_body, 159, 0x1000, 0, 0x40000 /* USER_2 */, NULL);
	g_load_rc = t < 0 ? t : 1;
	if (t < 0) return;
	g_load_t = t;
	sceKernelStartThread(t, sizeof ms, &ms);
}
/* the collector's priority for an arm: 0 = vitaGL's own (as it was before the first swap), 1 = 158, -1 = the env's (158 with GCPRIO=1) */
static void prio_arm(int v)
{
	if (!g_prio_done || gc_thread <= 0 || g_prio_before < 0) return;
	int want = v < 0 ? (g_gcprio ? 158 : g_prio_before) : v ? 158 : g_prio_before;
	SceKernelThreadInfo ti;
	if (gc_prio_now(&ti) != want) sceKernelChangeThreadPriority(gc_thread, want);
}

/* what: 0 transfers, 1 refused, 2 still refused, 3 misaligned sources, 4 swaps, 5 frames with a pool overflow, 6 rounds pending max,
 * 7 GC wait timeouts, 8 the fence on now, 9 the GC wait on now, 10 the env's fence, 11 the env's GC wait, 12 vitaGL frame, 13 pool slice KiB,
 * 14 the collector's priority now, 15 the env's collector priority arm, 16 the collector's priority before the first swap, 17 the last load's
 * run time in ms (after it ended), 18 the last load's start (1 started, < 0 the kernel's refusal), 19 DXT uploads fenced, 20 the fence's time
 * in all (ms), 21 the fence's longest wait (us); kit 14.3: 22 staged, 23 CPU-written, 24 misaligned by the rule, 25 not moved, 26 the staging on
 * now, 27 the env's staging */
int shepgl_k142_get(int what);
int shepgl_k142_get(int what)
{
	SceKernelThreadInfo ti;
	switch (what) {
	case 0: return (int)S.n; case 1: return (int)S.err; case 2: return (int)S.err2; case 3: return (int)S.misaligned; case 4: return (int)S.swaps;
	case 5: return (int)S.over_frames; case 6: return (int)S.pend_max; case 7: return (int)S.gc_timeouts; case 8: return g_fence; case 9: return g_gcwait;
	case 10: return g_env_fence; case 11: return g_env_gcwait; case 12: return (int)vgl_framecount; case 13: return (int)S.pool_cap_kib;
	case 14: return gc_prio_now(&ti); case 15: return g_gcprio; case 16: return g_prio_before; case 17: return (int)g_load_ran_ms; case 18: return g_load_rc;
	case 19: return (int)S.fenced; case 20: return (int)(S.fence_us / 1000u); case 21: return (int)S.fence_max_us;
	/* kit 14.3 (4): 22 copies staged through an aligned GPU block, 23 written on the CPU, 24 sources that broke their format's rule, 25 not moved,
	 * 26 the staging now (0 off, 1 on, 2 the CPU write only), 27 the env's staging */
	case 22: return (int)S.staged; case 23: return (int)S.cpu; case 24: return (int)S.mis_rule; case 25: return (int)S.nostage;
	case 26: return g_align; case 27: return g_env_align;
	default: return -1;
	}
}
/* the self-test's arms (test only; logged by the engine): what 8 = the fence, 9 = the GC wait, 10 = the collector's priority (value -1 = back to
 * the env's setting, 0 = off, 1 = on); 11 = the USER_2 load (value = its time in ms; 0 = stop it now and wait for it); 12 (kit 14.3) = the
 * staging of misaligned sources (-1 = the env's, 0 = off, 1 = on, 2 = the CPU write only) */
void shepgl_k142_set(int what, int value);
void shepgl_k142_set(int what, int value)
{
	if (what == 8) g_fence = value < 0 ? g_env_fence : value != 0;
	else if (what == 9) g_gcwait = value < 0 ? g_env_gcwait : value != 0;
	else if (what == 10) prio_arm(value);
	else if (what == 12) g_align = value < 0 ? g_env_align : value == 2 ? 2 : value != 0;   /* kit 14.3: the staging of misaligned sources (test arms; 2 = the CPU write only) */
	else if (what == 11) { if (value > 0) load_begin((uint32_t)value); else load_end(); }
}

/* a GL texture's own memory: its pointer (vglGetTexDataPointer), vitaGL's pool (0 VRAM, 1 RAM, 2 PHYCONT, 3 CDLG, 4 newlib, -1 none) and
 * the block's usable size; the binding of the active unit restored */
int shepgl_k142_texinfo(GLuint name, uint32_t *out);
int shepgl_k142_texinfo(GLuint name, uint32_t *out)
{
	out[0] = out[1] = 0;
	GLint old = 0;
	glGetIntegerv(GL_TEXTURE_BINDING_2D, &old);
	glBindTexture(GL_TEXTURE_2D, name);
	void *p = vglGetTexDataPointer(GL_TEXTURE_2D);
	glBindTexture(GL_TEXTURE_2D, (GLuint)old);
	if (!p) return -1;
	out[0] = (uint32_t)(uintptr_t)p;
	out[1] = (uint32_t)vgl_malloc_usable_size(p);
	int t = vgl_mem_get_type_by_addr(p);
	return t >= 0 && t <= 4 ? t : -1;
}

/* a 32-bit hash of len bytes (word steps; the tail byte by byte) -- the same function as K142Pics.Hash */
static uint32_t hash_bytes(uint32_t h, const uint8_t *p, uint32_t len)
{
	uint32_t i = 0;
	if (!((uintptr_t)p & 3u))
		for (; i + 4 <= len; i += 4) { uint32_t w = *(const uint32_t *)(p + i); h = (h ^ w) * 0x01000193u; h ^= h >> 15; }
	else
		for (; i + 4 <= len; i += 4) { uint32_t w = (uint32_t)p[i] | ((uint32_t)p[i + 1] << 8) | ((uint32_t)p[i + 2] << 16) | ((uint32_t)p[i + 3] << 24); h = (h ^ w) * 0x01000193u; h ^= h >> 15; }
	for (; i < len; i++) { h = (h ^ p[i]) * 0x01000193u; h ^= h >> 15; }
	return h;
}
uint32_t shepgl_k142_hash(const void *p, uint32_t len);
uint32_t shepgl_k142_hash(const void *p, uint32_t len) { return p ? hash_bytes(0x811C9DC5u, (const uint8_t *)p, len) : 0; }

/* the layout model: a power-of-two texture of wb x hb blocks (bb bytes each) in vitaGL's swizzled order -- in squares of m = min(wb, hb) blocks laid
 * along the longer side, inside each square Morton order with y in the low bit (texture_swizzler.o SwizzleTexData64Bpp / 128Bpp; the kit #7
 * probe: the transfer unit's swizzle = that order for 512 x 512 RGBA8). The block at swizzled position i comes from source block (x, y). */
static uint32_t compact_odd(uint32_t v) { v &= 0x55555555u; v = (v | (v >> 1)) & 0x33333333u; v = (v | (v >> 2)) & 0x0F0F0F0Fu; v = (v | (v >> 4)) & 0x00FF00FFu; v = (v | (v >> 8)) & 0x0000FFFFu; return v; }
static int pot(uint32_t v) { return v && !(v & (v - 1)); }
static void model_xy(uint32_t i, uint32_t wb, uint32_t hb, uint32_t *x, uint32_t *y)
{
	uint32_t m = wb < hb ? wb : hb, sq = m * m, tile = i / sq, r = i % sq;
	uint32_t yy = compact_odd(r), xx = compact_odd(r >> 1);
	if (wb >= hb) { *x = tile * m + xx; *y = yy; } else { *x = xx; *y = tile * m + yy; }
}
/* the hash the texture's memory must have under the model (the source's blocks in swizzled order), without making the copy */
uint32_t shepgl_k142_expect(const void *src, uint32_t wb, uint32_t hb, uint32_t bb);
uint32_t shepgl_k142_expect(const void *src, uint32_t wb, uint32_t hb, uint32_t bb)
{
	if (!src || !pot(wb) || !pot(hb) || !bb) return 0;
	uint32_t h = 0x811C9DC5u, n = wb * hb;
	const uint8_t *s = (const uint8_t *)src;
	for (uint32_t i = 0; i < n; i++) { uint32_t x, y; model_xy(i, wb, hb, &x, &y); h = hash_bytes(h, s + ((size_t)y * wb + x) * bb, bb); }
	return h;
}
/* block by block: out[0] blocks that differ from the model, out[1] of them all-zero in memory, out[2] the first differing swizzled index,
 * out[3] blocks equal to the source's LINEAR block at the same offset (a copy that was not swizzled); returns out[0] */
int shepgl_k142_compare(const void *src, const void *mem, uint32_t wb, uint32_t hb, uint32_t bb, uint32_t *out);
int shepgl_k142_compare(const void *src, const void *mem, uint32_t wb, uint32_t hb, uint32_t bb, uint32_t *out)
{
	out[0] = out[1] = out[3] = 0; out[2] = 0xFFFFFFFFu;
	if (!src || !mem || !pot(wb) || !pot(hb) || !bb || bb > 16) return -1;
	const uint8_t *s = (const uint8_t *)src, *m = (const uint8_t *)mem;
	static const uint8_t zero[16];
	uint32_t n = wb * hb;
	for (uint32_t i = 0; i < n; i++) {
		uint32_t x, y; model_xy(i, wb, hb, &x, &y);
		const uint8_t *g = m + (size_t)i * bb;
		if (!memcmp(g, s + ((size_t)y * wb + x) * bb, bb)) continue;
		if (!out[0]) out[2] = i;
		out[0]++;
		if (!memcmp(g, zero, bb)) out[1]++;
		if (!memcmp(g, s + (size_t)i * bb, bb)) out[3]++;
	}
	return (int)out[0];
}

/* the pools filled (vglAlloc in 1 MiB, then 64 KiB, then 4 KiB steps) until each of VRAM, RAM, PHYCONT, CDLG has under keep_kib free: the
 * next GPU allocations go to newlib (the spill). Returns KiB taken; shepgl_k142_unfill gives everything back. */
#define K142_FILL_MAX 2048
static void *g_fill[K142_FILL_MAX];
static unsigned g_nfill;
int shepgl_k142_fill(int keep_kib);
int shepgl_k142_fill(int keep_kib)
{
	unsigned taken = 0;
	for (int pool = 0; pool < 4; pool++) {
		static const unsigned steps[3] = { 1024, 64, 4 };
		for (int s = 0; s < 3; s++)
			while (g_nfill < K142_FILL_MAX && vglMemFree((vglMemType)pool) / 1024 > (size_t)keep_kib + steps[s]) {
				void *p = vglAlloc(steps[s] * 1024u, (vglMemType)pool);
				if (!p) break;
				g_fill[g_nfill++] = p; taken += steps[s];
			}
	}
	return (int)taken;
}
void shepgl_k142_unfill(void);
void shepgl_k142_unfill(void) { while (g_nfill) vglFree(g_fill[--g_nfill]); }

/* ---------------------------------------------------------------- probes (shepgl_k142_probe: 1 PASS, 0 FAIL / a finding, 2 measured (no verdict), -1 not run) */
static void fill_pattern(uint8_t *p, uint32_t n, uint32_t seed) { for (uint32_t i = 0; i < n; i += 4) { uint32_t v = (i * 2654435761u) ^ seed; v ^= v >> 13; memcpy(p + i, &v, 4); } }

/* 1: a MEASUREMENT, no verdict: how long after it is queued (right after a GPU-busy frame) a transfer has written its last block, and whether it
 *    read its source before the CPU overwrote it microseconds later. Any asynchronous copy queued behind GPU work reads an overwritten source,
 *    so that part decides nothing about vitaGL; the latency is the information: vitaGL reuses a data pool slice 3 swaps after it was filled and
 *    frees an overflow block 3 collector rounds after (sooner only when held-up rounds collapse) -- a latency well under a frame leaves no window.
 * 2: sources at 4 / 8 / 12 bytes past a 16-byte boundary (vitaGL's data pool hands out unaligned addresses): refused, or a wrong copy? */
static int probe_transfer(int what, char *out, unsigned cap)
{
	const uint32_t wb = 256, hb = 256, bb = 16, bytes = wb * hb * bb;   /* 1 MiB: a 1024 x 1024 DXT5 */
	uint8_t *src = (uint8_t *)vglAlloc(bytes + 64, VGL_MEM_RAM), *dst = (uint8_t *)vglAlloc(bytes + 64, VGL_MEM_VRAM);
	if (!src) src = (uint8_t *)vglAlloc(bytes + 64, VGL_MEM_SLOW);
	if (!src || !dst) { snprintf(out, cap, "no buffers (src %p, dst %p): not run", (void *)src, (void *)dst); if (src) vglFree(src); if (dst) vglFree(dst); return -1; }
	uint8_t *s16 = (uint8_t *)(((uintptr_t)src + 15) & ~(uintptr_t)15), *d16 = (uint8_t *)(((uintptr_t)dst + 15) & ~(uintptr_t)15);
	uint8_t *ref = (uint8_t *)malloc(bytes);
	int ok = 1; unsigned o = 0;
	if (!ref) { snprintf(out, cap, "no reference buffer: not run"); vglFree(src); vglFree(dst); return -1; }
	if (what == 1) {
		sceGxmTransferFinish();
		fill_pattern(s16, bytes, 0xA5A5A5A5u); memcpy(ref, s16, bytes);
		memset(d16, 0, bytes);
		SceUInt64 t0 = sceKernelGetProcessTimeWide();
		int rc = __real_sceGxmTransferCopy(wb, hb, 0, 0, SCE_GXM_TRANSFER_COLORKEY_NONE, (SceGxmTransferFormat)0x00130000u, SCE_GXM_TRANSFER_LINEAR, s16, 0, 0, (int32_t)(wb * bb),
		                                   (SceGxmTransferFormat)0x00130000u, SCE_GXM_TRANSFER_SWIZZLED, d16, 0, 0, (int32_t)(wb * bb), NULL, 0, NULL);
		SceUInt64 t1 = sceKernelGetProcessTimeWide();
		fill_pattern(s16, bytes, 0x5A5A5A5Au);   /* the CPU reuses the source at once */
		SceUInt64 t2 = sceKernelGetProcessTimeWide();
		/* the last swizzled block is the copy's last write: poll it (CPU reads of video memory) up to 200 ms */
		uint32_t x, y; model_xy(wb * hb - 1, wb, hb, &x, &y);
		const uint8_t *last = d16 + (size_t)(wb * hb - 1) * bb;
		SceUInt64 seen = 0;
		while (sceKernelGetProcessTimeWide() - t0 < 200000) { if (memcmp(last, ref + ((size_t)y * wb + x) * bb, bb) == 0) { seen = sceKernelGetProcessTimeWide(); break; } }
		sceGxmTransferFinish();
		SceUInt64 t3 = sceKernelGetProcessTimeWide();
		uint32_t c[4], c2[4]; shepgl_k142_compare(ref, d16, wb, hb, bb, c);
		uint8_t *now = (uint8_t *)malloc(bytes);
		if (now) { memcpy(now, s16, bytes); shepgl_k142_compare(now, d16, wb, hb, bb, c2); free(now); } else c2[0] = 0xFFFFFFFFu;
		ok = rc < 0 ? 0 : 2;   /* (a refused transfer is a finding; otherwise a measurement) */
		if (seen) o += (unsigned)snprintf(out + o, cap - o, "the last block in place %.3f ms after the queue; ", (seen - t0) / 1000.0);
		else o += (unsigned)snprintf(out + o, cap - o, "the last block NOT in place within 200 ms of the queue; ");
		o += (unsigned)snprintf(out + o, cap - o, "transfer queued (rc 0x%08x) in %.3f ms, the source overwritten %.3f ms later, finish after %.3f ms: "
		                        "%u of %u blocks differ from the bytes it was queued with (%u all-zero), %u from the overwritten bytes (%s; expected of any queued copy, not a vitaGL verdict)",
		                        (unsigned)rc, (t1 - t0) / 1000.0, (t2 - t1) / 1000.0, (t3 - t0) / 1000.0,
		                        (unsigned)c[0], (unsigned)(wb * hb), (unsigned)c[1], (unsigned)c2[0],
		                        c[0] == 0 ? "it read its source before the overwrite" : c2[0] == 0 ? "it read the overwritten source" : "part before, part after the overwrite");
	} else {
		static const unsigned offs[4] = { 0, 4, 8, 12 };
		for (int k = 0; k < 4; k++) {
			uint8_t *s = s16 + offs[k];
			sceGxmTransferFinish();
			fill_pattern(s, bytes, 0x1234567u * (k + 1)); memcpy(ref, s, bytes); memset(d16, 0, bytes);
			int rc = __real_sceGxmTransferCopy(wb, hb, 0, 0, SCE_GXM_TRANSFER_COLORKEY_NONE, (SceGxmTransferFormat)0x00130000u, SCE_GXM_TRANSFER_LINEAR, s, 0, 0, (int32_t)(wb * bb),
			                                   (SceGxmTransferFormat)0x00130000u, SCE_GXM_TRANSFER_SWIZZLED, d16, 0, 0, (int32_t)(wb * bb), NULL, 0, NULL);
			sceGxmTransferFinish();
			uint32_t c[4]; shepgl_k142_compare(ref, d16, wb, hb, bb, c);
			if (offs[k] == 0 && (rc < 0 || c[0])) ok = 0;   /* (the aligned case must be exact: the layout model's own check) */
			o += (unsigned)snprintf(out + o, cap - o, "%ssource +%u: rc 0x%08x, %u of %u blocks differ from the model (%u all-zero, %u unswizzled)", k ? "; " : "", offs[k], (unsigned)rc,
			                        (unsigned)c[0], (unsigned)(wb * hb), (unsigned)c[1], (unsigned)c[3]);
			if (o >= cap) break;
		}
	}
	free(ref); vglFree(src); vglFree(dst);
	return ok;
}

/* 3: is sceClibMspace safe across threads (vitaGL's collector frees on its own thread while the GL thread allocates, no lock in vitaGL)?
 *    Two threads -- one on vitaGL's collector core (USER_2), one here -- allocate, fill, check and free blocks of one mspace (the mspace calls
 *    themselves unlocked, as vitaGL makes them). Two checks: every word of a block carries its own tag (written whole after the malloc, read
 *    whole before the free: another owner's write anywhere in it shows); and every new block is compared, under a lock of the test's own
 *    (around the bookkeeping only, never the mspace call), with every live block of both threads -- two live blocks that overlap are the
 *    finding itself. A PASS is evidence for this run's 40,000 operations only: a rare race can still hide. */
static SceClibMspace g_ms; static volatile int g_ms_bad, g_ms_ops, g_ms_overlap; static volatile unsigned char g_ms_lock;
static struct { uintptr_t a, b; } g_ms_live[2][64];
static void ms_lock(void) { while (__atomic_test_and_set(&g_ms_lock, __ATOMIC_ACQUIRE)) { } }
static void ms_unlock(void) { __atomic_clear(&g_ms_lock, __ATOMIC_RELEASE); }
typedef struct { uint32_t seed; int who; } ms_arg;
static int ms_worker(SceSize argc, void *argv)
{
	ms_arg a = { 1, 0 };
	if (argc >= sizeof a) memcpy(&a, argv, sizeof a);
	uint32_t seed = a.seed; int me = a.who & 1;
	uint32_t *live[64], sz[64], tag[64];   /* sz in 4-byte words */
	memset(live, 0, sizeof live);
	for (int it = 0; it < 20000; it++) {
		seed = seed * 1103515245u + 12345u;
		int k = (int)((seed >> 8) & 63);
		if (live[k]) {
			const uint32_t *b = live[k];
			for (uint32_t i = 0; i < sz[k]; i++) if (b[i] != (tag[k] ^ (i * 0x9E3779B1u))) { __atomic_fetch_add(&g_ms_bad, 1, __ATOMIC_RELAXED); break; }
			ms_lock(); g_ms_live[me][k].a = g_ms_live[me][k].b = 0; ms_unlock();
			sceClibMspaceFree(g_ms, live[k]); live[k] = NULL;
		} else {
			sz[k] = 4 + ((seed >> 12) & 0xFFF); tag[k] = seed ^ ((uint32_t)me << 31);   /* 16 B .. 16 KiB */
			uint32_t *b = (uint32_t *)sceClibMspaceMalloc(g_ms, sz[k] * 4u);
			if (b) {
				uintptr_t lo = (uintptr_t)b, hi = lo + sz[k] * 4u;
				ms_lock();
				for (int t = 0; t < 2; t++) for (int j = 0; j < 64; j++) if (g_ms_live[t][j].b && lo < g_ms_live[t][j].b && g_ms_live[t][j].a < hi) g_ms_overlap++;
				g_ms_live[me][k].a = lo; g_ms_live[me][k].b = hi;
				ms_unlock();
				for (uint32_t i = 0; i < sz[k]; i++) b[i] = tag[k] ^ (i * 0x9E3779B1u);
				live[k] = b;
			}
		}
		__atomic_fetch_add(&g_ms_ops, 1, __ATOMIC_RELAXED);
	}
	for (int k = 0; k < 64; k++) if (live[k]) { ms_lock(); g_ms_live[me][k].a = g_ms_live[me][k].b = 0; ms_unlock(); sceClibMspaceFree(g_ms, live[k]); }
	return 0;
}
static int probe_mspace(char *out, unsigned cap)
{
	const SceSize sz = 4u << 20;
	SceUID b = sceKernelAllocMemBlock("shepherd-k142-mspace", SCE_KERNEL_MEMBLOCK_TYPE_USER_RW, sz, NULL);
	void *base = NULL;
	if (b < 0 || sceKernelGetMemBlockBase(b, &base) < 0 || !(g_ms = sceClibMspaceCreate(base, sz))) {
		snprintf(out, cap, "no 4 MiB block (0x%08x) or mspace: not run", (unsigned)b);
		if (b >= 0) sceKernelFreeMemBlock(b);
		return -1;
	}
	g_ms_bad = 0; g_ms_ops = 0; g_ms_overlap = 0; g_ms_lock = 0; memset(g_ms_live, 0, sizeof g_ms_live);
	ms_arg s1 = { 7, 1 }, s2 = { 99991, 0 };
	SceUID t = sceKernelCreateThread("shepherd-k142-ms", ms_worker, 0x10000100, 0x4000, 0, 0x40000 /* USER_2 */, NULL);
	SceUInt64 t0 = sceKernelGetProcessTimeWide();
	if (t >= 0) sceKernelStartThread(t, sizeof s1, &s1);
	ms_worker(sizeof s2, &s2);
	if (t >= 0) { sceKernelWaitThreadEnd(t, NULL, NULL); sceKernelDeleteThread(t); }
	double ms = (sceKernelGetProcessTimeWide() - t0) / 1000.0;
	int empty = sceClibMspaceIsHeapEmpty(g_ms);
	sceClibMspaceDestroy(g_ms); g_ms = NULL;
	sceKernelFreeMemBlock(b);
	snprintf(out, cap, "two threads (one on USER_2, vitaGL's collector core) x 20000 malloc / fill / check / free on one sceClibMspace in %.1f ms: %d ops, %d blocks found changed "
	         "(every word checked), %d new blocks overlapping a live one, heap empty after: %s%s", ms, g_ms_ops, g_ms_bad, g_ms_overlap, empty ? "yes" : "NO",
	         t < 0 ? " (the second thread was not created: ONE thread only)" : "");
	return t >= 0 && !g_ms_bad && !g_ms_overlap && empty;
}
int shepgl_k142_probe(int what, char *out, int cap);
int shepgl_k142_probe(int what, char *out, int cap)
{
	if (!out || cap <= 0) return -1;
	out[0] = 0;
	if (!g_inited) { snprintf(out, (unsigned)cap, "the host did not start the k142 layer: not run"); return -1; }
	switch (what) {
	case 1: case 2: return probe_transfer(what, out, (unsigned)cap);
	case 3: return probe_mspace(out, (unsigned)cap);
	default: snprintf(out, (unsigned)cap, "no probe %d", what); return -1;
	}
}
