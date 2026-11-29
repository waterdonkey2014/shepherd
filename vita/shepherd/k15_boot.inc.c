/* k15_boot.inc.c: kit 15, track boot (vita/notes/kit15-boot.md), row "Boot work during the logos" (owner 16 Nov: "the usual ... it will probably
 * help boot time as long as it works"). Included by host.c below kit 14.3's overlap (k143b_*); the engine's half is Runtime/K15Boot.cs.
 *
 * DEVICE (kit 14.4 STEP 4b, devicelogs/20261116-k144-steps3-5-phone play-mt-launcher.txt): the MT launcher's runtime reached kit 14.3's gate
 * (the runtime up, the engine's assembly loaded, Main not entered) at 12.72 s and parked there 5.32 s -- 1.53 s for the logos (the release asked
 * at 12.721 waited 1.529 s for the second clip's pictures: they ended ~14.25 s; the K8 BOOT line's 'released at 14.300 s' is release ()'s own
 * end, the K142 line's 'released 14.739' comes after this host's release lines), then 3.79 s while this thread took the launcher's release (0.05 s
 * + its lines 0.44 s), brought vitaGL up (2.03 s) and started the boot screen (1.27 s). The engine's first work in Main -- its log, the switches'
 * lines, the icall registry (1,758 ms) -- touches neither the screen, nor vitaGL, nor the sound: ~3.05 s from the door to its GL gate, for ~2.8 s
 * of window (1.53 behind the second clip + 1.27 while the boot screen starts): the engine meets the gate ~0.25 s after it opened.
 *
 * THIS ROW (launcher builds with kit 14.3's overlap only): the runtime no longer parks at Main's door. It enters Main behind the logos -- once
 * the launcher is not loading its second clip from the card (k15b_door: the engine's card reads never stand in that load's way) -- and runs
 * the engine's boot up to the GL GATE (Boot.Run, right after the icall registry: before any mode touches the GL backend or asks the host about
 * its loading screen; kit 14.3's gate semaphore, opened by this thread at the same place as before). On the way it passes CHECKPOINTS (the
 * engine reads the hold word below and calls in only when it is set); this thread sets the hold once both clips have ended, waits until the
 * engine has stopped at its next checkpoint (or at the GL gate, or at Main's door, or its thread ended), and only then does what kit 14.4 did
 * at that point, in the same order and with the engine's main thread stopped as it was there: the IL reader's end, the free user memory
 * measured (kit 14.3 point 3), the launcher's release (both clips' pictures and sound whole: never asked before both clips ended), vitaGL's
 * init with its malloc (1) pinned to the boot block (kit 14.3 point 1). Right after vitaGL's init the engine goes on (k15b_resume) while this
 * thread starts the boot screen; the engine then waits at the GL gate until vitaGL and the boot screen are up (kit 14.3's gate opening).
 *
 * Why that is exact (rule 2: only WHEN the engine's boot runs moves): the engine runs the same code in the same order with the same inputs.
 * (a) The environment: nothing calls setenv / putenv after the Mono thread's own engine_env (host.c; the managed side never calls the C
 *     environment's setter: .NET keeps its own copy) -- getenv on two threads at once is two reads (vitasdk's __env_lock is empty: only a
 *     writer races). (b) vitaGL's malloc (1) and the free user memory are taken with the engine's main thread stopped, as kit 14.4 took them; the other
 *     runtime threads that may still allocate here (the JIT's compiler, compiling what the engine's boot asked for -- under VLX it had begun
 *     before the hold; on kit 14.4's device starts it began 4-9 s after Main -- and the finalizer) wait at newlib's allocator lock, which
 *     this thread holds from the pin to vitaGL's init's return (k15b_alloc_hold, below). (c) The engine's questions to
 *     the host about the loading screen and the launcher's clips (Runtime/K10Boot.cs, Runtime/K12BootSeq.cs: shepherd_vita_k10_api /
 *     shepherd_vita_k12_api, answered from the boot screen's state) are asked after the GL gate (Boot.Run defers their two lines when this row
 *     is on), so they see what they saw in kit 14.4. (d) The TLS survey at the gate (kit 14.3 point 4) is unchanged.
 * SHEPHERD_K15_LOGOS=0 (or the track master SHEPHERD_K15_BOOT=0) = kit 14.4's order exactly: the runtime parks at Main's door, the engine's
 * checkpoints and gate return at once (the host hands it no hold word).
 * TEST (VLX: its runtime reaches its GL gate before its logos end): SHEPHERD_K15_LOGOS_TEST_MS=<ms> asks the hold that long after the
 * logos' end (the engine's boot then runs where longer logos would be: up to the GL gate if long enough); SHEPHERD_K15_LOGOS_TEST_CP=<n> sets
 * the hold from the start for checkpoint n and later (0 = Main's door: kit 14.4's park through this row's code; 99 = the GL gate);
 * SHEPHERD_K15_LOGOS_TEST_RACE=<n> (the review's finding 2: the device's own path) lets the engine run past checkpoint n and only then has this
 * thread ask the hold, WHILE the engine runs -- its next checkpoint answers through the host's word read on another core (the release and vitaGL
 * still wait for the logos' end); SHEPHERD_K15_LOGOS_TEST_NEGCTL=1 (finding 4: the gates' negative control; the engine reads it, Runtime/K15Boot.cs)
 * asks the loading screen's two questions BEFORE the GL gate, as if the row had not moved them: the records must differ from the OFF arm's.
 * The "K15 logos" line (both arms, every launcher start; SHEPHERD_K15_PACELINE=0: none) prints both clips' pictures, late pictures, slowest
 * decode, time span and their sound's gaps against its own clock (launcher.c's counters): what this row could disturb, beside the owner's eyes and ears. */

#define K15B_GLGATE 99
static int g_k15b_test_cp = -1, g_k15b_race_n = -1, g_k15b_negctl;
static unsigned g_k15b_test_ms;
static volatile int g_k15b_hold;       /* 0 = none; n + 1 = the engine stops at its first checkpoint numbered n or above (this thread's ask: 1) */
static volatile int g_k15b_asked;      /* 1 once the hold is asked (this thread at the logos' end; a TEST_CP hold from the start): Main's door waits no longer */
static volatile int g_k15b_answered;   /* 1 once the hold is answered (by a checkpoint, the GL gate, the thread's end or this thread: one CAS) */
static volatile int g_k15b_where;      /* the engine: 0 running, 1 stopped at a checkpoint, 2 at the GL gate, 3 past it, 4 its thread ended */
static volatile int g_k15b_cp = -1;    /* what answered the hold: a checkpoint's number, K15B_GLGATE, -2 = the thread's end */
static volatile int g_k15b_in_pre, g_k15b_cp_pre;   /* the Mono thread at checkpoint 0's second place (right before Main); the answer came there */
static volatile int g_k15b_raced, g_k15b_race_cp = -1, g_k15b_race_pre;   /* TEST (race): the engine passed checkpoint race_cp and went on */
static volatile int g_k15b_jit_seen;   /* the JIT's compiler thread had begun (its PIN call) when the hold was answered */
static volatile int g_k15b_jit_started;
static SceUID g_k15b_held = -1, g_k15b_resume = -1, g_k15b_race = -1;
static SceUInt64 g_k15b_t_door, g_k15b_t_main, g_k15b_t_logos, g_k15b_t_ask, g_k15b_t_held, g_k15b_t_resume, g_k15b_t_gl, g_k15b_t_glopen, g_k15b_t_race;
static unsigned g_k15b_court_ms, g_k15b_logo_ms;
static int g_k15b_logos_capped;

static const char *k15b_cp_name (int id, int pre)
{
	switch (id) {
	case 0: return pre ? "right before Main (checkpoint 0's second place: the host's lines after the door done, mono_jit_exec next)"
	                   : "Main's door (the runtime up, the engine's assembly loaded: kit 14.4's park)";
	case 1: return "Boot.Run, the engine's log open";
	case 2: return "before the icall registry";
	case 3: return "the icall rows read (icalls.bin)";
	case 4: return "the icall manifest's hash (a 256 KiB piece)";
	case 5: return "the icall names";
	case 6: return "the icall table file read / the name maps made";
	case 7: return "the icall binds done";
	case 8: return "the property bags and stubs done";
	case 9: return "the icall table file written (the registry's slow path)";
	case K15B_GLGATE: return "the GL gate (the registry up; before the GL backend and the loading screen's questions)";
	case -2: return "the engine's thread ended";
	}
	return "an unnamed checkpoint";
}

/* host main, kit 14.3's overlap decided (the last environment reads before the Mono thread) */
static void k15b_decide (int k142_ov)
{
	const char *lg = getenv ("SHEPHERD_K15_LOGOS"), *ms = getenv ("SHEPHERD_K15_BOOT"), *tc = getenv ("SHEPHERD_K15_LOGOS_TEST_CP");
	const char *tr = getenv ("SHEPHERD_K15_LOGOS_TEST_RACE"), *nc = getenv ("SHEPHERD_K15_LOGOS_TEST_NEGCTL"), *iv = getenv ("SHEPHERD_K10_IL_VRAM_MB");
	const char *why = NULL;
	if (!g_k8_launch) return;   /* (not a launcher build: no line) */
	if (!g_k143b_ov && !k142_ov && iv && *iv && strcmp (iv, "0"))   /* (the review's finding 9: say it here, not only two lines up) */
		why = "kit 14.3's overlap is off this start: SHEPHERD_K10_IL_VRAM_MB (the IL pool in video memory) turns kit 14.2's partition behind the logos off, and with it 14.3's and this row";
	else if (!g_k143b_ov) why = "kit 14.3's overlap is off this start (its K143 line says why)";
	else if ((lg && !strcmp (lg, "0")) || (ms && !strcmp (ms, "0"))) why = "SHEPHERD_K15_LOGOS=0 / SHEPHERD_K15_BOOT=0";
	else {
		g_k15b_held = sceKernelCreateSema ("shepherd-k15-held", 0, 0, 1, NULL);
		g_k15b_resume = sceKernelCreateSema ("shepherd-k15-resume", 0, 0, 1, NULL);
		if (g_k15b_held < 0 || g_k15b_resume < 0) why = "no semaphore for the hold";
	}
	g_k15b_on = why == NULL;
	if (g_k15b_on) {
		if (tr && *tr) {   /* TEST (race): the engine calls in at its first checkpoint n or above -- there it goes on, and this thread asks */
			int n = atoi (tr);
			if (n >= 0 && n <= K15B_GLGATE && (g_k15b_race = sceKernelCreateSema ("shepherd-k15-race", 0, 0, 1, NULL)) >= 0) { g_k15b_race_n = n; g_k15b_hold = n + 1; }
		}
		if (g_k15b_race_n < 0) {   /* (the race arm alone: TEST_MS / TEST_CP not with it) */
			g_k15b_test_ms = env_uint ("SHEPHERD_K15_LOGOS_TEST_MS", 0, 600000, 0);
			if (tc && *tc) {
				int n = atoi (tc);
				if (n >= 0 && n <= K15B_GLGATE) { g_k15b_test_cp = n; g_k15b_hold = n + 1; g_k15b_asked = 1; }
			}
		}
		g_k15b_negctl = nc && !strcmp (nc, "1");
	}
	LOG ("K15 boot work during the logos: %s%s%s", g_k15b_on ? "ON (kit 15 boot; SHEPHERD_K15_LOGOS=0 = kit 14.4's order): the runtime does not park at Main's door -- the engine's boot "
	     "(its log, the icall registry) runs behind the logos up to its GL gate; at the logos' end it stops at its next checkpoint while vitaGL comes up, then goes on while the "
	     "boot screen starts" : "kit 14.4's order (", g_k15b_on ? "" : why, g_k15b_on ? "" : "): the runtime parks before Main until vitaGL and the boot screen are up");
	if (g_k15b_on && g_k15b_race_n >= 0)
		LOG ("K15 TEST (race, SHEPHERD_K15_LOGOS_TEST_RACE=%d): the engine goes on at its first checkpoint %d or above; only then this thread asks the hold, WHILE the "
		     "engine runs -- its next checkpoint answers (the device's own path: the logos end while the engine is inside its boot); the release and vitaGL "
		     "still wait for the logos' end", g_k15b_race_n, g_k15b_race_n);
	else if (g_k15b_on && (g_k15b_test_ms || g_k15b_test_cp >= 0))
		LOG ("K15 TEST: %s%u ms after the logos' end; checkpoint %d (TEST arms: the boot is longer than it needs to be)", g_k15b_test_ms ? "the hold asked " : "the hold's delay ", g_k15b_test_ms, g_k15b_test_cp);
	if (g_k15b_on && g_k15b_negctl)
		LOG ("K15 TEST (negative control, SHEPHERD_K15_LOGOS_TEST_NEGCTL=1): the engine asks its loading screen's two questions BEFORE its GL gate, as if this row had "
		     "not moved them -- before vitaGL they answer 'no boot screen' and the engine plays the game's own splash: the records MUST differ from the OFF arm's");
}

/* TEST (race): the engine passed checkpoint id (or reached its GL gate, or its thread ended) -- it goes on; the main thread asks the hold now */
static void k15b_race_go (int id)
{
	g_k15b_raced = 1;
	g_k15b_race_cp = id;
	g_k15b_race_pre = g_k15b_in_pre;
	g_k15b_t_race = sceKernelGetProcessTimeWide ();
	g_k15b_hold = 0;
	__sync_synchronize ();
	sceKernelSignalSema (g_k15b_race, 1);
}

/* the engine stops here (the Mono thread) when the hold asks for this checkpoint: it says so, then waits until vitaGL's init has returned */
static void k15b_checkpoint (int id)
{
	if (!g_k15b_on || g_k143b_gate_open) return;
	int h = g_k15b_hold;
	if (!h || id < h - 1 || g_k15b_answered) return;
	if (g_k15b_race_n >= 0 && !g_k15b_raced) {   /* TEST (race): not here -- the main thread asks once the engine has gone on */
		k15b_race_go (id);
		return;
	}
	if (!__sync_bool_compare_and_swap (&g_k15b_answered, 0, 1)) return;
	g_k15b_cp = id;
	g_k15b_cp_pre = g_k15b_in_pre;
	g_k15b_jit_seen = g_k15b_jit_started;
	g_k15b_t_held = sceKernelGetProcessTimeWide ();
	g_k15b_where = 1;
	__sync_synchronize ();
	sceKernelSignalSema (g_k15b_held, 1);
	sceKernelWaitSema (g_k15b_resume, 1, NULL);
	g_k15b_where = 0;
}

/* the Mono thread at Main's door (kit 14.3's gate, k143b_at_gate): never while the launcher loads its second clip from the card -- it waits
 * while the first clip plays or the second is being loaded (at most 10 s; a hold ends the wait), then checkpoint 0 */
static void k15b_door (void)
{
	const K8Launch *l = g_k8_launch;
	unsigned w = 0;
	g_k15b_t_door = sceKernelGetProcessTimeWide ();
	while (l && !g_k8_released && !g_k15b_asked && w < 10000u && (l->splash_state == 1 || (l->k12_seq && l->splash_state == 2 && l->k12_clip2_state == 0))) {
		sceKernelDelayThread (2000);
		w += 2;
	}
	g_k15b_court_ms = w;
	k15b_checkpoint (0);
	g_k15b_t_main = sceKernelGetProcessTimeWide ();
}

/* the Mono thread right before mono_jit_exec, the host's lines after Main's door done (H10, the memory line, the FP line, kit 14.4's VPK stamps):
 * checkpoint 0's second place -- it splits the door's ~1.1 s to checkpoint 1 (DEVICE 4b: these lines 0.42 s, then Mono's own entry into Main
 * 0.66 s), so a hold asked there waits at most the second part (the review's finding 6) */
static void k15b_premain (void)
{
	if (!g_k15b_on) return;
	g_k15b_in_pre = 1;
	k15b_checkpoint (0);
	g_k15b_in_pre = 0;
}

/* the engine's GL gate (the Mono thread, once): wait for kit 14.3's gate (vitaGL and the boot screen up); answers a hold not yet answered */
static void k15b_gl_gate (void)
{
	if (!g_k15b_on || g_k15b_where >= 2) return;
	g_k15b_t_gl = sceKernelGetProcessTimeWide ();
	g_k15b_where = 2;
	__sync_synchronize ();
	if (g_k15b_race_n >= 0 && !g_k15b_raced)
		k15b_race_go (K15B_GLGATE);   /* TEST (race): checkpoint n was not on this boot's way -- the main thread asks now and finds the engine here */
	else if (g_k15b_hold && __sync_bool_compare_and_swap (&g_k15b_answered, 0, 1)) {
		g_k15b_cp = K15B_GLGATE;
		g_k15b_jit_seen = g_k15b_jit_started;
		g_k15b_t_held = g_k15b_t_gl;
		sceKernelSignalSema (g_k15b_held, 1);
	}
	sceKernelWaitSema (g_k143b_gate, 1, NULL);   /* (signalled once, when the gate opens: at once if it already has) */
	g_k15b_t_glopen = sceKernelGetProcessTimeWide ();
	g_k15b_where = 3;
	k142_steps_line ();   /* (this row: the steps lines here, with every step known -- before Main they were not yet) */
}

/* the Mono thread's end: a hold not yet answered must not leave the main thread waiting */
static void k15b_thread_end (void)
{
	if (!g_k15b_on) return;
	g_k15b_where = 4;
	__sync_synchronize ();
	if (g_k15b_race_n >= 0 && !g_k15b_raced)
		k15b_race_go (-2);   /* (TEST race: never left waiting for a checkpoint that will not come) */
	else if (g_k15b_hold && __sync_bool_compare_and_swap (&g_k15b_answered, 0, 1)) {
		g_k15b_cp = -2;
		g_k15b_t_held = sceKernelGetProcessTimeWide ();
		sceKernelSignalSema (g_k15b_held, 1);
	}
}

/* both of the launcher's clips have ended (or it shows none / could not play them) */
static int k15b_logos_over (const K8Launch *l)
{
	if (!l || !l->release || g_k8_released) return 1;
	if (l->splash_state == 1) return 0;   /* the first clip plays */
	if (l->k12_seq && l->splash_state == 2 && (l->k12_clip2_state == 0 || l->k12_clip2_state == 1)) return 0;   /* the second clip is loaded or plays */
	return 1;
}

/* the main thread, in kit 14.3's overlap where kit 14.4 waited for the runtime's park: wait for the logos' end (polled, at most the launcher's own
 * cap), ask the hold, wait until the engine has stopped (a checkpoint, the GL gate, Main's door or its end) */
static void k15b_logos_wait (void)
{
	const K8Launch *l = g_k8_launch;
	unsigned cap = l && l->wait_ms_max ? l->wait_ms_max : 15000u, w = 0;
	while (!k15b_logos_over (l) && w < cap) {
		sceKernelDelayThread (2000);
		w += 2;
	}
	g_k15b_logos_capped = w >= cap;
	g_k15b_logo_ms = w;
	g_k15b_t_logos = sceKernelGetProcessTimeWide ();
}
static void k15b_hold (void)
{
	int race = g_k15b_race_n >= 0;
	if (race)
		sceKernelWaitSema (g_k15b_race, 1, NULL);   /* TEST (race): the engine has passed checkpoint n (or reached its gate / ended) and runs on */
	else {
		k15b_logos_wait ();
		if (g_k15b_test_ms)
			sceKernelDelayThread (g_k15b_test_ms * 1000u);   /* TEST (VLX): the logos as if longer */
	}
	g_k15b_t_ask = sceKernelGetProcessTimeWide ();
	if (!g_k15b_hold)
		g_k15b_hold = 1;
	g_k15b_asked = 1;
	__sync_synchronize ();
	int wh = g_k15b_where;
	if ((wh == 2 || wh == 4) && __sync_bool_compare_and_swap (&g_k15b_answered, 0, 1)) {   /* at the GL gate already / ended: nothing more will run before vitaGL */
		g_k15b_cp = wh == 2 ? K15B_GLGATE : -2;
		g_k15b_jit_seen = g_k15b_jit_started;
		g_k15b_t_held = g_k15b_t_ask;
	} else
		sceKernelWaitSema (g_k15b_held, 1, NULL);   /* (the engine's next checkpoint, its GL gate or its end answers: on another core, through the word) */
	if (race)
		k15b_logos_wait ();   /* TEST (race): the release and vitaGL only after both clips ended, as in the default arm */
}

/* the main thread, right after vitaGL's init: an engine stopped at a checkpoint goes on (while the boot screen starts) */
static void k15b_resume (void)
{
	if (!g_k15b_on) return;
	g_k15b_t_resume = sceKernelGetProcessTimeWide ();
	g_k15b_hold = 0;
	__sync_synchronize ();
	if (g_k15b_where == 1)
		sceKernelSignalSema (g_k15b_resume, 1);
}

/* gl_start, around kit 14.3's pin and vitaGL's init (ON only; off: nothing -- kit 14.4's code path). Kit 14.3 point 1 needs that NO thread allocates a
 * smallest chunk between the pin and vitaGL's malloc (1) (inside vglInitExtended, after init_gxm: libvitaGL.a vgl.o -> mem_utils.o vgl_mem_init). In
 * kit 14.4's order nothing else could: the engine had not entered Main. Here the engine's boot ran -- its main thread is stopped at a checkpoint,
 * but the JIT's compiler (compiling what that boot asked for: VLX k15b1 x193on, the K15 line) and the finalizer may still allocate. So newlib's
 * allocator lock (vitasdk's __malloc_lock: a RECURSIVE LwMutex, libc.a mlock.o) is held by this thread from the pin to the init's return: any
 * other thread's malloc / free waits (~0.8 s, DEVICE 14.4 STEP 4b G1 line 768 ms); this thread's own (the pin, vitaGL's init) pass. Why it cannot
 * deadlock (read from libvitaGL.a's objects and the host): between the two calls this thread logs nothing (no log lock), takes no host mutex that
 * an allocating thread holds (k10_vglmem.c's spill mutex is never held across a newlib call), and vitaGL's init waits on no other thread
 * (vgl.o / gxm.o / mem_utils.o wait only for the display's vblank; its collector thread, created there, first waits on its own semaphore). */
static SceUInt64 g_k15b_t_alloc0, g_k15b_alloc_us;
static void k15b_alloc_hold (int on)
{
#if !defined (SHEPHERD_MAC_CHECK)
	if (!g_k15b_on) return;
	if (on) { __malloc_lock (_REENT); g_k15b_t_alloc0 = sceKernelGetProcessTimeWide (); }
	else if (g_k15b_t_alloc0) { g_k15b_alloc_us = sceKernelGetProcessTimeWide () - g_k15b_t_alloc0; __malloc_unlock (_REENT); }
#else
	(void) on;
#endif
}

/* the JIT's compiler thread begins (its PIN call; shepherd_vita_pin) */
static void k15b_note_pin (const char *who)
{
	if (g_k15b_on && who && !strcmp (who, "jit-compiler"))
		g_k15b_jit_started = 1;
}

static double k15b_s (SceUInt64 t) { return (double) t / 1e6; }
static double k15b_d (SceUInt64 a, SceUInt64 b) { return b > a ? (double) (b - a) / 1e6 : 0.0; }
/* the K15 lines (with the steps lines, at the GL gate's passage): the times, then the sums */
static void k15b_line (void)
{
	if (!g_k15b_on) return;
	SceUInt64 run0 = g_k15b_t_main ? g_k15b_t_main : g_k15b_t_door, held = g_k15b_t_held, logos = g_k15b_t_logos;
	int cp = g_k15b_cp, at_cp = cp >= 0 && cp != K15B_GLGATE;
	int test = g_k15b_race_n >= 0 || g_k15b_test_ms || g_k15b_test_cp >= 0 || g_k15b_negctl;
	/* the engine's boot work before its GL gate: behind the logos (Main's door + the second clip's start .. the hold or the logos' end), while
	 * vitaGL / the boot screen came up (the resume .. the GL gate), and in all (Main's door .. the GL gate, less the stop) */
	double under = 0, during = 0, stop_cp = 0, stop_gl = k15b_d (g_k15b_t_gl, g_k15b_t_glopen), lat = 0;
	if (run0 && held > run0) under = k15b_d (run0, held < logos || !logos ? held : logos);
	if (at_cp) {
		stop_cp = k15b_d (held, g_k15b_t_resume);
		during = k15b_d (g_k15b_t_resume, g_k15b_t_gl);
	}
	/* the hold's wait: from the ask to the answer -- a checkpoint's stop, or the GL gate / the thread's end reached after the ask (0: a TEST hold set
	 * before; this thread found the engine at the gate; at Main's door itself kit 14.4's main thread waited for the runtime's park as long) */
	if (!(cp == 0 && !g_k15b_cp_pre)) lat = k15b_d (g_k15b_t_ask, held);
	double work = k15b_d (run0, g_k15b_t_gl) - (held > run0 ? stop_cp : 0.0);   /* (a stop at Main's door lies before run0: the door's stamp follows it) */
	/* this start against kit 14.4's order (the review's finding 7: a measure inside one run): there the engine parked at Main's door until the gate
	 * opened -- 'lat' earlier, since this thread waited that long for the stop before its release and vitaGL -- and then did this same work */
	double sooner = k15b_s (g_k143b_t_open) - lat + work - k15b_s (g_k15b_t_glopen);
	LOG ("K15 boot work during the logos (process time, s): Main's door %.3f (waited %u ms for the launcher's second clip to start) | the logos ended %.3f%s | the hold "
	     "asked %.3f, answered %.3f at %s | the IL reader ended + the user memory measured %.3f | released %.3f | vitaGL up %.3f, the engine went on %.3f | the boot screen "
	     "%.3f | the GL gate reached %.3f, opened %.3f (waited there %.3f s)",
	     k15b_s (g_k15b_t_door), g_k15b_court_ms, k15b_s (logos), g_k15b_logos_capped ? " (NOT seen to end: the launcher's cap)" : "",
	     k15b_s (g_k15b_t_ask), k15b_s (held), k15b_cp_name (cp, g_k15b_cp_pre),
	     k15b_s (g_k143b_t_quiet), k15b_s (g_k142_t [4]), k15b_s (g_k142_t [5]), k15b_s (g_k15b_t_resume), k15b_s (g_k142_t [6]),
	     k15b_s (g_k15b_t_gl), k15b_s (g_k143b_t_open), stop_gl);
	LOG ("K15 the engine's boot before its GL gate (s): %.3f behind the logos, %.3f while vitaGL / the boot screen came up, %.3f of its own work in all | the hold's wait %.3f "
	     "(asked .. answered), then stopped %.3f at the checkpoint + %.3f at the GL gate%s | newlib's allocator held %.0f ms for the pin and vitaGL's init | against kit 14.4's "
	     "order (DERIVED in this line: there the engine parked at Main's door until the gate opened, %.3f s earlier, then did this work): its GL work %.3f s sooner%s -- "
	     "SHEPHERD_K15_LOGOS=0 = kit 14.4",
	     under, during, work, lat, stop_cp, stop_gl, g_k15b_jit_seen ? " | the JIT's compiler had begun (it waited at newlib's allocator during the pin and vitaGL's init)" : "",
	     (double) g_k15b_alloc_us / 1000.0, lat, sooner, test ? " (a TEST arm: not this row's saving)" : "");
	if (g_k15b_race_n >= 0)
		LOG ("K15 TEST (race): the engine passed %s (checkpoint %d) at %.3f s and went on; this thread asked the hold at %.3f s while it ran; %s answered at %.3f s",
		     g_k15b_raced ? k15b_cp_name (g_k15b_race_cp, g_k15b_race_pre) : "nothing", g_k15b_race_cp, k15b_s (g_k15b_t_race), k15b_s (g_k15b_t_ask),
		     k15b_cp_name (cp, g_k15b_cp_pre), k15b_s (held));
}

/* the launcher's two clips as they played (both arms of the logos row, every launcher start; the review's finding 3): pictures shown / in the clip, late
 * pictures (shown over 17 ms past their time), the slowest decode, the first picture .. the clip's end, and the sound against its own clock (grains given
 * to the port / in the clip; gaps = an output back over half a grain later than the sound's clock said: the port ran dry; how far behind in all). Called
 * right after the K8 BOOT line (the release has joined both sound threads). SHEPHERD_K15_PACELINE=0: no line. */
static void k15b_pace_line (void)
{
	const K8Launch *l = g_k8_launch;
	const char *e = getenv ("SHEPHERD_K15_PACELINE");
	if (!l || !l->release || (e && !strcmp (e, "0")) || l->splash_state == 0) return;
	char c2 [400] = "";
	if (l->k12_seq && l->k12_clip2_state != 0)
		snprintf (c2, sizeof c2, " | clip 2 '%.40s' %u of %u pictures, %u late, slowest decode %.1f ms, %.3f-%.3f s; its sound %u of %u grains out, %u gap(s), %.1f ms behind its clock",
			  l->k12_clip2, l->k12_clip2_shown, l->k12_clip2_total, l->k12_clip2_late, l->k15_clip2_dmax / 1000.0,
			  k15b_s (l->k12_t_clip2_first), k15b_s (l->k12_t_clip2_end), l->k15_audio_out [1], l->k15_audio_grains [1], l->k15_audio_late [1], l->k15_audio_behind_us [1] / 1000.0);
	LOG ("K15 logos (kit 15 boot, both arms; the launcher's clips as they played, process time): clip 1 '%.40s' %u of %u pictures, %u late (over 17 ms past their time), "
	     "slowest decode %.1f ms, %.3f-%.3f s; its sound %u of %u grains out, %u gap(s) (an output back over half a grain later than the sound's own clock: the port ran "
	     "dry), %.1f ms behind its clock in all%s -- the same late / gap counts in both arms = the logos as kit 14.4 played them (the grains out stop where the next "
	     "clip / the release cut the sound)", l->clip, l->frames_shown, l->frames_total, l->frames_late, l->decode_us_max / 1000.0, k15b_s (l->t_first_frame),
	     k15b_s (l->t_splash_end), l->k15_audio_out [0], l->k15_audio_grains [0], l->k15_audio_late [0], l->k15_audio_behind_us [0] / 1000.0, c2);
}

/* the engine's export (Runtime/K15Boot.cs): op 0 = the hold word (0 = this row is off: the engine never calls again), 1 = checkpoint <arg>,
 * 2 = the GL gate */
intptr_t shepherd_vita_k15b (int op, int arg);
intptr_t shepherd_vita_k15b (int op, int arg)
{
	switch (op) {
	case 0: return g_k15b_on ? (intptr_t) &g_k15b_hold : 0;
	case 1: k15b_checkpoint (arg); return 0;
	case 2: k15b_gl_gate (); return 0;
	}
	return 0;
}
