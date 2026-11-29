// kit 15 tools (vita/notes/kit15-tools.md): the sampling profiler's Mac proof -- a workload whose time split the test measures itself, run under
// the Vita host's sampler (vita/shepherd/k15_sprof.inc.c) on Microsoft's Mono (vita/tests/sprof/run.sh). Each round: SpinA (managed, ~3 units),
// SpinB (managed, ~1 unit, called through Middle), a native spin (a P/Invoke into the test host that burns the CPU, ~1 unit) and a native wait (a
// P/Invoke that sleeps, ~1 unit) and a loop-free method called in a loop (~1 unit: the known safepoint bias's measure). The test times every part
// with Stopwatch and hands the sums to the host, which compares them with the samples. Third argument (review): "fail" ends the run through the
// host's FAIL END path instead (k15t_fail_now); "nt" adds a native spin called WITHOUT a GC transition (~1 unit: where its time lands, INFO).
// Reads no game data; nothing of it is in any Vita build.
using System;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

public static class K15T
{
    [DllImport("__Internal")] static extern void k15t_native_spin(int us);
    [DllImport("__Internal")] static extern void k15t_native_wait(int us);
    [DllImport("__Internal")] static extern void k15t_report(long a, long b, long ns, long nw, long st, long total, long freq, int rounds);
    [DllImport("__Internal")] static extern void k15t_end();
    // (review) native C WITHOUT a GC transition (kit 14.4 cprep's VitaWalk / VitaSort form): its time is seen at the poll after it returns
    [DllImport("__Internal"), SuppressGCTransition] static extern void k15t_native_spin_nt(int us);
    [DllImport("__Internal")] static extern void k15t_report_nt(long nt, long total);
    // (review) the host's FAIL END from a runtime hook: no GC transition, a raw sleep, the sampler ended, the process exits
    [DllImport("__Internal"), SuppressGCTransition] static extern void k15t_fail_now(int ms);

    static long _sink;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long SpinA(long ticks)
    {
        long t0 = Stopwatch.GetTimestamp(), x = 1;
        while (Stopwatch.GetTimestamp() - t0 < ticks)
            for (int i = 0; i < 400; i++) x = x * 31 + i;
        return x;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long SpinB(long ticks)
    {
        long t0 = Stopwatch.GetTimestamp(), x = 3;
        while (Stopwatch.GetTimestamp() - t0 < ticks)
            for (int i = 0; i < 400; i++) x = x * 17 + i;
        return x;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Middle(long ticks) => SpinB(ticks) + 1;

    // the known bias's measure: a LOOP-FREE method (no backward branch: the interpreter polls only at backward branches), called in a loop by
    // StraightLoop -- its time can only be sampled at StraightLoop's back-edge poll (check.py prints both: the bias, never a pass / fail)
    [MethodImpl(MethodImplOptions.NoInlining)]
    static long Straight(long x)
    {
        x = x * 31 + 0; x ^= x >> 7;
        x = x * 31 + 1; x ^= x >> 7;
        x = x * 31 + 2; x ^= x >> 7;
        x = x * 31 + 3; x ^= x >> 7;
        x = x * 31 + 4; x ^= x >> 7;
        x = x * 31 + 5; x ^= x >> 7;
        x = x * 31 + 6; x ^= x >> 7;
        x = x * 31 + 7; x ^= x >> 7;
        x = x * 31 + 8; x ^= x >> 7;
        x = x * 31 + 9; x ^= x >> 7;
        x = x * 31 + 10; x ^= x >> 7;
        x = x * 31 + 11; x ^= x >> 7;
        x = x * 31 + 12; x ^= x >> 7;
        x = x * 31 + 13; x ^= x >> 7;
        x = x * 31 + 14; x ^= x >> 7;
        x = x * 31 + 15; x ^= x >> 7;
        x = x * 31 + 16; x ^= x >> 7;
        x = x * 31 + 17; x ^= x >> 7;
        x = x * 31 + 18; x ^= x >> 7;
        x = x * 31 + 19; x ^= x >> 7;
        x = x * 31 + 20; x ^= x >> 7;
        x = x * 31 + 21; x ^= x >> 7;
        x = x * 31 + 22; x ^= x >> 7;
        x = x * 31 + 23; x ^= x >> 7;
        x = x * 31 + 24; x ^= x >> 7;
        x = x * 31 + 25; x ^= x >> 7;
        x = x * 31 + 26; x ^= x >> 7;
        x = x * 31 + 27; x ^= x >> 7;
        x = x * 31 + 28; x ^= x >> 7;
        x = x * 31 + 29; x ^= x >> 7;
        x = x * 31 + 30; x ^= x >> 7;
        x = x * 31 + 31; x ^= x >> 7;
        x = x * 31 + 32; x ^= x >> 7;
        x = x * 31 + 33; x ^= x >> 7;
        x = x * 31 + 34; x ^= x >> 7;
        x = x * 31 + 35; x ^= x >> 7;
        x = x * 31 + 36; x ^= x >> 7;
        x = x * 31 + 37; x ^= x >> 7;
        x = x * 31 + 38; x ^= x >> 7;
        x = x * 31 + 39; x ^= x >> 7;
        x = x * 31 + 40; x ^= x >> 7;
        x = x * 31 + 41; x ^= x >> 7;
        x = x * 31 + 42; x ^= x >> 7;
        x = x * 31 + 43; x ^= x >> 7;
        x = x * 31 + 44; x ^= x >> 7;
        x = x * 31 + 45; x ^= x >> 7;
        x = x * 31 + 46; x ^= x >> 7;
        x = x * 31 + 47; x ^= x >> 7;
        x = x * 31 + 48; x ^= x >> 7;
        x = x * 31 + 49; x ^= x >> 7;
        x = x * 31 + 50; x ^= x >> 7;
        x = x * 31 + 51; x ^= x >> 7;
        x = x * 31 + 52; x ^= x >> 7;
        x = x * 31 + 53; x ^= x >> 7;
        x = x * 31 + 54; x ^= x >> 7;
        x = x * 31 + 55; x ^= x >> 7;
        x = x * 31 + 56; x ^= x >> 7;
        x = x * 31 + 57; x ^= x >> 7;
        x = x * 31 + 58; x ^= x >> 7;
        x = x * 31 + 59; x ^= x >> 7;
        x = x * 31 + 60; x ^= x >> 7;
        x = x * 31 + 61; x ^= x >> 7;
        x = x * 31 + 62; x ^= x >> 7;
        x = x * 31 + 63; x ^= x >> 7;
        x = x * 31 + 64; x ^= x >> 7;
        x = x * 31 + 65; x ^= x >> 7;
        x = x * 31 + 66; x ^= x >> 7;
        x = x * 31 + 67; x ^= x >> 7;
        x = x * 31 + 68; x ^= x >> 7;
        x = x * 31 + 69; x ^= x >> 7;
        x = x * 31 + 70; x ^= x >> 7;
        x = x * 31 + 71; x ^= x >> 7;
        x = x * 31 + 72; x ^= x >> 7;
        x = x * 31 + 73; x ^= x >> 7;
        x = x * 31 + 74; x ^= x >> 7;
        x = x * 31 + 75; x ^= x >> 7;
        x = x * 31 + 76; x ^= x >> 7;
        x = x * 31 + 77; x ^= x >> 7;
        x = x * 31 + 78; x ^= x >> 7;
        x = x * 31 + 79; x ^= x >> 7;
        x = x * 31 + 80; x ^= x >> 7;
        x = x * 31 + 81; x ^= x >> 7;
        x = x * 31 + 82; x ^= x >> 7;
        x = x * 31 + 83; x ^= x >> 7;
        x = x * 31 + 84; x ^= x >> 7;
        x = x * 31 + 85; x ^= x >> 7;
        x = x * 31 + 86; x ^= x >> 7;
        x = x * 31 + 87; x ^= x >> 7;
        x = x * 31 + 88; x ^= x >> 7;
        x = x * 31 + 89; x ^= x >> 7;
        x = x * 31 + 90; x ^= x >> 7;
        x = x * 31 + 91; x ^= x >> 7;
        x = x * 31 + 92; x ^= x >> 7;
        x = x * 31 + 93; x ^= x >> 7;
        x = x * 31 + 94; x ^= x >> 7;
        x = x * 31 + 95; x ^= x >> 7;
        x = x * 31 + 96; x ^= x >> 7;
        x = x * 31 + 97; x ^= x >> 7;
        x = x * 31 + 98; x ^= x >> 7;
        x = x * 31 + 99; x ^= x >> 7;
        x = x * 31 + 100; x ^= x >> 7;
        x = x * 31 + 101; x ^= x >> 7;
        x = x * 31 + 102; x ^= x >> 7;
        x = x * 31 + 103; x ^= x >> 7;
        x = x * 31 + 104; x ^= x >> 7;
        x = x * 31 + 105; x ^= x >> 7;
        x = x * 31 + 106; x ^= x >> 7;
        x = x * 31 + 107; x ^= x >> 7;
        x = x * 31 + 108; x ^= x >> 7;
        x = x * 31 + 109; x ^= x >> 7;
        x = x * 31 + 110; x ^= x >> 7;
        x = x * 31 + 111; x ^= x >> 7;
        x = x * 31 + 112; x ^= x >> 7;
        x = x * 31 + 113; x ^= x >> 7;
        x = x * 31 + 114; x ^= x >> 7;
        x = x * 31 + 115; x ^= x >> 7;
        x = x * 31 + 116; x ^= x >> 7;
        x = x * 31 + 117; x ^= x >> 7;
        x = x * 31 + 118; x ^= x >> 7;
        x = x * 31 + 119; x ^= x >> 7;
        x = x * 31 + 120; x ^= x >> 7;
        x = x * 31 + 121; x ^= x >> 7;
        x = x * 31 + 122; x ^= x >> 7;
        x = x * 31 + 123; x ^= x >> 7;
        x = x * 31 + 124; x ^= x >> 7;
        x = x * 31 + 125; x ^= x >> 7;
        x = x * 31 + 126; x ^= x >> 7;
        x = x * 31 + 127; x ^= x >> 7;
        x = x * 31 + 128; x ^= x >> 7;
        x = x * 31 + 129; x ^= x >> 7;
        x = x * 31 + 130; x ^= x >> 7;
        x = x * 31 + 131; x ^= x >> 7;
        x = x * 31 + 132; x ^= x >> 7;
        x = x * 31 + 133; x ^= x >> 7;
        x = x * 31 + 134; x ^= x >> 7;
        x = x * 31 + 135; x ^= x >> 7;
        x = x * 31 + 136; x ^= x >> 7;
        x = x * 31 + 137; x ^= x >> 7;
        x = x * 31 + 138; x ^= x >> 7;
        x = x * 31 + 139; x ^= x >> 7;
        x = x * 31 + 140; x ^= x >> 7;
        x = x * 31 + 141; x ^= x >> 7;
        x = x * 31 + 142; x ^= x >> 7;
        x = x * 31 + 143; x ^= x >> 7;
        x = x * 31 + 144; x ^= x >> 7;
        x = x * 31 + 145; x ^= x >> 7;
        x = x * 31 + 146; x ^= x >> 7;
        x = x * 31 + 147; x ^= x >> 7;
        x = x * 31 + 148; x ^= x >> 7;
        x = x * 31 + 149; x ^= x >> 7;
        x = x * 31 + 150; x ^= x >> 7;
        x = x * 31 + 151; x ^= x >> 7;
        x = x * 31 + 152; x ^= x >> 7;
        x = x * 31 + 153; x ^= x >> 7;
        x = x * 31 + 154; x ^= x >> 7;
        x = x * 31 + 155; x ^= x >> 7;
        x = x * 31 + 156; x ^= x >> 7;
        x = x * 31 + 157; x ^= x >> 7;
        x = x * 31 + 158; x ^= x >> 7;
        x = x * 31 + 159; x ^= x >> 7;
        return x;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static long StraightLoop(long ticks)
    {
        long t0 = Stopwatch.GetTimestamp(), x = 5;
        while (Stopwatch.GetTimestamp() - t0 < ticks) x = Straight(x);
        return x;
    }


    public static int Main(string[] args)
    {
        double secs = args.Length > 0 ? double.Parse(args[0], System.Globalization.CultureInfo.InvariantCulture) : 10;
        int unitUs = args.Length > 1 ? int.Parse(args[1]) : 2000;
        bool fail = args.Length > 2 && args[2] == "fail", ntr = args.Length > 2 && args[2] == "nt";
        long f = Stopwatch.Frequency, unit = unitUs * f / 1000000;
        long a = 0, b = 0, ns = 0, nw = 0, st = 0, nt = 0; int rounds = 0;
        long start = Stopwatch.GetTimestamp(), end = start + (long)(secs * f);
        while (Stopwatch.GetTimestamp() < end)
        {
            long t0 = Stopwatch.GetTimestamp();
            _sink += SpinA(3 * unit);
            long t1 = Stopwatch.GetTimestamp();
            _sink += Middle(unit);
            long t2 = Stopwatch.GetTimestamp();
            k15t_native_spin(unitUs);
            long t3 = Stopwatch.GetTimestamp();
            k15t_native_wait(unitUs);
            long t4 = Stopwatch.GetTimestamp();
            _sink += StraightLoop(unit);
            long t5 = Stopwatch.GetTimestamp();
            if (ntr) k15t_native_spin_nt(unitUs);   // (the "nt" mode only: it moves the other parts' samples -- a separate, INFO-only run)
            long t6 = Stopwatch.GetTimestamp();
            a += t1 - t0; b += t2 - t1; ns += t3 - t2; nw += t4 - t3; st += t5 - t4; nt += t6 - t5; rounds++;
        }
        long total = Stopwatch.GetTimestamp() - start;
        k15t_report(a, b, ns, nw, st, total, f, rounds);
        if (ntr) k15t_report_nt(nt, total);
        if (fail) k15t_fail_now(1000);   // (never returns: exit 3)
        k15t_end();   // (inside a P/Invoke: a GC-safe region, as the Vita host's CPend checkpoint is)
        return _sink == 42 ? 1 : 0;
    }
}
