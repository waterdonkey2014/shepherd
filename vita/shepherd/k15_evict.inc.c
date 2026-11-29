/* k15_evict.inc.c: SHEPHERD-VITA kit 15, track evict (vita/notes/kit15-evict.md) -- the host side of JIT EVICTION (vita/patches/k15-evict.patch).
 * Included by host.c only in a JIT app (-DSHEPHERD_JIT), before k8_jit_host.inc.c, whose k8_jit_setup calls k15_evict_config once the code
 * block is the runtime's (before the runtime starts: the tier reads the configuration at its init).
 *
 * The row (exact: which entry points are compiled, and when, changes -- what they compute never does; ON by default):
 *   kit 14.4's JIT compiled the game's busiest code into a fixed 2 MiB block, and nothing ever left it: a full block compiled nothing more
 *   for the session. Now a trace can be EVICTED: with every thread stopped, any trace whose code or data a thread's stack or registers
 *   still hold stays; the others are unhooked (the entry point back to counting, as the transform left it), their side data goes back to
 *   newlib, and their code range -- overwritten first -- is used for the next compile. WHEN (decided in the runtime, game-neutral; this
 *   file passes the switches, the heartbeat, the scene notes and the memory ladder's level, and prints the lines):
 *   - an AREA HANDOFF (the engine's note, checkpoint kind 15: a scene load starts, or the game unloads its unused assets): every running
 *     trace is marked; GRACE frames later whatever has not run since -- the left area's own code -- is dropped; what the new area shares
 *     ran, and stays;
 *   - IDLE: an area can be left without a handoff the host hears of (an area built inside the scene already loaded): with the clock (a
 *     sweep every CLOCK frames, which marks every compiled trace -- running or still being measured) a trace no sweep has seen run for
 *     IDLE frames is dropped;
 *   - PRESSURE: under LOW_KIB of room in the block (or a compile that found none) the next heartbeat drops dead code (recompiles' old
 *     code, switched-off traces) and then the traces longest not run (a clock sweep every CLOCK frames gives the ages) until TARGET_KIB
 *     is free; an entry point that turns hot meanwhile is no longer switched off for the session: it counts on;
 *   - the MEMORY LADDER: when its level reaches LADDER every trace not run since the last sweep goes (its side data is what comes back).
 * Switches (env file; whole numbers):
 *   SHEPHERD_JIT_EVICT=0              the row off = kit 14.4 (the block only fills; a full block switches entry points off)
 *   SHEPHERD_JIT_EVICT_HANDOFF=0      no area policy (pressure and the ladder stay)        SHEPHERD_JIT_EVICT_GRACE=<frames> default 300
 *   SHEPHERD_JIT_EVICT_CLOCK=<frames> default 600 (0 = no sweeps: no ages)                SHEPHERD_JIT_EVICT_LADDER=<level> default 2 (0 = never)
 *   SHEPHERD_JIT_EVICT_IDLE=<frames>  default 1800 (0 = never)
 *   SHEPHERD_JIT_EVICT_LOW_KIB=<n>    default 128     SHEPHERD_JIT_EVICT_TARGET_KIB=<n> default 384
 *   SHEPHERD_JIT_EVICT_POISON=0       evicted code is not overwritten before reuse (default 1: a Thumb UDF in every halfword)
 *   SHEPHERD_JIT_EVICT_SIDE=0         an evicted trace keeps its side data (its record, its trap table)
 *   SHEPHERD_JIT_EVICT_REHEAT=<hits>  hits before an evicted entry point is queued again (default 0 = SHEPHERD_JIT_THRESHOLD)
 * Test only: SHEPHERD_JIT_EVICT_EVERY=<frames> (every trace nothing holds evicted at the heartbeat that many frames after the last pass),
 *   SHEPHERD_JIT_EVICT_HANDOFF=2 (the same at every scene note), SHEPHERD_JIT_EVICT_DEEP=<n> (a pass from INSIDE the interpreter at every
 *   n-th queue request / slow exit, on whatever thread, with its callers running: where the stack rule is really asked),
 *   SHEPHERD_JIT_EVICT_NEGCTL=1 (the negative control, must FAIL -- use it with DEEP: the stacks are not read, running code is evicted).
 * Lines: "J1 evict ..." at the start; "J3 evict f=<frame> ..." at each pass and each scene note; "<tag> j2 ..." at every checkpoint (the
 * whole JIT report: so a run whose END is lost still has it); "J2 kit 15 evict ..." / "J2 kit 15 block ..." at the END -- and at a FAIL END
 * (the host's own end of a run the runtime cannot finish: kit 14.4 STEP 1 lost the J2 report there). A runtime without the patch (weak
 * symbols, NULL): no row; the line says so. */
extern void mono_shepjit_evict_config (const int *cfg, int n) __attribute__ ((weak));
extern int mono_shepjit_evict_beat (int frame, int ladder_level, int *out) __attribute__ ((weak));
extern int mono_shepjit_evict_area (int frame, int *out) __attribute__ ((weak));
#define K15_EV_OUT_N 24   /* the runtime's out [] (SJ_EV_OUT_N, shepjit.h) */
#define K15_EV_CFG_N 14   /* its configuration (SJ_EV_CFG_N) */

static int g_k15_ev_have, g_k15_ev_on, g_k15_ev_done;
static void k15_card_beat (int frame);                       /* kit 15 cardstore (k15_card.inc.c): the boot area's blob at the first heartbeat */
static void k15_card_scene (int frame, const char *note);    /* ... and each area's at its scene note */
static int g_k15_ev_cfg [K15_EV_CFG_N];
static unsigned g_k15_ev_beats, g_k15_ev_scenes, g_k15_ev_lines;

/* a whole number lo..hi from the env file (blanks / a CR around it allowed); anything else: the default and a WARN line */
static int k15_env_i (const char *name, int lo, int hi, int def)
{
	const char *v = getenv (name);
	if (!v || !*v)
		return def;
	const char *p = v;
	while (*p == ' ' || *p == '\t') p++;
	long long n = 0;
	int digits = 0;
	while (*p >= '0' && *p <= '9' && digits < 9) { n = n * 10 + (*p - '0'); p++; digits++; }
	while (*p == ' ' || *p == '\t' || *p == '\r' || *p == '\n') p++;
	if (!digits || *p || n < lo || n > hi) {
		LOG ("WARN J1 evict: %s=%s is not a whole number from %d to %d -- the default %d is used", name, v, lo, hi, def);
		return def;
	}
	return (int) n;
}

/* k8_jit_setup, once the block is the runtime's (the JIT is on) */
static void k15_evict_config (void)
{
	if (g_k15_ev_done)
		return;
	g_k15_ev_done = 1;
	g_k15_ev_have = mono_shepjit_evict_config && mono_shepjit_evict_beat && mono_shepjit_evict_area;
	int on = g_k15_ev_have ? k15_env_i ("SHEPHERD_JIT_EVICT", 0, 1, 1) : 0;
	if (!on) {
		if (g_k15_ev_have) {
			int off = 0;
			mono_shepjit_evict_config (&off, 1);
		}
		LOG ("J1 evict off (%s): compiled code never leaves the block; a full block switches entry points off for the session, as kit 14.4",
		     g_k15_ev_have ? "SHEPHERD_JIT_EVICT=0" : "no k15-evict.patch in this runtime");
		k151_oneway_config (0, 0);   /* kit 15.1 oneway (k151_oneway.inc.c): off with eviction -- no exit table reaches the engine */
		return;
	}
	int *c = g_k15_ev_cfg;
	c [0] = 1;
	c [1] = k15_env_i ("SHEPHERD_JIT_EVICT_POISON", 0, 1, 1);
	c [2] = k15_env_i ("SHEPHERD_JIT_EVICT_GRACE", 0, 1000000, 300);
	c [3] = k15_env_i ("SHEPHERD_JIT_EVICT_CLOCK", 0, 1000000, 600);
	c [4] = k15_env_i ("SHEPHERD_JIT_EVICT_EVERY", 0, 1000000, 0);
	c [5] = k15_env_i ("SHEPHERD_JIT_EVICT_HANDOFF", 0, 2, 1);
	c [6] = k15_env_i ("SHEPHERD_JIT_EVICT_DEEP", 0, 1000000, 0);
	c [7] = k15_env_i ("SHEPHERD_JIT_EVICT_NEGCTL", 0, 1, 0);
	c [8] = k15_env_i ("SHEPHERD_JIT_EVICT_SIDE", 0, 1, 1);
	c [9] = k15_env_i ("SHEPHERD_JIT_EVICT_REHEAT", 0, 1000000, 0);
	c [10] = k15_env_i ("SHEPHERD_JIT_EVICT_LOW_KIB", 0, 16384, 128);
	c [11] = k15_env_i ("SHEPHERD_JIT_EVICT_TARGET_KIB", 0, 16384, 384);
	c [12] = k15_env_i ("SHEPHERD_JIT_EVICT_LADDER", 0, 5, 2);
	c [13] = k15_env_i ("SHEPHERD_JIT_EVICT_IDLE", 0, 10000000, 1800);
	mono_shepjit_evict_config (c, K15_EV_CFG_N);
	g_k15_ev_on = 1;
	char t [320] = "";
	int tn = 0;
	if (c [4])
		tn += snprintf (t + tn, sizeof (t) - tn, "; TEST: every trace nothing holds evicted every %d frames (SHEPHERD_JIT_EVICT_EVERY)", c [4]);
	if (c [5] == 2 && tn < (int) sizeof (t))
		tn += snprintf (t + tn, sizeof (t) - tn, "; TEST: the same at every scene note (SHEPHERD_JIT_EVICT_HANDOFF=2)");
	if (c [6] && tn < (int) sizeof (t))
		tn += snprintf (t + tn, sizeof (t) - tn, "; TEST: a pass from inside the interpreter at every %d-th queue request / slow exit (SHEPHERD_JIT_EVICT_DEEP)", c [6]);
	if (c [7] && tn < (int) sizeof (t))
		snprintf (t + tn, sizeof (t) - tn, "; NEGATIVE CONTROL: the stacks are not read, running code is evicted -- this run must fail (SHEPHERD_JIT_EVICT_NEGCTL=1)");
	LOG ("J1 evict ON (kit 15 evict; SHEPHERD_JIT_EVICT=0 = kit 14.4): compiled code can leave the block -- with every thread stopped, a trace no stack or register "
	     "holds is unhooked (its entry point counts again), its side data %s, its code %s and the place used for the next compile | when: %s; under %d KiB of room "
	     "the heartbeat drops dead code, then the traces longest not run, until %d KiB is free (clock sweep every %d frames); a trace no sweep has seen run for %d "
	     "frames is dropped; the memory ladder's level %d drops every trace not run since the last sweep; an evicted entry point is queued again after %d hits "
	     "(0 = the threshold)%s",
	     c [8] ? "goes back to newlib" : "is kept", c [1] ? "is overwritten" : "is left as it is",
	     c [5] == 1 ? "an area handoff (a scene load starts; the game unloads its unused assets) marks every running trace, and what has not run in the frames after it (SHEPHERD_JIT_EVICT_GRACE below) is dropped" : c [5] == 2 ? "at every scene load, everything (TEST)" : "no area policy (SHEPHERD_JIT_EVICT_HANDOFF=0)",
	     c [10], c [11], c [3], c [13], c [12], c [9], t);
	if (c [5] == 1)
		LOG ("J1 evict: the area handoff's grace %d frames (SHEPHERD_JIT_EVICT_GRACE)", c [2]);
	k151_oneway_config (c [5] == 1, c [2]);   /* kit 15.1 oneway (k151_oneway.inc.c): the port's one-way exits as area handoffs (SHEPHERD_K151_ONEWAY=0 = the two rules above) */
}

static const char *k15_ev_mode (int m)
{
	switch (m) {
	case 0: return "dead code only";
	case 1: return "every trace nothing holds (TEST)";
	case 2: return "the area left";
	case 3: return "pressure";
	case 4: return "cold (the memory ladder)";
	case 5: return "idle (not run for a long while)";
	default: return "?";
	}
}

static void k15_evict_line (int frame, const char *why, const int *o)
{
	g_k15_ev_lines++;
	if (o [21]) {
		LOG ("J3 evict f=%d wall=%.1fs (%s; %s): another pass was running -- nothing done", frame, wall_s (), why, k15_ev_mode (o [0]));
		return;
	}
	if (o [20]) {
		LOG ("WARN J3 evict f=%d (%s; %s): newlib refused the pass its lists -- nothing judged, nothing evicted; the request stays and is asked again "
		     "after a back-off", frame, why, k15_ev_mode (o [0]));
		return;
	}
	int us = o [13] + o [14] + o [15] + o [16] + o [17];
	LOG ("J3 evict f=%d wall=%.1fs (%s; %s): %d candidates; EVICTED %d traces (%d KiB of code; %d KiB of side data back to newlib), dead code reclaimed %d KiB "
	     "(%d switched-off traces, %d pieces of recompiles' old code); left alone: %d by an address in their code on a stack, %d by their trace's data on a stack, "
	     "%d in the compiler's queue; %d running traces stay compiled; room in the block %d KiB | %d stack words of %d threads read (%d whole stacks), %.1f ms in all = "
	     "the stop %.1f + lists %.1f + stacks %.1f + unhook %.1f + restart %.1f",
	     frame, wall_s (), why, k15_ev_mode (o [0]), o [1], o [2], o [3] / 1024, o [18] / 1024, (o [5] + o [7]) / 1024, o [4], o [6], o [8], o [9], o [10], o [22], o [19],
	     o [11], o [12] / 1000, o [12] % 1000, us / 1000.0, o [13] / 1000.0, o [14] / 1000.0, o [15] / 1000.0, o [16] / 1000.0, o [17] / 1000.0);
}

/* every heartbeat (50 frames; the Mono main thread, inside the engine's checkpoint call), after the memory ladder's own step */
static void k15_evict_beat (int frame)
{
	k15_card_beat (frame);   /* kit 15 cardstore (off by default: one test and out) */
	if (!g_k15_ev_on)
		return;
	g_k15_ev_beats++;
	int o [K15_EV_OUT_N];
	int level = k10m.ladder ? k10_level : 0;
	if (mono_shepjit_evict_beat (frame, level, o))
		k15_evict_line (frame, "the heartbeat", o);
}

/* checkpoint kind 15: a scene load starts / the game unloads its unused assets (the area handoff) */
static void k15_evict_scene (int frame, const char *note)
{
	/* kit 15 cardstore: the area's blob opened / the bake's area mark (off by default). Kit 15.1 oneway: a one-way exit's note ("exit: <label>")
	 * does NOT reach the store -- it sees kit 15's notes exactly; whether the store loads code at an exit is its own row's rule, still to come */
	if (!note || strncmp (note, "exit: ", 6))
		k15_card_scene (frame, note);
	if (!g_k15_ev_on || !g_k15_ev_cfg [5])
		return;
	if (k151_oneway_skip (note))   /* kit 15.1 oneway, OPT-IN (SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0): the game's unload call is not a handoff */
		return;
	g_k15_ev_scenes++;
	int o [K15_EV_OUT_N];
	/* kit 15.1 oneway (k151_oneway.inc.c): a one-way exit's note ("exit: <label>") is the same handoff with its own grace -- the runtime takes
	 * the grace as configuration, so it is set around this one call (this thread is the only reader: mono_shepjit_evict_area) */
	int xg = k151_oneway_grace (frame, note), grace = xg >= 0 ? xg : g_k15_ev_cfg [2];
	if (xg >= 0 && xg != g_k15_ev_cfg [2]) {
		int c3 [3] = { g_k15_ev_cfg [0], g_k15_ev_cfg [1], xg };
		mono_shepjit_evict_config (c3, 3);
	}
	int took = mono_shepjit_evict_area (frame, o);
	if (xg >= 0 && xg != g_k15_ev_cfg [2])
		mono_shepjit_evict_config (g_k15_ev_cfg, 3);
	if (took)
		k15_evict_line (frame, note ? note : "a scene load", o);
	else
		LOG ("J3 evict f=%d wall=%.1fs: an area handoff (%s) -- every running trace marked; at the heartbeat %d frames after a handoff, the ones not run since "
		     "it are dropped", frame, wall_s (), note ? note : "a scene load", grace);
}
