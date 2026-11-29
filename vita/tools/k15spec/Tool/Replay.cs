// Kit 15 studies: `k15spec replay <instr dir> <rw rec dir> --win <a-b> [--time <time rec dir>] [--weights <tsv>] [--out <dir>] [--label <name>]
//                  [--entries-out <file>] [--cr <us>] [--cw <us>] [--dispatch <us>] [--probe <n>] [--fixed-heavier]`
// (--fixed-heavier: the first round's fixed-step model, the switch back -- the step's units made x the device's steps heavier, not copied)
// (A batch = one phase of a frame; see the segments comment.)
// The offline replay of one recorded window (Rec.cs): the census (each unit's class, the frame's script time split by class and phase, Amdahl with
// 1-3 helper cores) and the speculation study (run-ahead on 1-3 helper cores, commits in the original order on core 0, a conflict = an earlier
// unit committed a write into this unit's inputs after its run-ahead started -> rerun on core 0), per script type and per frame.
// Unit times: the device's own per-type profile when --weights has the type (prof.tsv of a device run, cut by devweights.py), else the Mac's `time`
// run scaled by the matched types' device / Mac ratio. Everything printed is a model of the recorded frames: MEASURED-M structure, ESTIMATE times.
using System.Globalization;
using System.Text;

public static class Replay
{
    sealed class U
    {
        public int Frame, Seq, Mid, Type, NR, NW, Seg; public long Owner; public double MacMs, W; public ushort[] Acts; public ulong[] Keys; public byte[] Fl;
        public byte Kind, Cls; public string TKey; public bool Order, Time0; public int NIn, NWr;
        public bool Step, StepStart, Dev;   // a fixed-step unit (FixedUpdate / a physics message of the step) and the first unit of one device step's batch
        public U CopyOf(bool start) => new U { Frame = Frame, Seq = Seq, Mid = Mid, Type = Type, NR = NR, NW = NW, Owner = Owner, MacMs = MacMs, W = W, Acts = Acts, Keys = Keys, Fl = Fl,
            Kind = Kind, TKey = TKey, Order = Order, Time0 = Time0, NIn = NIn, NWr = NWr, Step = true, StepStart = start, Dev = Dev };
    }
    static readonly string[] KindNames = { "Update", "LateUpdate", "FixedUpdate", "coroutine", "lifecycle", "physics", "lambda", "other", "async" };
    static readonly string[] ClsNames = { "A touches only itself", "B reads shared state", "C writes shared state", "D order-sensitive" };
    // the acts that make a unit order-sensitive by kit 7's rule (a log line, an allocation, a delegate call, a physics query are not: their effects are tracked or have none)
    // (verify round, finding 5: + a wall-clock read -- a unit that reads the wall clock or a playhead ahead of its turn reads another value)
    static readonly int[] OrderActs = { Acts.RNG, Acts.SPAWN, Acts.DESTROY, Acts.SETACTIVE, Acts.SETPARENT, Acts.ENABLE, Acts.ADDCOMP, Acts.CORO_START, Acts.CORO_STOP, Acts.INVOKE, Acts.MESSAGE, Acts.EVENT, Acts.AUDIO, Acts.TWEEN, Acts.TIMESET, Acts.STATICW, Acts.UNKRECV, Acts.WALL };
    const ulong KeyRng = (1UL << 24) | Acts.G_RNG;
    static double cR = 0.12, cW = 0.20, cDispatch = 8, cValidate = 0.05, cCommitKey = 0.08, cCommitUnit = 2, cAct = 10;   // device microseconds (ESTIMATE; --cr / --cw from the prototype)
    static StringBuilder _o = new(); static void P(string s = "") { _o.AppendLine(s); Console.WriteLine(s); }
    static string F(double v, int d = 2) => v.ToString("F" + d, CultureInfo.InvariantCulture);

    public static int Run(string[] a)
    {
        string explain = null; double forceS = 0, forceSteps = 0; bool heavier = false; string instr = a[0], rec = a[1], win = null, timeDir = null, weights = null, outDir = null, label = null, entriesOut = null; int probe = 0;
        for (int i = 2; i < a.Length; i++)
            switch (a[i])
            {
                case "--win": win = a[++i]; break; case "--time": timeDir = a[++i]; break; case "--weights": weights = a[++i]; break; case "--out": outDir = a[++i]; break;
                case "--label": label = a[++i]; break; case "--explain": explain = a[++i]; break; case "--entries-out": entriesOut = a[++i]; break; case "--probe": probe = int.Parse(a[++i]); break;
                case "--cr": cR = double.Parse(a[++i], CultureInfo.InvariantCulture); break; case "--cw": cW = double.Parse(a[++i], CultureInfo.InvariantCulture); break;
                case "--dispatch": cDispatch = double.Parse(a[++i], CultureInfo.InvariantCulture); break;
                case "--fixed-heavier": heavier = true; break;
                case "--scale": forceS = double.Parse(a[++i], CultureInfo.InvariantCulture); break; case "--steps": forceSteps = double.Parse(a[++i], CultureInfo.InvariantCulture); break;
            }
        var methods = File.ReadLines(Path.Combine(instr, "methods.tsv")).Select(l => l.Split('\t')).ToArray();   // id, name, kind, owner type
        var fields = File.ReadAllLines(Path.Combine(instr, "fields.tsv")).Select(l => l.Split('\t')[1]).ToArray();
        var libtypes = File.ReadAllLines(Path.Combine(instr, "libtypes.tsv")).Select(l => l.Split('\t')[1]).ToArray();
        var types = File.ReadAllLines(Path.Combine(rec, "types.tsv")).Select(l => l.Split('\t')[1]).ToArray();
        int[] objType; { var b = File.ReadAllBytes(Path.Combine(rec, "objtypes.bin")); objType = new int[b.Length / 4]; Buffer.BlockCopy(b, 0, objType, 0, b.Length); }
        if (entriesOut != null)
        {
            var set = new SortedSet<int>(); foreach (var f in Directory.GetFiles(rec, "win-*.bin")) foreach (var u in Read(f, out _, out _)) set.Add(u.Mid);
            File.WriteAllLines(entriesOut, set.Select(m => m + "\t" + methods[m][1])); Console.WriteLine($"{set.Count} entry methods -> {entriesOut}"); return 0;
        }
        var us = Read(Path.Combine(rec, $"win-{win}.bin"), out long freq, out int mode);
        if (us.Count == 0) { Console.Error.WriteLine("no units"); return 1; }
        bool haveTime = false; int timeMiss = 0, timeMoved = 0, mergedN = 0, capped = 0; double cappedMs = 0;
        if (timeDir != null)
        {
            var ts = Read(Path.Combine(timeDir, $"win-{win}.bin"), out long tf, out int tmode);
            if (ts.Count != us.Count) Console.Error.WriteLine($"WARNING: the time run has {ts.Count} units, the rw run {us.Count}: joined by (frame, seq)");
            // the join (verify round): a unit's partner = the time run's unit of the same frame, the same entry method and the same n-th call of that
            // method in the frame -- on two identical runs exactly the (frame, seq) pairs; on a route that is not frame-exact between runs (the base's
            // free path thread: the 100-follower pair parted at f2301 this round) the calls of each method still pair up in their order
            static IEnumerable<((int, int, int) k, U u)> Keyed(List<U> l, int off)
            { var occ = new Dictionary<(int, int), int>(); foreach (var x in l) { occ.TryGetValue((x.Frame, x.Mid), out var o); occ[(x.Frame, x.Mid)] = o + 1; yield return ((x.Frame + off, x.Mid, o), x); } }
            var d = new Dictionary<(int, int, int), U>(); foreach (var (k, t) in Keyed(ts, 0)) d[k] = t;
            // a unit without a partner in the time run gets its entry method's mean time there
            var mean = ts.GroupBy(t => t.Mid).ToDictionary(g => g.Key, g => g.Average(t => t.MacMs)); double allMean = ts.Count > 0 ? ts.Average(t => t.MacMs) : 0;
            // (the frame offset with the most partners is used: 0 on every gated route; kept for a route whose two runs are a frame apart)
            int best = 0, bestN = -1;
            foreach (int off in new[] { 0, 1, -1, 2, -2 }) { int n = 0; foreach (var (k, u) in Keyed(us, off)) if (d.ContainsKey(k)) n++; if (n > bestN) { bestN = n; best = off; } }
            if (best != 0) Console.Error.WriteLine($"note: the time run is joined at frame offset {best}");
            int miss = 0, seqMoved = 0;
            foreach (var (k, u) in Keyed(us, best)) { if (d.TryGetValue(k, out var t)) { u.MacMs = t.MacMs; if (t.Seq != u.Seq) seqMoved++; } else { miss++; u.MacMs = mean.TryGetValue(u.Mid, out var mm) ? mm : allMean; } }
            haveTime = true; timeMiss = miss; timeMoved = seqMoved;
        }
        // ---- a coroutine step = the engine's MoveNext and the Current it asks for right after: one unit ----
        {
            var merged = new List<U>(us.Count); int nm = 0;
            foreach (var u in us)
            {
                var prev = merged.Count > 0 ? merged[^1] : null; var mn = methods[u.Mid][1];
                if (prev != null && prev.Frame == u.Frame && prev.Owner == u.Owner && u.Owner != 0 && mn.EndsWith("IEnumerator.get_Current", StringComparison.Ordinal) && methods[prev.Mid][2] == "coroutine")
                {
                    var d = new Dictionary<ulong, byte>(); for (int i = 0; i < prev.Keys.Length; i++) d[prev.Keys[i]] = prev.Fl[i];
                    for (int i = 0; i < u.Keys.Length; i++) { if (d.TryGetValue(u.Keys[i], out var f)) d[u.Keys[i]] = (byte)(f | (u.Fl[i] & 2)); else d[u.Keys[i]] = u.Fl[i]; }   // (a location the step wrote first is not an input of the pair)
                    prev.Keys = d.Keys.ToArray(); prev.Fl = d.Values.ToArray(); prev.MacMs += u.MacMs; prev.NR += u.NR; prev.NW += u.NW; for (int i = 0; i < Acts.N; i++) prev.Acts[i] = (ushort)Math.Min(65535, prev.Acts[i] + u.Acts[i]);
                    nm++; continue;
                }
                merged.Add(u);
            }
            us = merged; mergedN = nm;
        }
        // ---- names, kinds ----
        string TypeName(int t) => t >= 0 && t < types.Length ? Norm(types[t]) : "?";
        foreach (var u in us)
        {
            var m = methods[u.Mid]; u.Kind = (byte)Math.Max(0, Array.IndexOf(KindNames, m[2]));
            string mname = m[1].Substring(m[1].LastIndexOf("::", StringComparison.Ordinal) + 2);
            string tn = u.Type >= 0 ? TypeName(u.Type) : Norm(m[3]);
            u.TKey = u.Kind == 3 ? tn + "|coroutine" : u.Kind <= 2 ? tn + "|" + KindNames[u.Kind] : u.Kind == 4 ? tn + "|" + mname : Norm(m[3]) + "|" + mname;
            foreach (var x in OrderActs) if (u.Acts[x] != 0) { u.Order = true; break; }
            u.Time0 = u.Acts[Acts.TIMESET] != 0 || u.Acts[Acts.WALL] != 0;   // (widened: only these keep a unit on core 0 -- a wall-clock read cannot be queued, its value is used)
            for (int i = 0; i < u.Keys.Length; i++) { if ((u.Fl[i] & 1) != 0) u.NIn++; if ((u.Fl[i] & 2) != 0) u.NWr++; }
        }
        var frames = us.GroupBy(u => u.Frame).OrderBy(g => g.Key).Select(g => g.ToList()).ToList(); int nf = frames.Count;
        // ---- the fixed step (verify round, finding 3): a frame's FixedUpdate units and the physics messages of the step = the FixedUpdate /
        // physics units before its first Update / LateUpdate / coroutine unit. The recording has the Mac's 0-1 step a frame (1/60 s frames, steps of
        // 0.02 s); the device has its own steps a frame, each a batch of its own: those units are COPIED once per device step below (not made
        // heavier), so each copy pays its own hand-off, tracking, checks and commit and packs as its own short batch. A physics message after the
        // step (the sync exits of the game's own SetActive / Destroy) is an event of the frame, not of a step: counted once. ----
        foreach (var fr in frames)
        {
            int end = fr.FindIndex(u => u.Kind is 0 or 1 or 3); if (end < 0) end = fr.Count; bool first = true;
            if (!heavier) for (int i = 0; i < end; i++) if (fr[i].Kind is 2 or 5) { fr[i].Step = true; fr[i].StepStart = first; first = false; }
        }
        // ---- unit times (device ms) ----
        // the Mac's own hitches inside a unit (a first call compiled, a collection) are not the script's time: a type with 8+ calls in the window has each
        // call capped at 5x the type's median; the types with fewer calls (one-off events: a door, a menu opening) are kept as measured and listed apart
        if (haveTime)
            foreach (var g in us.GroupBy(u => u.TKey))
            {
                var l = g.Select(u => u.MacMs).OrderBy(x => x).ToList(); if (l.Count < 8) continue; double cap = 5 * l[l.Count / 2]; if (cap <= 0) continue;
                foreach (var u in g) if (u.MacMs > cap) { capped++; cappedMs += u.MacMs - cap; u.MacMs = cap; }
            }
        var macCalls = us.GroupBy(u => u.TKey).ToDictionary(g => g.Key, g => (n: g.Count(), ms: g.Sum(u => u.MacMs)));
        // device per-call time of a type row: the row's time without its longest call (a hitch: a load, a collection inside it) over the other calls
        var dev = new Dictionary<string, (double calls, double ms, double frames, double max)>(); double devSteps = 0; const double MacSteps = 50.0 / 60.0;
        if (weights != null) foreach (var l in File.ReadLines(weights))
            {
                if (l.StartsWith("#fixedsteps ", StringComparison.Ordinal)) { devSteps = double.Parse(l.Substring(12), CultureInfo.InvariantCulture); continue; }
                if (l.Length == 0 || l[0] == '#') continue; var p = l.Split('\t');
                dev[p[0]] = (double.Parse(p[1], CultureInfo.InvariantCulture), double.Parse(p[2], CultureInfo.InvariantCulture), double.Parse(p[3], CultureInfo.InvariantCulture), p.Length > 4 ? double.Parse(p[4], CultureInfo.InvariantCulture) : 0);
            }
        double PerCall((double calls, double ms, double frames, double max) d) => d.calls > 1 && d.max > 0.5 * d.ms ? (d.ms - d.max) / (d.calls - 1) : d.ms / d.calls;
        if (forceSteps > 0) devSteps = forceSteps;
        double Rfix = devSteps > 0 ? devSteps / MacSteps : 1; int matched = 0;
        var ratios = new List<double>();
        foreach (var kv in macCalls) if (dev.TryGetValue(kv.Key, out var dv)) { matched++; if (haveTime && kv.Value.n >= 20 && kv.Value.ms / kv.Value.n > 0.0005) ratios.Add(PerCall(dv) / (kv.Value.ms / kv.Value.n)); }
        ratios.Sort(); double S = forceS > 0 ? forceS : ratios.Count > 0 ? ratios[ratios.Count / 2] : 1;
        double devScripts = 0, matchedMs = 0, unmatchedMs = 0, rareMs = 0;
        foreach (var u in us)
        {
            var mc = macCalls[u.TKey]; double fx = heavier ? (u.Kind is 2 or 5 ? Rfix : 1) : u.Step ? 1 : u.Kind == 2 ? Rfix : 1;   // (a step's units: copied per device step below; a FixedUpdate outside the step block, if any, x the steps)
            if (dev.TryGetValue(u.TKey, out var dv)) { double pc = PerCall(dv); u.W = fx * (haveTime && mc.ms > 0 ? pc * mc.n * (u.MacMs / mc.ms) : pc); u.Dev = true; }
            else u.W = (haveTime ? u.MacMs : u.MacMs * 0.2) * S * fx;
        }
        devScripts = us.Sum(u => u.W);
        var ownTypes = methods.Select(m => Norm(m[3])).ToHashSet();
        bool Own(string key) { var t = key.Substring(0, key.IndexOf('|')); if (ownTypes.Contains(t)) return true; int lt = t.IndexOf(".<", StringComparison.Ordinal); return lt > 0 && ownTypes.Contains(t.Substring(0, lt)); }
        var opaque = dev.Where(kv => !Own(kv.Key)).OrderByDescending(kv => kv.Value.ms).ToList();
        double opaqueMs = opaque.Sum(kv => kv.Value.ms / kv.Value.frames);
        double devOwn = dev.Where(kv => Own(kv.Key)).Sum(kv => kv.Value.ms / kv.Value.frames);

        P($"# {label ?? win}: window f{win}, {nf} frames, {us.Count} units ({F((double)us.Count / nf, 1)} a frame); recorder mode {(mode == 1 ? "time" : "rw")}{(haveTime ? $" + the time run{(timeMiss > 0 ? $" ({timeMiss} units without a partner there: their method's mean time)" : "")}{(timeMoved > 0 ? $" ({timeMoved} partners at another place in their frame: the two runs are not frame-exact)" : "")}" : " (NO time run: rw ticks, inflated)")}");
        // the copies: Rfix device steps per recorded step, error-diffused over the window (whole copies; their mean is Rfix exactly)
        int stepBlocks = 0, stepCopies = 0; double stepAcc = 0;
        for (int fi = 0; fi < frames.Count; fi++)
        {
            var fr = frames[fi]; int last = fr.FindLastIndex(u => u.Step); if (last < 0) continue;
            var block = fr.Where(u => u.Step).ToList(); stepBlocks++;
            stepAcc += Rfix; int n = Math.Max(1, (int)Math.Floor(stepAcc + 1e-9)); stepAcc -= n; stepCopies += n;
            var nl = new List<U>(fr.Count + (n - 1) * block.Count); nl.AddRange(fr.Take(last + 1));
            for (int k = 1; k < n; k++) for (int i = 0; i < block.Count; i++) nl.Add(block[i].CopyOf(i == 0));
            nl.AddRange(fr.Skip(last + 1)); frames[fi] = nl;
        }
        int recordedUnits = us.Count; us = frames.SelectMany(f => f).ToList();
        devScripts = us.Sum(u => u.W); matchedMs = us.Where(u => u.Dev).Sum(u => u.W); unmatchedMs = devScripts - matchedMs;
        P($"unit times: {(weights != null ? $"device profile {Path.GetFileName(weights)} (per call, per type): {matched} of {macCalls.Count} type rows matched = {F(100 * matchedMs / devScripts, 1)} % of the script time; the rest = Mac time x {F(S, 1)} (the matched types' median device / Mac ratio)" : $"Mac time x {F(S, 1)} (no device profile for this place: the scale is the other places' median device / Mac ratio, --scale)")}");
        P($"fixed steps: the device's {F(devSteps, 2)} a frame{(weights != null ? "" : " (--steps)")} = x{F(Rfix, 2)} the recording's 1/60 s frame; {stepBlocks} recorded steps -> {stepCopies} device steps, each a batch of its own ({F((double)stepCopies / nf, 2)} a frame; {us.Count - recordedUnits} unit copies)");
        { double rare = us.Where(u => macCalls[u.TKey].n < 8).Sum(u => u.W); P($"units: {mergedN} coroutine Current calls joined to their step; {capped} calls capped at 5x their type's median Mac time ({F(cappedMs)} ms of Mac hitches taken out); one-off unit types (fewer than 8 calls in the window, kept as measured: Mac first-call compile time is inside, an upper bound) {F(rare / nf)} ms a frame of the scripts below"); rareMs = rare / nf; }
        P($"scripts recorded: {F(devScripts / nf)} ms a frame (ESTIMATE on the device){(weights != null ? $"; the device window's own rows: the instrumented assembly's scripts {F(devOwn)} ms a frame, other assemblies' scripts (not recorded: kept on core 0 in every row below) {F(opaqueMs)} ms a frame [{string.Join(", ", opaque.Take(6).Select(kv => kv.Key.Replace("|", ".") + " " + F(kv.Value.ms / kv.Value.frames)))}]" : "")}");

        // ---- segments (a run of units of one phase kind inside a frame = one batch) and the frame-wide classes ----
        int segs = 0;
        foreach (var fr in frames)
        {
            // a batch = one phase of the frame: the run of Update / LateUpdate / FixedUpdate / coroutine units; the callbacks the engine makes in between
            // (a coroutine's Current after its MoveNext, a library's callback into the game, a physics message) belong to the phase they fall in
            int seg = -1; byte last = 255;
            foreach (var u in fr) { if ((u.Kind <= 3 && u.Kind != last) || u.StepStart) { seg++; last = u.Kind; segs++; } else if (seg < 0) { seg = 0; segs++; } u.Seg = seg; }
            // a unit's class, decided inside its own batch: what it shares with the other units of the batch (what one object's Update leaves for its own
            // LateUpdate is not sharing: the batches run one after the other)
            int a0 = 0;
            while (a0 < fr.Count)
            {
                int b0 = a0; while (b0 < fr.Count && fr[b0].Seg == fr[a0].Seg) b0++;
                var wr = new Dictionary<ulong, int>(); var rd = new Dictionary<ulong, int>();
                for (int ui = a0; ui < b0; ui++)
                {
                    var u = fr[ui];
                    for (int i = 0; i < u.Keys.Length; i++)
                    {
                        var k = u.Keys[i]; if (k == KeyRng) continue;
                        if ((u.Fl[i] & 2) != 0) { wr.TryGetValue(k, out var n); wr[k] = n + 1; }
                        if ((u.Fl[i] & 1) != 0) { rd.TryGetValue(k, out var n); rd[k] = n + 1; }
                    }
                }
                for (int ui = a0; ui < b0; ui++)
                {
                    var u = fr[ui]; bool c = false, b = false;
                    for (int i = 0; i < u.Keys.Length && !c; i++)
                    {
                        var k = u.Keys[i]; if (k == KeyRng) continue; bool w = (u.Fl[i] & 2) != 0, r = (u.Fl[i] & 1) != 0;
                        if (w) { if (wr[k] > 1) c = true; else if (rd.TryGetValue(k, out var n) && n > (r ? 1 : 0)) c = true; }
                        else if (r && wr.TryGetValue(k, out var n2) && n2 > 0) b = true;
                    }
                    u.Cls = (byte)(u.Order ? 3 : c ? 2 : b ? 1 : 0);
                }
                a0 = b0;
            }
        }
        // ---- 1. the census: time by class and phase ----
        P(); P("## Census: the frame's script time by class (ms a frame, ESTIMATE; a class is decided per call from what the call did in this frame)");
        P("| phase | units a frame | ms a frame | A touches only itself | B reads shared state | C writes shared state | D order-sensitive |"); P("|---|---|---|---|---|---|---|");
        var tot4 = new double[4]; var n4 = new int[4];
        for (int k = 0; k < KindNames.Length; k++)
        {
            var g = us.Where(u => u.Kind == k).ToList(); if (g.Count == 0) continue; var c4 = new double[4];
            foreach (var u in g) { c4[u.Cls] += u.W; tot4[u.Cls] += u.W; n4[u.Cls]++; }
            double t = c4.Sum(); P($"| {KindNames[k]} | {F((double)g.Count / nf, 1)} | {F(t / nf)} | {Pc(c4[0], t)} | {Pc(c4[1], t)} | {Pc(c4[2], t)} | {Pc(c4[3], t)} |");
        }
        { double t = tot4.Sum(); P($"| **all** | {F((double)us.Count / nf, 1)} | **{F(t / nf)}** | {Pc(tot4[0], t)} ({n4[0]} calls) | {Pc(tot4[1], t)} ({n4[1]}) | {Pc(tot4[2], t)} ({n4[2]}) | {Pc(tot4[3], t)} ({n4[3]}) |"); }
        // which acts make the D time
        P(); P("order-sensitive acts (the share of script time in units that did each, and how many acts a frame):");
        var sb = new StringBuilder();
        for (int x = 0; x < Acts.N; x++)
        {
            double t = us.Where(u => u.Acts[x] != 0).Sum(u => u.W); long n = us.Sum(u => (long)u.Acts[x]); if (n == 0) continue;
            sb.Append($"{Acts.Names[x]} {Pc(t, devScripts)} / {F((double)n / nf, 1)}; ");
        }
        P(sb.ToString());
        // Amdahl (the upper bound if everything not order-sensitive ran perfectly in parallel; and with class C serial too)
        P(); P("Amdahl bounds on the recorded scripts (no overhead, no conflicts): serial part = D (and D + C); | helpers | serial = D | serial = D + C |"); P("|---|---|---|");
        { double t = tot4.Sum(), sd = tot4[3] / t, sdc = (tot4[3] + tot4[2]) / t; for (int h = 1; h <= 3; h++) P($"| {h} | x{F(1 / (sd + (1 - sd) / (h + 1)))} | x{F(1 / (sdc + (1 - sdc) / (h + 1)))} |"); }

        // ---- 2. conflicts per batch (schedule-free: every unit of a batch runs ahead from the batch's start) ----
        var causes = new Dictionary<string, (int n, double ms)>(); var victims = new Dictionary<string, (int n, int conf, double ms, double confMs)>();
        var keyCauses = new Dictionary<string, int>();
        int confUnits = 0; double confMs = 0; int elig = 0; double eligMs = 0;
        string KeyName(ulong k)
        {
            long o = (long)(k >> 24); int f = (int)(k & 0xFFFFFF);
            if (o == 0) return "static " + (f < fields.Length ? fields[f] : "?");
            if (o == 1) return "global " + f switch { Acts.G_PHYS => "physics world", Acts.G_RNG => "random", Acts.G_STRUCT => "scene structure", Acts.G_AUDIO => "audio", Acts.G_TIME => "time", Acts.G_INPUT => "input", _ => f.ToString() };
            if (o == 2) return "library statics " + (f < libtypes.Length ? libtypes[f] : "?");
            string ot = o - 16 < objType.Length ? TypeName(objType[o - 16]) : "?";
            return f switch { 0xFFFFFE => ot + " (whole object)", 0xFFFFFC => ot + " (scene place)", 0xFFFFFD => ot + " (alive)", _ => f < fields.Length ? fields[f] : ot + ".?" };
        }
        foreach (var fr in frames)
        {
            var lastW = new Dictionary<ulong, int>(); int seg = -1;
            for (int ui = 0; ui < fr.Count; ui++)
            {
                var u = fr[ui]; if (u.Seg != seg) { seg = u.Seg; lastW.Clear(); }
                victims.TryGetValue(u.TKey, out var v); int hit = -1; ulong hk = 0;
                for (int i = 0; i < u.Keys.Length; i++) if ((u.Fl[i] & 1) != 0 && u.Keys[i] != KeyRng && lastW.TryGetValue(u.Keys[i], out var w)) { if (w > hit) { hit = w; hk = u.Keys[i]; } }
                elig++; eligMs += u.W;
                if (hit >= 0)
                {
                    confUnits++; confMs += u.W; var cu = fr[hit]; causes.TryGetValue(cu.TKey, out var c); causes[cu.TKey] = (c.n + 1, c.ms + u.W);
                    var kn = KeyName(hk); keyCauses.TryGetValue(kn, out var kc); keyCauses[kn] = kc + 1;
                    victims[u.TKey] = (v.n + 1, v.conf + 1, v.ms + u.W, v.confMs + u.W);
                }
                else victims[u.TKey] = (v.n + 1, v.conf, v.ms + u.W, v.confMs);
                for (int i = 0; i < u.Keys.Length; i++) if ((u.Fl[i] & 2) != 0) lastW[u.Keys[i]] = ui;
            }
        }
        P(); P($"## Conflicts per batch (every unit of a phase batch runs ahead from the batch's start; a conflict = an earlier unit of the batch wrote one of its inputs)");
        P($"batches a frame {F((double)segs / nf, 1)}; units in conflict {Pc(confUnits, elig)} of the units = {Pc(confMs, eligMs)} of the script time");
        P("top conflict causes (the writer's script; the conflicts it causes a frame; the script time it sends back): " + string.Join("; ", causes.OrderByDescending(k => k.Value.ms).Take(8).Select(k => $"{k.Key.Replace("|", ".")} {F((double)k.Value.n / nf, 1)} / {F(k.Value.ms / nf)} ms")));
        P("top conflict locations: " + string.Join("; ", keyCauses.OrderByDescending(k => k.Value).Take(10).Select(k => $"{k.Key} {F((double)k.Value / nf, 1)}")));

        // ---- 3. per script type ----
        P(); P("## Per script type (top by script time; ms a frame ESTIMATE; class shares by time; the batch conflict rate; reads + writes tracked per call; set = inputs + writes per call)");
        P("| script | calls a frame | ms a frame | A | B | C | D | conflicts | tracked accesses a call | set entries a call | order-sensitive acts |"); P("|---|---|---|---|---|---|---|---|---|---|---|");
        var typeRows = new List<string>();
        foreach (var g in us.GroupBy(u => u.TKey).OrderByDescending(g => g.Sum(u => u.W)))
        {
            var c4 = new double[4]; foreach (var u in g) c4[u.Cls] += u.W; double t = c4.Sum(); int n = g.Count(); victims.TryGetValue(g.Key, out var v);
            var acts = new List<string>(); foreach (var x in OrderActs) { long an = g.Sum(u => (long)u.Acts[x]); if (an > 0) acts.Add($"{Acts.Names[x]} {F((double)an / n, 2)}"); }
            string row = $"| {g.Key.Replace("|", ".")} | {F((double)n / nf, 1)} | {F(t / nf, 3)} | {Pc(c4[0], t)} | {Pc(c4[1], t)} | {Pc(c4[2], t)} | {Pc(c4[3], t)} | {Pc(v.conf, v.n)} | {F(g.Average(u => (double)u.NR + u.NW), 0)} | {F(g.Average(u => (double)u.NIn + u.NWr), 0)} | {string.Join(", ", acts)} |";
            typeRows.Add(row);
        }
        foreach (var r in typeRows.Take(probe > 0 ? probe : 30)) P(r);

        // ---- 4. the speculation replay ----
        P(); P($"## Speculation replay (ESTIMATE): helper cores run units ahead, core 0 commits in the original order; tracking {F(cR)} us a read + {F(cW)} us a write on the helper, dispatch {F(cDispatch, 0)} us a unit, validation {F(cValidate)} us an input, commit {F(cCommitKey)} us a written location + {F(cCommitUnit, 0)} us a unit, {F(cAct, 0)} us a queued act");
        P("rules: strict = a unit that did an order-sensitive act stays on core 0 (kit 7); widened = those acts are queued and applied at the commit, random draws predicted from the previous frame and checked, only a time-scale write or a wall-clock read keeps a unit on core 0");
        P("| rule | helpers | scripts on core 0 (ms a frame) | saved | speed-up of the scripts | run ahead (units) | reruns (of run-ahead) | busiest helper (ms a frame) | sets (KiB a frame, peak) |"); P("|---|---|---|---|---|---|---|---|---|");
        var singles = causes.Where(k => macCalls[k.Key].n <= nf * 1.05).OrderByDescending(k => k.Value.ms).Select(k => k.Key).Take(5).ToHashSet();
        var plans = new List<(string name, HashSet<string> set, bool learn)> { ("", new HashSet<string>(), false) };
        if (singles.Count > 0) plans.Add(($" + sync after the one-a-frame writers ({string.Join(", ", singles.Select(x => x.Replace("|", ".")))})", singles, false));
        plans.Add((" + learned order (a unit waits for the unit that wrote its inputs in the previous frame)", new HashSet<string>(), true));
        double serial = devScripts / nf; var sum = new List<string>();
        P($"| serial (today) | 0 | {F(serial)} | - | x1.00 | - | - | - | - |");
        foreach (var widened in new[] { false, true })
            foreach (var (bn, bset, learn) in plans)
                for (int h = 1; h <= 3; h++)
                {
                    var r = Simulate(frames, h, widened, bset, learn);
                    if (learn) sum.Add($"{(widened ? "widened" : "strict")}\t{h}\t{F(r.core0 / nf)}\t{F(serial / (r.core0 / nf))}\t{F(100.0 * r.rerun / Math.Max(1, r.spec), 1)}\t{F(r.helperMax / nf)}\t{F(r.setBytesAvg / 1024, 0)}\t{F(r.setBytesPeak / 1024, 0)}");
                    P($"| {(widened ? "widened" : "strict")}{bn} | {h} | {F(r.core0 / nf)} | {F(serial - r.core0 / nf)} | x{F(serial / (r.core0 / nf))} | {Pc(r.spec, us.Count)} | {Pc(r.rerun, Math.Max(1, r.spec))} | {F(r.helperMax / nf)} | {F(r.setBytesAvg / 1024, 0)} / {F(r.setBytesPeak / 1024, 0)} |");
                }
        // sensitivity to the bookkeeping's price (learned order, strict rule): native-code tracking / the default / tracking through interpreted hooks
        {
            double r0 = cR, w0 = cW, d0 = cDispatch; P();
            P("sensitivity (strict + learned order): scripts on core 0, ms a frame, with 1 / 2 / 3 helpers, by the bookkeeping's price (us a tracked read / a tracked write / a unit's hand-off):");
            foreach (var (nm, r, w, d) in new[] { ("free (the structure's own limit)", 0.0, 0.0, 0.0), ("native-code tracking 0.02 / 0.03 / 2", 0.02, 0.03, 2.0), ("default 0.12 / 0.20 / 8", 0.12, 0.20, 8.0), ("interpreted hooks 0.4 / 0.6 / 20", 0.4, 0.6, 20.0) })
            {
                cR = r; cW = w; cDispatch = d; var x = new double[3]; for (int h = 1; h <= 3; h++) x[h - 1] = Simulate(frames, h, false, new HashSet<string>(), true).core0 / nf;
                P($"- {nm}: {F(x[0])} / {F(x[1])} / {F(x[2])} (x{F(serial / x[0])} / x{F(serial / x[1])} / x{F(serial / x[2])})"); sum.Add($"sens {nm}\t-\t{F(x[0])}\t{F(x[1])}\t{F(x[2])}");
            }
            cR = r0; cW = w0; cDispatch = d0;
        }
        // ---- the frame length (verify round, finding 2): the recording's frames are the Mac drive's 1/60 s of game time, the device's carry R times
        // as much (its fixed steps a frame over the recording's). Every unit above runs once a frame or once a step as recorded (the step's units
        // are copied per device step); what a script does BY GAME TIME -- a timer that spawns, an AI decision, a hit, a tween's end, a coroutine
        // woken after its wait -- comes up to R times as often in a device frame. An UPPER BOUND on that: (a) a unit type whose calls come in
        // fewer than 95 % of the frames and is not an Update / LateUpdate (an event's callback, a waking coroutine) counts R times (at most once a
        // recorded frame) -- made heavier, so its hand-offs are under-priced here; (b) in every other type whose calls are order-sensitive only
        // sometimes (0 < p < 1 of its calls), that share becomes min(1, R p) -- every intermittent act taken as driven by game time. A one-off
        // type (fewer than 8 calls in the window: a door's trigger, a screen opening) is an event of the route, not of the clock: not scaled. ----
        {
            double R = Rfix;
            P(); P($"## The frame length: a device frame carries x{F(R, 2)} the recording's game time ({F(devSteps, 2)} fixed steps a frame{(weights != null ? ", DEVICE" : ", --steps")}, against the Mac drive's 1/60 s frames)");
            if (weights != null)
            {
                var byKind = new Dictionary<string, (double dev, double rec, int n)>();
                foreach (var g in us.GroupBy(u => u.TKey)) if (dev.TryGetValue(g.Key, out var dv)) { var k = KindNames[g.First().Kind]; byKind.TryGetValue(k, out var x); byKind[k] = (x.dev + dv.calls / dv.frames, x.rec + (double)g.Count() / nf, x.n + 1); }
                P("calls a frame by kind, the device window's rows / this recording's (the type rows both have; the step's units copied per device step; the device window is another stretch of the place): " + string.Join("; ", byKind.OrderByDescending(k => k.Value.rec).Select(k => $"{k.Key} {F(k.Value.dev, 1)} / {F(k.Value.rec, 1)} ({k.Value.n} types)")));
            }
            var saveO = us.Select(u => u.Order).ToArray(); var saveW = us.Select(u => u.W).ToArray();
            var actsB = new double[Acts.N]; for (int x = 0; x < Acts.N; x++) actsB[x] = us.Sum(u => (double)u.Acts[x]);
            var acts0 = (double[])actsB.Clone(); int evTypes = 0, actTypes = 0, conv = 0, oneOff = 0; double evMs0 = 0;
            foreach (var g in us.GroupBy(u => u.TKey))
            {
                var l = g.ToList(); if (l[0].Step) continue;   // (a step's units: already once per device step; a step is 0.02 s of game time on both)
                if (macCalls[g.Key].n < 8) { oneOff++; continue; }
                double pf = (double)l.Select(u => u.Frame).Distinct().Count() / nf;
                if (l[0].Kind is not (0 or 1) && pf < 0.95)
                {
                    double k = Math.Min(R, 1 / pf); evTypes++; evMs0 += l.Sum(u => u.W);
                    foreach (var u in l) { u.W *= k; for (int x = 0; x < Acts.N; x++) actsB[x] += u.Acts[x] * (k - 1); }
                    continue;
                }
                int nD = l.Count(u => u.Order); if (nD == 0 || nD == l.Count) continue;
                double p = (double)nD / l.Count, p2 = Math.Min(1, R * p), q = (p2 - p) / (1 - p); int j = 0; actTypes++;
                var per = new double[Acts.N]; foreach (var u in l) if (u.Order) for (int x = 0; x < Acts.N; x++) per[x] += (double)u.Acts[x] / nD;
                foreach (var u in l) { if (u.Order) continue; if (Math.Floor((j + 1) * q) > Math.Floor(j * q)) { u.Order = true; conv++; for (int x = 0; x < Acts.N; x++) actsB[x] += per[x]; } j++; }
            }
            double tB = us.Sum(u => u.W), dB = us.Where(u => u.Order).Sum(u => u.W), t0 = saveW.Sum(), d0 = 0; for (int i = 0; i < us.Count; i++) if (saveO[i]) d0 += saveW[i];
            int[] show = { Acts.RNG, Acts.SPAWN, Acts.DESTROY, Acts.SETACTIVE, Acts.SETPARENT, Acts.CORO_START, Acts.AUDIO, Acts.TWEEN, Acts.WALL };
            P($"upper bound (every intermittent act and every event callback driven by game time; {oneOff} one-off types not scaled): {evTypes} event-driven unit types x up to {F(R, 1)} ({F(evMs0 / nf)} -> {F((tB - t0 + evMs0) / nf)} ms a frame), {conv} more order-sensitive calls in {actTypes} types; scripts {F(t0 / nf)} -> {F(tB / nf)} ms a frame; class D {Pc(d0, t0)} -> {Pc(dB, tB)} of the script time");
            P("acts a frame, as recorded -> the bound: " + string.Join("; ", show.Where(x => acts0[x] > 0).Select(x => $"{Acts.Names[x]} {F(acts0[x] / nf, 1)} -> {F(actsB[x] / nf, 1)}")));
            var xb = new double[3]; for (int h = 1; h <= 3; h++) xb[h - 1] = Simulate(frames, h, false, new HashSet<string>(), true).core0 / nf;
            double sB = tB / nf;
            P($"strict + learned order under the bound: scripts on core 0 {F(sB)} serial -> {F(xb[0])} / {F(xb[1])} / {F(xb[2])} with 1 / 2 / 3 helpers (x{F(sB / xb[0])} / x{F(sB / xb[1])} / x{F(sB / xb[2])})");
            sum.Add($"bound\t{F(R, 2)}\t{F(sB)}\t{F(100 * dB / tB, 1)}\t{F(xb[0])}\t{F(xb[1])}\t{F(xb[2])}\t{F(sB / xb[0])}\t{F(sB / xb[1])}\t{F(sB / xb[2])}\t{F(100 * d0 / t0, 1)}");
            sum.Add("acts\t" + string.Join("\t", show.Select(x => $"{Acts.Names[x]}={F(acts0[x] / nf, 2)}>{F(actsB[x] / nf, 2)}")));
            for (int i = 0; i < us.Count; i++) { us[i].Order = saveO[i]; us[i].W = saveW[i]; }
        }
        // the pad's readers: where the first script that reads input sits in the frame (the room a pad stage on a helper core has)
        {
            ulong kin = (1UL << 24) | Acts.G_INPUT; double readers = 0, firstPos = 0, before = 0; int nfr = 0;
            foreach (var fr in frames)
            {
                int first = -1; double t = 0, tb = 0; int cnt = 0;
                for (int i = 0; i < fr.Count; i++) { bool rd = false; var u = fr[i]; for (int q = 0; q < u.Keys.Length; q++) if (u.Keys[q] == kin) { rd = true; break; } if (rd) { cnt++; if (first < 0) { first = i; tb = t; } } t += u.W; }
                if (first >= 0) { readers += cnt; firstPos += first; before += tb; nfr++; }
            }
            if (nfr > 0) P($"input: {F(readers / nfr, 1)} units a frame read the pad (through the input library); the first is unit #{F(firstPos / nfr, 0)} of the frame, after {F(before / nfr)} ms of scripts");
        }
        // random-draw prediction (widened rule): a unit's place in the frame's draw sequence = the same unit's place in the previous frame
        { var (hit, tot) = RngPrediction(frames); P(); P($"random draws: {F((double)us.Sum(u => (long)u.Acts[Acts.RNG]) / nf, 1)} a frame in {F((double)us.Count(u => u.Acts[Acts.RNG] != 0) / nf, 1)} units a frame; a drawing unit's place in the frame's sequence predicted from the previous frame: right for {Pc(hit, tot)} of the drawing units"); }

        // ---- 5. hubs: the units that touch many objects (their inner loops are the candidates for a per-entity split) ----
        P(); P("## Hubs (units that write many objects: per-entity inner loops; objects written per call by type, and the locations written that are shared by the whole loop)");
        foreach (var g in us.GroupBy(u => u.TKey).Select(g => (g, ms: g.Sum(u => u.W), objs: g.Average(u => (double)u.Keys.Where((k, i) => (u.Fl[i] & 2) != 0 && (k >> 24) >= 16).Select(k => k >> 24).Distinct().Count()))).Where(x => x.objs >= 8).OrderByDescending(x => x.ms).Take(8))
        {
            var byType = new Dictionary<string, double>(); double statics = 0; int n = g.g.Count();
            foreach (var u in g.g)
            {
                var seen = new HashSet<ulong>();
                for (int i = 0; i < u.Keys.Length; i++) if ((u.Fl[i] & 2) != 0) { ulong o = u.Keys[i] >> 24; if (o < 16) { statics++; continue; } if (seen.Add(o)) { var tn = (long)o - 16 < objType.Length ? TypeName(objType[(long)o - 16]) : "?"; byType.TryGetValue(tn, out var c); byType[tn] = c + 1; } }
            }
            P($"- {g.g.Key.Replace("|", ".")}: {F(g.ms / nf, 3)} ms a frame, {F(g.objs, 1)} objects written a call [{string.Join(", ", byType.OrderByDescending(k => k.Value).Take(5).Select(k => $"{k.Key} {F(k.Value / n, 1)}"))}], statics / globals written {F(statics / n, 1)} a call");
        }
        if (timeDir != null && File.Exists(Path.Combine(timeDir, "nested.tsv")))
        {
            // the probe methods' time inside the units (the whole time run, Mac ms): what a hub's inner loop is made of
            var rows = File.ReadLines(Path.Combine(timeDir, "nested.tsv")).Select(l => l.Split('\t')).Select(p => (unit: int.Parse(p[0]), m: int.Parse(p[1]), calls: long.Parse(p[2]), ms: double.Parse(p[3], CultureInfo.InvariantCulture))).Where(r => r.unit != r.m).ToList();
            var unitMs = us.GroupBy(u => u.Mid).ToDictionary(g => g.Key, g => (ms: g.Sum(u => u.MacMs), n: g.Count()));
            var top = rows.Where(r => unitMs.ContainsKey(r.unit)).GroupBy(r => r.unit).OrderByDescending(g => g.Sum(r => r.ms)).Take(4).ToList();
            if (top.Count > 0) { P(); P("## Inside the hubs (the time run's probe methods, all windows of the run; Mac ms; a probe nested in another counts in both)"); }
            foreach (var g in top) P($"- {methods[g.Key][1]}: " + string.Join("; ", g.OrderByDescending(r => r.ms).Take(6).Select(r => $"{methods[r.m][1]} {r.calls} calls {F(r.ms, 1)} ms ({F(1000 * r.ms / r.calls, 1)} us each)")));
        }
        if (explain != null)
            foreach (var ex in explain.Split(','))
            {
                var g = us.Where(u => u.TKey.Replace("|", ".") == ex).ToList(); if (g.Count == 0) { P($"explain {ex}: no unit"); continue; }
                var wr = new Dictionary<string, int>(); var rd = new Dictionary<string, int>();
                foreach (var u in g) for (int i = 0; i < u.Keys.Length; i++) { var kn = KeyName(u.Keys[i]); if ((u.Fl[i] & 2) != 0) { wr.TryGetValue(kn, out var c); wr[kn] = c + 1; } if ((u.Fl[i] & 1) != 0) { rd.TryGetValue(kn, out var c); rd[kn] = c + 1; } }
                P(); P($"### {ex}: {g.Count} calls; writes a call: " + string.Join("; ", wr.OrderByDescending(k => k.Value).Take(25).Select(k => $"{k.Key} {F((double)k.Value / g.Count, 2)}")));
                P("inputs a call: " + string.Join("; ", rd.OrderByDescending(k => k.Value).Take(25).Select(k => $"{k.Key} {F((double)k.Value / g.Count, 2)}")));
            }
        if (outDir != null)
        {
            Directory.CreateDirectory(outDir); string stem = Path.Combine(outDir, (label ?? "win") + "-" + win);
            File.WriteAllText(stem + ".md", _o.ToString()); File.WriteAllLines(stem + "-types.md", typeRows);
            double tt = tot4.Sum();
            sum.Insert(0, $"place\t{label}\t{win}\t{nf}\t{F((double)us.Count / nf, 1)}\t{F(serial)}\t{F(100 * tot4[0] / tt, 1)}\t{F(100 * tot4[1] / tt, 1)}\t{F(100 * tot4[2] / tt, 1)}\t{F(100 * tot4[3] / tt, 1)}\t{F(100.0 * confUnits / elig, 1)}\t{F(100 * confMs / eligMs, 1)}\t{F(us.Average(u => (double)u.NR + u.NW), 0)}\t{F(us.Sum(u => (double)u.NR + u.NW) / nf, 0)}\t{F(us.Sum(u => (double)u.NIn + u.NWr) / nf, 0)}\t{F(opaqueMs)}\t{F(S, 1)}\t{F(rareMs)}");
            File.WriteAllLines(stem + "-summary.tsv", sum);
        }
        return 0;
    }
    static string Pc(double a, double b) => b <= 0 ? "-" : F(100 * a / b, 1) + " %";
    static string Norm(string t)
    {
        int g = t.IndexOf("[[", StringComparison.Ordinal); if (g >= 0) t = t.Substring(0, g);
        return t.Replace('+', '.').Replace('/', '.');
    }
    static List<U> Read(string file, out long freq, out int mode)
    {
        var l = new List<U>(); freq = 1; mode = 0; if (!File.Exists(file)) { Console.Error.WriteLine("missing " + file); return l; }
        using var r = new BinaryReader(new BufferedStream(File.OpenRead(file), 1 << 20));
        if (r.ReadInt32() != 0x4B313553) throw new Exception("not a k15spec window: " + file); freq = r.ReadInt64(); mode = r.ReadInt32(); long len = r.BaseStream.Length;
        while (r.BaseStream.Position < len)
        {
            var u = new U { Frame = r.ReadInt32(), Seq = r.ReadInt32(), Mid = r.ReadInt32(), Type = r.ReadInt32(), Owner = r.ReadInt64() }; u.MacMs = r.ReadInt64() * 1000.0 / freq;
            u.Acts = new ushort[Acts.N]; for (int i = 0; i < Acts.N; i++) u.Acts[i] = r.ReadUInt16();
            u.NR = r.ReadInt32(); u.NW = r.ReadInt32(); int n = r.ReadInt32(); u.Keys = new ulong[n]; u.Fl = new byte[n];
            for (int i = 0; i < n; i++) { u.Keys[i] = r.ReadUInt64(); u.Fl[i] = r.ReadByte(); }
            l.Add(u);
        }
        return l;
    }
    static (int hit, int tot) RngPrediction(List<List<U>> frames)
    {
        int hit = 0, tot = 0; Dictionary<(long, int, int), int> prev = null;
        foreach (var fr in frames)
        {
            var cur = new Dictionary<(long, int, int), int>(); var occ = new Dictionary<(long, int), int>(); int pos = 0;
            foreach (var u in fr)
            {
                occ.TryGetValue((u.Owner, u.Mid), out var o); occ[(u.Owner, u.Mid)] = o + 1; var k = (u.Owner, u.Mid, o);
                if (u.Acts[Acts.RNG] != 0) { tot++; if (prev != null && prev.TryGetValue(k, out var pp) && pp == pos) hit++; }
                cur[k] = pos; pos += u.Acts[Acts.RNG];
            }
            prev = cur;
        }
        return (hit, tot);
    }

    // ---- the event replay: core 0 walks the units in order; an idle helper takes the next unit nobody has started ----
    static (double core0, int spec, int rerun, double helperMax, double setBytesAvg, double setBytesPeak) Simulate(List<List<U>> frames, int H, bool widened, HashSet<string> barriers, bool learn)
    {
        double core0 = 0; int spec = 0, rerun = 0; var helperBusy = new double[H]; double setSum = 0, setPeak = 0;
        Dictionary<(long, int, int), int> prevRng = null; Dictionary<(long, int, int), (long, int, int)> prevDep = null;
        foreach (var fr in frames)
        {
            // random-draw prediction for this frame (widened); the units' identities (object, method, its n-th call of the frame)
            var rngOk = new bool[fr.Count]; var ident = new (long, int, int)[fr.Count]; var dep = new int[fr.Count];
            {
                var cur = new Dictionary<(long, int, int), int>(); var occ = new Dictionary<(long, int), int>(); int pos = 0;
                for (int i = 0; i < fr.Count; i++)
                {
                    var u = fr[i]; occ.TryGetValue((u.Owner, u.Mid), out var o); occ[(u.Owner, u.Mid)] = o + 1; var k = (u.Owner, u.Mid, o); ident[i] = k;
                    rngOk[i] = u.Acts[Acts.RNG] == 0 || (prevRng != null && prevRng.TryGetValue(k, out var pp) && pp == pos);
                    cur[k] = pos; pos += u.Acts[Acts.RNG];
                }
                prevRng = cur;
            }
            // learned order: a unit is not run ahead before the unit that wrote one of its inputs in the PREVIOUS frame's batch has committed
            {
                var index = new Dictionary<(long, int, int), int>(); for (int i = 0; i < fr.Count; i++) index[ident[i]] = i;
                for (int i = 0; i < fr.Count; i++) dep[i] = learn && prevDep != null && prevDep.TryGetValue(ident[i], out var w) && index.TryGetValue(w, out var wi) && wi < i && fr[wi].Seg == fr[i].Seg ? wi : -1;
                var nd = new Dictionary<(long, int, int), (long, int, int)>(); var lw = new Dictionary<ulong, int>(); int sg = -1;
                for (int i = 0; i < fr.Count; i++)
                {
                    var u = fr[i]; if (u.Seg != sg) { sg = u.Seg; lw.Clear(); } int hit = -1;
                    for (int q = 0; q < u.Keys.Length; q++) if ((u.Fl[q] & 1) != 0 && u.Keys[q] != KeyRng && lw.TryGetValue(u.Keys[q], out var w) && w > hit) hit = w;
                    if (hit >= 0) nd[ident[i]] = ident[hit];
                    for (int q = 0; q < u.Keys.Length; q++) if ((u.Fl[q] & 2) != 0) lw[u.Keys[q]] = i;
                }
                prevDep = nd;
            }
            var commitAt = new double[fr.Count];
            var lastCommit = new Dictionary<ulong, double>(); double t0 = 0; double setBytes = 0; int n = fr.Count;
            var hFree = new double[H];
            int a = 0;
            while (a < n)
            {
                int b = a; while (b < n && fr[b].Seg == fr[a].Seg) b++;
                // one batch [a, b). Helpers may start its units from the batch's start on (the engine's own work between batches is not modelled: core 0's
                // clock only counts scripts), and never past a sync unit (a barrier) that core 0 has not finished.
                var state = new byte[b - a];        // 0 not started, 1 run ahead by a helper, 2 run by core 0 in its turn, 3 run ahead by core 0 while it waited
                var sStart = new double[b - a]; var sEnd = new double[b - a];
                double notBefore = t0; int c = a;
                int Pick(int from)
                {
                    for (int q = from; q < b; q++)
                    {
                        var x = fr[q]; if (barriers.Contains(x.TKey)) return -1;
                        if (state[q - a] == 0 && Eligible(x, widened) && dep[q] < c) return q;
                    }
                    return -1;
                }
                double Ahead(U pu) => pu.W + (pu.NR * cR + pu.NW * cW + cDispatch) / 1000.0;
                while (c < b)
                {
                    var u = fr[c]; int s = c - a;
                    // every helper that is free by now takes the lowest unit from c on that nobody has started (it became free while core 0 was busy)
                    while (true)
                    {
                        int j = 0; for (int q = 1; q < H; q++) if (hFree[q] < hFree[j]) j = q;
                        if (hFree[j] > t0) break;
                        int pick = Pick(state[s] == 0 && H > 0 && hFree[j] >= t0 ? c + 1 : c);   // (a helper free at this very moment leaves unit c to core 0, which is about to run it)
                        if (pick < 0) break;
                        var pu = fr[pick]; double st = Math.Max(hFree[j], notBefore); if (dep[pick] >= 0 && commitAt[dep[pick]] > st) st = commitAt[dep[pick]];
                        double dur = Ahead(pu);
                        state[pick - a] = 1; sStart[pick - a] = st; sEnd[pick - a] = st + dur; hFree[j] = st + dur; helperBusy[j] += dur;
                        setBytes += (pu.NIn + pu.NWr) * 16 + pu.NWr * 8;
                    }
                    if (state[s] == 1 && sEnd[s] > t0)
                    {
                        // the unit core 0 must commit next is still running on a helper: core 0 runs a later unit ahead itself meanwhile (if one is free
                        // and would not hold the commit up for longer than the unit it waits for), else it waits
                        int pick = Pick(c + 1);
                        if (pick >= 0 && Ahead(fr[pick]) <= (sEnd[s] - t0) * 1.5) { var pu = fr[pick]; double dur = Ahead(pu); state[pick - a] = 3; sStart[pick - a] = t0; sEnd[pick - a] = t0 + dur; t0 += dur; setBytes += (pu.NIn + pu.NWr) * 16 + pu.NWr * 8; continue; }
                        t0 = sEnd[s];
                    }
                    if (state[s] == 1 || state[s] == 3)
                    {
                        spec++;
                        bool conflict = false;
                        for (int i = 0; i < u.Keys.Length && !conflict; i++) if ((u.Fl[i] & 1) != 0 && u.Keys[i] != KeyRng && lastCommit.TryGetValue(u.Keys[i], out var tc) && tc > sStart[s]) conflict = true;
                        if (!conflict && widened && !rngOk[c]) conflict = true;
                        t0 += u.NIn * cValidate / 1000.0;
                        if (conflict) { rerun++; t0 += u.W + u.NW * cW / 1000.0; }
                        else { t0 += (u.NWr * cCommitKey + cCommitUnit) / 1000.0; if (widened) { int acts = 0; foreach (var x in OrderActs) acts += u.Acts[x]; t0 += acts * cAct / 1000.0; } }
                    }
                    else { state[s] = 2; t0 += u.W + u.NW * cW / 1000.0; }   // core 0 runs it in its turn (its writes are stamped for the validations)
                    for (int i = 0; i < u.Keys.Length; i++) if ((u.Fl[i] & 2) != 0) lastCommit[u.Keys[i]] = t0;
                    commitAt[c] = t0; if (barriers.Contains(u.TKey)) notBefore = t0;
                    c++;
                }
                a = b;
            }
            core0 += t0; setSum += setBytes; if (setBytes > setPeak) setPeak = setBytes;
        }
        return (core0, spec, rerun, helperBusy.Max(), setSum / frames.Count, setPeak);
    }
    static bool Eligible(U u, bool widened) => widened ? !u.Time0 : !u.Order;
}
