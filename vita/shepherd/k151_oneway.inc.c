/* k151_oneway.inc.c: SHEPHERD-VITA kit 15.1, track oneway (vita/notes/kit15-1-oneway.md) -- JIT eviction at the exits the player cannot
 * walk back through, inside one scene. Included by host.c only in a JIT app (-DSHEPHERD_JIT), right before k15_evict.inc.c, which calls
 * k151_oneway_config at the end of its own configuration (the JIT and its eviction are on; before the runtime starts) and
 * k151_oneway_grace at every area note.
 *
 * Kit 15's eviction has two area rules: an AREA HANDOFF (the engine's note at a scene load / the game's own unload call; the left area's
 * code dropped a grace later) and IDLE (anything not run for a long while). A game that builds its next area inside the scene already
 * loaded leaves the old one without a scene load, so only the slow idle rule sees it. This row:
 *   1. THE PORT'S DATA -- K151_EXITS below: this game's own one-way exits, each a label and the start of the line the game itself logs
 *      when the player goes through. The host passes it to the engine as SHEPHERD_K151_EXITS (setenv without overwrite: an env file's
 *      line wins); the engine (Runtime/AreaExits.cs) names no game's events -- it matches the game's log lines against the table and
 *      sends the SAME kind 15 note a scene load sends, its text "exit: <label>". The runtime is told nothing new: "handoff here".
 *   2. THE GRACE AT A ONE-WAY EXIT -- SHEPHERD_JIT_EVICT_GRACE_EXIT (frames; default K151_GRACE_EXIT, measured on the shipped table:
 *      the note's section on the grace): a note whose text starts "exit: " is handed to the runtime with this grace instead of the scene
 *      load's (SHEPHERD_JIT_EVICT_GRACE). The runtime's own handoff code is unchanged: the host sets the grace it already takes as
 *      configuration around that one call (the same thread; nothing else reads it). The runtime keeps ONE pending handoff and one next:
 *      a third handoff before the pending pass overwrites next, so an exit's handoff can cost a game handoff its own pass when two more
 *      come inside the exit's grace (the note's section on the two slots; k151_onewaygate.py names it). A shorter exit grace makes that
 *      window shorter.
 *   3. OPT-IN, default off: SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0 -- the game's own unload of unused assets is not an area handoff (kit 15
 *      takes it as one; a game that calls it at every room change makes every room change a handoff). A measurement arm for the owner's
 *      question; its state (gates run, what it changes) is in the note -- not a default.
 * Rooms the player can walk back into are NOT in the table.
 * Switch back: SHEPHERD_K151_ONEWAY=0 in the env file = kit 15's two rules exactly (no table is passed, the engine makes no row, no
 * exit note is ever sent). The OFF arm of eviction itself stays SHEPHERD_JIT_EVICT=0 (then this row is off with it).
 * Lines: "J1 one-way exits ..." at the start; each exit's "J3 evict f=<frame> ...: an area handoff (exit: <label>) ..." line; the END's
 * "J2 kit 15.1 one-way exits: ..." (k151_oneway_end, beside the eviction report). */

/* THE PORT'S TABLE (this game; label=the start of the game's own log line; ';' between entries):
 *   node  a map node was entered: its floor (or event room) is built inside the scene already loaded; the room the player left through
 *         a door to the Adventure Map -- the first fight room's east door, a dungeon floor's end door -- is released a few frames later
 *         and cannot be entered again. Every door to the map ends in a node (or in a scene load), so this one entry is each of them.
 * NOT in the table, each for a measured or stated reason (the note, sections 3 and 4):
 *   - the Adventure Map opening ("map=AutomationClient recived:Adventure Map Overlay(Clone)_SHOWN"): measured and left out -- while the map
 *     is open the play code does not run, so a handoff there drops it and it is all compiled again when play resumes (an env file's
 *     SHEPHERD_K151_EXITS can still name it: the measurement arm);
 *   - the dungeon -> the base and every other change of scene: a scene load is already an area handoff (kit 15's rule);
 *   - a room change inside one floor: a cleared room can be walked back into. (The game calls its own unload of unused assets at every
 *     room change, and kit 15 takes that call as an area handoff: SHEPHERD_JIT_EVICT_UNLOAD_NOTE below.) */
#define K151_EXITS "node=EnterNode "
#define K151_GRACE_EXIT 100   /* frames; SHEPHERD_JIT_EVICT_GRACE_EXIT. MEASURED (VLX, the table above: node only): 100 against 300 costs +8 / +13 and
                               * +3 recompiles after the exit (the walk whose dungeon builds, two runs; the one whose dungeon fails) -- at the edge
                               * of the runs' own spread, at most ~1 % -- and frees the room's code 200-250 frames sooner, with a third of the window
                               * in which the runtime's second slot can be overwritten; with the map's opening in the table 100 cost +158 (the play
                               * code does not run under the map) -- one reason the map is not in it. Not below 100: not measured (the heartbeat is
                               * every 50 frames). 300 = the first round's value. */

static int g_k151_on, g_k151_grace = K151_GRACE_EXIT, g_k151_unload = 1;
static unsigned g_k151_notes, g_k151_unload_skipped;
static int g_k151_last_frame = -1;

static int k15_env_i (const char *name, int lo, int hi, int def);   /* (k15_evict.inc.c) */

/* k15_evict_config's last step. evict_on: eviction is on with its area policy (SHEPHERD_JIT_EVICT_HANDOFF=1) */
static void k151_oneway_config (int evict_on, int scene_grace)
{
	const char *sw = getenv ("SHEPHERD_K151_ONEWAY");
	int off = sw && (!strcmp (sw, "0") || !strcmp (sw, "off") || !strcmp (sw, "false") || !strcmp (sw, "no"));
	/* OPT-IN (default 1 = kit 15): 0 = the game's own unload of unused assets is NOT an area handoff -- with it, a room change inside one
	 * floor is left to the idle rule (scene loads and the table's exits stay handoffs). Its own switch: SHEPHERD_K151_ONEWAY=0 does not touch it. */
	g_k151_unload = evict_on ? k15_env_i ("SHEPHERD_JIT_EVICT_UNLOAD_NOTE", 0, 1, 1) : 1;
	if (!g_k151_unload)
		LOG ("J1 evict: the game's own unload of unused assets is NOT an area handoff in this run (SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0; the default 1 = kit 15): "
		     "a room change that is no scene load and no table exit is left to the idle rule");
	if (!evict_on || off) {
		unsetenv ("SHEPHERD_K151_EXITS");   /* (an env file's table too: the switch back is the whole row) */
		if (evict_on)
			LOG ("J1 one-way exits off (SHEPHERD_K151_ONEWAY=0): kit 15's two area rules -- a scene load (grace %d frames) and idle; an area left "
			     "without a scene load is seen by the idle rule only", scene_grace);
		else
			LOG ("J1 one-way exits off (no JIT eviction with an area policy in this run): no exit note is sent");
		return;
	}
	const char *t = getenv ("SHEPHERD_K151_EXITS");
	if (!t || !*t)
		setenv ("SHEPHERD_K151_EXITS", K151_EXITS, 1);
	g_k151_grace = k15_env_i ("SHEPHERD_JIT_EVICT_GRACE_EXIT", 0, 1000000, K151_GRACE_EXIT);
	g_k151_on = 1;
	LOG ("J1 one-way exits ON (kit 15.1; SHEPHERD_K151_ONEWAY=0 = kit 15's two rules): the game's own one-way exits are area handoffs too -- "
	     "SHEPHERD_K151_EXITS=%s (%s); at one, every running trace is marked and what has not run %d frames later is dropped "
	     "(SHEPHERD_JIT_EVICT_GRACE_EXIT; a scene load's grace stays %d); rooms the player can walk back into keep the idle rule",
	     getenv ("SHEPHERD_K151_EXITS"), t && *t ? "set by the env file" : "the port's data", g_k151_grace, scene_grace);
}

/* k15_evict_scene, first: 1 = this note is not taken as a handoff (the game's unload call with SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0) */
static int k151_oneway_skip (const char *note)
{
	if (g_k151_unload || !note || strcmp (note, "UnloadUnusedAssets"))
		return 0;
	g_k151_unload_skipped++;
	return 1;
}

/* k15_evict_scene: the grace this note's handoff gets (-1 = the configured scene grace: not an exit note, or the row is off) */
static int k151_oneway_grace (int frame, const char *note)
{
	if (!g_k151_on || !note || strncmp (note, "exit: ", 6))
		return -1;
	g_k151_notes++;
	g_k151_last_frame = frame;
	return g_k151_grace;
}

static void k151_oneway_end (const char *head)
{
	if (g_k151_on)
		LOG ("%s kit 15.1 one-way exits ON: %u exit note(s) taken as area handoffs (grace %d frames), the last at f%d", head, g_k151_notes, g_k151_grace,
		     g_k151_last_frame);
	else
		LOG ("%s kit 15.1 one-way exits off", head);
	if (!g_k151_unload)
		LOG ("%s kit 15.1: %u unload call(s) of the game not taken as area handoffs (SHEPHERD_JIT_EVICT_UNLOAD_NOTE=0)", head, g_k151_unload_skipped);
}
