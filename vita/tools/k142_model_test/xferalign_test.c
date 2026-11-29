/* kit 14.3 pics (vita/notes/kit14-3-pics.md): the shipped vita/shepherd/k142_pics.c -- its __wrap_sceGxmTransferCopy -- against a stand-in transfer
 * unit with the device's alignment rule (Mac, clang; nothing of the Vita runs):
 *   - the unit: a source that breaks its format's rule (RAW128 16 bytes, RAW64 8) is REFUSED with 0x805B0005 and writes nothing (DEVICE 14.2:
 *     43 RAW128 copies from sources 8 past 16; RAW64's 8 INFERRED); any other copy LINEAR -> SWIZZLED is written in vitaGL's own swizzle order
 *     (texture_swizzler.o's loop, as model_test.c has it), the layout the device's textures are read in; an arm makes it refuse every copy from a
 *     staging block too (the one device unknown: does the unit take a 16-aligned block of vitaGL's pools?);
 *   - vitaGL's pools (0 VRAM, 1 RAM, 2 PHYCONT, 3 CDLG): vglAlloc hands out blocks from the pools an arm gives room (16-aligned, or 8 past 16 for
 *     the arm that checks the wrapper aligns its own block), each with its pool's memory kind (vitaGL's uncached kinds, DISASSEMBLY; an arm
 *     makes PHYCONT's read CPU-cached), or nothing (the CPU path);
 *   - vitaGL's collector: its semaphore (gc_mutex[1], 4 free slots); an arm keeps a round busy (the wait times out: the CPU path, no vglAlloc);
 *   - the cases: both formats, 1x1 .. 512x512 blocks (a 2048 x 2048 DXT5), sources at +0 / +4 / +8 / +12 past 16, packed and padded source
 *     rows, under every arm below;
 *   - each case: the transfer's answer, the destination block for block against the expected layout, the source untouched, every staging
 *     block freed, the block handed to the unit 16-aligned, the pool it came from (the pool order PHYCONT, RAM, VRAM, CDLG) and the per-pool
 *     counter, the collector's slots given back and waited for BEFORE the staging's vglAlloc, no vglAlloc where none may be made.
 *     OFF must be refused exactly where the rule is broken (the negative control: the destination stays zero there); every ON arm must give
 *     0 refusals returned to vitaGL and the exact destination; one more negative control flips a byte of an ON destination and the check must
 *     see it; a staged copy refused again with a destination the CPU cannot write (not vitaGL's upload shape) must come back refused. */
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <stdint.h>
#define K143_STUB_XFER 1
#include "k142_stubs.h"

/* ---- stand-ins with behaviour ---- */
static uint32_t g_unit_calls, g_unit_refused, g_finish;
static int g_pool_mode;            /* 0 aligned blocks, 1 blocks 8 past 16 */
static unsigned g_pool_room = 1u << 2;   /* the pools with room (bit = vglMemType): PHYCONT only by default */
static unsigned g_live, g_allocs, g_frees, g_alloc_pool[4];
static int g_refuse_staged, g_phycont_cached;
static GLint g_binding = 4242;
static struct { uint8_t *lo, *hi; int pool; } g_blk[8];
static int g_sema = 4, g_gc_busy, g_waits, g_signals, g_waited_since_alloc, g_alloc_without_wait, g_alloc_while_busy;
static void *sceClibMemcpy(void *d, const void *s, SceSize n) { return memcpy(d, s, n); }
static int sceGxmTransferFinish(void) { g_finish++; return 0; }
static void glGetIntegerv(GLenum e, GLint *v) { *v = e == GL_TEXTURE_BINDING_2D ? g_binding : 0; }
static int sceKernelWaitSema(SceUID s, int n, SceUInt *t)
{
	(void)t;
	if (s != gc_mutex[1]) return -1;
	g_waits++;
	if (g_gc_busy || g_sema < n) return (int)0x80028005u;   /* SCE_KERNEL_ERROR_WAIT_TIMEOUT */
	g_sema -= n; g_waited_since_alloc = 1;
	return 0;
}
static int sceKernelSignalSema(SceUID s, int n) { if (s != gc_mutex[1]) return -1; g_signals++; g_sema += n; return 0; }
static void *vglAlloc(uint32_t s, vglMemType t)
{
	if (gc_mutex[1] > 0 && !g_waited_since_alloc) g_alloc_without_wait++;
	if (g_gc_busy) g_alloc_while_busy++;
	if (t < 0 || t > 3 || !(g_pool_room & (1u << t))) return NULL;
	uint8_t *p = (uint8_t *)aligned_alloc(16, ((size_t)s + 16 + 15) & ~(size_t)15);
	if (!p) return NULL;
	g_live++; g_allocs++; g_alloc_pool[t]++;
	uint8_t *r = g_pool_mode == 1 ? (p[0] = 0xA5, p + 8) : p;   /* a block 8 past 16: the wrapper must align its own copy */
	for (int i = 0; i < 8; i++) if (!g_blk[i].lo) { g_blk[i].lo = r; g_blk[i].hi = r + s; g_blk[i].pool = t; break; }
	return r;
}
static void vglFree(void *p)
{
	if (!p) return;
	g_live--; g_frees++; g_waited_since_alloc = 0;
	for (int i = 0; i < 8; i++) if (g_blk[i].lo == p) { g_blk[i].lo = g_blk[i].hi = NULL; break; }
	free(g_pool_mode == 1 ? (uint8_t *)p - 8 : p);
}
static int in_stage_block(const void *a, int *pool) { for (int i = 0; i < 8; i++) if (g_blk[i].lo && (const uint8_t *)a >= g_blk[i].lo && (const uint8_t *)a < g_blk[i].hi) { if (pool) *pool = g_blk[i].pool; return 1; } return 0; }
/* the pools' memory kinds as vitaGL allocates them (DISASSEMBLY, mem_utils.o vgl_mem_init with has_cached_mem 0): VRAM CDRAM, RAM / PHYCONT / CDLG the NC kinds */
static int sceKernelGetMemBlockInfoByAddr(void *b, SceKernelMemBlockInfo *i)
{
	static const unsigned kind[4] = { 0x09408060u, 0x0C208060u, 0x0D808060u, 0x0CA08060u };
	int pool;
	if (!in_stage_block(b, &pool)) return -1;
	i->type = pool == 2 && g_phycont_cached ? 0x0C80D060u : kind[pool];
	return 0;
}

static uint32_t spread(uint32_t v) { v &= 0xFFFF; v = (v ^ (v << 8)) & 0x00FF00FFu; v = (v ^ (v << 4)) & 0x0F0F0F0Fu; v = (v ^ (v << 2)) & 0x33333333u; v = (v ^ (v << 1)) & 0x55555555u; return v; }
/* vitaGL's loop (texture_swizzler.o 0x218-0x45a): the device's swizzled layout */
static void vitagl_swizzle(uint8_t *dst, const uint8_t *src, uint32_t wb, uint32_t hb, uint32_t bb, uint32_t sstride)
{
	uint32_t m = wb < hb ? wb : hb, hi = (uint32_t)-(int32_t)(m * m);
	uint32_t xmask = 0xAAAAAAAAu | hi, ymask = 0x55555555u | hi;
	uint32_t yv = spread(0) & 0x55555555u;
	for (uint32_t y = 0; y < hb; y++) {
		uint32_t xv = (spread(0) << 1) & 0xAAAAAAAAu;
		for (uint32_t x = 0; x < wb; x++) { memcpy(dst + (size_t)(xv + yv) * bb, src + (size_t)y * sstride + (size_t)x * bb, bb); xv = (xv - xmask) & xmask; }
		yv = (yv - ymask) & ymask;
	}
}
static uint32_t g_last_src_mod16; static int g_last_src_pool = -1;
/* the device's transfer unit, as far as this test needs it */
int __real_sceGxmTransferCopy(uint32_t w, uint32_t h, uint32_t ck, uint32_t ckm, SceGxmTransferColorKeyMode ckmode, SceGxmTransferFormat sf, SceGxmTransferType st, const void *src,
                              uint32_t sx, uint32_t sy, int32_t ss, SceGxmTransferFormat df, SceGxmTransferType dt, void *dst, uint32_t dx, uint32_t dy, int32_t ds,
                              SceGxmSyncObject *so, uint32_t sfl, const SceGxmNotification *nt)
{
	(void)ck; (void)ckm; (void)ckmode; (void)so; (void)sfl; (void)nt; (void)ds;
	g_unit_calls++;
	uint32_t bb = (uint32_t)sf == 0x00130000u ? 16 : (uint32_t)sf == 0x00120000u ? 8 : 4;
	g_last_src_mod16 = (uint32_t)((uintptr_t)src & 15u);
	int pool = -1, staged = in_stage_block(src, &pool);
	g_last_src_pool = staged ? pool : -1;
	if (((uint32_t)sf == 0x00130000u && ((uintptr_t)src & 15u)) || ((uint32_t)sf == 0x00120000u && ((uintptr_t)src & 7u))) { g_unit_refused++; return (int)0x805B0005u; }
	if (g_refuse_staged && staged) { g_unit_refused++; return (int)0x805B0005u; }   /* (the arm: the unit does not take these blocks) */
	if (st != SCE_GXM_TRANSFER_LINEAR || dt != SCE_GXM_TRANSFER_SWIZZLED || df != sf || sx || sy || dx || dy) { fprintf(stderr, "unit: unexpected shape\n"); return -1; }
	vitagl_swizzle((uint8_t *)dst, (const uint8_t *)src, w, h, bb, (uint32_t)ss);
	return 0;
}
#include "../../shepherd/k142_pics.c"

static char g_lines[64][512]; static int g_nlines;
static void logl(const char *l)
{
	if (getenv("XFERALIGN_TEST_VERBOSE")) printf("    host: %s\n", l);
	if (g_nlines < 64) snprintf(g_lines[g_nlines++], sizeof g_lines[0], "%s", l);
}
static int lines_with(const char *a, const char *b) { int n = 0; for (int i = 0; i < g_nlines; i++) if (strstr(g_lines[i], a) && (!b || strstr(g_lines[i], b))) n++; return n; }

enum { A_OFF, A_ON, A_ON8, A_NOGPU, A_RAM, A_VRAM, A_CDLG, A_REFSTAGE, A_CACHED, A_GCIDLE, A_GCBUSY, A_CPU, A_N };
static const char *const arm_name[A_N] = { "OFF (SHEPHERD_K143_XFERALIGN=0)", "ON, an aligned PHYCONT block", "ON, pool blocks 8 past 16", "ON, no GPU memory (the CPU)",
	"ON, PHYCONT full: RAM", "ON, only VRAM has room", "ON, only CDLG has room", "ON, the unit refuses the staging block too (the CPU fall-through)",
	"ON, PHYCONT's memory reads CPU-cached (RAM used)", "ON, vitaGL's collector present and idle", "ON, vitaGL's collector busy past 100 ms (the CPU)", "=cpu (the CPU write only)" };

int main(void)
{
	static const uint32_t shapes[][2] = { { 1, 1 }, { 128, 4 }, { 4, 128 }, { 2, 8 }, { 128, 128 }, { 512, 256 }, { 256, 512 }, { 512, 512 } };
	static const uint32_t fmts[2] = { 0x00130000u, 0x00120000u }, offs[4] = { 0, 4, 8, 12 };
	int fails = 0, cases = 0, refused_off = 0, expect_off = 0;
	size_t line_max = 0;
	for (int arm = 0; arm < A_N; arm++) {
		setenv("SHEPHERD_K143_XFERALIGN", arm == A_OFF ? "0" : arm == A_CPU ? "cpu" : "1", 1);
		memset(&S, 0, sizeof S); memset(g_pool_kind, 0, sizeof g_pool_kind); g_nlines = 0;
		shepherd_k142_pics_init(logl);
		g_pool_mode = arm == A_ON8 ? 1 : 0;
		g_pool_room = arm == A_NOGPU ? 0u : arm == A_RAM || arm == A_CACHED ? (1u << 1) | (arm == A_CACHED ? 1u << 2 : 0u) : arm == A_VRAM ? 1u << 0 : arm == A_CDLG ? 1u << 3 : 1u << 2;
		g_refuse_staged = arm == A_REFSTAGE; g_phycont_cached = arm == A_CACHED;
		gc_mutex[1] = arm == A_GCIDLE || arm == A_GCBUSY ? 7 : 0; g_gc_busy = arm == A_GCBUSY; g_sema = 4; g_waits = g_signals = 0; g_waited_since_alloc = 0;
		g_alloc_without_wait = g_alloc_while_busy = 0;
		const int want_pool = arm == A_RAM || arm == A_CACHED ? 1 : arm == A_VRAM ? 0 : arm == A_CDLG ? 3 : 2;
		const int staging_arm = arm == A_ON || arm == A_ON8 || arm == A_RAM || arm == A_VRAM || arm == A_CDLG || arm == A_REFSTAGE || arm == A_CACHED || arm == A_GCIDLE;
		uint32_t before_refused = g_unit_refused, allocs0 = g_allocs, frees0 = g_frees, pool0[4];
		memcpy(pool0, g_alloc_pool, sizeof pool0);
		int arm_fail = 0, arm_cases = 0, arm_refused = 0, arm_expect_refused = 0, broken_n = 0;
		for (int f = 0; f < 2; f++) for (unsigned k = 0; k < sizeof shapes / sizeof shapes[0]; k++) for (int o = 0; o < 4; o++) for (int pad = 0; pad < 2; pad++) {
			uint32_t wb = shapes[k][0], hb = shapes[k][1], bb = fmts[f] == 0x00130000u ? 16 : 8, row = wb * bb, stride = row + (pad ? 32 : 0);
			size_t sbytes = (size_t)stride * hb, dbytes = (size_t)row * hb;
			uint8_t *sbuf = (uint8_t *)aligned_alloc(16, (sbytes + 16 + 15) & ~(size_t)15), *src = sbuf + offs[o];
			uint8_t *dst = (uint8_t *)aligned_alloc(16, (dbytes + 15) & ~(size_t)15), *want = (uint8_t *)malloc(dbytes), *keep = (uint8_t *)malloc(sbytes);
			for (size_t i = 0; i < sbytes; i++) src[i] = (uint8_t)(i * 2654435761u >> 13 ^ (uint32_t)(f * 31 + k * 7 + o));
			memcpy(keep, src, sbytes);
			memset(dst, 0, dbytes);
			vitagl_swizzle(want, src, wb, hb, bb, stride);
			unsigned live0 = g_live, allocs_c = g_allocs; int sema0 = g_sema;
			g_last_src_pool = -1;
			int rc = __wrap_sceGxmTransferCopy(wb, hb, 0, 0, SCE_GXM_TRANSFER_COLORKEY_NONE, (SceGxmTransferFormat)fmts[f], SCE_GXM_TRANSFER_LINEAR, src, 0, 0, (int32_t)stride,
			                                   (SceGxmTransferFormat)fmts[f], SCE_GXM_TRANSFER_SWIZZLED, dst, 0, 0, (int32_t)row, NULL, 0, NULL);
			int broken = (offs[o] & (bb == 16 ? 15u : 7u)) != 0;
			broken_n += broken;
			int exact = !memcmp(dst, want, dbytes), zero = 1;
			for (size_t i = 0; i < dbytes && zero; i++) zero = dst[i] == 0;
			int ok;
			if (arm == A_OFF) {   /* kit 14.2's calls: refused exactly where the rule is broken, the destination untouched there */
				arm_expect_refused += broken; arm_refused += rc < 0;
				ok = broken ? (rc == (int)0x805B0005u && zero) : (rc == 0 && exact);
			} else {
				arm_refused += rc < 0;
				ok = rc == 0 && exact;
				if (broken && staging_arm && arm != A_REFSTAGE && (g_last_src_mod16 != 0 || g_last_src_pool != want_pool)) ok = 0;   /* a 16-aligned block of the right pool */
				if (broken && !staging_arm && g_allocs != allocs_c) ok = 0;   /* no GPU block asked (the CPU arms) */
			}
			if (memcmp(src, keep, sbytes)) ok = 0;   /* the source is read only */
			if (g_live != live0) ok = 0;             /* every staging block freed */
			if (g_sema != sema0) ok = 0;             /* the collector's slots given back */
			/* the negative control of the check itself: one byte of an exact destination flipped must be seen */
			if (exact && dbytes) { dst[dbytes / 2] ^= 0x40; if (!memcmp(dst, want, dbytes)) ok = 0; }
			if (!ok) { arm_fail++; if (arm_fail <= 5) printf("  FAIL %s: fmt %s %ux%u blocks, source +%u, rows %s: rc 0x%08x, exact %d, zero %d, unit got +%u from pool %d\n", arm_name[arm],
			                                                  bb == 16 ? "RAW128" : "RAW64", wb, hb, offs[o], pad ? "padded" : "packed", (unsigned)rc, exact, zero, g_last_src_mod16, g_last_src_pool); }
			arm_cases++;
			free(sbuf); free(dst); free(want); free(keep);
		}
		/* the arm's counters and lines */
		int cfail = 0;
		const unsigned allocs = g_allocs - allocs0, frees = g_frees - frees0;
		if (allocs != frees) cfail++;
		if (arm == A_OFF) { if (S.staged || S.cpu) cfail++; }
		else if (S.mis_rule != (uint32_t)broken_n) cfail++;
		if (staging_arm) {
			if (S.staged != (uint32_t)broken_n || S.pool_n[want_pool] != (uint32_t)broken_n || g_alloc_pool[want_pool] - pool0[want_pool] < (unsigned)broken_n) cfail++;
			if (S.staged >= 1 && !lines_with("K143 xfer staged #1 ", want_pool == 2 ? "PHYCONT pool" : want_pool == 1 ? "RAM pool" : want_pool == 0 ? "VRAM pool" : "CDLG pool")) cfail++;
			if (!lines_with("K143 xfer staging pool", want_pool == 2 ? "PHYCONT: memblock type 0x0d808060 (uncached" : want_pool == 1 ? "RAM: memblock type 0x0c208060 (uncached"
			                : want_pool == 0 ? "VRAM: memblock type 0x09408060 (uncached" : "CDLG: memblock type 0x0ca08060 (uncached")) cfail++;
		}
		/* (the REFUSED lines share K143_LOG_MAX with the staged / CPU lines: the first one is checked) */
		if (arm == A_REFSTAGE && (S.staged != (uint32_t)broken_n || S.staged_ref != (uint32_t)broken_n || S.staged_ref_cpu != (uint32_t)broken_n || S.cpu_why[1] != (uint32_t)broken_n
		                          || S.err != (uint32_t)broken_n || !lines_with("K143 xfer REFUSED #1 ", "written on the CPU instead"))) cfail++;
		if (arm == A_CACHED && (S.pool_cached_skips < (uint32_t)broken_n || !lines_with("K143 xfer staging pool PHYCONT", "CPU-CACHED: not used"))) cfail++;
		if (arm == A_GCIDLE && (g_alloc_without_wait || g_waits != broken_n || g_signals != broken_n || S.quiet_waits != (uint32_t)broken_n)) cfail++;
		if (arm == A_GCBUSY && (g_alloc_while_busy || S.quiet_timeouts != (uint32_t)broken_n || S.cpu_why[3] != (uint32_t)broken_n || S.staged)) cfail++;
		if (arm == A_NOGPU && (S.cpu_why[0] != (uint32_t)broken_n || S.staged)) cfail++;
		if (arm == A_CPU && (S.cpu_why[2] != (uint32_t)broken_n || S.staged || g_allocs != allocs0)) cfail++;
		if (cfail) { printf("  FAIL %s: counters / lines not as expected (staged %u, pool %d blocks %u, CPU %u by why %u/%u/%u/%u, refused %u, refused again %u -> CPU %u, collector waits %u timeouts %u, cached skips %u; "
		                    "test: allocs %u frees %u, waits %d signals %d, allocs without a wait %d, while busy %d)\n", arm_name[arm], S.staged, want_pool, S.pool_n[want_pool], S.cpu,
		                    S.cpu_why[0], S.cpu_why[1], S.cpu_why[2], S.cpu_why[3], S.err, S.staged_ref, S.staged_ref_cpu, S.quiet_waits, S.quiet_timeouts, S.pool_cached_skips,
		                    allocs, frees, g_waits, g_signals, g_alloc_without_wait, g_alloc_while_busy); arm_fail += cfail; }
		char line[1200]; shepherd_k142_pics_line(line, sizeof line, 0);
		if (strlen(line) > line_max) line_max = strlen(line);
		printf("%s %s: %d cases, %d not as expected; unit refusals %u (the rule broken in %d), staged %u (pool %s %u), CPU %u, returned refused %d, refused again -> CPU %u, collector waits %u / timeouts %u, cached skips %u\n",
		       arm_fail ? "FAIL" : "pass", arm_name[arm], arm_cases, arm_fail, g_unit_refused - before_refused, broken_n, S.staged, want_pool == 2 ? "PHYCONT" : want_pool == 1 ? "RAM" : want_pool == 0 ? "VRAM" : "CDLG",
		       S.pool_n[want_pool], S.cpu, arm_refused, S.staged_ref_cpu, S.quiet_waits, S.quiet_timeouts, S.pool_cached_skips);
		if (arm == A_OFF) { refused_off = arm_refused; expect_off = arm_expect_refused; }
		else if (arm_refused) arm_fail++;
		if (arm == A_REFSTAGE && getenv("XFERALIGN_TEST_VERBOSE")) printf("  the 'vgl xfer' line: %s\n", line);
		fails += arm_fail; cases += arm_cases;
	}
	/* a staged copy the unit refuses again, whose destination the CPU cannot write (its stride is not the row: not vitaGL's upload shape): refused */
	{
		setenv("SHEPHERD_K143_XFERALIGN", "1", 1); memset(&S, 0, sizeof S); memset(g_pool_kind, 0, sizeof g_pool_kind); shepherd_k142_pics_init(logl);
		g_pool_mode = 0; g_pool_room = 1u << 2; g_refuse_staged = 1; g_phycont_cached = 0; gc_mutex[1] = 0; g_gc_busy = 0; g_nlines = 0;
		uint8_t *sb = (uint8_t *)aligned_alloc(16, 256 * 16 + 64), *db = (uint8_t *)aligned_alloc(16, 256 * 32);
		memset(sb, 0x5A, 256 * 16 + 64); memset(db, 0, 256 * 32);
		int rc = __wrap_sceGxmTransferCopy(16, 16, 0, 0, SCE_GXM_TRANSFER_COLORKEY_NONE, (SceGxmTransferFormat)0x00130000u, SCE_GXM_TRANSFER_LINEAR, sb + 8, 0, 0, 256,
		                                   (SceGxmTransferFormat)0x00130000u, SCE_GXM_TRANSFER_SWIZZLED, db, 0, 0, 512, NULL, 0, NULL);
		int ok = rc == (int)0x805B0005u && S.staged == 1 && S.staged_ref == 1 && S.staged_ref_cpu == 0 && S.cpu == 0 && lines_with("K143 xfer REFUSED #1 ", "STILL REFUSED");
		printf("%s a staged copy refused again, not vitaGL's upload shape: returned 0x%08x (refused), staged %u, refused again %u, CPU %u\n", ok ? "pass" : "FAIL", (unsigned)rc, S.staged, S.staged_ref, S.cpu);
		fails += !ok; cases++;
		free(sb); free(db); g_refuse_staged = 0;
	}
	/* the 'vgl xfer' line's worst case (every counter at 5 digits, the longest switch text) against the host's buffer (host.c gl_pools_line: 900) */
	{
		memset(&S, 0, sizeof S); g_align = 2;
		S.n = S.misaligned = S.err = S.retried = S.err2 = S.max_frame_n = S.max_frame_kib = S.fenced = S.unfenced = 99999;
		S.kib = S.staged_kib = S.cpu_kib = 99999u * 1024u; S.fence_us = S.staged_us = S.cpu_us = S.quiet_us = 99999000u; S.fence_max_us = S.staged_max_us = S.cpu_max_us = S.quiet_max_us = 99999000u;
		S.mis_rule = S.dst_mis = S.staged = S.staged_fail = S.cpu = S.cpu_dst_newlib = S.nostage = S.staged_ref = S.staged_ref_cpu = S.quiet_waits = S.quiet_timeouts = S.pool_cached_skips = 99999;
		for (int i = 0; i < 4; i++) S.pool_n[i] = S.cpu_why[i] = 99999;
		char line[1200]; int n = shepherd_k142_pics_line(line, sizeof line, 0);
		int ok = n > 0 && n < 900;
		printf("%s the 'vgl xfer' line, worst case: %d chars (the host's buffer 900; the longest in the arms above %zu)\n", ok ? "pass" : "FAIL", n, line_max);
		fails += !ok;
	}
	int ok = !fails && refused_off == expect_off && expect_off > 0 && g_allocs == g_frees;
	printf("%s: %d cases; OFF refused %d of the %d whose source breaks its rule (the negative control); every ON arm 0 refusals returned, every destination exact; "
	       "staging blocks %u allocated, %u freed\n", ok ? "PASS" : "FAIL", cases, refused_off, expect_off, g_allocs, g_frees);
	return ok ? 0 : 1;
}
