/* kit 15 engine track, "The main core kept for the game" (vita/notes/kit15-engine.md section 3). Included by host.c after the Mono profiler
 * handles of kit #9 / #10 (it registers its own); forward declarations near shepherd_vita_engine_checkpoint and shepherd_vita_pin.
 *
 * THE CENSUS (every app, default; no behaviour). "K15 CORE <CP>" at each checkpoint: the main thread's kernel counters since the last one (run
 * time, threadPreemptCount = how often a thread of higher priority took its core, interrupts, releases, core moves) and the helper threads that
 * ran most in the window with the core each last ran on; at the end one line per thread the host knows (every Mono thread from its start
 * event, every thread placed through shepherd_vita_pin / shepherd_vita_thread_note) and a totals line. VLX has no scheduler: its counters read 0.
 *
 * THE RULE (a TEST ARM, OFF by default: SHEPHERD_K15_CORE=1). Where the main thread is pinned to USER_0, every other thread Mono starts or
 * attaches gets USER_1 | USER_2 (mask 0x60000) at its start when its mask allows USER_0, and one priority below the main thread's when it had
 * the main thread's or a higher one. Threads the host or the engine placed (shepherd_vita_pin / _thread_note) keep their placement: a thread
 * placed before Mono attached it is left alone, and a priority the rule lowered is given back at an explicit pin, so every explicit pin acts
 * as in kit 14.4. Why it is off: the helpers Mono starts already run below the main thread's priority (160+ against 159), so under the
 * Vita's priority scheduler they cannot take USER_0 while the main thread can run; the rule only takes USER_0's idle time from them and puts
 * them on the cores the render thread and the other workers use. Whether that is a gain or a loss is the device's A/B to show (the note).
 * Exact either way: nothing the game computes depends on a thread's core (charter rule 2).
 * SHEPHERD_K15_CORE unset / =0: the census only (= kit 14.4's placement); =1: the rule + the census; =none: neither.
 * BUILD: compiled in only with SHP_K15_CORE (build.sh SHEPHERD_K15_CORE_CODE: by default the play MT app SHPD00098 alone); without it every
 * entry point below is an empty stub (kit 14.4's host). */

#if !defined (SHP_K15_CORE)
/* SHEPHERD_K15_CORE_CODE=0 (the build's default outside SHPD00098): no census, no rule -- kit 14.4's host (host.c's calls are these no-ops) */
static void k15c_cp_line (const char *tag, int frame) { (void) tag; (void) frame; }
static void k15c_end (const char *tag) { (void) tag; }
static void k15c_pinned (SceUID uid, const char *who, int fresh) { (void) uid; (void) who; (void) fresh; }
static void k15c_main_pinned (void) { }
static void k15c_profiler (void) { }
#else
#define K15C_SLOTS 48
#define K15C_USER0 0x10000
#define K15C_OFF0  0x60000   /* SCE_KERNEL_CPU_MASK_USER_1 | SCE_KERNEL_CPU_MASK_USER_2 */
typedef struct {
	SceUID uid;
	int rule;            /* 1 = the rule moved its core, 2 = lowered its priority, 3 = both; 0 = untouched */
	int mask0, prio0;    /* at its start (as the kernel read them back) */
	int mask1, prio1;    /* after the rule */
	int pinned;          /* placed by shepherd_vita_pin / thread_note */
	int mono;            /* a thread Mono started or attached (its start event came) */
	int late;            /* the rule came at the main thread's pin, not at its start */
	uintptr_t tid;       /* Mono's id (the thread_name event names a thread by it) */
	uintptr_t entry, stack;   /* the kernel's entry and stack base when placed: the same thread, not a later one under a reused id */
	char name [32];
	unsigned long long run_cp;   /* runClocks at the last checkpoint line */
} K15cSlot;
static K15cSlot g_k15c [K15C_SLOTS];
static int g_k15c_n;
static unsigned g_k15c_dropped, g_k15c_moved, g_k15c_lowered, g_k15c_refused, g_k15c_restored, g_k15c_seen, g_k15c_nopin, g_k15c_late, g_k15c_hostkept;
static int g_k15c_mode = -2;   /* -2 not read; 0 census only (default); 1 the rule + census (SHEPHERD_K15_CORE=1); -1 none */
static pthread_mutex_t g_k15c_lock = PTHREAD_MUTEX_INITIALIZER;
static struct _MonoProfiler g_k15c_prof;
/* the main thread's counters at the last checkpoint line */
static unsigned long long g_k15c_m_run;
static unsigned g_k15c_m_pre, g_k15c_m_intr, g_k15c_m_rel, g_k15c_m_cpu;
static SceUInt64 g_k15c_m_t;
static int g_k15c_m_frame = -1;

static int k15c_mode (void)
{
	if (g_k15c_mode == -2) {
		const char *e = getenv ("SHEPHERD_K15_CORE");
		g_k15c_mode = e && !strcmp (e, "none") ? -1 : e && !strcmp (e, "1") ? 1 : 0;
	}
	return g_k15c_mode;
}

#if !defined (SHEPHERD_MAC_CHECK)
static int k15c_info (SceUID uid, SceKernelThreadInfo *ti)
{
	memset (ti, 0, sizeof *ti);
	ti->size = sizeof *ti;
	return sceKernelGetThreadInfo (uid, ti);
}
static unsigned long long k15c_clk (const SceKernelThreadInfo *ti) { return (unsigned long long) ti->runClocks; }   /* (SceKernelSysClock: microseconds) */
#endif

/* the slot of uid (made when absent and `make`); the lock held */
static K15cSlot *k15c_slot_locked (SceUID uid, int make)
{
	K15cSlot *free_slot = NULL;
	for (int i = 0; i < g_k15c_n; i++) {
		if (g_k15c [i].uid == uid)
			return &g_k15c [i];
		if (!g_k15c [i].uid && !free_slot)
			free_slot = &g_k15c [i];   /* (a Mono thread that stopped: its slot is free again) */
	}
	if (!make)
		return NULL;
	if (!free_slot) {
		if (g_k15c_n >= K15C_SLOTS) {
			g_k15c_dropped++;
			return NULL;
		}
		free_slot = &g_k15c [g_k15c_n++];
	}
	memset (free_slot, 0, sizeof *free_slot);
	free_slot->uid = uid;
	return free_slot;
}

#if !defined (SHEPHERD_MAC_CHECK)
/* the rule for one helper thread `uid` (at its own start, or -- for a thread that started before the main thread had its pin -- at that pin,
 * from the main thread): off USER_0 when its mask allows USER_0, below the main thread's priority when it is not. Returns the rule bits. */
static int k15c_apply (SceUID uid, int mask0, int prio0, int *mask1, int *prio1)
{
	SceKernelThreadInfo mi;
	int mainprio = g_mono_tid && k15c_info (g_mono_tid, &mi) >= 0 ? mi.currentPriority : -1;
	int rule = 0, refused = 0;
	*mask1 = mask0; *prio1 = prio0;
	if (mask0 <= 0 || (mask0 & K15C_USER0)) {
		int rc = sceKernelChangeThreadCpuAffinityMask (uid, K15C_OFF0);
		if (rc >= 0) { rule |= 1; *mask1 = sceKernelGetThreadCpuAffinityMask (uid); __atomic_add_fetch (&g_k15c_moved, 1, __ATOMIC_RELAXED); }
		else refused++;
	}
	if (mainprio > 0 && prio0 <= mainprio) {   /* the main thread's priority or higher (a smaller number): one below it */
		int rc = sceKernelChangeThreadPriority (uid, mainprio + 1);
		if (rc >= 0) { rule |= 2; *prio1 = mainprio + 1; __atomic_add_fetch (&g_k15c_lowered, 1, __ATOMIC_RELAXED); }
		else refused++;
	}
	if (refused)
		__atomic_add_fetch (&g_k15c_refused, 1, __ATOMIC_RELAXED);
	return rule;
}
#endif

/* a Mono thread's start, on that thread (Mono calls the newest profiler handle first: this one, then kit #10's FPSCR, kit #9's, ...) */
static void k15c_thread_started (MonoProfiler *prof, uintptr_t tid)
{
	(void) prof;
#if !defined (SHEPHERD_MAC_CHECK)
	if (k15c_mode () < 0)
		return;
	SceUID me = sceKernelGetThreadId ();
	if (me == g_mono_tid)
		return;   /* (the Mono main thread's own attach event) */
	SceKernelThreadInfo ti;
	if (k15c_info (me, &ti) < 0)
		return;
	int mask0 = sceKernelGetThreadCpuAffinityMask (me), prio0 = ti.currentPriority, mask1 = mask0, prio1 = prio0, rule = 0;
	__atomic_add_fetch (&g_k15c_seen, 1, __ATOMIC_RELAXED);
	pthread_mutex_lock (&g_k15c_lock);   /* (held across the rule: k15c_main_pinned walks the slots under it) */
	K15cSlot *s = k15c_slot_locked (me, 1);
	if (s && s->pinned && s->entry == (uintptr_t) ti.entry && s->stack == (uintptr_t) ti.stack) {
		s->mono = 1;   /* a thread the host / engine placed before Mono attached it: its placement stays, the rule leaves it */
		s->tid = tid;
		s->mask0 = s->mask1 = mask0; s->prio0 = s->prio1 = prio0;
		g_k15c_hostkept++;
	} else {
		if (k15c_mode () == 1) {
			if (g_mono_tid && sceKernelGetThreadCpuAffinityMask (g_mono_tid) == K15C_USER0)   /* the main thread owns USER_0 */
				rule = k15c_apply (me, mask0, prio0, &mask1, &prio1);
			else
				g_k15c_nopin++;   /* (the main thread not pinned to USER_0 yet / in this app: k15c_main_pinned may move it later) */
		}
		if (s) {
			memset (s, 0, sizeof *s);   /* (a thread's start: whatever the slot held under this id was an ended thread's) */
			s->uid = me;
			s->rule = rule;
			s->mono = 1;
			s->tid = tid;
			s->mask0 = mask0; s->prio0 = prio0; s->mask1 = mask1; s->prio1 = prio1;
			snprintf (s->name, sizeof s->name, "%s", ti.name);   /* (the kernel's name: Mono names it later; k15c_thread_name) */
		}
	}
	pthread_mutex_unlock (&g_k15c_lock);
#endif
}

/* shepherd_vita_pin, after the main thread's own pin to USER_0 (the MT apps' boot; kit #8's physics pin): the rule for the Mono threads that
 * started before it (the finalizer, ...), from the main thread */
static void k15c_main_pinned (void)
{
#if !defined (SHEPHERD_MAC_CHECK)
	if (k15c_mode () != 1)
		return;
	pthread_mutex_lock (&g_k15c_lock);
	for (int i = 0; i < g_k15c_n; i++) {
		K15cSlot *s = &g_k15c [i];
		SceKernelThreadInfo ti;
		if (!s->uid || !s->mono || s->pinned || s->rule || k15c_info (s->uid, &ti) < 0)
			continue;
		int m = sceKernelGetThreadCpuAffinityMask (s->uid);
		s->rule = k15c_apply (s->uid, m, ti.currentPriority, &s->mask1, &s->prio1);
		if (s->rule) {
			s->late = 1;
			g_k15c_late++;
		}
	}
	pthread_mutex_unlock (&g_k15c_lock);
#endif
}
/* a Mono thread's stop, on that thread: its slot is let go (the kernel hands an ended thread's SceUID to a later thread -- seen under VLX);
 * the totals keep what the rule did to it */
static unsigned g_k15c_ended;
static void k15c_thread_stopped (MonoProfiler *prof, uintptr_t tid)
{
	(void) prof; (void) tid;
	if (k15c_mode () < 0)
		return;
	SceUID me = sceKernelGetThreadId ();
	if (me == g_mono_tid)
		return;
	pthread_mutex_lock (&g_k15c_lock);
	K15cSlot *s = k15c_slot_locked (me, 0);
	if (s) {
		memset (s, 0, sizeof *s);
		g_k15c_ended++;
	}
	pthread_mutex_unlock (&g_k15c_lock);
}
static void k15c_thread_name (MonoProfiler *prof, uintptr_t tid, const char *name)
{
	(void) prof;
	if (k15c_mode () < 0 || !name || !*name || !tid)
		return;
	pthread_mutex_lock (&g_k15c_lock);   /* (the event may come from another thread than the one named: matched by Mono's id, as the stack watch does) */
	for (int i = 0; i < g_k15c_n; i++)
		if (g_k15c [i].uid && g_k15c [i].tid == tid && !g_k15c [i].pinned)
			snprintf (g_k15c [i].name, sizeof g_k15c [i].name, "%s", name);
	pthread_mutex_unlock (&g_k15c_lock);
}

/* shepherd_vita_pin (the calling thread, before its own change) / shepherd_vita_thread_note (fresh: a thread the host has just created): a
 * thread the engine or the host places itself. A priority the rule lowered goes back to what the thread had (the pin then acts exactly as in
 * kit 14.4); the thread joins the census with its entry and stack base (its identity, should Mono attach it later). */
static void k15c_pinned (SceUID uid, const char *who, int fresh)
{
	if (k15c_mode () < 0)
		return;
	uintptr_t entry = 0, stack = 0;
#if !defined (SHEPHERD_MAC_CHECK)
	SceKernelThreadInfo ti;
	if (k15c_info (uid, &ti) >= 0) { entry = (uintptr_t) ti.entry; stack = (uintptr_t) ti.stack; }
#endif
	pthread_mutex_lock (&g_k15c_lock);
	K15cSlot *s = k15c_slot_locked (uid, 1);
	int back = -1;
	if (s && (fresh || (!s->mono && (s->entry != entry || s->stack != stack)))) {   /* (whatever the slot held under this id was an ended thread's) */
		memset (s, 0, sizeof *s);
		s->uid = uid;
	}
	if (s) {
		if ((s->rule & 2) && !s->pinned) {
			back = s->prio0;
			s->rule &= ~2;
			s->prio1 = s->prio0;
		}
		s->pinned = 1;
		s->entry = entry; s->stack = stack;
		if (who && *who)
			snprintf (s->name, sizeof s->name, "%s", who);
	}
	pthread_mutex_unlock (&g_k15c_lock);
	if (back > 0 && sceKernelChangeThreadPriority (uid, back) >= 0)
		__atomic_add_fetch (&g_k15c_restored, 1, __ATOMIC_RELAXED);
}

/* before mono_jit_init (after kit #10's handle: Mono calls the newest first) */
static void k15c_profiler (void)
{
	if (k15c_mode () < 0) {
		LOG ("K15 CORE none (SHEPHERD_K15_CORE=none): no census, no rule");
		return;
	}
	MonoProfilerHandle h = mono_profiler_create (&g_k15c_prof);
	mono_profiler_set_thread_started_callback (h, k15c_thread_started);
	mono_profiler_set_thread_name_callback (h, k15c_thread_name);
	mono_profiler_set_thread_stopped_callback (h, k15c_thread_stopped);
	LOG ("K15 CORE %s: a line per checkpoint (the main thread's run time and preemptions, the busiest helpers) and per thread at the end; %s",
	     k15c_mode () == 1 ? "RULE ON (SHEPHERD_K15_CORE=1, test arm)" : "census only (default; =1 the rule, =none nothing)",
	     k15c_mode () == 1 ? "other Mono threads off USER_0 and below the main thread where it is pinned there" : "no thread moved (kit 14.4)");
}

/* "K15 CORE <tag>": the main thread since the last line + the helpers that ran most in the window (at most 6, by run time) */
static void k15c_cp_line (const char *tag, int frame)
{
#if !defined (SHEPHERD_MAC_CHECK)
	if (k15c_mode () < 0 || !g_mono_tid)
		return;
	SceKernelThreadInfo mi;
	if (k15c_info (g_mono_tid, &mi) < 0)
		return;
	SceUInt64 now = sceKernelGetProcessTimeWide ();
	unsigned long long run = k15c_clk (&mi);
	int first = g_k15c_m_frame < 0;
	double wall_ms = first ? 0 : (double) (now - g_k15c_m_t) / 1000.0, run_ms = first ? 0 : (double) (run - g_k15c_m_run) / 1000.0;
	int frames = first ? 0 : frame - g_k15c_m_frame;
	unsigned dpre = mi.threadPreemptCount - g_k15c_m_pre, dintr = mi.intrPreemptCount - g_k15c_m_intr, drel = mi.threadReleaseCount - g_k15c_m_rel,
		 dcpu = (unsigned) mi.changeCpuCount - g_k15c_m_cpu;
	/* the helpers' run time in the window: the six largest */
	int ti_ [6], cpu_ [6], mask_ [6], prio_ [6], ntop = 0, nalive = 0;
	unsigned long long d_ [6];
	pthread_mutex_lock (&g_k15c_lock);
	for (int i = 0; i < g_k15c_n; i++) {
		SceKernelThreadInfo ti;
		if (!g_k15c [i].uid || g_k15c [i].uid == g_mono_tid || k15c_info (g_k15c [i].uid, &ti) < 0)
			continue;   /* (the main thread is the line's first half) */
		nalive++;
		unsigned long long r = k15c_clk (&ti), d = r - g_k15c [i].run_cp;
		g_k15c [i].run_cp = r;
		if (first || d == 0)
			continue;
		int k = ntop;
		if (ntop == 6) {
			if (d <= d_ [5])
				continue;
			k = 5;
		} else
			ntop++;
		for (; k > 0 && d_ [k - 1] < d; k--) {   /* (insertion: the largest first) */
			ti_ [k] = ti_ [k - 1]; d_ [k] = d_ [k - 1]; cpu_ [k] = cpu_ [k - 1]; mask_ [k] = mask_ [k - 1]; prio_ [k] = prio_ [k - 1];
		}
		ti_ [k] = i; d_ [k] = d; cpu_ [k] = ti.lastExecutedCpuId; mask_ [k] = ti.currentCpuAffinityMask; prio_ [k] = ti.currentPriority;
	}
	char hl [400];
	int o = 0;
	hl [0] = 0;
	for (int k = 0; k < ntop && o < (int) sizeof hl - 72; k++)
		o += snprintf (hl + o, sizeof hl - o, "%s%s %.1f ms (cpu %d, mask 0x%x, prio %d)", k ? "; " : "", g_k15c [ti_ [k]].name [0] ? g_k15c [ti_ [k]].name : "?",
			       d_ [k] / 1000.0, cpu_ [k], (unsigned) mask_ [k], prio_ [k]);
	pthread_mutex_unlock (&g_k15c_lock);
	if (first)
		LOG ("K15 CORE %s f=%d: main (SceUID 0x%x, mask 0x%x, prio %d, cpu %d): counters from here (run %.1f ms, preempted %u, interrupts %u, released %u, "
		     "cpu moves %d); %d helper(s) known, %u Mono start(s)", tag, frame, (unsigned) g_mono_tid, (unsigned) mi.currentCpuAffinityMask, mi.currentPriority,
		     mi.lastExecutedCpuId, run / 1000.0, mi.threadPreemptCount, mi.intrPreemptCount, mi.threadReleaseCount, mi.changeCpuCount, nalive, g_k15c_seen);
	else
		LOG ("K15 CORE %s f=%d (%d frames, %.0f ms wall): main ran %.0f ms (%.1f %%), preempted %u (%.2f a frame), interrupts %u, released %u, cpu moves %u, "
		     "last on cpu %d | %s%s", tag, frame, frames, wall_ms, run_ms, wall_ms > 0 ? 100.0 * run_ms / wall_ms : 0.0, dpre, frames > 0 ? (double) dpre / frames : 0.0,
		     dintr, drel, dcpu, mi.lastExecutedCpuId, ntop ? "busiest: " : "no helper ran", hl);
	g_k15c_m_run = run; g_k15c_m_pre = mi.threadPreemptCount; g_k15c_m_intr = mi.intrPreemptCount; g_k15c_m_rel = mi.threadReleaseCount;
	g_k15c_m_cpu = (unsigned) mi.changeCpuCount; g_k15c_m_t = now; g_k15c_m_frame = frame;
#else
	(void) tag; (void) frame;
#endif
}

/* "K15 CORE <tag> ...": every thread the census knows + the totals */
static void k15c_end (const char *tag)
{
#if !defined (SHEPHERD_MAC_CHECK)
	if (k15c_mode () < 0)
		return;
	pthread_mutex_lock (&g_k15c_lock);
	int live = 0;
	for (int i = 0; i < g_k15c_n; i++) {
		K15cSlot *s = &g_k15c [i];
		SceKernelThreadInfo ti;
		if (!s->uid)
			continue;   /* (a free slot) */
		live++;
		int alive = k15c_info (s->uid, &ti) >= 0;
		LOG ("K15 CORE %s '%s' (SceUID 0x%x): %s%s; %s", tag, s->name [0] ? s->name : "?", (unsigned) s->uid,
		     !s->mono ? "placed by the host / engine (no Mono start)" : s->pinned ? "placed by the host / engine, a Mono thread" : "a Mono thread",
		     !s->mono || (s->pinned && !s->rule) ? "" : s->rule & 1 ? (s->late ? ", moved off USER_0 at the main pin" : ", moved off USER_0") : ", core kept",
		     alive ? "alive" : "ended");
		if (s->mono)
			LOG ("K15 CORE %s   at its start mask 0x%x prio %d%s", tag, (unsigned) s->mask0, s->prio0, s->rule & 2 ? ", priority lowered" : "");
		if (alive)
			LOG ("K15 CORE %s   now mask 0x%x prio %d, last on cpu %d, ran %.1f ms, preempted %u, interrupts %u, released %u, cpu moves %d", tag,
			     (unsigned) ti.currentCpuAffinityMask, ti.currentPriority, ti.lastExecutedCpuId, k15c_clk (&ti) / 1000.0, ti.threadPreemptCount,
			     ti.intrPreemptCount, ti.threadReleaseCount, ti.changeCpuCount);
	}
	LOG ("K15 CORE %s: %d in the census (%u Mono threads ended, %u not kept: table full); %u Mono starts, %u of them host-placed (kept as placed); "
	     "the rule %s: %u moved off USER_0, %u lowered, %u refused, %u priorities given back at a pin, %u started without the main USER_0 pin "
	     "(%u moved at the pin)", tag, live, g_k15c_ended, g_k15c_dropped, g_k15c_seen, g_k15c_hostkept, k15c_mode () == 1 ? "ON (=1)" : "OFF (default)",
	     g_k15c_moved, g_k15c_lowered, g_k15c_refused, g_k15c_restored, g_k15c_nopin, g_k15c_late);
	pthread_mutex_unlock (&g_k15c_lock);
#else
	(void) tag;
#endif
}
#endif   /* SHP_K15_CORE */
