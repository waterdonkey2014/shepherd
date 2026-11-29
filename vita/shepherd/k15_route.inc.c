/* SHEPHERD kit 15 route (vita/notes/kit15-route.md): a start without an env file plays on.
 *
 * The engine's scene stop (engine Runtime/SceneStop.cs) ends a Vita session cleanly at its default scene unless the env file names
 * SHEPHERD_STOP_SCENE -- from when the game did not fit in memory past that point. The apps that have been played through on the
 * device (APPS_PASSED below) tell the engine so (SHEPHERD_K15_WALK_PASSED=1) and its default for them is "no stop"; every other app
 * keeps the default stop until it has been. Switch back, per run: SHEPHERD_K15_PLAINSTART=0 in the env file (the engine is then told
 * "0": the default stop, and its END line says why); SHEPHERD_STOP_SCENE=<scene> in the env file stops any app there, as before. The
 * memory guard still ends a run cleanly when memory runs out. */
static void k15_route_config (void)
{
#ifdef SHP_APP_ID
	const char *app = SHP_APP_ID;
#else
	const char *app = "";
#endif
	int passed = !strcmp (app, "SHPD00098") || !strcmp (app, "SHPD00193");   /* APPS_PASSED: Play MT, the MT launcher */
	const char *sw = getenv ("SHEPHERD_K15_PLAINSTART"), *st = getenv ("SHEPHERD_STOP_SCENE");
	int off = sw && !strcmp (sw, "0");
	int on = passed && !off;
	if (on)
		setenv ("SHEPHERD_K15_WALK_PASSED", "1", 1);
	else if (passed)
		setenv ("SHEPHERD_K15_WALK_PASSED", "0", 1);
	else
		unsetenv ("SHEPHERD_K15_WALK_PASSED");
	LOG ("K15 plain start: %s -- SHEPHERD_STOP_SCENE %s%s%s", on ? "ON (this app has been played through on the device: no scene stop unless the env file names one)"
	     : passed ? "off (SHEPHERD_K15_PLAINSTART=0: the engine's default stop)"
	     : "not for this app (not played through on the device yet: the engine's default stop stays)",
	     st ? "= '" : "is not set", st ? st : "", st ? "' (the env file's: it decides)" : "");
}
