/* kit 15 track tools (vita/notes/kit15-tools.md): THE SAMPLING PROFILER ON THE VITA -- where the engine's main thread really spends its time,
 * method by method, measured on the device itself (to aim the native rewrites). Opt-in: SHEPHERD_K15_SPROF unset / 0 = nothing at all (no
 * thread, no memory, no call per frame: kit 14.4 exactly).
 *
 * HOW. A sampler thread (a runtime tool thread: attached with mono_thread_info_attach and flagged MONO_THREAD_INFO_FLAGS_NO_GC | NO_SAMPLE,
 * as Mono's own profiler threads are; pinned to the worker cores) wakes every <period> us and asks the runtime to stop the main thread the
 * way a collection stops it (mono_thread_info_safe_suspend_and_run: cooperative suspend -- the thread stops at its next safepoint, an
 * interpreter backward branch / call or compiled code's poll, or it is taken where it is when it sits in native code, a GC-safe region: an
 * icall / P/Invoke into the host, vitaGL, newlib, a wait), walks its managed stack with the runtime's own walker (mono_walk_stack_with_state,
 * MONO_UNWIND_SIGNAL_SAFE, in the async context: no lock taken, nothing allocated on the GC heap) and lets it go. Interpreter frames are
 * named by their InterpMethod's method (frame->method: never a remembered code range -- kit 14.4 runonce's rule: first-tier code moves and is
 * let go), compiled (AOT) frames by their code start; names are resolved later, off the stop, on the sampler thread (mono_method_full_name;
 * mono_jit_info_table_find for compiled code). Nothing of the game's state is read or written: the stop is the stop every collection makes
 * (VLX: GL record and stream identical ON vs OFF to the quote screen, the state hash identical with Spine's exact order: kit15-tools.md).
 * What the stops DO change is timing (verify round, kit15-tools.md 1d): each one's window sets the runtime's mono_polling_required, so every
 * thread's polls take the slow path and the baseline JIT's traces leave at their next SAFEPOINT (a few more fail the JIT's monitor in that
 * run: host.c's k15_sprof_env keeps those verdicts off the card's learning cache), and under Spine's free schedule the intro's poses follow
 * the threads' timing. The stop's cost and the polling window are measured and printed: the END lines.
 *
 * WHAT A SAMPLE IS. One of: M = running managed code (stopped at a safepoint); N = inside native code and RUNNING (the kernel's thread
 * status before the stop); W = inside native code and WAITING (a semaphore, a delay, the render join, vsync ...); G = the world was stopped
 * for a collection (no stop asked: the GC's time); X = no sample (the runtime refused the stop: the thread not attached / ending). With M / N
 * / W the managed frames, leaf first, up to <depth>: kind I (interpreted method), A (compiled code: AOT / JIT), N (an interpreted P/Invoke /
 * icall method). A sample's SELF goes to its leaf frame, its INCLUSIVE count to every distinct frame on its stack. VLX's thread status is
 * always RUNNING (no N / W split there); the device has it.
 * The runtime's own GLUE frames are see-through (decided once per key, off the stop, by name): the coop transition / poll icall wrappers
 * (__icall_wrapper_mono_threads_*, and the Vita runtime's unnamed __icall_wrapper_(null) -- VLX t1sp: 76.7 % of the menu's leaves before this
 * rule) and an llvm_func_wrapper_* right above one of them (LLVM's call glue into it): a sample stopped there belongs to the frame that polled
 * or made the native call. Every other wrapper stays a frame of its own (e.g. __icall_wrapper___emul_lmul: compiled code's 64-bit multiply
 * through the runtime; the interpreter's entry from compiled code, __interp_lmf_mono_interp_entry_from_trampoline).
 *
 * Settings: SHEPHERD_K15_SPROF=1 (= on with the defaults) or a comma list of: hz=<n> (samples a second, 10..2000, default 250), depth=<n>
 * (frames kept per sample, 1..24, default 16), seg=<s> (seconds per segment, 1..600, default 5), from=<frame> (the first frame sampled,
 * default 0 = from the runtime's start), paths=0 (no call-path rows). Output: <logs>/sprof.tsv (vita/tools/k15_sprof.py reads it: per frame
 * window / per place, self and inclusive shares, by assembly), the log lines K15 SPROF (start), K15 SPROF seg ... (one per segment: its
 * classes and its top method) and two K15 SPROF (<tag>) lines at the end (CPend or FAIL END): totals and the stop's cost; the top methods.
 * Memory (newlib, only when on; 32-bit): this segment's methods 4096 x 20 B + the run's known keys 16384 x 8 B + the run's leaders 1024 x 16 B
 * + this segment's paths 2048 x 32 B + a 16 KiB write buffer = ~304 KiB, the sampler's 64 KiB stack. Every segment's tables are written and
 * emptied when it closes; a full table counts the extra samples, never stores them (the END line says how many).
 *
 * The includer supplies (host.c below / vita/tests/sprof/k15t_host.c on the Mac): K15S_LOG (...), k15s_now_us (), k15s_gc_stopped (),
 * k15s_gc_count (), k15s_frame (), k15s_target_waiting (), k15s_pin_self (), k15s_sleep_us (), k15s_open / k15s_write / k15s_close, and
 * K15S_TARGET_ID (the main thread's pthread_t). Every runtime function below is the forked runtime's own (v8.0.31; mono-threads.h,
 * mini-exceptions.c, mono-stack-unwinding.h), linked statically into the eboot. */

/* ---- the runtime's internals used here (prototypes and the frame struct mirrored from the fork's v8.0.31 headers) ---- */
typedef struct {
	int type;                 /* MonoStackFrameType: 0 MANAGED, 2 MANAGED_TO_NATIVE, 4 INTERP (mono-stack-unwinding.h) */
	void *ji;                 /* MonoJitInfo * (FRAME_TYPE_MANAGED: compiled code; async: no method set) */
	void *method;             /* MonoMethod * (interpreter frames: the InterpMethod's method; set in the async context too) */
	void *actual_method;
	int managed, async_context, native_offset, il_offset;
	void *interp_exit_data, *interp_frame, *frame_addr, *lmf;
	unsigned unwind_info_len;
	void *unwind_info, *reg_locations, *il_state;
} K15sFrame;
typedef int (*K15sWalk) (K15sFrame *frame, void *ctx, void *data);
typedef int (*K15sSuspendCb) (void *info, void *user_data);   /* returns SuspendThreadResult */
#define K15S_RESUME 0x1234                                    /* MonoResumeThread (mono-threads.h) */
void mono_walk_stack_with_state (K15sWalk func, void *state, int unwind_options, void *user_data);
void mono_thread_info_safe_suspend_and_run (pthread_t id, int interrupt_kernel, K15sSuspendCb callback, void *user_data);
void *mono_thread_info_get_suspend_state (void *info);
#ifndef K15S_HAVE_STATE_READER
int mono_thread_info_current_state (void *info) __attribute__ ((weak));   /* (weak: a runtime without it -> the kernel's view alone) */
int mono_thread_info_will_not_safepoint (void *info) __attribute__ ((weak));   /* (weak: without it the end never polls for the sampler) */
#endif
void *mono_thread_info_current_unchecked (void);
void mono_threads_state_poll (void);
char *mono_method_full_name (MonoMethod *method, mono_bool signature);   /* (mono/metadata/debug-helpers.h) */
void *mono_thread_info_attach (void);
void mono_thread_info_set_flags (int flags);
void mono_thread_info_set_is_async_context (int async_context);
#define K15S_FLAGS_NO_GC 1      /* MONO_THREAD_INFO_FLAGS_NO_GC */
#define K15S_FLAGS_NO_SAMPLE 2  /* MONO_THREAD_INFO_FLAGS_NO_SAMPLE */
#define K15S_STATE_ASYNC_SUSPEND_REQUESTED 0x05
#define K15S_STATE_BLOCKING_SELF_SUSPENDED 0x08
#define K15S_STATE_BLOCKING_SUSPEND_REQUESTED 0x09

#define K15S_DEPTH_MAX 24
#define K15S_METH 4096          /* this segment's methods (power of two) */
#define K15S_KNOWN 16384        /* the run's known keys: classified + named once (power of two) */
#define K15S_RUN 1024           /* the run's leaders, for the END line (power of two) */
#define K15S_PATHS 2048         /* this segment's call paths (power of two) */
#define K15S_PATH_DEPTH 4
#define K15S_BUF 16384
enum { K15S_F_SEE = 1, K15S_F_LLVMGLUE = 2, K15S_F_NAMED = 4 };

typedef struct { void *key; unsigned char kind, flags, pad0, pad1; unsigned self, incl, pad2; } K15sMeth;        /* 20 B (32-bit) */
typedef struct { void *key; unsigned char kind, flags, pad0, pad1; } K15sKnown;                                  /* 8 B */
typedef struct { void *key; unsigned char kind, pad0, pad1, pad2; unsigned self, incl; } K15sRun;                /* 16 B */
typedef struct { unsigned h, count; unsigned char cls, n, kinds [K15S_PATH_DEPTH]; unsigned short pad; void *key [K15S_PATH_DEPTH]; } K15sPath;
typedef struct { int n, max; void *key [K15S_DEPTH_MAX]; unsigned char kind [K15S_DEPTH_MAX]; } K15sStack;
typedef struct { K15sStack st; int state; unsigned long long t_cb, t_end; } K15sSample;

enum { K15S_M, K15S_N, K15S_W, K15S_G, K15S_X, K15S_NCLS };
static const char k15s_cls_name [K15S_NCLS] = { 'M', 'N', 'W', 'G', 'X' };

static struct {
	int on, hz, depth, seg_s, from, paths;
	volatile int stop_asked, stopped, fail_mode;
	pthread_t target;
	K15sMeth *meth;
	K15sKnown *known;
	K15sRun *runt;
	K15sPath *path;
	unsigned nmeth, nknown, nrun, npath, meth_full, known_full, path_full, see_through;
	/* this segment / the whole run */
	unsigned seg_cls [K15S_NCLS], run_cls [K15S_NCLS], seg_late, run_late;
	int seg_f0, seg_f1, seg_open;
	unsigned long long seg_t0, run_t0, run_t1;
	unsigned long long lat_us_sum, win_us_sum, hold_m_sum, hold_nw_sum;
	unsigned lat_us_max, win_us_max, hold_m_max, hold_nw_max, stops, asks, holds_m, holds_nw;
	unsigned names_written, names_left, segs_written;
	char *buf;
	unsigned buf_n;
	char endline [900];    /* the END lines (the numbers; the top methods), made by the sampler thread as it stops (names off the main */
	char endtops [800];    /* thread) -- two lines: the host's LOG formats into 1024 bytes */
	unsigned long long bytes;
	int fd_ok;
} k15s;

/* ---- the output file (one buffer; written by the sampler thread only) ---- */
static void k15s_flush_buf (void)
{
	if (k15s.buf_n && k15s.fd_ok)
		k15s_write (k15s.buf, k15s.buf_n);
	k15s.bytes += k15s.buf_n;
	k15s.buf_n = 0;
}
static void k15s_out (const char *fmt, ...) __attribute__ ((format (printf, 1, 2)));
static void k15s_out (const char *fmt, ...)
{
	if (!k15s.buf)
		return;
	if (k15s.buf_n > K15S_BUF - 1024)
		k15s_flush_buf ();
	va_list ap;
	va_start (ap, fmt);
	int n = vsnprintf (k15s.buf + k15s.buf_n, K15S_BUF - k15s.buf_n, fmt, ap);
	va_end (ap);
	if (n > 0)
		k15s.buf_n += (unsigned) n < K15S_BUF - k15s.buf_n ? (unsigned) n : K15S_BUF - k15s.buf_n - 1;
}

/* ---- keys (the sampler thread only) ---- */
static inline unsigned k15s_hash (const void *p, unsigned kind)
{
	unsigned long long v = (unsigned long long) (uintptr_t) p * 0x9E3779B97F4A7C15ull ^ kind;
	return (unsigned) (v >> 29) ^ (unsigned) v;
}
/* a key's method, off the stop (compiled code: the jit info table, outside the async context; may take the runtime's locks: never in FAIL mode) */
static MonoMethod *k15s_method_of (void *key, unsigned char kind)
{
	if (kind != 'A')
		return (MonoMethod *) key;
	if (k15s.fail_mode)
		return NULL;
	MonoJitInfo *ji = mono_jit_info_table_find (mono_get_root_domain (), key);
	return ji ? mono_jit_info_get_method (ji) : NULL;
}
static unsigned char k15s_classify (void *key, unsigned char kind)
{
	MonoMethod *m = k15s_method_of (key, kind);
	const char *n = m ? mono_method_get_name (m) : NULL;
	if (!n)
		return 0;
	if (!strncmp (n, "__icall_wrapper_mono_threads_", 29) || !strncmp (n, "__icall_wrapper_(null)", 22))
		return K15S_F_SEE;
	if (!strncmp (n, "llvm_func_wrapper", 17))
		return K15S_F_LLVMGLUE;
	return 0;
}
static K15sKnown *k15s_known (void *key, unsigned char kind)
{
	unsigned h = k15s_hash (key, kind);
	for (unsigned i = 0; i < 64; ++i) {
		K15sKnown *k = &k15s.known [(h + i) & (K15S_KNOWN - 1)];
		if (k->key == key && k->kind == kind)
			return k;
		if (!k->key) {
			if (k15s.nknown >= K15S_KNOWN * 3 / 4)
				break;
			k->key = key;
			k->kind = kind;
			k->flags = k15s_classify (key, kind);
			k15s.nknown++;
			return k;
		}
	}
	k15s.known_full++;
	return NULL;
}
static K15sMeth *k15s_meth (void *key, unsigned char kind, unsigned char flags)
{
	unsigned h = k15s_hash (key, kind);
	for (unsigned i = 0; i < 64; ++i) {
		K15sMeth *m = &k15s.meth [(h + i) & (K15S_METH - 1)];
		if (m->key == key && m->kind == kind)
			return m;
		if (!m->key) {
			if (k15s.nmeth >= K15S_METH * 3 / 4)
				return NULL;
			m->key = key;
			m->kind = kind;
			m->flags = flags;
			k15s.nmeth++;
			return m;
		}
	}
	return NULL;
}
static K15sRun *k15s_run_entry (void *key, unsigned char kind)
{
	unsigned h = k15s_hash (key, kind);
	for (unsigned i = 0; i < 32; ++i) {
		K15sRun *r = &k15s.runt [(h + i) & (K15S_RUN - 1)];
		if (r->key == key && r->kind == kind)
			return r;
		if (!r->key) {
			if (k15s.nrun >= K15S_RUN * 3 / 4)
				return NULL;
			r->key = key;
			r->kind = kind;
			k15s.nrun++;
			return r;
		}
	}
	return NULL;
}
static void k15s_add_path (int cls, const K15sStack *s)
{
	unsigned n = s->n < K15S_PATH_DEPTH ? (unsigned) s->n : K15S_PATH_DEPTH;
	unsigned h = 0x811C9DC5u ^ (unsigned) cls;
	for (unsigned i = 0; i < n; ++i)
		h = (h ^ k15s_hash (s->key [i], s->kind [i])) * 0x01000193u;
	h |= 1;
	for (unsigned i = 0; i < 64; ++i) {
		K15sPath *p = &k15s.path [(h + i) & (K15S_PATHS - 1)];
		if (p->h == h && p->cls == cls && p->n == n) {
			unsigned j = 0;
			while (j < n && p->key [j] == s->key [j] && p->kinds [j] == s->kind [j])
				j++;
			if (j == n) {
				p->count++;
				return;
			}
			continue;
		}
		if (!p->h) {
			if (k15s.npath >= K15S_PATHS * 3 / 4)
				break;
			p->h = h;
			p->cls = (unsigned char) cls;
			p->n = (unsigned char) n;
			for (unsigned j = 0; j < n; ++j) {
				p->key [j] = s->key [j];
				p->kinds [j] = s->kind [j];
			}
			p->count = 1;
			k15s.npath++;
			return;
		}
	}
	k15s.path_full++;
}

/* ---- inside the stop: the walk (async context; stores into the sample only) ---- */
static int k15s_walk_cb (K15sFrame *f, void *ctx, void *data)
{
	(void) ctx;
	K15sStack *s = (K15sStack *) data;
	void *key = NULL;
	unsigned char kind = 0;
	if (f->type == 0 && f->ji) {            /* FRAME_TYPE_MANAGED: compiled code (AOT / JIT), by its code start */
		key = mono_jit_info_get_code_start ((MonoJitInfo *) f->ji);
		kind = 'A';
	} else if (f->type == 4 && f->method) { /* FRAME_TYPE_INTERP: the interpreter frame's method */
		key = f->method;
		kind = 'I';
	} else if (f->type == 2 && f->method) { /* FRAME_TYPE_MANAGED_TO_NATIVE from the interpreter: the P/Invoke / icall method itself */
		key = f->method;
		kind = 'N';
	}
	if (key && s->n < s->max) {
		s->key [s->n] = key;
		s->kind [s->n] = kind;
		s->n++;
	}
	return s->n >= s->max;
}
static int k15s_suspended_cb (void *info, void *ud)
{
	K15sSample *smp = (K15sSample *) ud;
	smp->t_cb = k15s_now_us ();
	int (*rd) (void *) = mono_thread_info_current_state;
	smp->state = rd ? rd (info) : -1;
	void *state = mono_thread_info_get_suspend_state (info);
	mono_thread_info_set_is_async_context (1);   /* (only around the walk: the AOT lookups take their lock-free paths, nothing allocated) */
	if (state)
		mono_walk_stack_with_state (k15s_walk_cb, state, 0 /* MONO_UNWIND_SIGNAL_SAFE */, &smp->st);
	mono_thread_info_set_is_async_context (0);
	smp->t_end = k15s_now_us ();
	return K15S_RESUME;
}

/* ---- names (off the stop: the sampler thread, the main thread running; once per key per run) ---- */
static void k15s_name_one (K15sKnown *k)
{
	if (k15s.fail_mode && k->kind == 'A')
		return;   /* (a compiled-code lookup may allocate: never at a FAIL END) */
	MonoMethod *meth = k15s_method_of (k->key, k->kind);
	k->flags |= K15S_F_NAMED;
	k15s.names_written++;
	if (!meth) {
		k15s_out ("n\t%p\t%c\t?\t(no method for this code address)\n", k->key, k->kind);
		return;
	}
	MonoClass *c = mono_method_get_class (meth);
	MonoImage *img = c ? mono_class_get_image (c) : NULL;
	const char *asmn = img ? mono_image_get_name (img) : "?";
	char *full = k15s.fail_mode ? NULL : mono_method_full_name (meth, 0);
	const char *see = (k->flags & K15S_F_SEE) ? " [see-through]" : "";
	if (full) {
		k15s_out ("n\t%p\t%c\t%s\t%s%s\n", k->key, k->kind, asmn ? asmn : "?", full, see);
		mono_free (full);
	} else
		k15s_out ("n\t%p\t%c\t%s\t%s%s%s:%s%s\n", k->key, k->kind, asmn ? asmn : "?", c ? mono_class_get_namespace (c) : "",
		          c && *mono_class_get_namespace (c) ? "." : "", c ? mono_class_get_name (c) : "?", mono_method_get_name (meth), see);
}
static const char *k15s_short_name (void *key, unsigned char kind, char *b, size_t bn)
{
	MonoMethod *meth = k15s_method_of (key, kind);
	MonoClass *c = meth ? mono_method_get_class (meth) : NULL;
	if (!meth || !c)
		snprintf (b, bn, "%c:%p", kind, key);
	else
		snprintf (b, bn, "%c:%s:%s", kind, mono_class_get_name (c), mono_method_get_name (meth));
	return b;
}

/* ---- a segment's rows; its tables emptied ---- */
static void k15s_seg_close (const char *why)
{
	if (!k15s.seg_open)
		return;
	unsigned long long t1 = k15s_now_us ();
	unsigned n = 0;
	for (int c = 0; c < K15S_NCLS; ++c)
		n += k15s.seg_cls [c];
	k15s_out ("s\t%u\t%d\t%d\t%.3f\t%.3f\t%u\t%u\t%u\t%u\t%u\t%u\t%u\t%s\n", k15s.segs_written, k15s.seg_f0, k15s.seg_f1,
	          (double) (k15s.seg_t0 - k15s.run_t0) / 1e6, (double) (t1 - k15s.run_t0) / 1e6, n, k15s.seg_cls [K15S_M], k15s.seg_cls [K15S_N],
	          k15s.seg_cls [K15S_W], k15s.seg_cls [K15S_G], k15s.seg_cls [K15S_X], k15s.seg_late, why);
	K15sMeth *top = NULL;
	for (unsigned i = 0; i < K15S_METH; ++i) {
		K15sMeth *m = &k15s.meth [i];
		if (!m->key)
			continue;
		if (m->self || m->incl) {
			k15s_out ("m\t%u\t%p\t%c\t%u\t%u\n", k15s.segs_written, m->key, m->kind, m->self, m->incl);
			if (!top || m->self > top->self)
				top = m;
			if (m->self * 100u >= n || m->incl * 20u >= n) {   /* a leader of this segment (>= 1 % self or >= 5 % inclusive): the run's END line */
				K15sRun *r = k15s_run_entry (m->key, m->kind);
				if (r) {
					r->self += m->self;
					r->incl += m->incl;
				}
			}
		}
	}
	if (k15s.paths)
		for (unsigned i = 0; i < K15S_PATHS; ++i) {
			K15sPath *p = &k15s.path [i];
			if (!p->h)
				continue;
			k15s_out ("p\t%u\t%u\t%c", k15s.segs_written, p->count, k15s_cls_name [p->cls]);
			for (unsigned j = 0; j < p->n; ++j)
				k15s_out ("\t%c:%p", p->kinds [j], p->key [j]);
			k15s_out ("\n");
		}
	/* the names this segment's keys still lack (each key once per run) */
	for (unsigned i = 0; i < K15S_METH; ++i) {
		K15sMeth *m = &k15s.meth [i];
		if (!m->key)
			continue;
		K15sKnown *k = k15s_known (m->key, m->kind);
		if (k && !(k->flags & K15S_F_NAMED))
			k15s_name_one (k);
	}
	char tn [160];
	K15S_LOG ("K15 SPROF seg %u f%d..f%d %.1f..%.1f s: %u samples -- managed %u, native running %u, native waiting %u, GC %u, none %u, late %u; "
	          "top self %s (%u)", k15s.segs_written, k15s.seg_f0, k15s.seg_f1, (double) (k15s.seg_t0 - k15s.run_t0) / 1e6,
	          (double) (t1 - k15s.run_t0) / 1e6, n, k15s.seg_cls [K15S_M], k15s.seg_cls [K15S_N], k15s.seg_cls [K15S_W], k15s.seg_cls [K15S_G],
	          k15s.seg_cls [K15S_X], k15s.seg_late, top ? k15s_short_name (top->key, top->kind, tn, sizeof tn) : "-", top ? top->self : 0);
	memset (k15s.meth, 0, sizeof (K15sMeth) * K15S_METH);
	k15s.nmeth = 0;
	memset (k15s.path, 0, sizeof (K15sPath) * K15S_PATHS);
	k15s.npath = 0;
	memset (k15s.seg_cls, 0, sizeof k15s.seg_cls);
	k15s.seg_late = 0;
	k15s.seg_open = 0;
	k15s.segs_written++;
	k15s_flush_buf ();
}

/* ---- one sample ---- */
static void k15s_take (void)
{
	int f = k15s_frame ();
	if (f < k15s.from)
		return;
	if (!k15s.seg_open) {
		k15s.seg_open = 1;
		k15s.seg_t0 = k15s_now_us ();
		k15s.seg_f0 = f;
	}
	k15s.seg_f1 = f;
	int cls;
	K15sSample smp;
	smp.st.n = 0;
	smp.st.max = k15s.depth;
	smp.state = -2;
	if (k15s_gc_stopped ())
		cls = K15S_G;
	else {
		int waiting = k15s_target_waiting ();   /* the kernel's view BEFORE the stop: a thread that only waits for the stop reads WAITING */
		unsigned gc0 = k15s_gc_count ();
		unsigned long long t0 = k15s_now_us ();
		smp.t_cb = smp.t_end = 0;
		mono_thread_info_safe_suspend_and_run (K15S_TARGET_ID, 0, k15s_suspended_cb, &smp);
		unsigned long long t1 = k15s_now_us ();
		/* (review) the POLLING WINDOW: from the ask until the thread is resumed the runtime's mono_polling_required is set (the global
		 * suspend), so every thread's safepoints take the slow path meanwhile and every baseline-JIT trace leaves at its next SAFEPOINT
		 * (the JIT monitor's verdicts: kit15-tools.md 1c) -- measured here at most (the wait for the suspend lock is in it) */
		unsigned win = (unsigned) (t1 - t0);
		k15s.win_us_sum += win;
		k15s.asks++;
		if (win > k15s.win_us_max)
			k15s.win_us_max = win;
		if (!smp.t_cb)
			cls = K15S_X;
		else {
			unsigned lat = (unsigned) (smp.t_cb - t0), stop = (unsigned) (t1 - smp.t_cb);
			k15s.lat_us_sum += lat;
			k15s.stops++;
			if (lat > k15s.lat_us_max)
				k15s.lat_us_max = lat;
			if (k15s_gc_count () != gc0 && lat > 1000)
				cls = K15S_G;   /* a collection ran while the stop waited for the suspend lock: that time was the GC's */
			else {
				if (lat > 2u * 1000000u / (unsigned) k15s.hz) {
					k15s.seg_late++;
					k15s.run_late++;
				}
				/* the runtime's view: stopped at a safepoint (managed code) or taken inside a GC-safe region (native code); the kernel's view
				 * (before the stop) splits native code into running and waiting. No state reader (-1): the kernel's view alone. */
				int blocking = smp.state == K15S_STATE_BLOCKING_SUSPEND_REQUESTED || smp.state == K15S_STATE_BLOCKING_SELF_SUSPENDED;
				if (smp.state < 0)
					blocking = waiting == 1;
				cls = !blocking ? K15S_M : waiting == 1 ? K15S_W : K15S_N;
				if (smp.st.n == 0 && !blocking)
					cls = K15S_X;
				/* (review) the HOLD (callback start -> resumed), split: a managed sample's thread sat stopped at its safepoint (a lower
				 * bound of its cost: its own wake-up after the resume is not seen); a native sample's thread was NOT stopped -- it ran on
				 * in its native code (it waits only if it leaves it during the hold) */
				if (cls == K15S_M) {
					k15s.hold_m_sum += stop;
					k15s.holds_m++;
					if (stop > k15s.hold_m_max)
						k15s.hold_m_max = stop;
				} else if (cls != K15S_X) {
					k15s.hold_nw_sum += stop;
					k15s.holds_nw++;
					if (stop > k15s.hold_nw_max)
						k15s.hold_nw_max = stop;
				}
			}
		}
	}
	k15s.seg_cls [cls]++;
	k15s.run_cls [cls]++;
	if (cls == K15S_G || cls == K15S_X || smp.st.n == 0)
		return;
	/* the runtime's glue frames seen through; self: the first kept frame; inclusive: each distinct kept frame once */
	K15sMeth *ms [K15S_DEPTH_MAX];
	K15sStack kept;
	kept.n = 0;
	kept.max = k15s.depth;
	int nm = 0, full = 0, leaf = 1, prev_see = 0, saw = 0;
	for (int i = 0; i < smp.st.n; ++i) {
		K15sKnown *k = k15s_known (smp.st.key [i], smp.st.kind [i]);
		unsigned char fl = k ? k->flags : 0;
		if ((fl & K15S_F_SEE) || ((fl & K15S_F_LLVMGLUE) && prev_see)) {
			prev_see = 1;
			saw = 1;
			continue;
		}
		prev_see = 0;
		K15sMeth *m = k15s_meth (smp.st.key [i], smp.st.kind [i], fl);
		if (!m) {
			full = 1;
			leaf = 0;
			continue;
		}
		kept.key [kept.n] = smp.st.key [i];
		kept.kind [kept.n++] = smp.st.kind [i];
		int dup = 0;
		for (int j = 0; j < nm; ++j)
			if (ms [j] == m)
				dup = 1;
		if (dup)
			continue;
		if (leaf) {
			m->self++;
			leaf = 0;
		}
		m->incl++;
		ms [nm++] = m;
	}
	if (saw)
		k15s.see_through++;
	if (full)
		k15s.meth_full++;
	if (k15s.paths && kept.n)
		k15s_add_path (cls, &kept);
}

/* the END line, made on the sampler thread as it stops (the top methods named here: never on the main thread, never allocating in FAIL mode) */
static void k15s_end_line (void)
{
	unsigned n = 0;
	for (int c = 0; c < K15S_NCLS; ++c)
		n += k15s.run_cls [c];
	double secs = (double) (k15s.run_t1 - k15s.run_t0) / 1e6;
	double pct = n ? 100.0 / n : 0;
	K15sRun *top [6] = { 0 };
	for (unsigned i = 0; i < K15S_RUN; ++i) {
		K15sRun *m = &k15s.runt [i];
		if (!m->key || !m->self)
			continue;
		for (int j = 0; j < 6; ++j)
			if (!top [j] || m->self > top [j]->self) {
				for (int k = 5; k > j; --k)
					top [k] = top [k - 1];
				top [j] = m;
				break;
			}
	}
	char tn [112];
	size_t o = 0;
	k15s.endtops [0] = 0;
	for (int j = 0; j < 6 && top [j] && o < sizeof k15s.endtops; ++j)
		o += (size_t) snprintf (k15s.endtops + o, sizeof k15s.endtops - o, "%s%s %.1f%%", j ? "; " : "",
		                        k15s_short_name (top [j]->key, top [j]->kind, tn, sizeof tn), top [j]->self * pct);
	double hold_ms_s = secs > 0 ? (double) k15s.hold_m_sum / 1000.0 / secs : 0, win_pct = secs > 0 ? (double) k15s.win_us_sum / 1e4 / secs : 0;
	snprintf (k15s.endline, sizeof k15s.endline,
	          "%u samples over %.1f s (%.0f a second) -- managed %.1f%%, native running %.1f%%, native waiting %.1f%%, GC %.1f%%, none %u, late %u | "
	          "the stop: %.0f us after the ask (max %u); a managed sample held %.0f us (max %u) = %.1f ms of the main thread a second (%.2f%%), a "
	          "native one %.0f us (max %u: not stopped) | polling window (ask -> resumed: every thread's safepoints slow, JIT traces leave) %.0f us "
	          "(max %u) = %.2f%% of the time | %u keys (%u samples past a full segment table, %u past the key table, %u paths past theirs; %u saw "
	          "through the runtime's glue), %u segments, %u names written, %u left unnamed | sprof.tsv %llu bytes",
	          n, secs, secs > 0 ? n / secs : 0, k15s.run_cls [K15S_M] * pct, k15s.run_cls [K15S_N] * pct, k15s.run_cls [K15S_W] * pct,
	          k15s.run_cls [K15S_G] * pct, k15s.run_cls [K15S_X], k15s.run_late, k15s.stops ? (double) k15s.lat_us_sum / k15s.stops : 0,
	          k15s.lat_us_max, k15s.holds_m ? (double) k15s.hold_m_sum / k15s.holds_m : 0, k15s.hold_m_max, hold_ms_s, hold_ms_s / 10.0,
	          k15s.holds_nw ? (double) k15s.hold_nw_sum / k15s.holds_nw : 0, k15s.hold_nw_max, k15s.asks ? (double) k15s.win_us_sum / k15s.asks : 0,
	          k15s.win_us_max, win_pct, k15s.nknown, k15s.meth_full, k15s.known_full, k15s.path_full, k15s.see_through, k15s.segs_written,
	          k15s.names_written, k15s.names_left, k15s.bytes + k15s.buf_n);
}

static void *k15s_thread (void *arg)
{
	(void) arg;
	k15s_pin_self ();
	if (!mono_thread_info_attach ()) {
		snprintf (k15s.endline, sizeof k15s.endline, "the runtime refused to attach the sampler thread: no samples");
		k15s.stopped = 1;
		return NULL;
	}
	mono_thread_info_set_flags (K15S_FLAGS_NO_GC | K15S_FLAGS_NO_SAMPLE);
	unsigned period = 1000000u / (unsigned) k15s.hz;
	unsigned long long next = k15s_now_us ();
	k15s.run_t0 = next;
	while (!k15s.stop_asked) {
		k15s_take ();
		unsigned long long now = k15s_now_us ();
		if (k15s.seg_open && now - k15s.seg_t0 >= (unsigned long long) k15s.seg_s * 1000000u)
			k15s_seg_close ("time");
		next += period;
		now = k15s_now_us ();
		if (next > now)
			k15s_sleep_us ((unsigned) (next - now));
		else
			next = now;   /* (late: no catch-up burst) */
	}
	k15s.run_t1 = k15s_now_us ();
	k15s_seg_close (k15s.fail_mode ? "fail" : "end");
	k15s.names_left = 0;
	for (unsigned i = 0; i < K15S_KNOWN; ++i)
		if (k15s.known [i].key && !(k15s.known [i].flags & (K15S_F_NAMED | K15S_F_SEE)))   /* (see-through glue is never a row: never named) */
			k15s.names_left++;
	k15s_end_line ();
	k15s_flush_buf ();
	__sync_synchronize ();   /* (the END lines before the flag: k15_sprof_end reads them on another core) */
	k15s.stopped = 1;
	return NULL;
}

/* host: the env, the tables, the thread -- called ON THE MAIN THREAD (its pthread_t is the target), the runtime up */
static void k15_sprof_start (void)
{
	const char *e = getenv ("SHEPHERD_K15_SPROF");
	if (!e || !*e || !strcmp (e, "0"))
		return;
	k15s.hz = 250;
	k15s.depth = 16;
	k15s.seg_s = 5;
	k15s.from = 0;
	k15s.paths = 1;
	for (const char *p = e; p && *p; p = strchr (p, ',') ? strchr (p, ',') + 1 : NULL) {
		int v;
		if (sscanf (p, "hz=%d", &v) == 1 && v >= 10 && v <= 2000) k15s.hz = v;
		else if (sscanf (p, "depth=%d", &v) == 1 && v >= 1 && v <= K15S_DEPTH_MAX) k15s.depth = v;
		else if (sscanf (p, "seg=%d", &v) == 1 && v >= 1 && v <= 600) k15s.seg_s = v;
		else if (sscanf (p, "from=%d", &v) == 1 && v >= 0) k15s.from = v;
		else if (!strncmp (p, "paths=0", 7)) k15s.paths = 0;
	}
	k15s.target = pthread_self ();
	unsigned kib = (unsigned) ((K15S_METH * sizeof (K15sMeth) + K15S_KNOWN * sizeof (K15sKnown) + K15S_RUN * sizeof (K15sRun) +
	                            K15S_PATHS * sizeof (K15sPath) + K15S_BUF) / 1024);
	k15s.meth = calloc (K15S_METH, sizeof (K15sMeth));
	k15s.known = calloc (K15S_KNOWN, sizeof (K15sKnown));
	k15s.runt = calloc (K15S_RUN, sizeof (K15sRun));
	k15s.path = calloc (K15S_PATHS, sizeof (K15sPath));
	k15s.buf = malloc (K15S_BUF);
	if (!k15s.meth || !k15s.known || !k15s.runt || !k15s.path || !k15s.buf) {
		free (k15s.meth); free (k15s.known); free (k15s.runt); free (k15s.path); free (k15s.buf);
		k15s.meth = NULL; k15s.known = NULL; k15s.runt = NULL; k15s.path = NULL; k15s.buf = NULL;
		K15S_LOG ("WARN K15 SPROF: no memory for the tables (%u KiB): the profiler is off", kib);
		return;
	}
	k15s.fd_ok = k15s_open ();
	k15s_out ("# kit 15 tools: the sampling profiler (k15_sprof.inc.c); %d Hz, depth %d, %d s segments, from frame %d; rows: "
	          "s seg f0 f1 t0 t1 samples M N W G X late why | m seg key kind self incl | p seg count class kind:key... | n key kind assembly name\n",
	          k15s.hz, k15s.depth, k15s.seg_s, k15s.from);
	k15s.on = 1;
	pthread_t t;
	pthread_attr_t a;
	pthread_attr_init (&a);
	pthread_attr_setstacksize (&a, 64 * 1024);
	int rc = pthread_create (&t, &a, k15s_thread, NULL);
	pthread_attr_destroy (&a);
	if (rc) {
		k15s.on = 0;
		K15S_LOG ("WARN K15 SPROF: the sampler thread was not created (%d): the profiler is off", rc);
		return;
	}
	K15S_LOG ("K15 SPROF ON (SHEPHERD_K15_SPROF=%s): the main thread sampled %d times a second at its safepoints (the stop a collection makes: "
	          "no game state read or written; its timing moves the JIT's verdicts and Spine's free schedule), %d frames a sample, %d s segments, "
	          "from frame %d -> %s; tables %u KiB (newlib); SHEPHERD_K15_SPROF=0 = off", e, k15s.hz, k15s.depth, k15s.seg_s, k15s.from,
	          k15s.fd_ok ? "sprof.tsv" : "NO FILE (open failed)", kib);
}

/* host: the run's end (CPend on the main thread, or a FAIL END on any thread): the last segment, the names, the END lines. The sampler
 * thread does the work as it stops; this waits for it (bounded) and prints its lines.
 * (review) Called on the SAMPLED thread itself while it runs GC-unsafe C -- the host's FAIL END from a runtime hook (an unhandled exception,
 * the fatal error after OutOfMemoryExceptions) -- the sampler's ask in flight waits for this thread's next safepoint, which no C code reaches
 * (the fork waits forever: MONO_INFINITE_WAIT), holding the runtime's suspend lock all the while: so this thread serves the ask here, with
 * the runtime's own poll, only when one is pending (ASYNC_SUSPEND_REQUESTED) and safepoints are allowed (a no-safepoints region keeps the
 * bounded wait and its WARN). From a GC-safe region (the CPend checkpoint: a P/Invoke) the sampler never waits for this thread. */
static void k15_sprof_end (const char *tag)
{
	if (!k15s.on || k15s.stopped == 2)
		return;
	if (!strcmp (tag, "FAIL END"))
		k15s.fail_mode = 1;
	k15s.stop_asked = 1;
	void *me = pthread_equal (pthread_self (), k15s.target) ? mono_thread_info_current_unchecked () : NULL;
	int (*rd) (void *) = mono_thread_info_current_state, (*nosp) (void *) = mono_thread_info_will_not_safepoint;
	unsigned polls = 0;
	unsigned long long t0 = k15s_now_us ();
	while (!k15s.stopped && k15s_now_us () - t0 < (k15s.fail_mode ? 3000000u : 20000000u)) {
		if (me && rd && nosp && rd (me) == K15S_STATE_ASYNC_SUSPEND_REQUESTED && !nosp (me)) {
			mono_threads_state_poll ();
			polls++;
		}
		k15s_sleep_us (2000);
	}
	__sync_synchronize ();
	if (k15s.stopped == 1) {
		K15S_LOG ("K15 SPROF (%s): %s", tag, k15s.endline);
		K15S_LOG ("K15 SPROF (%s) top self (the segments' leaders): %s | the sampled thread served %u stop(s) itself as it ended%s", tag,
		          k15s.endtops [0] ? k15s.endtops : "-", polls, polls ? " (it was in GC-unsafe code: a runtime hook)" : "");
		k15s_close ();
	} else
		K15S_LOG ("WARN K15 SPROF (%s): the sampler did not stop within %u s: its last segment and the END numbers are missing", tag,
		          k15s.fail_mode ? 3u : 20u);
	k15s.stopped = 2;
}
