/* SHEPHERD-VITA kit 15, track fixes (vita/notes/kit15-fixes.md): the track's host side. Included by host.c right after k13_defaults.inc.c.
 *
 * 1. THE DEFAULTS ROW (k15_fixes_defaults_config, main, right after the kit #13 table):
 *    (a) every app: THE PORT'S DATA for the engine's "Zoom the loading quotes" row -- SHEPHERD_K15_QUOTE_PANEL names this game's loading-quote
 *        panel (its controller type, the field holding the text, the prefix of the images drawn with it). The engine (Runtime/K15Quote.cs)
 *        names no game's screens: without this line it makes no row. setenv without overwrite: an env file's line wins. Not a choice --
 *        SHEPHERD_K15_QUOTE_ZOOM=0 is the row's switch back (kit 14.4).
 *    (b) the GL apps: SHEPHERD_K13_SDF=1 -- TextMeshPro's distance field drawn exactly (kit #13 looks built it; it waited for a device look
 *        that never ran; the owner, 16 Nov: ON with an OFF arm and a LOOK). A DEFAULT only: setenv without overwrite, so the env file's line
 *        wins (SHEPHERD_K13_SDF=0 = kit 14.4's text); off with looks' master (SHEPHERD_K13_LOOKS=0) or SHEPHERD_K15_FIXES_DEFAULTS=0. The
 *        program it uses ('sdf-exact') joins the GL boot set with it (kit #13 integration's rule: one full shader compile on the first start
 *        after the install, from the gxp cache after it). The engine's guard band is ON in its own code (Render/K15Guard.cs).
 *
 * 2. THE DMR GROW (k15_dmr_grow, main, right before the JIT block and the partition; the PLAY apps' eboots only -- not the launchers' engine
 *    module, whose imports are the module-load list's): SHEPHERD_K15_DMR=1 (OFF by default, the owner's 16 Nov decision: the plan never counts
 *    on DMR, and the wiring ships OFF until a device run proves it) -- if the third-party DMR kernel plugin is running (the kernel module search
 *    for SHEPHERD_K15_DMR_MODULE, default "DMR": the DMR probe's RESULT dmr line names the real one) on the real firmware 3.65, the app asks
 *    sceAppMgrGrowMemory for SHEPHERD_K15_DMR_MB (default 16) with killMiniApps 0 ONLY (the Vita's background features kept: the owner allows no
 *    other), its size in SHEPHERD_K15_DMR_UNIT (bytes, the default, or mib: the probe's RESULT unit), before anything is sized from the free
 *    memory -- the partition then gives what came in to the shared pool's arena. Absent / not running / another firmware / refused / nothing
 *    came in = the normal path, one K15 DMR line says which. The plugin is never in the kit.
 *    THE IMPORTS (kit 15 fixes review): sceAppMgrGrowMemory is imported statically, DMR's documented form (the kit 14.2 probe's): it is a system
 *    call of the KERNEL module SceAppMgr (library SceAppMgr 0x8AF17416, NID 0x842FCE8C in vita-headers' 3.60 db; the user-side wrappers,
 *    SceDriverUser's SceAppMgrUser, have no grow), so taiHEN's user-mode taiGetModuleExportFunc -- which searches the CALLING process's own
 *    modules -- can never find it (the first build looked it up that way: NOT_FOUND on every console, with or without DMR). This adds ONE
 *    library to the play eboots' imports (SceAppMgr's system-call library, one function), exported by a kernel module every firmware starts at
 *    boot -- the same module whose SceSharedFb library these eboots import already; and one function from SceVshBridge, already imported
 *    (_vshKernelSearchModuleByName). The call is made only with the switch on AND the module search finding DMR. */

#define K15_QUOTE_PANEL "QuoteScreenController:Text:Divider"   /* this game's loading-quote panel: the controller, its text field, the divider images' prefix */
static void k15_fixes_defaults_config (void)
{
	const char *qp = getenv ("SHEPHERD_K15_QUOTE_PANEL");
	if (!qp) setenv ("SHEPHERD_K15_QUOTE_PANEL", K15_QUOTE_PANEL, 0);
	LOG ("K15 fixes defaults: SHEPHERD_K15_QUOTE_PANEL=%s (%s; the engine's Zoom the loading quotes row zooms this panel -- SHEPHERD_K15_QUOTE_ZOOM=0 = kit 14.4)",
	     qp ? qp : K15_QUOTE_PANEL, qp ? "set by the env file" : "the port's data");
#if defined (SHEPHERD_GL) && !defined (SHP_K15_DEFAULTS_NONE)
	const char *d = getenv ("SHEPHERD_K15_FIXES_DEFAULTS");
	if (d && !strcmp (d, "0")) { LOG ("K15 fixes defaults OFF (SHEPHERD_K15_FIXES_DEFAULTS=0): SHEPHERD_K13_SDF as its own code defaults it (off)"); return; }
	const char *was = getenv ("SHEPHERD_K13_SDF"), *m = getenv ("SHEPHERD_K13_LOOKS");
	if (was)
		LOG ("K15 fixes defaults: SHEPHERD_K13_SDF=%s set by the env file (the default would be 1: TMP's exact distance field)", was);
	else if (m && !strcmp (m, "0"))
		LOG ("K15 fixes defaults: SHEPHERD_K13_SDF off with looks' master (SHEPHERD_K13_LOOKS=0)");
	else {
		setenv ("SHEPHERD_K13_SDF", "1", 0);
		LOG ("K15 fixes defaults: SHEPHERD_K13_SDF=1 (TMP's exact distance field, kit #13 looks; SHEPHERD_K13_SDF=0 = kit 14.4's text) | the engine's own rows: the guard band "
		     "(SHEPHERD_K15_GUARD=0 = kit 14.4), Zoom the loading quotes (SHEPHERD_K15_QUOTE_ZOOM=0 = kit 14.4)");
	}
#endif
}

#if defined (SHP_PLAY_APP) && !defined (SHP_K8_MODULE)
/* sceAppMgrGrowMemory: library SceAppMgr 0x8AF17416 (the kernel module SceAppMgr's system calls), NID 0x842FCE8C (vita-headers db 3.60;
 * libSceAppMgr_stub, linked by build.sh already); not declared in the vitasdk headers. DMR's README documents it as (size, killMiniApps). */
int sceAppMgrGrowMemory (unsigned int size, int killMiniApps);
static unsigned g_k15_dmr_got_kib;       /* what the grow brought (0 = the normal path) */
static void k15_dmr_grow (void)
{
	const char *on = getenv ("SHEPHERD_K15_DMR");
	if (!on || strcmp (on, "1")) {
		LOG ("K15 DMR off (the default: the normal path, no plugin check, no grow call; SHEPHERD_K15_DMR=1 = grow main memory with killMiniApps 0 when DMR runs)");
		return;
	}
	const char *mod = getenv ("SHEPHERD_K15_DMR_MODULE");
	if (!mod || !*mod) mod = "DMR";
	const char *ue = getenv ("SHEPHERD_K15_DMR_UNIT");
	int mib_unit = ue && !strcmp (ue, "mib");
	const char *me = getenv ("SHEPHERD_K15_DMR_MB");
	unsigned mb = me && *me ? (unsigned) strtoul (me, NULL, 10) : 16u;
	if (mb < 1 || mb > 32) mb = 16;
	SceKernelFwInfo real;
	memset (&real, 0, sizeof real);
	real.size = sizeof real;
	int frc = _vshSblGetSystemSwVersion (&real);
	int fw365 = frc >= 0 && (real.version >> 16) == 0x0365;
	int sbuf [2] = { 0, 0 };
	int src = _vshKernelSearchModuleByName (mod, sbuf);
	const char *why = !fw365 ? "the real firmware is not 3.65 (DMR's patch is for 3.65 only)" : src < 0 ? "DMR is not running (the kernel module search found no such module)" : NULL;
	if (why) {
		LOG ("K15 DMR ON (SHEPHERD_K15_DMR=1) but %s -- the normal path, no grow call (firmware 0x%08x rc 0x%08x, module '%s' search 0x%08x)", why, (unsigned) real.version,
		     (unsigned) frc, mod, (unsigned) src);
		return;
	}
	SceKernelFreeMemorySizeInfo fi;
	memset (&fi, 0, sizeof fi); fi.size = sizeof fi; sceKernelGetFreeMemorySize (&fi);
	unsigned before = fi.size_user;
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	int rc = sceAppMgrGrowMemory (mib_unit ? mb : mb * MiB, 0);   /* killMiniApps 0: the shell's background features kept (the owner's rule) */
	unsigned ms = (unsigned) ((sceKernelGetProcessTimeWide () - t0) / 1000u);
	memset (&fi, 0, sizeof fi); fi.size = sizeof fi; sceKernelGetFreeMemorySize (&fi);
	unsigned after = fi.size_user;
	g_k15_dmr_got_kib = after > before ? (after - before) / 1024u : 0u;
	LOG ("K15 DMR ON: DMR runs ('%s') on 3.65; sceAppMgrGrowMemory (%u %s, killMiniApps 0) rc 0x%08x in %u ms: free user memory %u -> %u KiB = %s%u KiB came in -- %s", mod,
	     mib_unit ? mb : mb * MiB, mib_unit ? "MiB units" : "bytes", (unsigned) rc, ms, before / 1024u, after / 1024u, after >= before ? "+" : "-",
	     after >= before ? (after - before) / 1024u : (before - after) / 1024u,
	     g_k15_dmr_got_kib ? "the partition below sizes the shared pool with it (the meter's fixed pool figure does not know it: read MEM / K10 lines)" : "nothing came in: the normal path");
}
#elif defined (SHP_PLAY_APP)
/* the launchers' engine module (SHP_K8_MODULE): its imports must stay on the module-load list (vita/shepherd/module-load-libs.txt), which
 * SceAppMgr's system-call library is not on -- the grow is not built here; the switch says so */
static void k15_dmr_grow (void)
{
	const char *on = getenv ("SHEPHERD_K15_DMR");
	if (on && !strcmp (on, "1")) LOG ("K15 DMR ON (SHEPHERD_K15_DMR=1) but not built into the launcher's engine module (its imports stay on the module-load list) -- the normal path");
}
#else
static void k15_dmr_grow (void) { }
#endif
