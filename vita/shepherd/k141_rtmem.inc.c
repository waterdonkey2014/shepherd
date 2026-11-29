/* SHEPHERD-VITA kit 14.1, track rtmem (vita/notes/kit14-1-rtmem.md): runtime memory rows -- the host side of vita/patches/k141-*.patch.
 * Included by host.c before k10_ilb.inc.c (the IL bundle's reader and the preload hook use it); configured in main before the bundle's reader
 * and the Mono thread start.
 *
 * Every row is exact (the same bytes reach the same readers) and ON by default with an env-file line back to kit 14:
 *   SHEPHERD_K141_RTMEM=0     every row of this track off = kit 14
 *   SHEPHERD_K141_OFF=<hex>   these rows off, the others on:
 *     0x1  row C: compressed IL's never-run bodies stay on the card. An ILZ form (managed-ilz/, the IL bundle's ILZ entries, the VPK's
 *          app0:managed-ilz/) is read and checked as before, then only its head -- the image up to the end of its block table -- is kept in
 *          memory; the runtime reads a block's compressed bytes from the card the first time a body in it is asked for (one positional read,
 *          then the same CRC-32 / size checks and the same unpacking as kit #10). Off: the whole file stays in memory, as kit 14.
 *     0x2  row D: interface bitmaps shared by content (vita/patches/k141-bitmaps.patch): a class's bitmap is looked up by its bytes and a bitmap
 *          with the same bytes is handed out again (every reader reads the same bytes at the same offsets). Off: one bitmap per class, kit 14.
 *     0x4  row E, param types: an interpreted method whose every parameter type is its own underlying type points its param_types at its
 *          signature's own array (the same pointers) instead of a copy (vita/patches/k141-interp.patch). Off: a copy per method, kit 14.
 *     0x8  row E, code: the interpreter's code buffer (sized by an estimate with every branch long) gives its unused tail back to the memory
 *          manager once the code is emitted (the same code bytes). Off: the estimate's buffer kept, kit 14.
 * Tuning (env file): SHEPHERD_K141_ILZ_ZCACHE_KIB=<n> the cache of compressed blocks read from the card (default K141_ZCACHE_KIB; 0 = none).
 * Test only: SHEPHERD_K141_ILZ_TRACE=1 = a stderr line per compressed block the runtime needs (the cache study);
 * SHEPHERD_K141_ILZ_FAILTEST=<n>[,all][,flip][,once] = the card-error controls: from the n-th card read on (",once": only the n-th), the reads
 * of the IL bundle (",all": of every file -- the bundle, the loose ILZ files, app0's) FAIL (default) or come back with one byte changed and no
 * error (",flip": a card that returns wrong bytes). A bundle block then comes from the entry's loose managed-ilz/ file (a WARN line, the run
 * goes on); with ",all" nothing is left: the FAIL line, then the session's clean red END. n = a read inside a load (the intro's: ~700-1600 on
 * Play MT) tests the END mid-route, on whichever thread transforms.
 * A block that cannot be read at all (twice, and no other copy), or whose bytes never check (the runtime unpacks a block -- its size, its
 * CRC-32 -- before it keeps the bytes; bytes that do not check are read again: the card through a fresh open, then the bundle entry's loose
 * file), is a FAIL line and then the session's clean red END (end_run_now): a method whose body is missing would fail, and a missing body
 * in the runtime's own early code is a crash, not an exception (found by the controls: a CoreLib method at boot) -- so the app ends itself
 * first, every log kept.
 * A runtime without the patch (weak symbols, NULL): no row; the line says so.
 * Lines: "K141 RTMEM rows 0x<on> ..." at the start; "K141 ilz (<tag>): ..." at each END (images, KiB left on the card, reads, time, errors). */

int mono_shepherd_k141_ilz_card (const void *data, unsigned kept, unsigned full, const char *path, unsigned long long base) __attribute__ ((weak));
void mono_shepherd_k141_ilz_uncard (const void *data) __attribute__ ((weak));
extern int (*mono_shepherd_k141_ilz_read) (const char *path, unsigned long long off, void *dst, unsigned n) __attribute__ ((weak));
extern unsigned mono_shepherd_k141_ilz_zcache_kib __attribute__ ((weak));
extern int mono_shepherd_k141_ilz_trace __attribute__ ((weak));
extern int (*mono_shepherd_k141_ilz_reread) (const char *path, unsigned long long off, void *dst, unsigned n, int attempt) __attribute__ ((weak));
extern volatile int mono_shepherd_k141_ilz_bad_reads __attribute__ ((weak));
extern volatile int mono_shepherd_k141_ilz_card_images __attribute__ ((weak)), mono_shepherd_k141_ilz_card_kib __attribute__ ((weak)),
	mono_shepherd_k141_ilz_reads __attribute__ ((weak)), mono_shepherd_k141_ilz_read_bytes __attribute__ ((weak)),
	mono_shepherd_k141_ilz_read_errors __attribute__ ((weak)), mono_shepherd_k141_ilz_zhits __attribute__ ((weak)),
	mono_shepherd_k141_ilz_dup_reads __attribute__ ((weak));

#ifndef K12_VPK_ILZ
#define K12_VPK_ILZ "app0:managed-ilz"   /* (k12_walkb.inc.c's, the same text: the VPK's ILZ forms) */
#endif
#define K141_ROW_ILZ 0x1u
#define K141_ROW_BITMAPS 0x2u
#define K141_ROW_PARAMS 0x4u
#define K141_ROW_CODE 0x8u
#define K141_ROWS_BUILT 0xFu
extern unsigned mono_vita_k141_interp __attribute__ ((weak));
extern volatile int mono_vita_k141_params_shared __attribute__ ((weak)), mono_vita_k141_code_trimmed __attribute__ ((weak)),
	mono_vita_k141_code_untrimmed __attribute__ ((weak));
extern int mono_vita_k141_bitmaps __attribute__ ((weak));
extern volatile int mono_vita_k141_bm_made __attribute__ ((weak)), mono_vita_k141_bm_shared __attribute__ ((weak)),
	mono_vita_k141_bm_kept_bytes __attribute__ ((weak)), mono_vita_k141_bm_shared_bytes __attribute__ ((weak)),
	mono_vita_k141_bm_made_bitmaps __attribute__ ((weak)), mono_vita_k141_bm_kept_bitmap_bytes __attribute__ ((weak));
#ifndef K141_ZCACHE_KIB
#define K141_ZCACHE_KIB 256u
#endif
static unsigned g_k141_rows;
static int g_k141_done;
static unsigned g_k141_heads, g_k141_head_kib, g_k141_untrimmed, g_k141_noreg;
/* the card reader: a few open files (the IL bundle, loose ILZ forms), each with a use count -- never closed while a read uses it. The table's
 * lock covers the table only: every sceIoOpen / sceIoClose runs outside it, so no reader ever waits behind another thread's open or close */
#define K141_FDS 8
static struct { char path [160]; SceUID fd; unsigned users, tick; } g_k141_fd [K141_FDS];
static unsigned g_k141_fd_tick;
static pthread_mutex_t g_k141_fd_lock = PTHREAD_MUTEX_INITIALIZER;
static volatile unsigned g_k141_rd_n, g_k141_rd_retries, g_k141_rd_fail, g_k141_rd_alt, g_k141_rd_private, g_k141_rd_opens, g_k141_rd_bad, g_k141_rd_bad_alt;
static unsigned g_k141_failtest, g_k141_failtest_all, g_k141_failtest_flip, g_k141_failtest_once;   /* test only (above) */
static volatile unsigned g_k141_failtest_n;
static char g_k141_failtest_env [48];
static volatile unsigned long long g_k141_rd_us, g_k141_rd_max_us, g_k141_rd_bytes;
static volatile unsigned long long g_k141_rd_win_max_us;   /* kit 14.3 ilmem: the slowest read since the last checkpoint (k143_ilmem.inc.c's window line reads and zeroes it) */

static int k141_env_off (const char *k) { const char *v = getenv (k); return v && !strcmp (v, "0"); }
static int k141_ilz_read (const char *path, unsigned long long off, void *dst, unsigned n);
static int k141_ilz_reread (const char *path, unsigned long long off, void *dst, unsigned n, int attempt);

/* main, before the IL bundle's reader and the Mono thread */
static void k141_config (void)
{
	if (g_k141_done)
		return;
	g_k141_done = 1;
	const char *o = getenv ("SHEPHERD_K141_OFF");
	unsigned rows = k141_env_off ("SHEPHERD_K141_RTMEM") ? 0u : K141_ROWS_BUILT & ~(o ? (unsigned) strtoul (o, NULL, 16) : 0u);
	if (!mono_shepherd_k141_ilz_card || !&mono_shepherd_k141_ilz_read || !&mono_shepherd_k141_ilz_zcache_kib)
		rows &= ~K141_ROW_ILZ;   /* (a runtime without vita/patches/k141-ilzcard.patch) */
	if (!&mono_vita_k141_interp)
		rows &= ~(K141_ROW_PARAMS | K141_ROW_CODE);   /* (a runtime without vita/patches/k141-interp.patch) */
	else
		mono_vita_k141_interp = ((rows & K141_ROW_PARAMS) ? 1u : 0u) | ((rows & K141_ROW_CODE) ? 2u : 0u);
	if (!&mono_vita_k141_bitmaps)
		rows &= ~K141_ROW_BITMAPS;   /* (a runtime without vita/patches/k141-bitmaps.patch) */
	else
		mono_vita_k141_bitmaps = (rows & K141_ROW_BITMAPS) != 0;   /* (before mono_jit_init_version: before any class is set up) */
	g_k141_rows = rows;
	const char *ft = getenv ("SHEPHERD_K141_ILZ_FAILTEST");
	if (ft && *ft) {
		g_k141_failtest = (unsigned) strtoul (ft, NULL, 10);
		g_k141_failtest_all = strstr (ft, ",all") != NULL;
		g_k141_failtest_flip = strstr (ft, ",flip") != NULL;
		g_k141_failtest_once = strstr (ft, ",once") != NULL;
		snprintf (g_k141_failtest_env, sizeof (g_k141_failtest_env), "%s", ft);
	}
	unsigned zc = K141_ZCACHE_KIB;
	const char *z = getenv ("SHEPHERD_K141_ILZ_ZCACHE_KIB");
	if (z && *z)
		zc = (unsigned) strtoul (z, NULL, 10);
	if (rows & K141_ROW_ILZ) {
		mono_shepherd_k141_ilz_read = k141_ilz_read;
		if (&mono_shepherd_k141_ilz_reread)
			mono_shepherd_k141_ilz_reread = k141_ilz_reread;   /* (a runtime from before the check-before-cache fix: none -- that method fails) */
		mono_shepherd_k141_ilz_zcache_kib = zc;
		const char *t = getenv ("SHEPHERD_K141_ILZ_TRACE");
		if (t && !strcmp (t, "1") && &mono_shepherd_k141_ilz_trace)
			mono_shepherd_k141_ilz_trace = 1;
	}
	LOG ("K141 RTMEM rows 0x%x (kit 14.1 rtmem; SHEPHERD_K141_RTMEM=0 = kit 14, SHEPHERD_K141_OFF=<hex> = those rows off): compressed IL's never-run bodies %s; interface bitmaps %s",
	     rows, (rows & K141_ROW_ILZ) ? "ON the card (only each ILZ form's head in memory; a block read on first use)" :
	     mono_shepherd_k141_ilz_card ? "in memory (row off: kit 14)" : "in memory (no k141-ilzcard.patch in this runtime: kit 14)",
	     (rows & K141_ROW_BITMAPS) ? "shared by content" : &mono_vita_k141_bitmaps ? "one per class (row off: kit 14)" : "one per class (no k141-bitmaps.patch in this runtime: kit 14)");
	LOG ("K141 RTMEM interpreter data: param types %s; code buffers %s", (rows & K141_ROW_PARAMS) ? "shared with the signature when equal" : "a copy per method (kit 14)",
	     (rows & K141_ROW_CODE) ? "right-sized after the code is emitted" : "the estimate's size (kit 14)");
	if (rows & K141_ROW_ILZ) {
		LOG ("K141 ilz: the cache of compressed blocks read from the card %u KiB (SHEPHERD_K141_ILZ_ZCACHE_KIB); bytes that do not check are read again %s%s", zc,
		     &mono_shepherd_k141_ilz_reread ? "(the card afresh, then the bundle entry's loose file), else the clean red END" : "-- NOT in this runtime (no check-before-cache fix): that method fails",
		     (&mono_shepherd_k141_ilz_trace && mono_shepherd_k141_ilz_trace) ? "; TEST: a stderr line per block needed (SHEPHERD_K141_ILZ_TRACE=1)" : "");
		if (g_k141_failtest)
			LOG ("K141 ilz: TEST (SHEPHERD_K141_ILZ_FAILTEST=%s): %s card read #%u%s, the reads %s %s", g_k141_failtest_env,
			     g_k141_failtest_once ? "only" : "from", g_k141_failtest, g_k141_failtest_once ? "" : " on",
			     g_k141_failtest_all ? "of every file (the IL bundle, the loose ILZ files, app0's)" : "of the IL bundle only (no other file)",
			     g_k141_failtest_flip ? "come back with one byte changed and no error (a card that returns wrong bytes)" : "FAIL");
	}
}
static int k141_ilz_on (void) { return (g_k141_rows & K141_ROW_ILZ) != 0; }

/* the length of an ILZ form's head (the image up to the end of its block table) from the bytes of the whole file; 0 = not an ILZ form / not
 * a layout this host trims (the whole file is kept) */
static unsigned k141_ilz_head_len (const unsigned char *b, unsigned n)
{
#define K141_LE16(o) ((unsigned) b [o] | (unsigned) b [(o) + 1] << 8)
#define K141_LE32(o) ((unsigned) b [o] | (unsigned) b [(o) + 1] << 8 | (unsigned) b [(o) + 2] << 16 | (unsigned) b [(o) + 3] << 24)
	if (n < 0x40 || b [0] != 'M' || b [1] != 'Z')
		return 0;
	unsigned pe = K141_LE32 (0x3c);
	if (pe > n - 24 || b [pe] != 'P' || b [pe + 1] != 'E')
		return 0;
	unsigned ns = K141_LE16 (pe + 6), so = pe + 24 + K141_LE16 (pe + 20);
	for (unsigned i = 0; i < ns && so + 40 * (i + 1) <= n; i++) {
		unsigned e = so + 40 * i;
		if (memcmp (b + e, ".ilz\0\0\0\0", 8))
			continue;
		unsigned hp = K141_LE32 (e + 20);
		if (K141_LE32 (e + 16) != 0 || hp > n - 64 || memcmp (b + hp, "SHPILZ1", 8) || K141_LE32 (hp + 8) != 2u)
			return 0;
		unsigned nb = K141_LE32 (hp + 24), tab = K141_LE32 (hp + 48);
		if (tab < 64 || nb > (n - hp) / 20u || tab > n - hp - 20u * nb)
			return 0;
		unsigned head = hp + tab + 20u * nb;
		/* every block lies behind the table (k10_ilz.py's layout): the first block's data starts at the head's end */
		for (unsigned k = 0; k < nb; k++) {
			unsigned t = hp + tab + 20u * k, coff = K141_LE32 (t + 4), cs = K141_LE32 (t + 8);
			if (coff < tab + 20u * nb || coff > n - hp || cs > n - hp - coff)
				return 0;
		}
		return head < n ? head : 0;
	}
	return 0;
#undef K141_LE16
#undef K141_LE32
}

/* give back a buffer's tail in place: newlib's realloc shrinks a chunk where it is; the IL pool's last allocation is rewound (any other
 * pool buffer keeps its space: 0). 1 = the buffer now holds head + 1 bytes (the terminating 0 read_file writes). */
static int k141_shrink (char **buf, unsigned size, unsigned head)
{
	if (in_il_pool (*buf)) {
		unsigned start = (unsigned) (*buf - g_il_pool), end = start + ((size + 1u + 16u) & ~15u), nend = start + ((head + 1u + 16u) & ~15u);
		if (!__atomic_compare_exchange_n (&g_il_pool_used, &end, nend, 0, __ATOMIC_ACQ_REL, __ATOMIC_RELAXED))
			return 0;
	} else {
		char *nb = (char *) realloc (*buf, head + 1u);
		if (!nb)
			return 0;
		*buf = nb;
	}
	(*buf) [head] = 0;
	return 1;
}

/* an ILZ form just read whole (and checked): its head kept, the rest given back. 1 = trimmed (*kept = the head's length) */
static int k141_ilz_trim (char **buf, unsigned size, unsigned *kept)
{
	*kept = size;
	if (!k141_ilz_on ())
		return 0;
	unsigned h = k141_ilz_head_len ((const unsigned char *) *buf, size);
	if (!h || !k141_shrink (buf, size, h)) {
		__atomic_add_fetch (&g_k141_untrimmed, 1u, __ATOMIC_RELAXED);
		return 0;
	}
	*kept = h;
	return 1;
}

/* preload_hook, before mono_image_open_from_data* of a trimmed head: the runtime learns where the rest lies. 0 = refused (the caller then
 * cannot open the head: it reads the whole file again) */
static int k141_ilz_register (const void *data, unsigned kept, unsigned full, const char *path, unsigned long long base)
{
	if (!mono_shepherd_k141_ilz_card || !mono_shepherd_k141_ilz_card (data, kept, full, path, base)) {
		g_k141_noreg++;
		return 0;
	}
	g_k141_heads++;
	g_k141_head_kib += (full - kept) / 1024u;
	return 1;
}
static void k141_ilz_unregister (const void *data) { if (mono_shepherd_k141_ilz_uncard) mono_shepherd_k141_ilz_uncard (data); }

static int k141_is_bundle (const char *path);
static int k141_fd_find (const char *path)   /* (under g_k141_fd_lock) */
{
	for (int i = 0; i < K141_FDS; i++)
		if (g_k141_fd [i].fd > 0 && !strcmp (g_k141_fd [i].path, path))
			return i;
	return -1;
}
/* one positional read, through the fd table (fresh = a private open, the table's file not used: the re-read of bytes that did not check);
 * -1 = the file did not open / the read came back short. No sceIo call runs under the table's lock. */
static int k141_pread (const char *path, unsigned long long off, void *dst, unsigned n, int fresh)
{
	int hit = 0;
	if (g_k141_failtest) {   /* (TEST ONLY: SHEPHERD_K141_ILZ_FAILTEST -- the n-th read on, or only the n-th; the IL bundle's, or with ",all" every file's) */
		unsigned seq = __atomic_add_fetch (&g_k141_failtest_n, 1u, __ATOMIC_RELAXED);
		hit = (g_k141_failtest_once ? seq == g_k141_failtest : seq >= g_k141_failtest) && (g_k141_failtest_all || k141_is_bundle (path));
		if (hit && !g_k141_failtest_flip)
			return -1;
	}
	int slot = -1, priv = 0;
	SceUID fd = -1, spare = -1;
	if (!fresh && strlen (path) < sizeof (g_k141_fd [0].path)) {
		pthread_mutex_lock (&g_k141_fd_lock);
		slot = k141_fd_find (path);
		if (slot >= 0) {
			g_k141_fd [slot].users++;
			g_k141_fd [slot].tick = ++g_k141_fd_tick;
			fd = g_k141_fd [slot].fd;
		}
		pthread_mutex_unlock (&g_k141_fd_lock);
		if (slot < 0) {   /* not open: opened here, outside the lock, then entered (or kept private when every slot is in use) */
			SceUID nfd = sceIoOpen (path, SCE_O_RDONLY, 0);
			__atomic_add_fetch (&g_k141_rd_opens, 1u, __ATOMIC_RELAXED);
			if (nfd > 0) {
				pthread_mutex_lock (&g_k141_fd_lock);
				slot = k141_fd_find (path);
				if (slot >= 0) {   /* (another thread opened it meanwhile: that one is used, this one closed) */
					g_k141_fd [slot].users++;
					g_k141_fd [slot].tick = ++g_k141_fd_tick;
					fd = g_k141_fd [slot].fd;
					spare = nfd;
				} else {
					for (int i = 0; i < K141_FDS; i++)   /* a free slot, else the least recently used one no read is using */
						if (!g_k141_fd [i].users && (slot < 0 || g_k141_fd [i].fd <= 0 || (g_k141_fd [slot].fd > 0 && g_k141_fd [i].tick < g_k141_fd [slot].tick)))
							slot = i;
					if (slot >= 0) {
						spare = g_k141_fd [slot].fd;   /* (the slot's old file: no read uses it, nobody can find it after this) */
						g_k141_fd [slot].fd = nfd;
						snprintf (g_k141_fd [slot].path, sizeof (g_k141_fd [slot].path), "%s", path);
						g_k141_fd [slot].users = 1;
						g_k141_fd [slot].tick = ++g_k141_fd_tick;
					} else
						priv = 1;
					fd = nfd;
				}
				pthread_mutex_unlock (&g_k141_fd_lock);
				if (spare > 0)
					sceIoClose (spare);
			}
		}
	}
	if (fd <= 0 && slot < 0 && !priv) {   /* (fresh, a path too long for the table, or the table's open failed: a private open) */
		fd = sceIoOpen (path, SCE_O_RDONLY, 0);
		__atomic_add_fetch (&g_k141_rd_opens, 1u, __ATOMIC_RELAXED);
		priv = 1;
	}
	if (priv)
		__atomic_add_fetch (&g_k141_rd_private, 1u, __ATOMIC_RELAXED);
	int r = -1;
	if (fd > 0) {
		unsigned done = 0;
		while (done < n) {
			int k = sceIoPread (fd, (char *) dst + done, n - done, (SceOff) (off + done));
			if (k <= 0)
				break;
			done += (unsigned) k;
		}
		r = done == n ? 0 : -1;
	}
	if (priv) {
		if (fd > 0)
			sceIoClose (fd);
	} else if (slot >= 0) {
		SceUID drop = -1;
		pthread_mutex_lock (&g_k141_fd_lock);
		g_k141_fd [slot].users--;
		if (r && !g_k141_fd [slot].users) {   /* (a failed read: the next one opens the file again) */
			drop = g_k141_fd [slot].fd;
			g_k141_fd [slot].fd = 0;
			g_k141_fd [slot].path [0] = 0;
		}
		pthread_mutex_unlock (&g_k141_fd_lock);
		if (drop > 0)
			sceIoClose (drop);
	}
	if (hit && !r && n)   /* (TEST ONLY: ",flip" -- the bytes come back with one changed and no error) */
		((unsigned char *) dst) [n / 2] ^= 0x5a;
	return r;
}

static int k10_ilb_loose_of (const char *path, unsigned long long off, char *loose, size_t cap, unsigned long long *loff);   /* k10_ilb.inc.c */
static int k10_ilb_is_bundle (const char *path);   /* k10_ilb.inc.c */

static int k141_is_bundle (const char *path) { return k10_ilb_is_bundle (path); }
static void k141_end (const char *tag);

/* a host read's time in the counters (the CP / END lines) */
static void k141_rd_account (SceUInt64 t0, unsigned n)
{
	SceUInt64 dt = sceKernelGetProcessTimeWide () - t0;
	__atomic_add_fetch (&g_k141_rd_n, 1u, __ATOMIC_RELAXED);
	__atomic_add_fetch (&g_k141_rd_us, (unsigned long long) dt, __ATOMIC_RELAXED);
	__atomic_add_fetch (&g_k141_rd_bytes, (unsigned long long) n, __ATOMIC_RELAXED);
	unsigned long long mx = __atomic_load_n (&g_k141_rd_max_us, __ATOMIC_RELAXED);
	while (dt > mx && !__atomic_compare_exchange_n (&g_k141_rd_max_us, &mx, (unsigned long long) dt, 1, __ATOMIC_RELAXED, __ATOMIC_RELAXED))
		;
	mx = __atomic_load_n (&g_k141_rd_win_max_us, __ATOMIC_RELAXED);   /* (kit 14.3 ilmem: the same for the checkpoint window) */
	while (dt > mx && !__atomic_compare_exchange_n (&g_k141_rd_win_max_us, &mx, (unsigned long long) dt, 1, __ATOMIC_RELAXED, __ATOMIC_RELAXED))
		;
}

/* the runtime's card reader (called WITHOUT the runtime's ILZ lock, in the caller's GC state -- GC-unsafe in the transforms: it never calls into
 * Mono and never waits on anything a collection could hold, and no sceIo call runs under the fd table's lock, so a stop-the-world waits at most
 * for the reads (and opens) already in flight on the card; it does not enter a GC-safe region itself: a caller may hold a runtime lock that a
 * thread still running needs before its next safepoint). A failed read is tried again; a block of the IL bundle then comes from the entry's own
 * loose file (the bundle was verified equal to it); then a FAIL line and the session's clean red END. */
static int k141_ilz_read (const char *path, unsigned long long off, void *dst, unsigned n)
{
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	int r = k141_pread (path, off, dst, n, 0);
	if (r) {
		__atomic_add_fetch (&g_k141_rd_retries, 1u, __ATOMIC_RELAXED);
		r = k141_pread (path, off, dst, n, 0);
	}
	if (r) {
		char loose [200];
		unsigned long long loff = 0;
		if (k10_ilb_loose_of (path, off, loose, sizeof loose, &loff) && !k141_pread (loose, loff, dst, n, 0)) {
			r = 0;
			__atomic_add_fetch (&g_k141_rd_alt, 1u, __ATOMIC_RELAXED);
			LOG ("WARN K141 ilz: a block of %u B at %llu of %s did not read: read from %s instead", n, off, path, loose);
		}
	}
	k141_rd_account (t0, n);
	if (r) {
		__atomic_add_fetch (&g_k141_rd_fail, 1u, __ATOMIC_RELAXED);
		LOG ("FAIL K141 ilz: a compressed-IL block of %u B at %llu of %s could not be read from the card (twice, and no other copy): the session ends here, cleanly "
		     "(the method needing it would have no body); SHEPHERD_K141_OFF=1 keeps every ILZ form whole in memory", n, off, path);
		k141_end ("FAIL END");
		end_run_now ("compressed IL could not be read from the card (K141 ilz)");   /* (never returns: the red END, the logs kept, the process exits) */
	}
	return r;
}

/* the runtime's second chance for a block that read WITHOUT an error but whose bytes did not check (unpacked: its recorded size, its CRC-32;
 * the runtime keeps no such bytes). attempt 1 = the card again through a fresh open of the file (not the table's handle); 2 = the IL bundle
 * entry's own loose file (the bundle was verified equal to it; also taken at 1 when the fresh read fails); with nothing left to try -- or a third
 * time -- the FAIL line and the session's clean red END (never returns). 0 = dst holds a new copy (the runtime checks it again). Same thread
 * and GC state as k141_ilz_read. */
static int k141_ilz_reread (const char *path, unsigned long long off, void *dst, unsigned n, int attempt)
{
	__atomic_add_fetch (&g_k141_rd_bad, 1u, __ATOMIC_RELAXED);
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	char loose [200];
	unsigned long long loff = 0;
	const char *from = NULL;
	int r = -1;
	if (attempt == 1) {
		r = k141_pread (path, off, dst, n, 1);
		from = "the card (the file opened afresh)";
	}
	if (r && attempt <= 2 && k10_ilb_loose_of (path, off, loose, sizeof loose, &loff)) {
		r = k141_pread (loose, loff, dst, n, 0);
		from = loose;
		if (!r)
			__atomic_add_fetch (&g_k141_rd_bad_alt, 1u, __ATOMIC_RELAXED);
	}
	k141_rd_account (t0, n);
	if (!r) {
		LOG ("WARN K141 ilz: a block of %u B at %llu of %s read without an error but its bytes did not check (the block's size / CRC-32): read again from %s (try %d)",
		     n, off, path, from, attempt);
		return 0;
	}
	__atomic_add_fetch (&g_k141_rd_fail, 1u, __ATOMIC_RELAXED);
	LOG ("FAIL K141 ilz: a compressed-IL block of %u B at %llu of %s read with wrong bytes (its size / CRC-32 did not check, %d time(s)) and no good copy: the session "
	     "ends here, cleanly (the method needing it would have no body); SHEPHERD_K141_OFF=1 keeps every ILZ form whole in memory", n, off, path, attempt);
	k141_end ("FAIL END");
	end_run_now ("compressed IL read from the card did not check (K141 ilz)");   /* (never returns) */
	return -1;
}

/* every checkpoint: the card reads so far (the device's numbers: where in the route the first-call reads fall) */
static void k141_cp_line (const char *tag)
{
	if (!(g_k141_rows & K141_ROW_ILZ))
		return;
	LOG ("%s k141 ilz: %u heads (%u KiB on the card), %u card reads %llu KiB %.1f ms (slowest %.2f ms), %u file opens, %d zcache hits, %u bad bytes read again, %u FAILED", tag,
	     g_k141_heads, g_k141_head_kib, g_k141_rd_n, g_k141_rd_bytes / 1024u, (double) g_k141_rd_us / 1000.0, (double) g_k141_rd_max_us / 1000.0, g_k141_rd_opens,
	     &mono_shepherd_k141_ilz_zhits ? mono_shepherd_k141_ilz_zhits : -1, g_k141_rd_bad, g_k141_rd_fail);
}

/* the END checkpoint (after k10a_end) */
static void k141_end (const char *tag)
{
	if (g_k141_rows & (K141_ROW_PARAMS | K141_ROW_CODE))
		LOG ("K141 interp (%s): param types shared %d KiB; code buffers' tails given back %d KiB (%d KiB could not be: something was allocated after them)", tag,
		     mono_vita_k141_params_shared / 1024, mono_vita_k141_code_trimmed / 1024, mono_vita_k141_code_untrimmed / 1024);
	if (g_k141_rows & K141_ROW_BITMAPS)
		LOG ("K141 bitmaps (%s): %d interface tables kept (%d KiB) -- of them %d interface bitmaps (%d KiB), the rest packed interface arrays and offset tables; "
		     "%d tables handed out again (%d KiB not made)", tag, mono_vita_k141_bm_made, mono_vita_k141_bm_kept_bytes / 1024,
		     &mono_vita_k141_bm_made_bitmaps ? mono_vita_k141_bm_made_bitmaps : -1, &mono_vita_k141_bm_kept_bitmap_bytes ? mono_vita_k141_bm_kept_bitmap_bytes / 1024 : -1,
		     mono_vita_k141_bm_shared, mono_vita_k141_bm_shared_bytes / 1024);
	if (!(g_k141_rows & K141_ROW_ILZ))
		return;
	unsigned rd = g_k141_rd_n;
	LOG ("K141 ilz (%s): %u ILZ forms opened from their head (%u KiB of compressed blocks left on the card; %u not trimmed, %u not registered); the runtime opened %d of them, "
	     "read %d block(s) from the card (%d KiB; %u reads by the host: %.1f ms in all, %.2f ms each, the slowest %.2f ms; %u retried, %u from the loose file, %u file opens, %u private opens, "
	     "%d read(s) whose bytes did not check -- %u read again, %u of them from the loose file --, %u FAILED), "
	     "%d compressed-cache hit(s), %d read(s) another thread had done, %d read error(s) seen by the runtime",
	     tag, g_k141_heads, g_k141_head_kib, g_k141_untrimmed, g_k141_noreg, &mono_shepherd_k141_ilz_card_images ? mono_shepherd_k141_ilz_card_images : -1,
	     &mono_shepherd_k141_ilz_reads ? mono_shepherd_k141_ilz_reads : -1, &mono_shepherd_k141_ilz_read_bytes ? mono_shepherd_k141_ilz_read_bytes / 1024 : -1,
	     rd, (double) g_k141_rd_us / 1000.0, rd ? (double) g_k141_rd_us / 1000.0 / rd : 0.0, (double) g_k141_rd_max_us / 1000.0, g_k141_rd_retries, g_k141_rd_alt,
	     g_k141_rd_opens, g_k141_rd_private, &mono_shepherd_k141_ilz_bad_reads ? mono_shepherd_k141_ilz_bad_reads : -1, g_k141_rd_bad, g_k141_rd_bad_alt,
	     g_k141_rd_fail, &mono_shepherd_k141_ilz_zhits ? mono_shepherd_k141_ilz_zhits : -1,
	     &mono_shepherd_k141_ilz_dup_reads ? mono_shepherd_k141_ilz_dup_reads : -1, &mono_shepherd_k141_ilz_read_errors ? mono_shepherd_k141_ilz_read_errors : -1);
}
