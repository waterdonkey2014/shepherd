/* SHEPHERD-VITA device kit 15, track mem (vita/notes/kit15-mem.md): the track's host half -- its defaults rows and the master switch.
 * Included by host.c after k13_defaults.inc.c; k15_mem_defaults_config () runs in main right after the kit #13 defaults table (before
 * k142_overlap_decide and k10_mem_config read SHEPHERD_K10_IL_VRAM_MB). Each row is only a DEFAULT: setenv without overwrite, so a line in the
 * env file always wins.
 *
 * Switches back:
 *   SHEPHERD_K15_MEM=0                       every kit 15 mem row off (the engine's rows read the same master). Read ONCE here, blanks around
 *                                            the value ignored (the env file keeps trailing blanks: "SHEPHERD_K15_MEM=0 " is 0), and the
 *                                            environment rewritten to the decision ("0", or unset = on) before the engine starts, so the
 *                                            engine's readers (K15Mem.Master, BlackFrame.BlackOnBlack, PackedToc.On, BundleIcalls.K15OneHold)
 *                                            see what the host decided: no mixed arm from a near-miss value (kit 14.3's SHEPHERD_STACKS rule).
 *   the row's own variable in the env file   that row alone
 *
 * Rows:
 *   (none ships ON) SHEPHERD_K10_IL_VRAM_MB=4 in Play MT 00098 -- NOT READY as a default (kit 15 mem, verify round): kit 14.4 STEP 5a, the
 *              only device run of this setup (devicelogs/20261116-k144-steps3-5-phone/play-mt.prev.txt, H1 env SHEPHERD_K10_IL_VRAM_MB=4, VRAM
 *              pool 94208 KiB), DREW THE INTRO CLIP BLACK: at CP3500 vitaGL had 1,002 KiB of VRAM and 48 KiB of its RAM pool free; at f3650
 *              it put 1 MiB of GPU memory in newlib (with ~9 MiB of PHYCONT still free), kit 14.3's clip-memory valve gave the decoder's
 *              7 MiB work area back to the pool, and at f5078 "WARN K8 video 'Intro': no VRAM for the decoder's work area ... drawn black".
 *              STEP 1 / 5b (the IL in main RAM) used 93.5 / 95.8 of the 96.0 MiB pool before the clip: the device has no 4 MiB of VRAM to
 *              give at the intro. VLX's pool model (PASS, 0 in newlib) does not model the decoder nor which pool vitaGL spills to, so it
 *              cannot clear it. The game-visible fault outranks the default (the brief's fidelity rule). The block itself is kit 10's and
 *              unchanged: SHEPHERD_K10_IL_VRAM_MB=4 in the env file turns it on (the kit's optional ON arm, kit15-mem.md D3); a build with
 *              -DSHP_K15_IL_VRAM_DEFAULT=1 puts the row back (Play MT 00098 only: GL, MT, not a launcher, not game AOT).
 * One K15 mem defaults line says which rows are on, which the env file set and what the master decided. */

#ifndef SHP_K15_MEM_DEFAULTS_DEFAULT
#define SHP_K15_MEM_DEFAULTS_DEFAULT 1
#endif
#ifndef SHP_K15_IL_VRAM_DEFAULT
#define SHP_K15_IL_VRAM_DEFAULT 0   /* NOT READY: the device drew the Intro clip black with it (above) */
#endif
typedef struct { const char *key, *val; } K15MemDefault;
static const K15MemDefault k15_mem_defaults [] = {
#if SHP_K15_IL_VRAM_DEFAULT && defined (SHEPHERD_GL) && defined (SHP_PLAY_APP) && defined (SHP_MT_DEFAULT) && !defined (SHP_K8_MODULE) && !defined (SHP_GAME_AOT)
	{ "SHEPHERD_K10_IL_VRAM_MB", "4" },
#endif
	{ NULL, NULL }
};

/* The master, read once: 1 = the kit 15 mem rows on (unset, or any value but 0), 0 = off. Blanks (space, tab, VT, FF) around the value are
 * ignored; the environment is then rewritten to the decision so the engine reads exactly it. */
static int k15_mem_master (void)
{
	const char *e = getenv ("SHEPHERD_K15_MEM");
	if (!e)
		return 1;
	const char *s = e;
	size_t n;
	while (*s == ' ' || *s == '\t' || *s == '\v' || *s == '\f')
		s++;
	n = strlen (s);
	while (n && (s [n - 1] == ' ' || s [n - 1] == '\t' || s [n - 1] == '\v' || s [n - 1] == '\f'))
		n--;
	int off = n == 1 && s [0] == '0';
	if (off) {
		if (strcmp (e, "0"))
			LOG ("K15 mem master: SHEPHERD_K15_MEM='%s' read as 0 (blanks ignored); the environment now says 0 for every reader", e);
		setenv ("SHEPHERD_K15_MEM", "0", 1);
	} else {
		LOG ("K15 mem master: SHEPHERD_K15_MEM='%s' is not 0: the rows stay on (unset for every reader)", e);
		unsetenv ("SHEPHERD_K15_MEM");
	}
	return !off;
}

static void k15_mem_defaults_config (void)
{
	char on [200], env [200];
	int n_on = 0, n_env = 0;
	on [0] = env [0] = 0;
	if (!k15_mem_master () || !SHP_K15_MEM_DEFAULTS_DEFAULT) {
		LOG ("K15 mem defaults OFF (SHEPHERD_K15_MEM=0): every kit 15 mem row as kit 14.4 had it");
		return;
	}
	for (size_t i = 0; k15_mem_defaults [i].key; i++) {
		const K15MemDefault *r = &k15_mem_defaults [i];
		const char *was = getenv (r->key);
		if (was) {
			n_env += snprintf (env + n_env, sizeof env - (size_t) n_env, "%s%s=%s", n_env ? " " : "", r->key + 9, was);
			if (n_env >= (int) sizeof env) n_env = (int) sizeof env - 1;
			continue;
		}
		setenv (r->key, r->val, 0);
		n_on += snprintf (on + n_on, sizeof on - (size_t) n_on, "%s%s=%s", n_on ? " " : "", r->key + 9, r->val);
		if (n_on >= (int) sizeof on) n_on = (int) sizeof on - 1;
	}
	{
		const char *il = getenv ("SHEPHERD_K10_IL_VRAM_MB");
		LOG ("K15 mem defaults: on %s | the env file set %s | the IL pool in video memory %s%s%s (%s: kit 14.4 STEP 5a drew the Intro "
		     "clip black -- SHEPHERD_K10_IL_VRAM_MB=4 in the env file = the ON arm, kit 10's H2 IL pool line says what is in force; "
		     "SHEPHERD_K15_MEM=0 = every kit 15 mem row off)",
		     n_on ? on : "none", n_env ? env : "none", il ? "asked (SHEPHERD_K10_IL_VRAM_MB=" : "not asked", il ? il : "", il ? ")" : "",
		     SHP_K15_IL_VRAM_DEFAULT ? "this build's default (-DSHP_K15_IL_VRAM_DEFAULT=1), NOT READY" : "NOT a default");
	}
}
