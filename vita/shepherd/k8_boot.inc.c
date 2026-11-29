/* ---------------------------------------------------------------- device kit #8, track boot (vita/notes/kit8-boot.md)
 * Included by host.c (right before k7_host.inc.c). The host parts of the kit #8 boot rows, each with an env-file switch back to kit #7:
 *
 *  MODEL + REAL FIRMWARE (the kit #7 follow-up: kit #7's device profile said "PCH-1000 / 3.73" on the owner's PCH-2000 on 3.65 -- a slim
 *   with a memory card inserted does not mount its built-in 1 GB store imc0, which was kit #7's only PCH-2000 sign, and HENkaku's version
 *   spoof makes sceKernelGetSystemSwVersion report 3.73):
 *   - the model from the HARDWARE, not from what is mounted: SceVshBridge's product checks (vshSblAimgrIsDolce / IsVITA: the console's
 *     product type, a PS TV or a handheld) and the syscon's capabilities -- vshSysconIsMCEmuCapable (the built-in flash can stand in for a
 *     memory card: the PCH-2000 and the PS TV have that flash, the PCH-1000 does not) and vshSysconHasWWAN (the 3G radio of the PCH-1100);
 *     the old signals are kept as cross-checks (sceKernelGetModelForCDialog, imc0 mounted) and every raw value is written to the profile
 *     (model.signals), so the owner's run shows whether the rule holds (the decision is an ESTIMATE until a device run confirms it on the
 *     owner's PCH-2000 with its memory card in). Rule: PS TV when the product type or the CDialog model says so; else PCH-2000 when the
 *     syscon reports the memory-card emulation (or imc0 is mounted: only a slim / PS TV has it); else PCH-1100 (3G) with a WWAN radio; else
 *     PCH-1000. A check that does not answer (a negative return) falls back to kit #7's rule for that signal and says so.
 *   - the REAL firmware: _vshSblGetSystemSwVersion ("real system firmware information", vita-headers), next to the reported one
 *     (sceKernelGetSystemSwVersion: what a spoof shows); "firmware=" is the real one, "firmware.reported=" the other, and the line says
 *     "spoofed" when they differ.
 *   - the console ID's product fields only (bytes 4..7 of _vshSblAimgrGetConsoleId: target / product sub code), never the whole ID (it is
 *     unique to the console).
 *   SHEPHERD_K8_MODEL=0 (or SHEPHERD_K8_BOOT=0): kit #7's profile -- the imc0 rule and the reported firmware, no new keys. */

#ifdef SHEPHERD_GL
#include <psp2/vshbridge.h>
#endif

static int k8_off (const char *k)
{
	const char *e = getenv (k);
	if (e && !strcmp (e, "0"))
		return 1;
	const char *all = getenv ("SHEPHERD_K8_BOOT");   /* the whole track (host side) back to kit #7 */
	return all && !strcmp (all, "0");
}

static int g_k8_model = 1;

static void k8_boot_config (void)
{
	g_k8_model = !k8_off ("SHEPHERD_K8_MODEL");
}

#ifdef SHEPHERD_GL   /* (the profile is a GL-app feature: the headless 00011 writes none) */
/* one firmware word (0xMMmmxxxx) as "M.mm" */
static void k8_fw_text (unsigned v, char *out, size_t n) { snprintf (out, n, "%x.%02x", (v >> 24) & 0xff, (v >> 16) & 0xff); }

typedef struct {
	char model [40];
	char signals [256];
	char how [320];
	char fw [16], fw_reported [16];
	unsigned fw_raw, fw_reported_raw;
	int fw_rc, fw_reported_rc, spoofed;
} K8Model;

/* imc_mounted: kit #7's store scan (imc0 answered devctl 0x3001); cdialog: sceKernelGetModelForCDialog () */
static void k8_model_read (K8Model *m, int imc_mounted, int cdialog)
{
	memset (m, 0, sizeof *m);
	int dolce = vshSblAimgrIsDolce (), vita = vshSblAimgrIsVITA ();
	int mcemu = vshSysconIsMCEmuCapable (), wwan = vshSysconHasWWAN ();
	int card = vshMemoryCardGetCardInsertState ();
	char cid [32];
	memset (cid, 0, sizeof cid);
	int cidr = _vshSblAimgrGetConsoleId (cid);
	snprintf (m->signals, sizeof m->signals,
		  "product dolce %d vita %d; syscon mcemu %d wwan %d; memory card inserted %d; cdialog 0x%x; imc0 %s; console id product fields %s%02x %02x %02x %02x",
		  dolce, vita, mcemu, wwan, card, (unsigned) cdialog, imc_mounted ? "mounted" : "not mounted", cidr < 0 ? "(not read) " : "",
		  (unsigned char) cid [4], (unsigned char) cid [5], (unsigned char) cid [6], (unsigned char) cid [7]);
	const char *why;
	if (dolce == 1 || cdialog == 0x20000) {
		snprintf (m->model, sizeof m->model, "PS TV (VTE-1000)");
		why = dolce == 1 ? "the product type is a PS TV (vshSblAimgrIsDolce)" : "sceKernelGetModelForCDialog says PS TV (the product check did not answer 1)";
	} else if (mcemu == 1 || imc_mounted) {
		snprintf (m->model, sizeof m->model, "PCH-2000");
		why = mcemu == 1 ? (imc_mounted ? "the syscon reports the built-in memory-card flash (vshSysconIsMCEmuCapable) and imc0 is mounted"
						: "the syscon reports the built-in memory-card flash (vshSysconIsMCEmuCapable); imc0 is not mounted because a memory card is in")
			      : (mcemu < 0 ? "imc0 is mounted (kit #7's rule: the syscon check did not answer)"
					   : "imc0 is mounted, but the syscon did NOT report the memory-card flash: the rule needs a look (only a slim / PS TV has imc0)");
	} else if (wwan == 1) {
		snprintf (m->model, sizeof m->model, "PCH-1100 (3G)");
		why = "no built-in memory-card flash, a 3G radio (vshSysconHasWWAN)";
	} else {
		snprintf (m->model, sizeof m->model, "PCH-1000");
		why = mcemu < 0 ? "the syscon check did not answer and imc0 is not mounted (kit #7's rule)" : "no built-in memory-card flash, no 3G radio";
	}
	snprintf (m->how, sizeof m->how, "%s (kit #8 hardware check; SHEPHERD_K8_MODEL=0 = kit #7's imc0 rule)", why);
	SceKernelSystemSwVersion sw;
	memset (&sw, 0, sizeof sw);
	sw.size = sizeof sw;
	m->fw_reported_rc = sceKernelGetSystemSwVersion (&sw);
	m->fw_reported_raw = sw.version;
	SceKernelFwInfo real;
	memset (&real, 0, sizeof real);
	real.size = sizeof real;
	m->fw_rc = _vshSblGetSystemSwVersion (&real);
	m->fw_raw = real.version;
	snprintf (m->fw_reported, sizeof m->fw_reported, "unknown");
	if (m->fw_reported_rc >= 0)
		k8_fw_text (m->fw_reported_raw, m->fw_reported, sizeof m->fw_reported);
	if (m->fw_rc >= 0 && m->fw_raw)
		k8_fw_text (m->fw_raw, m->fw, sizeof m->fw);
	else
		snprintf (m->fw, sizeof m->fw, "%s", m->fw_reported);   /* the real one did not answer: the reported one (the line says so) */
	m->spoofed = m->fw_rc >= 0 && m->fw_raw && m->fw_reported_rc >= 0 && ((m->fw_raw ^ m->fw_reported_raw) & 0xffff0000u) != 0;
}
#endif   /* SHEPHERD_GL */

/* ---------------------------------------------------------------- the clean boot screen + the launcher handshake
 *
 *  CLEAN BOOT SCREEN (roadmap "Splash as soon as possible + a clean boot screen", owner 2026-10-19: "release builds never show the debug
 *   text screen or vitaGL's splash -- the debug screen stays in diagnostic builds only, and a failed start shows a short plain message with
 *   where the log is instead of a black screen"). In the release apps -- the play apps 00097 / 00098 / 00095 (SHP_PLAY_APP) -- by default:
 *   - no debug text screen at start (kit #7: the host's log lines on the screen until vitaGL took over, ~1-2 s);
 *   - no vitaGL splash (kit #7: vitaGL's animated logo from its init until the engine's first frame, ~60 s on the device): vitaGL's
 *     invoke_splashscreen is wrapped at link time (-Wl,--wrap=invoke_splashscreen, vita/gltest/shepgl/shepgl_vita.c) and left out when the
 *     host asks (shepgl_config.no_vgl_splash); right after the init the host presents one black frame (shepgl_boot_frame: a clear of the
 *     display to vitaGL's default clear colour + one vglSwapBuffers, outside shepgl_swap's count -- so the END line's "frames shown", the GL
 *     state the engine starts from and vlx's GL record are kit #7's) and the screen stays black until the engine's first frame;
 *   - a start that FAILS before vitaGL has the display (a missing file, no memory for the arena / audio pool, no shader compiler, no Mono
 *     thread) shows a short plain message -- the app's title, "could not start", the FAIL line, where the log is, "press START" -- on the
 *     debug screen's frame buffer (2x font) instead of 15 s of black; a failure after vitaGL has the display keeps kit #7's red screen.
 *   The measurement app 00099 and the headless 00011 are diagnostic builds: their debug text stays (00011 has no other picture).
 *   SHEPHERD_K8_BOOTSCREEN=0 (or SHEPHERD_K8_BOOT=0): kit #7 -- the debug text, vitaGL's splash, no message screen; =1 turns it on in a
 *   diagnostic GL app too (tests). Read from the env file before the screen would start (k8_env_peek: the switch must be known before the
 *   first log line; apply_env_file runs later and logs the env as before).
 *
 *  LAUNCHER HANDSHAKE (a launcher build: this host runs inside app0:module/shepherd.suprx; k8_launch.h, launcher.c, k8_module.c):
 *   g_k8_launch is the launcher's block (NULL in a kit #7-style eboot); the launcher's own lines go into this log as "K8 L ..." lines; the
 *   host calls release () right before its partition (the launcher gives its CDRAM, threads and audio port back once the splash has ended)
 *   and logs one K8 BOOT line: when the launcher started, the splash's first frame (the new TIME TO SPLASH, from the process start), the
 *   module load behind the logo, the splash's end, when host main began and how long it waited for the splash. A failure path releases
 *   the launcher first (the message screen needs its CDRAM). */
#include "k8_launch.h"
const K8Launch *g_k8_launch __attribute__ ((weak)) = 0;   /* k8_module.c's (strong) in a launcher build */

static int g_k8_bootscreen;     /* the clean boot screen is on */

/* the value of KEY in the app's env file, without applying anything (before apply_env_file); 0 = not there. The last line with the key
 * wins, as apply_env_file's setenv. Review fix: the value goes into the CALLER's buffer (it was one static buffer, so a second call
 * overwrote the first answer: SHEPHERD_K8_BOOTSCREEN=0 next to SHEPHERD_K8_BOOT=1 read as "1" and the switch back to kit #7 did nothing) */
static const char *k8_env_peek (const char *key, char *val, size_t vsize)
{
	void *data;
	unsigned size;
	if (read_file (DIR_ "/" SHP_ENV_NAME, &data, &size) != 0)
		return NULL;
	const char *res = NULL;
	size_t kl = strlen (key);
	for (char *l = (char *) data; l && *l; ) {
		char *nl = strpbrk (l, "\r\n");
		if (nl)
			*nl = 0;
		if (l [0] != '#' && !strncmp (l, key, kl) && l [kl] == '=') {
			snprintf (val, vsize, "%s", l + kl + 1);
			res = val;
		}
		l = nl ? nl + 1 : NULL;
	}
	free (data);
	return res;
}

static void k8_bootscreen_decide (void)
{
	char bsv [64], allv [64];
	const char *bs = k8_env_peek ("SHEPHERD_K8_BOOTSCREEN", bsv, sizeof bsv), *all = k8_env_peek ("SHEPHERD_K8_BOOT", allv, sizeof allv);
#ifdef SHP_PLAY_APP
	g_k8_bootscreen = !(bs && !strcmp (bs, "0")) && !(all && !strcmp (all, "0"));
#elif defined (SHEPHERD_GL)
	g_k8_bootscreen = bs && !strcmp (bs, "1") && !(all && !strcmp (all, "0"));
#else
	(void) bs; (void) all;
	g_k8_bootscreen = 0;   /* the headless app: the debug screen is its only picture */
#endif
}

/* ---------------------------------------------------------------- device kit 14.2, track apps (vita/notes/kit14-2-apps.md): THE SCENE CLIP
 * A game may play one more clip after its logos (a scene clip, data/video/<name>.shv, made at pack time like the logo's by
 * vita/tools/splash_pack.py). Kits #8-14.1 drew it black (kit #7's picture): Runtime/K8Video.cs plays only the clips its list names (the
 * boot logo by default) and the eboot apps had no video code at all. Which clip is the scene clip is the APP's data, not this code's: the
 * build recipe names it (build.sh SHEPHERD_K142_SCENE_CLIP -> -DSHP_K142_SCENE_CLIP); a build that names none has no scene-clip row.
 * SHEPHERD_K142_INTRO (env file; default 1 in every app whose engine has the real-video code, SHP_K8_ENGINE: the launchers, and from kit 14.2
 * the eboot play apps, build.sh SHEPHERD_K142_VIDEO_CODE=1; the row is ON in a start only when the video is on there and the clip list names
 * the scene clip -- an env file's SHEPHERD_K8_VIDEO=0 or a list without it turns it OFF, and the K142 line says so):
 *   1 = SHEPHERD_K8_VIDEO defaults to 1 and SHEPHERD_K8_VIDEO_CLIPS to the clips this app plays -- an eboot app: the scene clip alone (its
 *       Devolver logo stays kit 14.1's black picture); a launcher: the logo (its kit #12 boot sequence skips the logo in the engine) + the
 *       scene clip -- and the decoder library reserved before vitaGL's init (k9_video_reserve: vitaGL takes every free PHYCONT page at its
 *       init, so the library cannot be had at the clip) is taken for the scene clip too and KEPT until the scene clip has played (then ended).
 *       Cost (DEVICE, kit 14.1's launcher log): the library holds 6,144 KiB of PHYCONT from boot to the end of the clip, so vitaGL's PHYCONT
 *       pool is 20,480 KiB instead of 26,624 and one of its two per-frame circular pools (10,923 KiB) lives in VRAM for the whole run while
 *       its PHYCONT pool keeps ~9.3 MiB free (kit 14.1's eboot: ~4.7): vitaGL's memory is 6 MiB smaller in all, VRAM 10.7 MiB smaller. While
 *       the clip plays: its pictures, the decoder's work area and 3 RGBA textures (+ one stash picture at its end) in VRAM; no user memory.
 *       (A launcher has paid the library and the moved pool since kit #12 -- its boot sequence skips the engine's logo, so its reserve was
 *       never given back -- there the scene clip costs only its own VRAM, and the library now ends after it.)
 *   0 = kit 14.1's video path (an eboot app: no real video, no reserve; a launcher: the logo-only list and its reserve as in 14.1). Not
 *       kit 14.1's memory: the eboot app's engine image keeps the video code (build.sh SHEPHERD_K142_VIDEO_CODE=0 = kit 14.1's image).
 * An env file's own SHEPHERD_K8_VIDEO / SHEPHERD_K8_VIDEO_CLIPS wins over these defaults. */
#define K9_CLIP_NAME "Devolver_Animated_Logo_v001_4k_Audio-_HQ_HBR_MP4"   /* kit #9: the boot logo (= K8Video.cs CheckedClips; K9_CLIP_PATH below) */
#ifdef SHP_K142_SCENE_CLIP
#define K142_CLIP_NAME SHP_K142_SCENE_CLIP   /* (the build recipe's scene clip) */
#define K142_HAVE_CLIP 1
#else
#define K142_CLIP_NAME ""                    /* (no scene clip named by this build: the row is off in every start) */
#define K142_HAVE_CLIP 0
#endif
#define K142_CLIP_PATH DIR_ "/data/video/" K142_CLIP_NAME ".shv"
static int g_k142_intro;     /* the row is on in this start (k8_engine_env) */
static int g_k142_pending;   /* the reserved library is kept for the scene clip, which has not opened yet */
#if defined (SHP_K8_ENGINE) && defined (SHEPHERD_GL)
static int k9_names (const char *list, const char *name);   /* (below: a name in a comma list) */
#endif

/* the engine's environment (after engine_env): a launcher build turns the real video on unless the env file decides (K8Video.cs); one K8
 * line names the track's switches in force */
static void k8_engine_env (void)
{
	const char *all = getenv ("SHEPHERD_K8_BOOT");
	int off = all && !strcmp (all, "0");
	int k142_env_vid = getenv ("SHEPHERD_K8_VIDEO") != NULL;   /* kit 14.2 apps: the env file's own value (for the K142 line) */
	(void) k142_env_vid;
#if defined (SHP_K8_MODULE) && defined (SHEPHERD_GL)
	if (!off && !getenv ("SHEPHERD_K8_VIDEO"))
		setenv ("SHEPHERD_K8_VIDEO", "1", 1);   /* the launcher apps: their device run is where the decoder is exercised first */
#endif
#if defined (SHP_K8_ENGINE) && defined (SHEPHERD_GL)
	{   /* kit 14.2 apps: the scene clip (above) -- before the K8 line below and before the engine reads the two variables */
		const char *e = getenv ("SHEPHERD_K142_INTRO");
		g_k142_intro = K142_HAVE_CLIP && !off && !(e && !strcmp (e, "0"));
		if (g_k142_intro) {
			int set_vid = !getenv ("SHEPHERD_K8_VIDEO"), set_clips = !getenv ("SHEPHERD_K8_VIDEO_CLIPS");
			if (set_vid)
				setenv ("SHEPHERD_K8_VIDEO", "1", 1);
#ifdef SHP_K8_MODULE
			if (set_clips)
				setenv ("SHEPHERD_K8_VIDEO_CLIPS", K9_CLIP_NAME "," K142_CLIP_NAME, 1);   /* (a launcher: the logo as kit 14.1 + the scene clip) */
#else
			if (set_clips)
				setenv ("SHEPHERD_K8_VIDEO_CLIPS", K142_CLIP_NAME, 1);   /* (an eboot app: the scene clip only -- its logo stays black, as kit 14.1) */
#endif
			/* review fix: the row is ON only when this start plays the scene clip -- an env file's SHEPHERD_K8_VIDEO other than 1, or a clip list
			 * that does not name it, leaves nothing for the row to do (and k9_video_reserve / k9_reserve_skip then follow kit 14.1's rule) */
			const char *v = getenv ("SHEPHERD_K8_VIDEO"), *cl = getenv ("SHEPHERD_K8_VIDEO_CLIPS");
			const char *v_who = set_vid ? " (the row's default)" : k142_env_vid ? " (the env file's)" : " (the launcher's default)";
			const char *cl_who = set_clips ? " (the row's default)" : " (the env file's)";
			int no_vid = !(v && !strcmp (v, "1")), no_clip = !no_vid && !(cl && *cl && (!strcmp (cl, "all") || k9_names (cl, K142_CLIP_NAME)));
			if (no_vid || no_clip) {   /* (the row's own defaults taken back: the start is then SHEPHERD_K142_INTRO=0's exactly) */
				char was [96];
				snprintf (was, sizeof was, "%s", no_vid ? (v ? v : "unset") : cl);
				g_k142_intro = 0;
				if (set_vid) unsetenv ("SHEPHERD_K8_VIDEO");
				if (set_clips) unsetenv ("SHEPHERD_K8_VIDEO_CLIPS");
				if (no_vid)
					LOG ("K142 scene clip OFF in this start: SHEPHERD_K8_VIDEO=%s%s -- no real video, nothing is reserved for the scene clip '" K142_CLIP_NAME "' "
					     "(= SHEPHERD_K142_INTRO=0: kit 14.1's video path)", was, v_who);
				else
					LOG ("K142 scene clip OFF in this start: SHEPHERD_K8_VIDEO_CLIPS=%s%s does not name the scene clip '" K142_CLIP_NAME "' -- it stays black "
					     "(= SHEPHERD_K142_INTRO=0: kit 14.1's video path and reserve rule)", was, cl_who);
			} else
				LOG ("K142 scene clip ON (SHEPHERD_K142_INTRO=1, this app's default): SHEPHERD_K8_VIDEO=%s%s, SHEPHERD_K8_VIDEO_CLIPS=%s%s; the decoder library "
				     "reserved before vitaGL's init is kept until the scene clip has played (6,144 KiB of PHYCONT from boot: vitaGL's memory 6 MiB smaller, "
				     "one circular pool in VRAM); SHEPHERD_K142_INTRO=0 in " SHP_ENV_NAME " = kit 14.1's video path (the code stays in the image)", v, v_who, cl, cl_who);
		} else
			LOG ("K142 scene clip OFF (%s): kit 14.1's video defaults", !K142_HAVE_CLIP ? "this build names no scene clip: build.sh SHEPHERD_K142_SCENE_CLIP"
			     : off ? "SHEPHERD_K8_BOOT=0" : "SHEPHERD_K142_INTRO=0");
	}
#endif
	const char *vid = getenv ("SHEPHERD_K8_VIDEO");
	LOG ("K8 boot track%s: model check %s, clean boot screen %s, launcher %s, real video %s (SHEPHERD_K8_VIDEO=%s)", off ? " OFF (SHEPHERD_K8_BOOT=0: kit #7)" : "",
	     g_k8_model ? "on" : "off", g_k8_bootscreen ? "on" : "off", g_k8_launch ? "yes (this host runs in app0:module/shepherd.suprx)" : "no (kit #7's eboot)",
	     !off && vid && !strcmp (vid, "1") ? "on" : "off", vid ? vid : "unset");
	/* device kit #9, track device (vita/notes/kit9-device.md): the track's switches in force, one line */
	{
		const char *e;
		int delay = !((e = getenv ("SHEPHERD_K9_AVC_DELAY")) && !strcmp (e, "0")), reserve = !((e = getenv ("SHEPHERD_K9_VIDEO_RESERVE")) && !strcmp (e, "0"));
		int rtc = !((e = getenv ("SHEPHERD_K9_SUSP_RTC")) && !strcmp (e, "0")), title = !((e = getenv ("SHEPHERD_K9_TITLE_PRESS")) && !strcmp (e, "0"));
		int arm500 = !((e = getenv ("SHEPHERD_K9_ARM500_DEFAULT")) && !strcmp (e, "0"));
		int video = !off && vid && !strcmp (vid, "1");
#ifdef SHP_PLAY_APP
		const int play = 1;
#else
		const int play = 0;
#endif
		LOG ("K9 device track: the decoder's output delay %s, its library before vitaGL's init %s, the P3 suspension watch by the RTC %s, the title press "
		     "as a menu response %s, CPU Speed default %s (switches back: SHEPHERD_K9_AVC_DELAY / _VIDEO_RESERVE / _SUSP_RTC / _TITLE_PRESS / _ARM500_DEFAULT=0)",
		     delay ? "tolerated" : "OFF (kit #8)", !video ? "not needed (no real video)" : reserve ? "on" : "OFF (kit #8)", rtc ? "on" : "OFF (kit #8)",
		     title ? "on" : "OFF (kit #8)", !play ? "444 MHz (not a play app)" : arm500 ? "500 MHz" : "444 MHz (kit #8)");
	}
}

/* kit #8.1: the engine module's late libraries (k8_latelibs.c): bound at first use instead of at the module's load */
#ifdef SHP_K8_MODULE
extern unsigned k8_late_bound_shacccg, k8_late_bound_net, k8_late_unresolved;
extern const char *k8_late_first_unresolved;
static void k8_late_end_line (void)
{
	LOG ("END k8 late libraries (bound at first use, not at the module's load): SceShaccCg %u of 11, SceNet %u of 5 (newlib's fd layer: never "
	     "called), %u unresolved%s%s", k8_late_bound_shacccg, k8_late_bound_net, k8_late_unresolved,
	     k8_late_first_unresolved ? ", first " : "", k8_late_first_unresolved ? k8_late_first_unresolved : "");
}
#else
static void k8_late_end_line (void) {}
#endif

/* the launcher's splash still has the display: the debug screen must wait for release () */
static int k8_splash_holds_display (void) { return g_k8_launch && g_k8_launch->splash_state == 1 && !g_k8_launch->t_released; }

/* the launcher's lines not yet in this log (review fix: release () can add one -- "left running" -- after the first copy; it is copied too) */
static size_t g_k8_log_seen;
static void k8_launcher_lines (void)
{
	if (!g_k8_launch)
		return;
	char buf [sizeof g_k8_launch->log];
	const char *z = (const char *) memchr (g_k8_launch->log, 0, sizeof g_k8_launch->log);
	size_t n = z ? (size_t) (z - g_k8_launch->log) : sizeof g_k8_launch->log - 1;
	if (n <= g_k8_log_seen)
		return;
	snprintf (buf, sizeof buf, "%.*s", (int) (n - g_k8_log_seen), g_k8_launch->log + g_k8_log_seen);
	g_k8_log_seen = n;
	for (char *l = buf; l && *l; ) {
		char *nl = strchr (l, '\n');
		if (nl)
			*nl = 0;
		if (*l)
			LOG ("K8 L %s", l);
		l = nl ? nl + 1 : NULL;
	}
}

static int g_k8_released, g_k8_wait_ms;
/* the K10 line's verdict on the second copy (buf: at least 200 B) -- kit #10 integration review: "checked" only when time stamps came back.
 * Here, not in k8_avc.h: the launcher's lines are printed in every build (00011 has no decoder header) */
static void k10avc_verdict (char *buf, unsigned bufn, int tag, unsigned second, unsigned pts_seen, unsigned pts_bad, unsigned flush_ok, unsigned flushed)
{
	if (second)
		snprintf (buf, bufn, "; A PICTURE OF THE SECOND COPY%s came out (the decoder did not hand back its held pictures at the refed IDR): not shown",
				 pts_bad ? " (or one out of order: its time stamp named another picture)" : "");
	else if (!tag)
		snprintf (buf, bufn, "; the second copy NOT checked (SHEPHERD_K10_AVC_TAG=0)");
	else if (!pts_seen)
		snprintf (buf, bufn, "; the second copy NOT checked (the decoder hands back no time stamps: no picture carried one)");
	else if (flush_ok >= flushed)
		snprintf (buf, bufn, "; no picture of the second copy came out (each of the %u held picture(s) carried its own access unit's time stamp, in order; %u picture(s) checked in all%s)",
				 flushed, pts_seen, pts_bad ? ", some out of order while the clip played" : "");
	else
		snprintf (buf, bufn, "; %u of the %u held picture(s) carried their time stamp (the rest came back WITHOUT one: not checked)", flush_ok, flushed);
}
static void k8_release_launcher (const char *why)
{
	if (!g_k8_launch || g_k8_released || !g_k8_launch->release)
		return;
	g_k8_released = 1;
	SceUInt64 t = sceKernelGetProcessTimeWide ();
	g_k8_wait_ms = g_k8_launch->release ();
	const K8Launch *l = g_k8_launch;
	LOG ("K8 launcher released (%s) after %.3f s of waiting for the splash: %s; %u of %u frames shown (%u late), decode max %.1f ms / mean %.1f ms; sound %s%s%s; %u KiB CDRAM given back",
	     why, (double) (sceKernelGetProcessTimeWide () - t) / 1e6,
	     l->splash_state == 2 ? "the splash ended" : l->splash_state == 0 ? "no splash" : l->splash_state == 1 ? "the splash DID NOT END in time (left running)" : "the splash stopped early",
	     l->frames_shown, l->frames_total, l->frames_late, l->decode_us_max / 1000.0, l->frames_shown ? l->decode_us_total / 1000.0 / l->frames_shown : 0.0,
	     l->audio_state > 0 ? "played" : "off", l->audio_why [0] ? ": " : "", l->audio_why, l->cdram_kib);
	if (l->splash_state < 0 && l->splash_why [0])
		LOG ("K8 the splash: %s", l->splash_why);
	if (l->k9_delay && l->fed)   /* kit #9 (device track): what the decoder's output delay was on this console */
		LOG ("K9 the splash's decoder: output delay %u access unit(s) before its first picture; %u access units given, %u picture(s) returned by the end-of-stream call (sceAvcdecDecodeStop) -- SHEPHERD_K9_AVC_DELAY=0 = kit #8's loop",
		     l->out_delay, l->fed, l->drained);
	if (l->k9_delay && l->fed && l->k10_flush != 0) {   /* kit #10 (boot track): the drain -- k8_avc.h "THE DRAIN" (0 = K10_FLUSH_KIT9) */
		char rc [48] = "";
		if (l->flush_rc)
			snprintf (rc, sizeof rc, "; a flush call refused 0x%08x", (unsigned) l->flush_rc);
		char id [260] = "";   /* review fix (finding 5): the second copy's identity; integration review: "checked" only when time stamps came back */
		if (l->k10_flush == 1 && l->refed)
			k10avc_verdict (id, sizeof id, l->k10_tag, l->second, l->pts_seen, l->pts_bad, l->flush_ok, l->flushed);
		LOG ("K10 the splash's drain (%s%s): %u flush access unit(s) fed (the clip's own again, from its IDR), %u held picture(s) brought out%s%s; %u of %u pictures shown -- SHEPHERD_K10_AVC_FLUSH=0 = kit #9's end-of-stream call",
		     l->k10_flush == 2 ? "stop1" : "refeed", l->k10_fallback == 2 ? ", the refeed's guard is set (runtime/k10-avc-refeed.off) -> stop1" : l->k10_fallback ? ", refused -> stop1" : "",
		     l->refed, l->flushed, rc, id, l->frames_shown, l->frames_total);
	}
	k8_launcher_lines ();   /* (review fix: release ()'s own lines) */
	/* review fix: the free memory with only the module + the launcher loaded -- "MEM start" is taken while the splash still holds its
	 * threads, the decoder library and the audio port, so this line (and H2's) is the one that settles the 314 / 315 MiB question */
	log_mem ("k8-released");
}

static void k8_boot_line (void)
{
	if (!g_k8_launch)
		return;
	const K8Launch *l = g_k8_launch;
	char first [40], end [40];
	if (l->t_first_frame)
		snprintf (first, sizeof first, "%.3f s", (double) l->t_first_frame / 1e6);
	else
		snprintf (first, sizeof first, "none (no splash)");
	if (l->t_splash_end)
		snprintf (end, sizeof end, "%.3f s", (double) l->t_splash_end / 1e6);
	else
		snprintf (end, sizeof end, "none");
	LOG ("K8 BOOT (launcher build, process time) launcher main %.3f s | TIME TO SPLASH %s | module load %.3f s, from %.3f to %.3f s (behind the logo) | splash end %s | host main %.3f s | host waited %.3f s for the splash | released at %.3f s | (the kernel's read of the ~0.1 MiB eboot before the launcher's main is not measurable from the app)",
	     (double) l->t_start / 1e6, first, (double) (l->t_load_end - l->t_load_begin) / 1e6, (double) l->t_load_begin / 1e6, (double) l->t_load_end / 1e6, end,
	     (double) g_t0 / 1e6, g_k8_wait_ms / 1000.0, (double) l->t_released / 1e6);
}

/* a start that failed: the plain message (see above), or nothing new when the boot screen is off / vitaGL holds the display.
 * start_closes: the caller polls START (gl_fail_wait); 0 = it closes by itself after 15 s (fail_and_wait).
 * Review fixes: the message shows the FIRST line of the failure (the one that names it: "FAIL G0 libshacccg.suprx is missing: ...", "FAIL H0
 * missing <file>"; logf_ keeps it, g_k8_last_fail, and counts the lines after it with the same tag) word-wrapped over up to 4 lines (it was the
 * LAST line, cut at 104 characters mid-word), and "Press START" only where START is read. Every line of the message is logged as well. */
#define K8_FAIL_COLS 52
static void k8_fail_screen (int start_closes)
{
	k8_release_launcher ("a failed start");
	if (!g_k8_bootscreen || g_screen)
		return;
#ifdef SHEPHERD_GL
	if (g_gl_state != 0)
		return;   /* vitaGL is up and has the display (its CDRAM): kit #7's red screen paths */
#endif
	if (psvDebugScreenInit () < 0)
		return;
	psvDebugScreenSetFont (psvDebugScreenScaleFont2x (psvDebugScreenGetFont ()));
#ifdef SHP_APP_TITLE
	const char *title = SHP_APP_TITLE;
#else
	const char *title = "Shepherd";
#endif
	char lines [8][K8_FAIL_COLS + 8];
	int nl = 0;
	snprintf (lines [nl++], sizeof lines [0], "%.40s could not start.", title);
	const char *s = g_k8_last_fail [0] ? g_k8_last_fail : "(see the log)";
	for (int w = 0; *s && w < 4; w++) {   /* word wrap: break at the last space that fits (a longer word is cut) */
		size_t n = strlen (s);
		if (n > K8_FAIL_COLS) {
			n = K8_FAIL_COLS;
			while (n > K8_FAIL_COLS / 2 && s [n] != ' ')
				n--;
			if (s [n] != ' ')
				n = K8_FAIL_COLS;
		}
		snprintf (lines [nl++], sizeof lines [0], "%.*s%s", (int) n, s, w == 3 && s [n] && s [n + 1] ? " ..." : "");
		s += n;
		while (*s == ' ')
			s++;
	}
	if (g_k8_fail_more)
		snprintf (lines [nl++], sizeof lines [0], "(%u more FAIL line%s in the log)", g_k8_fail_more, g_k8_fail_more == 1 ? "" : "s");
	char b [768];
	int o = snprintf (b, sizeof b, "\e[2J\e[H\n\n  %s\n\n", lines [0]);
	for (int i = 1; i < nl && o > 0 && o < (int) sizeof b; i++)
		o += snprintf (b + o, sizeof b - (size_t) o, "  %s\n", lines [i]);
	if (o > 0 && o < (int) sizeof b)
		snprintf (b + o, sizeof b - (size_t) o, "\n  The log: " DIR_ "/\n           " SHP_LOG_NAME "\n\n  %s\n",
			  start_closes ? "Press START to close (or wait 60 s)." : "It closes by itself in 15 s.");
	psvDebugScreenPuts (b);
	LOG ("K8 boot screen: the start failed -- the plain message is on the screen:");
	for (int i = 0; i < nl; i++)
		LOG ("K8 boot screen: | %s", lines [i]);
	LOG ("K8 boot screen: | The log: " DIR_ "/" SHP_LOG_NAME " | %s", start_closes ? "Press START to close (or wait 60 s)." : "It closes by itself in 15 s.");
}

#ifdef SHEPHERD_GL
/* ---------------------------------------------------------------- the engine's real video (roadmap "Real video playback")
 * The game's VideoPlayer clips through the Vita's hardware H.264 decoder into the VideoPlayer's picture: the engine (Runtime/K8Video.cs) opens
 * the clip's owner-local .shv (data/video/<clip>.shv, vita/tools/splash_pack.py) when a VideoPlayer starts playing, asks for the clip frame
 * of each engine frame (the VideoPlayer's own clock, kit #6's timing), and draws it where Unity draws a CameraNearPlane video (Fit Inside,
 * the camera's alpha). Here: the clip read into vitaGL's VRAM (shepgl_vram_alloc: physically contiguous, as the decoder's access units must
 * be), the decoder's work area there too, and each picture decoded straight into the texture memory the engine hands over (vitaGL's own
 * texture: shepgl_tex_data). Frames are decoded in order (H.264: each picture needs the previous ones): a frame further on decodes the ones
 * between into the same texture (Unity's skipOnDrop: the picture of the current time is shown); an earlier frame (a restart) re-creates the
 * decoder and starts again at frame 0. One clip at a time (the game plays one). The calls come from the engine's main thread.
 * Crash guard: runtime/k8-video.marker is written before the decoder opens and removed after its first good picture; a start that finds it
 * (the previous start stopped inside the decoder) plays no video (one WARN line) and removes it -- so one bad start costs one black clip,
 * never a loop of failed starts. SHEPHERD_K8_VIDEO decides on the engine side (K8Video.cs); with it off nothing here runs. */
#include "k8_shv.h"
#include "k8_avc.h"
#define K8_VIDEO_MARKER DIR_ "/runtime/k8-video.marker"
#include "k144_clip.h"     /* kit 14.4 clip: the pace of the engine's video player after a long frame + the test hitch (pure C; below) */
#include "k143_pieces.h"   /* kit 14.3 vram: the clip's pictures in pieces when the pool has no one block for them (the cut and the lookup; below) */
typedef struct {
	int open, ready;
	K8Avc avc;
	unsigned char *clip;
	unsigned clip_len;
	/* kit 14.3 vram: the clip's pictures in pieces (k143_pieces_read) -- `clip` is then the header + index alone (the file's first es_off
	 * bytes) and access unit i lives whole in the piece whose [lo, hi) range of the pictures holds it */
	K143Piece piece [K143_MAX_PIECES];
	unsigned npieces;
	void *work;
	int last;
	unsigned decodes, errors, us_max;
	unsigned long long us_total;
	char name [72];
	int shared;           /* kit #9: this clip's decoder uses the library reserved before vitaGL's init (k9_video_reserve) */
	unsigned delay;       /* kit #9: access units the decoder took before its first picture (logged once) */
	/* kit #9: the pictures the decoder handed back after the last access unit beyond the one asked for (the end-of-stream call may return
	 * them all at once), kept in VRAM in display order and copied into the frame's texture when the engine asks for them.
	 * Review fix (finding 7): ONE VRAM block for all of them (shepgl_vram_alloc has 8 slots -- the clip, the decoder's work area and the
	 * preload's store already hold up to 3 -- so a block per picture offered the end-of-stream call at most 5-6 buffers) */
	void *stash_blk;
	unsigned stash_cap, stash_r, stash_n, stash_bytes;
	/* kit #9 review, round 2 (finding 1): where the latest picture is (the engine's texture it went to), and the end-of-stream call's state
	 * for this clip -- off (no_drain: k8_avc.h's shared guard, SHEPHERD_K9_AVC_DRAIN=0, or a call that did not return in time): the pictures
	 * after the last one that came out are that picture again (held), counted for the close line */
	void *last_pic;
	int drain_checked, no_drain;
	const char *no_drain_why;
	unsigned held;
	int refeed_off;       /* kit #10: 1 = the decoder refused a flush access unit -> stop1 (k8_avc.h "THE DRAIN"); review fixes: 2 = the refeed's guard
	                         (runtime/k10-avc-refeed.off) -> stop1; 3 = a picture of the second copy came out -> the clip holds its last picture;
	                         integration review: 4 = a flush access unit did not come back in time (the .off written) -> the clip holds its last picture */
	int refeed_checked, refeed_marked;   /* kit #10 review fix (finding 7): the refeed's guard checked for this clip / its marker on the card */
	int refeed_nostash_logged;           /* kit #10 integration review: the bounded refeed's one stash picture could not be had (logged once) */
	int second_at;        /* kit #10 review fix (finding 5): the clip picture at which a second-copy picture came out (-1: none) */
} K8Vid;
static K8Vid g_k8v = { .avc = { .mem = -1 } };
static int g_k8v_guard_checked, g_k8v_blocked;
static void k10_bootscreen_stop (const char *why, int frame);   /* kit #10 (k10_boot.inc.c): the boot screen's decoder and VRAM before a clip opens */

/* ---------------------------------------------------------------- device kit #9, track device (vita/notes/kit9-device.md)
 *  OUTPUT DELAY (k8_avc.h): shepherd_vita_video_decode keeps feeding access units while the decoder holds pictures and asks for the held
 *   ones after the last access unit; the picture written into the engine's texture is the decoder's OUTPUT number `frame` (pictures come
 *   out in display order), so the texture holds exactly the picture kit #8 meant. SHEPHERD_K9_AVC_DELAY=0: kit #8 (no picture = an error).
 *  DECODER MEMORY BEFORE vitaGL: kit #8's device run -- sceVideodecInitLibrary 0x80024302 NO_FREE_PHYSICAL_PAGE: vitaGL's init had taken
 *   every free PHYCONT (and CDRAM) page, and the library needs its own PHYCONT (6,144 KiB for 960 x 544, MEASURED on the owner's PCH-2000 by
 *   the kit #8.1 launcher's MEM lines). When the engine's real video is on (SHEPHERD_K8_VIDEO=1: the launcher apps' default), the host
 *   initialises the decoder library right before vitaGL's init (gl_start: k9_video_reserve), so vitaGL's PHYCONT pool is that much smaller
 *   and the library's memory exists when the clip opens; the clip's decoder uses it (k8avc_prepare_ex shared) and the library is ended
 *   after the clip (shepherd_vita_video_close: the memory back to the system -- vitaGL's pools are sized once, at its init, so it does not
 *   get it back; the K9 lines say how much it lost). A later clip (SHEPHERD_K8_VIDEO_CLIPS=all) initialises the library itself, as kit #8.
 *   SHEPHERD_K9_VIDEO_RESERVE=0: kit #8 (nothing before vitaGL; the device then refuses the library: black clip). */
static int g_k9_delay = 1, g_k9_reserve_on = 1;
static int g_k10_flush = K10_FLUSH_REFEED;   /* device kit #10, track boot: the drain (k8_avc.h "THE DRAIN"; SHEPHERD_K10_AVC_FLUSH=0 = kit #9's call) */
static int g_k10_tag = 1;                    /* kit #10 review fix (finding 5): the flush access units' own time stamp (SHEPHERD_K10_AVC_TAG=0: none) */
static K8AvcLib g_k9_lib;
static int g_k9_reserved;                 /* 1 = g_k9_lib is up and no clip has used and ended it yet */
static unsigned g_k9_lib_phycont_k, g_k9_lib_user_k, g_k9_lib_cdram_k;   /* what the early init took (free memory before - after) */
static SceUID g_k9_pad = -1;              /* review fix (finding 4): PHYCONT held for the clip's sceAvcdecCreateDecoder (k9_video_reserve) */
static unsigned g_k9_pad_k;
static int k9_off (const char *k) { const char *e = getenv (k); return e && !strcmp (e, "0"); }
static void k9_boot_config (void)
{
	g_k9_delay = !k9_off ("SHEPHERD_K9_AVC_DELAY");
	g_k9_reserve_on = !k9_off ("SHEPHERD_K9_VIDEO_RESERVE");
	g_k10_flush = k10avc_flush_mode (getenv ("SHEPHERD_K10_AVC_FLUSH"));
	g_k10_tag = !k9_off ("SHEPHERD_K10_AVC_TAG");
}
static void k9_free_mem (unsigned *user_k, unsigned *cdram_k, unsigned *phycont_k)
{
	SceKernelFreeMemorySizeInfo fi;
	memset (&fi, 0, sizeof fi);
	fi.size = sizeof fi;
	sceKernelGetFreeMemorySize (&fi);
	*user_k = (unsigned) fi.size_user / 1024; *cdram_k = (unsigned) fi.size_cdram / 1024; *phycont_k = (unsigned) fi.size_phycont / 1024;
}
/* kit #9 review fixes (vita/notes/kit9-device.md "Review fixes"):
 *  finding 2 -- the reserve is taken only when a clip will really open on it: the engine has the real-video code (build.sh SHP_K8_ENGINE:
 *   the launcher apps), K8Video.cs would turn it on (SHEPHERD_VITA_HOST=1, SHEPHERD_GL_HOST=shepgl), kit #8's crash-guard marker is NOT
 *   there (after a decoder crash the next start is "kit #7, no decoder" again: nothing of the decoder runs, not even the library), the
 *   clip list plays the Devolver logo (the only clip a kit route reaches: K8Video.cs CheckedClips) and its .shv is on the card. The
 *   reserve's own library init runs inside the crash guard (the marker written before, removed after it returned). A clip that does not
 *   open after all gives the library back (shepherd_vita_video_open's failure paths).
 *  finding 4 -- the 6,144 KiB the device measured (kit #8.1: MEM start vs MEM k8-released) was the decoder stack with a decoder CREATED:
 *   if sceVideodecInitLibrary alone takes less, the rest (rounded up to 1 MiB) is held in a PHYCONT block until right before the clip's
 *   sceAvcdecCreateDecoder, so that call finds what it had on the device. SHEPHERD_K9_RESERVE_KIB=<KiB> (default 6144; 0 = the library only).
 *  finding 1 -- vitaGL's two per-frame circular pools took 21,846 KiB of its PHYCONT pool at frame 0 on every kit #8 device log; a pool
 *   smaller than that puts one of them (10,923 KiB) into VRAM for the whole run. When that happens the preload's VRAM budget
 *   (Runtime/K8Preload.cs, SHEPHERD_K8_PRELOAD_MB, default 16) is cut by the same 11 MiB unless the env file names one -- the spill and the
 *   preload together keep to kit #8's 16 MiB, so the textures keep kit #8's room (the device's VRAM free reading is not usable for that:
 *   from CP500 on every kit #8 app reads "vram 1733632/98304", more than the total). */
/* (K9_CLIP_NAME, the boot logo = K8Video.cs CheckedClips: defined above, beside the kit 14.2 scene clip) */
#define K9_CLIP_PATH DIR_ "/data/video/" K9_CLIP_NAME ".shv"
#define K9_VGL_CIRC_KIB 10923u   /* one vitaGL per-frame circular pool (DEVICE: phycont 21.3 of 26.0 MiB used at frame 0 = two of them) */
static int k9_names (const char *list, const char *name)
{
	size_t nl = strlen (name);
	for (const char *s = list; *s; ) {
		while (*s == ' ' || *s == ',') s++;
		const char *e = s;
		while (*e && *e != ',') e++;
		const char *t = e;
		while (t > s && t [-1] == ' ') t--;
		if ((size_t) (t - s) == nl && !strncmp (s, name, nl)) return 1;
		s = e;
	}
	return 0;
}
static const char *k9_reserve_skip (void)
{
#ifndef SHP_K8_ENGINE
	return "this app's engine has no real-video code (SHEPHERD_NO_K8: kit #7's engine code -- no clip can open)";
#else
	const char *e;
	if (!((e = getenv ("SHEPHERD_VITA_HOST")) && !strcmp (e, "1")) || !((e = getenv ("SHEPHERD_GL_HOST")) && !strcmp (e, "shepgl")))
		return "the engine's real video is off in this start (SHEPHERD_VITA_HOST / SHEPHERD_GL_HOST: Runtime/K8Video.cs turns it off)";
	if (file_size (K8_VIDEO_MARKER, NULL) == 0)
		return "the previous start stopped inside the hardware decoder (" K8_VIDEO_MARKER "): kit #8's crash guard -- this start runs no decoder at all (black clips, kit #7); the next start tries again";
	/* kit 14.2 apps: the reserve serves the logo (kit #9) and, with the scene-clip row on, the scene clip (k8_engine_env); the row off = the logo
	 * alone, kit 14.1's rule and reasons exactly */
	e = getenv ("SHEPHERD_K8_VIDEO_CLIPS");
	int listed_all = e && *e && !strcmp (e, "all");
	int scene = g_k142_intro && e && *e && (listed_all || k9_names (e, K142_CLIP_NAME)) && file_size (K142_CLIP_PATH, NULL) == 0;
	g_k142_pending = 0;
	if (e && *e && !listed_all && !k9_names (e, K9_CLIP_NAME)) {
		if (!scene)
			return g_k142_intro ? "SHEPHERD_K8_VIDEO_CLIPS names neither the Devolver logo nor the scene clip (or the scene clip's " K142_CLIP_PATH " is not on the card): a clip it names initialises its own library at the clip (kit #8's path)"
			                    : "SHEPHERD_K8_VIDEO_CLIPS does not name the Devolver logo (a clip it names initialises its own library at the clip: kit #8's path)";
		g_k142_pending = 1;
		return NULL;
	}
	if (file_size (K9_CLIP_PATH, NULL) != 0) {
		if (!scene)
			return "the Devolver logo's clip is not on the card (" K9_CLIP_PATH ": drawn black, kit #7)";
		g_k142_pending = 1;
		return NULL;
	}
	g_k142_pending = scene;
	return NULL;
#endif
}
/* kit 14.2 apps: a reserved clip that will not use the library after all (missing, refused, no VRAM): the logo's gives the library back only
 * when the scene clip does not still need it; the scene clip's gives it back (row off: the logo's path only = kit 14.1) */
static void k9_video_unreserve (const char *why);
static void k142_reserve_drop (const char *path, const char *why)
{
	if (strstr (path, K9_CLIP_NAME)) {
		if (g_k142_pending) {
			LOG ("K142 scene clip: the decoder library stays reserved for the scene clip (the logo: %s)", why);
			return;
		}
		k9_video_unreserve (why);
	} else if (g_k142_pending && strstr (path, "/" K142_CLIP_NAME ".shv"))
		k9_video_unreserve (why);
}
static void k9_pad_free (const char *why)
{
	if (g_k9_pad < 0)
		return;
	sceKernelFreeMemBlock (g_k9_pad);
	g_k9_pad = -1;
	LOG ("K9 video reserve: the %u KiB PHYCONT block held for the decoder given back (%s)", g_k9_pad_k, why);
	g_k9_pad_k = 0;
}
static void k143_clipmem_phycont (void);   /* kit 14.3 vram (below, beside k9_video_unreserve) */
static SceUID g_k143_work_uid;
/* gl_start, right before vitaGL's init (its MEM before-gl line comes after this one): the decoder library, early */
static void k9_video_reserve (void)
{
	const char *vid = getenv ("SHEPHERD_K8_VIDEO"), *all = getenv ("SHEPHERD_K8_BOOT");
	if (!(vid && !strcmp (vid, "1")) || (all && !strcmp (all, "0")))
		return;   /* no real video in this start: nothing to reserve (kit #8's memory exactly) */
	k9_boot_config ();
	if (!g_k9_reserve_on) {
		LOG ("K9 video reserve OFF (SHEPHERD_K9_VIDEO_RESERVE=0: kit #8 -- vitaGL takes every free PHYCONT page and the clip's decoder library will likely be refused, 0x80024302)");
		return;
	}
	const char *skip = k9_reserve_skip ();   /* review fix (finding 2) */
	if (skip) {
		LOG ("K9 video reserve: not taken -- %s; vitaGL keeps kit #8's PHYCONT pool (no VRAM cost in this start)", skip);
		return;
	}
	unsigned u0, c0, p0, u1, c1, p1;
	k9_free_mem (&u0, &c0, &p0);
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	SceUID mk = sceIoOpen (K8_VIDEO_MARKER, SCE_O_WRONLY | SCE_O_CREAT | SCE_O_TRUNC, 0777);   /* review fix (finding 2): the crash guard */
	if (mk >= 0) { sceIoWrite (mk, "k9-reserve", 10); sceIoClose (mk); }
	int r = k8avc_lib_init (&g_k9_lib, 960, 544, 3);
	sceIoRemove (K8_VIDEO_MARKER);
	k9_free_mem (&u1, &c1, &p1);
	g_k9_lib_user_k = u0 > u1 ? u0 - u1 : 0; g_k9_lib_cdram_k = c0 > c1 ? c0 - c1 : 0; g_k9_lib_phycont_k = p0 > p1 ? p0 - p1 : 0;
	if (r < 0) {
		LOG ("WARN K9 video reserve: %s (0x%08x) before vitaGL's init: the clip's decoder will try again at the clip (kit #8's path)", g_k9_lib.why, (unsigned) r);
		g_k142_pending = 0;   /* kit 14.2 apps: nothing reserved to keep */
		return;
	}
	g_k9_reserved = 1;
	if (g_k142_pending)   /* kit 14.2 apps */
		LOG ("K142 scene clip: the decoder library below is reserved for the scene clip '" K142_CLIP_NAME "' too and kept until it has played (" K142_CLIP_PATH "); a logo before it keeps it");
	LOG ("K9 video reserve: the hardware decoder's library is up BEFORE vitaGL's init (SCE_SYSMODULE_AVCDEC + sceVideodecInitLibrary 960x544, 3 refs, %.1f ms): "
	     "it took %u KiB of PHYCONT, %u KiB of CDRAM, %u KiB of user memory -- vitaGL's PHYCONT pool is %u KiB smaller than kit #8's (free before / after: "
	     "phycont %u -> %u, cdram %u -> %u, user %u -> %u KiB); given back after the clip (SHEPHERD_K9_VIDEO_RESERVE=0: kit #8)",
	     (double) (sceKernelGetProcessTimeWide () - t0) / 1000.0, g_k9_lib_phycont_k, g_k9_lib_cdram_k, g_k9_lib_user_k, g_k9_lib_phycont_k, p0, p1, c0, c1, u0, u1);
	/* review fix (finding 4): the rest of the device's 6,144 KiB, held for the clip's sceAvcdecCreateDecoder */
	const char *e = getenv ("SHEPHERD_K9_RESERVE_KIB");
	unsigned total_k = e && *e ? (unsigned) strtoul (e, NULL, 10) : 6144u;
	if (total_k > g_k9_lib_phycont_k) {
		unsigned pad_k = (total_k - g_k9_lib_phycont_k + 1023u) & ~1023u;
		g_k9_pad = sceKernelAllocMemBlock ("shepherd-k9-decoder-pad", SCE_KERNEL_MEMBLOCK_TYPE_USER_MAIN_PHYCONT_NC_RW, pad_k * 1024u, NULL);
		if (g_k9_pad >= 0) {
			g_k9_pad_k = pad_k;
			k9_free_mem (&u1, &c1, &p1);
		}
		LOG ("K9 video reserve: the library took %u of the %u KiB the device's decoder stack took (kit #8.1, with its decoder created): %u KiB of PHYCONT %s until the clip's sceAvcdecCreateDecoder "
		     "(free phycont now %u KiB; SHEPHERD_K9_RESERVE_KIB=0: the library only)", g_k9_lib_phycont_k, total_k, pad_k,
		     g_k9_pad >= 0 ? "held" : "NOT held (refused)", p1);
	}
	k143_clipmem_phycont ();   /* kit 14.3 vram, the probe arm only (SHEPHERD_K143_CLIPMEM=phycont): the work area out of PHYCONT, before vitaGL sizes its pools */
	if (g_k143_work_uid >= 0)
		k9_free_mem (&u1, &c1, &p1);
	/* review fix (finding 1): vitaGL's pool vs its two per-frame circular pools -- the spill's VRAM comes out of the preload's budget */
	if (p1 < 2u * K9_VGL_CIRC_KIB) {
		unsigned spill_k = p1 < K9_VGL_CIRC_KIB ? 2u * K9_VGL_CIRC_KIB : K9_VGL_CIRC_KIB, spill_m = (spill_k + 1023u) / 1024u;
#ifndef SHP_K8_PRELOAD
		/* kit 14.2 apps: an engine with the real video alone (build.sh SHEPHERD_K142_VIDEO_CODE) has no preload: no budget to cut */
		LOG ("K9 video reserve: vitaGL's PHYCONT pool will be %u KiB, less than the %u KiB its two per-frame circular pools took on every kit #8 device log: %u KiB of them go to VRAM "
		     "for the whole run (this app's engine has no preload: nothing else changes)", p1, 2u * K9_VGL_CIRC_KIB, spill_k);
		(void) spill_m;
		return;
#endif
		const char *pm = getenv ("SHEPHERD_K8_PRELOAD_MB");
		char b [8];
		if (!(pm && *pm)) {
			snprintf (b, sizeof b, "%u", spill_m + 2u <= 16u ? 16u - spill_m : 2u);
			setenv ("SHEPHERD_K8_PRELOAD_MB", b, 1);
		}
		LOG ("K9 video reserve: vitaGL's PHYCONT pool will be %u KiB, less than the %u KiB its two per-frame circular pools took on every kit #8 device log: %u KiB of them go to VRAM "
		     "for the whole run -- the preload's VRAM budget %s (SHEPHERD_K8_PRELOAD_MB; kit #8: 16 MiB for the preload, now the spill + the preload together)",
		     p1, 2u * K9_VGL_CIRC_KIB, spill_k, pm && *pm ? "stays as the env file says" : "is cut by the same: SHEPHERD_K8_PRELOAD_MB=");
		if (!(pm && *pm))
			LOG ("K9 video reserve: SHEPHERD_K8_PRELOAD_MB=%s (16 - %u MiB; the env file's own SHEPHERD_K8_PRELOAD_MB wins)", b, spill_m);
	}
}
/* ---------------------------------------------------------------- kit 14.3 vram (vita/notes/kit14-3-vram.md): THE SCENE CLIP'S WORK AREA, TAKEN EARLY
 * Kit 14.2's device run drew the scene clip black: "no VRAM for the decoder's work area". The area is the clip's one large block (7,168 KiB
 * for 960 x 544 with 3 references, on a 1 MiB boundary) and it was asked for at the clip, late in the run, from vitaGL's VRAM mspace -- by
 * then cut into holes by the rooms' textures: ~32 MiB counted free, no hole of 8,192 KiB (the area + the alignment it was asked with).
 * Now: when a start reserves the decoder library for the scene clip (k9_video_reserve: g_k142_pending), the work area is taken right after
 * vitaGL's init, when its pool is one free block (the area lands right behind vitaGL's own init blocks, on its boundary), held until the
 * scene clip has closed or the reserved library ends for any other reason, and given back to the pool then. A clip on the reserved library
 * uses the held area (a logo before the scene clip leaves it held); a clip of another size ends the reserve and the hold with it and takes
 * its own, as before. The size is the decoder's own answer for the reserved library's picture (sceAvcdecQueryDecoderMemSize: asked here, the
 * library is up; the clip asks again and the held area is used only when it is at least that).
 * Cost: the area's 7,168 KiB of VRAM from boot to the clip's close instead of 8,192 KiB at the clip only -- vitaGL's VRAM is that much
 * smaller through the scenes before the clip (the K143 line says what the pool read before and after).
 * NOT moved: the clip's pictures (one block of the file's size), the drain's stash picture and the engine's three video textures are still
 * taken at the clip -- together with the area they do not fit the pool's low point before it.
 * A start that never plays the scene clip keeps the area (and kit 14.2's reserved library) to its end.
 * SHEPHERD_K143_CLIPMEM=0 in the env file = kit 14.2 (the area asked for at the clip, with its alignment added: shepgl_vita.c).
 * SHEPHERD_K143_CLIPMEM=phycont (A PROBE ARM, off by default: no device run has given the decoder a work area outside CDRAM yet) takes the
 * area as a PHYCONT block of the kernel's (the type the decoder library's own memory is, 1 MiB aligned by the kernel) right BEFORE vitaGL's
 * init, beside the reserved library: vitaGL's PHYCONT pool is then that much smaller (the device's logs show ~9.3 MiB of it free for the
 * whole run) and its VRAM pool is untouched -- if the device's decoder takes it, the default can move there and the scenes before the clip
 * get the 7 MiB of VRAM back. */
static void *g_k143_work;            /* the held work area (shepgl_vram_alloc, or the PHYCONT block's base), NULL = none */
static unsigned g_k143_work_bytes;
static SceUID g_k143_work_uid = -1;  /* >= 0: the area is a PHYCONT block of the kernel's (the probe arm) */
static int g_k143_clipmem = 1, g_k143_used;
static int k143_clipmem_mode (void)   /* 0 off, 1 the VRAM pool right after vitaGL's init (default), 2 PHYCONT before it (probe) */
{
	const char *e = getenv ("SHEPHERD_K143_CLIPMEM");
	return e && !strcmp (e, "0") ? 0 : e && !strcmp (e, "phycont") ? 2 : 1;
}
static void k143_clipmem_drop (const char *why)
{
	if (!g_k143_work)
		return;
	if (g_k143_work_uid >= 0) {
		sceKernelFreeMemBlock (g_k143_work_uid);
		LOG ("K143 clip memory: the decoder's work area taken before vitaGL's init (%u KiB of PHYCONT) is given back to the system (%s; %s)", g_k143_work_bytes / 1024u, why,
		     g_k143_used ? "a clip's decoder used it" : "no decoder used it");
		g_k143_work_uid = -1; g_k143_work = NULL; g_k143_work_bytes = 0;
		return;
	}
	unsigned f0 = shepgl_pool_kib (0, 0);
	shepgl_vram_free (g_k143_work);
	LOG ("K143 clip memory: the decoder's work area taken at boot (%u KiB) is given back to vitaGL's VRAM pool (%s; %s; pool free %u -> %u KiB)", g_k143_work_bytes / 1024u, why,
	     g_k143_used ? "a clip's decoder used it" : "no decoder used it", f0, shepgl_pool_kib (0, 0));
	g_k143_work = NULL; g_k143_work_bytes = 0;
}
/* the probe arm (k9_video_reserve, the library just up, vitaGL not yet): the area as a PHYCONT block */
static void k143_clipmem_phycont (void)
{
	if (k143_clipmem_mode () != 2 || !g_k142_pending || !g_k9_reserved)
		return;
	K8Avc q;
	int need = k8avc_prepare_ex (&q, g_k9_lib.w, g_k9_lib.h, g_k9_lib.refs, 1);
	if (need <= 0) {
		LOG ("WARN K143 clip memory (SHEPHERD_K143_CLIPMEM=phycont): the decoder did not say its work area's size (%s, 0x%08x): nothing held", q.why ? q.why : "?", (unsigned) q.rc);
		return;
	}
	SceKernelAllocMemBlockOpt opt;
	memset (&opt, 0, sizeof opt);
	opt.size = sizeof opt; opt.attr = SCE_KERNEL_ALLOC_MEMBLOCK_ATTR_HAS_ALIGNMENT; opt.alignment = 1u << 20;
	void *base = NULL;
	SceUID b = sceKernelAllocMemBlock ("shepherd-k143-decoder-work", SCE_KERNEL_MEMBLOCK_TYPE_USER_MAIN_PHYCONT_NC_RW, (unsigned) need, &opt);
	if (b < 0 || sceKernelGetMemBlockBase (b, &base) < 0 || !base || ((uintptr_t) base & 0xFFFFFu)) {
		LOG ("WARN K143 clip memory (SHEPHERD_K143_CLIPMEM=phycont): no 1 MiB-aligned PHYCONT block of %d KiB (0x%08x, base %p): nothing held, the scene clip asks the VRAM pool at the clip (kit 14.2)",
		     need / 1024, (unsigned) b, base);
		if (b >= 0) sceKernelFreeMemBlock (b);
		return;
	}
	g_k143_work = base; g_k143_work_bytes = (unsigned) need; g_k143_work_uid = b;
	LOG ("K143 clip memory PROBE (SHEPHERD_K143_CLIPMEM=phycont): the scene clip's decoder work area (%d KiB at %p) is a PHYCONT block taken before vitaGL's init -- vitaGL's PHYCONT pool is "
	     "that much smaller, its VRAM pool untouched; whether the decoder takes an area there is this arm's question (the clip's K8 video lines answer)", need / 1024, base);
}
/* ---------------------------------------------------------------- kit 14.3 vram, review fix (finding 1): THE VALVE
 * The hold costs vitaGL's VRAM pool 7,168 KiB through the scenes before the clip -- the run's VRAM low point (DEVICE, kit 14.2 STEP 1: 85.7
 * of 96.0 MiB used at the intro room's heartbeats). When VRAM has no block for a GPU allocation, vitaGL takes its RAM pool, then its PHYCONT
 * pool, then newlib (DISASSEMBLY, k10_vglmem.c): main memory, the walk's own edge (DEVICE: free user 6,144 KiB at f3700 - f4450). So: at every
 * engine heartbeat and checkpoint (every 50 frames, the engine's own thread -- the thread the clip opens on: no race with k8v_decoder) while
 * the area is held and no decoder uses it, when vitaGL holds GPU memory in newlib (host.c's "vgl spill" count: k10_vglmem.c on the device,
 * the pool model under VLX) the area goes back to the pool at once: the scenes get their 7 MiB back, the blocks already in newlib stay there
 * until vitaGL frees them, and the scene clip asks at the clip as kit 14.2 did (it may then be drawn black: kit 14.2's answer, never worse).
 * Not a valve on vitaGL's RAM / PHYCONT pools: they are GPU memory vitaGL draws from as from VRAM -- but no 14.2 device run put a texture in
 * the PHYCONT pool (9,556 KiB free at every checkpoint), so D1 reads them (vita/notes/kit14-3-vram.md section 8).
 * SHEPHERD_K143_CLIPMEM_VALVE=0 in the env file = no valve (the area held to the clip whatever happens: the first 14.3 build). */
static int g_k143_valve = -1;   /* -1: not read yet */
static int k143_valve_on (void)
{
	if (g_k143_valve < 0) {
		const char *e = getenv ("SHEPHERD_K143_CLIPMEM_VALVE");
		g_k143_valve = !(e && !strcmp (e, "0"));
	}
	return g_k143_valve;
}
static void k143_valve_line (void)
{
	const char *c = getenv ("SHEPHERD_K141_VGLSPILL");
	if (!k143_valve_on ())
		LOG ("K143 clip memory valve OFF (SHEPHERD_K143_CLIPMEM_VALVE=0): the area is held to the clip whatever vitaGL's pools do");
	else if (!shepherd_k141_vgl_spill || (c && !strcmp (c, "0")))
		LOG ("K143 clip memory valve: NOT ARMED -- this start has no count of vitaGL's GPU memory in newlib (%s): the area is held to the clip",
		     shepherd_k141_vgl_spill ? "SHEPHERD_K141_VGLSPILL=0" : "no vgl_memalign wrap in this link");
	else
		LOG ("K143 clip memory valve armed: at every heartbeat until the clip, if vitaGL holds GPU memory in newlib the area goes back to the pool at once "
		     "(the scene clip then asks at the clip, kit 14.2's way); SHEPHERD_K143_CLIPMEM_VALVE=0 = held to the clip");
}
/* shepherd_vita_engine_checkpoint (host.c): every heartbeat / checkpoint, the engine's thread */
static void k143_clipmem_valve (int frame)
{
	if (!g_k143_work || g_k143_work_uid >= 0 || g_k8v.work == g_k143_work)
		return;   /* nothing held / the probe arm's PHYCONT area (not VRAM) / a decoder works in it now */
	if (!k143_valve_on () || !shepherd_k141_vgl_spill)
		return;
	char sp [320];
	int nl = shepherd_k141_vgl_spill (sp, sizeof sp);
	if (nl <= 0)
		return;
	LOG ("WARN K143 clip memory valve f%d: vitaGL holds %d KiB of GPU memory in newlib while the scene clip's work area is held (vgl spill: %s) -- the area goes back "
	     "to vitaGL's VRAM pool now and the scene clip asks at the clip, kit 14.2's way (SHEPHERD_K143_CLIPMEM_VALVE=0 = held to the clip)", frame, nl, sp);
	k143_clipmem_drop ("the valve: vitaGL put GPU memory in newlib before the clip");
}
/* gl_start, right after vitaGL's init */
static void k143_clipmem_take (void)
{
	g_k143_clipmem = k143_clipmem_mode () != 0;
	if (!g_k142_pending || !g_k9_reserved)
		return;   /* no scene clip on a reserved library in this start: nothing to hold (kit 14.2's memory exactly) */
	if (g_k143_work)
		return;   /* (the probe arm: held already, as PHYCONT) */
	if (!g_k143_clipmem) {
		LOG ("K143 clip memory OFF (SHEPHERD_K143_CLIPMEM=0: kit 14.2 -- the scene clip's decoder work area is asked for at the clip, with its alignment added)");
		return;
	}
	K8Avc q;
	int need = k8avc_prepare_ex (&q, g_k9_lib.w, g_k9_lib.h, g_k9_lib.refs, 1);   /* (shared: only the size question, the reserved library answers it) */
	if (need <= 0) {
		LOG ("WARN K143 clip memory: the decoder did not say its work area's size (%s, 0x%08x): nothing held, the scene clip asks at the clip (kit 14.2)", q.why ? q.why : "?", (unsigned) q.rc);
		return;
	}
	unsigned f0 = shepgl_pool_kib (0, 0);
	g_k143_work = shepgl_vram_alloc ((unsigned) need, 1u << 20);
	if (!g_k143_work) {
		LOG ("WARN K143 clip memory: vitaGL's VRAM pool refused the decoder's work area (%d KiB) right after its init (pool free %u KiB): nothing held, the scene clip asks at the clip (kit 14.2)", need / 1024, f0);
		return;
	}
	g_k143_work_bytes = (unsigned) need;
	LOG ("K143 clip memory ON: the scene clip's decoder work area (%d KiB, at %p: %s a 1 MiB boundary; asked %s) is taken from vitaGL's VRAM pool now, right after its init, and held until the "
	     "scene clip '" K142_CLIP_NAME "' has closed (pool free %u -> %u KiB) -- kit 14.2 asked for %d KiB at the clip and the device's pool had no hole for it; SHEPHERD_K143_CLIPMEM=0 in " SHP_ENV_NAME " = kit 14.2",
	     need / 1024, g_k143_work, ((uintptr_t) g_k143_work & 0xFFFFFu) ? "NOT on" : "on", shepgl_vram_exact () ? "by its alignment: the pool keeps the rest" : "with its alignment added (SHEPHERD_K143_VRAM_ALIGN=0)",
	     f0, shepgl_pool_kib (0, 0), need / 1024 + 1024);
	k143_valve_line ();
}
/* the clip that used the early library has ended (or the start ends): the library and its memory go back */
static void k9_video_unreserve (const char *why)
{
	k9_pad_free (why);
	k143_clipmem_drop (why);   /* kit 14.3 vram: the held work area goes with the reserve */
	g_k142_pending = 0;   /* kit 14.2 apps: the scene clip has no reserved library from here on */
	if (!g_k9_reserved)
		return;
	g_k9_reserved = 0;
	k8avc_lib_term (&g_k9_lib);
	unsigned u, c, p;
	k9_free_mem (&u, &c, &p);
	LOG ("K9 video reserve: the decoder library ended (%s): free phycont %u KiB, cdram %u KiB, user %u KiB now (vitaGL's pools stay as sized at its init)", why, p, c, u);
}

int shepherd_vita_video_api (void);
int shepherd_vita_video_api (void) { return 1; }

/* ---------------------------------------------------------------- kit 14.3 vram: THE CLIP'S PICTURES IN PIECES
 * The clip's pictures were one VRAM block of the file's size (6.3 MiB for the scene clip), asked for at the clip: the same kind of request
 * as the work area the device's pool refused (above), with the same answer when no hole is that large -- a black clip. The decoder takes ONE
 * access unit per call (pointer + size: k8_avc.h), so nothing needs the pictures in one block: when the pool refuses the one block, the
 * header + index go into a small block and the pictures into pieces of about K143_PIECE bytes, cut between access units (every access unit
 * whole in one piece, the bytes the file's, read in file order). k8v_au is the one place that finds an access unit, in either layout.
 * Used only when the one block is refused (SHEPHERD_K143_CLIP_PIECES unset / 1: the device-proven layout first); 2 = always in pieces (a
 * test arm: the layout exercised whatever the pool's state); 0 = never (kit 14.2: the refusal is a black clip). SHEPHERD_K143_CLIPMEM=0
 * turns it off with the rest of the row. A clip whose index is not before its pictures, or not in file order, is left to the one block.
 * The cut and the lookup are k143_pieces.h (pure C; vita/shepherd/mac-check/test_k143_pieces.c checks them on the owner's clips and on
 * synthetic long ones): the cut is COUNTED -- the pieces always fit the table, whatever the clip's length and access-unit sizes. */
static int k143_pieces_mode (void)
{
	const char *e = getenv ("SHEPHERD_K143_CLIP_PIECES"), *m = getenv ("SHEPHERD_K143_CLIPMEM");
	if (m && !strcmp (m, "0")) return 0;
	return e && !strcmp (e, "0") ? 0 : e && !strcmp (e, "2") ? 2 : 1;
}
static void k143_pieces_free (void)
{
	for (unsigned i = 0; i < g_k8v.npieces; i++) if (g_k8v.piece [i].p) shepgl_vram_free (g_k8v.piece [i].p);
	memset (g_k8v.piece, 0, sizeof g_k8v.piece);
	g_k8v.npieces = 0;
}
/* the open file's clip into the header + index block (g_k8v.clip) and the pieces; 1 = all read (`need` bytes of the file are held), 0 = not
 * this way (nothing held; *why says it) */
static int k143_pieces_read (SceUID fd, unsigned need, unsigned len, const char **why)
{
	K8ShvHeader hh;
	*why = "the header did not read";
	if (sceIoLseek (fd, 0, SCE_SEEK_SET) != 0 || sceIoRead (fd, &hh, sizeof hh) != (int) sizeof hh) return 0;
	*why = "the clip's index is not before its pictures";
	if (hh.magic != K8SHV_MAGIC || hh.header_size != K8SHV_HEADER_SIZE || !hh.frames || hh.frames > 100000 || hh.index_off < K8SHV_HEADER_SIZE
	    || hh.index_off > hh.es_off || (hh.es_off - hh.index_off) / 8u < hh.frames || hh.es_off >= need || hh.es_bytes > len - hh.es_off) return 0;
	*why = "no VRAM for the header and the index";
	if (!(g_k8v.clip = shepgl_vram_alloc (hh.es_off, 256))) return 0;
	*why = "the header and the index did not read";
	const char *bad = NULL;
	if (sceIoLseek (fd, 0, SCE_SEEK_SET) != 0 || sceIoRead (fd, g_k8v.clip, hh.es_off) != (int) hh.es_off) goto fail;
	if ((bad = k8shv_check (g_k8v.clip, len))) { *why = bad; goto fail; }   /* (header + index only: all of it is in this block) */
	{
		const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
		const unsigned *ix = (const unsigned *) (g_k8v.clip + h->index_off);
		unsigned piece = 0, total = need - h->es_off;
		/* (review fix: the cut is counted -- before, the piece size came from total / piece alone and a long clip with large access units
		 * could need more pieces than the table and was refused as "not in file order") */
		g_k8v.npieces = k143_pieces_cut (h, ix, total, g_k8v.piece, K143_MAX_PIECES, &piece, why);
		if (!g_k8v.npieces) goto fail;   /* (*why: the access units are not in file order) */
		(void) piece;   /* (the size used: the pieces' own sizes are what the K143 line prints) */
		*why = "no VRAM for a piece of the pictures";
		for (unsigned k = 0; k < g_k8v.npieces; k++)
			if (!(g_k8v.piece [k].p = shepgl_vram_alloc (g_k8v.piece [k].hi - g_k8v.piece [k].lo, 256))) goto fail;
		*why = "the pictures did not read";
		for (unsigned k = 0; k < g_k8v.npieces; k++) {
			unsigned n = g_k8v.piece [k].hi - g_k8v.piece [k].lo;
			if (sceIoLseek (fd, (SceOff) (h->es_off + g_k8v.piece [k].lo), SCE_SEEK_SET) != (SceOff) (h->es_off + g_k8v.piece [k].lo)
			    || sceIoRead (fd, g_k8v.piece [k].p, n) != (int) n) goto fail;
		}
	}
	*why = NULL;
	return 1;
fail:
	k143_pieces_free ();
	shepgl_vram_free (g_k8v.clip); g_k8v.clip = NULL;
	return 0;
}
/* access unit i of the open clip (one block: k8shv_au; in pieces: inside its piece) */
static const unsigned char *k8v_au (unsigned i, unsigned *size)
{
	if (!g_k8v.npieces)
		return k8shv_au (g_k8v.clip, i, size);
	return k143_pieces_au (g_k8v.clip, g_k8v.piece, g_k8v.npieces, i, size);   /* (k143_pieces.h; *size 0 never: the cut placed every access unit) */
}

static void k8v_stash_free (void)
{
	if (g_k8v.stash_blk) shepgl_vram_free (g_k8v.stash_blk);
	g_k8v.stash_blk = NULL;
	g_k8v.stash_cap = g_k8v.stash_r = g_k8v.stash_n = 0;
}
static void *k8v_stash (unsigned k) { return (unsigned char *) g_k8v.stash_blk + (size_t) k * g_k8v.stash_bytes; }
/* kit #9 review, round 2 (finding 1; vita/notes/kit9-device.md "Review fixes"): the end-of-stream call (sceAvcdecDecodeStop, never run on a
 * Vita) through k8_avc.h's ONE guard -- shared with the launcher's splash: a marker around every call; a marker found later (a call that
 * never returned, a crash or a hang, this start or an earlier one) becomes runtime/k9-avc-drain.off, and while that file is on the card
 * neither side calls it again -- and BOUNDED here: the call runs on a thread of its own, into the stash only (VRAM this code owns), and the
 * engine's main thread waits at most SHEPHERD_K9_AVC_DRAIN_MS (default 2000 ms). A call that does not return in time: the .off file is
 * written, the thread, the decoder, its library, work area, clip and stash are LEFT to it for the rest of the process (never freed: the
 * call may still write into them), no more real video in this start, and the clip shows its last decoded picture to the end. (Round 1 had
 * two one-shot guards that did not see each other -- the launcher's own marker and kit #8's video marker armed again around this call -- and
 * the call ran on the main thread with no limit: a call that always crashes crashed 3 starts out of 4, one that hangs froze every second
 * start at the end of the logo.) */
#define K9_DRAIN_MS_DEFAULT 2000u
typedef struct {
	K8Avc avc;                        /* a copy of the clip's decoder: a call that returns late writes only here, never into g_k8v */
	void *outs [K8_AVC_MAX_DELAY];    /* stash pictures only */
	unsigned n, pitch;
	int r, got;
	volatile int done;
	int stop1;                        /* kit #10: SHEPHERD_K10_AVC_FLUSH=stop1 (or the refeed's fallback) -- one picture per call */
} K9DrainJob;
static K9DrainJob g_k9_job;
static int g_k9_hung;                     /* a call did not return in time: its decoder and memory belong to it from now on */
static int k9_drain_main (SceSize args, void *argp)
{
	(void) args; (void) argp;
	K9DrainJob *j = &g_k9_job;
	if (j->stop1)   /* kit #10 */
		j->r = k10avc_stop1 (&j->avc, j->outs [0], j->pitch, &j->got);
	else
		j->r = k8avc_drain_n (&j->avc, j->outs, j->n, j->pitch, &j->got);
	k9_avc_drain_end ();   /* the call returned (a late return after the wait gave up: the .off file written then stays) */
	j->done = 1;
	sceKernelExitThread (0);
	return 0;
}
/* 0 = the call returned (*r, *got, g_k8v.avc updated); 1 = it did not return within the wait (the thread is left in it) */
static int k9_drain_bounded (void *const *outs, unsigned n, unsigned pitch, int *got, int *r)
{
	K9DrainJob *j = &g_k9_job;
	memset (j, 0, sizeof *j);
	j->avc = g_k8v.avc;
	j->stop1 = g_k10_flush == K10_FLUSH_STOP1 || g_k8v.refeed_off;   /* kit #10: one picture per call (n is 1 then) */
	for (unsigned k = 0; k < n && k < K8_AVC_MAX_DELAY; k++) j->outs [k] = outs [k];
	j->n = n; j->pitch = pitch;
	const char *e = getenv ("SHEPHERD_K9_AVC_DRAIN_MS");
	unsigned ms = e && *e ? (unsigned) strtoul (e, NULL, 10) : K9_DRAIN_MS_DEFAULT;
	if (!ms) ms = K9_DRAIN_MS_DEFAULT;
	k9_avc_drain_begin ();
	SceUID th = sceKernelCreateThread ("shepherd-k9-avc-drain", k9_drain_main, 0x10000100, 0x4000, 0, 0, NULL);
	if (th < 0 || sceKernelStartThread (th, 0, NULL) < 0) {   /* no thread: the call on this thread (unbounded, the marker around it) */
		if (th >= 0) sceKernelDeleteThread (th);
		LOG ("WARN K9 video '%s': no thread for the end-of-stream call (0x%08x): called on the engine's main thread, without a time limit", g_k8v.name, (unsigned) th);
		if (j->stop1)   /* kit #10 */
			j->r = k10avc_stop1 (&j->avc, j->outs [0], j->pitch, &j->got);
		else
			j->r = k8avc_drain_n (&j->avc, j->outs, j->n, j->pitch, &j->got);
		k9_avc_drain_end ();
	} else {
		SceUInt to = ms * 1000u;
		int w = sceKernelWaitThreadEndCB (th, NULL, &to);
		if (w < 0 && !j->done) {
			k9_avc_drain_off ("the decoder's end-of-stream call (sceAvcdecDecodeStop) did not return within the engine's wait (SHEPHERD_K9_AVC_DRAIN_MS): a hang. "
					  "Kit #9 skips the call (launcher and engine) while this file is here: delete it to try the call again.\n");
			LOG ("WARN K9 video '%s': the decoder's end-of-stream call did not return within %u ms (0x%08x): runtime/k9-avc-drain.off written -- skipped from now on "
			     "(launcher and engine) until that file is deleted; its thread, the decoder and their memory are left to it, no more real video in this start",
			     g_k8v.name, ms, (unsigned) w);
			return 1;
		}
		if (w < 0) { SceUInt to2 = 1000000; sceKernelWaitThreadEndCB (th, NULL, &to2); }   /* (done was set just before its exit) */
		sceKernelDeleteThread (th);
	}
	g_k8v.avc = j->avc;
	*r = j->r; *got = j->got;
	return 0;
}
/* kit #10 integration review (the engine's refeed had no time limit): every flush access unit of the engine's clip goes through a BOUNDED
 * call, as kit #9's end-of-stream call -- a thread of its own ("shepherd-k10-avc-refeed"), a copy of the clip's decoder, the picture into the
 * stash (VRAM this code owns, never the engine's texture: a call that returns late writes only there), and the main thread waits at most
 * SHEPHERD_K10_AVC_REFEED_MS (default 2000 ms; unset = SHEPHERD_K9_AVC_DRAIN_MS's value when that is set). A call that does not come back in
 * time: runtime/k10-avc-refeed.off is written (the next starts go to stop1 behind kit #9's guard, launcher and engine), the thread, the
 * decoder and its memory are left to it (g_k9_hung: never freed or re-created in this start) and the clip holds its last picture -- the boot
 * goes on (before: the main thread waited forever; only the NEXT start turned the marker into the .off). No thread = stop1 instead (never an
 * unbounded call); no VRAM for one stash picture = the call on this thread into the texture, as the first kit #10 build (a WARN line). */
#define K10_REFEED_MS_DEFAULT 2000u
typedef struct {
	K8Avc avc;                        /* a copy of the clip's decoder (as K9DrainJob) */
	const void *au;
	unsigned len, pitch;
	void *out;                        /* the stash picture */
	int tag, r, got;
	volatile int done;
} K10RefeedJob;
static K10RefeedJob g_k10_rjob;
static unsigned g_k10_rjob_calls, g_k10_rjob_us_max;
static int k10_refeed_main (SceSize args, void *argp)
{
	(void) args; (void) argp;
	K10RefeedJob *j = &g_k10_rjob;
	j->r = k10avc_refeed (&j->avc, j->au, j->len, j->out, j->pitch, &j->got, j->tag);
	j->done = 1;
	sceKernelExitThread (0);
	return 0;
}
/* 0 = the call returned (*r, *got, g_k8v.avc updated); 1 = it did not return in time (the .off written, the thread left in it); -1 = no thread */
static int k10_refeed_bounded (const void *au, unsigned len, void *out, unsigned pitch, int *got, int *r)
{
	K10RefeedJob *j = &g_k10_rjob;
	memset (j, 0, sizeof *j);
	j->avc = g_k8v.avc; j->au = au; j->len = len; j->out = out; j->pitch = pitch; j->tag = g_k10_tag;
	const char *e = getenv ("SHEPHERD_K10_AVC_REFEED_MS");
	if (!(e && *e)) e = getenv ("SHEPHERD_K9_AVC_DRAIN_MS");
	unsigned ms = e && *e ? (unsigned) strtoul (e, NULL, 10) : K10_REFEED_MS_DEFAULT;
	if (!ms) ms = K10_REFEED_MS_DEFAULT;
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	SceUID th = sceKernelCreateThread ("shepherd-k10-avc-refeed", k10_refeed_main, 0x10000100, 0x4000, 0, 0, NULL);
	if (th < 0 || sceKernelStartThread (th, 0, NULL) < 0) {
		if (th >= 0) sceKernelDeleteThread (th);
		LOG ("WARN K10 video '%s': no thread for the refeed (0x%08x): the end-of-stream call with one picture per call (stop1) instead -- never an unbounded call", g_k8v.name, (unsigned) th);
		return -1;
	}
	SceUInt to = ms * 1000u;
	int w = sceKernelWaitThreadEndCB (th, NULL, &to);
	if (w < 0 && !j->done) {
		int wrote = k9_avc_file_write (K10_AVC_REFEED_OFF, "the decoder did not come back from a flush access unit (kit #10's refeed) within the engine's wait (SHEPHERD_K10_AVC_REFEED_MS): "
					       "a hang. Kit #10 skips the refeed (launcher and engine) while this file is here: delete it to try it again.\n");
		if (wrote == 0) sceIoRemove (K10_AVC_REFEED_MARKER);   /* (the .off is the record now; a card that refused the write keeps the marker: found next start) */
		LOG ("WARN K10 video '%s': flush access unit %u did not come back within %u ms (0x%08x): runtime/k10-avc-refeed.off %s -- the refeed is skipped from now on "
		     "(launcher and engine: stop1) until that file is deleted; its thread, the decoder and their memory are left to it, the clip holds its last picture", g_k8v.name,
		     g_k8v.avc.refed, ms, (unsigned) w, wrote == 0 ? "written" : "NOT written (the marker stays: the next start writes it)");
		return 1;
	}
	if (w < 0) { SceUInt to2 = 1000000; sceKernelWaitThreadEndCB (th, NULL, &to2); }   /* (done was set just before its exit) */
	sceKernelDeleteThread (th);
	unsigned us = (unsigned) (sceKernelGetProcessTimeWide () - t0);
	g_k10_rjob_calls++;
	if (us > g_k10_rjob_us_max) g_k10_rjob_us_max = us;
	g_k8v.avc = j->avc;
	*r = j->r; *got = j->got;
	return 0;
}
/* one stash picture (VRAM) for the bounded refeed; 0 = none */
static int k10_refeed_stash (int pitch, const K8ShvHeader *h)
{
	if (g_k8v.stash_blk) return 1;
	g_k8v.stash_bytes = (unsigned) pitch * h->height * 4u;
	if ((g_k8v.stash_blk = shepgl_vram_alloc (g_k8v.stash_bytes, 256)))
		g_k8v.stash_cap = 1;
	return g_k8v.stash_blk != NULL;
}

/* picture i = the latest picture again (the end-of-stream call off); 0 = done, < 0 = no picture came out yet */
static int k9_hold (int i, void *dst, int pitch)
{
	const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
	if (!g_k8v.last_pic)
		return -1;
	if (g_k8v.last_pic != dst)
		memcpy (dst, g_k8v.last_pic, (size_t) pitch * h->height * 4u);
	g_k8v.last_pic = dst;
	g_k8v.held++;
	g_k8v.last = i;
	return 0;
}
static void k8v_free (void)
{
	if (g_k9_hung) {   /* round 2 (finding 1): the call that did not return may still write into all of it -- left, never freed */
		if (g_k8v.clip || g_k8v.work || g_k8v.stash_blk)
			LOG ("K9 video '%s': its decoder, library, clip, work area and stash are left to the end-of-stream call that did not return (not freed in this start)", g_k8v.name);
		memset (g_k8v.piece, 0, sizeof g_k8v.piece); g_k8v.npieces = 0;   /* kit 14.3 vram: the pieces are that call's too (left, never freed) */
		if (g_k8v.work && g_k8v.work == g_k143_work) { g_k143_work = NULL; g_k143_work_bytes = 0; }   /* kit 14.3 vram: the held area is that call's too -- never freed, never used again */
		g_k8v.stash_blk = NULL; g_k8v.work = NULL; g_k8v.clip = NULL; g_k8v.open = g_k8v.ready = 0; g_k8v.shared = 0;
		g_k8v.stash_cap = g_k8v.stash_r = g_k8v.stash_n = 0;
		g_k8v.avc.created = g_k8v.avc.lib = g_k8v.avc.sysmod = 0; g_k8v.avc.mem = -1;
		g_k9_reserved = 0;   /* (the reserved library is the one the call is using: never ended) */
		k143_clipmem_drop ("an end-of-stream call did not return and its decoder works elsewhere");   /* (kit 14.3 vram: only an area that call does not use is still held here) */
		return;
	}
	k8v_stash_free ();
	k8avc_close (&g_k8v.avc);
	if (g_k8v.work && g_k8v.work != g_k143_work) shepgl_vram_free (g_k8v.work);   /* (kit 14.3 vram: the area held since boot is the reserve's: k9_video_unreserve gives it back) */
	k143_pieces_free ();   /* kit 14.3 vram */
	if (g_k8v.clip) shepgl_vram_free (g_k8v.clip);
	g_k8v.work = NULL; g_k8v.clip = NULL; g_k8v.open = g_k8v.ready = 0;
	if (g_k8v.shared) {   /* kit #9: the early library is ended with the clip that used it */
		g_k8v.shared = 0;
		if (g_k142_pending && strcmp (g_k8v.name, K142_CLIP_NAME))   /* kit 14.2 apps: ... unless the scene clip still needs it */
			LOG ("K142 scene clip: '%s' closed; the decoder library reserved before vitaGL's init is kept for the scene clip ('" K142_CLIP_NAME "', not opened yet)", g_k8v.name);
		else
			k9_video_unreserve ("its clip closed");
	}
}
/* ---------------------------------------------------------------- kit 14.4, track clip (vita/notes/kit14-4-clip.md): THE STALL
 * The engine's player lost its picture in the middle of a clip on the device since kit 10: "no picture after K8_AVC_MAX_DELAY access units",
 * the rest drawn black with its sound (the boot logo in kits 10-13, the scene clip in 14.3). The device logs place every one of those stalls
 * in ONE call: the first video update after a long frame (a checkpoint's lines, a load: 0.3 to 1.3 s), which had to bring the clip forward
 * by 9 to 40 pictures at once. The decoder handed back 8 to 26 of them and then none. With one access unit a call it never stalled, and the
 * launcher's own player (the same library, the same calls: k8_avc.h), which waits for the display between two pictures, never has.
 * What the decoder does not take is therefore PROBABLY a long run of access units back to back (not proven: the device step with
 * SHEPHERD_K144_CLIP_HITCH and SHEPHERD_K144_CLIPTEST is the proof). Three parts, all in the entry below (kit 14.3's function is kept whole
 * under the name k8v_decode_143 and does the decoding):
 *   THE PACE     a call brings the clip forward by at most `burst` pictures, over the clip's time by at most `rate` a second (k144_clip.h:
 *                counted on the clip's own clock, the frame the engine asks for -- no other clock is read, so the same frames asked for
 *                give the same pictures): after a long frame the picture is behind the clip's clock for a moment and catches up, instead
 *                of one long run. While the engine asks for at most `burst` new pictures a call nothing is held back: the row on = the
 *                row off. The engine is told which picture it got (Runtime/K8Video.cs keeps asking while it is behind).
 *   THE RESTART  if the decoder still gives no picture (any cause), it is made again on its own work area and the clip's access units are
 *                fed again from the first one (the clip's only IDR picture), always at a pace, while the engine keeps the picture it shows; the
 *                clip goes on once the decoder is past that picture. At most SHEPHERD_K144_CLIP_RESTARTS (2) times a clip. The delete of the
 *                stalled decoder and the create run on a thread of their own, bounded (SHEPHERD_K144_CLIP_RESTART_MS, 2000), with kit #8's
 *                crash marker around them (review fix, finding 2: a call that does not come back = the hold, never a frozen walk).
 *   A REWIND     (a looping clip back at its start; none on the kit's route) asks kit 14.3's entry for the clip's first picture only and
 *                the pace brings it on from there (review fix, finding 6).
 *   THE HOLD     after that, or when the decoder cannot be made again, the clip keeps its last picture to its end -- never black.
 * SHEPHERD_K144_CLIP=0 in the env file = kit 14.3's player exactly (the engine side reads the same switch). _RATE (60) / _BURST (3) /
 * _RESTARTS (2) / _RESTART_MS (2000: the bounded calls' wait); _RATE=0 = no pace, the restart and the hold alone. Test switches: SHEPHERD_K144_CLIP_HITCH=<clip frame>:<ms>[:skip] (a long
 * frame made to order, with the row on or off), SHEPHERD_K144_CLIPTEST=1 (the decoder alone at boot: k144c_cliptest). */
typedef struct {
	int on;                  /* SHEPHERD_K144_CLIP (0 = kit 14.3) */
	K144cPace pace;
	unsigned rate, burst, restarts_max;
	int shown;               /* the clip picture the engine shows (the last one the entry answered with); -1 = none yet */
	int replay_to;           /* after a restart: pictures up to this one are decoded again and not shown; -1 = no replay */
	int hold;                /* the clip keeps its picture to its end */
	unsigned restarts, paced_calls, same_calls, lag_max, shown_n, replayed;
	SceUInt64 replay_t0;
	unsigned hitch_frame, hitch_ms, bump;   /* the test hitch (k144_clip.h) */
	int hitch_on, hitch_skip, hitch_done;
	int restart_mark;        /* review fix (finding 2): kit #8's crash marker written by THE RESTART, removed at the re-made decoder's first picture */
	unsigned restart_us;     /* the last restart's delete + create, on their own thread (us) */
	/* review (finding 3): the longest single decoder call of the clip (kit 14.3's own us_max) and the entry call it came in -- a long call that
	 * BLOCKED is in every clip that played to its end on the device and in none that stalled: where it comes says whether that is the cause or
	 * only survivorship (a late call the stalled clips never reached). Logging only: no answer changes */
	unsigned calls, long_us, long_call, long_fed0, long_fed1;
	int long_from, long_to;
} K144cClip;
static K144cClip g_k144c;
static unsigned k144c_env_u (const char *k, unsigned def, unsigned max)
{
	const char *e = getenv (k);
	if (!e || !*e) return def;
	char *end = NULL;
	unsigned long v = strtoul (e, &end, 10);
	return (end && *end) || v > max ? def : (unsigned) v;
}
/* a clip opened: the row's state for it */
static void k144c_open (void)
{
	K144cClip *c = &g_k144c;
	memset (c, 0, sizeof *c);
	c->on = !k9_off ("SHEPHERD_K144_CLIP");
	c->shown = c->replay_to = -1;
	c->rate = k144c_env_u ("SHEPHERD_K144_CLIP_RATE", K144C_RATE_DEFAULT, 1000u);
	c->burst = k144c_env_u ("SHEPHERD_K144_CLIP_BURST", K144C_BURST_DEFAULT, 64u);
	if (!c->burst) c->burst = 1;
	c->restarts_max = k144c_env_u ("SHEPHERD_K144_CLIP_RESTARTS", K144C_RESTARTS_DEFAULT, 16u);
	const char *hv = getenv ("SHEPHERD_K144_CLIP_HITCH");
	c->hitch_on = k144c_hitch_parse (hv, &c->hitch_frame, &c->hitch_ms, &c->hitch_skip);
	if (hv && *hv && !c->hitch_on)
		LOG ("WARN K144 clip: SHEPHERD_K144_CLIP_HITCH=%s is not <clip frame>:<ms>[:skip] (ms 1..10000): no test hitch", hv);
	{
		const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
		k144c_pace_init (&c->pace, c->rate, c->burst, h->rate_num, h->rate_den);
	}
	if (c->on)
		LOG ("K144 clip '%s': the pace ON -- a call brings the clip forward by at most %u picture(s), %u a second of the clip's clock while it is behind it%s; a decoder that gives no "
		     "picture is started again (at most %u time(s)), then the clip holds its picture: never black (SHEPHERD_K144_CLIP=0 in " SHP_ENV_NAME " = kit 14.3's player)",
		     g_k8v.name, c->burst, c->rate, c->rate ? "" : " (SHEPHERD_K144_CLIP_RATE=0: NO pace, every call brings what it asks for)", c->restarts_max);
	else
		LOG ("K144 clip '%s': OFF (SHEPHERD_K144_CLIP=0): kit 14.3's player -- after a long frame every missed access unit goes to the decoder in one call", g_k8v.name);
	if (c->hitch_on)
		LOG ("K144 clip '%s': TEST HITCH armed (SHEPHERD_K144_CLIP_HITCH=%s): the player waits %u ms when the clip first reaches frame %u%s", g_k8v.name, hv, c->hitch_ms,
		     c->hitch_frame, c->hitch_skip ? ", and the clip's clock is moved on by the frames that time holds (:skip, for the frame clock)" : "");
}
/* review (finding 3): where the clip's longest single decoder call came (the close lines below) */
static void k144c_long_text (char *b, size_t n)
{
	K144cClip *c = &g_k144c;
	if (!c->long_us) {
		snprintf (b, n, "; no decoder call was timed");
		return;
	}
	unsigned fed = c->long_fed1 >= c->long_fed0 ? c->long_fed1 - c->long_fed0 : c->long_fed1;
	snprintf (b, n, "; the longest single decoder call %.2f ms came in entry call %u of %u, which fed %u access unit(s) from #%u and took the clip from picture %d to %d",
		  c->long_us / 1000.0, c->long_call + 1u, c->calls, fed, c->long_fed1 >= c->long_fed0 ? c->long_fed0 : 0u, c->long_from, c->long_to);
}
/* the clip closes: the row's line (the pictures counted: the device step reads this beside the K8 'closed' line). Row OFF: only with the test
 * hitch or after an error (kit 14.3's stall: where its longest call came) */
static void k144c_close_line (void)
{
	K144cClip *c = &g_k144c;
	const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
	if (!h || (!c->on && !c->hitch_on && !g_k8v.errors))
		return;
	char lt [200];
	k144c_long_text (lt, sizeof lt);
	if (!c->on) {
		LOG ("K144 clip '%s': OFF (kit 14.3's player)%s: %u picture(s) decoded, the last one out %d of %u, %u error(s)%s", g_k8v.name,
		     c->hitch_done ? "; the test hitch ran" : c->hitch_on ? "; the test hitch did NOT run (the clip never reached its frame)" : "", g_k8v.decodes, g_k8v.last, h->frames, g_k8v.errors, lt);
		return;
	}
	LOG ("K144 clip '%s': %u picture(s) handed to the engine, the last one %d of %u; the pace held back %u call(s) (the clip at most %u picture(s) behind its clock), "
	     "%u call(s) brought no new picture; decoder restarts %u%s%s%s%s", g_k8v.name, c->shown_n, c->shown, h->frames, c->paced_calls, c->lag_max, c->same_calls, c->restarts,
	     c->hold ? "; THE CLIP HELD ITS PICTURE from there to its end (the decoder gave no more)" : c->restarts ? "; the clip went on after each" : "",
	     c->replay_to >= 0 ? "; the clip closed while the decoder was still being brought back" : "",
	     c->hitch_done ? "; the test hitch ran" : c->hitch_on ? "; the test hitch did NOT run (the clip never reached its frame)" : "", lt);
}
void shepherd_vita_video_close (int id);
void shepherd_vita_video_close (int id)
{
	(void) id;
	if (!g_k8v.open)
		return;
	LOG ("K8 video '%s' closed: %u pictures decoded (%u errors), decode mean %.2f ms / max %.2f ms", g_k8v.name, g_k8v.decodes, g_k8v.errors,
	     g_k8v.decodes ? (double) g_k8v.us_total / 1000.0 / g_k8v.decodes : 0.0, g_k8v.us_max / 1000.0);
	if (g_k9_delay)
		LOG ("K9 video '%s': the decoder's output delay %u access unit(s); %u access units given, %u picture(s) from the end-of-stream call%s", g_k8v.name, g_k8v.delay,
		     g_k8v.avc.fed, g_k8v.avc.drained, g_k8v.no_drain ? " (the call OFF)" : "");
	if (g_k8v.refeed_marked) { k10_avc_refeed_end (); g_k8v.refeed_marked = 0; }   /* kit #10 review fix (finding 7): the refeed came back */
	if (g_k9_delay && g_k10_flush != K10_FLUSH_KIT9 && (g_k8v.avc.refed || g_k8v.avc.flushed || g_k8v.avc.flush_rc || g_k8v.refeed_off == 2 || g_k8v.refeed_off >= 4)) {   /* kit #10 */
		char id [260] = "";   /* review fix (finding 5): the second copy's identity; integration review: "checked" only when time stamps came back */
		if (g_k8v.avc.second)
			snprintf (id, sizeof id, "; A PICTURE OF THE SECOND COPY%s came out at picture %d (the decoder did not hand back its held pictures at the refed IDR): not shown -- the clip held its last picture from there, as kit #9",
				  g_k8v.avc.pts_bad ? " (or one out of order)" : "", g_k8v.second_at);
		else if (g_k10_flush == K10_FLUSH_REFEED && g_k8v.avc.refed)
			k10avc_verdict (id, sizeof id, g_k10_tag, 0, g_k8v.avc.pts_seen, g_k8v.avc.pts_bad, g_k8v.avc.flush_ok, g_k8v.avc.flushed);
		char bd [96] = "";   /* integration review: the bounded refeed */
		if (g_k10_rjob_calls)
			snprintf (bd, sizeof bd, "; bounded: %u call(s) on their own thread, the longest %.1f ms", g_k10_rjob_calls, g_k10_rjob_us_max / 1000.0);
		LOG ("K10 video '%s': the drain (%s%s): %u flush access unit(s) fed (the clip's own again, from its IDR), %u held picture(s) brought out%s%s%s; %d of the clip's %u pictures out -- SHEPHERD_K10_AVC_FLUSH=0 = kit #9's end-of-stream call",
		     g_k8v.name, k10avc_flush_name (g_k10_flush), g_k8v.refeed_off == 2 ? ", the refeed's guard is set (runtime/k10-avc-refeed.off) -> stop1" : g_k8v.refeed_off == 1 ? ", refused -> stop1"
		     : g_k8v.refeed_off == 4 ? ", a flush access unit DID NOT COME BACK in time (runtime/k10-avc-refeed.off written) -> the clip held its last picture"
		     : g_k8v.refeed_off == 5 ? ", no thread for the bounded call -> stop1" : "",
		     g_k8v.avc.refed, g_k8v.avc.flushed, g_k8v.avc.flush_rc ? "; a flush call refused" : "", bd, id, g_k8v.last + 1 - (int) g_k8v.held, ((const K8ShvHeader *) g_k8v.clip)->frames);
	}
	if (g_k8v.held)   /* kit #9 review, round 2 (finding 1) */
		LOG ("K9 video '%s': the end-of-stream call was OFF (%s): the last %u picture(s) showed the last decoded picture again", g_k8v.name,
		     g_k8v.no_drain_why ? g_k8v.no_drain_why : "?", g_k8v.held);
	k144c_close_line ();   /* kit 14.4 clip: the pictures counted (before the clip's memory goes) */
	k8v_free ();
	sceIoRemove (K8_VIDEO_MARKER);
}
/* the decoder (re-)created on the open clip; 0 = ready */
static int k8v_decoder (void)
{
	const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
	/* kit #9 integration review fix (backstop): after an end-of-stream call that did not return, its thread is still inside THIS decoder,
	 * its work area and its stash (the job holds a copy of g_k8v.avc with the same handles) -- never delete or re-create it under that call */
	if (g_k9_hung) {
		g_k8v.avc.why = "an end-of-stream call did not return: its decoder is still in use (never re-created in this start)";
		return -100;
	}
	k8avc_close (&g_k8v.avc);
	/* kit #9: the library reserved before vitaGL's init, when its size is this clip's (else kit #8's own init) */
	int shared = g_k9_reserved && g_k9_lib.w == h->width && g_k9_lib.h == h->height;
	if (g_k9_reserved && !shared)
		k9_video_unreserve ("the clip's size is not the reserved library's: its decoder initialises its own (kit #8)");
	g_k8v.shared = shared;
	g_k8v.stash_r = g_k8v.stash_n = 0;   /* (kit #9: a re-created decoder starts again at picture 0: nothing held) */
	g_k8v.last_pic = NULL;
	int need = k8avc_prepare_ex (&g_k8v.avc, h->width, h->height, 3, shared);
	if (need < 0)
		return need;
	g_k8v.avc.tag_clip = g_k9_delay && g_k10_flush == K10_FLUSH_REFEED && g_k10_tag;   /* kit #10 integration review: the clip's own access units time-stamped too */
	if (!g_k8v.work && shared && g_k143_work) {   /* kit 14.3 vram: the area held since vitaGL's init */
		if ((unsigned) need <= g_k143_work_bytes) {
			g_k8v.work = g_k143_work; g_k143_used = 1;
			LOG ("K143 clip memory: '%s' uses the decoder's work area taken at boot (%u KiB at %p; the decoder asks for %d KiB)", g_k8v.name, g_k143_work_bytes / 1024u, g_k143_work, need / 1024);
		} else
			LOG ("WARN K143 clip memory: the decoder asks for %d KiB, more than the %u KiB held since boot: '%s' asks the pool at the clip (kit 14.2)", need / 1024, g_k143_work_bytes / 1024u, g_k8v.name);
	}
	if (!g_k8v.work && !(g_k8v.work = shepgl_vram_alloc ((unsigned) need, 1u << 20))) {
		g_k8v.avc.why = "no VRAM for the decoder's work area";
		return -1;
	}
	g_k8v.last = -1;
	if (shared)
		k9_pad_free ("right before the clip's sceAvcdecCreateDecoder");   /* review fix (finding 4) */
	return k8avc_create (&g_k8v.avc, g_k8v.work, (unsigned) need);
}
/* Review fix: the engine passes the clip's path as managed code builds it -- ROOTED ("/ux0:data/shepherd/data/video/<clip>.shv": Program.Root
 * is SHEPHERD_ROOT, pal_vita.c "Paths") -- and sceIo takes device paths only ("ux0:..."): the PAL's file calls run resolve_path, this entry
 * did not, so on the Vita every clip would have been "missing" (vlx's path map accepted the leading '/'; VLX_STRICT_PATHS=1 now refuses it
 * as the device does). The same rule as resolve_path: the LAST "<device>:" component wins. */
static const char *k8_device_path (const char *in)
{
	const char *root = in;
	for (const char *p = in; *p; ++p)
		if (*p == ':' && (p == in || p [-1] != '/')) {
			const char *s = p;
			while (s > in && s [-1] != '/')
				--s;
			root = s;
		}
	return root;
}
/* info: frames, rate_num, rate_den, width, height, content x, y, w, h; returns 1 (the stream) or < 0 */
int shepherd_vita_video_open (const char *mpath, int *info, int ninfo);
int shepherd_vita_video_open (const char *mpath, int *info, int ninfo)
{
	const char *path = mpath ? k8_device_path (mpath) : "";
	k10_bootscreen_stop ("the engine's real video opens a clip", -1);   /* kit #10: normally ended already by Runtime/K10Boot.cs (the same moment) */
	shepherd_vita_video_close (1);
	memset (&g_k8v, 0, sizeof g_k8v);
	g_k8v.avc.mem = -1;
	if (!g_k8v_guard_checked) {
		g_k8v_guard_checked = 1;
		if (file_size (K8_VIDEO_MARKER, NULL) == 0) {
			sceIoRemove (K8_VIDEO_MARKER);
			g_k8v_blocked = 1;
			LOG ("WARN K8 video: the previous start stopped while the hardware video decoder was working (" K8_VIDEO_MARKER "): no real video in this start (black clips, as kit #7); the next start tries again");
		}
	}
	if (g_k8v_blocked || g_k9_hung) {
		if (g_k9_hung)   /* kit #9 review, round 2 (finding 1) */
			LOG ("K8 video: no real video in this start -- an end-of-stream call did not return (its decoder is still in use): %s drawn black (kit #7)", path);
		else
			k9_video_unreserve ("no real video in this start (kit #8's crash guard)");   /* review fix (finding 2) */
		return -100;
	}
	k9_boot_config ();   /* kit #9: SHEPHERD_K9_AVC_DELAY (and the reserve switch, read again: harmless) */
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	unsigned len = 0;
	if (file_size (path, &len) != 0 || len <= K8SHV_HEADER_SIZE) {
		LOG ("K8 video: %s is missing: the clip is drawn black (kit #7)", path);
		k142_reserve_drop (path, "the clip it was for is missing");   /* (kit 14.2 apps: the logo or the scene clip; row off = the logo, kit 14.1) */   /* review fix (finding 2) */
		return -1;
	}
	SceUID fd = sceIoOpen (path, SCE_O_RDONLY, 0);
	/* review fix: only header + index + pictures go to VRAM -- the sound after them (the launcher's: ~1.2 MB for the Devolver logo) is never
	 * used here; k8shv_check still checks every field against the whole file (it reads only the header and the index) */
	unsigned need = len;
	if (fd >= 0) {
		K8ShvHeader hh;
		memset (&hh, 0, sizeof hh);
		if (sceIoRead (fd, &hh, sizeof hh) == (int) sizeof hh && hh.magic == K8SHV_MAGIC && hh.header_size == K8SHV_HEADER_SIZE && hh.audio_bytes
		    && hh.frames <= 100000 && hh.index_off <= len && hh.es_off <= len && hh.es_bytes <= len - hh.es_off) {
			unsigned ix_end = hh.index_off + hh.frames * 8u, es_end = hh.es_off + hh.es_bytes, end = ix_end > es_end ? ix_end : es_end;
			if (ix_end >= hh.index_off && ix_end <= len && end <= hh.audio_off && end > K8SHV_HEADER_SIZE)
				need = end;
		}
		sceIoLseek (fd, 0, SCE_SEEK_SET);
	}
	/* kit 14.3 vram: one block as before; in pieces when the pool refuses it (k143_pieces_read) */
	int pmode = k143_pieces_mode (), in_pieces = 0;
	const char *pwhy = NULL;
	if (fd >= 0 && pmode != 2)
		g_k8v.clip = shepgl_vram_alloc (need, 256);
	if (fd >= 0 && !g_k8v.clip && pmode) {
		unsigned f0 = shepgl_pool_kib (0, 0);
		in_pieces = k143_pieces_read (fd, need, len, &pwhy);
		unsigned pmax = 0;   /* (the largest piece, for the line) */
		for (unsigned k = 0; k < g_k8v.npieces; k++)
			if (g_k8v.piece [k].hi - g_k8v.piece [k].lo > pmax) pmax = g_k8v.piece [k].hi - g_k8v.piece [k].lo;
		if (in_pieces)
			LOG ("K143 clip memory: %s -- the clip's %u KiB are held in pieces instead: the header and index (%u KiB) + %u pieces of the pictures cut between access units "
			     "(the largest %u KiB; pool free %u -> %u KiB); SHEPHERD_K143_CLIP_PIECES=0 = kit 14.2 (a black clip here)",
			     pmode == 2 ? "SHEPHERD_K143_CLIP_PIECES=2 (the test arm: always in pieces)" : "vitaGL's VRAM pool has no one block for the clip", need / 1024,
			     ((const K8ShvHeader *) g_k8v.clip)->es_off / 1024u, g_k8v.npieces, pmax / 1024u, f0, shepgl_pool_kib (0, 0));
		else
			LOG ("WARN K143 clip memory: the clip could not be held in pieces either (%s)", pwhy ? pwhy : "?");
	}
	if (fd < 0 || !g_k8v.clip) {
		if (fd >= 0) {
			sceIoClose (fd);
			LOG ("WARN K8 video: no VRAM for %s (%u KiB): the clip is drawn black (kit #7)", path, need / 1024);
		} else
			LOG ("WARN K8 video: %s does not open (0x%08x): the clip is drawn black (kit #7)", path, (unsigned) fd);
		k142_reserve_drop (path, "the clip it was for did not open");   /* (kit 14.2 apps: the logo or the scene clip; row off = the logo, kit 14.1) */   /* review fix (finding 2) */
		return -2;
	}
	g_k8v.clip_len = need;
	unsigned got = 0;
	if (in_pieces) {   /* kit 14.3 vram: k143_pieces_read read and checked it */
		got = need;
		sceIoClose (fd);
	} else if (fd >= 0) {
		while (got < need) {
			unsigned want = need - got > 1048576u ? 1048576u : need - got;
			int n = sceIoRead (fd, g_k8v.clip + got, want);
			if (n <= 0)
				break;
			got += (unsigned) n;
		}
		sceIoClose (fd);
	}
	const char *bad = got != need ? "read short" : in_pieces ? NULL : k8shv_check (g_k8v.clip, len);   /* (len: the file's; the buffer holds `need` of it) */
	if (bad) {
		LOG ("WARN K8 video: %s refused (%s): the clip is drawn black (kit #7)", path, bad);
		k8v_free ();
		k142_reserve_drop (path, "the clip it was for was refused");   /* (kit 14.2 apps: the logo or the scene clip; row off = the logo, kit 14.1) */   /* review fix (finding 2) */
		return -3;
	}
	const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
	snprintf (g_k8v.name, sizeof g_k8v.name, "%s", h->clip);
	SceUID mk = sceIoOpen (K8_VIDEO_MARKER, SCE_O_WRONLY | SCE_O_CREAT | SCE_O_TRUNC, 0777);   /* the crash guard */
	if (mk >= 0) { sceIoWrite (mk, h->clip, strlen (h->clip)); sceIoClose (mk); }
	int r = k8v_decoder ();
	if (r < 0) {
		LOG ("WARN K8 video '%s': %s (0x%08x): the clip is drawn black (kit #7)", g_k8v.name, g_k8v.avc.why ? g_k8v.avc.why : "the decoder did not open", (unsigned) g_k8v.avc.rc);
		k8v_free ();
		sceIoRemove (K8_VIDEO_MARKER);
		return -4;
	}
	int v [9] = { (int) h->frames, (int) h->rate_num, (int) h->rate_den, (int) h->width, (int) h->height, (int) h->content_x, (int) h->content_y,
		      (int) h->content_w, (int) h->content_h };
	for (int i = 0; i < ninfo && i < 9; i++)
		info [i] = v [i];
	g_k8v.open = 1;
	k144c_open ();   /* kit 14.4 clip: the pace / restart / hold for this clip (SHEPHERD_K144_CLIP=0 = kit 14.3) */
	LOG ("K8 video '%s' open (%s): %u frames at %u/%u, %ux%u, %u KiB of pictures + %u KiB decoder work in VRAM (%.0f ms; the file %u KiB)%s", g_k8v.name, path, h->frames,
	     h->rate_num, h->rate_den, h->width, h->height, need / 1024, g_k8v.avc.mem_bytes / 1024, (double) (sceKernelGetProcessTimeWide () - t0) / 1000.0, len / 1024,
	     g_k8v.shared ? "; kit #9: the decoder library reserved before vitaGL's init" : "");
	if (g_k8v.npieces || g_k8v.work == g_k143_work)   /* kit 14.3 vram */
		LOG ("K143 clip memory: '%s' plays with %s and %s", g_k8v.name, g_k8v.work == g_k143_work ? "the work area taken at boot" : "a work area asked for at the clip",
		     g_k8v.npieces ? "its pictures in pieces" : "its pictures in one block");
	return 1;
}
/* decode up to `frame` into dst (RGBA, pitch in pixels); returns the frame now in dst, or < 0
 * (kit 14.4 clip: this is kit 14.3's entry, its text unchanged, under a new name -- the entry itself is below, after it) */
static int k8v_decode_143 (int id, int frame, void *dst, int pitch)
{
	(void) id;
	if (!g_k8v.open || !dst)
		return -1;
	const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
	if (frame < 0)
		return -1;
	if ((unsigned) frame >= h->frames)
		frame = (int) h->frames - 1;
	void *shown = g_k8v.last_pic;   /* kit #10 review fix (finding 5): the picture on the display now (the previous call's texture) */
	if (frame <= g_k8v.last) {
		if (frame == g_k8v.last)
			return frame;   /* (the caller asked for the picture it has) */
		/* kit #9 integration review fix: a rewind (a looping clip wrapping to 0 right after its end-of-stream drain, which may be the call
		 * that hung) must not delete and re-create the decoder the abandoned thread is still using -- the clip keeps its last picture
		 * (the hang handling's contract: "skipped = the clip holds its last picture"), or the engine draws it black if none came out */
		if (g_k9_hung) {
			if (k9_hold (frame, dst, pitch) == 0)
				return frame;
			g_k8v.errors++;
			return -100;
		}
		if (k8v_decoder () < 0) {   /* a restart: H.264 starts again at the first picture */
			g_k8v.errors++;
			return -2;
		}
	}
	/* kit #9: pictures come OUT in display order, possibly some access units after they went in: feed (and, after the last access unit,
	 * drain) until picture `frame` has come out into dst; the pictures in between go into dst too (Unity's skipOnDrop: the current time's
	 * picture is shown). With SHEPHERD_K9_AVC_DELAY=0 an access unit without a picture is an error (kit #8: the same calls, AU i -> picture i) */
	while (g_k8v.last < frame) {
		int i = g_k8v.last + 1;
		int drain = g_k8v.avc.fed >= h->frames, got = 0, r;
		SceUInt64 t0 = sceKernelGetProcessTimeWide ();
		if (g_k8v.stash_r < g_k8v.stash_n) {   /* kit #9: a picture the end-of-stream call already returned */
			memcpy (dst, k8v_stash (g_k8v.stash_r++), g_k8v.stash_bytes);
			g_k8v.decodes++;
			g_k8v.last = i;
			g_k8v.last_pic = dst;
			continue;
		}
		if (drain && g_k10_flush == K10_FLUSH_REFEED && !g_k8v.refeed_off && !g_k8v.refeed_checked) {   /* kit #10 review fix (finding 7): the refeed's guard */
			const char *why = NULL;
			g_k8v.refeed_checked = 1;
			if (k10_avc_refeed_blocked (&why)) {
				g_k8v.refeed_off = 2;
				LOG ("K10 video '%s': the refeed is OFF (%s): the end-of-stream call with one picture per call (stop1) instead", g_k8v.name, why);
			}
		}
		if (drain && g_k10_flush == K10_FLUSH_REFEED && !g_k8v.refeed_off) {   /* kit #10: the drain -- the clip's own access units fed again (k8_avc.h) */
			unsigned len;
			const unsigned char *au = k8v_au (g_k8v.avc.refed % h->frames, &len);
			if (!g_k8v.refeed_marked) { k10_avc_refeed_begin (); g_k8v.refeed_marked = 1; }   /* review fix (finding 7): one marker for the clip's flush */
			/* integration review: bounded (k10_refeed_bounded), into the stash, then copied into dst; SHEPHERD_K10_AVC_REFEED_MS=off = the first
			 * kit #10 build's unbounded call into dst (a test switch only) */
			int bounded = -2;
			{
				const char *rm = getenv ("SHEPHERD_K10_AVC_REFEED_MS");
				if (!(rm && !strcmp (rm, "off"))) {
					if (k10_refeed_stash (pitch, h))
						bounded = k10_refeed_bounded (au, len, k8v_stash (0), (unsigned) pitch, &got, &r);
					else if (!g_k8v.refeed_nostash_logged) {
						g_k8v.refeed_nostash_logged = 1;
						LOG ("WARN K10 video '%s': no VRAM for one stash picture (%u KiB): the refeed is called on the main thread into the engine's texture, without a time limit (the marker around it)",
						     g_k8v.name, (unsigned) pitch * h->height * 4u / 1024u);
					}
				}
			}
			if (bounded == 1) {   /* the call did not come back in time: everything it holds is left to it; the clip holds its last picture */
				g_k9_hung = 1;
				g_k8v.refeed_marked = 0;
				g_k8v.refeed_off = 4;
				g_k8v.drain_checked = 1; g_k8v.no_drain = 1;
				g_k8v.no_drain_why = "a flush access unit did not come back in time (kit #10's refeed; runtime/k10-avc-refeed.off written)";
				if (k9_hold (i, dst, pitch) == 0)
					continue;
				g_k8v.errors++;
				sceIoRemove (K8_VIDEO_MARKER);
				return -3;
			}
			if (bounded == -1) {   /* no thread: stop1 (behind kit #9's guard and its bounded wait), never an unbounded refeed */
				g_k8v.refeed_off = 5;
				k10_avc_refeed_end (); g_k8v.refeed_marked = 0;
				continue;
			}
			if (bounded == -2)
				r = k10avc_refeed (&g_k8v.avc, au, len, dst, (unsigned) pitch, &got, g_k10_tag);
			else if (r >= 0 && got >= 1 && !g_k8v.avc.second)
				memcpy (dst, k8v_stash (0), g_k8v.stash_bytes);   /* the clip's picture: from the stash into the engine's texture */
			unsigned us = (unsigned) (sceKernelGetProcessTimeWide () - t0);
			g_k8v.us_total += us;
			if (us > g_k8v.us_max) g_k8v.us_max = us;
			if (r < 0) {   /* refused: stop1 (behind kit #9's guard and its bounded wait), then the held pictures stay held */
				g_k8v.refeed_off = 1;
				k10_avc_refeed_end (); g_k8v.refeed_marked = 0;   /* (the call came back: a refusal is not a crash) */
				LOG ("K10 video '%s': the decoder refused flush access unit %u (0x%08x): the end-of-stream call with one picture per call (stop1) instead", g_k8v.name,
				     g_k8v.avc.refed, (unsigned) r);
				continue;
			}
			if (g_k8v.avc.second) {
				/* review fix (finding 5): a picture of the clip's SECOND copy came out -- it is in dst now: never shown. dst gets back the picture the
				 * display shows (the previous call's: another texture of the engine's ring), and the clip holds it to its end (kit #9's "held") */
				k10_avc_refeed_end (); g_k8v.refeed_marked = 0;
				g_k8v.refeed_off = 3; g_k8v.second_at = i;
				g_k8v.drain_checked = 1; g_k8v.no_drain = 1;
				g_k8v.no_drain_why = "a picture of the clip's second copy came out of a flush access unit (kit #10's refeed): not shown";
				LOG ("WARN K10 video '%s' frame %d: a picture of the clip's SECOND copy came out of flush access unit %u (the decoder did not hand back its held pictures at the "
				     "refed IDR): not shown -- the clip holds the picture on the display from here, as kit #9", g_k8v.name, i, g_k8v.avc.refed);
				if (shown && shown != dst)
					memcpy (dst, shown, (size_t) pitch * h->height * 4u);
				else {   /* (no other picture to put back: black, never the wrong picture) */
					g_k8v.errors++;
					g_k8v.last_pic = NULL;
					sceIoRemove (K8_VIDEO_MARKER);
					return -3;
				}
				g_k8v.last_pic = dst;
				if (k9_hold (i, dst, pitch) == 0)
					continue;
				g_k8v.errors++;
				return -3;
			}
			if (got < 1) {
				if (g_k8v.avc.refed <= K8_AVC_MAX_DELAY)
					continue;   /* the next flush access unit */
				g_k8v.errors++;
				k10_avc_refeed_end (); g_k8v.refeed_marked = 0;
				if (g_k8v.errors <= 3)
					LOG ("WARN K10 video '%s' frame %d: no picture after %u flush access units (the clip's own, fed again)", g_k8v.name, i, g_k8v.avc.refed);
				sceIoRemove (K8_VIDEO_MARKER);
				return -3;
			}
			g_k8v.decodes++;
			g_k8v.last = i;
			g_k8v.last_pic = dst;
			if ((unsigned) i + 1u >= h->frames && g_k8v.refeed_marked) { k10_avc_refeed_end (); g_k8v.refeed_marked = 0; }   /* the clip's last picture: the flush is over */
			continue;
		}
		if (drain && !g_k8v.drain_checked) {   /* kit #9 review, round 2 (finding 1): may the end-of-stream call run? (once per clip) */
			const char *why = NULL;
			g_k8v.drain_checked = 1;
			if (k9_off ("SHEPHERD_K9_AVC_DRAIN"))
				why = "SHEPHERD_K9_AVC_DRAIN=0";
			else
				k9_avc_drain_blocked (&why);
			if (why) {
				g_k8v.no_drain = 1; g_k8v.no_drain_why = why;
				LOG ("K9 video '%s': the decoder's end-of-stream call is OFF (%s): from picture %d on the clip shows its last decoded picture", g_k8v.name, why, i);
			}
		}
		if (drain && g_k8v.no_drain) {   /* (round 2) the held pictures are not asked for */
			if (k9_hold (i, dst, pitch) == 0)
				continue;
			g_k8v.errors++;
			LOG ("WARN K8 video '%s' frame %d: the end-of-stream call is off and no picture came out yet", g_k8v.name, i);
			sceIoRemove (K8_VIDEO_MARKER);
			return -3;
		}
		if (!drain) {
			unsigned len;
			const unsigned char *au = k8v_au (g_k8v.avc.fed, &len);
			r = k8avc_decode (&g_k8v.avc, au, len, dst, (unsigned) pitch, &got);
		} else {
			/* kit #9: a buffer for each picture still held -- the VRAM stash (review fix, finding 7: one block of as many pictures as fit, made at
			 * the first drain; round 2, finding 1: the one asked for goes there too and is copied into dst after the call returned, so a call
			 * that returns late never writes into the engine's texture) */
			unsigned want = h->frames - (unsigned) i, n = 0;
			if (want > K8_AVC_MAX_DELAY) want = K8_AVC_MAX_DELAY;
			if (g_k10_flush != K10_FLUSH_KIT9) want = 1;   /* kit #10 stop1: one picture per call */
			if (!g_k8v.stash_blk) {
				g_k8v.stash_bytes = (unsigned) pitch * h->height * 4u;
				for (unsigned k = want; k >= 1 && !g_k8v.stash_blk; k--)
					if ((g_k8v.stash_blk = shepgl_vram_alloc (k * g_k8v.stash_bytes, 256)))
						g_k8v.stash_cap = k;
				if (g_k8v.stash_cap < want)
					LOG ("WARN K9 video '%s': VRAM for %u of the %u pictures the decoder may still hold after the last access unit (one block of %u KiB)", g_k8v.name,
					     g_k8v.stash_cap ? g_k8v.stash_cap : 1u, want, g_k8v.stash_cap * (g_k8v.stash_bytes / 1024u));
			}
			if (g_k8v.stash_blk) {
				void *outs [K8_AVC_MAX_DELAY];
				for (unsigned k = 0; k < g_k8v.stash_cap && n < want; k++) outs [n++] = k8v_stash (k);
				if (k9_drain_bounded (outs, n, (unsigned) pitch, &got, &r)) {   /* the call did not return in time */
					g_k9_hung = 1;
					g_k8v.no_drain = 1; g_k8v.no_drain_why = "the call did not return in time (runtime/k9-avc-drain.off written)";
					if (k9_hold (i, dst, pitch) == 0)
						continue;
					g_k8v.errors++;
					return -3;
				}
				if (r >= 0 && got >= 1) {   /* pictures i .. i+got-1, in order, in the stash: picture i into dst now */
					memcpy (dst, k8v_stash (0), g_k8v.stash_bytes);
					g_k8v.stash_r = 1; g_k8v.stash_n = (unsigned) got;
					got = 1;
				}
			} else {   /* no VRAM for one picture: the call on this thread into dst (round 1's way: no time limit; the shared marker around it) */
				void *o1 [1] = { dst };
				k9_avc_drain_begin ();
				r = k8avc_drain_n (&g_k8v.avc, o1, 1, (unsigned) pitch, &got);
				k9_avc_drain_end ();
			}
		}
		unsigned us = (unsigned) (sceKernelGetProcessTimeWide () - t0);
		g_k8v.us_total += us;
		if (us > g_k8v.us_max) g_k8v.us_max = us;
		if (r < 0 || got != 1) {
			if (r >= 0 && g_k9_delay && !drain && g_k8v.avc.fed - (unsigned) i < K8_AVC_MAX_DELAY)
				continue;   /* kit #9: the decoder holds it -- the next access unit */
			g_k8v.errors++;
			if (g_k8v.errors <= 3)
				LOG ("WARN K8 video '%s' frame %d: %s (0x%08x, %d pictures; picture buffer %p%s)", g_k8v.name, i,
				     r < 0 ? g_k8v.avc.why : !g_k9_delay ? "no picture" : drain ? "no more pictures after the last access unit" : "no picture after K8_AVC_MAX_DELAY access units",
				     (unsigned) r, got, dst, g_k9_delay ? "; kit #9 output delay tolerated" : "");
			sceIoRemove (K8_VIDEO_MARKER);
			return -3;
		}
		g_k8v.decodes++;
		g_k8v.last = i;
		g_k8v.last_pic = dst;
		if (!g_k8v.ready) {
			g_k8v.ready = 1;
			g_k8v.delay = g_k8v.avc.fed - 1u;
			sceIoRemove (K8_VIDEO_MARKER);   /* the decoder works on this console: the guard is done */
			LOG ("K8 video '%s': first picture decoded in %.2f ms into the texture at %p", g_k8v.name, us / 1000.0, dst);
			if (g_k9_delay && g_k8v.delay)
				LOG ("K9 video '%s': the decoder's first picture came after %u access unit(s) (its output delay: tolerated)", g_k8v.name, g_k8v.avc.fed);
		}
	}
	return frame;
}

/* ---------------------------------------------------------------- kit 14.4, track clip: the entry (THE STALL, above shepherd_vita_video_close) */
/* the test hitch: a long frame made to order, right before this call's decoding (row on or off) */
static void k144c_hitch (int *frame, const K8ShvHeader *h)
{
	K144cClip *c = &g_k144c;
	if (!c->hitch_done && (unsigned) *frame >= c->hitch_frame) {
		c->hitch_done = 1;
		unsigned add = c->hitch_skip ? (unsigned) ((unsigned long long) c->hitch_ms * h->rate_num / (1000ull * h->rate_den)) : 0u;
		LOG ("K144 clip '%s': TEST HITCH -- the player waits %u ms at clip frame %d (%d picture(s) out so far, %u access units in)%s", g_k8v.name, c->hitch_ms, *frame,
		     g_k8v.last + 1, g_k8v.avc.fed, c->hitch_skip ? "; the clip's clock moves on with it (:skip)" : "");
		sceKernelDelayThread (c->hitch_ms * 1000u);
		c->bump += add;
	}
	if (c->bump)
		*frame += (int) c->bump;
}
/* review fix (finding 2): THE BOUNDED DECODER CALLS. THE RESTART deletes a decoder that has just stopped giving pictures -- a call no device run
 * had made on purpose before this kit -- and makes it again; the decoder test (below) deletes decoders it drove into the stall. Both now go
 * through one job on a thread of its own, bounded as kit #9's end-of-stream call (k9_drain_bounded): the thread deletes a COPY of the decoder
 * (and, for the restart, makes it again on the same work area), the main thread waits at most SHEPHERD_K144_CLIP_RESTART_MS (default 2000 ms).
 * Calls that do not come back in time: the thread, that decoder, its work area, the library and the clip are left to it (g_k9_hung: never
 * freed, made again or used again in this start, kit #9's contract), the clip holds its picture, the boot / walk goes on. No thread: the
 * restart is not made (the hold) -- never an unbounded call on the main thread. THE RESTART writes kit #8's crash marker before its calls and
 * removes it at the re-made decoder's first picture (as a clip's start), so a crash inside them leaves the next start without real video
 * (kit #8's guard), the start after it normal. */
#define K144C_JOB_MS_DEFAULT 2000u
typedef struct {
	K8Avc avc;               /* a COPY of the decoder: deleted (and, create = 1, made again) on the job's thread -- never g_k8v's own */
	void *work;
	unsigned w, h;
	int shared, tag, create, r;
	volatile int done;
} K144cJob;
static K144cJob g_k144c_job;
static int k144c_job_main (SceSize args, void *argp)
{
	(void) args; (void) argp;
	K144cJob *j = &g_k144c_job;
	k8avc_close (&j->avc);   /* sceAvcdecDeleteDecoder (a shared decoder: the library and the work area stay) */
	j->r = 0;
	if (j->create) {   /* kit 14.3's k8v_decoder, its decoder part: the same size question, the same work area and size */
		int need = k8avc_prepare_ex (&j->avc, j->w, j->h, 3, j->shared);
		if (need < 0)
			j->r = need;
		else {
			j->avc.tag_clip = j->tag;
			j->r = k8avc_create (&j->avc, j->work, (unsigned) need);
		}
	}
	j->done = 1;
	sceKernelExitThread (0);
	return 0;
}
/* 0 = the calls came back (g_k144c_job.r / .avc; *us their time); 1 = not within the wait (the thread is left in them); -1 = no thread (nothing called) */
static int k144c_job_run (const char *what, unsigned *us)
{
	K144cJob *j = &g_k144c_job;
	unsigned ms = k144c_env_u ("SHEPHERD_K144_CLIP_RESTART_MS", K144C_JOB_MS_DEFAULT, 60000u);
	if (!ms) ms = K144C_JOB_MS_DEFAULT;
	j->done = 0;
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	SceUID th = sceKernelCreateThread ("shepherd-k144-avc-job", k144c_job_main, 0x10000100, 0x10000, 0, 0, NULL);
	if (th < 0 || sceKernelStartThread (th, 0, NULL) < 0) {
		if (th >= 0) sceKernelDeleteThread (th);
		LOG ("WARN K144 clip: no thread for %s (0x%08x): not called (never an unbounded decoder call here)", what, (unsigned) th);
		return -1;
	}
	SceUInt to = ms * 1000u;
	int w = sceKernelWaitThreadEndCB (th, NULL, &to);
	if (w < 0 && !j->done) {
		LOG ("WARN K144 clip: %s did not come back within %u ms (0x%08x; SHEPHERD_K144_CLIP_RESTART_MS): its thread, that decoder, its work area, the library and the clip are "
		     "left to it -- no more real video in this start (kit #9's rule for a call that does not return)", what, ms, (unsigned) w);
		return 1;
	}
	if (w < 0) { SceUInt to2 = 1000000; sceKernelWaitThreadEndCB (th, NULL, &to2); }   /* (done was set just before its exit) */
	sceKernelDeleteThread (th);
	if (us) *us = (unsigned) (sceKernelGetProcessTimeWide () - t0);
	return 0;
}
/* THE RESTART's decoder: the stalled one deleted and made again on the clip's own work area (the same pointer and size the device accepted),
 * by the bounded job; on return g_k8v is as kit 14.3's k8v_decoder leaves it. 0 = made again; -1 = not (refused, no thread: the hold);
 * 1 = the calls did not come back (g_k9_hung set: the hold) */
static int k144c_restart_decoder (void)
{
	K144cClip *c = &g_k144c;
	K144cJob *j = &g_k144c_job;
	const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
	if (g_k9_hung || !g_k8v.work || !h) {
		g_k8v.avc.why = g_k9_hung ? "a decoder call did not return: its decoder is still in use" : "no work area";
		return -1;
	}
	memset (j, 0, sizeof *j);
	j->avc = g_k8v.avc; j->work = g_k8v.work; j->w = h->width; j->h = h->height; j->shared = g_k8v.shared; j->create = 1;
	j->tag = g_k9_delay && g_k10_flush == K10_FLUSH_REFEED && g_k10_tag;   /* (as k8v_decoder) */
	if (g_k8v.shared)
		k9_pad_free ("right before THE RESTART's sceAvcdecCreateDecoder");   /* (as k8v_decoder; given back at the clip's first decoder already) */
	SceUID mk = sceIoOpen (K8_VIDEO_MARKER, SCE_O_WRONLY | SCE_O_CREAT | SCE_O_TRUNC, 0777);   /* kit #8's crash guard, until the re-made decoder's first picture */
	if (mk >= 0) { sceIoWrite (mk, "k144-restart", 12); sceIoClose (mk); }
	c->restart_mark = 1; c->restart_us = 0;
	int b = k144c_job_run ("THE RESTART's sceAvcdecDeleteDecoder + sceAvcdecCreateDecoder", &c->restart_us);
	if (b == 1) {   /* left to the thread (kit #9's contract): g_k8v keeps the old handles, k8v_free leaves everything */
		g_k9_hung = 1;
		sceIoRemove (K8_VIDEO_MARKER); c->restart_mark = 0;   /* (the process goes on: the WARN line is the record) */
		g_k8v.avc.why = "THE RESTART's decoder calls did not come back";
		return 1;
	}
	if (b < 0) {
		sceIoRemove (K8_VIDEO_MARKER); c->restart_mark = 0;
		g_k8v.avc.why = "no thread for THE RESTART's bounded calls (the stalled decoder is left as it is)";
		return -1;
	}
	g_k8v.avc = j->avc;   /* (the old decoder is deleted; the new one, or none if the create was refused) */
	g_k8v.stash_r = g_k8v.stash_n = 0;   /* (as k8v_decoder: a decoder made again starts at picture 0, nothing held) */
	g_k8v.last_pic = NULL;
	g_k8v.last = -1;
	if (j->r < 0) {
		sceIoRemove (K8_VIDEO_MARKER); c->restart_mark = 0;
		return -1;
	}
	return 0;
}
/* the decoder gave no picture (r: kit 14.3's answer, < 0): THE RESTART, else THE HOLD, else kit 14.3's answer (no picture to keep: black).
 * replay: the picture on show that the decoder must pass before the clip goes on (-1 = none: a rewind's failure, the picture on show belongs
 * to the loop before -- review fix, finding 6) */
static int k144c_recover (int r, int replay)
{
	K144cClip *c = &g_k144c;
	int at = g_k8v.last;
	unsigned fed = g_k8v.avc.fed;
	const char *why = NULL;
	c->restart_mark = 0;   /* (kit 14.3's entry removed kit #8's marker on its way out) */
	if (r == -1)
		return r;
	if (!g_k9_hung && c->restarts < c->restarts_max) {
		c->restarts++;
		int b = k144c_restart_decoder ();
		if (b == 0) {   /* (the decoder deleted and made again on the clip's own work area: the same pointer and size it had) */
			c->replay_to = replay; c->replayed = 0;
			c->replay_t0 = sceKernelGetProcessTimeWide ();
			/* (the access units fed again ALWAYS go at a pace -- with SHEPHERD_K144_CLIP_RATE=0 at the default one: a restart that fed them back to back
			 * would be the long run again) */
			k144c_pace_init (&c->pace, c->rate ? c->rate : K144C_RATE_DEFAULT, c->burst, ((const K8ShvHeader *) g_k8v.clip)->rate_num, ((const K8ShvHeader *) g_k8v.clip)->rate_den);
			LOG ("WARN K144 clip '%s': the decoder gave no more pictures after picture %d (%u access units in; kit 14.3's answer %d: black from here) -- RESTART %u of %u: the "
			     "decoder was deleted and made again on its work area in %.1f ms (on a thread of their own, bounded) and the clip's access units are fed again from the first; %s",
			     g_k8v.name, at, fed, r, c->restarts, c->restarts_max, c->restart_us / 1000.0, "the engine keeps the picture it shows until the decoder is past it");
			if (replay < 0)
				LOG ("K144 clip '%s': (that was a rewind: nothing to replay -- the clip's pictures come again from its first)", g_k8v.name);
			return K144C_SAME;
		}
		if (b == 1)
			why = "; THE RESTART's decoder calls did not come back within their wait (left to their thread: no more real video in this start)";
		else
			LOG ("WARN K144 clip '%s': the decoder could not be made again after picture %d (%s, 0x%08x)", g_k8v.name, at, g_k8v.avc.why ? g_k8v.avc.why : "?", (unsigned) g_k8v.avc.rc);
	}
	if (c->shown >= 0) {
		c->hold = 1;
		LOG ("WARN K144 clip '%s': the decoder gave no more pictures after picture %d (%u access units in; kit 14.3's answer %d)%s -- THE HOLD: the clip keeps picture %d "
		     "to its end (kit 14.3: black from here)", g_k8v.name, at, fed, r, why ? why : g_k9_hung ? "; a decoder call never came back, so it cannot be made again" :
		     c->restarts ? "; the restarts are used up or failed" : "; no restart (SHEPHERD_K144_CLIP_RESTARTS=0)", c->shown);
		return K144C_SAME;
	}
	return r;   /* (no picture came out of this clip at all: nothing to keep) */
}
/* kit 14.3's entry, called by this row: the clip's longest decoder call located (finding 3: logging only) and, after THE RESTART, kit #8's marker
 * removed at the re-made decoder's first picture (as k8v_decode_143 does at a clip's first) */
static int k144c_call_143 (int id, int frame, void *dst, int pitch)
{
	K144cClip *c = &g_k144c;
	int from = g_k8v.last;
	unsigned before = g_k8v.us_max, fed0 = g_k8v.avc.fed;
	int r = k8v_decode_143 (id, frame, dst, pitch);
	if (g_k8v.us_max > before && g_k8v.us_max > c->long_us) {
		c->long_us = g_k8v.us_max; c->long_call = c->calls; c->long_from = from; c->long_to = g_k8v.last; c->long_fed0 = fed0; c->long_fed1 = g_k8v.avc.fed;
	}
	c->calls++;
	if (c->restart_mark && r >= 0 && g_k8v.last >= 0) {
		sceIoRemove (K8_VIDEO_MARKER);
		c->restart_mark = 0;
	}
	return r;
}
/* decode towards `frame` into dst (RGBA, pitch in pixels). Kit 14.3 (SHEPHERD_K144_CLIP=0): the frame now in dst (= the one asked for), or < 0.
 * Kit 14.4: the frame now in dst -- possibly an earlier one than asked for (the pace: the engine asks again next frame) -- or K144C_SAME: no new
 * picture in this call, dst is NOT a picture to show (the engine keeps the texture it shows and asks again), or < 0 (no picture at all). */
int shepherd_vita_video_decode (int id, int frame, void *dst, int pitch);
int shepherd_vita_video_decode (int id, int frame, void *dst, int pitch)
{
	K144cClip *c = &g_k144c;
	if (!g_k8v.open || !dst || frame < 0)
		return k8v_decode_143 (id, frame, dst, pitch);
	const K8ShvHeader *h = (const K8ShvHeader *) g_k8v.clip;
	if (c->hitch_on)
		k144c_hitch (&frame, h);
	if (!c->on)
		return k144c_call_143 (id, frame, dst, pitch);   /* (kit 14.3's entry exactly; the longest call located for the OFF line: logging only) */
	if ((unsigned) frame >= h->frames)
		frame = (int) h->frames - 1;
	if (c->hold) {
		c->same_calls++;
		return K144C_SAME;
	}
	if (frame <= g_k8v.last) {
		if (frame == g_k8v.last)
			return frame;   /* (the picture the decoder is at: nothing to do) */
		/* a rewind (a looping clip back at its start). Review fix (finding 6): kit 14.3's entry makes the decoder again and is asked for the
		 * clip's FIRST picture only -- the run every clip start takes (the decoder's delay + one access unit) -- and the pace brings the clip on
		 * to `frame` from there, as after a clip's open (before: every access unit up to `frame` in this one call, after a long frame the long
		 * run again). A rewind to picture 0 is kit 14.3's call exactly. A failure restarts with nothing to replay (the picture on show is the
		 * loop before's). SHEPHERD_K144_CLIP_RATE=0 (no pace): kit 14.3's rewind. */
		c->replay_to = -1;
		int to = c->pace.per_frame ? 0 : frame;
		int rw = k144c_call_143 (id, to, dst, pitch);
		if (rw < 0)
			return k144c_recover (rw, -1);
		k144c_pace_init (&c->pace, c->rate, c->burst, h->rate_num, h->rate_den);
		(void) k144c_pace_take (&c->pace, frame, 1u);   /* (the start's one picture spent; the count fills from this clip frame on) */
		if (frame > rw) {
			c->paced_calls++;
			if ((unsigned) (frame - rw) > c->lag_max) c->lag_max = (unsigned) (frame - rw);
		}
		c->shown = rw; c->shown_n++;
		return rw;
	}
	unsigned need = (unsigned) (frame - g_k8v.last);
	unsigned allow = k144c_pace_take (&c->pace, frame, need);
	if (allow < need) {
		c->paced_calls++;
		if (need - allow > c->lag_max) c->lag_max = need - allow;
	}
	if (!allow) {
		c->same_calls++;
		return K144C_SAME;
	}
	int r = k144c_call_143 (id, g_k8v.last + (int) allow, dst, pitch);
	if (r < 0)
		return k144c_recover (r, c->shown);
	if (c->replay_to >= 0) {   /* after a restart: these pictures were shown (or passed) before */
		c->replayed += allow;
		if (g_k8v.last < c->replay_to) {
			c->same_calls++;
			return K144C_SAME;
		}
		LOG ("K144 clip '%s': the decoder is back at picture %d after restart %u (%u picture(s) decoded again in %.0f ms, none shown twice): the clip goes on", g_k8v.name,
		     g_k8v.last, c->restarts, c->replayed, (double) (sceKernelGetProcessTimeWide () - c->replay_t0) / 1000.0);
		int same = g_k8v.last == c->replay_to;   /* (exactly the picture on show: the engine keeps its texture) */
		c->replay_to = -1;
		if (!c->rate)   /* (SHEPHERD_K144_CLIP_RATE=0: no pace again from here) */
			k144c_pace_init (&c->pace, 0u, c->burst, h->rate_num, h->rate_den);
		if (same) {
			c->same_calls++;
			return K144C_SAME;
		}
	}
	c->shown = r; c->shown_n++;
	return r;
}

/* THE DECODER TEST (SHEPHERD_K144_CLIPTEST=1, or a clip's name; a device test step only -- vita/notes/kit14-4-clip.md "Device checks"):
 * the decoder alone, right after vitaGL's init and before the engine runs, on the reserved library, the scene clip's work area and a clip
 * from the card -- fed in several rhythms, each on a decoder made new, with the pictures COUNTED. It answers what no log so far could:
 * does a run of access units back to back stop the pictures on a quiet console (no engine, no GPU work)? At which rhythm? Do pictures come
 * again later, or only from a decoder made new? Nothing is shown; its VRAM (the clip + one picture) is given back before the engine starts. */
/* KIT 15 FIXES (vita/notes/kit15-fixes.md section 3): THE CLIP TEST DRAINS BEFORE IT COUNTS. Kit 14.4 STEP 6a (DEVICE): the decoder test counted
 * the pictures that came out while each rhythm was fed and expected one per access unit from the first picture's on -- so a decoder that held
 * a picture or two more than its usual output delay at the end looked like a stall: the pace's own rhythm (three at once, 20 groups a second)
 * read "2 missing" with 0 out of order, and 6b's end drain brought out 6 held pictures instead of the usual 4. Now, after a rhythm's last
 * access unit, the pictures the decoder still holds are brought out the way the players do it (kit #10's refeed: the clip's own access units
 * fed again from its first, each with the flush time stamp, at the clip's own rate -- the steady rhythm every device run took whole) and
 * counted with the time stamps checked: then EVERY access unit fed must have given its picture, in order. The drain stops at the first
 * picture of the second copy (every held picture is out by then: the IDR's bumping), after K8_AVC_MAX_DELAY + 1 flush access units in a row
 * with no picture, or when every picture is out; at most the clip's length again. THE DRAIN'S OWN GUARD (kit 15 fixes review, finding 5):
 * K15_CLIPDRAIN_MARKER is written around each drain and removed after it; a marker found by a later clip test (a drain that never came back:
 * a crash, or a hang the owner closed the app on) becomes K15_CLIPDRAIN_OFF, and while that file is on the card the clip test counts as kit
 * 14.4 did (the line says why). The players' refeed guard (kit #10: runtime/k10-avc-refeed.*) is only READ -- set, it skips the drain too --
 * and never written here, so nothing this test does can turn the logos' / Intro's refeed off on a later start. A test-only change: no
 * player, no game picture changes. SHEPHERD_K15_CLIPTEST_DRAIN=0 = kit 14.4's count. */
#define K15_CLIPDRAIN_MARKER "ux0:data/shepherd/runtime/k15-clipdrain.marker"
#define K15_CLIPDRAIN_OFF "ux0:data/shepherd/runtime/k15-clipdrain.off"
/* 0 = the drain may run; 1 = not (*why: static text for the log) */
static int k15c_drain_blocked (const char **why)
{
	int off = k9_avc_file_there (K15_CLIPDRAIN_OFF);
	if (k9_avc_file_there (K15_CLIPDRAIN_MARKER)) {
		if (off || k9_avc_file_write (K15_CLIPDRAIN_OFF, "the clip test's drain (kit 15) never came back once: runtime/k15-clipdrain.marker was found (a crash, or a hang the app "
					      "was closed on). The clip test counts without the drain while this file is here: delete it to drain again. The players' refeed is not affected.\n") == 0)
			sceIoRemove (K15_CLIPDRAIN_MARKER);
		*why = "runtime/k15-clipdrain.marker found -- an earlier drain never came back: runtime/k15-clipdrain.off written, the drain is skipped until that file is deleted (the players' refeed untouched)";
		return 1;
	}
	if (off) { *why = "runtime/k15-clipdrain.off is on the card (an earlier drain never came back): skipped until that file is deleted"; return 1; }
	if (k9_avc_file_there (K10_AVC_REFEED_OFF) || k9_avc_file_there (K10_AVC_REFEED_MARKER)) {
		*why = "the players' refeed guard is set on the card (runtime/k10-avc-refeed.off or .marker: read only, left as it is)";
		return 1;
	}
	return 0;
}
typedef struct { unsigned fed, out, order_bad, untagged, longest_us; int second, rc, skipped; const char *why; } K15cDrain;
/* 0 = drained (r filled); -1 = not (switched off, the refeed's guard, a refused call: r->why) */
static int k15c_drain (K8Avc *d, const unsigned char *clip, unsigned fed, void *out, unsigned pitch, K15cDrain *r)
{
	memset (r, 0, sizeof *r);
	const char *e = getenv ("SHEPHERD_K15_CLIPTEST_DRAIN");
	if (e && !strcmp (e, "0")) { r->skipped = 1; r->why = "SHEPHERD_K15_CLIPTEST_DRAIN=0: kit 14.4's count"; return -1; }
	const char *why = NULL;
	if (k15c_drain_blocked (&why)) { r->skipped = 1; r->why = why; return -1; }
	const K8ShvHeader *h = (const K8ShvHeader *) clip;
	unsigned gap = h->rate_num ? (unsigned) (1000000ull * h->rate_den / h->rate_num) : 33333u, dry = 0;
	k9_avc_file_write (K15_CLIPDRAIN_MARKER, "clip test drain");   /* the drain's own marker (never the players' k10 refeed marker) */
	for (unsigned k = 0; d->out < fed && k < h->frames + K8_AVC_MAX_DELAY + 1u; k++) {
		if (k) sceKernelDelayThread (gap);
		unsigned len;
		const unsigned char *au = k8shv_au (clip, k % h->frames, &len);
		SceAvcdecAu a;
		sceClibMemset (&a, 0, sizeof a);
		a.es.pBuf = (void *) au; a.es.size = len;
		a.dts.upper = a.dts.lower = 0xFFFFFFFFu;
		a.pts.upper = K10_AVC_TAG_HI; a.pts.lower = K10_AVC_TAG_LO | (k & 0xFFFFu);
		SceAvcdecPicture pic, *pp;
		SceAvcdecArrayPicture arr;
		k8avc_pic (d, &pic, &pp, &arr, out, pitch);
		pic.info.pts.upper = pic.info.pts.lower = 0xFFFFFFFFu;
		SceUInt64 t = sceKernelGetProcessTimeWide ();
		int rr = sceAvcdecDecode (&d->ctrl, &a, &arr);
		unsigned us = (unsigned) (sceKernelGetProcessTimeWide () - t);
		if (us > r->longest_us) r->longest_us = us;
		if (rr < 0) { r->rc = rr; r->why = "sceAvcdecDecode refused a flush access unit"; break; }
		r->fed++;
		if (!arr.numOfOutput) { if (++dry > K8_AVC_MAX_DELAY) break; continue; }
		dry = 0;
		if (k10avc_tagged (&pic)) { r->second = 1; break; }   /* a picture of the second copy: every held picture is out */
		if (k10avc_cliptag (&pic)) { if ((pic.info.pts.lower & 0xFFFFu) != (d->out & 0xFFFFu)) r->order_bad++; }
		else r->untagged++;
		d->out++; r->out++;
	}
	sceIoRemove (K15_CLIPDRAIN_MARKER);
	if (r->rc < 0 && !r->out) return -1;   /* (refused before any picture: kit 14.4's count, the line says why) */
	return 0;
}
/* the drain's part of the K144 CLIPTEST line */
static void k15c_drain_note (char *b, unsigned n, int drained, const K15cDrain *r, unsigned outs, unsigned old_expect)
{
	if (!drained) { snprintf (b, n, "kit 15 drain: not run (%s); kit 14.4's count: %u of %u", r->why ? r->why : "no picture before it", outs, old_expect); return; }
	snprintf (b, n, "kit 15 drain: %u flush access unit(s) fed at the clip's rate, %u held picture(s) out (%s%s%s), the longest call %.2f ms%s; before it %u of kit 14.4's %u expected",
		  r->fed, r->out, r->untagged ? "time stamps NOT checked for some" : "each the next picture by its time stamp", r->order_bad ? ", SOME OUT OF ORDER" : "",
		  r->second ? "; a picture of the second copy came: nothing more held" : "", r->longest_us / 1000.0, r->rc < 0 ? "; a flush access unit was refused" : "", outs, old_expect);
}
typedef struct {
	const char *name;
	unsigned n;                  /* access units (0 = the whole clip) */
	unsigned gap_us, group;      /* a wait before every group of `group` access units (0 us = back to back) */
	unsigned idle_at, idle_ms;   /* one long wait before access unit idle_at (0 ms = none) ... */
	unsigned gap2_us, group2;    /* ... and the rhythm after it */
} K144cPat;
static int k144c_cliptest_one (const K144cPat *p, const unsigned char *clip, void *work, unsigned work_bytes, void *out, unsigned pitch)
{
	const K8ShvHeader *h = (const K8ShvHeader *) clip;
	K8Avc d;
	int nd = k8avc_prepare_ex (&d, h->width, h->height, 3, 1);
	if (nd < 0 || (unsigned) nd > work_bytes || k8avc_create (&d, work, (unsigned) nd) < 0) {
		LOG ("WARN K144 CLIPTEST %s: no decoder (%s, 0x%08x; it asks for %d KiB, the work area has %u)", p->name, d.why ? d.why : "the work area is too small", (unsigned) d.rc,
		     nd / 1024, work_bytes / 1024u);
		k8avc_close (&d);
		return -1;
	}
	d.tag_clip = 1;   /* (every access unit carries its number as a time stamp: a picture handed back out of order is counted) */
	unsigned n = p->n && p->n < h->frames ? p->n : h->frames, i = 0;
	unsigned outs = 0, first_out = 0, none_from = 0, run = 0, run_max = 0, resumed = 0, us_max = 0, us_max_at = 0;
	int have_first = 0, have_none = 0, rc = 0;
	unsigned long long us_sum = 0;
	SceUInt64 t0 = sceKernelGetProcessTimeWide ();
	for (; i < n; i++) {
		unsigned gap = p->idle_ms && i >= p->idle_at ? p->gap2_us : p->gap_us, group = p->idle_ms && i >= p->idle_at ? p->group2 : p->group;
		unsigned k = p->idle_ms && i >= p->idle_at ? i - p->idle_at : i;
		if (p->idle_ms && i == p->idle_at)
			sceKernelDelayThread (p->idle_ms * 1000u);
		else if (i && gap && (group < 2 || k % group == 0))
			sceKernelDelayThread (gap);
		unsigned len;
		const unsigned char *au = k8shv_au (clip, i, &len);
		int got = 0;
		SceUInt64 t = sceKernelGetProcessTimeWide ();
		int r = k8avc_decode (&d, au, len, out, pitch, &got);
		unsigned us = (unsigned) (sceKernelGetProcessTimeWide () - t);
		us_sum += us;
		if (us > us_max) { us_max = us; us_max_at = i; }
		if (r < 0) { rc = r; break; }
		if (got) {
			if (!have_first) { have_first = 1; first_out = i; }
			if (run >= K8_AVC_MAX_DELAY) resumed++;
			run = 0; outs++;
		} else if (have_first) {
			if (!run && !have_none) { have_none = 1; none_from = i; }
			if (++run > run_max) run_max = run;
		}
	}
	unsigned ms = (unsigned) ((sceKernelGetProcessTimeWide () - t0) / 1000u);
	unsigned expect = have_first && i > first_out ? i - first_out : 0u, missing = expect > outs ? expect - outs : 0u;
	/* kit 15 fixes: THE DRAIN BEFORE THE COUNT (k15c_drain, above) -- the pictures the decoder still holds after the
	 * rhythm's last access unit are brought out (the clip's own access units fed again, kit #10's refeed, at the clip's own rate) and counted;
	 * then every access unit fed must have given its picture, in order. SHEPHERD_K15_CLIPTEST_DRAIN=0 = kit 14.4's count (held pictures not
	 * expected: the first picture's access unit onwards). */
	K15cDrain dr;
	int drained = rc >= 0 && have_first && k15c_drain (&d, clip, i, out, pitch, &dr) == 0;
	unsigned got_all = outs + (drained ? dr.out : 0u);
	if (drained) { expect = i; missing = expect > got_all ? expect - got_all : 0u; }
	char v [300];
	if (rc < 0)
		snprintf (v, sizeof v, "REFUSED at access unit %u (0x%08x)", i, (unsigned) rc);
	else if (!have_first)
		snprintf (v, sizeof v, "NO PICTURE AT ALL");
	else if (!missing && (!drained || !dr.order_bad))
		snprintf (v, sizeof v, "OK: every picture came out%s", drained ? " (the held ones by the drain)" : "");
	else if (!missing)
		snprintf (v, sizeof v, "OUT OF ORDER: every picture came out, %u of the held ones not as the next picture", dr.order_bad);
	else
		snprintf (v, sizeof v, "STALL: %u picture(s) missing%s -- the first access unit without one is %u, the longest run without one %u; pictures came again after a run of %u or more: %s",
			  missing, drained ? " after the drain" : "", none_from, run_max, K8_AVC_MAX_DELAY, resumed ? "YES" : "no");
	char dl15 [300];
	k15c_drain_note (dl15, sizeof dl15, drained, &dr, outs, have_first && i > first_out ? i - first_out : 0u);
	/* the decoder deleted (a shared decoder: the decoder alone -- the library and the work area stay). Review fix (finding 2): bounded, as THE
	 * RESTART's -- a delete after a stall is the restart's first call, and here it is first made on purpose; no thread = on this thread (kit #8's
	 * marker is around the whole test) */
	K144cJob *j = &g_k144c_job;
	memset (j, 0, sizeof *j);
	j->avc = d;
	unsigned del_us = 0;
	int b = k144c_job_run ("the decoder test's sceAvcdecDeleteDecoder", &del_us);
	if (b < 0)
		k8avc_close (&d);
	char dl [96];
	if (b == 1)
		snprintf (dl, sizeof dl, "THE DELETE DID NOT COME BACK (the test stops here)");
	else if (b < 0)
		snprintf (dl, sizeof dl, "deleted on this thread (no thread for the bounded call)");
	else
		snprintf (dl, sizeof dl, "deleted in %.1f ms", del_us / 1000.0);
	LOG ("K144 CLIPTEST %s: %u access units in %u ms -> %u picture(s)%s, the first after %u access unit(s) (so %u expected) | %s | a call: mean %.2f ms, the longest %.2f ms (access unit %u) | "
	     "time stamps handed back %u, out of order %u | %s | the decoder %s", p->name, i, ms, got_all, drained ? " with the drain's" : "", have_first ? first_out + 1u : 0u, expect, v, i ? (double) us_sum / 1000.0 / i : 0.0, us_max / 1000.0,
	     us_max_at, d.pts_seen, d.pts_bad, dl15, dl);
	return b == 1 ? -2 : rc < 0 || !have_first ? -1 : missing ? 1 : 0;
}
static void k144c_cliptest (void)
{
	const char *e = getenv ("SHEPHERD_K144_CLIPTEST");
	if (!e || !*e || !strcmp (e, "0"))
		return;
	char path [300];
	if (!strcmp (e, "1"))
		snprintf (path, sizeof path, "%s", K142_HAVE_CLIP ? K142_CLIP_PATH : K9_CLIP_PATH);
	else
		snprintf (path, sizeof path, DIR_ "/data/video/%s.shv", e);
	if (!g_k9_reserved) {
		LOG ("K144 CLIPTEST: NOT RUN -- the decoder library is not up in this start (the K9 / K142 lines above say why); SHEPHERD_K144_CLIPTEST=%s", e);
		return;
	}
	unsigned len = 0, need = 0;
	K8ShvHeader hh;
	memset (&hh, 0, sizeof hh);
	SceUID fd = file_size (path, &len) == 0 && len > K8SHV_HEADER_SIZE ? sceIoOpen (path, SCE_O_RDONLY, 0) : -1;
	if (fd >= 0 && sceIoRead (fd, &hh, sizeof hh) == (int) sizeof hh && hh.magic == K8SHV_MAGIC && hh.header_size == K8SHV_HEADER_SIZE && hh.frames && hh.frames <= 100000
	    && hh.index_off <= len && hh.es_off <= len && hh.es_bytes <= len - hh.es_off && hh.frames * 8u <= len - hh.index_off) {
		unsigned ix_end = hh.index_off + hh.frames * 8u, es_end = hh.es_off + hh.es_bytes;
		need = ix_end > es_end ? ix_end : es_end;
	}
	unsigned pitch = hh.width, pic_bytes = pitch * hh.height * 4u, f0 = shepgl_pool_kib (0, 0);
	unsigned char *clip = need ? shepgl_vram_alloc (need, 256) : NULL;
	void *out = clip ? shepgl_vram_alloc (pic_bytes, 256) : NULL;
	void *work = g_k143_work, *own_work = NULL;
	unsigned work_bytes = g_k143_work_bytes;
	if (out && !work) {   /* (no area held from boot in this start: one of the test's own, on a 1 MiB boundary) */
		K8Avc q;
		int nd = k8avc_prepare_ex (&q, hh.width, hh.height, 3, 1);
		if (nd > 0 && (own_work = shepgl_vram_alloc ((unsigned) nd, 1u << 20))) { work = own_work; work_bytes = (unsigned) nd; }
	}
	unsigned got = 0;
	if (clip && out && work && fd >= 0 && sceIoLseek (fd, 0, SCE_SEEK_SET) == 0)   /* (review fix, finding 7: never a read into a block the pool refused) */
		while (got < need) {
			int n = sceIoRead (fd, clip + got, need - got > 1048576u ? 1048576u : need - got);
			if (n <= 0) break;
			got += (unsigned) n;
		}
	if (fd >= 0) sceIoClose (fd);
	const char *bad = !need ? "the file is missing or not a clip" : !clip || !out || !work ? "no VRAM for the test (the clip, one picture, the work area)" : got != need ? "read short" : k8shv_check (clip, len);
	if (bad)
		LOG ("WARN K144 CLIPTEST: NOT RUN -- %s: %s", path, bad);
	else {
		static const K144cPat pats [] = {
			{ "1 steady 30/s",                          90u, 33333u, 1u,  0u,    0u,     0u, 0u },
			{ "2 60/s",                                150u, 16667u, 1u,  0u,    0u,     0u, 0u },
			{ "3 three at once, 20 groups/s (the fix)", 150u, 50000u, 3u,  0u,    0u,     0u, 0u },
			{ "4 30/s, 1 s idle, then 60/s",           150u, 33333u, 1u, 30u, 1000u, 16667u, 1u },
			{ "5 120/s",                               150u,  8333u, 1u,  0u,    0u,     0u, 0u },
			{ "6 30/s, 1 s idle, then back to back",   150u, 33333u, 1u, 30u, 1000u,     0u, 0u },
			{ "7 back to back, the whole clip",          0u,     0u, 0u,  0u,    0u,     0u, 0u },
			{ "8 steady 30/s again",                    90u, 33333u, 1u,  0u,    0u,     0u, 0u },
		};
		SceUID mk = sceIoOpen (K8_VIDEO_MARKER, SCE_O_WRONLY | SCE_O_CREAT | SCE_O_TRUNC, 0777);   /* kit #8's crash guard around the whole test */
		if (mk >= 0) { sceIoWrite (mk, "k144-cliptest", 13); sceIoClose (mk); }
		k9_pad_free ("the K144 decoder test's sceAvcdecCreateDecoder");
		LOG ("K144 CLIPTEST: %s (%u frames at %u/%u, %ux%u, %u KiB), the work area %u KiB at %p (%s), one picture at %p; %u rhythms, each on a decoder made new; nothing is shown "
		     "(SHEPHERD_K144_CLIPTEST=%s, a test step)", path, hh.frames, hh.rate_num, hh.rate_den, hh.width, hh.height, need / 1024u, work_bytes / 1024u, work,
		     own_work ? "the test's own" : "the scene clip's, held from boot", out, (unsigned) (sizeof pats / sizeof pats [0]), e);
		unsigned stalls = 0, fails = 0, oks = 0;
		int hung = 0;
		SceUInt64 t0 = sceKernelGetProcessTimeWide ();
		for (unsigned k = 0; k < sizeof pats / sizeof pats [0]; k++) {
			int v = k144c_cliptest_one (&pats [k], clip, work, work_bytes, out, pitch);
			if (v == -2) { hung = 1; break; }
			if (v > 0) stalls++; else if (v < 0) fails++; else oks++;
		}
		sceIoRemove (K8_VIDEO_MARKER);
		if (hung) {   /* (review fix, finding 2) a delete that did not come back: everything it may still use is left to its thread, kit #9's contract */
			g_k9_hung = 1;
			if (work == g_k143_work) { g_k143_work = NULL; g_k143_work_bytes = 0; }   /* (the held area is that call's now: never freed, never used again) */
			g_k9_reserved = 0; g_k142_pending = 0;   /* (the reserved library is the one the call is using: never ended) */
			LOG ("WARN K144 CLIPTEST stopped after %.1f s: a decoder's delete did not come back (the line above) -- that decoder, the library, the work area, the clip and the picture (%u KiB "
			     "of VRAM) are left to its thread; no real video in this start (every clip drawn black, kit #7); the next start is normal. %u rhythm(s) had given every picture, %u STALLED",
			     (double) (sceKernelGetProcessTimeWide () - t0) / 1e6, (need + pic_bytes) / 1024u, oks, stalls);
			return;
		}
		LOG ("K144 CLIPTEST done in %.1f s: %u rhythm(s) gave every picture, %u STALLED, %u had no decoder / were refused (the lines above; rhythm 8 after a stall = a decoder made new "
		     "works again, the restart's ground)", (double) (sceKernelGetProcessTimeWide () - t0) / 1e6, oks, stalls, fails);
	}
	if (own_work) shepgl_vram_free (own_work);
	if (out) shepgl_vram_free (out);
	if (clip) shepgl_vram_free (clip);
	LOG ("K144 CLIPTEST: its VRAM is given back (pool free %u KiB before the test, %u now)", f0, shepgl_pool_kib (0, 0));
}
#endif
