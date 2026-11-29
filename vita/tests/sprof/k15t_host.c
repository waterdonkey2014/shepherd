/* kit 15 tools (vita/notes/kit15-tools.md): the Mac proof of the Vita sampling profiler -- the SAME sampler source the eboots compile
 * (vita/shepherd/k15_sprof.inc.c, included below) run on Microsoft's osx-arm64 Mono (the v6 publish's libcoreclr.dylib: Mono 8.0.29, full
 * cooperative suspend as on the Vita: MONO_THREADS_SUSPEND=coop) against a workload whose time split it measures itself (K15T.cs).
 *   build + run: vita/tests/sprof/run.sh (interpreter only, as the Vita's game code; and the JIT, for compiled frames)
 * This host supplies what host.c supplies on the Vita: the log, the clocks, the GC state (a Mono profiler's GC events), the frame (none:
 * 0), the target's kernel state (mach thread_info: waiting or running), the output file, and the runtime's thread-state reader (the Vita
 * runtime links mono_thread_info_current_state; Microsoft's dylib keeps it hidden, so it is read here from MonoThreadInfo's thread_state
 * at the offset the fork's mono-threads.h gives (node 16 B, small_id, native_handle), checked on the sampler thread's own record first). */
#include <dirent.h>
#include <mach/mach.h>
#include <pthread.h>
#include <stdarg.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>
#include <unistd.h>
#include <mono/jit/jit.h>
#include <mono/jit/mono-private-unstable.h>
#include <mono/metadata/appdomain.h>
#include <mono/metadata/assembly.h>
#include <mono/metadata/class.h>
#include <mono/metadata/object.h>
#include <mono/metadata/profiler.h>
#include <mono/utils/mono-publib.h>

static FILE *g_log, *g_out;
static char g_dir [1024];
#define K15S_LOG(...) do { fprintf (g_log, __VA_ARGS__); fputc ('\n', g_log); fflush (g_log); } while (0)
static unsigned long long k15s_now_us (void) { struct timespec ts; clock_gettime (CLOCK_MONOTONIC, &ts); return (unsigned long long) ts.tv_sec * 1000000u + (unsigned long long) ts.tv_nsec / 1000u; }
static volatile int g_gc_stopped; static volatile unsigned g_gc_count;
static int k15s_gc_stopped (void) { return g_gc_stopped; }
static unsigned k15s_gc_count (void) { return g_gc_count; }
static int k15s_frame (void) { return 0; }
static pthread_t g_main;
static int k15s_target_waiting (void)
{
	thread_basic_info_data_t bi;
	mach_msg_type_number_t n = THREAD_BASIC_INFO_COUNT;
	if (thread_info (pthread_mach_thread_np (g_main), THREAD_BASIC_INFO, (thread_info_t) &bi, &n) != KERN_SUCCESS)
		return -1;
	return bi.run_state == TH_STATE_WAITING || bi.run_state == TH_STATE_UNINTERRUPTIBLE ? 1 : 0;
}
static void k15s_pin_self (void) {}
static void k15s_sleep_us (unsigned us) { usleep (us); }
static int k15s_open (void) { char p [1100]; snprintf (p, sizeof p, "%s/sprof.tsv", g_dir); g_out = fopen (p, "w"); return g_out != NULL; }
static void k15s_write (const char *b, unsigned n) { fwrite (b, 1, n, g_out); }
static void k15s_close (void) { if (g_out) fclose (g_out); g_out = NULL; }
#define K15S_TARGET_ID (k15s.target)

/* the runtime's thread state (see the header): validated before use */
static int g_state_off = -1;
#define K15S_HAVE_STATE_READER 1
void *mono_thread_info_current_unchecked (void);   /* (exported by the dylib; also declared by the sampler source) */
int mono_thread_info_current_state (void *info);
int mono_thread_info_current_state (void *info) { return g_state_off < 0 ? -1 : (*(volatile int32_t *) ((char *) info + g_state_off)) & 0x7f; }
/* (the same word's no_safepoints bit, bit 7 -- unknown = "will not safepoint": the end then never polls) */
int mono_thread_info_will_not_safepoint (void *info);
int mono_thread_info_will_not_safepoint (void *info) { return g_state_off < 0 ? 1 : ((*(volatile int32_t *) ((char *) info + g_state_off)) >> 7) & 1; }

#include "../../shepherd/k15_sprof.inc.c"

/* the sampler thread's own record must read RUNNING (2) at the offset (and its small id a small number) -- else the reader stays off */
static void k15t_check_offset (void *info)
{
	int off = 2 * (int) sizeof (void *) + 8;   /* node {next, key} + small_id (4) + native_handle (mach port, 4) */
	int32_t st = *(int32_t *) ((char *) info + off) & 0x7f;
	uint32_t sid = *(uint32_t *) ((char *) info + 2 * sizeof (void *));
	if (st == 2 && sid < 4096)
		g_state_off = off;
	K15S_LOG ("K15T state reader: offset %d reads state %d, small id %u -> %s", off, st, sid, g_state_off >= 0 ? "ON" : "OFF (the kernel's view alone)");
}

__attribute__ ((visibility ("default"))) void k15t_native_spin (int us)
{
	unsigned long long t0 = k15s_now_us ();
	volatile unsigned x = 1;
	while (k15s_now_us () - t0 < (unsigned long long) us)
		for (int i = 0; i < 200; ++i)
			x = x * 33 + (unsigned) i;
}
__attribute__ ((visibility ("default"))) void k15t_native_wait (int us) { usleep ((useconds_t) us); }
/* (review) native C called WITHOUT a GC transition (K15T.cs: SuppressGCTransition -- as kit 14.4 cprep's VitaWalk / VitaSort): the thread stays
 * RUNNING (GC-unsafe) inside it, so the sampler's ask waits for the poll after it returns; the first call logs the state it runs in */
static int g_nt_state = -9;
__attribute__ ((visibility ("default"))) void k15t_native_spin_nt (int us)
{
	if (g_nt_state == -9) {
		void *me = mono_thread_info_current_unchecked ();
		g_nt_state = me ? mono_thread_info_current_state (me) : -1;
		K15S_LOG ("K15T no-transition native call: the thread's state inside it %d (2 = RUNNING: no GC transition; 6 = BLOCKING: the call made one)", g_nt_state);
	}
	k15t_native_spin (us);
}
/* (review) the host's FAIL END from a runtime hook, reproduced: called WITHOUT a GC transition (the thread RUNNING, GC-unsafe, its managed
 * frames below), it sleeps as end_run_now's red screen does -- a raw sleep, never a poll -- then ends the sampler as host.c's end_run_now
 * does and exits. Before the review's fix the sampler's ask waited for a poll that never came: "WARN K15 SPROF (FAIL END) ... missing". */
__attribute__ ((visibility ("default"))) void k15t_fail_now (int ms)
{
	void *me = mono_thread_info_current_unchecked ();
	int st0 = me ? mono_thread_info_current_state (me) : -1;
	usleep ((useconds_t) ms * 1000u);
	int st1 = me ? mono_thread_info_current_state (me) : -1;
	K15S_LOG ("K15T FAIL END test: the main thread's state at the hook %d, after %d ms without a poll %d (2 = RUNNING; 5 = the sampler's ask pending)", st0, ms, st1);
	k15_sprof_end ("FAIL END");
	K15S_LOG ("K15T FAIL END test: exit 3");
	fclose (g_log);
	_exit (3);
}
__attribute__ ((visibility ("default"))) void k15t_report (long long a, long long b, long long ns, long long nw, long long st, long long total, long long freq, int rounds)
{
	char p [1100];
	snprintf (p, sizeof p, "%s/expected.txt", g_dir);
	FILE *f = fopen (p, "w");
	fprintf (f, "rounds %d\nA %.6f\nB %.6f\nNS %.6f\nNW %.6f\nST %.6f\ntotal_s %.6f\n", rounds, (double) a / total, (double) b / total, (double) ns / total,
	         (double) nw / total, (double) st / total, (double) total / freq);
	fclose (f);
}
__attribute__ ((visibility ("default"))) void k15t_end (void) { k15_sprof_end ("CPend"); }
__attribute__ ((visibility ("default"))) void k15t_report_nt (long long nt, long long total)
{
	char p [1100];
	snprintf (p, sizeof p, "%s/expected.txt", g_dir);
	FILE *f = fopen (p, "a");
	fprintf (f, "NT %.6f\nNT_STATE %d\n", (double) nt / total, g_nt_state);
	fclose (f);
}

static void gc_cb (MonoProfiler *p, MonoProfilerGCEvent ev, uint32_t gen, mono_bool serial)
{
	(void) p; (void) gen; (void) serial;
	if (ev == MONO_GC_EVENT_PRE_STOP_WORLD) g_gc_stopped = 1;
	else if (ev == MONO_GC_EVENT_POST_START_WORLD) { g_gc_stopped = 0; g_gc_count++; }
}
struct _MonoProfiler { int dummy; };
static struct _MonoProfiler g_prof;

static void *k15t_offset_thread (void *x)
{
	(void) x;
	void *info = mono_thread_info_attach ();
	if (info)
		k15t_check_offset (info);
	return NULL;
}

int main (int argc, char **argv)
{
	if (argc < 5) { fprintf (stderr, "usage: k15t_host <publish dir> <K15T.dll> <out dir> interp|jit [seconds] [end|fail]\n"); return 2; }
	const char *pub = argv [1], *dll = argv [2], *mode = argv [4];
	snprintf (g_dir, sizeof g_dir, "%s", argv [3]);
	char lp [1100];
	snprintf (lp, sizeof lp, "%s/k15t.log", g_dir);
	g_log = fopen (lp, "w");
	/* TPA = every DLL of the publish + the test */
	size_t cap = 1 << 20, o = 0;
	char *tpa = malloc (cap);
	tpa [0] = 0;
	DIR *d = opendir (pub);
	for (struct dirent *e; d && (e = readdir (d));) {
		size_t l = strlen (e->d_name);
		if (l > 4 && !strcmp (e->d_name + l - 4, ".dll") && strncmp (e->d_name, "Shepherd.", 9))
			o += (size_t) snprintf (tpa + o, cap - o, "%s%s/%s", o ? ":" : "", pub, e->d_name);
	}
	if (d) closedir (d);
	o += (size_t) snprintf (tpa + o, cap - o, ":%s", dll);
	const char *keys [] = { "TRUSTED_PLATFORM_ASSEMBLIES", "NATIVE_DLL_SEARCH_DIRECTORIES", "System.Globalization.Invariant" };
	const char *vals [] = { tpa, pub, "true" };
	int r = monovm_initialize (3, keys, vals);
	K15S_LOG ("K15T monovm_initialize %d; mode %s; MONO_THREADS_SUSPEND=%s", r, mode, getenv ("MONO_THREADS_SUSPEND") ? getenv ("MONO_THREADS_SUSPEND") : "(unset)");
	if (!strcmp (mode, "interp"))
		mono_jit_set_aot_mode (MONO_AOT_MODE_INTERP_ONLY);
	MonoProfilerHandle ph = mono_profiler_create (&g_prof);
	mono_profiler_set_gc_event_callback (ph, gc_cb);
	MonoDomain *dom = mono_jit_init_version ("k15t", "v4.0.30319");
	MonoAssembly *as = mono_domain_assembly_open (dom, dll);
	if (!as) { K15S_LOG ("K15T cannot open %s", dll); return 3; }
	g_main = pthread_self ();
	setenv ("SHEPHERD_K15_SPROF", getenv ("K15T_SPROF") ? getenv ("K15T_SPROF") : "hz=1000,seg=2", 1);
	/* the offset check runs on a throw-away attached thread (a tool thread's record, as the sampler's) */
	{
		pthread_t t;
		pthread_create (&t, NULL, k15t_offset_thread, NULL);
		pthread_join (t, NULL);
	}
	k15_sprof_start ();
	char *av [5] = { (char *) dll, argc > 5 ? argv [5] : (char *) "10", (char *) "2000", argc > 6 ? argv [6] : (char *) "end", NULL };
	int rc = mono_jit_exec (dom, as, 4, av);
	K15S_LOG ("K15T done rc %d", rc);
	fclose (g_log);
	_exit (rc);
}
