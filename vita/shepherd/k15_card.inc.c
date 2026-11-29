/* k15_card.inc.c: SHEPHERD-VITA kit 15, track cardstore (vita/notes/kit15-cardstore.md) -- the host side of THE CARD CODE STORE
 * (vita/patches/k15-cardstore.patch). Included by host.c only in a JIT app (-DSHEPHERD_JIT), after k15_evict.inc.c (whose heartbeat and
 * scene note call in here) and before k8_jit_host.inc.c (whose k8_jit_setup calls k15_card_config once the code block is the runtime's).
 *
 * The row (the owner's "precompiled work in deep storage"): the code an area's own game methods compile to on the console's JIT can be
 * made beforehand on the Mac, kept on the card per area and ATTACHED when an entry point turns hot -- no recorded runs in the
 * interpreter's walker, no compile, every path a longer session found already compiled in -- and it leaves through JIT eviction like any
 * other trace. Exact: an attached trace is byte for byte what the JIT compiles from the same record at the same place (the VERIFY arm
 * checks every one); what the store does not hold, or holds for another IR, takes the JIT's own path.
 *
 * KIT 15 SHIPS THIS OFF: the Mac proof only (the ledger: its Vita A/B is kit 15.1, after JIT eviction has proved out on the console). No
 * blob is in a kit; with every switch at its default nothing here runs but one J1 line.
 * Switches (env file; whole numbers):
 *   SHEPHERD_JIT_CARD=1          attach from the blobs in SHEPHERD_JIT_CARD_DIR (default ux0:data/shepherd/cardstore): at each scene load's
 *                                start <dir>/<scene>.sjc is opened (the scene's file name without folder and extension, every character
 *                                but a letter or a digit an underscore); this area's blob and the one before it stay open, the one
 *                                before that is closed; <dir>/_boot.sjc is open from the JIT's start (the tier opens it at its init).
 *                                Needs JIT eviction (its default).
 *   SHEPHERD_JIT_CARD_VERIFY=1   TEST: each attach compared byte for byte with the JIT's own compile from the blob's record
 *   SHEPHERD_JIT_CARD_BAKE=1     a Mac / vlx arm: every compile written to <this app's logs folder>/shepjit-card-bake.sjb
 *                                (vita/tools/k15_cardstore.py makes the blobs from it)
 *   SHEPHERD_JIT_CARD_NEGCTL=1   NEGATIVE CONTROL: the IR hash is not compared (must be caught by VERIFY / lockstep with other-build blobs)
 *   SHEPHERD_JIT_CARD_ID=<text>  appended to the build's identity (a blob made under another identity is refused)
 * Lines: "J1 card ..." at the start; "J3 card f=<frame> ..." at each blob opened / closed / missing; "<tag> j2 kit 15 card ..." at every
 * checkpoint and "J2 kit 15 card ..." at the END when the store or the bake is on. A runtime without the patch (weak symbols): no row.
 *
 * BUILD: compiled in only with build.sh's SHEPHERD_K15_CARD=1 (-DSHP_K15_CARD), and it does something only on a runtime built with
 * SHEPHERD_K15_CARD_PATCH=1 -- both OFF in kit 15, so a kit app carries neither (the row's code costs the eboot ~16 KiB: measured on the
 * proof build, where it moved the span across a 64 KiB page). Without the define the five calls below are empty. */
#ifndef SHP_K15_CARD
static inline void k15_card_config (void) { }
static inline void k15_card_beat (int frame) { (void) frame; }
static inline void k15_card_scene (int frame, const char *note) { (void) frame; (void) note; }
static inline void k15_card_line (const char *head) { (void) head; }
static inline void k15_card_end (void) { }
#else
extern void mono_shepjit_card_config (const int *cfg, int n, const char *bake_path, const char *id, const char *boot_path) __attribute__ ((weak));
extern int mono_shepjit_card_boot (int *out) __attribute__ ((weak));
extern int mono_shepjit_card_open (const char *path, int *out) __attribute__ ((weak));
extern void mono_shepjit_card_close (int slot1, int *out) __attribute__ ((weak));
extern void mono_shepjit_card_area (int frame, const char *name) __attribute__ ((weak));
extern int mono_shepjit_card_report (char *buf, int len) __attribute__ ((weak));
extern void mono_shepjit_card_end (void) __attribute__ ((weak));

static int g_k15_cd_have, g_k15_cd_done, g_k15_cd_load, g_k15_cd_verify, g_k15_cd_bake, g_k15_cd_negctl;
static int g_k15_cd_slot, g_k15_cd_prev, g_k15_cd_boot_done, g_k15_cd_scenes;   /* (slot: this area's blob; prev: the one before it) */
static char g_k15_cd_dir [128], g_k15_cd_cur [48], g_k15_cd_prev_name [48], g_k15_cd_id [96], g_k15_cd_bake_path [192];

/* the area's file name: the scene's base name, [A-Za-z0-9] kept, the rest '_' (vita/tools/k15_cardstore.py area_file is the same rule) */
static void k15_card_file (const char *note, char *out, size_t n)
{
	const char *b = note ? note : "", *s;
	for (s = b; *s; s++)
		if (*s == '/' || *s == '\\')
			b = s + 1;
	const char *dot = strrchr (b, '.');
	size_t len = dot ? (size_t) (dot - b) : strlen (b), j = 0;
	for (size_t i = 0; i < len && j + 1 < n && j < 40; i++) {
		char c = b [i];
		out [j++] = ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z') || (c >= '0' && c <= '9')) ? c : '_';
	}
	out [j] = 0;
	if (!j)
		snprintf (out, n, "_boot");
}

/* k8_jit_setup, after k15_evict_config (the JIT is on; before the runtime starts) */
static void k15_card_config (void)
{
	if (g_k15_cd_done)
		return;
	g_k15_cd_done = 1;
	g_k15_cd_have = mono_shepjit_card_config && mono_shepjit_card_boot && mono_shepjit_card_open && mono_shepjit_card_close && mono_shepjit_card_area && mono_shepjit_card_report && mono_shepjit_card_end;
	if (!g_k15_cd_have) {
		LOG ("J1 card off (no k15-cardstore.patch in this runtime)");
		return;
	}
	g_k15_cd_load = k15_env_i ("SHEPHERD_JIT_CARD", 0, 1, 0);
	g_k15_cd_verify = g_k15_cd_load ? k15_env_i ("SHEPHERD_JIT_CARD_VERIFY", 0, 1, 0) : 0;
	g_k15_cd_bake = k15_env_i ("SHEPHERD_JIT_CARD_BAKE", 0, 1, 0);
	g_k15_cd_negctl = g_k15_cd_load ? k15_env_i ("SHEPHERD_JIT_CARD_NEGCTL", 0, 1, 0) : 0;
	if (g_k15_cd_load && !g_k15_ev_on) {
		LOG ("WARN J1 card: SHEPHERD_JIT_CARD=1 needs JIT eviction (SHEPHERD_JIT_EVICT=0 here): an attached trace leaves through it -- the store stays off");
		g_k15_cd_load = g_k15_cd_verify = g_k15_cd_negctl = 0;
	}
	const char *d = getenv ("SHEPHERD_JIT_CARD_DIR"), *id = getenv ("SHEPHERD_JIT_CARD_ID");
	if (d && *d == '/')
		d++;
	snprintf (g_k15_cd_dir, sizeof (g_k15_cd_dir), "%s", d && *d ? d : DIR_ "/cardstore");
	snprintf (g_k15_cd_id, sizeof (g_k15_cd_id), "%s%s%s", SHP_BUILD_ID, id && *id ? "+" : "", id && *id ? id : "");
	for (char *c = g_k15_cd_id; *c; c++)
		if (*c == ' ' || *c == '\r' || *c == '\n' || *c == '\t')
			*c = '_';
	snprintf (g_k15_cd_bake_path, sizeof (g_k15_cd_bake_path), "%s/shepjit-card-bake.sjb", logs_dir ());
	int cfg [4] = { g_k15_cd_load, g_k15_cd_verify, g_k15_cd_bake, g_k15_cd_negctl };
	static char boot [160];
	snprintf (boot, sizeof (boot), "%s/_boot.sjc", g_k15_cd_dir);   /* (the tier opens it at its init: before the first method is transformed) */
	mono_shepjit_card_config (cfg, 4, g_k15_cd_bake ? g_k15_cd_bake_path : NULL, g_k15_cd_id, g_k15_cd_load ? boot : NULL);
	if (!g_k15_cd_load && !g_k15_cd_bake) {
		LOG ("J1 card off (kit 15: the card code store's Mac proof only -- SHEPHERD_JIT_CARD=1 attaches pre-baked traces from %s, SHEPHERD_JIT_CARD_BAKE=1 writes a bake file)",
		     g_k15_cd_dir);
		return;
	}
	LOG ("J1 card %s%s%s%s (kit 15 cardstore; identity '%s'): %s%s%s", g_k15_cd_load ? "ON" : "load off", g_k15_cd_verify ? " + VERIFY (TEST: each attach compared with the JIT's own compile)" : "",
	     g_k15_cd_bake ? " + BAKE" : "", g_k15_cd_negctl ? " + NEGATIVE CONTROL (the IR hash is not compared: this run must be caught)" : "", g_k15_cd_id,
	     g_k15_cd_load ? "an entry point that turns hot is looked up in the open area's blob (method key + IR offset + IR hash) and, when found, its pre-baked code is relocated "
	     "and published by the compiler thread like a compile's output -- no recorded runs, no compile; blobs in " : "",
	     g_k15_cd_load ? g_k15_cd_dir : "", g_k15_cd_bake ? " | every compile is written to the bake file shepjit-card-bake.sjb in this app's logs folder" : "");
}

/* an area's blob opened (name NULL: the boot blob, which the tier opened itself at its init -- taken over here, with its line). TWO stay
 * open: this area's and the one before it -- an entry point compiled late in the last area, or dropped by eviction's handoff pass and hot
 * again here, is still found (a record fits any area: the IR hash decides, the areas only keep each index small). The one before that
 * is closed -- after the new one is open, so an entry point that turns hot in between finds one of them. */
static void k15_card_open (int frame, const char *name, const char *why)
{
	char path [224];
	int o [4] = { 0, 0, 0, 0 }, c [1] = { 0 };
	snprintf (path, sizeof (path), "%s/%s.sjc", g_k15_cd_dir, name ? name : "_boot");
	int slot = name ? mono_shepjit_card_open (path, o) : mono_shepjit_card_boot (o);
	if (!name)
		name = "_boot";
	int gone = g_k15_cd_prev;
	char gonename [48];
	snprintf (gonename, sizeof (gonename), "%s", g_k15_cd_prev_name);
	if (gone)
		mono_shepjit_card_close (gone, c);
	g_k15_cd_prev = g_k15_cd_slot;
	snprintf (g_k15_cd_prev_name, sizeof (g_k15_cd_prev_name), "%s", g_k15_cd_cur);
	g_k15_cd_slot = slot;
	snprintf (g_k15_cd_cur, sizeof (g_k15_cd_cur), "%s", slot ? name : "");
	static const char *const whyn [] = { "", "no such file", "not a blob", "made by another build or tier", "no memory for its index", "no free slot", "the store is off in the runtime" };
	if (slot)
		LOG ("J3 card f=%d wall=%.1fs (%s): blob %s.sjc OPEN -- %d entry points, index %d B in memory, opened in %.1f ms%s%s%s", frame, wall_s (), why, name, o [0], o [1],
		     o [2] / 1000.0, g_k15_cd_prev ? "; still open: " : "", g_k15_cd_prev ? g_k15_cd_prev_name : "", g_k15_cd_prev ? ".sjc" : "");
	else
		LOG ("J3 card f=%d wall=%.1fs (%s): no blob for this area (%s.sjc: %s) -- the JIT's own path%s%s%s", frame, wall_s (), why, name,
		     o [3] >= 0 && o [3] <= 6 ? whyn [o [3]] : "?", g_k15_cd_prev ? "; still open: " : "", g_k15_cd_prev ? g_k15_cd_prev_name : "", g_k15_cd_prev ? ".sjc" : "");
	if (gone)
		LOG ("J3 card f=%d: %s.sjc closed after %d attaches (the traces attached from it stay until eviction drops them)", frame, gonename, c [0]);
}

/* every heartbeat (k15_evict_beat calls in first): the boot area's blob -- open since the tier's init -- gets its line, once */
static void k15_card_beat (int frame)
{
	if (!g_k15_cd_load || g_k15_cd_boot_done)
		return;
	g_k15_cd_boot_done = 1;
	k15_card_open (frame, NULL, "opened at the JIT's start");
}

/* checkpoint kind 15 (k15_evict_scene calls in first): a scene load starts -- the area's blob; the game's own unload note is no area */
static void k15_card_scene (int frame, const char *note)
{
	if ((!g_k15_cd_load && !g_k15_cd_bake) || !note || !strcmp (note, "UnloadUnusedAssets"))
		return;
	g_k15_cd_scenes++;
	if (g_k15_cd_bake)
		mono_shepjit_card_area (frame, note);
	if (!g_k15_cd_load)
		return;
	char name [48];
	k15_card_file (note, name, sizeof (name));
	if (!g_k15_cd_boot_done) {   /* (a scene load before the first heartbeat: the boot blob is taken over first, so it is closed below) */
		g_k15_cd_boot_done = 1;
		k15_card_open (frame, NULL, "opened at the JIT's start");
	}
	if (g_k15_cd_slot && !strcmp (name, g_k15_cd_cur))
		return;
	k15_card_open (frame, name, note);
}

/* the store's report line (k8_jit_report_lines: the END, every checkpoint, a FAIL END) -- only when the store or the bake is on */
static void k15_card_line (const char *head)
{
	if (!g_k15_cd_have || (!g_k15_cd_load && !g_k15_cd_bake))
		return;
	static char b [1536];   /* (the Mono main thread or the host's end: one at a time; the runtime's report takes no lock and allocates nothing) */
	mono_shepjit_card_report (b, sizeof b);
	char *t = strstr (b, "; opens ");   /* (LOG's buffer is 1024 bytes: the times and the bake on a line of their own) */
	if (t)
		*t = 0;
	LOG ("%s %s", head, b);
	if (t)
		LOG ("%s kit 15 card times: %s", head, t + 2);
}

/* the END (k8_jit_end): the bake file closed */
static void k15_card_end (void)
{
	if (g_k15_cd_have && g_k15_cd_bake)
		mono_shepjit_card_end ();
}
#endif /* SHP_K15_CARD */
