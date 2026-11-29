/* kit 14.2 pics: the self-test's probe 3 (vita/shepherd/k142_pics.c probe_mspace: one sceClibMspace used by two threads) run on the Mac against
 * stand-ins, to show what it can see. Two runs (clang, pthreads; nothing of the Vita runs):
 * - a sound allocator (the system's thread-safe malloc behind the mspace calls): the probe must PASS (no block changed, no overlap, heap empty);
 * - a broken one (a negative control: blocks handed out from a small ring that wraps without looking at what is live, so live blocks of both
 *   threads overlap, as two owners of one block would): the probe must report a FINDING, through BOTH of its checks -- a changed block (the
 *   whole-block tags) and a new block overlapping a live one (the bookkeeping across the threads).
 * usage: run.sh (builds and runs this after the layout model test) */
#include <pthread.h>
#include <time.h>
#include <stdatomic.h>
#define K142_STUB_RUNTIME 1
#define __wrap_sceGxmTransferCopy k142_unused_wrap_xfer
#define __wrap_vglSwapBuffers k142_unused_wrap_swap
#include "k142_stubs.h"

static int g_broken;                     /* 0 = the sound allocator, 1 = the broken ring */
static atomic_int g_live;                /* live blocks (sceClibMspaceIsHeapEmpty) */
static uint8_t *g_base; static SceSize g_size;
static atomic_uint g_ring;               /* the broken allocator's next offset (wraps at 256 KiB, whatever is live) */

static SceUInt64 sceKernelGetProcessTimeWide(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return (SceUInt64)t.tv_sec * 1000000u + (SceUInt64)(t.tv_nsec / 1000); }
static SceUID sceKernelAllocMemBlock(const char *n, int t, SceSize s, void *o) { (void)n; (void)t; (void)o; g_base = malloc(s); g_size = s; return g_base ? 1 : -1; }
static int sceKernelGetMemBlockBase(SceUID b, void **p) { (void)b; *p = g_base; return 0; }
static int sceKernelFreeMemBlock(SceUID b) { (void)b; free(g_base); g_base = NULL; return 0; }
static SceClibMspace sceClibMspaceCreate(void *b, SceSize s) { (void)s; atomic_store(&g_live, 0); atomic_store(&g_ring, 0); return b; }
static void sceClibMspaceDestroy(SceClibMspace m) { (void)m; }
static void *sceClibMspaceMalloc(SceClibMspace m, SceSize s)
{
	(void)m;
	atomic_fetch_add(&g_live, 1);
	if (!g_broken) return malloc(s);
	unsigned off = atomic_fetch_add(&g_ring, (s + 15u) & ~15u) % (256u << 10);
	if (off + s > g_size) off = 0;
	return g_base + off;
}
static void sceClibMspaceFree(SceClibMspace m, void *p) { (void)m; atomic_fetch_sub(&g_live, 1); if (!g_broken) free(p); }
static int sceClibMspaceIsHeapEmpty(SceClibMspace m) { (void)m; return atomic_load(&g_live) == 0; }
typedef struct { int (*e)(SceSize, void *); SceSize n; uint8_t a[64]; pthread_t t; } k142_thr;
static k142_thr g_thr;
static void *thr_body(void *x) { k142_thr *t = x; t->e(t->n, t->a); return NULL; }
static SceUID sceKernelCreateThread(const char *n, int (*e)(SceSize, void *), int p, SceSize s, SceUInt a, int c, void *o) { (void)n; (void)p; (void)s; (void)a; (void)c; (void)o; g_thr.e = e; return 1; }
static int sceKernelStartThread(SceUID t, SceSize n, void *a) { (void)t; g_thr.n = n < sizeof g_thr.a ? n : sizeof g_thr.a; memcpy(g_thr.a, a, g_thr.n); return pthread_create(&g_thr.t, NULL, thr_body, &g_thr) ? -1 : 0; }
static int sceKernelWaitThreadEnd(SceUID t, int *s, SceUInt *o) { (void)t; (void)s; (void)o; return pthread_join(g_thr.t, NULL); }
static int sceKernelDeleteThread(SceUID t) { (void)t; return 0; }

#include "../../shepherd/k142_pics.c"

int main(void)
{
	char out[600];
	g_broken = 0; int good = probe_mspace(out, sizeof out); int gb = g_ms_bad, go = g_ms_overlap;
	printf("sound allocator: probe 3 = %d (%s) -- %s\n", good, good == 1 ? "PASS" : "not PASS", out);
	g_broken = 1; int bad = probe_mspace(out, sizeof out); int bb = g_ms_bad, bo = g_ms_overlap;
	printf("broken allocator (negative control): probe 3 = %d (%s) -- %s\n", bad, bad == 0 ? "FINDING" : "not a FINDING", out);
	int ok = good == 1 && gb == 0 && go == 0 && bad == 0 && bb > 0 && bo > 0;
	printf("%s: probe 3 passes a sound mspace and reports a broken one through both checks (blocks changed %d, overlaps %d)\n", ok ? "PASS" : "FAIL", bb, bo);
	return ok ? 0 : 1;
}
