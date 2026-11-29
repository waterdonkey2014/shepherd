/* SHEPHERD-VITA kit 14.3, track ilmem (vita/notes/kit14-3-ilmem.md): code text let go once translated -- the host side of
 * vita/patches/k143-ilbody.patch. Included by host.c after k141_rtmem.inc.c; configured in main right after k141_config (), before the IL
 * bundle's reader and the Mono thread (the runtime reads the switch once, at the first compressed body).
 *
 * The row (exact: a reader sees the bytes it saw before; ON by default):
 *   an IL body unpacked from a compressed block (kit #10's ILZ form; the blocks on the card since kit 14.1 row C) used to stay in memory for
 *   the life of the process. Now its readers take a lease -- the interpreter's transform and its inliner, the baseline JIT, reflection, the
 *   exception paths: every one parses a transient method header and frees it --, and a body nobody holds is freed after a short wait on an
 *   idle list. A later reader (a re-transform after tiering, another caller inlining it, the JIT compiling it, a stack trace) gets the body
 *   again through the same checked path: the block from the small caches or the card, its recorded size and CRC-32, the same bytes.
 *   SHEPHERD_K143_ILMEM=0            the row off = kit 14.2 (every unpacked body kept for the process)
 *   SHEPHERD_K143_IL_KEEP_KIB=<n>    the idle list's budget (default K143_IL_KEEP_KIB; 0 = a body is freed as its last reader ends)
 * Test only: SHEPHERD_K143_IL_TRACE=1 (a stderr line per lease / release / free: the keep study), SHEPHERD_K143_IL_POISON=1 (a freed body's
 * bytes are overwritten before the memory goes back: with SHEPHERD_K143_IL_KEEP_KIB=0 a reader that kept a pointer past its lease fails
 * loudly instead of reading old bytes; with a budget the idle list hides a late reader for a while), SHEPHERD_K143_IL_NEGCTL=1 (the poison
 * arm's negative control: every header's lease ends as it is parsed -- a stale reader planted on purpose; the run must fail).
 * A runtime without the patch (weak symbols, NULL): no row; the line says so.
 * Lines: "K143 ILMEM ..." at the start; "<tag> k143 il: ..." at every checkpoint (row on); "<tag> k143 il window (since <tag>): ..." at every
 * checkpoint and END in BOTH modes -- the IL card reads (count, ms, the slowest) and block unpacks (count, ms, the slowest) of that window,
 * so a walk's checkpoints give the device's own cost of IL reads per stretch of play (the row adds re-reads of bodies it let go);
 * "K143 il (<tag>): ..." at each END. Depends on kit 14's inline-header row (SHEPHERD_K14_NEWLIB / SHEPHERD_K14_OFF bit 0x4): without it the
 * interpreter never frees an inlined callee's header, so that body's lease never ends (kept, counted "held"; the first CP line says so). */
extern int mono_shepherd_k143_il_on __attribute__ ((weak)), mono_shepherd_k143_il_trace __attribute__ ((weak)), mono_shepherd_k143_il_poison __attribute__ ((weak));
extern unsigned mono_shepherd_k143_il_keep_kib __attribute__ ((weak));
extern volatile int mono_shepherd_k143_il_mode __attribute__ ((weak)), mono_shepherd_k143_il_leases __attribute__ ((weak)),
	mono_shepherd_k143_il_idle_hits __attribute__ ((weak)), mono_shepherd_k143_il_live_hits __attribute__ ((weak)),
	mono_shepherd_k143_il_freed __attribute__ ((weak)), mono_shepherd_k143_il_freed_bytes __attribute__ ((weak)),
	mono_shepherd_k143_il_live __attribute__ ((weak)), mono_shepherd_k143_il_live_bytes __attribute__ ((weak)),
	mono_shepherd_k143_il_peak_bytes __attribute__ ((weak)), mono_shepherd_k143_il_idle_bytes __attribute__ ((weak)),
	mono_shepherd_k143_il_pinned __attribute__ ((weak)), mono_shepherd_k143_il_pinned_bytes __attribute__ ((weak)),
	mono_shepherd_k143_il_errors __attribute__ ((weak)), mono_shepherd_k143_il_held __attribute__ ((weak));
extern volatile int mono_shepherd_k10_ilz_bodies __attribute__ ((weak)), mono_shepherd_k10_ilz_body_bytes __attribute__ ((weak)),
	mono_shepherd_k10_ilz_inflates __attribute__ ((weak));
void mono_shepherd_k143_il_mark (const char *tag) __attribute__ ((weak));   /* test only: a phase mark in the trace (and its flush) */
/* the unpacks' time (both modes; the runtime calls the host's clock) and the negative control (test only) */
extern unsigned long long (*mono_shepherd_k143_il_clock_us) (void) __attribute__ ((weak));
extern volatile int mono_shepherd_k143_il_unpack_us __attribute__ ((weak)), mono_shepherd_k143_il_unpack_win_max_us __attribute__ ((weak));
extern int mono_shepherd_k143_il_negctl __attribute__ ((weak));
extern unsigned mono_vita_k14_flags __attribute__ ((weak));   /* vita/patches/k14-newlib.patch: bit 0x4 = an inlined callee's header is freed */

#ifndef K143_IL_KEEP_KIB
#define K143_IL_KEEP_KIB 128u
#endif
#define K143_IL_KEEP_MAX_KIB 65536u   /* (64 MiB: far above anything a route unpacks -- 842 KiB on the walk + fight; and keep * 1024 cannot wrap) */
static int g_k143_on, g_k143_done, g_k143_have, g_k143_mode_warned, g_k143_inl_noted;
/* the window line's last checkpoint (card reads: kit 14.1's counters in k141_rtmem.inc.c; unpacks / bodies: the runtime's) */
static unsigned g_k143_w_rd_n;
static unsigned long long g_k143_w_rd_us;
static int g_k143_w_unp_n, g_k143_w_unp_us, g_k143_w_made, g_k143_w_freed, g_k143_unp_max_us;
static char g_k143_w_tag [24] = "start";

static unsigned long long k143_clock_us (void) { return (unsigned long long) sceKernelGetProcessTimeWide (); }

/* SHEPHERD_K143_IL_KEEP_KIB: 1 = a whole number of KiB from 0 to K143_IL_KEEP_MAX_KIB in *out (blanks / a CR around it allowed); 0 = unset;
 * -1 = anything else (a typo, a sign, a number too large: *out untouched, the default stays and a WARN line says so) */
static int k143_keep_parse (const char *k, unsigned *out)
{
	if (!k || !*k)
		return 0;
	while (*k == ' ' || *k == '\t')
		k++;
	unsigned v = 0, digits = 0;
	for (; *k >= '0' && *k <= '9'; k++, digits++) {
		v = v * 10u + (unsigned) (*k - '0');
		if (v > K143_IL_KEEP_MAX_KIB)
			return -1;
	}
	while (*k == ' ' || *k == '\t' || *k == '\r' || *k == '\n')
		k++;
	if (!digits || *k)
		return -1;
	*out = v;
	return 1;
}

/* main, right after k141_config () */
static void k143_config (void)
{
	if (g_k143_done)
		return;
	g_k143_done = 1;
	const char *v = getenv ("SHEPHERD_K143_ILMEM");
	int have = &mono_shepherd_k143_il_on && &mono_shepherd_k143_il_keep_kib;
	g_k143_have = have;
	g_k143_on = have && !(v && !strcmp (v, "0"));
	unsigned keep = K143_IL_KEEP_KIB;
	const char *k = getenv ("SHEPHERD_K143_IL_KEEP_KIB");
	if (k143_keep_parse (k, &keep) < 0)
		LOG ("WARN K143 ILMEM: SHEPHERD_K143_IL_KEEP_KIB=%s is not a whole number of KiB from 0 to %u -- the default %u KiB is used", k, K143_IL_KEEP_MAX_KIB, K143_IL_KEEP_KIB);
	if (have && &mono_shepherd_k143_il_clock_us)
		mono_shepherd_k143_il_clock_us = k143_clock_us;   /* (both modes: the window line's unpack time) */
	int trace = 0, poison = 0, negctl = 0;
	if (g_k143_on) {
		mono_shepherd_k143_il_keep_kib = keep;
		const char *t = getenv ("SHEPHERD_K143_IL_TRACE");
		if (t && !strcmp (t, "1") && &mono_shepherd_k143_il_trace)
			mono_shepherd_k143_il_trace = trace = 1;
		t = getenv ("SHEPHERD_K143_IL_POISON");
		if (t && !strcmp (t, "1") && &mono_shepherd_k143_il_poison)
			mono_shepherd_k143_il_poison = poison = 1;
		t = getenv ("SHEPHERD_K143_IL_NEGCTL");
		if (t && !strcmp (t, "1") && &mono_shepherd_k143_il_negctl)
			mono_shepherd_k143_il_negctl = negctl = 1;
		mono_shepherd_k143_il_on = 1;
	}
	if (g_k143_on)
		LOG ("K143 ILMEM ON (kit 14.3 ilmem; SHEPHERD_K143_ILMEM=0 = kit 14.2): an unpacked IL body is let go once its reader is done -- kept idle up to %u KiB "
		     "(SHEPHERD_K143_IL_KEEP_KIB), then freed; a later reader gets it again from the small caches or the card, checked as before%s%s%s", keep,
		     trace ? "; TEST: a stderr line per lease / release / free (SHEPHERD_K143_IL_TRACE=1)" : "",
		     poison ? "; TEST: a freed body's bytes are overwritten first (SHEPHERD_K143_IL_POISON=1)" : "",
		     negctl ? "; NEGATIVE CONTROL: every header's lease ends as it is parsed, a stale reader planted on purpose -- this run must fail (SHEPHERD_K143_IL_NEGCTL=1)" : "");
	else
		LOG ("K143 ILMEM off (%s): every unpacked IL body is kept for the process, as kit 14.2", have ? "SHEPHERD_K143_ILMEM=0" : "no k143-ilbody.patch in this runtime");
}

/* every checkpoint and END, both modes: the IL card reads and block unpacks since the last one (the row's cost lands here: its re-reads) */
static void k143_window_line (const char *tag)
{
	if (!g_k143_have)
		return;
	unsigned rn = g_k141_rd_n;
	unsigned long long rus = g_k141_rd_us, rmax = __atomic_exchange_n (&g_k141_rd_win_max_us, 0ull, __ATOMIC_RELAXED);
	int un = &mono_shepherd_k10_ilz_inflates ? mono_shepherd_k10_ilz_inflates : 0;
	int uus = &mono_shepherd_k143_il_unpack_us ? mono_shepherd_k143_il_unpack_us : 0;
	int umax = &mono_shepherd_k143_il_unpack_win_max_us ? __atomic_exchange_n (&mono_shepherd_k143_il_unpack_win_max_us, 0, __ATOMIC_RELAXED) : 0;
	int made = &mono_shepherd_k10_ilz_bodies ? mono_shepherd_k10_ilz_bodies : 0, freed = g_k143_on ? mono_shepherd_k143_il_freed : 0;
	LOG ("%s k143 il window (since %s): %u IL card reads %.1f ms (slowest %.2f ms), %d block unpacks %.1f ms (slowest %.2f ms), %d bodies unpacked, %d freed",
	     tag, g_k143_w_tag, rn - g_k143_w_rd_n, (double) (rus - g_k143_w_rd_us) / 1000.0, (double) rmax / 1000.0, un - g_k143_w_unp_n,
	     (double) (uus - g_k143_w_unp_us) / 1000.0, (double) umax / 1000.0, made - g_k143_w_made, freed - g_k143_w_freed);
	g_k143_w_rd_n = rn; g_k143_w_rd_us = rus; g_k143_w_unp_n = un; g_k143_w_unp_us = uus; g_k143_w_made = made; g_k143_w_freed = freed;
	if (umax > g_k143_unp_max_us)
		g_k143_unp_max_us = umax;
	snprintf (g_k143_w_tag, sizeof (g_k143_w_tag), "%s", tag);
}

/* every checkpoint (beside k141's line) */
static void k143_cp_line (const char *tag)
{
	k143_window_line (tag);
	if (!g_k143_on)
		return;
	if (!g_k143_mode_warned && mono_shepherd_k143_il_mode == 0) {   /* (the runtime decides once, at its first compressed body) */
		g_k143_mode_warned = 1;
		LOG ("WARN K143 ILMEM: the runtime read the row's switch before k143_config set it (a compressed body was read earlier: a start-order change?) -- "
		     "this run is kit 14.2's path (mode 0), whatever the start line says");
	}
	if (!g_k143_inl_noted) {
		g_k143_inl_noted = 1;
		if (!&mono_vita_k14_flags || !(mono_vita_k14_flags & 0x4u))
			LOG ("K143 ILMEM note: kit 14's inline-header row is off (SHEPHERD_K14_NEWLIB=0, or SHEPHERD_K14_OFF with 0x4): the interpreter never frees an inlined "
			     "callee's header, so that body's lease never ends -- it stays for the process and is counted 'held' at END (not an error; the row frees less)");
	}
	if (mono_shepherd_k143_il_mark)
		mono_shepherd_k143_il_mark (tag);
	LOG ("%s k143 il: %d unpacked bodies in memory (%d KiB; most at once %d KiB), of them idle %d KiB and kept for the process %d (%d KiB); "
	     "%d unpacked so far (%d KiB), %d freed (%d KiB); %d leases (%d held now; %d found the body idle, %d in use), errors %d", tag,
	     mono_shepherd_k143_il_live, mono_shepherd_k143_il_live_bytes / 1024, mono_shepherd_k143_il_peak_bytes / 1024, mono_shepherd_k143_il_idle_bytes / 1024,
	     mono_shepherd_k143_il_pinned, mono_shepherd_k143_il_pinned_bytes / 1024,
	     &mono_shepherd_k10_ilz_bodies ? mono_shepherd_k10_ilz_bodies : -1, &mono_shepherd_k10_ilz_body_bytes ? mono_shepherd_k10_ilz_body_bytes / 1024 : -1,
	     mono_shepherd_k143_il_freed, mono_shepherd_k143_il_freed_bytes / 1024, mono_shepherd_k143_il_leases, mono_shepherd_k143_il_held,
	     mono_shepherd_k143_il_idle_hits, mono_shepherd_k143_il_live_hits, mono_shepherd_k143_il_errors);
}

/* the END checkpoint (after k141_end) */
static void k143_end (const char *tag)
{
	if (strcmp (g_k143_w_tag, tag))   /* (host.c's END checkpoint has just printed this tag's window line through k143_cp_line) */
		k143_window_line (tag);
	if (g_k143_on && mono_shepherd_k143_il_mark)
		mono_shepherd_k143_il_mark (tag);
	if (g_k143_have)
		LOG ("K143 il (%s) unpacks: %d block unpacks in all, %.1f ms (the slowest %.2f ms)", tag, &mono_shepherd_k10_ilz_inflates ? mono_shepherd_k10_ilz_inflates : -1,
		     &mono_shepherd_k143_il_unpack_us ? mono_shepherd_k143_il_unpack_us / 1000.0 : -1.0, g_k143_unp_max_us / 1000.0);
	if (g_k143_on && mono_shepherd_k143_il_mode != 1)
		LOG ("WARN K143 il (%s): mode %d -- the row never ran in this session (the runtime decided before the host's switch, or no compressed body was read)", tag,
		     mono_shepherd_k143_il_mode);
	if (!g_k143_on) {
		LOG ("K143 il (%s): row off -- %d unpacked bodies kept for the process (%d KiB), as kit 14.2", tag,
		     &mono_shepherd_k10_ilz_bodies ? mono_shepherd_k10_ilz_bodies : -1, &mono_shepherd_k10_ilz_body_bytes ? mono_shepherd_k10_ilz_body_bytes / 1024 : -1);
		return;
	}
	LOG ("K143 il (%s): mode %d; %d unpacked bodies in memory at the end (%d B; most at once %d B), idle %d B, kept for the process %d (%d B); "
	     "%d bodies unpacked in all (%d KiB: a body freed and wanted again is unpacked again), %d freed (%d KiB); %d leases, %d still held, "
	     "%d found the body idle, %d found it in use; %d error(s) (a release without a lease: must be 0)", tag,
	     mono_shepherd_k143_il_mode, mono_shepherd_k143_il_live, mono_shepherd_k143_il_live_bytes, mono_shepherd_k143_il_peak_bytes, mono_shepherd_k143_il_idle_bytes,
	     mono_shepherd_k143_il_pinned, mono_shepherd_k143_il_pinned_bytes,
	     &mono_shepherd_k10_ilz_bodies ? mono_shepherd_k10_ilz_bodies : -1, &mono_shepherd_k10_ilz_body_bytes ? mono_shepherd_k10_ilz_body_bytes / 1024 : -1,
	     mono_shepherd_k143_il_freed, mono_shepherd_k143_il_freed_bytes / 1024, mono_shepherd_k143_il_leases, mono_shepherd_k143_il_held,
	     mono_shepherd_k143_il_idle_hits, mono_shepherd_k143_il_live_hits, mono_shepherd_k143_il_errors);
}
