/*
 * sjtest.c: SHEPHERD-VITA device kit #8 (vita/notes/kit8-jit.md) -- the baseline JIT tier's random-program LOCKSTEP test.
 *
 * Built with the JIT runtime's own compile command (it #includes the runtime's shepjit.c: the very trace compiler, stencil table and
 * interpreter walker the app links) and run under vlx (vita/jit/sjtest/run.sh: a static ARM32 ELF on the vlx shim, whose ForVM model
 * enforces the console's rules: the block writable only while the domain is open, Open not nestable, Sync / Close only by the opener).
 * For each random program -- 4..48 opcodes drawn from every compiled opcode that touches only the frame (moves, constants, integer and
 * float arithmetic incl. the dividing ones, shifts, conversions, compares, all branch forms, safepoints, spans, LDLOCA_S, MOV_VT,
 * INITLOCALS), with random operands, forward branches anywhere and one counted loop back to the start -- it runs the interpreter's walker
 * (the interpreter's own opcode bodies) on one copy of a random frame and the compiled trace on another, and compares the exit point and
 * every byte of the frame (both run on the same frame memory, one after the other, so a pointer into the frame is the same). The frames
 * start with edge values (0, +-1, INT_MIN/MAX, NaN, +-inf, -0, denormals) as well as random bits; divisions by zero and INT_MIN / -1 make
 * both leave at that instruction.
 * HEAP MODE (review fix, kit8-jit.md "Review fixes": the in-game lockstep compiles no store, so the store stencils the app ships were never
 * compared with the interpreter): "<programs> <seed> heap" adds every compiled opcode that reads or writes through a pointer -- field /
 * static / array / indirect loads and stores (incl. the write-barrier ones, through the harness's barriers), the VT forms, LDLEN, CKNULL,
 * LDFLDA, LDOBJ / STOBJ, CPBLK, INITBLK -- with their pointers aimed at a harness heap (an object, an array of 6, 16 statics behind a
 * data-item table, a pointer area; null now and then, indices out of range now and then, a class not yet initialised now and then); the
 * heap is restored between the trace and the walker like the frame and compared byte for byte too. Left out: LDSTR / STRLEN / GETCHR
 * (they need a real string). The in-game lockstep (SHEPHERD_JIT=lockstep) and the routes cover the rest.
 * KIT #9 MODES (vita/notes/kit9-jit.md; kit #9's compiler sj_compile9 and walker sj_walk9 -- the walker stops wherever the trace does not
 * run the instruction itself, the trace's cmap): "k9" / "k9heap" = the programs above with a random RECORD (each instruction reached with
 * p = 7/8): unreached instructions become traps (an odd result), reached instructions the tier does not compile become exits the trace
 * runs past; the exit point, the frame (and heap) and the odd bit (= the exit is one of the trace's trap sites) are compared. "calls" /
 * "callsheap" = + MINT_JIT_CALL instructions run through a MOCK of the interpreter's handler body (the same helper pointer for the trace's
 * call sequence and the walker): it checks the frame / context / instruction it is handed, writes a result computed from the call's argument
 * slot into its return slot and sometimes asks for a resume state (the trace must leave with an odd result at the next instruction);
 * in callsheap two of the four callees are getter INTRINSICS (an instance field load from the harness object) -- the trace's stencil against
 * the mock's real-call load. "calls-inject" = the control: the call sequence's instruction constant patched 2 bytes off, which the mock must
 * see (mismatches reported).
 * PUBLISH MODES (kit #9 review fix, kit9-jit.md "Review fixes"): "publish" / "publishheap" drive the runtime's OWN path for every program
 * instead of calling the compiler directly -- sj_record (the interpreter's walker records SHEPHERD_JIT_RECORD runs on random frames and
 * queues the trace), sj_stage_veneers + sj_compile_one (the staged code and its pending_* tables), sj_publish (the Open / copy / Sync /
 * Close window and the switch to the new code), mono_shepjit_slow_exit on every trap exit (the site counted, its path recorded by the
 * walker for real, the trace requeued at the 4th exit), the RECOMPILE (the old code checked against the walker while the new one is staged
 * and before its window, the new code after it); the programs also hold MINT_SWITCH instructions (variable length: the compile must plan
 * past them). Windows FAIL on purpose -- the first one (the veneer island + the first trace), one in 53, and the first after each wrap of
 * the block -- and every framed trace's veneer island must be in the block (its 8 bytes compared) before it runs. "publish-inject" = the
 * control: after a failed window that held the veneer the harness puts back the first kit #9 build's state (the lost veneer's offset
 * kept), which the veneer check must catch. (Second review) The veneer check decodes the BL of EVERY call of the running code (from the
 * compiler's plan) and compares the 8 bytes at each BL's target -- not the island at the compiler's current offset; the block is poisoned
 * at each wrap (a stale island from before the wrap passed the old check); a recompile whose window fails must keep its old code, which
 * is then checked against the walker like any other (PASS needs such a case); every 8th recompile request meets a FULL block (shrunk for
 * that drain) and must keep its old code too, and an entry point that turns hot with the block full must be refused before its record.
 * KIT 15 MODES (vita/notes/kit15-evict.md): "evict" = JIT eviction driven through the runtime's own paths -- 96 programs live in a 24 KiB
 * block, eviction passes of every mode between drives (programs held by a stack word must stay) and from inside the mock callee (the program
 * in progress, found on the harness's real C stack, must stay), poisoned ranges, holes reused, the block tiled exactly; "evict-inject" =
 * the negative control (the stacks not read), which must be detected. The comment above evict_main says what is checked. (Verify round)
 * MONITOR traces are armed and evicted too (each armed trace's arm_fn the fn its state goes with), and a pass newlib refuses its lists
 * serves nothing and is asked again after its back-off (phase 3).
 * usage (vlx): ux0:data/sjtest.txt = "<programs> <seed> [heap|heap-inject|k9|k9heap|calls|callsheap|calls-inject|publish|publishheap|publish-inject|publish-inject-wrap|evict|evict-inject]" (run.sh writes it);
 * prints one summary line ("SJTEST PASS" / "SJTEST FAIL ...").
 */
#define SJ_HARNESS 1
#include "shepjit.c"

unsigned int sceUserMainThreadStackSize = 1024 * 1024;
unsigned int _newlib_heap_size_user = 24 * 1024 * 1024;
extern int sceKernelAllocMemBlockForVM (const char *name, unsigned int size);
extern int sceKernelGetMemBlockBase (int uid, void **base);

/* the harness never runs a write barrier or polls a real GC: these stand in for the runtime's (both tiers call the same symbols) */
volatile size_t mono_polling_required;
void mono_gc_wbarrier_set_field_internal (MonoObject *obj, gpointer field_ptr, MonoObject *value) { *(MonoObject **) field_ptr = value; }
void mono_gc_wbarrier_generic_store_internal (void volatile *ptr, MonoObject *value) { *(MonoObject *volatile *) ptr = value; }

/* kit #9: the harness's stand-ins for the interpreter's MINT_JIT_CALL body (calls modes) */
#define NCALLEE 4
#define CALLEE_ITEM 18             /* data items 18..21: the callees (InterpMethod*) */
static MonoMethod *fake_method [NCALLEE];
static guint8 fake_method_mem [NCALLEE][64] __attribute__ ((aligned (8)));
static InterpMethod callee_im [NCALLEE];
static int callee_getter [NCALLEE];   /* 1 = an instance field getter (offset below) */
static guint16 callee_off [NCALLEE];
static InterpFrame *mock_frame;
static ThreadContext *mock_ctx;
static const guint16 *mock_code, *mock_code_end;
static guint64 mock_calls, mock_bad_args, mock_stops;
static int mock_sets_resume;   /* (publish modes) a resume stop also sets the context's resume state, as the interpreter's handler body does */
static void (*mock_hook) (void);   /* (kit 15, the evict modes: an eviction pass from inside the callee) */
static int
mock_jit_call (InterpFrame *frame, ThreadContext *context, const guint16 *ip, unsigned char *locals)
{
	mock_calls++;
	if (mock_hook)
		mock_hook ();
	gboolean bad = frame != mock_frame || context != mock_ctx || ip < mock_code || ip >= mock_code_end || *ip != MINT_JIT_CALL || locals != (unsigned char *) frame->stack;
	if (bad)
		mock_bad_args++;
	int c = (int) ip [3] - CALLEE_ITEM;
	if (c >= 0 && c < NCALLEE && callee_getter [c]) {
		/* the real call of an instance field getter: the field of 'this' (the walker never calls it with a null 'this') */
		gpointer o = LOCAL_VAR (ip [2], gpointer);
		LOCAL_VAR (ip [1], gint32) = o ? *(gint32 *) ((char *) o + callee_off [c]) : 0x0bad0bad;
		return 0;
	}
	/* a plain call: a result from the argument slot and the instruction's place; a resume state now and then */
	guint64 a = LOCAL_VAR (ip [2], guint64);
	guint64 r = a * 0x9e3779b97f4a7c15ull + (guint64) (ip - mock_code) * 0x100000001b3ull + (guint64) c;
	if (bad)
		r ^= 0xdeadbeefull;
	LOCAL_VAR (ip [1], guint64) = r;
	if (((a >> 7) & 15) == 5) {
		mock_stops++;
		if (mock_sets_resume)
			context->has_resume_state = 1;
		return 1;
	}
	return 0;
}

/* (vlx ends the process without flushing stdio: every line goes out at once) */
static void
sj_out (const char *fmt, ...)
{
	va_list ap;
	va_start (ap, fmt);
	vfprintf (stdout, fmt, ap);
	va_end (ap);
	fflush (stdout);
}

static guint32 rng_s;
static guint32 rnd (void) { rng_s ^= rng_s << 13; rng_s ^= rng_s >> 17; rng_s ^= rng_s << 5; return rng_s; }

#define NSLOT 16                 /* value slots: 8 bytes each, offsets 0..120 */
#define LOOP_SLOT (NSLOT * 8)    /* the loop counter (never a random destination) */
#define ZERO_SLOT (LOOP_SLOT + 8)
#define SPAN_SLOT (ZERO_SLOT + 8)   /* a span (reference, length) for GETITEM_LOCALSPAN */
#define FRAME (SPAN_SLOT + 16 + 64)
/* heap mode: pointer / index / offset / size slots after the span (never a random destination either) */
#define OBJ_SLOT (SPAN_SLOT + 16)   /* -> the object (header 8 bytes, fields 8..255) */
#define ARR_SLOT (OBJ_SLOT + 8)     /* -> the array (MonoArray header, ARR_LEN elements of up to 8 bytes) */
#define PTR_SLOT (ARR_SLOT + 8)     /* -> the pointer area (offsets -64..+64 around it) */
#define IDX_SLOT (PTR_SLOT + 8)     /* an index 0..7 (6 and 7 out of range) */
#define OFF_SLOT (IDX_SLOT + 8)     /* an offset -64..+64, 8-aligned (STIND_OFFSET / LDIND_OFFSET) */
#define SIZE_SLOT (OFF_SLOT + 8)    /* a block size 0..64 (CPBLK / INITBLK) */
#define HFRAME (SIZE_SLOT + 8 + 64)
#define HEAP_SIZE 2048
#define H_OBJ 0
#define H_ARR 256
#define H_STATIC 512                /* 16 statics of 8 bytes: data items 2..17 */
#define H_PTR 1088
#define ARR_LEN 6
static guint8 heap [HEAP_SIZE] __attribute__ ((aligned (8))), heap0 [HEAP_SIZE], heapb [HEAP_SIZE];
static guint8 vt_mem [2][sizeof (MonoVTable) + 64] __attribute__ ((aligned (8)));   /* [0] initialised, [1] not */
static gpointer items [2 + 16 + 4];

static int pure_ops [512], npure, heap_ops [256], nheap;

static gboolean
is_pure (int op)
{
	const char *n = mono_interp_opname (op);
	if (!n)
		return FALSE;
	if (sj_heap_store (op))
		return FALSE;
	/* the opcodes that read or write through a pointer operand (the heap, a string, a block) */
	static const char *const bad [] = { "ldfld", "ldsfld", "ldelem", "ldind", "ldobj", "ldlen", "cknull", "stfld", "stsfld", "stelem", "stind", "stobj",
					    "strlen", "getchr", "ldstr", "initblk", "cpblk", NULL };
	for (int i = 0; bad [i]; i++)
		if (!strncmp (n, bad [i], strlen (bad [i])))
			return FALSE;
	/* and every opcode with a data-item hole (a pointer the harness has no table for) */
	const SjStencil *st = &sj_stencils [sj_stencil_of [op]];
	for (int h = 0; h < st->nholes; h++)
		if (st->holes [h].kind == SJH_DATA_LO || st->holes [h].kind == SJH_DATA_HI)
			return FALSE;
	return TRUE;
}

/* a random value slot offset */
static guint16 vslot (void) { return (guint16) ((rnd () % NSLOT) * 8); }

/* heap mode: the element / field size of a load or store (0 = not a heap opcode the harness drives) */
static int
heap_esize (int op)
{
	switch (op) {
	case MINT_STFLD_I1: case MINT_STFLD_U1: case MINT_LDFLD_I1: case MINT_LDFLD_U1: case MINT_LDSFLD_I1: case MINT_LDSFLD_U1:
	case MINT_STSFLD_I1: case MINT_STSFLD_U1: case MINT_LDELEM_I1: case MINT_LDELEM_U1: case MINT_STELEM_I1: case MINT_STELEM_U1:
	case MINT_LDIND_I1: case MINT_LDIND_U1: case MINT_LDIND_OFFSET_I1: case MINT_LDIND_OFFSET_U1: case MINT_LDIND_OFFSET_IMM_I1:
	case MINT_LDIND_OFFSET_IMM_U1: case MINT_STIND_I1: case MINT_STIND_OFFSET_I1: case MINT_STIND_OFFSET_IMM_I1:
		return 1;
	case MINT_STFLD_I2: case MINT_STFLD_U2: case MINT_LDFLD_I2: case MINT_LDFLD_U2: case MINT_LDSFLD_I2: case MINT_LDSFLD_U2:
	case MINT_STSFLD_I2: case MINT_STSFLD_U2: case MINT_LDELEM_I2: case MINT_LDELEM_U2: case MINT_STELEM_I2: case MINT_STELEM_U2:
	case MINT_LDIND_I2: case MINT_LDIND_U2: case MINT_LDIND_OFFSET_I2: case MINT_LDIND_OFFSET_U2: case MINT_LDIND_OFFSET_IMM_I2:
	case MINT_LDIND_OFFSET_IMM_U2: case MINT_STIND_I2: case MINT_STIND_OFFSET_I2: case MINT_STIND_OFFSET_IMM_I2:
		return 2;
	case MINT_STFLD_I4: case MINT_STFLD_R4: case MINT_STFLD_O: case MINT_LDFLD_I4: case MINT_LDFLD_R4: case MINT_LDFLD_O:
	case MINT_LDSFLD_I4: case MINT_LDSFLD_R4: case MINT_LDSFLD_O: case MINT_STSFLD_I4: case MINT_STSFLD_R4:
	case MINT_LDELEM_I4: case MINT_LDELEM_U4: case MINT_LDELEM_R4: case MINT_LDELEM_REF: case MINT_STELEM_I4: case MINT_STELEM_R4:
	case MINT_LDIND_I4: case MINT_LDIND_R4: case MINT_LDIND_OFFSET_I4: case MINT_LDIND_OFFSET_IMM_I4:
	case MINT_STIND_I4: case MINT_STIND_R4: case MINT_STIND_REF: case MINT_STIND_OFFSET_I4: case MINT_STIND_OFFSET_IMM_I4:
	case MINT_LDFLDA: case MINT_LDFLDA_UNSAFE: case MINT_CKNULL: case MINT_LDSFLDA: case MINT_LDLEN:
		return 4;
	case MINT_STFLD_I8: case MINT_STFLD_R8: case MINT_LDFLD_I8: case MINT_LDFLD_R8: case MINT_LDSFLD_I8: case MINT_LDSFLD_R8:
	case MINT_STSFLD_I8: case MINT_STSFLD_R8: case MINT_LDELEM_I8: case MINT_LDELEM_R8: case MINT_STELEM_I8: case MINT_STELEM_R8:
	case MINT_LDIND_I8: case MINT_LDIND_R8: case MINT_LDIND_OFFSET_I8: case MINT_LDIND_OFFSET_IMM_I8:
	case MINT_STIND_I8: case MINT_STIND_R8: case MINT_STIND_OFFSET_I8: case MINT_STIND_OFFSET_IMM_I8:
	case MINT_STFLD_VT_NOREF: case MINT_LDFLD_VT: case MINT_LDELEM_VT: case MINT_LDELEMA1: case MINT_STELEM_VT_NOREF:
	case MINT_LDOBJ_VT: case MINT_STOBJ_VT_NOREF: case MINT_CPBLK: case MINT_INITBLK:
		return 8;
	}
	return 0;
}
static guint16 ptr_or_null (guint16 slot) { return rnd () % 16 ? slot : (guint16) ZERO_SLOT; }
/* a random multiple of align in [lo, hi] */
static int al (int lo, int hi, int align) { int n = (hi - lo) / align + 1; return lo + (int) (rnd () % (unsigned) n) * align; }

/* heap mode: one load / store with its pointers aimed at the harness heap; returns its length */
static int
emit_heap_op (guint16 *code, int pos, int op)
{
	int len = mono_interp_oplen [op], sz = heap_esize (op);
	guint16 *c = code + pos;
	c [0] = (guint16) op;
	for (int i = 1; i < len; i++)
		c [i] = vslot ();
	guint16 vsize = (guint16) (1 + rnd () % 8);
	switch (op) {
	case MINT_STFLD_I1: case MINT_STFLD_U1: case MINT_STFLD_I2: case MINT_STFLD_U2: case MINT_STFLD_I4: case MINT_STFLD_I8:
	case MINT_STFLD_R4: case MINT_STFLD_R8: case MINT_STFLD_O:
		c [1] = ptr_or_null (OBJ_SLOT); c [3] = (guint16) al (8, 240, sz); break;
	case MINT_STFLD_VT_NOREF:
		c [1] = ptr_or_null (OBJ_SLOT); c [3] = (guint16) al (8, 240, 1); c [4] = vsize; break;
	case MINT_LDFLD_I1: case MINT_LDFLD_U1: case MINT_LDFLD_I2: case MINT_LDFLD_U2: case MINT_LDFLD_I4: case MINT_LDFLD_I8:
	case MINT_LDFLD_R4: case MINT_LDFLD_R8: case MINT_LDFLD_O: case MINT_LDFLDA:
		c [2] = ptr_or_null (OBJ_SLOT); c [3] = (guint16) al (8, 240, sz); break;
	case MINT_LDFLDA_UNSAFE:
		c [2] = rnd () % 2 ? OBJ_SLOT : PTR_SLOT; c [3] = (guint16) al (0, 240, 4); break;
	case MINT_LDFLD_VT:
		c [2] = ptr_or_null (OBJ_SLOT); c [3] = (guint16) al (8, 240, 1); c [4] = vsize; break;
	case MINT_CKNULL:
		c [2] = ptr_or_null (OBJ_SLOT); break;
	case MINT_LDSFLD_I1: case MINT_LDSFLD_U1: case MINT_LDSFLD_I2: case MINT_LDSFLD_U2: case MINT_LDSFLD_I4: case MINT_LDSFLD_I8:
	case MINT_LDSFLD_R4: case MINT_LDSFLD_R8: case MINT_LDSFLD_O: case MINT_LDSFLDA:
	case MINT_STSFLD_I1: case MINT_STSFLD_U1: case MINT_STSFLD_I2: case MINT_STSFLD_U2: case MINT_STSFLD_I4: case MINT_STSFLD_I8:
	case MINT_STSFLD_R4: case MINT_STSFLD_R8:
		c [2] = (guint16) (rnd () % 16 ? 0 : 1); c [3] = (guint16) (2 + rnd () % 16); break;
	case MINT_LDLEN:
		c [2] = ptr_or_null (ARR_SLOT); break;
	case MINT_LDELEM_I1: case MINT_LDELEM_U1: case MINT_LDELEM_I2: case MINT_LDELEM_U2: case MINT_LDELEM_I4: case MINT_LDELEM_U4:
	case MINT_LDELEM_I8: case MINT_LDELEM_R4: case MINT_LDELEM_R8: case MINT_LDELEM_REF:
		c [2] = ptr_or_null (ARR_SLOT); c [3] = IDX_SLOT; break;
	case MINT_LDELEMA1: case MINT_LDELEM_VT:
		c [2] = ptr_or_null (ARR_SLOT); c [3] = IDX_SLOT; c [4] = vsize; break;
	case MINT_STELEM_I1: case MINT_STELEM_U1: case MINT_STELEM_I2: case MINT_STELEM_U2: case MINT_STELEM_I4: case MINT_STELEM_I8:
	case MINT_STELEM_R4: case MINT_STELEM_R8:
		c [1] = ptr_or_null (ARR_SLOT); c [2] = IDX_SLOT; break;
	case MINT_STELEM_VT_NOREF:
		c [1] = ptr_or_null (ARR_SLOT); c [2] = IDX_SLOT; c [4] = 0; c [5] = vsize; break;
	case MINT_LDIND_I1: case MINT_LDIND_U1: case MINT_LDIND_I2: case MINT_LDIND_U2: case MINT_LDIND_I4: case MINT_LDIND_I8:
	case MINT_LDIND_R4: case MINT_LDIND_R8:
		c [2] = ptr_or_null (PTR_SLOT); break;
	case MINT_LDIND_OFFSET_I1: case MINT_LDIND_OFFSET_U1: case MINT_LDIND_OFFSET_I2: case MINT_LDIND_OFFSET_U2:
	case MINT_LDIND_OFFSET_I4: case MINT_LDIND_OFFSET_I8:
		c [2] = ptr_or_null (PTR_SLOT); c [3] = OFF_SLOT; break;
	case MINT_LDIND_OFFSET_IMM_I1: case MINT_LDIND_OFFSET_IMM_U1: case MINT_LDIND_OFFSET_IMM_I2: case MINT_LDIND_OFFSET_IMM_U2:
	case MINT_LDIND_OFFSET_IMM_I4: case MINT_LDIND_OFFSET_IMM_I8:
		c [2] = ptr_or_null (PTR_SLOT); c [3] = (guint16) (gint16) al (-64, 64, sz); break;
	case MINT_STIND_REF: case MINT_STIND_I1: case MINT_STIND_I2: case MINT_STIND_I4: case MINT_STIND_I8: case MINT_STIND_R4: case MINT_STIND_R8:
		c [1] = ptr_or_null (PTR_SLOT); break;
	case MINT_STIND_OFFSET_I1: case MINT_STIND_OFFSET_I2: case MINT_STIND_OFFSET_I4: case MINT_STIND_OFFSET_I8:
		c [1] = ptr_or_null (PTR_SLOT); c [2] = OFF_SLOT; break;
	case MINT_STIND_OFFSET_IMM_I1: case MINT_STIND_OFFSET_IMM_I2: case MINT_STIND_OFFSET_IMM_I4: case MINT_STIND_OFFSET_IMM_I8:
		c [1] = ptr_or_null (PTR_SLOT); c [3] = (guint16) (gint16) al (-64, 64, sz); break;
	case MINT_LDOBJ_VT:
		c [2] = ptr_or_null (PTR_SLOT); c [3] = vsize; break;
	case MINT_STOBJ_VT_NOREF:   /* (no null check in either tier: never null) */
		c [1] = PTR_SLOT; c [3] = vsize; break;
	case MINT_CPBLK:            /* dest the pointer area, source the object: disjoint (memcpy) */
		c [1] = ptr_or_null (PTR_SLOT); c [2] = rnd () % 16 ? OBJ_SLOT : ZERO_SLOT; c [3] = SIZE_SLOT; break;
	case MINT_INITBLK:
		c [1] = ptr_or_null (PTR_SLOT); c [3] = SIZE_SLOT; break;
	}
	return len;
}

static guint64
edge64 (void)
{
	static const guint64 e [] = { 0, 1, 0xffffffffffffffffull, 0x80000000ull, 0x7fffffffull, 0xffffffff80000000ull, 0x8000000000000000ull, 0x7fffffffffffffffull,
				      0x7ff8000000000000ull /* NaN */, 0x7ff0000000000000ull /* inf */, 0xfff0000000000000ull, 0x8000000000000000ull /* -0 */,
				      0x0000000000000001ull /* denormal */, 0x3ff0000000000000ull /* 1.0 */, 0x7fc00000ull /* float NaN in the low word */,
				      0x7f800000ull, 0x00000001ull, 0x4f000000ull /* 2^31 as float */, 0xcf000000ull, 0x41dfffffffc00000ull /* 2^31-1 as double */ };
	switch (rnd () % 4) {
	case 0: return e [rnd () % G_N_ELEMENTS (e)];
	case 1: return (guint64) (gint64) (gint32) (rnd () % 33 - 16);
	default: return ((guint64) rnd () << 32) | rnd ();
	}
}

typedef struct { int pos; int len; int op; } Gen;

static guint8 fa [HFRAME + 64], fb [HFRAME + 64], f0 [HFRAME + 64], fx [HFRAME + 64] __attribute__ ((aligned (8)));

/* a random frame in f0 (and, in heap mode, a fresh random heap in heap0) + the safepoint flag; returns the loop's rounds (the same random
 * numbers, in the same order, as the run loop always drew them) */
static guint32
fill_frame (int fsize, gboolean hmode)
{
	for (int i = 0; i < NSLOT; i++) { guint64 v = edge64 (); memcpy (f0 + i * 8, &v, 8); }
	guint32 rounds = 1 + rnd () % 3, zero = 0;
	memcpy (f0 + LOOP_SLOT, &rounds, 4); memset (f0 + LOOP_SLOT + 4, 0, 4); memcpy (f0 + ZERO_SLOT, &zero, 4); memset (f0 + ZERO_SLOT + 4, 0, 4);
	gpointer sref = (gpointer) (gsize) 0x10000; gint32 slen = (gint32) (rnd () % 8);
	memcpy (f0 + SPAN_SLOT, &sref, 4); memcpy (f0 + SPAN_SLOT + 4, &slen, 4);
	memset (f0 + SPAN_SLOT + 8, 0, fsize - SPAN_SLOT - 8);
	if (hmode) {
		/* the pointer / index / offset / size slots, and a fresh random heap (the array's header kept valid) */
		gpointer po = heap + H_OBJ, pa = heap + H_ARR, pp = heap + H_PTR;
		guint32 idx = rnd () % 8, size = rnd () % 65;
		gint32 off = (gint32) (rnd () % 17) * 8 - 64;
		memcpy (f0 + OBJ_SLOT, &po, 4); memcpy (f0 + ARR_SLOT, &pa, 4); memcpy (f0 + PTR_SLOT, &pp, 4);
		memcpy (f0 + IDX_SLOT, &idx, 4); memcpy (f0 + OFF_SLOT, &off, 4); memcpy (f0 + SIZE_SLOT, &size, 4);
		for (int i = 0; i < HEAP_SIZE; i += 4) { guint32 v = (guint32) edge64 (); memcpy (heap0 + i, &v, 4); }
		MonoArray *arr = (MonoArray *) (heap0 + H_ARR);
		arr->bounds = NULL; arr->max_length = ARR_LEN;
	}
	mono_polling_required = (rnd () % 16 == 0);
	return rounds;
}

/* (review 2) publish modes: the BL of every call a framed trace makes, as the compiler laid it out (its plan: the call sequence's BL is 14
 * bytes into it) -- for the staged code and for the code the trace runs. The veneer check decodes EACH of them and compares the 8 bytes at
 * its target with the island (the review's check compared the island at the compiler's current offset, which is not necessarily where a
 * trace's BL goes -- after a wrap the bytes at that offset were still the old island's). */
typedef struct { gpointer code; int n; guint32 off [SJ_W_MAP]; } BlList;
static BlList bl_pend, bl_cur;
static guint64 p_bl_count_bad, p_bl_lost, p_bls_checked;
/* a Thumb-2 BL (T1) at pc: its target; FALSE = not a BL */
static gboolean
bl_target (const guint8 *pc, gsize *target)
{
	guint16 h1 = rd16 (pc), h2 = rd16 (pc + 2);
	if ((h1 & 0xf800) != 0xf000 || (h2 & 0xd000) != 0xd000)
		return FALSE;
	guint32 S = (h1 >> 10) & 1, J1 = (h2 >> 13) & 1, J2 = (h2 >> 11) & 1;
	guint32 I1 = ~(J1 ^ S) & 1, I2 = ~(J2 ^ S) & 1;
	guint32 imm = (S << 24) | (I1 << 23) | (I2 << 22) | ((guint32) (h1 & 0x3ff) << 12) | ((guint32) (h2 & 0x7ff) << 1);
	if (S)
		imm |= 0xfe000000u;
	*target = (gsize) pc + 4 + (gsize) (gint32) imm;
	return TRUE;
}

/* publish modes: one run of t's CURRENT code (t->code, t->full_slots, t->x->cmap / traps -- whatever the last window left) against the walker
 * on a fresh random frame (and heap); returns 1 when exit point, frame, heap and odd bit agree. *trap = the trace left at one of its trap
 * sites (not a call's resume state): the caller then sends it through mono_shepjit_slow_exit on the walker's frame (fx), as MINT_SJ_ENTER
 * would. */
static guint64 pub_odd_wrong;
static int
pub_run (SjTrace *t, InterpFrame *fr, ThreadContext *ctx, const guint16 *code, int fsize, gboolean hmode, ptrdiff_t *rt_out, int *trap)
{
	fill_frame (fsize, hmode);
	memcpy (fx, f0, fsize);
	if (hmode) memcpy (heap, heap0, HEAP_SIZE);
	ctx->has_resume_state = 0;
	ptrdiff_t rt = sj_code_fn (t) (fr, fx, t, ctx);
	memcpy (fb, fx, fsize);
	if (hmode) { memcpy (heapb, heap, HEAP_SIZE); memcpy (heap, heap0, HEAP_SIZE); }
	memcpy (fx, f0, fsize);
	ctx->has_resume_state = 0;
	int wstop = 0;
	const guint16 *wip = sj_walk9 (fr, fx, ctx, t, code, &wstop);
	mono_polling_required = 0;
	gboolean is_trap = FALSE;
	for (int ti = 1; t->x->traps && ti <= t->x->traps [0].slot; ti++)
		if (t->x->traps [ti].slot == (guint16) (wip - code))
			is_trap = TRUE;
	int bad = 0;
	if (((rt & 1) != 0) != (wstop || is_trap)) {
		pub_odd_wrong++;
		bad = 1;
	}
	*trap = (rt & 1) && !wstop && is_trap;
	*rt_out = rt;
	if ((rt & ~(ptrdiff_t) 1) != (wip - code) * 2)
		bad = 1;
	for (int i = 0; i < fsize && !bad; i++)
		if (fx [i] != fb [i])
			bad = 1;
	for (int i = 0; hmode && i < HEAP_SIZE && !bad; i++)
		if (heap [i] != heapb [i])
			bad = 1;
	ctx->has_resume_state = 0;
	return !bad;
}

/* emit one random instruction at code [pos]; returns its length (0 = could not) */
static int
emit_op (guint16 *code, int pos, int op, int nops_left)
{
	int len = mono_interp_oplen [op];
	code [pos] = (guint16) op;
	for (int i = 1; i < len; i++)
		code [pos + i] = vslot ();
	MintOpArgType at = mono_interp_opargtype [op];
	switch (op) {
	case MINT_MOV_VT: code [pos + 1] = vslot (); code [pos + 2] = vslot (); code [pos + 3] = (guint16) (1 + rnd () % 8); return len;   /* (within the slots) */
	case MINT_INITLOCALS: code [pos + 1] = vslot (); code [pos + 2] = (guint16) (rnd () % 9); return len;
	case MINT_LDLOCA_S: code [pos + 1] = vslot (); code [pos + 2] = vslot (); return len;
	case MINT_GETITEM_LOCALSPAN: code [pos + 1] = vslot (); code [pos + 2] = SPAN_SLOT; code [pos + 3] = vslot (); code [pos + 4] = (guint16) (gint16) (rnd () % 33 - 16); return len;
	case MINT_INTRINS_SPAN_CTOR: code [pos + 1] = vslot (); code [pos + 2] = vslot (); code [pos + 3] = vslot (); return len;
	case MINT_NEWOBJ_VT_INLINED: code [pos + 1] = vslot (); code [pos + 2] = vslot (); code [pos + 3] = (guint16) (rnd () % 9); return len;
	}
	if (at == MintOpShortInt || at == MintOpUShortInt)
		code [pos + len - 1] = (guint16) rnd ();
	else if (at == MintOpInt || at == MintOpFloat) {
		guint32 v = (guint32) edge64 ();
		code [pos + len - 2] = (guint16) v; code [pos + len - 1] = (guint16) (v >> 16);
	} else if (at == MintOpLongInt || at == MintOpDouble) {
		guint64 v = edge64 ();
		for (int i = 0; i < 4; i++) code [pos + len - 4 + i] = (guint16) (v >> (16 * i));
	} else if (at == MintOpShortAndShortBranch) {
		code [pos + len - 2] = (guint16) (gint16) (rnd () % 9 - 4);   /* the immediate compared with */
	}
	/* shift immediates: keep them in range (an out-of-range shift is undefined in C; neither tier may run one) */
	const char *n = mono_interp_opname (op);
	if (strstr (n, "sh") && strstr (n, ".imm"))
		code [pos + 3] = (guint16) (rnd () % (strstr (n, "i8") ? 64 : 32));
	return len;
}

/* ------------------------------------------------------------------ KIT 15 (vita/notes/kit15-evict.md): the EVICTION modes
 * "evict": EV_NPROG random programs live at once in a block too small for them (24 KiB), each behind a seed of the runtime's own
 * (sj_seed_new), driven the way MINT_SJ_ENTRY / MINT_SJ_ENTER drive an entry point -- the count, mono_shepjit_queue (the lazy trace, the
 * record), seed->fn (the recording walker, the monitor, the armed wrapper, the code), the slow exit -- with the compiler thread's work
 * done by the harness (sj_compile_one / sj_publish / sj_reclaim: windows and poison windows fail on purpose now and then). Every run of
 * compiled code is compared with the interpreter's walker (exit, frame, odd bit), as in the publish modes. Eviction passes of every mode
 * run (a) between drives, with up to three other programs "on a stack" (a word inside their code, their SjTrace or their SjTraceK9 handed
 * to the pass: those must stay, the rest go as the mode says), and (b) from INSIDE the mock callee -- while a framed trace's call, the
 * walker's or the recorder's is in progress, read off the harness's own real C stack and registers: the program in progress must stay.
 * After every pass and reclaim: each evicted entry point is as the transform left it (COUNTING, fn the skip, the opcode MINT_SJ_ENTRY, no
 * trace), its code range poisoned once the poison window passed; every published trace's bytes equal the copy taken when its window
 * closed (a later trace placed into a hole never touches a neighbour); the live code, the free / dirty / retired lists and the veneer
 * islands tile the block below the bump pointer exactly. PASS needs every path to have run. "evict-inject" = the negative control
 * (SHEPHERD_JIT_EVICT_NEGCTL: the stacks are not read): the program in progress or one held on purpose IS evicted, and the harness must
 * see it. */
#define EV_NPROG 96
#define EV_CODE 512
#define EV_BLOCK (24 * 1024)
typedef struct {
	guint16 code [EV_CODE];
	int end, len;
	InterpMethod im;
	MonoJitInfo ji;
	SjSeed *sd;
	gpointer sh_code; guint8 *sh; guint32 sh_len; guint32 sh_id;   /* the published code as it was when its window closed */
	int in_hole;                                                   /* (verify round) that code was placed into a hole (below the bump pointer of its drain) */
	guint32 serial;   /* (kit 15 cardstore: the card modes' programs are a function of their serial number alone) */
} EvProg;
static EvProg *ev_prog;
static int ev_cur = -1, ev_in_trace, ev_negctl, ev_nfake, ev_frame;
static gsize *ev_stack_top;
static gsize ev_fake [8];
static guint64 ev_inner, ev_inner_bad, ev_inner_code_held, ev_bad, ev_cmp, ev_cmp_bad, ev_odd_bad, ev_shadow_bad, ev_tile_bad, ev_poison_bad, ev_poison_ok,
	ev_seed_bad, ev_passes, ev_held_ok, ev_evicted_seen, ev_drains, ev_gens, ev_slow, ev_unexpected_left, ev_detected;
static guint64 ev_arm_checked, ev_arm_bad, ev_mon_armed, ev_mon_evicted;   /* (verify round) */
static guint64 ev_cmp_framed, ev_cmp_framed_hole, ev_cmp_relife;            /* (verify round) compared runs of framed traces (in a hole: its BLs re-aimed), of later lives */
static guint32 ev_b0;   /* (verify round) the bump pointer when a drain began: code published by it below that went into a hole */

/* KIT 15 cardstore (vita/notes/kit15-cardstore.md): the CARD modes run the eviction harness above with the card code store on.
 *   card-bake    the run with the bake on: every compile's record goes to ux0:data/sjcard.sjb (the Mac tool turns it into the blob);
 *   card-load    ANOTHER PROCESS -- the programs at other addresses, their data items another table at another address (the first
 *                process's statics hold other values now), the block filled in another order -- opens ux0:data/sjcard.sjc: an entry point
 *                that turns hot is attached from the blob (relocated here), run against the walker like any compiled trace, trapped,
 *                recompiled by the JIT, evicted and attached again;
 *   card-verify  the same with the runtime's VERIFY (each attach compared with the JIT's own compile from the blob's record: 0 different);
 *   card-stale   the programs are OTHER programs under the same keys (a build that changed): nothing may attach (the IR hash);
 *   card-inject  the negative control: the same with the IR hash not compared -- the harness must see the wrong code.
 * In the card modes a program is a function of its serial number (so both processes make the same ones, whatever else differs) and some
 * of its instructions load a static through a data item (a data relocation), beside the calls (the ip relocation, the BL). */
static int ev_card;   /* 0 the evict modes; 1 bake, 2 load, 3 verify, 4 stale, 5 inject */
static guint32 ev_seed0, ev_salt, ev_serial;
static gpointer *ev_items;
static guint32 ev_key (InterpMethod *im) { EvProg *p = (EvProg *) ((char *) im - G_STRUCT_OFFSET (EvProg, im)); return (p->serial * 2654435761u) | 1u; }

static void
ev_scan (SjScan *sc, gpointer self_from)
{
	if ((gsize *) self_from < ev_stack_top)
		sj_scan_range (sc, self_from, ev_stack_top);
	sj_scan_range (sc, ev_fake, ev_fake + ev_nfake);
}

static void
ev_gen (EvProg *p)
{
	guint16 *code = p->code;
	guint32 rng_keep = rng_s;
	if (ev_card) {
		p->serial = ++ev_serial;
		rng_s = (ev_seed0 * 2654435761u) ^ (p->serial * 0x9e3779b1u) ^ ev_salt;
		if (!rng_s) rng_s = 1;
		rnd (); rnd ();
	}
	int pos = 0, starts [72], nst = 0, k = 4 + (int) (rnd () % 28);
	code [pos++] = MINT_SJ_ENTRY; code [pos++] = 0; code [pos++] = 0;
	for (int i = 0; i < k; i++) {
		starts [nst++] = pos;
		if (ev_card && rnd () % 6 == 0) {
			/* a static's load: the initialised vtable (item 0) and the static's address (items 2..17) are data relocations */
			int op = rnd () % 2 ? MINT_LDSFLD_I4 : MINT_LDSFLD_I8;
			code [pos] = (guint16) op; code [pos + 1] = vslot (); code [pos + 2] = 0; code [pos + 3] = (guint16) (2 + rnd () % 16);
			pos += mono_interp_oplen [op];
			continue;
		}
		if (rnd () % 5 == 0) {
			code [pos] = MINT_JIT_CALL; code [pos + 1] = vslot (); code [pos + 2] = vslot (); code [pos + 3] = (guint16) (CALLEE_ITEM + rnd () % 2);
			pos += 4;
			continue;
		}
		pos += emit_op (code, pos, pure_ops [rnd () % npure], k - i);
	}
	starts [nst++] = pos;
	code [pos++] = MINT_SUB1_I4; code [pos++] = LOOP_SLOT; code [pos++] = LOOP_SLOT;
	starts [nst++] = pos;
	code [pos++] = MINT_BGT_I4_SP; code [pos++] = LOOP_SLOT; code [pos++] = ZERO_SLOT; code [pos] = (guint16) (gint16) (3 - pos + 3); pos++;
	int end = pos;
	code [pos++] = MINT_NIY; code [pos++] = MINT_NIY;
	for (int s = 0; s < nst - 2; s++) {
		int at_ = starts [s], op = code [at_], len = mono_interp_oplen [op];
		MintOpArgType ty = mono_interp_opargtype [op];
		if (ty != MintOpShortBranch && ty != MintOpShortAndShortBranch && ty != MintOpBranch)
			continue;
		int choice = (int) (rnd () % (nst - 1 - s));
		int target = s + 1 + choice < nst - 1 ? starts [s + 1 + choice] : end;
		if (rnd () % 8 == 0) target = end + 1;
		int off = target - at_;
		if (ty == MintOpBranch) { code [at_ + len - 2] = (guint16) off; code [at_ + len - 1] = (guint16) ((guint32) off >> 16); }
		else code [at_ + len - 1] = (guint16) (gint16) off;
	}
	p->end = end; p->len = pos;
	memset (&p->im, 0, sizeof p->im); memset (&p->ji, 0, sizeof p->ji);
	p->ji.code_start = code; p->ji.code_size = (guint32) (pos * 2);
	p->im.jinfo = &p->ji; p->im.alloca_size = FRAME; p->im.data_items = ev_card ? ev_items : items;
	p->sd = sj_seed_new (SJ_K_ENTRY, 0, 0, 0);
	p->sd->threshold = 1 + (gint32) (rnd () % 3);
	if (ev_card)
		rng_s = rng_keep;
	g_free (p->sh); p->sh = NULL; p->sh_code = NULL; p->sh_len = 0; p->sh_id = 0;
	ev_gens++;
}

static inline guint32 ev_id (SjSeed *sd, SjTrace *t) { return ((guint32) sd->evictions << 16) | ((guint32) t->x->recompiles << 8) | 1u; }

/* after a window: the copy of every newly published code; before a run: the code against its copy */
static void
ev_shadows (void)
{
	for (int s = 0; s < EV_NPROG; s++) {
		EvProg *p = &ev_prog [s];
		SjTrace *t = p->sd->t;
		if (!t || !t->x || !t->code) {
			g_free (p->sh); p->sh = NULL; p->sh_code = NULL; p->sh_id = 0;
			continue;
		}
		if (p->sh_code == t->code && p->sh_id == ev_id (p->sd, t))
			continue;
		g_free (p->sh);
		p->in_hole = (guint32) ((guint8 *) t->code - sj_block) < ev_b0;
		p->sh_len = t->x->pub_bytes;
		p->sh = (guint8 *) g_malloc (p->sh_len + 1);
		memcpy (p->sh, t->code, p->sh_len);
		p->sh_code = t->code; p->sh_id = ev_id (p->sd, t);
	}
}
static void
ev_shadow_check (void)
{
	for (int s = 0; s < EV_NPROG; s++) {
		EvProg *p = &ev_prog [s];
		SjTrace *t = p->sd->t;
		if (t && t->x && t->code && p->sh && p->sh_code == t->code && p->sh_id == ev_id (p->sd, t) && memcmp (p->sh, t->code, p->sh_len))
			ev_shadow_bad++;
	}
}

typedef struct { guint32 off, len; } EvR;
static int ev_cmp_r (const void *a, const void *b) { guint32 x = ((const EvR *) a)->off, y = ((const EvR *) b)->off; return x < y ? -1 : x > y; }
/* the block below the bump pointer: live code + free + dirty + retired + the veneer islands, no overlap, no hole */
static void
ev_tile (void)
{
	static EvR r [EV_NPROG * 4 + 4096];
	int n = 0;
	for (SjSeedChunk *c = sj_seeds; c; c = c->next)
		for (gint32 i = 0; i < c->n; i++) {
			SjTrace *t = c->seeds [i].t;
			if (t && t->x && t->code && n < (int) G_N_ELEMENTS (r) - 8) { r [n].off = (guint32) ((guint8 *) t->code - sj_block); r [n++].len = t->x->pub_bytes; }
		}
	SjRanges *ls [3] = { &sj_free_l, &sj_dirty_l, &sj_retired_l };
	for (int l = 0; l < 3; l++)
		for (int i = 0; i < ls [l]->n && n < (int) G_N_ELEMENTS (r) - 8; i++) { r [n].off = ls [l]->r [i].off; r [n++].len = ls [l]->r [i].len; }
	qsort (r, (size_t) n, sizeof (EvR), ev_cmp_r);
	guint32 at = 0, gaps = 0, bump = sj_stage_base + sj_stage_used;
	for (int i = 0; i < n; i++) {
		if (r [i].off < at) { ev_tile_bad++; return; }   /* two ranges overlap */
		if (r [i].off > at) gaps += r [i].off - at;
		at = r [i].off + r [i].len;
	}
	if (at > bump) { ev_tile_bad++; return; }
	gaps += bump - at;
	/* the only bytes in no list: the veneer island (8) and the islands lost with a failed window (8 each) */
	if (gaps != 8u * (1u + sj_st.veneer_restaged) && !(sj_veneer_off == 0xffffffffu && gaps == 8u * sj_st.veneer_restaged))
		ev_tile_bad++;
}

static void
ev_drain (int fail_window)
{
	ev_b0 = sj_stage_base;
	while (sj_qhead != sj_qtail) {
		SjTrace *q = sj_q [sj_qhead++ % SJ_QCAP];
		sj_stage_veneers ();
		sj_compile_one (q);
		/* (each queue request posted the compiler thread's semaphore; the harness is that thread) */
		mono_os_sem_timedwait (&sj_sem, 0, MONO_SEM_FLAGS_NONE);
	}
	if (fail_window)
		sj_harness_fail_open = 1;
	sj_publish ();
	sj_reclaim ();
	sj_harness_fail_open = 0;
	sj_room_update ();
	ev_shadows ();
	ev_drains++;
}

/* an eviction pass from inside the mock callee: the program in progress must stay as it is */
static void
ev_hook (void)
{
	if (ev_cur < 0 || rnd () % 150)
		return;
	EvProg *p = &ev_prog [ev_cur];
	SjSeed *sd = p->sd;
	SjTrace *t = sd->t;
	gpointer code = t ? t->code : NULL;
	int st = sd->state, o [SJ_EV_OUT_N];
	ev_nfake = 0;
	sj_evict_pass (SJ_EV_ALL, o);
	ev_inner++;
	if (ev_in_trace && o [8])
		ev_inner_code_held++;
	if (sd->t != t || sd->state != st || (t && t->code != code)) {
		if (ev_negctl) {
			sj_out ("SJTEST PASS: evict-inject (the negative control: SHEPHERD_JIT_EVICT_NEGCTL, the stacks not read) -- INJECTED FAULT DETECTED, as it must be: "
				"a pass from inside the mock callee evicted the program in progress (state %d -> %d, trace %p -> %p) after %llu passes\n",
				st, sd->state, (void *) t, (void *) sd->t, (unsigned long long) (ev_inner + ev_passes));
			exit (0);
		}
		ev_inner_bad++;
	}
	sj_reclaim ();   /* (what the pass evicted is poisoned at once: a trace wrongly evicted would run into it on its return) */
	sj_room_update ();
}

/* a pass between drives: up to three programs held by a word a stack could hold; what must stay stays, what went is as the transform left it */
static MONO_NEVER_INLINE void
ev_pass (int mode, int arm)
{
	static struct { SjTrace *t; gpointer code; int st, held, was; guint32 off, len; } sn [EV_NPROG];
	for (int s = 0; s < EV_NPROG; s++) {
		SjSeed *sd = ev_prog [s].sd;
		SjTrace *t = sd->t;
		sn [s].t = t; sn [s].code = t ? t->code : NULL; sn [s].st = sd->state; sn [s].held = 0;
		sn [s].was = t && t->x && t->code && (sd->state == SJ_S_LIVE || sd->state == SJ_S_MONITOR);
		sn [s].off = sn [s].code ? (guint32) ((guint8 *) t->code - sj_block) : 0; sn [s].len = sn [s].code ? t->x->pub_bytes : 0;
	}
	ev_nfake = 0;
	for (int j = 0; j < 3; j++) {
		int s = (int) (rnd () % EV_NPROG);
		if (!sn [s].was || sn [s].held)
			continue;
		SjTrace *t = sn [s].t;
		switch (rnd () % 3) {
		case 0: ev_fake [ev_nfake++] = ((gsize) t->code + 2 * (rnd () % (t->x->pub_bytes / 2))) | 1; break;   /* a return address / the fn */
		case 1: ev_fake [ev_nfake++] = (gsize) t + (rnd () % sizeof (SjTrace)); break;
		default: ev_fake [ev_nfake++] = (gsize) t->x + (rnd () % sizeof (SjTraceK9)); break;
		}
		sn [s].held = 1;
	}
	if (arm) {
		sj_clock (ev_frame, TRUE);
		/* (verify round) every compiled LIVE / MONITOR trace is armed now -- the harness has no other thread, so none is in another
		 * wrapper's hands -- through the fn its state goes with: the monitor for a MONITOR trace, its code for a LIVE one */
		for (int s = 0; s < EV_NPROG; s++) {
			SjSeed *sd = ev_prog [s].sd;
			SjTrace *t = sd->t;
			if (!t || !t->x || !t->code || (sd->state != SJ_S_LIVE && sd->state != SJ_S_MONITOR))
				continue;
			ev_arm_checked++;
			SjFn want = sd->state == SJ_S_MONITOR ? sj_monitor : sj_run_fn (t);
			if (sd->fn != sj_touch || t->x->arm_fn != want)
				ev_arm_bad++;
			if (sd->state == SJ_S_MONITOR)
				ev_mon_armed++;
		}
	}
	if (arm == 2)
		sj_area_frame = ev_frame;   /* (as a handoff's sweep: the area pass below takes what is armed up to it) */
	sj_frame_now = ev_frame;
	int o [SJ_EV_OUT_N];
	sj_evict_pass (mode, o);
	ev_passes++;
	int gone = 0, left = 0;
	for (int s = 0; s < EV_NPROG; s++) {
		EvProg *p = &ev_prog [s];
		SjSeed *sd = p->sd;
		if (!sn [s].was)
			continue;
		gboolean evicted = sd->t == NULL && sd->state == SJ_S_COUNTING;
		if (evicted) {
			gone++;
			if (sn [s].held) {
				if (ev_negctl) {
					ev_detected++;
					sj_out ("SJTEST PASS: evict-inject (the negative control: SHEPHERD_JIT_EVICT_NEGCTL, the stacks not read) -- INJECTED FAULT DETECTED, as it must be: "
						"a pass evicted a program a stack word held, after %llu passes\n", (unsigned long long) (ev_inner + ev_passes));
					exit (0);
				}
				ev_bad++;
			}
			if (sd->fn != sj_skip || sd->hits != 0 || p->code [0] != MINT_SJ_ENTRY || sd->threshold != sj_ev_reheat || !sd->evictions)
				ev_seed_bad++;
			ev_evicted_seen++;
			if (sn [s].st == SJ_S_MONITOR)
				ev_mon_evicted++;
		} else {
			if (sd->t != sn [s].t || sd->state != sn [s].st || sn [s].t->code != sn [s].code)
				ev_bad++;   /* (neither evicted nor as it was) */
			if (sn [s].held)
				ev_held_ok++;
			else if (mode == SJ_EV_ALL)
				left++;
		}
	}
	if (gone != o [2])
		ev_bad++;
	/* ALL: whatever was left without a word of ours is one the pass says it found on the harness's real stack or in the queue */
	if (mode == SJ_EV_ALL && left > o [1] - o [2] - o [4] - o [6]) {
		ev_unexpected_left += (guint64) left;
		ev_bad++;
	}
	int fail = rnd () % 7 == 0;
	if (fail)
		sj_harness_fail_open = 1;
	sj_reclaim ();
	sj_harness_fail_open = 0;
	sj_room_update ();
	if (!sj_dirty_l.n) {
		/* the poison window passed: every range this pass gave back holds the poison */
		for (int s = 0; s < EV_NPROG; s++) {
			if (!sn [s].was || ev_prog [s].sd->t || ev_prog [s].sd->state != SJ_S_COUNTING)
				continue;
			const guint8 *c = sj_block + sn [s].off;
			int ok = 1;
			for (guint32 j = 0; j + 1 < sn [s].len && ok; j += 2)
				ok = c [j] == 0xfe && c [j + 1] == 0xde;
			if (ok) ev_poison_ok++; else ev_poison_bad++;
		}
	}
	ev_shadows ();
	ev_shadow_check ();
	ev_tile ();
}

/* one dispatch of a program's entry opcode, as the interpreter's two handlers do it; a run of compiled code is compared with the walker */
static MONO_NEVER_INLINE void
ev_drive (int s, InterpFrame *fr, ThreadContext *ctx)
{
	EvProg *p = &ev_prog [s];
	SjSeed *sd = p->sd;
	fr->imethod = &p->im;
	mock_code = p->code; mock_code_end = p->code + p->len;
	ev_cur = s;
	if (p->code [0] == MINT_SJ_ENTRY) {
		if (++sd->hits >= sd->threshold && sd->state == SJ_S_COUNTING)
			mono_shepjit_queue (sd, p->code, &p->im);
		ev_cur = -1;
		return;
	}
	if (p->code [0] != MINT_SJ_ENTER) {
		ev_cur = -1;
		return;   /* (MINT_SJ_NOP: switched off) */
	}
	SjTrace *t = sd->t;
	SjFn f = sd->fn;
	gboolean traced = f != sj_skip && f != sj_record;
	fill_frame (FRAME, FALSE);
	memcpy (fx, f0, FRAME);
	ctx->has_resume_state = 0;
	if (traced && p->sh && p->sh_code == t->code && p->sh_id == ev_id (sd, t) && memcmp (p->sh, t->code, p->sh_len))
		ev_shadow_bad++;
	ev_in_trace = traced;
	ptrdiff_t rt = f (fr, fx, t, ctx);
	ev_in_trace = 0;
	if (!traced) {
		if (rt & 1)
			mono_shepjit_slow_exit (t, rt, fr, fx, ctx);   /* (the recorder's call left a resume state) */
		mono_polling_required = 0;
		ctx->has_resume_state = 0;
		ev_cur = -1;
		return;
	}
	memcpy (fb, fx, FRAME);
	memcpy (fx, f0, FRAME);
	ctx->has_resume_state = 0;
	int wstop = 0;
	const guint16 *wip = sj_walk9 (fr, fx, ctx, t, p->code, &wstop);
	mono_polling_required = 0;
	gboolean is_trap = FALSE;
	for (int ti = 1; t->x->traps && ti <= t->x->traps [0].slot; ti++)
		if (t->x->traps [ti].slot == (guint16) (wip - p->code))
			is_trap = TRUE;
	int bad = 0;
	if (((rt & 1) != 0) != (wstop || is_trap)) {
		ev_odd_bad++;
		bad = 1;
	}
	if ((rt & ~(ptrdiff_t) 1) != (wip - p->code) * 2)
		bad = 1;
	for (int i = 0; i < FRAME && !bad; i++)
		if (fx [i] != fb [i])
			bad = 1;
	ev_cmp++;
	ev_cmp_bad += (guint64) bad;
	if (t->x->cflags & SJ_C_FRAMED) {
		ev_cmp_framed++;
		if (p->in_hole && p->sh_code == t->code)
			ev_cmp_framed_hole++;   /* (its BLs re-aimed at the hole's address) */
	}
	if (sd->evictions)
		ev_cmp_relife++;
	if ((rt & 1) && !wstop && is_trap) {
		ctx->has_resume_state = 0;
		mono_shepjit_slow_exit (t, rt, fr, fx, ctx);   /* (counted, its path recorded by the walker for real, requeued at the 4th exit) */
		ev_slow++;
	}
	mono_polling_required = 0;
	ctx->has_resume_state = 0;
	ev_cur = -1;
}

static int
evict_main (int programs, unsigned seed, const char *mode)
{
	gsize top_marker = 0;
	ev_stack_top = &top_marker + 1;
	ev_negctl = !strcmp (mode, "evict-inject");
	ev_card = !strcmp (mode, "card-bake") ? 1 : !strcmp (mode, "card-load") ? 2 : !strcmp (mode, "card-verify") ? 3 : !strcmp (mode, "card-stale") ? 4 : !strcmp (mode, "card-inject") ? 5 : 0;
	ev_seed0 = seed ? seed : 1;
	ev_salt = ev_card >= 4 ? 0x5a17c0deu : 0;
	rng_s = seed ? seed : 1;
	if (ev_card >= 2)
		rng_s ^= 0x00c0ffeeu;   /* (another process: another order of everything but the programs themselves) */
	setenv ("SHEPHERD_JIT", "1", 1);
	setenv ("SHEPHERD_JIT9", "1", 1);
	setenv ("SHEPHERD_JIT_CALLS", "1", 1);
	setenv ("SHEPHERD_JIT_INTRINSICS", "0", 1);
	setenv ("SHEPHERD_JIT_MONITOR", "4", 1);
	int uid = sceKernelAllocMemBlockForVM ("sjtest-code", 4 * 1024 * 1024);
	void *base = NULL;
	if (uid < 0 || sceKernelGetMemBlockBase (uid, &base) < 0) { sj_out ("SJTEST FAIL no ForVM block (0x%08x)\n", uid); return 1; }
	mono_shepjit_set_block (uid, base, EV_BLOCK);
	mono_shepjit_set_call_helper (mock_jit_call);
	/* [0] on, poison, grace, clock, every, handoff, deep, negctl, side, reheat, low KiB, target KiB, ladder, idle */
	int cfg [SJ_EV_CFG_N] = { 1, 1, 100, 200, 0, 1, 0, ev_negctl, 1, 2, 4, 8, 2, 400 };
	mono_shepjit_evict_config (cfg, SJ_EV_CFG_N);
	if (ev_card) {
		int cc [SJ_CARD_CFG_N] = { ev_card >= 2, ev_card == 3, ev_card == 1, ev_card == 5 };
		/* (the blob as the BOOT blob: the tier opens it itself at its init, as it opens an app's _boot.sjc) */
		mono_shepjit_card_config (cc, SJ_CARD_CFG_N, "ux0:data/sjcard.sjb", "sjtest", ev_card >= 2 ? "ux0:data/sjcard.sjc" : NULL);
		sj_harness_key = ev_key;
	}
	mono_shepjit_init ();
	if (mono_shepjit_mode != 1 || !sj_evict_on || !sj_calls) { sj_out ("SJTEST FAIL the tier / eviction did not initialise\n"); return 1; }
	int card_slot = 0, card_o [4] = { 0, 0, 0, 0 };
	if (ev_card == 1 && !sj_card_baking) { sj_out ("SJTEST FAIL card-bake: the bake file could not be made\n"); return 1; }
	if (ev_card >= 2) {
		card_slot = mono_shepjit_card_boot (card_o);
		if (!card_slot) { sj_out ("SJTEST FAIL %s: the blob ux0:data/sjcard.sjc was refused (reason %d)\n", mode, card_o [3]); return 1; }
	}
	if (ev_card) {
		/* the statics and the vtable behind the data items. The bake's process: the harness's static heap. Another process: a table, a
		 * vtable and statics somewhere else (the same values), and the static heap -- where the first process's addresses point -- holds
		 * other values: a relocation that kept an old address loads those */
		((MonoVTable *) vt_mem [0])->initialized = 1;
		guint8 *st = heap + H_STATIC;
		ev_items = items;
		if (ev_card >= 2) {
			(void) g_malloc (3072 + (seed % 61) * 16);   /* (the programs below land elsewhere) */
			ev_items = g_new0 (gpointer, 2 + 16 + 4 + 5) + 5;
			guint8 *vt = (guint8 *) g_malloc0 (sizeof (vt_mem [0]) + 24) + 8;
			memcpy (vt, vt_mem [0], sizeof (vt_mem [0]));
			st = (guint8 *) g_malloc0 (16 * 8 + 40) + 16;
			ev_items [0] = vt;
			for (int i = 0; i < 16; i++) { guint64 v = ~(0x0123456789abcdefull * (guint64) (i + 3)); memcpy (heap + H_STATIC + 8 * i, &v, 8); }
			((MonoVTable *) vt_mem [0])->initialized = 0;   /* (a stale vtable address makes the trace leave at once: seen as a different exit) */
		} else
			ev_items [0] = vt_mem [0];
		for (int i = 0; i < 16; i++) {
			guint64 v = 0x0123456789abcdefull * (guint64) (i + 3);
			memcpy (st + 8 * i, &v, 8);
			ev_items [2 + i] = st + 8 * i;
		}
	}
	sj_stage = (guint8 *) g_malloc (SJ_STAGE_CAP);
	sj_scratch = (guint8 *) g_malloc (SJ_SCRATCH_CAP);
	sj_batch = g_new0 (SjTrace *, SJ_BATCH_CAP);
	sj_hseg = g_new0 (SjHoleSeg, SJ_BATCH_CAP);
	sj_work_alloc ();
	sj_thread_started = 1;
	sj_want_cmap = 1;
	mock_sets_resume = 1;
	sj_harness_scan = ev_scan;
	mock_hook = ev_hook;
	for (int op = 0; op < MINT_LASTOP; op++)
		if (sj_compiles (op) && is_pure (op) && npure < (int) G_N_ELEMENTS (pure_ops))
			pure_ops [npure++] = op;
	for (int i = 0; i < NCALLEE; i++) {
		fake_method [i] = (MonoMethod *) fake_method_mem [i];
		callee_im [i].method = fake_method [i];
		items [CALLEE_ITEM + i] = &callee_im [i];
		if (ev_card)
			ev_items [CALLEE_ITEM + i] = &callee_im [i];
	}
	static InterpFrame fr;
	static ThreadContext ctx;
	fr.stack = (stackval *) fx;
	mock_frame = &fr; mock_ctx = &ctx;
	ev_prog = g_new0 (EvProg, EV_NPROG);
	for (int s = 0; s < EV_NPROG; s++)
		ev_gen (&ev_prog [s]);
	int beats = 0, handoffs = 0;
	guint64 beat_passes = 0;
	for (int round = 0; round < programs; round++) {
		int s = (int) (rnd () % 4 ? rnd () % (EV_NPROG / 3) : rnd () % EV_NPROG);
		EvProg *p = &ev_prog [s];
		/* a new program behind a new seed: where the old seed has no trace, or was switched off for good (too short, not worth it, its
		 * window failed) -- the old seed stays in its chunk, and a switched-off trace's dead code waits for a pass */
		if ((!p->sd->t && p->sd->state != SJ_S_RECORD && p->sd->state != SJ_S_QUEUED && rnd () % 12 == 0) || (p->code [0] == MINT_SJ_NOP && rnd () % 4 == 0))
			ev_gen (p);
		int reps = 1 + (int) (rnd () % 6);
		for (int r = 0; r < reps; r++)
			ev_drive (s, &fr, &ctx);
		if (rnd () % 3 == 0)
			ev_drain (rnd () % 29 == 0);
		if (rnd () % 80 == 0) {
			static const int modes [8] = { SJ_EV_ALL, SJ_EV_AREA, SJ_EV_IDLE, SJ_EV_COLD, SJ_EV_COLD, SJ_EV_PRESSURE, SJ_EV_PRESSURE, SJ_EV_DEAD };
			int m = modes [rnd () % 8];
			ev_pass (m, m == SJ_EV_ALL || m == SJ_EV_DEAD || rnd () % 3 ? 0 : 1 + (int) (rnd () % 2));
		}
		if (rnd () % 16 == 0) {
			/* the host's heartbeat: the policy's own passes (the area's grace, the pressure pass, the ladder's step) and the clock */
			int o [SJ_EV_OUT_N];
			ev_frame += 50;
			beats++;
			ev_nfake = 0;
			if (mono_shepjit_evict_beat (ev_frame, rnd () % 64 == 0 ? 3 : 0, o))
				beat_passes++;
			sj_reclaim ();
			sj_room_update ();
			ev_shadows ();
			ev_shadow_check ();
			ev_tile ();
		}
		if (rnd () % 400 == 0) {
			int o [SJ_EV_OUT_N];
			ev_nfake = 0;
			mono_shepjit_evict_area (ev_frame, o);
			handoffs++;
		}
	}
	ev_drain (0);
	ev_tile ();
	ev_shadow_check ();
	/* PHASE 2: no pass at all until the block is full. An entry point that turns hot then is NOT switched off (kit 14.4 switched it off for
	 * the session): it counts on and asks for a pressure pass; the next heartbeat's pass (every running trace armed, none run since) makes
	 * room, and the compiles go on */
	int p2_ok = 0, p2_mode = 0, p2_evicted = 0;
	if (!ev_negctl) {
		guint32 fw0 = sj_st.ev_full_wait;
		mock_hook = NULL;
		for (int round = 0; round < 40000 && sj_st.ev_full_wait == fw0; round++) {
			int s = (int) (rnd () % EV_NPROG);
			if (ev_prog [s].code [0] == MINT_SJ_NOP)
				ev_gen (&ev_prog [s]);
			for (int r = 0; r < 3; r++)
				ev_drive (s, &fr, &ctx);
			if (rnd () % 3 == 0)
				ev_drain (0);
		}
		ev_drain (0);
		ev_tile ();
		if (sj_st.ev_full_wait > fw0 && sj_pressure_req) {
			int o [SJ_EV_OUT_N];
			guint32 c0 = sj_st.compiled;
			sj_clock (ev_frame, TRUE);
			sj_ev_press_after = 0;
			sj_area_pending = 0;
			ev_nfake = 0;
			ev_frame += 50;
			p2_mode = mono_shepjit_evict_beat (ev_frame, 0, o);
			p2_evicted = o [2];
			sj_reclaim ();
			sj_room_update ();
			for (int round = 0; round < 4000; round++) {
				int s = (int) (rnd () % EV_NPROG);
				if (ev_prog [s].code [0] == MINT_SJ_NOP)
					ev_gen (&ev_prog [s]);
				for (int r = 0; r < 3; r++)
					ev_drive (s, &fr, &ctx);
				if (rnd () % 3 == 0)
					ev_drain (0);
			}
			ev_drain (0);
			ev_tile ();
			ev_shadow_check ();
			p2_ok = p2_mode == SJ_EV_PRESSURE + 1 && p2_evicted > 0 && sj_st.compiled > c0 && sj_st.full_off == 0;
		}
	}
	/* PHASE 3 (verify round): a pass newlib refuses its lists serves nothing. The memory ladder at level 3 (its step: every armed trace
	 * goes) and the next pass refused its lists: that heartbeat's cold pass judges nothing (out [20]), the level stays unserved, no pass
	 * runs before the back-off, and the first heartbeat after it runs the cold pass -- the step is not lost */
	int p3_ok = 0, p3_m1 = 0, p3_m2 = 0, p3_m3 = 0, p3_short = 0, p3_ev = 0;
	if (!ev_negctl) {
		int o [SJ_EV_OUT_N];
		mock_hook = NULL;
		ev_drain (0);
		sj_clock (ev_frame, TRUE);
		sj_area_pending = 0; sj_area_next = 0; sj_pressure_req = 0; sj_ev_level_served = 0;
		sj_ev_press_after = ev_frame + 1000000;   /* (the pressure rule out of the way: this phase asks for the ladder's step) */
		ev_nfake = 0;
		guint32 r0 = sj_st.ev_retry;
		ev_frame += 50;
		sj_harness_lists_fail = 1;
		p3_m1 = mono_shepjit_evict_beat (ev_frame, 3, o);
		p3_short = o [20];
		int served1 = sj_ev_level_served;
		sj_reclaim (); sj_room_update ();
		int back = sj_ev_retry_after - ev_frame;
		ev_frame += back > 1 ? back / 2 : 0;
		p3_m2 = back > 1 ? mono_shepjit_evict_beat (ev_frame, 3, o) : 0;
		ev_frame = sj_ev_retry_after;
		p3_m3 = mono_shepjit_evict_beat (ev_frame, 3, o);
		p3_ev = o [2];
		sj_reclaim (); sj_room_update ();
		ev_tile ();
		p3_ok = p3_m1 == SJ_EV_COLD + 1 && p3_short && served1 < 3 && back > 1 && p3_m2 == 0 && p3_m3 == SJ_EV_COLD + 1 && !o [20] && p3_ev > 0 &&
			sj_ev_level_served == 3 && sj_st.ev_retry == r0 + 1 && !sj_harness_lists_fail;
		sj_ev_press_after = 0;
	}
	char rep [4096];
	mono_shepjit_report (rep, sizeof rep);
	char *k15 = strstr (rep, "; kit 15 evict");
	if (ev_card) {
		/* the card modes' own verdict: nothing disagreed anywhere (every check of the eviction harness ran on attached code too), and the
		 * store did what the mode asks */
		char crep [2048];
		mono_shepjit_card_end ();
		mono_shepjit_card_report (crep, sizeof crep);
		guint64 cm = ev_bad + ev_inner_bad + ev_cmp_bad + ev_odd_bad + ev_shadow_bad + ev_tile_bad + ev_poison_bad + ev_seed_bad + mock_bad_args;
		guint64 rd = sj_cs.rel [SJR_DATA_LO] + sj_cs.rel [SJR_DATA_HI], ri = sj_cs.rel [SJR_IP_LO] + sj_cs.rel [SJR_IP_HI], rb = sj_cs.rel [SJR_BL];
		int ok = 0;
		const char *want = "";
		switch (ev_card) {
		case 1: ok = !cm && sj_cs.baked > 100 && !sj_cs.bake_failed && sj_st.ev_unhooked && sj_st.recompiled; want = "records baked, with evictions and recompiles under way"; break;
		case 2: ok = !cm && sj_cs.attached > 100 && sj_cs.reattached > 0 && rd && ri && rb && sj_st.ev_reused && sj_st.ev_unhooked && sj_st.recompiled && !sj_cs.io && ev_slow;
			want = "traces attached (data, ip and BL relocations; into holes; attached again after an eviction; trapped and recompiled by the JIT), none disagreed"; break;
		case 3: ok = !cm && sj_cs.attached > 100 && sj_cs.verify_ok > 100 && !sj_cs.verify_bad && rd && ri && rb; want = "every attach byte for byte the JIT's own compile from the blob's record"; break;
		case 4: ok = !cm && !sj_cs.attached && sj_cs.hash_miss > 100 && sj_st.compiled > 100; want = "other programs under the same keys: every entry refused by the IR hash, the JIT's own path taken"; break;
		case 5:
			if (cm && sj_cs.attached) {
				sj_out ("SJTEST PASS: card-inject (the negative control: other programs under the same keys, the IR hash NOT compared) -- INJECTED FAULT DETECTED, as it must be: "
					"%u records attached to programs they were not made of; %llu runs disagreed with the walker, %llu bad call arguments, %llu odd-bit errors\n",
					sj_cs.attached, (unsigned long long) ev_cmp_bad, (unsigned long long) mock_bad_args, (unsigned long long) ev_odd_bad);
				return 0;
			}
			sj_out ("SJTEST FAIL: card-inject (the negative control) -- INJECTED FAULT NOT DETECTED (%u attached, %llu disagreements): the harness's checks are broken\n",
				sj_cs.attached, (unsigned long long) cm);
			return 1;
		}
		sj_out ("SJTEST %s: %s, %d rounds, seed %u, %d programs live in a %d KiB block (%llu generated, blob %d entries); wanted: %s | %llu runs of compiled code against the "
			"walker, %llu disagreed, %llu odd-bit errors, %llu bad call arguments; eviction's checks: %llu / %llu / %llu / %llu / %llu / %llu (held one evicted, in progress "
			"evicted, published code changed, block not tiled, not poisoned, seed not reset); evicted %u, into holes %u, compiled by the JIT %u (recompiled %u), slow exits %llu\n",
			ok ? "PASS" : "FAIL", mode, programs, (unsigned) seed, EV_NPROG, EV_BLOCK / 1024, (unsigned long long) ev_gens, card_o [0], want, (unsigned long long) ev_cmp,
			(unsigned long long) ev_cmp_bad, (unsigned long long) ev_odd_bad, (unsigned long long) mock_bad_args, (unsigned long long) ev_bad, (unsigned long long) ev_inner_bad,
			(unsigned long long) ev_shadow_bad, (unsigned long long) ev_tile_bad, (unsigned long long) ev_poison_bad, (unsigned long long) ev_seed_bad, sj_st.ev_unhooked,
			sj_st.ev_reused, sj_st.compiled - sj_cs.attached, sj_st.recompiled, (unsigned long long) ev_slow);
		sj_out ("SJTEST card runtime: %s\n", crep);
		return ok ? 0 : 1;
	}
	if (ev_negctl) {
		sj_out ("SJTEST FAIL: evict-inject (the negative control) -- INJECTED FAULT NOT DETECTED in %d rounds: the harness's checks are broken\n", programs);
		return 1;
	}
	guint64 mism = ev_bad + ev_inner_bad + ev_cmp_bad + ev_odd_bad + ev_shadow_bad + ev_tile_bad + ev_poison_bad + ev_seed_bad + mock_bad_args + ev_arm_bad;
	/* every path under test ran */
	int ran = sj_st.ev_unhooked && sj_st.ev_reused && sj_st.ev_republished && sj_st.ev_held_code && sj_st.ev_held_data && sj_st.ev_dead && sj_st.ev_retired_bytes &&
		sj_st.ev_poison_windows && sj_st.ev_poison_failed && sj_st.ev_full_wait && sj_st.ev_passes [SJ_EV_AREA] && sj_st.ev_passes [SJ_EV_PRESSURE] &&
		sj_st.ev_passes [SJ_EV_COLD] && sj_st.ev_passes [SJ_EV_ALL] && sj_st.ev_passes [SJ_EV_IDLE] && sj_st.ev_touched && sj_st.ev_side_freed && sj_st.windows_failed && sj_st.recompiled &&
		ev_inner && ev_inner_code_held && ev_held_ok && ev_poison_ok && ev_cmp && ev_slow && beat_passes && p2_ok &&
		ev_arm_checked && ev_mon_armed && ev_mon_evicted && sj_st.ev_arm_mon_sum && p3_ok && ev_cmp_framed_hole && ev_cmp_relife;
	if (!ran)
		mism++;
	sj_out ("SJTEST %s: evict, %d rounds, seed %u, %d programs live in a %d KiB block (%llu generated); %llu runs of compiled code against the walker, %llu disagreed, "
		"%llu odd-bit errors, %llu bad call arguments; passes between drives %llu (held on purpose and kept %llu; evicted and checked %llu; a held one evicted or a "
		"program neither evicted nor as it was %llu; seeds not as the transform left them %llu); passes from inside the mock callee %llu (the program in progress "
		"evicted %llu; its code found on the real stack %llu times); poisoned ranges checked %llu (not poisoned %llu); published code changed under a trace %llu; "
		"the block not tiled %llu; heartbeats %d (%llu passes of the policy's), handoffs %d; drains %llu; slow exits %llu; every path ran: %s\n",
		mism ? "FAIL" : "PASS", programs, (unsigned) seed, EV_NPROG, EV_BLOCK / 1024, (unsigned long long) ev_gens, (unsigned long long) ev_cmp,
		(unsigned long long) ev_cmp_bad, (unsigned long long) ev_odd_bad, (unsigned long long) mock_bad_args, (unsigned long long) ev_passes,
		(unsigned long long) ev_held_ok, (unsigned long long) ev_evicted_seen, (unsigned long long) ev_bad, (unsigned long long) ev_seed_bad,
		(unsigned long long) ev_inner, (unsigned long long) ev_inner_bad, (unsigned long long) ev_inner_code_held, (unsigned long long) ev_poison_ok,
		(unsigned long long) ev_poison_bad, (unsigned long long) ev_shadow_bad, (unsigned long long) ev_tile_bad, beats, (unsigned long long) beat_passes, handoffs,
		(unsigned long long) ev_drains, (unsigned long long) ev_slow, ran ? "yes" : "NO");
	sj_out ("SJTEST evict phase 2 (no pass until the block is full): an entry point hot with the block full counts on and is not switched off, the heartbeat's "
		"pressure pass (mode %d, %d traces evicted) makes room and the compiles go on: %s\n", p2_mode - 1, p2_evicted, p2_ok ? "yes" : "NO");
	sj_out ("SJTEST evict (verify round): compared runs of framed traces %llu (placed into a hole, their BLs re-aimed: %llu), of a later "
		"life %llu\n", (unsigned long long) ev_cmp_framed, (unsigned long long) ev_cmp_framed_hole, (unsigned long long) ev_cmp_relife);
	sj_out ("SJTEST evict (verify round): armed traces checked %llu (not armed through the fn of their state %llu), MONITOR traces armed %llu and evicted %llu; "
		"phase 3 (newlib refuses a pass its lists): the ladder's cold pass %d judged nothing %d, a heartbeat inside the back-off %d (0 = none), after it %d "
		"(%d traces evicted), the level served %d: %s; a later life switched off %u (no 'N' written), compiled with no place %u\n",
		(unsigned long long) ev_arm_checked, (unsigned long long) ev_arm_bad, (unsigned long long) ev_mon_armed, (unsigned long long) ev_mon_evicted,
		p3_m1 - 1, p3_short, p3_m2, p3_m3 - 1, p3_ev, sj_ev_level_served, p3_ok ? "yes" : "NO", sj_st.ev_relife_off, sj_st.ev_noplace);
	sj_out ("SJTEST evict runtime: compiled %u (recompiled %u), windows %u (%u failed), block full %u, short %u, not worth it %u%s\n", sj_st.compiled, sj_st.recompiled,
		sj_st.batches, sj_st.windows_failed, sj_st.full_off, sj_st.short_off, sj_st.penalty_off, k15 ? k15 : "; NO kit 15 part in the report");
	return mism ? 1 : 0;
}

int
main (int argc, char **argv)
{
	/* (vlx passes neither arguments nor the environment: "<programs> <seed>" come from ux0:data/sjtest.txt, which run.sh writes) */
	int programs = 20000;
	unsigned seed = 12345u;
	char mode [32] = "";
	FILE *pf = fopen ("ux0:data/sjtest.txt", "r");
	if (pf) {
		int got = fscanf (pf, "%d %u %31s", &programs, &seed, mode);
		if (got < 2) { programs = 20000; seed = 12345u; }
		fclose (pf);
	}
	/* heap-inject: heap mode with a deliberate fault -- the field offset of the first STFLD_I4 in each trace is patched 4 bytes off after
	 * compiling (the control: the heap comparison must report mismatches) */
	if (!strncmp (mode, "evict", 5) || !strncmp (mode, "card-", 5))
		return evict_main (programs, seed, mode);   /* kit 15 (card-*: the card code store, on the eviction harness) */
	gboolean inject = !strcmp (mode, "heap-inject");
	gboolean cinject = !strcmp (mode, "calls-inject");
	/* (review 2) publish-inject-wrap: the same control, but the lost island is put back only after the first window that fails after a
	 * WRAP of the block -- the case the review found the first harness could not see (the old island's bytes still at that offset) */
	gboolean pinject_wrap = !strcmp (mode, "publish-inject-wrap");
	gboolean pinject = pinject_wrap || !strcmp (mode, "publish-inject");
	gboolean pmode = pinject || !strcmp (mode, "publish") || !strcmp (mode, "publishheap");
	gboolean cmode = pmode || cinject || !strcmp (mode, "calls") || !strcmp (mode, "callsheap");
	gboolean k9 = cmode || !strcmp (mode, "k9") || !strcmp (mode, "k9heap");
	gboolean hmode = inject || !strcmp (mode, "heap") || !strcmp (mode, "k9heap") || !strcmp (mode, "callsheap") || !strcmp (mode, "publishheap");
	guint64 cinjected = 0, odd_wrong = 0, odd_runs = 0, trap_sites = 0, calls_compiled = 0, intrins_compiled = 0;
	guint64 injected = 0;
	int fsize = hmode ? HFRAME : FRAME;
	rng_s = seed ? seed : 1;
	setenv ("SHEPHERD_JIT", "1", 1);
	setenv ("SHEPHERD_JIT9", k9 ? "1" : "0", 1);
	setenv ("SHEPHERD_JIT_CALLS", cmode ? "1" : "0", 1);
	setenv ("SHEPHERD_JIT_INTRINSICS", cmode ? "1" : "0", 1);
	if (pmode)
		setenv ("SHEPHERD_JIT_MONITOR", "0", 1);   /* (published traces go LIVE at once: the slow exit records and requeues them) */
	int uid = sceKernelAllocMemBlockForVM ("sjtest-code", 4 * 1024 * 1024);
	void *base = NULL;
	if (uid < 0 || sceKernelGetMemBlockBase (uid, &base) < 0) { sj_out ("SJTEST FAIL no ForVM block (0x%08x)\n", uid); return 1; }
	mono_shepjit_set_block (uid, base, 4 * 1024 * 1024);
	mono_shepjit_set_call_helper (mock_jit_call);
	mono_shepjit_init ();
	if (mono_shepjit_mode != 1) { sj_out ("SJTEST FAIL the tier did not initialise\n"); return 1; }
	if (k9 && (!sj_k9 || (cmode && (!sj_calls || !sj_intrinsics)))) { sj_out ("SJTEST FAIL kit #9 switches did not take\n"); return 1; }
	sj_work_alloc ();
	sj_want_cmap = 1;
	guint32 used0 = 0;
	static guint8 ven [8];   /* the veneer island's 8 bytes, as the compiler thread stages them */
	wr16 (ven, 0xf8df); wr16 (ven + 2, 0xf000);
	{ guint32 a = (guint32) (gsize) mock_jit_call; memcpy (ven + 4, &a, 4); }
	if (pmode) {
		/* the compiler thread's buffers (sj_thread_start allocates them); the queue drained by the harness (no compiler thread) */
		sj_stage = (guint8 *) g_malloc (SJ_STAGE_CAP);
		sj_scratch = (guint8 *) g_malloc (SJ_SCRATCH_CAP);
		sj_batch = g_new0 (SjTrace *, SJ_BATCH_CAP);
		sj_thread_started = 1;
		mock_sets_resume = 1;
		/* every callee's getter verdict known up front (the recording walker asks for it: the fake methods have no metadata) */
		sj_getters = g_hash_table_new (NULL, NULL);
	}
	if (cmode) {
		if (!pmode) {
			/* the veneer island at the block's start, as the compiler thread stages it */
			if (SJ_OPEN () < 0 || (memcpy (base, ven, 8), SJ_SYNC (base, 8)) < 0 || SJ_CLOSE () < 0) { sj_out ("SJTEST FAIL the veneer window failed\n"); return 1; }
			sj_veneer_off = 0;
			used0 = 8;
		}
		for (int i = 0; i < NCALLEE; i++) {
			fake_method [i] = (MonoMethod *) fake_method_mem [i];
			callee_im [i].method = fake_method [i];
			if (pmode && !(hmode && i >= 2))
				g_hash_table_insert (sj_getters, fake_method [i], g_new0 (SjIntrinsic, 1));   /* (SJI_NONE: a real call) */
		}
		if (hmode) {
			/* callees 2 and 3: instance field getters of the harness object (int32 fields at 8 and 40) */
			if (!sj_getters)
				sj_getters = g_hash_table_new (NULL, NULL);
			for (int i = 2; i < 4; i++) {
				SjIntrinsic *g = g_new0 (SjIntrinsic, 1);
				g->kind = SJI_LDFLD; g->op = MINT_LDFLD_I4; g->offset = (guint16) (i == 2 ? 8 : 40);
				callee_getter [i] = 1; callee_off [i] = g->offset;
				g_hash_table_insert (sj_getters, fake_method [i], g);
			}
		}
	}
	/* the shift-by-register opcodes run C shifts whose count comes from a slot: a count >= the width is undefined in C, so the
	 * generator keeps those counts small (see below) -- the opcodes stay in */
	char left_out [256] = "";
	for (int op = 0; op < MINT_LASTOP; op++) {
		if (!sj_compiles (op))
			continue;
		if (is_pure (op)) {
			if (npure < (int) G_N_ELEMENTS (pure_ops))
				pure_ops [npure++] = op;
		} else if (hmode && heap_esize (op) && nheap < (int) G_N_ELEMENTS (heap_ops))
			heap_ops [nheap++] = op;
		else if (hmode && strlen (left_out) < sizeof left_out - 40)
			g_snprintf (left_out + strlen (left_out), sizeof left_out - strlen (left_out), " %s", mono_interp_opname (op));
	}
	static guint16 code [4096];
	static guint8 buf [65536];
	static guint8 seenbuf [SJ_SEEN_MAX / 8 + 8];
	InterpMethod im; MonoJitInfo ji; InterpFrame fr; ThreadContext ctx;
	memset (&im, 0, sizeof im); memset (&ji, 0, sizeof ji); memset (&fr, 0, sizeof fr); memset (&ctx, 0, sizeof ctx);
	im.jinfo = &ji; im.alloca_size = (guint32) fsize; fr.imethod = &im;
	fr.stack = (stackval *) fx;
	mock_frame = &fr; mock_ctx = &ctx;
	for (int i = 0; i < NCALLEE; i++)
		items [CALLEE_ITEM + i] = &callee_im [i];
	im.data_items = items;
	if (hmode) {
		((MonoVTable *) vt_mem [0])->initialized = 1;
		((MonoVTable *) vt_mem [1])->initialized = 0;
		items [0] = vt_mem [0]; items [1] = vt_mem [1];
		for (int i = 0; i < 16; i++)
			items [2 + i] = heap + H_STATIC + 8 * i;
		im.data_items = items;
	}
	guint64 heap_ops_total = 0;
	guint64 runs = 0, mism = 0, bails = 0, ends = 0, outs = 0, loops = 0, ops_total = 0, bytes_total = 0, windows = 0;
	guint32 used = used0;
	int shown = 0;
	SjTrace t;
	SjSeed ts;   /* (kit 14.4: fn / hits / state / threshold / kind live in the entry point's seed) */
	SjTraceK9 tx;
	/* publish modes' counts */
	guint64 p_rec_runs = 0, p_recorded = 0, p_notqueued = 0, p_failed_progs = 0, p_short = 0, p_checked = 0, p_runs = 0, p_bad = 0, p_slow = 0;
	guint64 p_recomp_req = 0, p_recomp_pub = 0, p_recomp_failed = 0, p_recomp_kept = 0, p_old_runs = 0, p_new_runs = 0, p_veneer_missing = 0;
	guint64 p_requeued_bad = 0, p_wraps = 0, p_switches = 0, p_windows = 0, p_undone = 0, p_framed_checked = 0, p_recomp_keptfail = 0;
	int fail_next = 1;   /* the very first window fails: the veneer island + the first trace (the review's case) */
	/* (review 2) the full block: an entry point that turns hot then is refused at once (mono_shepjit_queue: OFF_FULL, its opcode NOP, no side
	 * struct, nothing queued); a recompile then keeps its old code (forced below on some rounds by shrinking the block for one drain) */
	guint64 p_keptfull = 0, p_keptfull_bad = 0;
	int p_queue_full_ok = 0;
	if (pmode) {
		static guint16 qcode [8] = { MINT_SJ_ENTRY, 0, 0, MINT_NIY };
		SjSeed qt;   /* (kit 14.4: the queue takes the seed; a refused entry point gets no trace at all) */
		memset (&qt, 0, sizeof qt);
		qt.state = SJ_S_COUNTING; qt.threshold = 1;
		guint32 bu = sj_block_used, qh = sj_qtail;
		sj_block_used = sj_block_size - 100;
		mono_shepjit_queue (&qt, qcode, NULL);
		sj_block_used = bu;
		p_queue_full_ok = qt.state == SJ_S_OFF_FULL && qcode [0] == MINT_SJ_NOP && !qt.t && sj_qtail == qh;
	}
	/* kit 14.4 verify round: the runtime's own seed chunks and lazy trace -- sj_seed_new (the transform's hand-out), sj_decay_walk over the
	 * chunks, mono_shepjit_queue -> sj_body on a seed that has no trace yet (the record path and the queue path), and SHEPHERD_K144_JIT_LEAN=0's
	 * trace made with its seed and reused (the programs below link a seed and a trace on the stack: they never reach these) */
	int p_seeds_bad = 0, p_lazy_ok = 0, p_lean0_ok = 0, p_seed_chunks = 0, p_seeds_walked = 0;
	if (pmode) {
		enum { NSEEDS = 2 * SJ_SEED_CHUNK + 5 };
		static SjSeed *sv [NSEEDS];
		guint32 ch0 = sj_st.seed_chunks;
		gboolean empty = sj_seeds == NULL;
		for (int i = 0; i < NSEEDS; i++) {
			SjSeed *s = sj_seed_new (i % 3, 0x5000u + (guint32) i, i, i % 7 == 0 ? 'H' : 0);
			sv [i] = s;
			if (!s || s->t || s->fn != sj_skip || s->state != SJ_S_COUNTING || s->kind != (guint16) (i % 3) || s->il_offset != i || s->hits != 0 ||
			    s->threshold != (i % 7 == 0 ? 1 : mono_shepjit_threshold))
				p_seeds_bad++;
			/* side by side in a chunk, a new chunk every SJ_SEED_CHUNK seeds */
			if (i > 0 && empty && (i % SJ_SEED_CHUNK ? s != sv [i - 1] + 1 : s == sv [i - 1] + 1))
				p_seeds_bad++;
		}
		p_seed_chunks = (int) (sj_st.seed_chunks - ch0);
		if (empty && p_seed_chunks != (NSEEDS + SJ_SEED_CHUNK - 1) / SJ_SEED_CHUNK)
			p_seeds_bad++;
		for (SjSeedChunk *c = sj_seeds; c; c = c->next) {
			p_seeds_walked += c->n;
			for (gint32 i = 0; i < c->n; i++)
				c->seeds [i].hits = 64;
		}
		if (empty && p_seeds_walked != NSEEDS)
			p_seeds_bad++;
		/* the decay halves the COUNTING seeds with a threshold above 1 and nothing else */
		sv [1]->state = SJ_S_LIVE;
		sj_decay_walk (1);
		for (int i = 0; i < NSEEDS; i++)
			if (sv [i]->hits != (i == 1 || i % 7 == 0 ? 64 : 32))
				p_seeds_bad++;
		sv [1]->state = SJ_S_COUNTING; sv [1]->hits = 0;
		/* the lazy trace: a seed hot for the first time gets its trace from the thread that wins its state (the record path) */
		static guint16 lcode [8] = { MINT_SJ_ENTRY, 0, 0, MINT_NIY, MINT_NIY, MINT_NIY, MINT_NIY, MINT_NIY };
		static guint16 qcode2 [8] = { MINT_SJ_ENTRY, 0, 0, MINT_NIY, MINT_NIY, MINT_NIY, MINT_NIY, MINT_NIY };
		static guint16 zcode [8] = { MINT_SJ_ENTRY, 0, 0, MINT_NIY, MINT_NIY, MINT_NIY, MINT_NIY, MINT_NIY };
		static InterpMethod lim; static MonoJitInfo lji;
		lim.jinfo = &lji; lji.code_start = lcode; lji.code_size = (guint32) sizeof lcode;
		guint32 b0 = sj_st.bodies;
		SjSeed *ls = sv [5];
		mono_shepjit_queue (ls, lcode, &lim);
		SjTrace *lt = ls->t;
		p_lazy_ok = sj_record_runs > 0 && ls->state == SJ_S_RECORD && lt && lt->s == ls && lt->ip == lcode && lt->imethod == &lim && lt->x && lt->x->seen &&
			ls->fn == sj_record && lcode [0] == MINT_SJ_ENTER && lt->key != 0 && (sj_keep_names ? lt->name != NULL : lt->name == NULL) && sj_st.bodies == b0 + 1;
		mono_shepjit_queue (ls, lcode, &lim);   /* (a second hit while it records: nothing new) */
		p_lazy_ok = p_lazy_ok && ls->t == lt && sj_st.bodies == b0 + 1;
		/* the queue path (no record): the trace made, queued once, the seed QUEUED */
		int rr = sj_record_runs;
		sj_record_runs = 0;
		lji.code_start = qcode2;
		guint32 qt0 = sj_qtail;
		SjSeed *qs = sv [6];
		mono_shepjit_queue (qs, qcode2, &lim);
		SjTrace *q2 = qs->t;
		p_lazy_ok = p_lazy_ok && qs->state == SJ_S_QUEUED && q2 && q2 != lt && q2->s == qs && q2->ip == qcode2 && q2->imethod == &lim && q2->x &&
			sj_qtail == qt0 + 1 && sj_q [qt0 % SJ_QCAP] == q2 && sj_st.bodies == b0 + 2;
		sj_qhead = sj_qtail;   /* (not compiled here: the programs below drain their own queue) */
		/* SHEPHERD_K144_JIT_LEAN=0: the trace with its seed (the transform's key in it), reused when the entry point turns hot */
		sj_lean = 0;
		SjSeed *zs = sj_seed_new (0, 0x7777u, 3, 0);
		SjTrace *zt = zs ? zs->t : NULL;
		p_lean0_ok = zt && zt->s == zs && zt->key == 0x7777u && sj_st.bodies == b0 + 3;
		sj_record_runs = rr;
		lji.code_start = zcode;
		mono_shepjit_queue (zs, zcode, &lim);
		p_lean0_ok = p_lean0_ok && zs->t == zt && zt->ip == zcode && zt->imethod == &lim && zs->state == SJ_S_RECORD && zt->key == 0x7777u && sj_st.bodies == b0 + 3;
		sj_lean = 1;
		lji.code_start = lcode;
	}
	for (int p = 0; p < programs; p++) {
		int k = 4 + (int) (rnd () % 45);
		int pos = 0;
		code [pos++] = MINT_SJ_ENTER; code [pos++] = 0; code [pos++] = 0;
		/* the loop counter: 1..3 rounds */
		int starts [128], nst = 0;
		for (int i = 0; i < k; i++) {
			gboolean h = hmode && nheap && rnd () % 2;
			int op = h ? heap_ops [rnd () % nheap] : pure_ops [rnd () % npure];
			starts [nst++] = pos;
			if (pmode && rnd () % 10 == 0) {
				/* a MINT_SWITCH (variable length: 4 + 2 n slots; never compiled -- an exit where reached, a trap where not): its case offsets
				 * are set below, once the end is known (no walker runs one: both stop AT it) */
				guint32 n = 1 + rnd () % 3;
				code [pos] = MINT_SWITCH; code [pos + 1] = vslot (); code [pos + 2] = (guint16) n; code [pos + 3] = 0;
				pos += 4 + 2 * (int) n;
				p_switches++;
				continue;
			}
			if (cmode && rnd () % 6 == 0) {
				/* a JIT call: return slot, argument slot (heap mode, a getter: the object or null), the callee */
				int c = (int) (rnd () % (hmode ? NCALLEE : 2));
				code [pos] = MINT_JIT_CALL; code [pos + 1] = vslot ();
				code [pos + 2] = callee_getter [c] ? ptr_or_null (OBJ_SLOT) : vslot ();
				code [pos + 3] = (guint16) (CALLEE_ITEM + c);
				pos += 4;
				continue;
			}
			int len = h ? emit_heap_op (code, pos, op) : emit_op (code, pos, op, k - i);
			/* no random destination may hit the loop counter / zero / span slots: value slots only (vslot) */
			pos += len;
		}
		starts [nst++] = pos;
		code [pos++] = MINT_SUB1_I4; code [pos++] = LOOP_SLOT; code [pos++] = LOOP_SLOT;
		starts [nst++] = pos;
		code [pos++] = MINT_BGT_I4_SP; code [pos++] = LOOP_SLOT; code [pos++] = ZERO_SLOT; code [pos] = (guint16) (gint16) (3 - pos + 3); pos++;   /* back to code [3] */
		int end = pos;
		code [pos++] = MINT_NIY;   /* the first opcode the tier does not compile: the trace's end */
		/* the branch offsets: forward, to an instruction start after it or to the end (an exit) */
		for (int s = 0; s < nst - 2; s++) {
			int at_ = starts [s], op = code [at_], len = mono_interp_oplen [op];
			MintOpArgType ty = mono_interp_opargtype [op];
			if (ty != MintOpShortBranch && ty != MintOpShortAndShortBranch && ty != MintOpBranch)
				continue;
			/* forward, to an instruction after it up to the loop's decrement, or to the end -- never straight to the back branch
			 * (that would skip the decrement: a loop the walker and the trace would both run forever) */
			int choice = (int) (rnd () % (nst - 1 - s));
			int target = s + 1 + choice < nst - 1 ? starts [s + 1 + choice] : end;
			if (rnd () % 8 == 0) target = end + 1;   /* sometimes beyond the trace: an exit stub */
			int off = target - at_;
			if (ty == MintOpBranch) { code [at_ + len - 2] = (guint16) off; code [at_ + len - 1] = (guint16) ((guint32) off >> 16); }
			else code [at_ + len - 1] = (guint16) (gint16) off;
		}
		for (int s = 0; pmode && s < nst - 2; s++)
			if (code [starts [s]] == MINT_SWITCH) {
				int sw = starts [s], n = code [sw + 2];
				for (int c = 0; c < n; c++) {
					gint32 o = end - (sw + 4 + 2 * c);   /* (the interpreter: ip = sw + 4 + 2 * val, then ip += offset) */
					code [sw + 4 + 2 * c] = (guint16) o; code [sw + 5 + 2 * c] = (guint16) ((guint32) o >> 16);
				}
			}
		ji.code_start = code; ji.code_size = (guint32) (pos * 2);
		mock_code = code; mock_code_end = code + pos;
		memset (&t, 0, sizeof t);
		memset (&ts, 0, sizeof ts);
		t.s = &ts; ts.t = &t;
		memset (&tx, 0, sizeof tx);
		t.x = &tx;
		t.imethod = &im; t.ip = code; ts.state = SJ_S_QUEUED;
		if (pmode) {
			/* the runtime's own record: sj_record runs the interpreter's walker (for real) on random frames, marking what it reaches, until
			 * the SHEPHERD_JIT_RECORD-th run queues the trace */
			guint32 span = (guint32) MIN (pos, SJ_SEEN_MAX);
			memset (seenbuf, 0, sizeof seenbuf);
			t.x->seen = seenbuf; t.x->seen_span = (guint16) span;
			ts.state = SJ_S_RECORD; ts.fn = sj_record;
			code [0] = MINT_SJ_ENTER;
			for (int r = 0; r < 64 && ts.state == SJ_S_RECORD; r++) {
				fill_frame (fsize, hmode);
				memcpy (fx, f0, fsize);
				if (hmode) memcpy (heap, heap0, HEAP_SIZE);
				ctx.has_resume_state = 0;
				sj_record (&fr, fx, &t, &ctx);
				p_rec_runs++;
			}
			mono_polling_required = 0;
			ctx.has_resume_state = 0;
			if (ts.state != SJ_S_QUEUED || sj_qhead == sj_qtail) { p_notqueued++; sj_qhead = sj_qtail; continue; }
			p_recorded++;
			bl_pend.code = bl_cur.code = NULL;   /* (review 2) this program's trace: no BL list yet */
			/* the harness reuses the block: the allocator wraps before its end (the veneer island is staged again at its start; that window
			 * fails on purpose too) */
			if (sj_stage_base + 256 * 1024 > 4 * 1024 * 1024) {
				sj_stage_base = 0; sj_stage_used = 0; sj_block_used = 0; sj_veneer_off = 0xffffffffu;
				p_wraps++; fail_next = 1;
				/* (review 2) and poisons it: no byte from before the wrap may pass for one written after it (the old island at offset 0 did) */
				if (SJ_OPEN () < 0 || (memset (sj_block, 0xa5, 4 * 1024 * 1024), SJ_SYNC (sj_block, 4 * 1024 * 1024)) < 0 || SJ_CLOSE () < 0) {
					sj_out ("SJTEST FAIL the poisoning window failed\n");
					return 1;
				}
			}
			gboolean dead = FALSE;
			for (int round = 0; round < 4 && !dead; round++) {
				/* drain the queue as the compiler thread does, then ONE window */
				gpointer old_code = t.code;
				/* (review 2) every 8th recompile request: the block is full for this drain -- the recompile must keep the old code */
				gboolean force_full = round > 0 && sj_qhead != sj_qtail && p_recomp_req % 8 == 3;
				guint32 bs_save = sj_block_size;
				if (force_full)
					sj_block_size = sj_stage_base + sj_stage_used + 128;
				while (sj_qhead != sj_qtail) {
					SjTrace *q = sj_q [sj_qhead++ % SJ_QCAP];
					sj_stage_veneers ();
					gpointer pc0 = q->x ? q->x->pending_code : NULL;
					memset (sj_w_plan, 0, SJ_W_MAP * sizeof (SjPlan));   /* (review 2: this compile's plan only, then NULL) */
					sj_compile_one (q);
					if (q == &t && t.x->pending_code && t.x->pending_code != pc0) {
						/* (review 2) the staged code's calls: each SJD_CALL's sequence holds its BL 14 bytes in */
						bl_pend.code = t.x->pending_code; bl_pend.n = 0;
						for (int pi = 0; pi < SJ_W_MAP && sj_w_plan [pi].ip; pi++)
							if (sj_w_plan [pi].disp == SJD_CALL)
								bl_pend.off [bl_pend.n++] = sj_w_plan [pi].off + 14;
						if (bl_pend.n != t.x->ncalls)
							p_bl_count_bad++;
					}
				}
				if (force_full) {
					sj_block_size = bs_save;
					if (t.code == old_code && t.x->pending_code == old_code && (ts.state == SJ_S_LIVE || ts.state == SJ_S_MONITOR) &&
					    t.x->recompiles >= (guint8) sj_recompile_cap)
						p_keptfull++;
					else
						p_keptfull_bad++;
				}
				if (old_code && t.x->pending_code != old_code && ts.state == SJ_S_QUEUED) {
					/* a recompile is staged: until its window the OLD code runs (its tables too) and must still agree; a trap exit now is only
					 * counted (the trace is queued: no second requeue) */
					for (int r = 0; r < 4; r++) {
						ptrdiff_t rt; int trap;
						if (!pub_run (&t, &fr, &ctx, code, fsize, hmode, &rt, &trap))
							p_bad++;
						if (trap) {
							mono_shepjit_slow_exit (&t, rt, &fr, fx, &ctx);
							if (sj_qhead != sj_qtail) { p_requeued_bad++; sj_qhead = sj_qtail; }
						}
						p_old_runs++;
					}
				}
				if (sj_batch_n || sj_stage_used) {
					p_windows++;
					if (fail_next || p_windows % 53 == 0) {
						sj_harness_fail_open = 1;   /* (this window's Open fails, as a refused Open on the console would) */
						fail_next = 0;
					}
				}
				guint32 restaged0 = sj_st.veneer_restaged, voff0 = sj_veneer_off, wfailed0 = sj_st.windows_failed;
				sj_publish ();
				sj_harness_fail_open = 0;
				gboolean wfail = sj_st.windows_failed != wfailed0;
				if (pinject && sj_st.veneer_restaged != restaged0 && (!pinject_wrap || p_wraps > 0)) {
					/* the control: the first kit #9 build's state after such a window -- the lost veneer's offset kept, nothing staged again */
					sj_veneer_off = voff0; sj_stage_used = 0; sj_block_used = sj_stage_base;
					p_undone++;
				}
				if (ts.state == SJ_S_OFF_FULL) {
					if (round) p_recomp_failed++; else p_failed_progs++;   /* (its window failed: the trace is off, as on the console) */
					dead = TRUE;
					break;
				}
				if (!t.code || ts.state == SJ_S_OFF_SHORT) {
					p_short++;
					dead = TRUE;
					break;
				}
				if (round) {
					if (t.code != old_code) p_recomp_pub++;
					else {
						p_recomp_kept++;
						if (wfail)
							p_recomp_keptfail++;   /* (review 2) its window failed: the old code runs on (and is checked below) */
					}
				}
				/* every framed trace's veneer island must be in the block before it runs (the review's case: a BL into bytes never written).
				 * (review 2) Each of its calls' BL is decoded and the 8 bytes at its target compared with the island -- the island that BL
				 * really goes to, not the one at the compiler's current offset */
				if (t.code == bl_pend.code && bl_cur.code != t.code)
					bl_cur = bl_pend;
				if (bl_cur.code != t.code) {
					p_bl_lost++;   /* (the harness lost track of the running code's calls: a failure of its own) */
					dead = TRUE;
					break;
				}
				if (bl_cur.n) {
					p_framed_checked++;
					gboolean miss = FALSE;
					for (int b = 0; b < bl_cur.n && !miss; b++) {
						gsize tg = 0;
						if (!bl_target ((const guint8 *) t.code + bl_cur.off [b], &tg) || tg < (gsize) sj_block ||
						    tg + 8 > (gsize) sj_block + 4 * 1024 * 1024 || memcmp ((const void *) tg, ven, 8))
							miss = TRUE;
						p_bls_checked++;
					}
					if (miss) {
						p_veneer_missing++;
						dead = TRUE;
						break;
					}
				}
				if (!round)
					p_checked++;
				/* the published code against the walker; a trap exit goes through the runtime's slow exit (counted, its path recorded, the
				 * trace requeued at the site's 4th exit) */
				for (int r = 0; r < 16; r++) {
					ptrdiff_t rt; int trap;
					if (!pub_run (&t, &fr, &ctx, code, fsize, hmode, &rt, &trap))
						p_bad++;
					if (trap) {
						mono_shepjit_slow_exit (&t, rt, &fr, fx, &ctx);
						p_slow++;
					}
					p_runs++;
					if (round) p_new_runs++;
				}
				ctx.has_resume_state = 0;
				if (sj_qhead == sj_qtail)
					break;   /* no recompile asked for */
				p_recomp_req++;
			}
			sj_qhead = sj_qtail;
			continue;
		}
		if (k9) {
			/* a random record: every instruction reached with p = 7/8 (slot 0, the entry opcode, always) */
			guint32 span = (guint32) MIN (pos, SJ_SEEN_MAX);
			memset (seenbuf, 0, sizeof seenbuf);
			seenbuf [0] = 1;
			for (int s2 = 0; s2 < nst; s2++)
				if ((guint32) starts [s2] < span && rnd () % 8)
					seenbuf [starts [s2] >> 3] |= (guint8) (1 << (starts [s2] & 7));
			if ((guint32) end < span && rnd () % 2)
				seenbuf [end >> 3] |= (guint8) (1 << (end & 7));
			t.x->seen = seenbuf; t.x->seen_span = (guint16) span;
		}
		gsize addr = (gsize) base + used;
		if (used + 65536 > 4 * 1024 * 1024) used = used0, addr = (gsize) base + used0;
		if (inject)
			memset (sj_w_map, 0, SJ_W_MAP * sizeof (SjMap));   /* (only this compile's entries, then NULL) */
		if (cinject)
			memset (sj_w_plan, 0, SJ_W_MAP * sizeof (SjPlan));
		int n = k9 ? sj_compile9 (&t, buf, sizeof buf, addr) : sj_compile (&t, buf, sizeof buf, addr);
		if (n <= 0) continue;
		/* (what the compiler thread's publish does once the window closed: the staged code's tables go live) */
		t.full_slots = t.x->pending_full_slots; t.x->traps = t.x->pending_traps; t.x->cmap = t.x->pending_cmap;
		calls_compiled += t.x->ncalls; intrins_compiled += t.x->nintrins; trap_sites += t.x->ntraps;
		if (cinject && t.x->ncalls) {
			/* the control: the first call sequence's instruction constant (movw r2) 2 bytes off -- the mock must notice */
			for (int pi = 0; pi < SJ_W_MAP && sj_w_plan [pi].ip; pi++)
				if (sj_w_plan [pi].disp == SJD_CALL) {
					guint32 v = (guint32) (gsize) sj_w_plan [pi].ip + 2;
					sj_put_imm16 (buf + sj_w_plan [pi].off + 4, v & 0xffff);
					cinjected++;
					break;
				}
		}
		if (inject) {
			/* sj_w_map: the last compile's (ip, code offset) pairs */
			for (int mi = 0; mi < SJ_W_MAP && sj_w_map [mi].ip && sj_w_map [mi].ip < code + t.full_slots; mi++) {
				const guint16 *mip = sj_w_map [mi].ip;
				if (*mip != MINT_STFLD_I4)
					continue;
				const SjStencil *st = &sj_stencils [sj_stencil_of [MINT_STFLD_I4]];
				for (int h = 0; h < st->nholes; h++)
					if (st->holes [h].kind == SJH_A16 && st->holes [h].arg == 3) {
						sj_put_imm16 (buf + sj_w_map [mi].off + st->holes [h].off, (guint32) (mip [3] + 4));
						injected++;
					}
				break;
			}
		}
		if (SJ_OPEN () < 0 || (memcpy ((void *) addr, buf, (size_t) n), SJ_SYNC ((void *) addr, (unsigned) n)) < 0 || SJ_CLOSE () < 0) { sj_out ("SJTEST FAIL a ForVM window failed\n"); return 1; }
		windows++;
		used += (guint32) ((n + 7) & ~7);
		t.code = (gpointer) addr;
		ops_total += t.nops; bytes_total += (guint64) n;
		if (hmode)
			for (int s2 = 0; s2 < nst; s2++)
				if (starts [s2] < (int) t.full_slots && heap_esize (code [starts [s2]]))
					heap_ops_total++;
		for (int r = 0; r < 4; r++) {
			guint32 rounds = fill_frame (fsize, hmode);
			/* both run on the SAME frame memory (and, in heap mode, the same heap), one after the other (a pointer into the frame --
			 * LDLOCA_S -- or the heap, and anything computed from it, is then the same in both): the trace first, its result saved, the
			 * frame and the heap restored, then the interpreter */
			memcpy (fx, f0, fsize);
			if (hmode) memcpy (heap, heap0, HEAP_SIZE);
			ptrdiff_t rt = sj_code_fn (&t) (&fr, fx, &t, &ctx);
			memcpy (fb, fx, fsize);
			if (hmode) { memcpy (heapb, heap, HEAP_SIZE); memcpy (heap, heap0, HEAP_SIZE); }
			memcpy (fx, f0, fsize);
			int wstop = 0;
			const guint16 *wip = k9 ? sj_walk9 (&fr, fx, &ctx, &t, code, &wstop) : sj_walk (&fr, fx, code, code, code + t.full_slots);
			ptrdiff_t rw = (wip - code) * 2;
			if (k9) {
				/* the odd bit: set exactly when the trace left at one of its trap sites, or a call asked for a resume state */
				gboolean is_trap = FALSE;
				for (int ti = 1; t.x->traps && ti <= t.x->traps [0].slot; ti++)
					if (t.x->traps [ti].slot == (guint16) (wip - code))
						is_trap = TRUE;
				gboolean want_odd = wstop || is_trap;
				if (((rt & 1) != 0) != want_odd)
					odd_wrong++;
				if (rt & 1)
					odd_runs++;
				rt &= ~(ptrdiff_t) 1;
			}
			memcpy (fa, fx, fsize);
			runs++;
			int diff = -1, hdiff = -1;
			for (int i = 0; i < fsize && diff < 0; i++)
				if (fa [i] != fb [i])
					diff = i & ~3;
			if (hmode)
				for (int i = 0; i < HEAP_SIZE && hdiff < 0; i++)
					if (heap [i] != heapb [i])
						hdiff = i & ~3;
			if (rw != rt || diff >= 0 || hdiff >= 0 || (k9 && odd_wrong && !shown)) {
				mism++;
				if (shown++ < 10) {
					sj_out ("MISMATCH program %d run %d: interpreter exit +%d (%s), trace exit +%d, frame byte %d: interpreter %08x trace %08x; heap byte %d: interpreter %08x trace %08x\n  ops:", p, r,
						(int) (rw / 2), wip < code + pos ? mono_interp_opname (*wip) : "?", (int) (rt / 2), diff, diff >= 0 ? *(guint32 *) (fa + diff) : 0, diff >= 0 ? *(guint32 *) (fb + diff) : 0,
						hdiff, hdiff >= 0 ? *(guint32 *) (heap + hdiff) : 0, hdiff >= 0 ? *(guint32 *) (heapb + hdiff) : 0);
					for (int s = 0; s < nst; s++) sj_out (" %d:%s", starts [s], mono_interp_opname (code [starts [s]]));
					sj_out ("\n");
				}
			}
			if (wip == code + end) ends++;
			else if (wip > code + end || wip < code) outs++;
			else bails++;
			if (rounds > 1) loops++;
		}
	}
	mono_polling_required = 0;
	if (pmode) {
		/* PASS: every run agreed, no odd-bit error, no bad call argument, no framed trace without its veneer -- and the paths under test ran:
		 * failed windows (incl. one that held the veneer), the veneer staged again, slow exits, recompiles published and checked */
		mism += p_bad + pub_odd_wrong + p_requeued_bad + mock_bad_args + p_bl_count_bad + p_bl_lost + p_keptfull_bad + !p_queue_full_ok;
		mism += p_seeds_bad + !p_lazy_ok + !p_lean0_ok;   /* (kit 14.4 verify round) */
		if (!pinject) {
			mism += p_veneer_missing;
			/* (review 2: also a recompile whose window failed -- its old code kept and checked -- and the decoded BLs) */
			if (!sj_st.windows_failed || !sj_st.veneer_restaged || !p_slow || !p_recomp_pub || !p_new_runs || !p_old_runs || !p_checked ||
			    !p_recomp_keptfail || !p_bls_checked || !p_keptfull)
				mism++;   /* (a path under test never ran: that is a failure too) */
		} else
			mism = p_veneer_missing ? 0 : 1;   /* (the control passes when the lost veneer IS caught) */
		sj_out ("SJTEST %s: %d programs (%s), seed %u; records %llu (%llu sj_record runs, %llu not queued), traces published and checked %llu "
			"(%llu framed: veneer checked; %llu short), %llu runs against the walker, %llu disagreed, %llu odd-bit errors, %llu bad call arguments; "
			"windows %llu (%u failed on purpose -> %llu traces off, %llu recompiles off), veneer island staged again %u times, %llu framed traces without "
			"their veneer%s; slow exits %llu (trap sites recorded %llu), recompiles asked %llu / published %llu (kept old %llu), old code checked "
			"before its window %llu runs, new code after it %llu runs, requeued while queued %llu; MINT_SWITCH %llu; block wraps %llu\n",
			mism ? "FAIL" : "PASS", programs, mode, (unsigned) seed, (unsigned long long) p_recorded, (unsigned long long) p_rec_runs,
			(unsigned long long) p_notqueued, (unsigned long long) p_checked, (unsigned long long) p_framed_checked, (unsigned long long) p_short,
			(unsigned long long) p_runs, (unsigned long long) p_bad, (unsigned long long) pub_odd_wrong, (unsigned long long) mock_bad_args,
			(unsigned long long) p_windows, sj_st.windows_failed, (unsigned long long) p_failed_progs, (unsigned long long) p_recomp_failed,
			sj_st.veneer_restaged, (unsigned long long) p_veneer_missing,
			pinject ? (p_veneer_missing ? " -- INJECTED FAULT DETECTED, as it must be" : " -- INJECTED FAULT NOT DETECTED: the veneer check is broken") : "",
			(unsigned long long) p_slow, (unsigned long long) sj_st.trap_recs, (unsigned long long) p_recomp_req, (unsigned long long) p_recomp_pub,
			(unsigned long long) p_recomp_kept, (unsigned long long) p_old_runs, (unsigned long long) p_new_runs, (unsigned long long) p_requeued_bad,
			(unsigned long long) p_switches, (unsigned long long) p_wraps);
		sj_out ("SJTEST publish: calls compiled %u in %u framed traces, getter intrinsics %u, trap sites %u, mock calls %llu (resume states %llu); control undo %llu\n",
			sj_st.calls, sj_st.traces_framed, sj_st.intrins, sj_st.traps, (unsigned long long) mock_calls, (unsigned long long) mock_stops, (unsigned long long) p_undone);
		sj_out ("SJTEST publish (review 2): call BLs decoded and their island checked %llu (BL lists not matching the plan %llu, lost %llu); recompiles whose "
			"window failed, old code kept and checked %llu; recompiles with the block full, old code kept and checked %llu (wrong %llu); an entry point "
			"hot with the block full refused before its record: %s; the runtime kept old code: block full %u, window failed %u, off while queued %u\n",
			(unsigned long long) p_bls_checked, (unsigned long long) p_bl_count_bad, (unsigned long long) p_bl_lost, (unsigned long long) p_recomp_keptfail,
			(unsigned long long) p_keptfull, (unsigned long long) p_keptfull_bad, p_queue_full_ok ? "yes" : "NO",
			sj_st.keep_full, sj_st.keep_window, sj_st.keep_off);
		sj_out ("SJTEST kit 14.4 seeds: %d seeds handed out by sj_seed_new in %d chunks, %d walked, %d wrong (fields, places, the decay); the lazy trace "
			"(record path, a second hit, the queue path): %s; SHEPHERD_K144_JIT_LEAN=0's trace made with its seed and reused: %s\n",
			(int) (2 * SJ_SEED_CHUNK + 5), p_seed_chunks, p_seeds_walked, p_seeds_bad, p_lazy_ok ? "yes" : "NO", p_lean0_ok ? "yes" : "NO");
		return mism ? 1 : 0;
	}
	if (k9) {
		mism += odd_wrong;
		if (cinject ? !mock_bad_args : mock_bad_args != 0)
			mism++;
	}
	if (cinject)
		mism = mism ? 0 : 1;   /* (the control passes when the injected fault IS seen) */
	sj_out ("SJTEST %s: %d programs, %llu runs (%llu ran the loop more than once), %llu mismatches; exits: %llu at the end, %llu branched out, %llu inside (a check / a safepoint); "
		"%d opcodes in the random set of %d compiled ones; %llu opcodes compiled, %llu bytes, %llu ForVM windows; seed %u\n",
		mism ? "FAIL" : "PASS", programs, (unsigned long long) runs, (unsigned long long) loops, (unsigned long long) mism, (unsigned long long) ends,
		(unsigned long long) outs, (unsigned long long) bails, npure + nheap, SJ_STENCIL_COUNT, (unsigned long long) ops_total, (unsigned long long) bytes_total,
		(unsigned long long) windows, (unsigned) seed);
	if (k9)
		sj_out ("SJTEST kit #9 (%s): random records (p = 7/8 per instruction); %llu trap sites compiled, %llu runs left with an odd result, %llu odd-bit errors; "
			"calls compiled %llu, getter intrinsics %llu; mock calls %llu (bad arguments %llu, resume states %llu)%s\n",
			mode, (unsigned long long) trap_sites, (unsigned long long) odd_runs, (unsigned long long) odd_wrong, (unsigned long long) calls_compiled,
			(unsigned long long) intrins_compiled, (unsigned long long) mock_calls, (unsigned long long) mock_bad_args, (unsigned long long) mock_stops,
			cinject ? (mock_bad_args ? " -- INJECTED FAULT DETECTED, as it must be" : " -- INJECTED FAULT NOT DETECTED: the call check is broken") : "");
	if (cinject)
		sj_out ("SJTEST INJECT (control): %llu traces with a call's instruction constant patched 2 bytes off\n", (unsigned long long) cinjected);
	if (inject)
		sj_out ("SJTEST INJECT (control): %llu traces with a store patched 4 bytes off -> %llu mismatches (%s)\n", (unsigned long long) injected,
			(unsigned long long) mism, mism ? "detected, as it must be" : "NOT DETECTED: the heap comparison is broken");
	if (hmode)
		sj_out ("SJTEST heap mode: %d heap opcodes (loads / stores through a pointer) + %d frame-only ones; %llu heap opcodes compiled into the traces; heap compared byte for byte (%d bytes) after every run; left out:%s\n",
			nheap, npure, (unsigned long long) heap_ops_total, HEAP_SIZE, left_out [0] ? left_out : " none");
	return mism ? 1 : 0;
}
