using Shepherd.Engine.Native;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.4 cdispatch (vita/notes/kit14-4-cdispatch.md): the per-frame dispatch's own work, cut where it repeats itself.
/// <para><b>(1) The phase lists follow the active list.</b> Each phase (FixedUpdate / Update / LateUpdate) keeps the active behaviours that
/// have its message, in the active list's order. Any change of the active list -- a behaviour enabled, disabled or destroyed, the order sort
/// -- made every phase's next snapshot rebuild its list from the whole active list (two passes over every active behaviour per phase). Now an
/// enable appends the behaviour to the lists of its messages (the active list's own append), a removal takes it out of them (the first
/// occurrence, as the active list's Remove), a destroyed behaviour that was not active changes nothing, and a sort that moved no member
/// leaves them alone; a sort that did move one makes the lists rebuild as before. A list is therefore always the filter of the active list:
/// the same members in the same order. A member's bound delegate is made where the rebuild made it: at the phase's first snapshot after the
/// enable, in list order, for the members still listed then (an entry waits as <see cref="K144Pending"/> until that snapshot).</para>
/// <para><b>(2) The Update loop's plain callbacks.</b> Under the spine batch schedule (kit 14.3) every Update callback is preceded by
/// K143Spine.BeforeUpdate. For a behaviour whose type the schedule does not name, that hook only (a) joins the skeleton jobs still pending
/// and (b) ends the open run. Right after a plain callback that went through CallD's delegate path with the schedule bound, neither is
/// possible: CallD's After() joined whatever that callback handed (no run was open, so After() does not return early), and no game code ran
/// since. The loop then calls the next plain callback without the hook. Any other case (the first callback of the loop, a named updater
/// type, the callback after one, a callback that goes through Invoke, the schedule not bound yet) takes the hook as before.</para>
/// <para><c>SHEPHERD_K144_DISPATCH=0</c>: kit 14.3 exactly (both parts off). <c>=check</c>: both parts on and verified at every use -- each
/// phase list and its delegates against the rebuild from the active list, each skipped hook against the schedule's own state
/// (K143Spine.K144QuietNow); a difference is a <c>FAIL [k144]</c> line and the old path is taken. <c>SHEPHERD_K144_DISPATCH_LISTS=0</c>: part (1) off.
/// Part (2) is opt-in: <c>SHEPHERD_K144_DISPATCH_HOOK=1</c>.</para></summary>
public static partial class Lifecycle
{
    static readonly string K144Setting = (Environment.GetEnvironmentVariable("SHEPHERD_K144_DISPATCH") ?? "").Trim().ToLowerInvariant();
    /// <summary>The row (SHEPHERD_K144_DISPATCH; needs the phase lists and their delegates: SHEPHERD_HOTSPOTS / SHEPHERD_HOTSPOT_DELEGATES on).</summary>
    public static readonly bool K144On = K144Setting is "" or "1" or "on" or "check" && Shepherd.Engine.Render.HotCfg.On;
    static readonly bool K144Check = K144On && K144Setting == "check";
    static readonly bool K144Lists = K144On && Environment.GetEnvironmentVariable("SHEPHERD_K144_DISPATCH_LISTS") != "0";
    /// <summary>Part (2) is OPT-IN (SHEPHERD_K144_DISPATCH_HOOK=1): it leans on the batch schedule's hook as kit 14.3 has it, and kit 14.4's spine
    /// track reworks that hook; it is exact on 14.3's (the note's gates) and must pass =check on the merged tree before it is switched on.</summary>
    static readonly bool K144Hook = K144On && Shepherd.Engine.Render.HotCfg.Delegates && (Environment.GetEnvironmentVariable("SHEPHERD_K144_DISPATCH_HOOK") ?? "").Trim() is "1" or "on";
    /// <summary>The rebuilds' and the upkeep's own time, for the exit line: with the profiler on, or SHEPHERD_K144_DISPATCH_TIME=1 (two clock reads
    /// per rebuild / add / removal; nothing is timed otherwise). With the profiler on, the same times (and the rebuilds) are also prof.tsv count rows
    /// (K7Prof.CDispRebuilds / CDispRebuildUs / CDispUpkeepUs), so each profiler window -- the device's fight window -- has its own figure.</summary>
    static readonly bool K144Timed = Diag.K7Prof.On || Environment.GetEnvironmentVariable("SHEPHERD_K144_DISPATCH_TIME") == "1";
    static long _k144RebuildTicks, _k144UpkeepTicks, _k144RebuildUs, _k144UpkeepUs;
    /// <summary>The rebuild branch's clock (PhaseSnapshot): 0 when nothing is timed.</summary>
    static long K144T0() => K144Timed ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
    static void K144RebuildDone(long t0)
    {
        _k144Rebuilds++;
        if (t0 == 0) return;
        _k144RebuildTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        if (Diag.K7Prof.StackDepth > 0) Diag.K7Prof.Count(Diag.K7Prof.CDispRebuilds, 1);
        K144Count(Diag.K7Prof.CDispRebuildUs, _k144RebuildTicks, ref _k144RebuildUs);
    }
    static void K144UpkeepDone(long t0)
    {
        _k144UpkeepTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        K144Count(Diag.K7Prof.CDispUpkeepUs, _k144UpkeepTicks, ref _k144UpkeepUs);
    }
    /// <summary>The profiler's count row gets the whole microseconds the running total has reached since the last count (no rounding drift).
    /// Only inside a profiled frame (the frame zone open): the profiler is never started here, and what ran before its first frame is in no row,
    /// as its first frame's snapshot would clear it. Nothing without the profiler (K7Prof.Count: one bool test).</summary>
    static void K144Count(int c, long ticks, ref long counted)
    {
        long f = System.Diagnostics.Stopwatch.Frequency, us = ticks / f * 1000000 + ticks % f * 1000000 / f;
        if (us == counted) return;
        if (Diag.K7Prof.StackDepth > 0) Diag.K7Prof.Count(c, us - counted);
        counted = us;
    }
#if !SHEPHERD_EBOOT
    /// <summary>Mac test runs only (negative controls; each must make =check fail): SHEPHERD_K144_DISPATCH_NEG=append (a removal leaves the
    /// member listed), =order (an add goes to the front), =hook (the hook is skipped after ANY callback).</summary>
    static readonly string K144Neg = (Environment.GetEnvironmentVariable("SHEPHERD_K144_DISPATCH_NEG") ?? "").Trim().ToLowerInvariant();
#endif

    /// <summary>A listed member whose delegate the phase's next snapshot makes (never called: the snapshot replaces it first).</summary>
    static readonly Action K144Pending = () => { };
    static readonly int[] _k144Unres = new int[3];
    static long _k144Adds, _k144Removes, _k144NotActive, _k144SortsKept, _k144SortsMoved, _k144Rebuilds, _k144Stale, _k144Snaps, _k144Resolved;
    static long _k144HookSkipped, _k144HookTaken, _k144ListChecks, _k144HookChecks, _k144Fails;

    /// <summary>Active.Add(m) just ran (before the version moves): m joins the end of each current phase list whose message its type has.</summary>
    static void K144Added(NMono m)
    {
        long t0 = K144T0();
        var g = m.LifecycleMsgs as Msgs ?? (m.Managed != null ? For(m) : null);
        int ver = _activeVer; bool skipEmpty = K8Speed.SkipEmpty;
        for (int ph = 0; ph < 3; ph++)
        {
            if (_phaseVer[ph] != ver) continue;                    // (stale: the next snapshot rebuilds it)
            if (g == null) { _k144Stale++; continue; }             // (no message table can be made: left stale)
            if (PhaseMsg(g, ph) != null)
            {
                int k = _phaseN[ph];
                if (_phase[ph].Length <= k)
                {
                    int cap = k + 1 + (k + 1) / 4;
                    var a2 = new NMono[cap]; var d2 = new Action[cap];
                    Array.Copy(_phase[ph], a2, k); Array.Copy(_phaseD[ph], d2, k);
                    _phase[ph] = a2; _phaseD[ph] = d2;
                }
#if !SHEPHERD_EBOOT
                if (K144Neg == "order" && k > 0)
                {   // negative control: the new member first
                    Array.Copy(_phase[ph], 0, _phase[ph], 1, k); Array.Copy(_phaseD[ph], 0, _phaseD[ph], 1, k);
                    _phase[ph][0] = m; _phaseD[ph][0] = K144Pending; _phaseN[ph] = k + 1; _k144Unres[ph]++; _phaseVer[ph] = ver + 1; continue;
                }
#endif
                _phase[ph][k] = m; _phaseD[ph][k] = K144Pending; _phaseN[ph] = k + 1; _k144Unres[ph]++;
            }
            else if (skipEmpty && (g.Empty & (1 << ph)) != 0) _phaseSkip[ph]++;
            _phaseVer[ph] = ver + 1;
        }
        _k144Adds++;
        if (t0 != 0) K144UpkeepDone(t0);
    }

    /// <summary>A removal site just ran (before the version moves): <paramref name="removed"/> = Active.Remove(m) took m out. m then leaves
    /// each current phase list it is in (its first occurrence); a behaviour that was not in Active changes no list.</summary>
    static void K144Removed(NMono m, bool removed)
    {
        int ver = _activeVer;
        long t0 = removed ? K144T0() : 0;
        if (!removed)
        {
            for (int ph = 0; ph < 3; ph++) if (_phaseVer[ph] == ver) _phaseVer[ph] = ver + 1;
            _k144NotActive++; return;
        }
        var g = m.LifecycleMsgs as Msgs ?? (m.Managed != null ? For(m) : null);
        bool skipEmpty = K8Speed.SkipEmpty;
        for (int ph = 0; ph < 3; ph++)
        {
            if (_phaseVer[ph] != ver) continue;
            if (g == null) { _k144Stale++; continue; }
            if (PhaseMsg(g, ph) != null)
            {
#if !SHEPHERD_EBOOT
                if (K144Neg == "append") { _phaseVer[ph] = ver + 1; continue; }   // negative control: the member stays listed
#endif
                var a = _phase[ph]; var ad = _phaseD[ph]; int n = _phaseN[ph], i = 0;
                while (i < n && !ReferenceEquals(a[i], m)) i++;
                if (i == n) { _k144Stale++; continue; }            // (never expected: the list was the filter of Active; left stale = rebuilt)
                if (ReferenceEquals(ad[i], K144Pending)) _k144Unres[ph]--;
                if (i < n - 1) { Array.Copy(a, i + 1, a, i, n - 1 - i); Array.Copy(ad, i + 1, ad, i, n - 1 - i); }
                a[n - 1] = null; ad[n - 1] = null; _phaseN[ph] = n - 1;
            }
            else if (skipEmpty && (g.Empty & (1 << ph)) != 0) _phaseSkip[ph]--;
            _phaseVer[ph] = ver + 1;
        }
        _k144Removes++;
        if (t0 != 0) K144UpkeepDone(t0);
    }

    /// <summary>The order sort just ran (before the version moves): if no member moved, the current phase lists stay current.</summary>
    static void K144Sorted(bool moved)
    {
        if (moved) { _k144SortsMoved++; return; }
        int ver = _activeVer;
        for (int ph = 0; ph < 3; ph++) if (_phaseVer[ph] == ver) _phaseVer[ph] = ver + 1;
        _k144SortsKept++;
    }

    /// <summary>The phase's snapshot: the members appended since the last one get their delegates, in list order (PhaseDelegate, as the
    /// rebuild calls it for every member).</summary>
    static void K144Resolve(int ph)
    {
        long t0 = K144T0();
        var a = _phase[ph]; var ad = _phaseD[ph]; int n = _phaseN[ph], left = _k144Unres[ph];
        for (int i = 0; i < n && left > 0; i++)
            if (ReferenceEquals(ad[i], K144Pending)) { ad[i] = PhaseDelegate(a[i], PhaseMsg(For(a[i]), ph), ph); left--; _k144Resolved++; }
        _k144Unres[ph] = 0;
        if (t0 != 0) K144UpkeepDone(t0);
    }

    /// <summary>=check: the list, its delegates and the skipped-call count against the rebuild from the active list (the old computation).</summary>
    static void K144CheckLists(int ph)
    {
        _k144ListChecks++;
        int k = 0, sk = 0, bit = 1 << ph; bool bad = false; string why = null;
        var a = _phase[ph]; var ad = _phaseD[ph]; int n = _phaseN[ph];
        foreach (var m in Active)
        {
            var g = For(m); var mi = PhaseMsg(g, ph);
            if (mi == null) { if (K8Speed.SkipEmpty && (g.Empty & bit) != 0) sk++; continue; }
            if (k >= n || !ReferenceEquals(a[k], m)) { bad = true; why ??= $"member {k} is {(k < n ? a[k]?.Name : "(none)")}, the active list's is {m.Name}"; break; }
            var d = PhaseDelegate(m, mi, ph);
            if (!ReferenceEquals(ad[k], d)) { bad = true; why ??= $"member {k} '{m.Name}': the delegate differs"; break; }
            k++;
        }
        if (!bad && k != n) { bad = true; why = $"{n} members, the active list gives {k}"; }
        if (!bad && K8Speed.SkipEmpty && sk != _phaseSkip[ph]) { bad = true; why = $"skipped-call count {_phaseSkip[ph]}, the active list gives {sk}"; }
        if (!bad) return;
        if (_k144Fails++ < 8) Log.Warn($"FAIL [k144] dispatch check: phase {ph} at frame {Time.FrameCount}: {why} -- rebuilt from the active list");
        _phaseVer[ph] = -1 - _activeVer;   // (never equal to the version: the caller's next snapshot rebuilds; this one is rebuilt here)
        int c = 0; foreach (var m in Active) if (PhaseMsg(For(m), ph) != null) c++;
        if (_phase[ph].Length < c) { _phase[ph] = new NMono[c + c / 4]; _phaseD[ph] = new Action[c + c / 4]; }
        a = _phase[ph]; ad = _phaseD[ph]; k = 0;
        foreach (var m in Active) { var mi = PhaseMsg(For(m), ph); if (mi != null) { a[k] = m; ad[k++] = PhaseDelegate(m, mi, ph); } }
        Array.Clear(a, k, n > k ? n - k : 0); Array.Clear(ad, k, n > k ? n - k : 0);
        _phaseN[ph] = k; _phaseSkip[ph] = sk; _k144Unres[ph] = 0; _phaseVer[ph] = _activeVer;
    }

    /// <summary>The Update loop under the spine batch schedule (UpdateLoopChecked's device path: the same visits, tests, hooks' effects and
    /// calls), with part (2): a plain callback right after a plain callback that CallD ran through its delegate takes no BeforeUpdate.</summary>
    static void UpdateLoopK144(int nu, Action[] ud, bool pf, bool k7)
    {
        bool quiet = false; long skipped = 0, taken = 0;
        for (int i = 0; i < nu; i++)
        {
            var m = _updateBuf[i]; if (pf && i + 1 < nu) Prefetch.Line(_updateBuf[i + 1]);
            if (m.Started && m.IsEnabledCalled)
            {
                var g = For(m); var d = ud[i]; object mo = m.Managed;
                int pl = g.K144Plain;
                if (pl == 0 && mo != null) g.K144Plain = (sbyte)(pl = K143Spine.K144Named(mo.GetType()) ? 2 : 1);
#if !SHEPHERD_EBOOT
                Diag.K143SpineLog.See(mo); Diag.TestSpine.BeforeUpdate(mo);   // (UpdateLoopChecked's Mac test lines, at their place)
#endif
                bool bound = K143Spine.Active;
                if (quiet && pl == 1 && bound)
                {
                    skipped++;
                    if (K144Check && !K143Spine.K144QuietNow())
                    {
                        if (_k144Fails++ < 8) Log.Warn($"FAIL [k144] dispatch check: frame {Time.FrameCount}, Update callback {i} ({mo?.GetType().FullName} '{m.Name}'): the hook was skipped with the schedule not at rest -- taken");
                        K143Spine.BeforeUpdate(mo);
                    }
                    else if (K144Check) _k144HookChecks++;
                }
                else { taken++; K143Spine.BeforeUpdate(mo); }
                // (CallD's own test of the delegate path, made before the call: after it, After() has joined what the callback handed)
                quiet = pl == 1 && bound && d != null && ReferenceEquals(d.Target, mo);
#if !SHEPHERD_EBOOT
                if (K144Neg == "hook") quiet = true;   // negative control: skipped after any callback
#endif
                if (k7) Diag.K7Prof.Push(K7Id(m, PhUpdate));
                CallD(m, g.Update, d, "Update");
                if (k7) Diag.K7Prof.Pop();
                K143Spine.AfterUpdate();
            }
        }
        _k144HookSkipped += skipped; _k144HookTaken += taken;
#if !SHEPHERD_EBOOT
        Diag.TestSpine.EndUpdates();
#endif
        K143Spine.EndUpdates();
    }

#if !SHEPHERD_EBOOT
    // ---- Mac check: the call order log (SHEPHERD_K144_CALLTRACE=<file>): one line per frame -- the callbacks Call / CallD made (count) and a
    // hash of them in order (message, type, object name); with SHEPHERD_K144_CALLTRACE_FULL=<from>-<to> also one line per callback in those frames.
    static readonly System.IO.StreamWriter K144Trace = Environment.GetEnvironmentVariable("SHEPHERD_K144_CALLTRACE") is { Length: > 0 } tf ? new System.IO.StreamWriter(tf) : null;
    static readonly int[] K144TraceFull = Environment.GetEnvironmentVariable("SHEPHERD_K144_CALLTRACE_FULL") is { Length: > 0 } ff && ff.Split('-') is { Length: 2 } fp ? new[] { int.Parse(fp[0]), int.Parse(fp[1]) } : null;
    static ulong _k144Th = 14695981039346656037UL; static long _k144Tn, _k144Tall;
    static void K144TraceMix(string s) { ulong h = _k144Th; if (s != null) foreach (char c in s) { h ^= c; h *= 1099511628211UL; } h ^= 0xff; h *= 1099511628211UL; _k144Th = h; }
    static void K144TraceCall(NObj n, string what)
    {
        string t = n.Managed?.GetType().FullName, nm = n.Name;
        K144TraceMix(what); K144TraceMix(t); K144TraceMix(nm); _k144Tn++;
        if (K144TraceFull != null && Time.FrameCount >= K144TraceFull[0] && Time.FrameCount <= K144TraceFull[1]) K144Trace.WriteLine($"c\t{Time.FrameCount}\t{_k144Tn}\t{what}\t{t}\t{nm}");
    }
    static void K144TraceFrame(int frame)
    {
        _k144Tall += _k144Tn;
        K144Trace.WriteLine($"f\t{frame}\t{_k144Tn}\t{_k144Th:x16}"); _k144Tn = 0;   // (the hash runs on: a frame's line covers everything before it too)
        if ((frame & 255) == 0) K144Trace.Flush();
    }
    /// <summary>Boot's exit: the trace closed.</summary>
    public static void K144TraceEnd() { if (K144Trace == null) return; K144Trace.WriteLine($"end\t{_k144Tall}\t{_k144Th:x16}"); K144Trace.Flush(); K144Trace.Dispose(); }
#endif

    static string K144Times() => !K144Timed ? "" : FormattableString.Invariant($" (timed: the rebuilds {_k144RebuildTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} ms, the lists' upkeep {_k144UpkeepTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:F1} ms)");
    /// <summary>The exit line (null with the row off).</summary>
    public static string K144Summary()
    {
        if (!K144On) return Shepherd.Engine.Render.HotCfg.On && K144Setting is "0" or "off" ? $"[k144] dispatch: off (SHEPHERD_K144_DISPATCH=0): kit 14.3's phase lists and Update loop; {_k144Rebuilds} rebuilds from the whole active list{K144Times()}" : null;
        return $"[k144] dispatch (SHEPHERD_K144_DISPATCH=0 = kit 14.3){(K144Check ? " CHECK" : "")}: phase lists {(K144Lists ? "follow the active list" : "off")}: {_k144Adds} adds, {_k144Removes} removals, " +
               $"{_k144NotActive} destroyed while not active (no list changed), sorts {_k144SortsKept} moved nothing / {_k144SortsMoved} moved a member, {_k144Rebuilds} rebuilds from the whole active list, " +
               $"{_k144Resolved} delegates made at a snapshot, {_k144Stale} left stale{K144Times()}; the Update loop's plain callbacks {(K144Hook ? $"on (SHEPHERD_K144_DISPATCH_HOOK=1): {_k144HookSkipped} hooks not repeated, {_k144HookTaken} taken" : "off (opt-in, SHEPHERD_K144_DISPATCH_HOOK=1)")}" +
               (K144Check ? $"; check: {_k144ListChecks} list snapshots and {_k144HookChecks} skipped hooks compared, {_k144Fails} differ" : "") +
               (_k144Fails > 0 ? " -- FAIL [k144]: see the lines above" : "");
    }
}
