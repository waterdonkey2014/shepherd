/* Kit 15 studies (ledger row "Speculation study"): the small prototype that prices the bookkeeping of the ordered parallel commit
 * (vita/notes/enhanced-ordered-commit.md). MAC ONLY, a bench: no engine code, in no app. Game-neutral: synthetic entities.
 *
 *   world   = N entity records (8 float fields + a version stamp each) + one shared "manager" record
 *   unit    = one entity's update: reads RD of its own fields, a neighbour's field every `share`-th entity and the manager's field,
 *             does float maths (no fast-math, no FMA contraction: -ffp-contract=off), writes WR of its own fields;
 *             every `hub`-th unit also writes the manager record (a conflict source for the units after it)
 *   serial  = the units in order, straight on the world
 *   ordered commit = helpers run units ahead against the live world, logging (record, version seen) per read and (field, value) per
 *             write into a per-unit log; the committer (this thread) takes the units in order: versions unchanged -> apply the writes
 *             and bump the versions, else drop the log and rerun the unit serially. While the unit it must commit next is still running, the
 *             committer runs a later unit ahead itself (-committer 0: it only waits). The final world must equal the serial run's bit
 *             for bit (checked: memcmp), whatever the schedule.
 * Prints ns per tracked read / write / validated input / committed write, the hand-off cost per unit (spin queue and condvar wake),
 * and the frame time serial vs 1-3 helpers. Build: cc -O2 -ffp-contract=off -std=c11 -pthread trackbench.c -o trackbench
 */
#define _POSIX_C_SOURCE 200809L
#include <pthread.h>
#include <stdatomic.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <time.h>

enum { NF = 8, RD = 6, WR = 3 };
typedef struct { float f[NF]; _Atomic uint32_t ver; uint32_t pad[7]; } Rec;                 /* 64 bytes */
typedef struct { uint32_t rec, ver; } RdEnt;
typedef struct { uint32_t rec, field; float val; } WrEnt;
typedef struct { RdEnt rd[RD + 4]; WrEnt wr[WR + 2]; int nrd, nwr; _Atomic int done; } Log;

static int N = 512, share = 8, hub = 64, work = 850;   /* work: ~1.7 us a unit on this Mac = a ~60 us script call on the device at native-code ratios */
static Rec *world; static Log *logs;

static double now_ns(void) { struct timespec t; clock_gettime(CLOCK_MONOTONIC, &t); return t.tv_sec * 1e9 + t.tv_nsec; }

/* the unit's maths: `work` rounds of float operations on its inputs (stands for a script's own work) */
static inline float maths(float a, float b, float c, int rounds)
{
    float x = a; for (int i = 0; i < rounds; i++) { x = x * 0.999f + b * 0.001f; x = x - c * 0.0005f; if (x > 1e6f) x = 1.0f; }
    return x;
}
/* straight on the world */
static void unit_serial(int e)
{
    Rec *r = &world[e]; Rec *m = &world[N];
    float a = 0; for (int i = 0; i < RD; i++) a += r->f[i];
    float b = (e % share == 0 && e > 0) ? world[e - 1].f[1] : r->f[7];
    float c = m->f[0];
    float x = maths(a, b, c, work);
    for (int i = 0; i < WR; i++) r->f[i] = x + (float)i;
    if (e % hub == hub - 1) m->f[0] = x * 0.5f;
    for (int i = 0; i < WR; i++) (void)0;
}
/* run ahead: every read logs (record, version seen), every write goes to the log */
static void unit_ahead(int e, Log *l)
{
    Rec *r = &world[e]; Rec *m = &world[N]; int nrd = 0, nwr = 0;
    uint32_t v = atomic_load_explicit(&r->ver, memory_order_acquire);
    float a = 0; for (int i = 0; i < RD; i++) { a += r->f[i]; l->rd[nrd].rec = (uint32_t)e; l->rd[nrd].ver = v; nrd++; }
    float b;
    if (e % share == 0 && e > 0) { Rec *q = &world[e - 1]; uint32_t vq = atomic_load_explicit(&q->ver, memory_order_acquire); b = q->f[1]; l->rd[nrd].rec = (uint32_t)(e - 1); l->rd[nrd].ver = vq; nrd++; }
    else { b = r->f[7]; l->rd[nrd].rec = (uint32_t)e; l->rd[nrd].ver = v; nrd++; }
    uint32_t vm = atomic_load_explicit(&m->ver, memory_order_acquire); float c = m->f[0]; l->rd[nrd].rec = (uint32_t)N; l->rd[nrd].ver = vm; nrd++;
    float x = maths(a, b, c, work);
    for (int i = 0; i < WR; i++) { l->wr[nwr].rec = (uint32_t)e; l->wr[nwr].field = (uint32_t)i; l->wr[nwr].val = x + (float)i; nwr++; }
    if (e % hub == hub - 1) { l->wr[nwr].rec = (uint32_t)N; l->wr[nwr].field = 0; l->wr[nwr].val = x * 0.5f; nwr++; }
    l->nrd = nrd; l->nwr = nwr;
}
static inline int validate(const Log *l) { for (int i = 0; i < l->nrd; i++) if (atomic_load_explicit(&world[l->rd[i].rec].ver, memory_order_relaxed) != l->rd[i].ver) return 0; return 1; }
static inline void commit(const Log *l)
{
    for (int i = 0; i < l->nwr; i++) { Rec *r = &world[l->wr[i].rec]; r->f[l->wr[i].field] = l->wr[i].val; atomic_store_explicit(&r->ver, atomic_load_explicit(&r->ver, memory_order_relaxed) + 1, memory_order_release); }
}
/* a serial run that also stamps its writes (what the committer does when it runs a unit itself) */
static void unit_serial_stamped(int e)
{
    unit_serial(e); Rec *r = &world[e];
    atomic_store_explicit(&r->ver, atomic_load_explicit(&r->ver, memory_order_relaxed) + 1, memory_order_release);
    if (e % hub == hub - 1) { Rec *m = &world[N]; atomic_store_explicit(&m->ver, atomic_load_explicit(&m->ver, memory_order_relaxed) + 1, memory_order_release); }
}
static void reset(void) { for (int e = 0; e <= N; e++) { for (int i = 0; i < NF; i++) world[e].f[i] = (float)((e * 31 + i * 7) % 97) * 0.01f; atomic_store(&world[e].ver, 0); } }

/* ---- the helpers: each takes the next unit nobody has started (a shared cursor), within the frame the committer opened ---- */
static _Atomic int g_next, g_limit, g_quit, g_frame; static int H;
static void *helper(void *arg)
{
    (void)arg; int seen = 0;
    for (;;)
    {
        if (atomic_load(&g_quit)) return NULL;
        int fr = atomic_load_explicit(&g_frame, memory_order_acquire); if (fr == seen) { continue; }
        for (;;)
        {
            int e = atomic_fetch_add(&g_next, 1); if (e >= atomic_load(&g_limit)) break;
            unit_ahead(e, &logs[e]); atomic_store_explicit(&logs[e].done, 1, memory_order_release);
        }
        seen = fr;
    }
}
static long g_reruns, g_ahead; static int g_committer_ahead = 1;
static void frame_ordered(void)
{
    for (int e = 0; e < N; e++) atomic_store(&logs[e].done, 0);
    atomic_store(&g_next, 0); atomic_store(&g_limit, N); atomic_fetch_add_explicit(&g_frame, 1, memory_order_release);
    for (int e = 0; e < N; e++)
    {
        /* the committer: a unit no helper has taken yet is run here in its turn; a taken one is waited for, checked, committed or rerun */
        int mine = 0;
        if (atomic_load(&g_next) <= e) { int exp = e; mine = atomic_compare_exchange_strong(&g_next, &exp, e + 1); }
        if (mine) { unit_serial_stamped(e); continue; }
        /* the unit to commit is still running on a helper: the committer runs a later unit ahead itself meanwhile (its log is checked like any other) */
        while (!atomic_load_explicit(&logs[e].done, memory_order_acquire))
        {
            if (!g_committer_ahead || atomic_load(&g_next) >= N) continue;
            int q = atomic_fetch_add(&g_next, 1); if (q < N) { unit_ahead(q, &logs[q]); atomic_store_explicit(&logs[q].done, 1, memory_order_release); }
        }
        g_ahead++;
        if (validate(&logs[e])) commit(&logs[e]); else { g_reruns++; unit_serial_stamped(e); }
    }
}

int main(int argc, char **argv)
{
    int frames = 2000;
    for (int i = 1; i + 1 < argc; i += 2)
    {
        if (!strcmp(argv[i], "-n")) N = atoi(argv[i + 1]); else if (!strcmp(argv[i], "-share")) share = atoi(argv[i + 1]);
        else if (!strcmp(argv[i], "-committer")) g_committer_ahead = atoi(argv[i + 1]); else if (!strcmp(argv[i], "-hub")) hub = atoi(argv[i + 1]); else if (!strcmp(argv[i], "-work")) work = atoi(argv[i + 1]); else if (!strcmp(argv[i], "-frames")) frames = atoi(argv[i + 1]);
    }
    world = aligned_alloc(64, sizeof(Rec) * (size_t)(N + 1)); logs = aligned_alloc(64, ((sizeof(Log) + 63) / 64 * 64) * (size_t)N); memset(logs, 0, ((sizeof(Log) + 63) / 64 * 64) * (size_t)N);
    Rec *ref = malloc(sizeof(Rec) * (size_t)(N + 1));
    printf("trackbench: %d entities, %d reads + %d writes a unit (+ a neighbour read every %d, a shared write every %d), %d maths rounds, %d frames; log %zu bytes a unit\n", N, RD + 2, WR, share, hub, work, frames, sizeof(Log));

    /* 1. serial */
    reset(); double t0 = now_ns(); for (int f = 0; f < frames; f++) for (int e = 0; e < N; e++) unit_serial(e); double ts = (now_ns() - t0) / frames / N;
    memcpy(ref, world, sizeof(Rec) * (size_t)(N + 1));
    /* 2. the bookkeeping alone, single thread: run ahead + validate + commit for every unit, in order (no conflicts possible: each unit commits before the next starts) */
    reset(); t0 = now_ns(); for (int f = 0; f < frames; f++) for (int e = 0; e < N; e++) { unit_ahead(e, &logs[e]); if (validate(&logs[e])) commit(&logs[e]); else abort(); } double tt = (now_ns() - t0) / frames / N;
    int same = 1; for (int e = 0; e <= N; e++) if (memcmp(world[e].f, ref[e].f, sizeof world[e].f)) same = 0;
    /* run ahead only (no validate / commit): the tracking's own cost */
    reset(); t0 = now_ns(); for (int f = 0; f < frames; f++) for (int e = 0; e < N; e++) unit_ahead(e, &logs[e]); double ta = (now_ns() - t0) / frames / N;
    /* validate + commit alone on the last logs */
    t0 = now_ns(); volatile int ok = 0; for (int f = 0; f < frames; f++) for (int e = 0; e < N; e++) ok += validate(&logs[e]); double tv = (now_ns() - t0) / frames / N;
    reset(); for (int e = 0; e < N; e++) unit_ahead(e, &logs[e]);
    t0 = now_ns(); for (int f = 0; f < frames; f++) for (int e = 0; e < N; e++) commit(&logs[e]); double tc = (now_ns() - t0) / frames / N;
    printf("serial unit                    %8.1f ns\n", ts);
    printf("run ahead (tracked, no writes) %8.1f ns\n", ta);
    printf("validate                       %8.1f ns   (%.2f ns an input)\n", tv, tv / (RD + 2));
    printf("commit                         %8.1f ns   (%.2f ns a write)\n", tc, tc / WR);
    printf("run ahead + validate + commit  %8.1f ns   = +%.1f ns a unit over the serial unit for %d logged reads + %d logged writes (%.2f ns an access, all bookkeeping); single thread, result %s the serial run's\n", tt, tt - ts, RD + 2, WR, (tt - ts) / (RD + 2 + WR), same ? "bit-identical to" : "DIFFERENT FROM");

    /* 3. the ordered commit with helpers */
    for (H = 1; H <= 3; H++)
    {
        pthread_t th[3]; atomic_store(&g_quit, 0); atomic_store(&g_limit, 0); atomic_store(&g_next, 0);
        for (int j = 0; j < H; j++) pthread_create(&th[j], NULL, helper, NULL);
        reset(); g_reruns = g_ahead = 0; t0 = now_ns(); for (int f = 0; f < frames; f++) frame_ordered(); double tp = (now_ns() - t0) / frames;
        atomic_store(&g_quit, 1); for (int j = 0; j < H; j++) pthread_join(th[j], NULL);
        same = 1; for (int e = 0; e <= N; e++) if (memcmp(world[e].f, ref[e].f, sizeof world[e].f)) same = 0;
        printf("ordered commit, %d helper%s     %8.1f us a frame vs serial %.1f = x%.2f; run ahead %.1f %% of the units, reruns %.2f %% of those; result %s\n", H, H > 1 ? "s" : " ", tp / 1000, ts * N / 1000, ts * N / tp,
               100.0 * g_ahead / ((double)frames * N), g_ahead ? 100.0 * g_reruns / g_ahead : 0.0, same ? "bit-identical to the serial run's" : "DIFFERENT FROM THE SERIAL RUN'S (FAIL)");
        if (!same) return 1;
    }
    /* 4. the hand-off: one unit handed to a waiting helper and waited for (spin), per unit */
    {
        H = 1; pthread_t th; atomic_store(&g_quit, 0); atomic_store(&g_limit, 0); atomic_store(&g_next, 0); pthread_create(&th, NULL, helper, NULL);
        reset(); int rounds = 200000; t0 = now_ns();
        for (int i = 0; i < rounds; i++) { int e = i % N; atomic_store(&logs[e].done, 0); atomic_store(&g_next, e); atomic_store(&g_limit, e + 1); atomic_fetch_add_explicit(&g_frame, 1, memory_order_release); while (!atomic_load_explicit(&logs[e].done, memory_order_acquire)) { } atomic_store(&g_limit, 0); }
        double th1 = (now_ns() - t0) / rounds; atomic_store(&g_quit, 1); pthread_join(th, NULL);
        printf("hand-off round trip (spinning helper, one unit there and back) %8.1f ns, of which the unit itself %.1f\n", th1, ta);
    }
    return 0;
}
