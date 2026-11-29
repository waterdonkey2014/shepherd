/* SHEPHERD-VITA kit 14.4, track runonce (vita/notes/kit14-4-runonce.md): run-once code let go after the load -- the host side of
 * vita/patches/k144-runonce.patch. Included by host.c after k143_ilmem.inc.c; configured in main right after k143_config (), before the Mono
 * thread (the runtime reads the switch at each transform; a method transformed before it is simply not part of the row).
 *
 * The row (exact: a method let go is transformed again from its IL on its next call, the way its first call did; a method that is moved runs
 * the same code bytes from another address; ON by default):
 *   the interpreter turns a method's IL into its own code at the first call and kept that code for the life of the process. Much of it runs
 *   only while something loads. With the row on a method's first-tier code goes into the row's own 16 KiB slabs ("the nursery"). At a quiet
 *   moment after more of it was made (below) the host asks the runtime for a sweep: with every thread stopped, each block that has been
 *   through a sweep before and that no thread's frames or stacks hold is judged -- not entered since that sweep: let go (with the method's
 *   two offset tables); entered: its code copied into kept memory. A slab with no block left goes back to newlib whole. The optimized
 *   tier's code (methods that ran 1,000 times), dynamic methods and the methods' records are not touched.
 * When (game-neutral: the host only looks at how much first-tier code the runtime made): at the 50-frame heartbeat, once the first-tier
 * code made since the last round passes SHEPHERD_K144_GROW_KIB (a load happened) and SHEPHERD_K144_SETTLE_S seconds have gone by, the
 * round's first sweep (it notes every new block's entry count and judges the blocks an earlier sweep noted); SHEPHERD_K144_WINDOW_S seconds
 * later the next sweep judges what that one noted -- and so on, a window apart, while a sweep still notes new blocks and the nursery holds
 * SHEPHERD_K144_TAIL_KIB or more. Then nothing until the code grows again. Seconds of the process's own clock, not frames: "not entered
 * for a minute" means the same at the menu's ~20 frames a second and in play's ~6. A load is one long frame: no sweep falls inside it, and
 * the first heartbeat after it judges with the load between the two sweeps.
 *   SHEPHERD_K144_SETTLE=<frames> / SHEPHERD_K144_WINDOW=<frames>: either one set = the same schedule counted in FRAMES (settle 100, window
 *   300 unless set): a VLX run's sweeps then fall on the same frames every time (the gates' arms).
 *   SHEPHERD_K144_RUNONCE=0        the row off = kit 14.3 (the code in the memory manager, kept for the process)
 *   SHEPHERD_K144_GROW_KIB=<n>     default 128      SHEPHERD_K144_SETTLE_S=<s> default 15      SHEPHERD_K144_WINDOW_S=<s> default 60
 *   SHEPHERD_K144_TAIL_KIB=<n>     default 64
 *   SHEPHERD_K144_MIN=<bytes>      a method's code under this stays in the memory manager (default 32: the block's header is 24 bytes)
 * Test only: SHEPHERD_K144_EVERY=<frames> (a sweep at every heartbeat that many frames after the last, whatever grew),
 * SHEPHERD_K144_ALL=1 (every block nothing holds is let go at every sweep, entered or not, again and again: the strict arm -- each method is
 * transformed over and over), SHEPHERD_K144_MOVEALL=1 (every block nothing holds is moved at its first sweep: every method then runs from
 * a copy), SHEPHERD_K144_POISON=1 (a block's code is overwritten with an invalid opcode as it is let go or moved),
 * SHEPHERD_K144_DEEP=<n> (with ALL or MOVEALL: a sweep also from INSIDE the interpreter, at the end of every n-th transform, on whatever
 * thread, with its callers running -- the heartbeat's sweeps find almost no interpreted frame; this is where the stack rule is asked),
 * SHEPHERD_K144_NEGCTL=1 (the negative control, must FAIL -- use it with DEEP: the stacks are not read, so code that is running is let go
 * or moved away), SHEPHERD_K144_NOKEPT=1|2 (verify round: the path newlib takes when it refuses memory -- 1: the sweep's one kept chunk is
 * taken as refused, so the blocks to move get a chunk each; 2: every kept allocation is taken as refused, so they are let go instead).
 * A runtime without the patch (weak symbols, NULL): no row; the line says so.
 * Lines: "K144 RUNONCE ..." at the start; "K144 sweep f<frame> ..." at each sweep, with where its time went (the stop -- the GC lock and
 * every thread to a safepoint -- and of it the collections it waited for; the lists, the stacks, the moves, the restart; the call into and
 * out of the runtime, and the collections that ended during the call); "<tag> k144 runonce:
 * ..." at every checkpoint; "K144 runonce (<tag>): ..." at END. WARN K144 lines (verify round): a sweep that newlib refused memory (the kept
 * chunk, the lists, the offset tables' list: what the sweep did instead); at END, the row ON with code made and no heartbeat ever reaching
 * the row (no sweep can run: the nursery holds every block -- a net memory cost over kit 14.3). */
extern int mono_shepherd_k144_on __attribute__ ((weak)), mono_shepherd_k144_poison __attribute__ ((weak)), mono_shepherd_k144_negctl __attribute__ ((weak));
extern unsigned mono_shepherd_k144_min_bytes __attribute__ ((weak));
extern volatile int mono_shepherd_k144_live __attribute__ ((weak)), mono_shepherd_k144_live_bytes __attribute__ ((weak)),
	mono_shepherd_k144_made __attribute__ ((weak)), mono_shepherd_k144_made_bytes __attribute__ ((weak)),
	mono_shepherd_k144_freed __attribute__ ((weak)), mono_shepherd_k144_freed_bytes __attribute__ ((weak)),
	mono_shepherd_k144_freed_tabs __attribute__ ((weak)), mono_shepherd_k144_again __attribute__ ((weak)),
	mono_shepherd_k144_again_bytes __attribute__ ((weak)), mono_shepherd_k144_opt __attribute__ ((weak)),
	mono_shepherd_k144_opt_bytes __attribute__ ((weak)), mono_shepherd_k144_other __attribute__ ((weak)),
	mono_shepherd_k144_other_bytes __attribute__ ((weak)), mono_shepherd_k144_sweeps __attribute__ ((weak)),
	mono_shepherd_k144_again_us __attribute__ ((weak)), mono_shepherd_k144_moved __attribute__ ((weak)),
	mono_shepherd_k144_moved_bytes __attribute__ ((weak)), mono_shepherd_k144_kept_bytes __attribute__ ((weak)),
	mono_shepherd_k144_slabs __attribute__ ((weak)), mono_shepherd_k144_slab_bytes __attribute__ ((weak)),
	mono_shepherd_k144_slab_peak_bytes __attribute__ ((weak));
int mono_shepherd_k144_sweep (int flags, int *out) __attribute__ ((weak));
void mono_shepherd_k144_init (int on) __attribute__ ((weak));
extern int mono_shepherd_k144_deep __attribute__ ((weak)), mono_shepherd_k144_deep_flags __attribute__ ((weak));
extern volatile int mono_shepherd_k144_deep_sweeps __attribute__ ((weak));
/* verify round: memory refused to a sweep (counted by the runtime over every sweep), the NOKEPT test switch */
extern volatile int mono_shepherd_k144_kept_short __attribute__ ((weak)), mono_shepherd_k144_kept_each __attribute__ ((weak)),
	mono_shepherd_k144_kept_letgo __attribute__ ((weak)), mono_shepherd_k144_tabs_inplace __attribute__ ((weak)),
	mono_shepherd_k144_lists_short __attribute__ ((weak));
extern int mono_shepherd_k144_nokept __attribute__ ((weak));
#define K144_OUT_N 24   /* the runtime's out[] (k144-runonce.patch, mono_shepherd_k144_sweep) */

#define K144_GROW_KIB 128u
#define K144_SETTLE 100u
#define K144_WINDOW 300u
#define K144_SETTLE_S 15u
#define K144_WINDOW_S 60u
#define K144_MIN 32u
#define K144_TAIL_KIB 64u
static int g_k144_on, g_k144_done, g_k144_have, g_k144_all, g_k144_moveall, g_k144_frames;   /* g_k144_frames: the schedule counts frames (an env line asked), not seconds */
static unsigned g_k144_grow_kib = K144_GROW_KIB, g_k144_settle = K144_SETTLE, g_k144_window = K144_WINDOW, g_k144_tail_kib = K144_TAIL_KIB, g_k144_every;
static int g_k144_state;            /* 0 idle, 1 growth seen (waiting to settle), 2 sweep 1 done (waiting for the window) */
static long long g_k144_mark;       /* when the state was entered: a frame, or the process clock in ms */
static int g_k144_made_base;        /* first-tier bytes made when the last round ended */
static int g_k144_last_sweep_frame;
static unsigned long long g_k144_sweep_us, g_k144_sweep_max_us;
static int g_k144_words;
static int g_k144_beats, g_k144_nsweeps, g_k144_last_beat;   /* heartbeats that reached the row; sweeps the host asked for (verify round: the END check) */
static unsigned long long g_k144_stop_us, g_k144_stop_max_us, g_k144_waitgc_us;   /* the stops (the GC lock + the threads), the collections waited for */
static unsigned long long g_k144_out_us, g_k144_out_max_us;   /* (verify round) the call's time outside the runtime's own clock: getting into / out of the runtime */
static unsigned g_k144_gcs_during;                             /* collections that ended while a sweep call was under way (host.c's GC pause counters) */

/* host.c's GC pause counters (gc_event_cb, the collecting thread, world stopped): collections ended so far, their pauses' total (us). A
 * 64-bit total another thread adds to: read until two reads agree */
static unsigned k144_gcs_n (void) { return gcs.count [0] + gcs.count [1]; }
static unsigned long long k144_gcs_us (void)
{
	unsigned long long a, b;
	int tries = 0;
	do {
		a = ((volatile unsigned long long *) gcs.total_us) [0] + ((volatile unsigned long long *) gcs.total_us) [1];
		b = ((volatile unsigned long long *) gcs.total_us) [0] + ((volatile unsigned long long *) gcs.total_us) [1];
	} while (a != b && ++tries < 8);
	return a;
}

/* a whole number lo..hi from the env file (blanks / a CR around it allowed); anything else: the default and a WARN line */
static unsigned k144_env_u (const char *name, unsigned lo, unsigned hi, unsigned def)
{
	const char *v = getenv (name);
	if (!v || !*v)
		return def;
	const char *p = v;
	while (*p == ' ' || *p == '\t') p++;
	unsigned long long n = 0;
	int digits = 0;
	while (*p >= '0' && *p <= '9' && digits < 10) { n = n * 10 + (unsigned) (*p - '0'); p++; digits++; }
	while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') p++;
	if (!digits || *p || n < lo || n > hi) {
		LOG ("WARN K144 RUNONCE: %s=%s is not a whole number from %u to %u -- the default %u is used", name, v, lo, hi, def);
		return def;
	}
	return (unsigned) n;
}

static int k144_env_1 (const char *name)
{
	const char *v = getenv (name);
	return v && !strcmp (v, "1");
}

static void k144_config (void)
{
	if (g_k144_done)
		return;
	g_k144_done = 1;
	const char *v = getenv ("SHEPHERD_K144_RUNONCE");
	g_k144_have = &mono_shepherd_k144_on && &mono_shepherd_k144_min_bytes && mono_shepherd_k144_sweep && mono_shepherd_k144_init;
	g_k144_on = g_k144_have && !(v && !strcmp (v, "0"));
	if (!g_k144_on) {
		LOG ("K144 RUNONCE off (%s): the interpreter's code is kept for the process, as kit 14.3", g_k144_have ? "SHEPHERD_K144_RUNONCE=0" : "no k144-runonce.patch in this runtime");
		return;
	}
	g_k144_grow_kib = k144_env_u ("SHEPHERD_K144_GROW_KIB", 1, 65536, K144_GROW_KIB);
	const char *fs = getenv ("SHEPHERD_K144_SETTLE"), *fw = getenv ("SHEPHERD_K144_WINDOW");
	g_k144_frames = (fs && *fs) || (fw && *fw);
	if (g_k144_frames) {
		g_k144_settle = k144_env_u ("SHEPHERD_K144_SETTLE", 0, 1000000, K144_SETTLE);
		g_k144_window = k144_env_u ("SHEPHERD_K144_WINDOW", 50, 1000000, K144_WINDOW);
	} else {
		g_k144_settle = k144_env_u ("SHEPHERD_K144_SETTLE_S", 0, 100000, K144_SETTLE_S);
		g_k144_window = k144_env_u ("SHEPHERD_K144_WINDOW_S", 1, 100000, K144_WINDOW_S);
	}
	g_k144_tail_kib = k144_env_u ("SHEPHERD_K144_TAIL_KIB", 0, 65536, K144_TAIL_KIB);
	g_k144_every = k144_env_u ("SHEPHERD_K144_EVERY", 0, 1000000, 0);
	unsigned min = k144_env_u ("SHEPHERD_K144_MIN", 16, 65536, K144_MIN);
	g_k144_all = k144_env_1 ("SHEPHERD_K144_ALL");
	g_k144_moveall = !g_k144_all && k144_env_1 ("SHEPHERD_K144_MOVEALL");
	int poison = k144_env_1 ("SHEPHERD_K144_POISON"), negctl = k144_env_1 ("SHEPHERD_K144_NEGCTL");
	unsigned nokept = k144_env_u ("SHEPHERD_K144_NOKEPT", 0, 2, 0);
	if (nokept && &mono_shepherd_k144_nokept)
		mono_shepherd_k144_nokept = (int) nokept;
	else
		nokept = 0;
	mono_shepherd_k144_min_bytes = min;
	if (poison && &mono_shepherd_k144_poison)
		mono_shepherd_k144_poison = 1;
	if (negctl && &mono_shepherd_k144_negctl)
		mono_shepherd_k144_negctl = 1;
	unsigned deep = k144_env_u ("SHEPHERD_K144_DEEP", 0, 1000000, 0);
	if (deep && &mono_shepherd_k144_deep && &mono_shepherd_k144_deep_flags && (g_k144_all || g_k144_moveall)) {
		mono_shepherd_k144_deep_flags = g_k144_all ? 1 : 2;
		mono_shepherd_k144_deep = (int) deep;
	} else
		deep = 0;
	mono_shepherd_k144_init (g_k144_all ? 2 : 1);
	char ev [224] = "";
	int en = 0;
	if (g_k144_every)
		en = snprintf (ev, sizeof (ev), "; TEST: a sweep every %u frames whatever grew (SHEPHERD_K144_EVERY)", g_k144_every);
	if (deep && en >= 0 && en < (int) sizeof (ev))
		snprintf (ev + en, sizeof (ev) - en, "; TEST: a sweep from inside the interpreter at every %u-th transform (SHEPHERD_K144_DEEP)", deep);
	const char *unit = g_k144_frames ? "frames" : "s";
	LOG ("K144 RUNONCE ON (kit 14.4 runonce; SHEPHERD_K144_RUNONCE=0 = kit 14.3): a method's first-tier interpreter code (%u bytes and up) goes into the row's own "
	     "16 KiB slabs; once %u KiB more of it was made and %u %s went by, a sweep, and one every %u %s after it while new blocks keep coming and the slabs hold "
	     "%u KiB or more: a block no thread's frames hold is let go when its method was not entered between two sweeps (transformed again from its IL if it is ever "
	     "called) and copied into kept memory when it was; a slab with no block left goes back to newlib%s%s%s%s%s%s", min, g_k144_grow_kib, g_k144_settle, unit,
	     g_k144_window, unit, g_k144_tail_kib, ev,
	     g_k144_all ? "; TEST: every block nothing holds is let go at every sweep, again and again (SHEPHERD_K144_ALL=1)" : "",
	     g_k144_moveall ? "; TEST: every block nothing holds is moved at its first sweep (SHEPHERD_K144_MOVEALL=1)" : "",
	     poison ? "; TEST: a block's code is overwritten as it is let go or moved (SHEPHERD_K144_POISON=1)" : "",
	     negctl ? "; NEGATIVE CONTROL: the stacks are not read, running code is let go or moved away -- this run must fail (SHEPHERD_K144_NEGCTL=1)" : "",
	     nokept == 1 ? "; TEST: the sweep's one kept chunk is taken as refused -- the blocks to move get a chunk each (SHEPHERD_K144_NOKEPT=1)"
	     : nokept == 2 ? "; TEST: every kept allocation is taken as refused -- the blocks to move are let go instead (SHEPHERD_K144_NOKEPT=2)" : "");
}

/* a sweep; returns 1 when another one is due a window later: this one noted blocks it could not judge yet, and the nursery is not small --
 * or (verify round) newlib refused the sweep its lists, so nothing was judged */
static int k144_sweep (int frame, const char *why)
{
	int out [K144_OUT_N];
	unsigned gn0 = k144_gcs_n ();
	unsigned long long gus0 = k144_gcs_us ();
	unsigned long long t0 = (unsigned long long) sceKernelGetProcessTimeWide ();
	mono_shepherd_k144_sweep (g_k144_all ? 1 : g_k144_moveall ? 2 : 0, out);
	unsigned long long us = (unsigned long long) sceKernelGetProcessTimeWide () - t0;
	unsigned gn = k144_gcs_n () - gn0;
	unsigned long long gus = k144_gcs_us () - gus0;
	/* (verify round) what the runtime's clock did not see: the call into it and out of it. The runtime enters its cooperative mode first (the
	 * thread was in a native call): if another thread has the world -- or this thread -- stopped (a collection, a thread sample), it waits
	 * there; on a host that does not run the process (VLX under a loaded Mac) the time shows here too. Collections that ENDED during the
	 * call are counted from host.c's own pause counters, so a long figure here can be told apart */
	long long parts = (long long) out [12] + out [15] + out [16] + out [17] + out [18], outside = (long long) us - parts;
	if (outside < 0)
		outside = 0;
	g_k144_out_us += (unsigned long long) outside;
	if ((unsigned long long) outside > g_k144_out_max_us)
		g_k144_out_max_us = (unsigned long long) outside;
	g_k144_gcs_during += gn;
	g_k144_nsweeps++;
	g_k144_sweep_us += us;
	if (us > g_k144_sweep_max_us)
		g_k144_sweep_max_us = us;
	g_k144_stop_us += (unsigned) out [12];
	if ((unsigned) out [12] > g_k144_stop_max_us)
		g_k144_stop_max_us = (unsigned) out [12];
	g_k144_waitgc_us += (unsigned) out [13];
	g_k144_words += out [9];
	g_k144_last_sweep_frame = frame;
	int noted = out [0] - out [1] - out [2];
	/* where the time went (the runtime's clock; "in all" is the host's around the call): the stop = the GC lock + every managed thread to a
	 * safepoint, and of it the collections that ended while the sweep waited for that lock; then the sweep's own work with the world stopped */
	LOG ("K144 sweep f%d wall=%.1fs (%s): %d blocks; %d new (noted for the next sweep); judged: %d not entered since the sweep before, %d entered, %d of them held by a stack; "
	     "%d let go (%d KiB of code, %d offset tables), %d moved to kept memory (%d KiB), %d slabs back to newlib | %d stack words of %d threads read (%d whole stacks), "
	     "%.1f ms in all = the stop %.1f (the GC lock + every thread at a safepoint; of it %.1f ms collections waited for, %d begun meanwhile) + lists %.1f + stacks %.1f + "
	     "let go / move %.1f + restart %.1f + into / out of the runtime %.1f (the thread waits there while another thread has it stopped); collections that ended during "
	     "the call: %u (%.1f ms of pauses) | the nursery now: %d blocks (%d KiB) in %d slabs (%d KiB)", frame, wall_s (), why, out [0], noted, out [1], out [2], out [3],
	     out [4], out [5] / 1024, out [6], out [7], out [8] / 1024, out [11], out [9], out [10] / 1000, out [10] % 1000, us / 1000.0,
	     out [12] / 1000.0, out [13] / 1000.0, out [14], out [15] / 1000.0, out [16] / 1000.0, out [17] / 1000.0, out [18] / 1000.0, outside / 1000.0,
	     gn, gus / 1000.0, mono_shepherd_k144_live, mono_shepherd_k144_live_bytes / 1024, mono_shepherd_k144_slabs, mono_shepherd_k144_slab_bytes / 1024);
	if (out [19] || out [22]) {   /* (verify round) what the sweep did instead; the row stays exact either way */
		char a [160] = "", b [96] = "";
		if (out [19])
			snprintf (a, sizeof (a), " the kept chunk (%d KiB): %d blocks moved one chunk each, %d let go instead (transformed again on their next call);",
			          out [19], out [20], out [21]);
		if (out [22])
			snprintf (b, sizeof (b), " the offset tables' list: %d tables freed with the world stopped;", out [22]);
		LOG ("WARN K144 RUNONCE: sweep f%d: newlib refused memory --%s%s nothing stays in a slab for want of it", frame, a, b);
	}
	if (out [23]) {
		LOG ("WARN K144 RUNONCE: sweep f%d: newlib refused the sweep its lists (%d blocks in the nursery) -- nothing judged, nothing let go; again %u %s later",
		     frame, mono_shepherd_k144_live, g_k144_window, g_k144_frames ? "frames" : "s");
		return 1;
	}
	return noted > 0 && mono_shepherd_k144_slab_bytes >= (int) (g_k144_tail_kib * 1024u);
}

/* every heartbeat (50 frames; the Mono main thread, inside the engine's checkpoint call) */
static void k144_heartbeat (int frame)
{
	if (!g_k144_on)
		return;
	g_k144_beats++;
	g_k144_last_beat = frame;
	if (g_k144_every) {
		if (frame - g_k144_last_sweep_frame >= (int) g_k144_every)
			k144_sweep (frame, "SHEPHERD_K144_EVERY");
		return;
	}
	int made = mono_shepherd_k144_made_bytes;
	long long now = g_k144_frames ? (long long) frame : (long long) (sceKernelGetProcessTimeWide () / 1000);
	long long settle = g_k144_frames ? (long long) g_k144_settle : (long long) g_k144_settle * 1000, window = g_k144_frames ? (long long) g_k144_window : (long long) g_k144_window * 1000;
	switch (g_k144_state) {
	case 0:   /* idle: until a load's worth of first-tier code was made */
		if (made - g_k144_made_base >= (int) (g_k144_grow_kib * 1024u)) {
			g_k144_state = 1;
			g_k144_mark = now;
		}
		break;
	case 1:   /* the growth was seen: let it settle, then the round's first sweep */
		if (now - g_k144_mark >= settle) {
			g_k144_state = k144_sweep (frame, "first of a round") ? 2 : 0;
			g_k144_mark = now;
			g_k144_made_base = made;
		}
		break;
	default:  /* a window after the sweep before: judge what it noted; on while a sweep still notes new blocks and the nursery is not small */
		if (now - g_k144_mark >= window) {
			g_k144_state = k144_sweep (frame, "a window later") ? 2 : 0;
			g_k144_mark = now;
			g_k144_made_base = made;
		}
		break;
	}
}

static void k144_counts (const char *tag, const char *sep)
{
	char deepn [64] = "";
	if (&mono_shepherd_k144_deep && mono_shepherd_k144_deep)
		snprintf (deepn, sizeof (deepn), "; TEST: %d sweeps from inside the interpreter", mono_shepherd_k144_deep_sweeps);
	char refused [200] = "";
	if (&mono_shepherd_k144_kept_short && (mono_shepherd_k144_kept_short || mono_shepherd_k144_lists_short || mono_shepherd_k144_tabs_inplace))
		snprintf (refused, sizeof (refused), "; MEMORY REFUSED: the kept chunk at %d sweeps (%d blocks moved one chunk each, %d let go instead), the lists at %d, "
		          "the offset tables' list at %d", mono_shepherd_k144_kept_short, mono_shepherd_k144_kept_each, mono_shepherd_k144_kept_letgo,
		          mono_shepherd_k144_lists_short, mono_shepherd_k144_tabs_inplace);
	LOG ("%s%sthe nursery now %d blocks (%d KiB) in %d slabs (%d KiB; most at once %d KiB); first-tier code made %d (%d KiB), let go %d (%d KiB + %d offset tables), "
	     "moved to kept memory %d (%d KiB; %d KiB kept with their records) in %d sweeps (%.1f ms in all, the longest %.1f ms; the stops %.1f ms in all, the longest "
	     "%.1f ms, collections waited for %.1f ms; into / out of the runtime %.1f ms in all, the longest %.1f ms, collections that ended during a call %u; "
	     "%d stack words read; %d heartbeats reached the row)%s; transformed again "
	     "after being let go %d (%d KiB, %.1f ms)%s | not in the row: optimized tier %d (%d KiB), small / dynamic / came-back first-tier %d (%d KiB)",
	     tag, sep, mono_shepherd_k144_live, mono_shepherd_k144_live_bytes / 1024, mono_shepherd_k144_slabs, mono_shepherd_k144_slab_bytes / 1024,
	     mono_shepherd_k144_slab_peak_bytes / 1024, mono_shepherd_k144_made, mono_shepherd_k144_made_bytes / 1024,
	     mono_shepherd_k144_freed, mono_shepherd_k144_freed_bytes / 1024, mono_shepherd_k144_freed_tabs,
	     mono_shepherd_k144_moved, mono_shepherd_k144_moved_bytes / 1024, mono_shepherd_k144_kept_bytes / 1024, mono_shepherd_k144_sweeps,
	     g_k144_sweep_us / 1000.0, g_k144_sweep_max_us / 1000.0, g_k144_stop_us / 1000.0, g_k144_stop_max_us / 1000.0, g_k144_waitgc_us / 1000.0,
	     g_k144_out_us / 1000.0, g_k144_out_max_us / 1000.0, g_k144_gcs_during, g_k144_words, g_k144_beats, refused, mono_shepherd_k144_again, mono_shepherd_k144_again_bytes / 1024,
	     mono_shepherd_k144_again_us / 1000.0, deepn,
	     mono_shepherd_k144_opt, mono_shepherd_k144_opt_bytes / 1024, mono_shepherd_k144_other, mono_shepherd_k144_other_bytes / 1024);
}

static void k144_cp_line (const char *tag)
{
	if (!g_k144_have)
		return;
	if (g_k144_on)
		k144_counts (tag, " k144 runonce: ");
	else   /* the row off: the runtime still counts what it transforms (all of it "not in the row") */
		LOG ("%s k144 runonce: row off | interpreter code made: optimized tier %d (%d KiB), first tier %d (%d KiB)", tag,
		     mono_shepherd_k144_opt, mono_shepherd_k144_opt_bytes / 1024, mono_shepherd_k144_other, mono_shepherd_k144_other_bytes / 1024);
}

static void k144_end (const char *tag)
{
	if (!g_k144_have)
		return;
	char t [40];
	snprintf (t, sizeof (t), "K144 runonce (%s)", tag);
	if (g_k144_on) {
		k144_counts (t, ": ");
		/* verify round: the row only sweeps from the heartbeats (kinds 0 / 7 / 10, host.c). ON with a load's worth of code made and NO
		 * heartbeat ever reaching the row = no sweep could run: every block sits in the nursery with its header and the slabs' slack, a net
		 * memory cost over kit 14.3 -- said here, not left to a "0 sweeps" in the line above */
		if (!g_k144_beats && mono_shepherd_k144_made_bytes >= (int) (g_k144_grow_kib * 1024u))
			LOG ("WARN K144 RUNONCE (%s): the row is ON, %d KiB of first-tier code was made in %d blocks and NO heartbeat reached the row, so no sweep ran: "
			     "the nursery holds %d KiB of slabs for %d KiB of code -- more than kit 14.3 (the code in the memory manager). host.c must call k144_heartbeat "
			     "on every heartbeat kind (0 / 7 / 10) before any branch returns; SHEPHERD_K144_RUNONCE=0 meanwhile", tag,
			     mono_shepherd_k144_made_bytes / 1024, mono_shepherd_k144_made, mono_shepherd_k144_slab_bytes / 1024, mono_shepherd_k144_live_bytes / 1024);
		else if (!g_k144_nsweeps && mono_shepherd_k144_made_bytes >= (int) (g_k144_grow_kib * 1024u))
			LOG ("K144 runonce (%s): no sweep ran -- %d heartbeats reached the row, the last at f%d; the first sweep comes %u %s after a heartbeat sees %u KiB "
			     "of new code (a session that ends sooner has none)", tag, g_k144_beats, g_k144_last_beat, g_k144_settle, g_k144_frames ? "frames" : "s", g_k144_grow_kib);
	} else
		LOG ("%s: row off -- interpreter code made: optimized tier %d (%d KiB), first tier %d (%d KiB), all kept for the process", t,
		     mono_shepherd_k144_opt, mono_shepherd_k144_opt_bytes / 1024, mono_shepherd_k144_other, mono_shepherd_k144_other_bytes / 1024);
}
