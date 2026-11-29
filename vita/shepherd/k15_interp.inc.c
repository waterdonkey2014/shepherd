/* SHEPHERD-VITA kit 15, track interp (vita/notes/kit15-interp.md): the host side of vita/patches/k15-interp.patch. Included by host.c after
 * k144_runonce.inc.c; configured in main before the IL bundle's reader and the Mono thread (the runtime reads the rows' word from its first
 * transition on, and it never changes afterwards).
 *
 * Every row is exact (the same values reach the same readers) and has an env-file line back to kit 14.4:
 *   SHEPHERD_K15_INTERP=0      every row of this track off = kit 14.4's runtime paths
 *   SHEPHERD_K15_INTERP_OFF=<hex>   these rows off, the others as their defaults:
 *     0x1  row X  "no stack snapshot on a hop into the interpreter": a thread that is plainly RUNNING enters GC-unsafe code (every call from
 *          compiled code into an interpreted method does: interp_entry_from_trampoline's MONO_ENTER_GC_UNSAFE; so do the embedding calls)
 *          without first copying a stack region into its gc_stackdata buffer. The stock transition makes that copy, then reads the state,
 *          finds RUNNING and returns: the copy is never used for the transition. Default ON.
 *     0x2  row Z1 "small zero fills in line": inside the interpreter's loop a zero fill of 8..64 bytes of whole slots (a method's IL locals
 *          at entry: MINT_INITLOCAL(S)) is word stores in line instead of a memset call (the same bytes). Default ON.
 *     0x4  row Z2 "a two-word exit record": a call from interpreted code into compiled code (do_jit_call) marks its exit on the runtime's
 *          frame chain with two words instead of a 424-byte record wiped and then given the same two facts; the stack walkers read the
 *          same frame from it. Default ON.
 *   SHEPHERD_K15_INTERP_ON=<hex>    rows to switch on over an _OFF list (tests).
 *   SHEPHERD_K15_INTERP=count  the rows as configured + the runtime's counters: " | k15 ..." on every heartbeat, and at the END the
 *          counters and the GC-safe enters by caller (statistics only; plain increments on hot paths: not for a timing run).
 * A runtime without the patch (weak symbols, NULL): no row; the line says so.
 * Lines: "K15 INTERP rows 0x<on> ..." at the start; "K15 interp (<tag>): ..." at each END in count mode. */

extern unsigned mono_shepherd_k15_rows __attribute__ ((weak));
extern unsigned mono_shepherd_k15_n [10] __attribute__ ((weak));
int mono_shepherd_k15_safe_slot (int i, size_t *key, const char **name, unsigned *n) __attribute__ ((weak));

#define K15_ROW_X 0x1u
#define K15_ROW_Z1 0x2u
#define K15_ROW_Z2 0x4u
#define K15_COUNT 0x100u
#define K15_ROWS_DEFAULT (K15_ROW_X | K15_ROW_Z1 | K15_ROW_Z2)
#define K15_ROWS_BUILT (K15_ROW_X | K15_ROW_Z1 | K15_ROW_Z2)

static int g_k15i_done, g_k15i_have, g_k15i_count;
static unsigned g_k15i_rows;

static unsigned k15i_hex (const char *name)
{
	const char *v = getenv (name);
	return v && *v ? (unsigned) strtoul (v, NULL, 16) : 0u;
}

static void k15_interp_config (void)
{
	if (g_k15i_done)
		return;
	g_k15i_done = 1;
	const char *v = getenv ("SHEPHERD_K15_INTERP");
	g_k15i_have = &mono_shepherd_k15_rows && &mono_shepherd_k15_n [0];
	if (!g_k15i_have) {
		LOG ("K15 INTERP rows 0x0: no k15-interp.patch in this runtime (SHEPHERD_K15_INTERP=%s ignored): kit 14.4's runtime paths", v ? v : "unset");
		return;
	}
	unsigned rows = K15_ROWS_DEFAULT;
	if (v && !strcmp (v, "0"))
		rows = 0;
	else {
		rows &= ~k15i_hex ("SHEPHERD_K15_INTERP_OFF");
		rows |= k15i_hex ("SHEPHERD_K15_INTERP_ON") & K15_ROWS_BUILT;
		g_k15i_count = v && !strcmp (v, "count");
		if (v && *v && strcmp (v, "1") && strcmp (v, "count"))
			LOG ("WARN K15 INTERP: SHEPHERD_K15_INTERP=%s is not a known value (unset / 1 = the defaults, 0 = kit 14.4, count = the defaults + counters): the defaults", v);
	}
	g_k15i_rows = rows;
	mono_shepherd_k15_rows = rows | (g_k15i_count ? K15_COUNT : 0u);
	LOG ("K15 INTERP rows 0x%x%s: hop into the interpreter without the stack snapshot %s, small zero fills in line %s, the two-word exit record %s "
	     "(SHEPHERD_K15_INTERP=%s; 0 = kit 14.4; _OFF=<hex> / _ON=<hex> per row: 0x1 / 0x2 / 0x4)",
	     rows, g_k15i_count ? " + counters" : "", rows & K15_ROW_X ? "ON" : "off", rows & K15_ROW_Z1 ? "ON" : "off", rows & K15_ROW_Z2 ? "ON" : "off", v ? v : "unset");
}

/* count mode: the counters on every heartbeat (the P line's tail; deltas between P lines = per 50 frames) */
static void k15_interp_note (char *buf, size_t n)
{
	buf [0] = 0;
	if (!g_k15i_have || !g_k15i_count)
		return;
	const unsigned *c = mono_shepherd_k15_n;
	snprintf (buf, n, " | k15 ue %u fast %u copied %u B, se %u, il %u inline %u memset %u B, lmf %u, walk %u small %u full",
		  c [0], c [1], c [6], c [2], c [3], c [4], c [7], c [5], c [8], c [9]);   /* (lmf = do_jit_call's exit records; walk = the stack walkers' steps over exit records) */
}

static void k15_interp_end (const char *tag)
{
	if (!g_k15i_have || !g_k15i_count)
		return;
	const unsigned *c = mono_shepherd_k15_n;
	LOG ("K15 interp (%s): rows 0x%x; GC-unsafe enters %u (%u returned by the RUNNING test, %u B copied by the others); GC-safe enters %u; "
	     "the interpreter loop's zero fills %u in line + %u through memset (%u B in all); calls into compiled code (exit records) %u; "
	     "stack-walk steps over a two-word exit record %u, over a full interpreter exit record %u",
	     tag, g_k15i_rows, c [0], c [1], c [6], c [2], c [3], c [4], c [7], c [5], c [8], c [9]);
	if (!mono_shepherd_k15_safe_slot)
		return;
	/* the transitions by caller, the busiest 24 (an address: nm on the eboot's ELF names the compiled wrapper; a name = a runtime C function) */
	enum { TOP = 24 };
	static unsigned char taken [64];
	int slots = 0, top = 0;
	size_t k; const char *nm; unsigned nn;
	memset (taken, 0, sizeof (taken));
	for (int i = 0; i < 64 && mono_shepherd_k15_safe_slot (i, &k, &nm, &nn); i++)
		slots += k != 0;
	for (; top < TOP; top++) {
		int best = -1; unsigned bn = 0;
		for (int i = 0; i < 64 && mono_shepherd_k15_safe_slot (i, &k, &nm, &nn); i++)
			if (k && !taken [i] && nn > bn) { best = i; bn = nn; }
		if (best < 0)
			break;
		taken [best] = 1;
		mono_shepherd_k15_safe_slot (best, &k, &nm, &nn);
		if (nm)
			LOG ("K15 interp (%s): GC-%s enters in %s: %u", tag, (k & 1) ? "unsafe" : "safe", nm, nn);
		else
			LOG ("K15 interp (%s): GC-safe enters from the wrapper at 0x%08x: %u", tag, (unsigned) k, nn);
	}
	LOG ("K15 interp (%s): %d caller(s) in the census, the busiest %d above", tag, slots, top);
}
