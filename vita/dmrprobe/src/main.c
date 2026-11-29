/*
 * Shepherd DMR probe (SHPP00008, kit 14.2 track gpu; vita/notes/kit14-2-gpu.md, vita/dmrprobe/README.md).
 *
 * The question: can an app at the play apps' budget (ATTRIBUTE2=12 in param.sfo, ~365 MiB of main memory) get more main memory from
 * the third-party DMR kernel plugin ("Download more RAM", GrapheneCt, v1.00 2026-11-05), which lets an app call
 * sceAppMgrGrowMemory(size, killMiniApps)? Its README caps main memory at 381 MiB: at most ~16 MiB more for us, maybe 0, no video memory.
 * And does the system still work afterwards (the PS button, the quick menu, a screenshot)?
 *
 * Built like the play apps: ATTRIBUTE2=12, and the grow is the first thing main() does with memory (before anything is sized from the
 * free memory -- in the play apps that is the partition that sizes the shared pool / the Mono arena). The probe's own newlib heap is a
 * small fixed block; every grant is checked as its own memblock: allocated, filled with a pattern, read back.
 *
 * Steps (one line each in RESULT lines at the end; CASE lines as they run, so a crash keeps them):
 *   1. the real firmware (SceVshBridge; HENkaku spoofs the reported one): DMR patches SceAppMgr at one offset that is right on 3.65 only, so
 *      on anything else the probe never calls the grow (RESULT ... grow=not_called reason=firmware);
 *   2. DMR present? (the plugin-check library, libs/plugincheck from the probes repo: ur0:/ux0:tai/config.txt read-only, the module name
 *      read from DMR.skprx, the kernel module search): absent = the normal path, no grow call ("DMR absent" -- the OFF arm);
 *   3. present on 3.65: grow +1, +4, +8, +16, +32 MiB with killMiniApps 0, then the same with 1; after each call the free main memory and
 *      the largest block that can be allocated (1 MiB steps) are read again; what came in is allocated, filled and read back, and kept;
 *   4. with the grants still held: the owner presses the PS button (the probe sees the suspension in RTC minus process time), opens and
 *      closes the quick menu (X = it opened, O = it did not), takes a screenshot with PS + START (X / O; the probe also counts the files in
 *      ux0:picture/SCREENSHOT, read only);
 *   5. everything freed; the RESULT lines; the last line PASS (the probe ran: the answer is the RESULT answer line) or FAIL <reason>.
 * The unit of sceAppMgrGrowMemory's size is not in any header here: the first call asks 1 MiB in bytes; if nothing came in (whatever the
 * return code says: an API that counts in MiB may refuse 1,048,576, clamp it, or wrap it to 0 with size << 20 and report success), one
 * call asks "1" (MiB units); while the unit is still unknown, every later step that brings nothing in bytes is asked once more in MiB.
 * The first call that brings memory in decides the unit, from the measured memory (RESULT unit=bytes / MiB; unclear = the 1 MiB ask brought
 * less than half or more than twice that; unknown = nothing ever came in, so "granted 0" does not tell the unit apart).
 * Writes only ux0:data/shepherd-probes/dmr-probe.txt (+ .prev). Never writes a config file, never loads or ships the plugin.
 */
#include <psp2/appmgr.h>
#include <psp2/ctrl.h>
#include <psp2/io/dirent.h>
#include <psp2/io/fcntl.h>
#include <psp2/io/stat.h>
#include <psp2/kernel/modulemgr.h>
#include <psp2/kernel/processmgr.h>
#include <psp2/kernel/sysmem.h>
#include <psp2/kernel/threadmgr.h>
#include <psp2/power.h>
#include <psp2/rtc.h>
#include <psp2/vshbridge.h>
#include <psp2/sysmodule.h>
#include <psp2/notificationutil.h>
#include <stdarg.h>
#include <strings.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include "debugScreen.h"
#include "plugincheck.h"

#define PROBE_NAME "dmr-probe"
#define PROBE_VERSION "1.1"
#define LOG_DIR "ux0:data/shepherd-probes"
#define LOG_PATH LOG_DIR "/dmr-probe.txt"
#define LOG_PREV LOG_DIR "/dmr-probe.txt.prev"
#define MiB (1024u * 1024u)
#ifndef DMRPROBE_BUILD
#define DMRPROBE_BUILD "dev"
#endif

/* the probe's own heap: small and fixed (the play apps size theirs before main too; the grants are memblocks) */
__attribute__((used)) unsigned int _newlib_heap_size_user = 8u * 1024u * 1024u;

/* SceAppMgr NID 0x842FCE8C (vita-headers db 3.60: the KERNEL module SceAppMgr's system-call library SceAppMgr 0x8AF17416; libSceAppMgr_stub);
 * not declared in the vitasdk headers. DMR's README documents the call as sceAppMgrGrowMemory(size, killMiniApps). Imported statically -- DMR's
 * documented form. (The first kit 15 build looked it up at run time with taiGetModuleExportFunc; taiHEN's user-mode lookup searches only the
 * calling process's own modules, and SceAppMgr is a kernel module, so it could never be found: the review's finding 1.) */
int sceAppMgrGrowMemory(unsigned int size, int killMiniApps);

static pc_report g_rep;   /* ~120 KiB: static */

/* ------------------------------------------------------------------ log: one open / append / close per line */
static int g_screen;
static void log_line(const char *line)
{
	SceUID fd = sceIoOpen(LOG_PATH, SCE_O_WRONLY | SCE_O_CREAT | SCE_O_APPEND, 0777);
	if (fd >= 0) { sceIoWrite(fd, line, strlen(line)); sceIoWrite(fd, "\n", 1); sceIoClose(fd); }
	if (g_screen) { psvDebugScreenPuts(line); psvDebugScreenPuts("\n"); }
}
static void LOG(const char *fmt, ...) __attribute__((format(printf, 1, 2)));
static void LOG(const char *fmt, ...)
{
	char b[1024];
	va_list ap;
	va_start(ap, fmt);
	vsnprintf(b, sizeof b, fmt, ap);
	va_end(ap);
	log_line(b);
}
static void SAY(const char *fmt, ...) __attribute__((format(printf, 1, 2)));
static void SAY(const char *fmt, ...)   /* screen only: what the owner does now */
{
	char b[512];
	va_list ap;
	va_start(ap, fmt);
	vsnprintf(b, sizeof b, fmt, ap);
	va_end(ap);
	if (g_screen) { psvDebugScreenPuts(b); psvDebugScreenPuts("\n"); }
}
static void log_open(void)
{
	sceIoMkdir("ux0:data", 0777);
	sceIoMkdir(LOG_DIR, 0777);
	sceIoRemove(LOG_PREV);
	sceIoRename(LOG_PATH, LOG_PREV);
	SceUID fd = sceIoOpen(LOG_PATH, SCE_O_WRONLY | SCE_O_CREAT | SCE_O_TRUNC, 0777);
	if (fd >= 0) sceIoClose(fd);
}

/* ------------------------------------------------------------------ time, buttons */
static uint64_t now_us(void) { return sceKernelGetProcessTimeWide(); }
/* RTC minus process time: grows by the length of every suspension (process time stops while the app is suspended; playbook) */
static int64_t susp_us(void)
{
	SceRtcTick t;
	if (sceRtcGetCurrentTick(&t) < 0) return 0;
	return (int64_t)t.tick - (int64_t)sceKernelGetProcessTimeWide();
}
static unsigned buttons(void)
{
	SceCtrlData p;
	memset(&p, 0, sizeof p);
	sceCtrlPeekBufferPositive(0, &p, 1);
	return p.buttons;
}
/* waits for X (1) or O (0), released first; timeout -> -1 */
static int ask_xo(int seconds)
{
	uint64_t end = now_us() + (uint64_t)seconds * 1000000u;
	while (buttons() & (SCE_CTRL_CROSS | SCE_CTRL_CIRCLE)) sceKernelDelayThread(16000);
	while (now_us() < end) {
		unsigned b = buttons();
		if (b & SCE_CTRL_CROSS) return 1;
		if (b & SCE_CTRL_CIRCLE) return 0;
		sceKernelDelayThread(16000);
	}
	return -1;
}

/* ------------------------------------------------------------------ memory */
static unsigned free_user(void)
{
	SceKernelFreeMemorySizeInfo fi;
	memset(&fi, 0, sizeof fi);
	fi.size = sizeof fi;
	if (sceKernelGetFreeMemorySize(&fi) < 0) return 0;
	return (unsigned)fi.size_user;
}
static void free_all(unsigned *user, unsigned *cdram, unsigned *phycont)
{
	SceKernelFreeMemorySizeInfo fi;
	memset(&fi, 0, sizeof fi);
	fi.size = sizeof fi;
	sceKernelGetFreeMemorySize(&fi);
	*user = (unsigned)fi.size_user; *cdram = (unsigned)fi.size_cdram; *phycont = (unsigned)fi.size_phycont;
}
/* the largest USER_RW block that can be allocated now, in MiB (binary search, each try allocated and freed at once) */
static unsigned largest_mib(void)
{
	unsigned lo = 0, hi = free_user() / MiB + 1;
	while (lo < hi) {
		unsigned mid = (lo + hi + 1) / 2;
		SceUID b = sceKernelAllocMemBlock("dmrprobe-try", SCE_KERNEL_MEMBLOCK_TYPE_USER_RW, mid * MiB, NULL);
		if (b >= 0) { sceKernelFreeMemBlock(b); lo = mid; } else hi = mid - 1;
	}
	return lo;
}
#define MAX_GRANTS 16
static SceUID g_grant[MAX_GRANTS];
static int g_ngrant;
static unsigned long long g_held;
/* a grant of n bytes (4 KiB steps): allocated as its own block, filled (xorshift words), read back; kept until the end. 1 = ok, 0 = the
 * read back differs, -1 = no block of that size, -2 = nothing to check */
static int fill_check(unsigned n, unsigned seed, unsigned *bad)
{
	*bad = 0;
	n &= ~0xFFFu;
	if (n == 0) return -2;
	if (g_ngrant >= MAX_GRANTS) return -1;
	SceUID b = sceKernelAllocMemBlock("dmrprobe-grant", SCE_KERNEL_MEMBLOCK_TYPE_USER_RW, n, NULL);
	if (b < 0) return -1;
	uint32_t *p = NULL;
	sceKernelGetMemBlockBase(b, (void **)&p);
	uint32_t s = seed | 1;
	for (unsigned i = 0; i < n / 4; i++) { s ^= s << 13; s ^= s >> 17; s ^= s << 5; p[i] = s; }
	s = seed | 1;
	for (unsigned i = 0; i < n / 4; i++) { s ^= s << 13; s ^= s >> 17; s ^= s << 5; if (p[i] != s) (*bad)++; }
	g_grant[g_ngrant++] = b;
	g_held += n;
	return *bad ? 0 : 1;
}
static void free_grants(void)
{
	for (int i = 0; i < g_ngrant; i++) sceKernelFreeMemBlock(g_grant[i]);
	g_ngrant = 0;
	g_held = 0;
}

/* ------------------------------------------------------------------ the screenshot folder (read only): files, one level of folders */
static int count_dir(const char *dir, int depth)
{
	SceUID d = sceIoDopen(dir);
	if (d < 0) return -1;
	int n = 0;
	SceIoDirent e;
	memset(&e, 0, sizeof e);
	while (sceIoDread(d, &e) > 0) {
		if (SCE_S_ISDIR(e.d_stat.st_mode)) {
			if (depth > 0) { char sub[300]; snprintf(sub, sizeof sub, "%s/%s", dir, e.d_name); int k = count_dir(sub, depth - 1); if (k > 0) n += k; }
		} else n++;
		memset(&e, 0, sizeof e);
	}
	sceIoDclose(d);
	return n;
}

/* ------------------------------------------------------------------ the grow */
typedef struct { int kill; unsigned asked_mib, arg; int rc; double ms; unsigned free_before, free_after, lb_before, lb_after; long long got; int fill; unsigned bad; } growres;
#define MAX_RES 24   /* the first call + the "1" call + 10 steps + a MiB retry for each step while the unit is unknown */
static growres g_res[MAX_RES];
static int g_nres;
static int g_unit_mib = 0;   /* 0 = the size in bytes, 1 = in MiB */
static int g_unit = 0;       /* 0 = unknown (nothing came in yet), 1 = bytes, 2 = MiB, 3 = unclear (the 1 MiB ask brought < 1/2 or > 2 MiB) */
static const char *unit_name(void) { return g_unit == 1 ? "bytes" : g_unit == 2 ? "MiB" : g_unit == 3 ? "unclear" : "unknown"; }
static growres *grow(int kill, unsigned asked_mib, unsigned arg, const char *note)
{
	growres *r = &g_res[g_nres < MAX_RES ? g_nres++ : MAX_RES - 1];
	memset(r, 0, sizeof *r);
	r->kill = kill; r->asked_mib = asked_mib; r->arg = arg;
	r->free_before = free_user(); r->lb_before = largest_mib();
	uint64_t t0 = now_us();
	r->rc = sceAppMgrGrowMemory(arg, kill);
	r->ms = (now_us() - t0) / 1000.0;
	r->free_after = free_user(); r->lb_after = largest_mib();
	r->got = (long long)r->free_after - (long long)r->free_before;
	r->fill = r->got > 0 ? fill_check((unsigned)r->got, 0xD3A0u + (unsigned)g_nres, &r->bad) : -2;
	LOG("CASE grow kill=%d asked_mib=%u arg=%u (%s) rc=0x%08X ms=%.1f free_user_kib %u -> %u (%+lld KiB) largest_mib %u -> %u fill=%s%s held_mib=%.1f",
	    kill, asked_mib, arg, note, (unsigned)r->rc, r->ms, r->free_before / 1024, r->free_after / 1024, r->got / 1024, r->lb_before, r->lb_after,
	    r->fill == 1 ? "ok" : r->fill == 0 ? "BAD" : r->fill == -1 ? "no_block" : "none", r->fill == 0 ? " (read back differs)" : "", (double)g_held / MiB);
	return r;
}

/* ------------------------------------------------------------------ kit 15: the steps, the sums per killMiniApps, the shell checks */
/* one kill value's steps (+1 .. +32 MiB): skip_first = the +1 MiB step was the unit call already (bytes) */
static int grow_steps(int kill, const unsigned *steps, int skip_first)
{
	int called = 0;
	for (int s = 0; s < 5; s++) {
		if (s == 0 && skip_first) continue;
		growres *x = grow(kill, steps[s], g_unit_mib ? steps[s] : steps[s] * MiB, kill ? "killMiniApps 1" : "killMiniApps 0");
		called++;
		if (g_unit == 0 && x->got > 0) g_unit = 1;   /* (the size in bytes brought memory: bytes) */
		else if (g_unit == 0 && !g_unit_mib) {       /* (nothing in bytes, unit still unknown: the same step as MiB units) */
			growres *y = grow(kill, steps[s], steps[s], kill ? "killMiniApps 1, the size as MiB units" : "killMiniApps 0, the size as MiB units");
			called++;
			if (y->got >= (long long)MiB / 2) { g_unit_mib = 1; g_unit = 2; LOG("CASE unit size_in=MiB (decided at the %u MiB step)", steps[s]); }
		}
	}
	return called;
}
static long long granted(int kill) { long long t = 0; for (int i = 0; i < g_nres; i++) if (g_res[i].kill == kill && g_res[i].got > 0) t += g_res[i].got; return t; }
static int fill_bad_of(int kill) { int n = 0; for (int i = 0; i < g_nres; i++) if (g_res[i].kill == kill && g_res[i].fill == 0) n++; return n; }

typedef struct { int ps_back; double gap_s; int qm, ss, shots0, shots1, music, note, note_rc; } shell;
/* the owner's three answers (X yes / O no / START none was playing); -1 = no answer */
static int ask_xo_start(int seconds)
{
	uint64_t end = now_us() + (uint64_t)seconds * 1000000u;
	while (buttons() & (SCE_CTRL_CROSS | SCE_CTRL_CIRCLE | SCE_CTRL_START)) sceKernelDelayThread(16000);
	while (now_us() < end) {
		unsigned b = buttons();
		if (b & SCE_CTRL_CROSS) return 1;
		if (b & SCE_CTRL_CIRCLE) return 0;
		if (b & SCE_CTRL_START) return 2;
		sceKernelDelayThread(16000);
	}
	return -1;
}
/* a notification from the probe (SceNotificationUtil; text buffer 0x410 bytes): 0 = sent */
static int send_note(const char *msg)
{
	static int loaded = 0;
	if (!loaded) { int r = sceSysmoduleLoadModule(SCE_SYSMODULE_NOTIFICATION_UTIL); loaded = r >= 0 ? 1 : -1; if (r < 0) return r; }
	if (loaded < 0) return -1;
	static SceWChar16 w[0x410 / 2];
	memset(w, 0, sizeof w);
	for (unsigned i = 0; msg[i] && i < sizeof w / 2 - 1; i++) w[i] = (SceWChar16)(unsigned char)msg[i];
	return sceNotificationUtilSendNotification(w);
}
/* the checks with the memory held: full = the PS button and the screenshot too (the first round); the music and the notification always */
static void shell_checks(shell *s, int full, const char *what)
{
	memset(s, 0, sizeof *s);
	s->qm = s->ss = s->music = s->note = -2;
	if (full) {
		int64_t s0 = susp_us();
		SAY(" ");
		SAY("NOW (%s): press the PS button once. When the home screen shows, tap this probe to come back.", what);
		SAY("(waiting up to 3 minutes)");
		uint64_t end = now_us() + 180u * 1000000u;
		while (now_us() < end) {
			int64_t g = susp_us() - s0;
			if (g > 1500000) { s->ps_back = 1; s->gap_s = g / 1e6; break; }
			sceKernelDelayThread(50000);
		}
		LOG("CASE ps_button (%s) suspended_and_back=%s gap_s=%.1f (RTC minus process time)", what, s->ps_back ? "yes" : "NOT_SEEN", s->gap_s);
	}
	SAY(" ");
	SAY("NOW: hold the PS button to open the quick menu, then close it.");
	SAY("Then press X if the quick menu opened, O if it did not.");
	s->qm = ask_xo(180);
	LOG("CASE quick_menu (%s) opened=%s (the owner: X = yes, O = no)", what, s->qm == 1 ? "yes" : s->qm == 0 ? "NO" : "no_answer");
	SAY(" ");
	SAY("NOW: is the music you started in the Music app still playing?");
	SAY("X = yes, O = no (it stopped), START = no music was playing.");
	s->music = ask_xo_start(180);
	LOG("CASE background_music (%s) playing=%s (the owner)", what, s->music == 1 ? "yes" : s->music == 0 ? "STOPPED" : s->music == 2 ? "none_was_playing" : "no_answer");
	s->note_rc = send_note("Shepherd DMR probe: a test notification (press X on the probe if you see this)");
	LOG("CASE notification (%s) sent rc=0x%08X", what, (unsigned)s->note_rc);
	SAY(" ");
	SAY("NOW: the probe sent a notification. Press X if it appeared (top right), O if not.");
	s->note = ask_xo(120);
	LOG("CASE notification (%s) seen=%s (the owner)", what, s->note == 1 ? "yes" : s->note == 0 ? "NO" : "no_answer");
	if (full) {
		s->shots0 = count_dir("ux0:picture/SCREENSHOT", 1);
		SAY(" ");
		SAY("NOW: press PS + START together to take a screenshot.");
		SAY("Then press X if the screenshot was taken, O if not.");
		s->ss = ask_xo(180);
		sceKernelDelayThread(1000000);
		s->shots1 = count_dir("ux0:picture/SCREENSHOT", 1);
		LOG("CASE screenshot (%s) taken=%s (the owner) files_in_ux0:picture/SCREENSHOT %d -> %d", what, s->ss == 1 ? "yes" : s->ss == 0 ? "NO" : "no_answer", s->shots0, s->shots1);
	}
}
static const char *shell_word(const shell *s)
{
	int ok = s->qm == 1 && (s->music == 1 || s->music == 2) && s->note == 1 && (s->ss == -2 || s->ss == 1) && (s->ss == -2 || s->ps_back);
	return ok ? "ok" : "CHECK";
}
static void shell_line(const char *tag, const shell *s)
{
	LOG("RESULT shell %s ps_button=%s quick_menu=%s music=%s notification=%s (rc 0x%08X) screenshot=%s", tag, s->ss == -2 ? "not_asked" : s->ps_back ? "ok" : "not_seen",
	    s->qm == 1 ? "ok" : s->qm == 0 ? "NO" : "no_answer", s->music == 1 ? "playing" : s->music == 0 ? "STOPPED" : s->music == 2 ? "none_was_playing" : "no_answer",
	    s->note == 1 ? "seen" : s->note == 0 ? "NOT_SEEN" : "no_answer", (unsigned)s->note_rc, s->ss == -2 ? "not_asked" : s->ss == 1 ? "ok" : s->ss == 0 ? "NO" : "no_answer");
}

/* ------------------------------------------------------------------ main */
int main(void)
{
	scePowerSetArmClockFrequency(444); scePowerSetBusClockFrequency(222);
	scePowerSetGpuClockFrequency(222); scePowerSetGpuXbarClockFrequency(166);
	g_screen = psvDebugScreenInit() >= 0;
	log_open();
	sceCtrlSetSamplingMode(SCE_CTRL_MODE_DIGITAL);
	LOG("PROBE %s", PROBE_NAME);
	LOG("VERSION %s (kit 15 fixes, rebuilt from kit 14.2 gpu's: DMR, sceAppMgrGrowMemory at the play apps' budget, ATTRIBUTE2=12; killMiniApps 0 first, with the shell, music and notification checks; killMiniApps 1 only on X)", PROBE_VERSION);
	LOG("TITLE_ID SHPP00008");
	LOG("BUILD %s", DMRPROBE_BUILD);
	LOG("CLOCKS arm=%d bus=%d gpu=%d xbar=%d MHz", scePowerGetArmClockFrequency(), scePowerGetBusClockFrequency(), scePowerGetGpuClockFrequency(), scePowerGetGpuXbarClockFrequency());
	/* 0. memory at start, before anything (the grow comes before any sizing, as it would in the play apps' start) */
	unsigned fu0, fc0, fp0;
	free_all(&fu0, &fc0, &fp0);
	unsigned lb0 = largest_mib();
	LOG("CASE start free_user_kib=%u free_cdram_kib=%u free_phycont_kib=%u largest_mib=%u (newlib heap %u MiB fixed, taken before main)", fu0 / 1024, fc0 / 1024, fp0 / 1024, lb0, _newlib_heap_size_user / MiB);

	/* 1. the real firmware */
	SceKernelFwInfo real;
	memset(&real, 0, sizeof real);
	real.size = sizeof real;
	int fw_rc = _vshSblGetSystemSwVersion(&real);
	SceKernelSystemSwVersion rep;
	memset(&rep, 0, sizeof rep);
	rep.size = sizeof rep;
	int rep_rc = sceKernelGetSystemSwVersion(&rep);
	unsigned fw = fw_rc >= 0 ? (unsigned)real.version : 0;
	int fw365 = fw_rc >= 0 && (fw >> 16) == 0x0365;
	LOG("CASE firmware real=0x%08X (rc 0x%08X) reported=0x%08X (rc 0x%08X) 3.65=%s", fw, (unsigned)fw_rc, (unsigned)rep.version, (unsigned)rep_rc, fw365 ? "yes" : "NO");

	/* 2. DMR: the plugin-check library (read only) */
	int pcr = pc_check(&g_rep, NULL, PC_CHECK_SCAN_DIRS);
	int listed = 0, loaded = 0, file = 0, any_entry = -1;
	char modname[PC_MAX_MODNAME] = "", where[PC_MAX_PATH] = "", section[PC_MAX_SECTION_NAME] = "";
	for (int i = 0; i < g_rep.entry_count; i++) {
		const pc_entry *e = &g_rep.entries[i];
		const char *base = strrchr(e->path, '/');
		base = base ? base + 1 : strchr(e->path, ':') ? strchr(e->path, ':') + 1 : e->path;
		if (strcasecmp(base, "DMR.skprx") != 0) continue;
		if (e->cfg != g_rep.effective_cfg) continue;
		any_entry = i;
		listed |= e->loads_kernel;
		file |= e->file_present == PC_YES;
		if (e->loaded == PC_YES) loaded = 1;
		if (e->module_name[0]) snprintf(modname, sizeof modname, "%s", e->module_name);
		snprintf(where, sizeof where, "%s", e->path);
		snprintf(section, sizeof section, "%s", e->section);
	}
	/* a search by the plugin's likely module name too (when the file's name could not be read, or it is not listed) */
	pc_ops ops;
	pc_default_ops(&ops);
	int search_dmr = ops.kernel_module_search ? ops.kernel_module_search(ops.ctx, modname[0] ? modname : "DMR") : -1;
	if (search_dmr >= 0 && g_rep.search_usable == PC_YES) loaded = 1;
	int unlisted_file = 0;
	for (int i = 0; i < g_rep.dir_note_count; i++) if (strcasecmp(g_rep.dir_notes[i].name, "DMR.skprx") == 0) unlisted_file = 1;
	LOG("CASE dmr config_read=%d effective_cfg=%s listed_under_kernel=%s file=%s module=%s loaded=%s search=0x%08X (module search usable=%s) entry=%s section=%s unlisted_file_in_tai=%s",
	    pcr, g_rep.effective_cfg == PC_CFG_UX0 ? "ux0" : g_rep.effective_cfg == PC_CFG_UR0 ? "ur0" : "none", listed ? "yes" : "no", file ? "yes" : "no", modname[0] ? modname : "?",
	    loaded ? "YES" : "no", (unsigned)search_dmr, pc_tri_name(g_rep.search_usable), any_entry >= 0 ? where : "-", any_entry >= 0 ? section : "-", unlisted_file ? "yes" : "no");

	int present = loaded;
	const char *arm = present ? "ON" : "OFF";
	/* the grow is imported statically (DMR's documented form; the app started, so the loader bound it): no lookup, nothing to find */
	LOG("CASE import sceAppMgrGrowMemory (SceAppMgr's system-call library 0x8AF17416, NID 0x842FCE8C): imported statically (DMR's documented form)");
	const char *why_not = !present ? (listed ? "DMR listed but not running (reboot after the install?)" : "DMR absent") : !fw365 ? "the real firmware is not 3.65 (DMR's patch offset is for 3.65 only)" : NULL;
	static const unsigned steps[5] = { 1, 4, 8, 16, 32 };
	int grows_called = 0;
	if (why_not) {
		LOG("CASE grow not_called reason=\"%s\": the normal path (no sceAppMgrGrowMemory call)", why_not);
		SAY("%s: no grow call (the normal path).", why_not);
	} else {
		/* 3a. the grows with killMiniApps 0 (the Vita's background features kept -- the only kind the owner allows in the play apps): the unit
		 * first (1 MiB in bytes; if NOTHING came in -- whatever rc says -- "1" as MiB) */
		SAY("DMR is running on 3.65: growing main memory now (killMiniApps 0: background features kept)...");
		growres *r = grow(0, 1, MiB, "1 MiB in bytes");
		grows_called++;
		if (r->got > 0) g_unit = r->got >= (long long)MiB / 2 && r->got <= 2LL * MiB ? 1 : 3;
		else {
			growres *u = grow(0, 1, 1, "the size as MiB units: 1");
			grows_called++;
			if (u->got >= (long long)MiB / 2) { g_unit_mib = 1; g_unit = 2; }
			else if (u->got > 0) g_unit = 3;
		}
		LOG("CASE unit size_in=%s (the first calls' measured memory: 1 MiB in bytes brought %lld KiB%s)", unit_name(), r->got / 1024,
		    g_unit == 0 ? ", \"1\" brought nothing either: still unknown, each step that brings nothing is asked once more in MiB" : "");
		grows_called += grow_steps(0, steps, r->rc >= 0 && !g_unit_mib);
	}
	long long got0 = granted(0); int bad0 = fill_bad_of(0);
	unsigned fu1 = free_user(), lb1 = largest_mib();
	LOG("CASE after_grows killMiniApps=0 free_user_kib=%u largest_mib=%u held_by_the_probe_mib=%.1f (start: free %u KiB, largest %u MiB)", fu1 / 1024, lb1, (double)g_held / MiB, fu0 / 1024, lb0);

	/* 4a. the system with the killMiniApps-0 grants held (the OFF arm: the control): PS button, quick menu, screenshot, music, a notification */
	shell sh0, sh1;
	memset(&sh1, 0, sizeof sh1);
	shell_checks(&sh0, 1, present ? "with the killMiniApps-0 memory held" : "the control: no grow");

	/* 3b + 4b. killMiniApps 1 (may close the shell's background features): only on the owner's X, after the checks above */
	int kill1_run = 0;
	if (!why_not) {
		SAY(" ");
		SAY("NEXT (optional): grow with killMiniApps 1. It may close the Vita's background features (music, notifications) for now.");
		SAY("Press X to try it, O to skip it.");
		int k1 = ask_xo(180);
		LOG("CASE kill1 asked=%s", k1 == 1 ? "yes (X)" : k1 == 0 ? "skipped (O)" : "no_answer (skipped)");
		if (k1 == 1) {
			kill1_run = 1;
			grows_called += grow_steps(1, steps, 0);
			unsigned fu2 = free_user(), lb2 = largest_mib();
			LOG("CASE after_grows killMiniApps=1 free_user_kib=%u largest_mib=%u held_by_the_probe_mib=%.1f", fu2 / 1024, lb2, (double)g_held / MiB);
			shell_checks(&sh1, 0, "with the killMiniApps-1 memory held");
		}
	}
	long long got1 = granted(1); int bad1 = fill_bad_of(1);
	int grows_ok = 0;
	for (int i = 0; i < g_nres; i++) if (g_res[i].rc >= 0) grows_ok++;

	/* 5. the summary */
	unsigned fu_held = free_user();
	free_grants();
	unsigned fu3 = free_user();
	LOG("CASE end free_user_kib=%u (everything the probe held is freed; %u KiB free while held)", fu3 / 1024, fu_held / 1024);
	LOG("RESULT answer arm=%s dmr=%s firmware_3.65=%s import=%s grows_called=%d grows_ok=%d kill0_granted_mib=%.1f kill0_fill=%s kill0_shell=%s kill1=%s kill1_granted_mib=%.1f kill1_fill=%s kill1_shell=%s unit=%s",
	    arm, present ? "running" : listed ? "listed_not_running" : "absent", fw365 ? "yes" : "NO", "static", grows_called, grows_ok,
	    (double)got0 / MiB, grows_called == 0 ? "not_run" : bad0 ? "BAD" : got0 > 0 ? "ok" : "nothing_granted", shell_word(&sh0),
	    kill1_run ? "run" : why_not ? "not_run" : "skipped", (double)got1 / MiB, !kill1_run ? "not_run" : bad1 ? "BAD" : got1 > 0 ? "ok" : "nothing_granted", kill1_run ? shell_word(&sh1) : "not_run",
	    grows_called ? unit_name() : "not_called");
	shell_line("kill0", &sh0);
	if (kill1_run) shell_line("kill1", &sh1);
	LOG("RESULT memory start_free_mib=%.1f start_largest_mib=%u after_kill0_free_mib=%.1f after_kill0_largest_mib=%u kill0_held_mib=%.1f kill1_held_mib=%.1f (the play apps' budget today: ~365 MiB with ATTRIBUTE2=12; DMR's cap: 381)",
	    fu0 / (double)MiB, lb0, fu1 / (double)MiB, lb1, (double)got0 / MiB, (double)got1 / MiB);
	for (int i = 0; i < g_nres; i++) {
		growres *r = &g_res[i];
		LOG("RESULT grow kill=%d asked_mib=%u arg=%u rc=0x%08X granted_kib=%lld largest_mib=%u->%u fill=%s ms=%.1f", r->kill, r->asked_mib, r->arg, (unsigned)r->rc, r->got / 1024,
		    r->lb_before, r->lb_after, r->fill == 1 ? "ok" : r->fill == 0 ? "BAD" : r->fill == -1 ? "no_block" : "none", r->ms);
	}
	LOG("RESULT dmr listed=%s file=%s module=%s loaded=%s unit=%s (a play app's SHEPHERD_K15_DMR_MODULE / _UNIT come from this line)", listed ? "yes" : "no", file ? "yes" : "no",
	    modname[0] ? modname : "?", present ? "yes" : "no", grows_called ? unit_name() : "not_called");
	LOG("CLOCKS_END arm=%d bus=%d gpu=%d xbar=%d MHz", scePowerGetArmClockFrequency(), scePowerGetBusClockFrequency(), scePowerGetGpuClockFrequency(), scePowerGetGpuXbarClockFrequency());
	LOG("%s", bad0 || bad1 ? "FAIL a granted block read back wrong (see the CASE grow lines)" : "PASS");
	SAY(" ");
	SAY("Done: %s. The log is ux0:data/shepherd-probes/dmr-probe.txt. Closing in 15 s (or press START).", present ? "DMR ON arm" : "DMR OFF arm");
	uint64_t end = now_us() + 15u * 1000000u;
	while (now_us() < end && !(buttons() & SCE_CTRL_START)) sceKernelDelayThread(50000);
	sceKernelExitProcess(0);
	return 0;
}
