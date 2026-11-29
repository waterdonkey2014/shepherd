/* SHEPHERD-VITA device kit #10, track memory -- review fix R1 (vita/notes/kit10-memory.md "Review fixes"): vitaGL and newlib's heap when
 * newlib spans two blocks (the shared pool, SHEPHERD_K10_POOL=1, or its fallback's second block). Linked into the GL eboots and engine
 * modules only (vita/shepherd/build.sh: this object + -Wl,--wrap=vgl_free,--wrap=vgl_realloc,--wrap=vgl_malloc_usable_size); a link
 * without the --wrap flags fails on the __real_ references below (never silently unwrapped). VLX links its recording stand-in for vitaGL
 * instead (vita/vlx/glrec_vlx.c: no vitaGL, no pools) -- no gate under VLX can see what this file is for; the device run decides.
 *
 * Why. vitaGL's vgl_mem_init (libvitaGL.a mem_utils.o) calls malloc (1), looks the pointer's memblock up (sceKernelGetMemBlockInfoByAddr),
 * GPU-maps that block (sceGxmMapMemory) and records it as its VGL_MEM_EXTERNAL ("newlib") range. vgl_free / vgl_realloc /
 * vgl_malloc_usable_size pick the pool by the pointer's address: in that range -> newlib's free / realloc / malloc_usable_size; outside every
 * range -> mempool_mspace [255], a word past the array (zero in the k10b maps: a free that does nothing, a realloc that answers NULL).
 * vglMalloc / vglCalloc / vglMemalign / vglRealloc try newlib FIRST (shader sources, the compiler's work, texture staging, ...), and the GPU
 * allocators (gpu_alloc_mapped_aligned_*) fall back to newlib memory (use_extra_mem, on by default) when the VRAM / RAM / PHYCONT / CDLG pools
 * are full. Kit #9: newlib is one 116 MiB block = vitaGL's range (device G1 line "newlib 0/118784"). The pool: malloc (1) at vglInit comes
 * from the 2 MiB boot block (VLX "MEM before-gl ... pool: newlib top 0 KiB"), so every later newlib chunk vitaGL freed would have leaked and
 * any newlib chunk it gave the GPU would have been unmapped.
 *
 * The fix. (1) The three wrappers hand a pointer newlib owns (host.c's shepherd_k10_newlib_owns: the boot block, the pool's newlib side up to
 * its floor, the second block) to newlib -- what vitaGL itself does for its EXTERNAL range -- and everything else to vitaGL. Outside the pool
 * shepherd_k10_newlib_owns answers 0: vitaGL's own code path (kit #9). (2) After vglInit, shepherd_k10_vgl_after_init GPU-maps newlib's other
 * block (its whole memblock, as vitaGL maps its own newlib block); if that map fails, vitaGL's newlib fallback for GPU memory is turned off
 * (vglUseExtraMem (GL_FALSE): a full pool then fails that allocation instead of handing the GPU unmapped memory) and the line is a WARN. */
#include <stdarg.h>
#include <stdint.h>
#include <pthread.h>
#include <stdlib.h>
#include <malloc.h>
#include <stdio.h>
#include <string.h>
#include <psp2/kernel/sysmem.h>
#include <psp2/gxm.h>
#include <vitaGL.h>

int shepherd_k10_newlib_owns (const void *p);   /* host.c (k10_newlib.inc.c) */

/* libvitaGL.a mem_utils.o (not in vitaGL.h) */
void __real_vgl_free (void *p);
void *__real_vgl_realloc (void *p, size_t size);
size_t __real_vgl_malloc_usable_size (void *p);
int vgl_mem_get_type_by_addr (void *p);

/* Kit 14.1 texmem (vita/notes/kit14-1-texmem.md): what vitaGL holds in newlib -- the SPILL. vitaGL's GPU allocators (gpu_utils.o:
 * gpu_alloc_mapped_aligned_for_gpu / _for_cpu, their unsafe twins, the USSE allocators) try VRAM, RAM, PHYCONT and CDLG with vgl_memalign and,
 * when all four are full and use_extra_mem is on, call vgl_memalign (..., VGL_MEM_EXTERNAL) = newlib's memalign (DISASSEMBLY of this libvitaGL.a:
 * mem_utils.o vgl_memalign branches to memalign for type 4). The only other caller with that type is vglMemalign (vgl.o, a public entry no object
 * of this link imports: nm of libvitaGL / libvitashark / libSceShaccCgExt, and the host and engine never call it); its calls are told apart by their
 * return address. --wrap=vgl_memalign (build.sh) counts every such block -- pointer and usable size in a table made at the first spill (newlib,
 * 32 KiB) -- and __wrap_vgl_free / __wrap_vgl_realloc take them off. Nothing vitaGL does changes: the same calls, the same blocks. vitaGL's GL thread
 * allocates and its garbage collector thread frees: a mutex, never held across a vitaGL or newlib call (the block's size is read and the table made /
 * re-made / freed outside it). shepherd_k141_vgl_spill () makes host.c's "vgl spill" checkpoint line. The switch back: SHEPHERD_K141_VGLSPILL=0 in the
 * env file (host.c gl_start, before vglInit: shepherd_k141_vgl_spill_off) -- the count is off, __wrap_vgl_memalign returns vitaGL's answer as it is (one
 * flag test on a newlib block), no table is made, the frees and reallocs never find a counted block (kit 14's calls). */
void *__real_vgl_memalign (size_t align, size_t size, int type);
void *__wrap_vgl_memalign (size_t align, size_t size, int type);
#define K141_SLOTS 4096u
static uintptr_t *g_sp_tab;   /* K141_SLOTS x (pointer, bytes); pointer 0 = empty, 1 = removed */
static pthread_mutex_t g_sp_mx = PTHREAD_MUTEX_INITIALIZER;
static unsigned g_sp_now, g_sp_peak, g_sp_n, g_sp_dead, g_sp_total_n, g_sp_freed_n, g_sp_untracked, g_sp_untracked_n;
static unsigned long long g_sp_total;
static void sp_lock (void) { pthread_mutex_lock (&g_sp_mx); }
static void sp_unlock (void) { pthread_mutex_unlock (&g_sp_mx); }
static unsigned sp_hash (uintptr_t p) { return (unsigned) ((p >> 4) * 2654435761u) & (K141_SLOTS - 1); }
/* (locked) fresh = a new block (counted in the totals), else a realloc's. *spare = a zeroed table the caller made OUTSIDE the lock (NULL: none):
 * taken as the table when there is none, or as the new table when removed slots pass a quarter of it (re-made with the live entries). Returns
 * the table it replaced, for the caller to free after unlocking (NULL: none). Without a table the block is counted as untracked. */
static uintptr_t *sp_add (void *p, unsigned bytes, int fresh, uintptr_t **spare)
{
	uintptr_t *old = NULL;
	if (fresh) { g_sp_total_n++; g_sp_total += bytes; }
	if (!g_sp_tab && *spare) { g_sp_tab = *spare; *spare = NULL; }
	else if (g_sp_tab && g_sp_dead > K141_SLOTS / 4 && *spare) {   /* removed slots make every lookup longer: re-made with the live entries */
		uintptr_t *nt = *spare;
		*spare = NULL;
		for (unsigned j = 0; j < K141_SLOTS; j++) {
			if (g_sp_tab [2 * j] <= 1) continue;
			unsigned k = sp_hash (g_sp_tab [2 * j]);
			while (nt [2 * k]) k = (k + 1) & (K141_SLOTS - 1);
			nt [2 * k] = g_sp_tab [2 * j]; nt [2 * k + 1] = g_sp_tab [2 * j + 1];
		}
		old = g_sp_tab; g_sp_tab = nt; g_sp_dead = 0;
	}
	unsigned h = sp_hash ((uintptr_t) p), i;
	for (i = 0; g_sp_tab && i < K141_SLOTS; i++, h = (h + 1) & (K141_SLOTS - 1))
		if (g_sp_tab [2 * h] <= 1) { if (g_sp_tab [2 * h] == 1) g_sp_dead--; g_sp_tab [2 * h] = (uintptr_t) p; g_sp_tab [2 * h + 1] = bytes; break; }
	if (!g_sp_tab || i == K141_SLOTS) { g_sp_untracked += bytes; g_sp_untracked_n++; return old; }
	g_sp_now += bytes; g_sp_n++; if (g_sp_now > g_sp_peak) g_sp_peak = g_sp_now;
	return old;
}
/* (UNLOCKED, a hint) whether the next sp_add wants a table made outside the lock: a stale answer costs one spare calloc + free, or one more add
 * before the re-make */
static int sp_want_table (void) { return !g_sp_tab || g_sp_dead > K141_SLOTS / 4; }
/* a block into the table: its size and any table made outside the lock, the lock held for the table alone */
static void sp_count (void *p, int fresh)
{
	unsigned bytes = (unsigned) malloc_usable_size (p);
	uintptr_t *spare = sp_want_table () ? calloc (K141_SLOTS * 2, sizeof (uintptr_t)) : NULL;
	sp_lock ();
	uintptr_t *old = sp_add (p, bytes, fresh, &spare);
	sp_unlock ();
	free (old);
	free (spare);
}
static int sp_remove (void *p, int freed)   /* (locked) 1 = it was a spilled block; freed = back to newlib (counted), else a realloc's */
{
	if (!g_sp_tab || !p) return 0;
	unsigned h = sp_hash ((uintptr_t) p);
	for (unsigned i = 0; i < K141_SLOTS; i++, h = (h + 1) & (K141_SLOTS - 1)) {
		uintptr_t q = g_sp_tab [2 * h];
		if (!q) return 0;
		if (q == (uintptr_t) p) { g_sp_now -= (unsigned) g_sp_tab [2 * h + 1]; g_sp_n--; if (freed) g_sp_freed_n++; g_sp_tab [2 * h] = 1; g_sp_dead++; return 1; }
	}
	return 0;
}
static int g_sp_off;   /* SHEPHERD_K141_VGLSPILL=0: the count off (set once by host.c's gl_start before vglInit, before any vitaGL thread exists) */
void shepherd_k141_vgl_spill_off (int off);
void shepherd_k141_vgl_spill_off (int off) { g_sp_off = off != 0; }
void *__wrap_vgl_memalign (size_t align, size_t size, int type)
{
	void *r = __real_vgl_memalign (align, size, type);
	if (r && type == VGL_MEM_EXTERNAL && !g_sp_off) {   /* (g_sp_off: the switch back -- vitaGL's call as it is, nothing counted) */
		uintptr_t ra = (uintptr_t) __builtin_return_address (0), vm = (uintptr_t) vglMemalign & ~(uintptr_t) 1;
		if (ra - vm >= 0x48) sp_count (r, 1);   /* (vglMemalign's own calls: its 0x48 bytes of vgl.o) */
	}
	return r;
}
int shepherd_k141_vgl_spill (char *out, unsigned n);
int shepherd_k141_vgl_spill (char *out, unsigned n)
{
	if (g_sp_off) { snprintf (out, n, "not counted (SHEPHERD_K141_VGLSPILL=0: the count is off, vitaGL's calls pass straight through)"); return 0; }
	sp_lock ();
	unsigned now = g_sp_now, nb = g_sp_n, peak = g_sp_peak, tn = g_sp_total_n, fn = g_sp_freed_n, un = g_sp_untracked, unn = g_sp_untracked_n;
	unsigned long long tot = g_sp_total;
	sp_unlock ();
	int o = snprintf (out, n, "vitaGL holds %u KiB of GPU memory in newlib now (%u blocks; peak %u KiB); since the start %u blocks went to newlib (%llu KiB), %u came back",
			  now >> 10, nb, peak >> 10, tn, tot >> 10, fn);
	if (un && o > 0 && (unsigned) o < n)
		snprintf (out + o, n - (unsigned) o, "; NOT counted in 'now' (the table was full or could not be made): %u blocks, %u KiB", unn, un >> 10);
	return (int) (now >> 10);
}

void __wrap_vgl_free (void *p);
void __wrap_vgl_free (void *p)
{
	if (g_sp_n) { sp_lock (); sp_remove (p, 1); sp_unlock (); }   /* kit 14.1 texmem: a spilled block back (whichever free follows) */
	if (shepherd_k10_newlib_owns (p))
		free (p);
	else
		__real_vgl_free (p);
}

void *__wrap_vgl_realloc (void *p, size_t size);
void *__wrap_vgl_realloc (void *p, size_t size)
{
	int was = 0;
	if (g_sp_n) { sp_lock (); was = sp_remove (p, 0); sp_unlock (); }   /* kit 14.1 texmem: a spilled block moves */
	void *r = shepherd_k10_newlib_owns (p) ? realloc (p, size) : __real_vgl_realloc (p, size);
	if (was) sp_count (r ? r : p, 0);
	return r;
}

size_t __wrap_vgl_malloc_usable_size (void *p);
size_t __wrap_vgl_malloc_usable_size (void *p)
{
	return shepherd_k10_newlib_owns (p) ? malloc_usable_size (p) : __real_vgl_malloc_usable_size (p);
}

static unsigned put (char *out, unsigned n, unsigned o, const char *fmt, ...) __attribute__ ((format (printf, 4, 5)));
static unsigned put (char *out, unsigned n, unsigned o, const char *fmt, ...)
{
	if (o + 1 >= n)
		return o;
	va_list ap;
	va_start (ap, fmt);
	int r = vsnprintf (out + o, n - o, fmt, ap);
	va_end (ap);
	if (r < 0)
		return o;
	return o + (unsigned) r < n ? o + (unsigned) r : n - 1;
}

/* host.c's gl_start (k10_gl_after_init), right after vglInit, only when newlib spans two blocks: pool_block / fb_block = an address inside
 * newlib's other block (NULL: none). 1 = every such block GPU-mapped (or vitaGL's own already); 0 = a map failed (vitaGL's newlib fallback
 * for GPU memory is off now). out: the K10 POOL vitaGL line. */
int shepherd_k10_vgl_after_init (const void *pool_block, const void *fb_block, char *out, unsigned n);
int shepherd_k10_vgl_after_init (const void *pool_block, const void *fb_block, char *out, unsigned n)
{
	int ok = 1;
	unsigned o = put (out, n, 0, "vitaGL's own newlib range %u KiB (the memblock of its malloc (1) at vglInit; kit #9: the whole heap)",
			  (unsigned) (vglMemTotal (VGL_MEM_EXTERNAL) / 1024));
	const void *b [2] = { pool_block, fb_block };
	static const char *const nm [2] = { "the pool block", "the second newlib block" };
	for (int i = 0; i < 2; i++) {
		if (!b [i])
			continue;
		if (vgl_mem_get_type_by_addr ((void *) b [i]) == VGL_MEM_EXTERNAL) {
			o = put (out, n, o, "; %s is vitaGL's own range (vitaGL mapped it)", nm [i]);
			continue;
		}
		SceKernelMemBlockInfo info;
		memset (&info, 0, sizeof (info));
		info.size = sizeof (info);
		int r = sceKernelGetMemBlockInfoByAddr ((void *) b [i], &info);
		if (r >= 0)
			r = sceGxmMapMemory (info.mappedBase, info.mappedSize, SCE_GXM_MEMORY_ATTRIB_RW);
		o = put (out, n, o, "; %s %p (%u KiB) GPU-mapped: %s (0x%08x)", nm [i], info.mappedBase, (unsigned) (info.mappedSize / 1024),
			 r < 0 ? "FAILED" : "ok", (unsigned) r);
		if (r < 0)
			ok = 0;
	}
	o = put (out, n, o, "; vitaGL's frees / reallocs of newlib chunks outside its range go to newlib (the host's --wrap of vgl_free / vgl_realloc / "
		 "vgl_malloc_usable_size)");
	if (!ok) {
		vglUseExtraMem (GL_FALSE);
		o = put (out, n, o, "; vitaGL's newlib fallback for GPU memory is OFF now (vglUseExtraMem): a full VRAM / RAM / PHYCONT pool fails that "
			 "allocation instead of handing the GPU unmapped memory");
	}
	return ok;
}

/* Kit 14.3 boot (b) (host.c "THE ENGINE'S START BEHIND THE LOGOS"): with the runtime started before vitaGL, newlib has grown into the pool by
 * vitaGL's init; the host arranges for vitaGL's malloc (1) to come from the boot block all the same. This is the check: 1 = the boot block is
 * vitaGL's own newlib range (kit 14.2's state: the pool block was GPU-mapped by shepherd_k10_vgl_after_init); 0 = it is not -- then the boot
 * block is GPU-mapped here (its whole memblock, as vitaGL maps its own range), so every newlib block is mapped either way and the wrappers above
 * route by ownership, not by vitaGL's range; -1 = that map failed (vitaGL's newlib fallback for GPU memory off, as kit #10's rule). */
int shepherd_k143_vgl_boot_block (const void *boot_block, char *out, unsigned n);
int shepherd_k143_vgl_boot_block (const void *boot_block, char *out, unsigned n)
{
	if (!boot_block) { put (out, n, 0, "no boot block (newlib is one block)"); return 1; }
	if (vgl_mem_get_type_by_addr ((void *) boot_block) == VGL_MEM_EXTERNAL) {
		put (out, n, 0, "vitaGL's own newlib range is the boot block (%u KiB), as in kit 14.2's order", (unsigned) (vglMemTotal (VGL_MEM_EXTERNAL) / 1024));
		return 1;
	}
	SceKernelMemBlockInfo info;
	memset (&info, 0, sizeof (info));
	info.size = sizeof (info);
	int r = sceKernelGetMemBlockInfoByAddr ((void *) boot_block, &info);
	if (r >= 0)
		r = sceGxmMapMemory (info.mappedBase, info.mappedSize, SCE_GXM_MEMORY_ATTRIB_RW);
	put (out, n, 0, "vitaGL's own newlib range is NOT the boot block (its range: %u KiB) -- the boot block %p (%u KiB) GPU-mapped here: %s (0x%08x); report this line "
	     "(SHEPHERD_K143_OVERLAP=0 = kit 14.2's order)", (unsigned) (vglMemTotal (VGL_MEM_EXTERNAL) / 1024), info.mappedBase, (unsigned) (info.mappedSize / 1024), r < 0 ? "FAILED" : "ok", (unsigned) r);
	if (r < 0) { vglUseExtraMem (GL_FALSE); return -1; }
	return 0;
}

