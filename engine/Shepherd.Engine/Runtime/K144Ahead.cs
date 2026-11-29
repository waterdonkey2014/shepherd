using System.Buffers.Binary;
using Shepherd.Assets;
using Shepherd.Engine.Assets;
namespace Shepherd.Engine.Runtime;
#if !SHEPHERD_NO_K144AHEAD

/// <summary>Device kit 14.4, track ahead (vita/notes/kit14-4-ahead.md): THE ROUTE READ AND DECODED AHEAD, as data only -- the driver of
/// Shepherd.Assets' <see cref="PackReader.TreeAhead"/>. A route file (shipped beside the pack: <c>pack/shepherd.ahead</c>, recorded on the Mac
/// or under vlx for exactly this pack) lists, scene load by scene load, the pack records a run decoded as value trees, in order. From the
/// moment the pack is open (the boot screen is still playing) one worker on a spare core reads and decodes those records ahead of the
/// loader, a bounded amount at a time, so a scene's load step finds its data decoded: the boot's own objects and the first scenes (ready
/// during the boot screen), then -- while a scene waits for input -- the loads the route recorded next (the head start), and during play
/// the records later rooms read. No game code runs early, no object is created early, nothing is taken from the game's random streams; a
/// tree is the pure decode of its record and is handed out once, when the loader asks, where it would have decoded it.
/// A load that is not the route's next drops what waits and the worker goes on from that load's place on the route, or ends (its window
/// let go) when the route does not know it; a pack that is not the route's makes the whole row inert (the line says so).
/// <list type="bullet">
/// <item><c>SHEPHERD_K144_AHEAD=0</c> = kit 14.3 (no worker, no route read); <c>=check</c> = every tree served is decoded again by the
///   loader and compared value by value (a test arm: the loader's own tree is used); <c>=negctl</c> = the check arm with one served tree in
///   1,024 altered deep inside before the compare, the kind of change in turn (it must end in a FAIL line, every altered tree caught).
///   Unset in an app with kit #8's head start compiled in and on (the launchers) = off (its read-order map and store follow the loader's
///   reads, which a served tree skips); <c>=1</c> there = on anyway (a test arm).</item>
/// <item><c>SHEPHERD_K144_AHEAD_KB</c> = the budget: record bytes of trees waiting (default 512, 16..16384; about eight managed bytes wait per record byte), a sixteenth of it (SHEPHERD_K144_AHEAD_TIGHT_KB) while the
///   GC heap is over SHEPHERD_K144_AHEAD_TIGHT_MB (default 140): the rooms where memory is short. The heap read is sgen's figure at its last
///   collection (GC.GetGCMemoryInfo, as the heartbeat's heap@gc: no lock, no walk).</item>
/// <item><c>SHEPHERD_K144_AHEAD_LEARN=&lt;file&gt;</c> (tool runs: the Mac / vlx) = record this run's route and write it there at the end.</item>
/// <item><c>SHEPHERD_K144_CLIPGC=1</c> = a full collection when a real video clip opens (a TEST ARM, off by default: not ready -- under VLX its
///   explicit major, in a clip's idle frames with no collection after it, left the memory ladder's heap base at the heap before its sweep,
///   and the ladder ran steps 1-3 when the next room arrived; its gain was never shown). Unset / 0 = none (kit 14.3).</item>
/// </list>
/// Plain arrays, one interface (no new generic instantiation: AOT code is eboot span).</summary>
[ProfileOnly]
public static class K144Ahead
{
    static readonly string ModeEnv = Environment.GetEnvironmentVariable("SHEPHERD_K144_AHEAD");
    static readonly string Mode = (ModeEnv ?? "1").Trim().ToLowerInvariant();
    static readonly string LearnPath = Environment.GetEnvironmentVariable("SHEPHERD_K144_AHEAD_LEARN") is { Length: > 0 } lp ? lp : null;
    static readonly long Budget = (long)(int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K144_AHEAD_KB"), out var kb) && kb >= 16 && kb <= 16384 ? kb : 512) << 10;
    static readonly bool ClipGc = Environment.GetEnvironmentVariable("SHEPHERD_K144_CLIPGC") == "1";
    /// <summary>The budget while the GC heap is above <see cref="TightMiB"/> (the rooms where memory is short): a sixteenth (32 KiB of 512).</summary>
    static readonly long TightBudget = (long)(int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K144_AHEAD_TIGHT_KB"), out var tk) && tk >= 4 && tk <= 16384 ? tk << 10 : Math.Max(16 << 10, (int)(Budget / 16)));
    static readonly long TightMiB = int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K144_AHEAD_TIGHT_MB"), out var tm) && tm >= 16 && tm <= 512 ? tm : 140;
    /// <summary>A window's records: 32,768 where the heap has room, 2,048 while it is tight. A window's tape costs 44 B a record on the Vita
    /// (PackReader.TreeAhead: 20 B + the offset table's 24 B): 1.4 MiB / 88 KiB while it lives, plus the worker's 128 KiB stack.</summary>
    const int MaxWin = 32768, MinWin = 2048;
    static bool HeapTight() => PackReader.TreeAhead.HeapBytes() > (TightMiB << 20);
    const uint Magic = 0x3434314Bu;   // "K144"
    const int Version = 1;

    /// <summary>The scene hooks and the tick have work (the row is on with a route for this pack, or a route is being recorded).</summary>
    public static bool On;
    static bool _learn, _check;

    // ---------------- the route (the directory stays; a window's records are read when it is made) ----------------
    static string _path; static long _dataAt;
    static string[] _segKey; static int[] _segStart; static int _segN, _total;
    static PackReader.TreeAhead _a; static int _winStart, _winN, _restPos;
    static string _active; static bool _offRoute; static int _lastLoadDone = -1, _endSeen = -1;
    static long _served, _servedBytes, _decoded, _decodedBytes, _missed, _dropped, _droppedBytes, _jumps, _waits, _cardReads, _cardBytes, _checked, _checkBad, _peakHeld; static double _readMs, _decodeMs;
    static int _windows, _resyncs, _offRoutes, _retired; static string _failure; static long _alloc;
    static readonly long[] _negAltered = new long[5], _negCaught = new long[5];

    /// <summary>Right after the pack is open (Assets/PackAssets.cs): the route's directory, the first window, the worker let go.</summary>
    public static void PackOpen()
    {
        try
        {
            if (!Profile.Vita || !PackAssets.On) return;
            if (LearnPath != null) { _learn = true; On = true; PackReader.TreeLog = new Rec(); Log.Info("[k144] ahead: recording this run's route for " + LearnPath + " (a tool run: nothing is read ahead)"); return; }
            if (Mode is "0" or "off") { Log.Info("[k144] ahead: off (SHEPHERD_K144_AHEAD=0: kit 14.3's loads)"); return; }
#if !SHEPHERD_NO_K8
            if (ModeEnv == null && K8OwnsReads()) { Log.Info("[k144] ahead: off in this app: kit #8's head start is compiled in and on (its read-order map, learning cache and store follow the loader's own reads, which a tree served here would skip) -- SHEPHERD_K144_AHEAD=1 = on anyway (a test arm)"); return; }
#endif
            _check = Mode is "check" or "negctl";
            _path = Environment.GetEnvironmentVariable("SHEPHERD_K144_AHEAD_ROUTE") is { Length: > 0 } rp ? rp : Path.Combine(PackAssets.Dir, "shepherd.ahead");
            if (!File.Exists(_path)) { Log.Info("[k144] ahead: no route file (" + _path + "): kit 14.3's loads"); return; }
            var why = OpenRoute();
            if (why != null) { Log.Warn("[k144] ahead: the route file is not used (" + why + "): kit 14.3's loads"); return; }
            PackReader.OnTreeAheadThread = Diag.VitaHost.PinWorker; PackReader.TreeFeed = new Feed();
            On = true;
            Log.Info("[k144] ahead ON: route " + _path + " (" + _segN.ToString() + " scene loads, " + _total.ToString() + " records), budget " + (Budget >> 10).ToString() + " KiB of records waiting (" + (TightBudget >> 10).ToString() + " KiB while the GC heap holds over " + TightMiB.ToString() + " MiB)"
                + (_check ? ", CHECK arm (every tree served is decoded again and compared)" : "") + " (SHEPHERD_K144_AHEAD=0 = kit 14.3)");
            RegisterLadder();
            Window(0);
        }
        catch (Exception e) { On = _learn; try { if (!_learn) Retire(); } catch { } Log.Warn("[k144] ahead: not started (" + e.GetBaseException().Message + "): kit 14.3's loads"); }
    }

    static string OpenRoute()
    {
        using var f = File.OpenRead(_path);
        var h = new byte[20];
        if (f.Read(h, 0, 20) != 20 || BinaryPrimitives.ReadUInt32LittleEndian(h) != Magic) return "not a route file";
        if (BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(4)) != Version) return "another version";
        int nSeg = BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(8)), total = BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(12)), dirLen = BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(16));
        if (nSeg <= 0 || nSeg > 4096 || total <= 0 || dirLen <= 0 || dirLen > (1 << 20)) return "bad header";
        var d = new byte[dirLen];
        if (f.Read(d, 0, dirLen) != dirLen) return "short directory";
        int p = 0;
        int idLen = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p)); p += 2;
        var id = System.Text.Encoding.UTF8.GetString(d, p, idLen); p += idLen;
        if (id != PackAssets.Reader.AheadIdentity) return "recorded for another pack (" + id + ", this pack is " + PackAssets.Reader.AheadIdentity + ")";
        _segKey = new string[nSeg]; _segStart = new int[nSeg + 1];
        int at = 0;
        for (int i = 0; i < nSeg; i++)
        {
            int kl = BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(p)); p += 2;
            _segKey[i] = System.Text.Encoding.UTF8.GetString(d, p, kl); p += kl;
            _segStart[i] = at; at += BinaryPrimitives.ReadInt32LittleEndian(d.AsSpan(p)); p += 4;
        }
        if (at != total || p != dirLen) return "directory does not add up";
        if (f.Length != 20 + dirLen + (long)total * 8 + 4) return "length does not add up";   // (the records need no checksum here: a tree is decoded from the PACK's bytes at the offset and length the loader itself asks for, so a wrong entry is only an unused read)
        _segStart[nSeg] = total; _segN = nSeg; _total = total; _dataAt = 20 + dirLen;
        return null;
    }

#if !SHEPHERD_NO_K8
    /// <summary>kit #8's head start is on in this app (Runtime/K8Preload.cs Decide's switches, read here so that its static set-up is not
    /// moved earlier): its read-order map / learning cache / store follow the loader's reads, which a served tree skips.</summary>
    static bool K8OwnsReads() => Diag.VitaHost.On && Environment.GetEnvironmentVariable("SHEPHERD_K8_BOOT") != "0" && Environment.GetEnvironmentVariable("SHEPHERD_K8_PRELOAD") != "0";
#endif

    /// <summary>A window of the route from record <paramref name="from"/>: at most <see cref="MaxWin"/> records (44 B each while it lives); the
    /// next one is made when this one is used up -- by the tick, or by the loader itself in the middle of a load (<see cref="Feed"/>).</summary>
    static void Window(int from)
    {
        Fold();
        _a = null; _winN = 0; _winStart = from;
        if (from >= _total) { PackAssets.Reader.DropTreeAhead(); return; }
        int n = Math.Min(HeapTight() ? MinWin : MaxWin, _total - from);
        var raw = new byte[n * 8];
        _fs ??= new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.Read, 1, false);   // (kept open: a window in the middle of a load is one seek + one read)
        {
            var f = _fs;
            f.Position = _dataAt + (long)from * 8;
            int got = 0; while (got < raw.Length) { int k = f.Read(raw, got, raw.Length - got); if (k <= 0) throw new EndOfStreamException("route file"); got += k; }
        }
        var off = new long[n]; var len = new int[n];
        long payload = PackAssets.Reader.PayloadOffset;
        for (int i = 0; i < n; i++) { off[i] = payload + BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(i * 8)); len[i] = BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(i * 8 + 4)); }
        var a = PackAssets.Reader.MakeTreeAhead(off, len, n, Budget, ThreadStacks.Helper);
        a.TightBudget = TightBudget; a.TightHeapBytes = TightMiB << 20;
        a.Check = _check; a.NegCtl = Mode == "negctl";
        _a = a; _winN = n; _windows++; _offRoute = false;
        a.Start(0);
    }
    static readonly object _d = new(); static FileStream _fs;
    /// <summary>The loader found the window used up in the middle of its reads (Shepherd.Assets PackReader.ReadTree): the next one, now.</summary>
    sealed class Feed : PackReader.ITreeFeed
    {
        public void OnWindowEnd()
        {
            lock (_d)
            {
                if (!On || _learn || _offRoute || _a == null) return;
                try { if (_a.WorkerAt >= _winN && _a.Held == 0) { if (_winStart + _winN >= _total) EndOfRoute(); else Window(_winStart + _winN); } }
                catch (Exception e) { Fail(e); }
            }
        }
    }
    static void EndOfRoute()
    {
        if (_endSeen >= 0) return;
        _endSeen = Time.FrameCount; Fold(); _a = null; _restPos = _total; PackAssets.Reader.DropTreeAhead();
        Log.Info("[k144] ahead: the route's end at f" + _endSeen.ToString() + " (" + Line() + ")");
    }
    static int SegOf(int rec) { int s = 0; while (s + 1 < _segN && _segStart[s + 1] <= rec) s++; return s; }
    static void Fold()
    {
        var a = _a; if (a == null) return;
        a.Stop();
        _served += a.Served; _servedBytes += a.ServedBytes; _decoded += a.Decoded; _decodedBytes += a.DecodedBytes; _missed += a.Missed; _dropped += a.Dropped; _droppedBytes += a.DroppedBytes;
        _tooBig += a.TooBig; _tooBigBytes += a.TooBigBytes; _alloc += a.AllocBytes; _tightFlips += a.TightFlips; _jumps += a.Jumps; _waits += a.Waits; _cardReads += a.CardReads; _cardBytes += a.CardBytes; _checked += a.Checked; _checkBad += a.CheckBad; _readMs += a.ReadMs; _decodeMs += a.DecodeMs;
        for (int k = 0; k < 5; k++) { _negAltered[k] += a.NegAltered[k]; _negCaught[k] += a.NegCaught[k]; }
        if (a.PeakHeld > _peakHeld) _peakHeld = a.PeakHeld;
        if (a.Failure != null && _failure == null) { _failure = a.Failure; Log.Warn("[k144] ahead: " + a.Failure); }
    }
    /// <summary>The worker ends and its window is let go -- its tape, its native staging, its thread and stack (the reader's reference
    /// dropped too): the memory ladder's step, a failure, a load off the route. Nothing of the row stays alive while it rests; the next load
    /// on the route makes a new window (<see cref="OnLoadStart"/>). Returns what was given back (an estimate: the record bytes waiting + the
    /// window's footprint + the worker's stack).</summary>
    static long Retire()
    {
        var a = _a; long b = 0;
        if (a != null)
        {
            b = a.Held + a.Footprint + ThreadStacks.Helper;
            _restPos = _winStart + a.ReaderAt;
            Fold(); _a = null; _retired++;
        }
        PackAssets.Reader.DropTreeAhead();   // (also a window a failed Window() call left on the reader)
        return b;
    }

    // ---------------- the scene hooks (Icalls/BundleIcalls.cs LoadSceneAsync's completion; the main thread) ----------------
    static string Key(string from, string to) => from != null ? from + ">" + to : to;
    /// <summary>A scene load begins (the game asked; the loader is about to instantiate it).</summary>
    public static void OnLoadStart(string scene)
    {
        if (!On || string.IsNullOrEmpty(scene)) return;
        var key = Key(_active ?? "level0", scene);
        if (_learn) { Rec.Mark(key); return; }
        lock (_d) try
        {
            if (_endSeen >= 0 && _a == null) _endSeen = -1;   // (a load after the route's end: it may be on the route again -- a scene loaded a second time)
            int pos = _a != null ? _winStart + _a.ReaderAt : _restPos;
            int cur = SegOf(Math.Min(pos, _total - 1)), s = -1;
            for (int i = cur; i < _segN && s < 0; i++) if (_segKey[i] == key) s = i;
            for (int i = 0; i < cur && s < 0; i++) if (_segKey[i] == key) s = i;
            if (s < 0)
            {   // a load the route does not know: what waits is dropped, the worker ends and its window is let go until a load it knows
                if (!_offRoute) { _offRoute = true; _offRoutes++; long b = _a?.Held ?? 0; Retire(); Log.Info("[k144] ahead: '" + key + "' is not on the route: " + (b >> 10).ToString() + " KiB of trees waiting dropped, the worker ended and its window let go (until a load on the route)"); }
                return;
            }
            int start = _segStart[s];
            if (_offRoute && MemLadder.Level >= MemLadder.Preloads) return;   // (let go for memory: nothing is decoded ahead while the ladder stands at that step)
            // the loader's place is this load's first record, within the tolerance, and the window holds it: nothing to do (the worker is there or past it)
            if (_a != null && !_offRoute && start >= _winStart && start < _winStart + _winN && Math.Abs(start - pos) <= PackReader.TreeAhead.Slack) return;
            if (start >= _total) return;
            _resyncs++;
            Log.Info("[k144] ahead: '" + key + "' loads: the route's record " + start.ToString() + " (the loader was at " + pos.ToString() + "): the worker goes on from there");
            Window(start);
        }
        catch (Exception e) { Fail(e); }
    }
    /// <summary>The scene is instantiated and active.</summary>
    public static void OnLoadDone(string scene)
    {
        if (!On || string.IsNullOrEmpty(scene)) return;
        _active = scene; _lastLoadDone = Time.FrameCount;
    }
    /// <summary>Each frame (Lifecycle.Frame): the next window when this one is used up; every 16th frame the budget for the heap's state.</summary>
    public static void Tick()
    {
        if (!On || _learn || _a == null || _offRoute) return;
        lock (_d) try
        {
            var a = _a; if (a == null) return;
            if (a.Failed) { Retire(); _offRoute = true; return; }   // (a record that did not read or decode: the worker ended; its window let go -- the line names the record)
            if (a.WorkerAt >= _winN && a.Held == 0) { if (_winStart + _winN >= _total) EndOfRoute(); else Window(_winStart + _winN); return; }
            // the heap went tight under a big window (a load ended inside it): a small one from the loader's place -- the big tape is let go
            // (what waits then is at most the tight budget: dropped, read again by the worker)
            if (_winN > MinWin && (Time.FrameCount & 15) == 0 && a.Tight && HeapTight()) { _shrinks++; Window(_winStart + a.ReaderAt); }
        }
        catch (Exception e) { Fail(e); }
    }
    static int _shrinks;
    static long _tightFlips, _tooBig, _tooBigBytes;
    static void Fail(Exception e)
    {
        _failure ??= e.GetBaseException().Message;
        try { Retire(); } catch { _a = null; }
        _offRoute = true;
        Log.Warn("[k144] ahead: stopped (" + e.GetBaseException().Message + "): the worker ended, its window let go; the loads go on as kit 14.3's");
    }
    /// <summary>The memory ladder's first step (Runtime/MemLadder.cs): the trees waiting, the window's tape and staging, the worker's thread
    /// and stack given back (<see cref="Retire"/>); the row rests while the ladder stands at that step or above, and comes back on the next
    /// scene load on the route after it has come down.</summary>
    sealed class LadderPiece : MemLadder.IRelease
    {
        public string Name => "trees decoded ahead";
        public long Release()
        {
            lock (_d)
            {
                if (_a == null || _offRoute) return 0;
                _offRoute = true; _ladderDrops++;
                return Retire();
            }
        }
    }
    static bool _ladder; static int _ladderDrops;
    public static void RegisterLadder() { if (On && !_learn && !_ladder) { _ladder = true; MemLadder.Register(MemLadder.Preloads, new LadderPiece()); } }

    static string Line()
    {
        var a = _a;
        long served = _served + (a?.Served ?? 0), sb = _servedBytes + (a?.ServedBytes ?? 0), dec = _decoded + (a?.Decoded ?? 0), db = _decodedBytes + (a?.DecodedBytes ?? 0), miss = _missed + (a?.Missed ?? 0),
            drop = _dropped + (a?.Dropped ?? 0), dropB = _droppedBytes + (a?.DroppedBytes ?? 0), jumps = _jumps + (a?.Jumps ?? 0), waits = _waits + (a?.Waits ?? 0), cr = _cardReads + (a?.CardReads ?? 0), cb = _cardBytes + (a?.CardBytes ?? 0),
            chk = _checked + (a?.Checked ?? 0), bad = _checkBad + (a?.CheckBad ?? 0), peak = Math.Max(_peakHeld, a?.PeakHeld ?? 0);
        double rms = _readMs + (a?.ReadMs ?? 0), dms = _decodeMs + (a?.DecodeMs ?? 0);
        return dec.ToString() + " trees decoded ahead (" + (db / 1048576.0).ToString("F1") + " MiB of records; the worker: " + cr.ToString() + " card reads " + (cb / 1048576.0).ToString("F1") + " MiB, reads + chunk decodes " + rms.ToString("F0")
            + " ms, tree decodes " + dms.ToString("F0") + " ms), " + served.ToString() + " served the loader (" + (sb / 1048576.0).ToString("F1") + " MiB), " + miss.ToString() + " read by the loader itself (" + (_tooBig + (a?.TooBig ?? 0)).ToString() + " records bigger than the budget left to it, " + ((_tooBigBytes + (a?.TooBigBytes ?? 0)) / 1048576.0).ToString("F1") + " MiB), " + drop.ToString() + " dropped unused ("
            + (dropB / 1048576.0).ToString("F1") + " MiB), the most waiting " + (peak >> 10).ToString() + " KiB of " + (Budget >> 10).ToString() + "; " + _windows.ToString() + " windows (" + _shrinks.ToString() + " made small when the heap went tight), " + _resyncs.ToString() + " moves, " + _offRoutes.ToString()
            + " loads off the route, " + (_tightFlips + (a?.TightFlips ?? 0)).ToString() + " budget changes, " + _ladderDrops.ToString() + " let go for memory, " + _retired.ToString() + " windows let go with their worker, " + jumps.ToString() + " catch-ups, " + waits.ToString() + " waits at the budget" + (_check || chk > 0 ? "; CHECK: " + chk.ToString() + " trees compared, " + bad.ToString() + " differ" + (bad == 0 ? " -- PASS" : " -- FAIL") : "")
            + (Mode == "negctl" ? "; NEGCTL: " + NegLine(a) : "")
            + (_alloc + (a?.AllocBytes ?? 0) > 0 ? "; tool build: the decodes allocated " + ((_alloc + (a?.AllocBytes ?? 0)) / 1048576.0).ToString("F1") + " MiB managed" : "")
            + (_failure != null ? "; FAILURE: " + _failure : "");
    }
    /// <summary>The negative control's count per kind: altered / caught (every altered tree must be caught).</summary>
    static string NegLine(PackReader.TreeAhead a)
    {
        var sb = new System.Text.StringBuilder();
        long alt = 0, got = 0;
        for (int k = 0; k < 5; k++)
        {
            long n = _negAltered[k] + (a?.NegAltered[k] ?? 0), c = _negCaught[k] + (a?.NegCaught[k] ?? 0); alt += n; got += c;
            sb.Append(k > 0 ? ", " : "").Append(PackReader.TreeAhead.NegKinds[k]).Append(' ').Append(c).Append('/').Append(n);
        }
        return got.ToString() + " of " + alt.ToString() + " altered trees caught (" + sb.ToString() + ")" + (alt > 0 && got == alt ? " -- the control PASSES" : " -- the control FAILS");
    }
    /// <summary>The end of the run (Assets/PackAssets.Report): the line; a recorded route written.</summary>
    public static void End()
    {
        try
        {
            if (_learn) { Rec.Write(LearnPath); return; }
            if (!On && _windows == 0) return;
            var a = _a; if (a != null && a.Failure != null && _failure == null) _failure = a.Failure;
            Log.Info("[k144] ahead: " + Line());
            if (_checkBad + (a?.CheckBad ?? 0) > 0) Log.Error("FAIL K144 ahead check: a tree decoded ahead differs from the loader's own (" + (_failure ?? a?.Failure) + ")");
            if (Mode == "negctl")
            {
                long alt = 0, got = 0; for (int k = 0; k < 5; k++) { alt += _negAltered[k] + (a?.NegAltered[k] ?? 0); got += _negCaught[k] + (a?.NegCaught[k] ?? 0); }
                if (alt == 0 || got != alt) Log.Error("FAIL K144 ahead negctl: " + NegLine(a));
                else Log.Info("[k144] ahead negctl: " + NegLine(a));
            }
        }
        catch (Exception e) { Log.Warn("[k144] ahead: end line: " + e.GetBaseException().Message); }
    }

    // ---------------- a video clip's idle time: a full collection when a real clip opens (TEST ARM, off by default) ----------------
    static int _clipGcs;
    /// <summary>Runtime/K8Video.cs, a clip is about to open for real playback: with SHEPHERD_K144_CLIPGC=1 (a test arm) one full collection
    /// here, before the host opens the clip. NOT a default (not ready): its gain (a later own major of sgen's) was never shown, it adds one
    /// stop-the-world pause in the frame the clip opens, and under VLX it moved the memory ladder -- an explicit major leaves the ladder's
    /// heap base at the heap before its sweep, and with no collection during the clip nothing lowered it, so the ladder read 11 MiB of
    /// headroom (not ~28) when the next room arrived and ran its steps 1-3 there (vita/notes/kit14-4-ahead.md). Only when a collection
    /// happens moves (as the black-frame collection: Runtime/BlackFrameGc.cs).</summary>
    public static void OnClipOpen(string clip)
    {
        if (!ClipGc || !Profile.Vita) return;
        try
        {
            long inUse0 = GC.GetTotalMemory(false);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // a plain collection: managed garbage only. NOT the black-frame collection's asset release (K13Unload) nor its cache purge -- Unity
            // releases unreached assets only when the game asks (UnloadUnusedAssets), and the game does not ask here.
            GC.Collect();
            sw.Stop(); _clipGcs++;
            Log.Info("[k144] f" + Time.FrameCount.ToString() + " video '" + clip + "' opens: full collection " + sw.Elapsed.TotalMilliseconds.ToString("F0") + " ms, GC heap in use " + (inUse0 / 1048576.0).ToString("F1") + " -> "
                + (GC.GetTotalMemory(false) / 1048576.0).ToString("F1") + " MiB (managed garbage only; a test arm: SHEPHERD_K144_CLIPGC=1; unset = none, kit 14.3)");
        }
        catch (Exception e) { Log.Warn("[k144] clip collection: " + e.GetBaseException().Message); }
    }

    // ---------------- recording a route (tool runs) ----------------
    sealed class Rec : PackReader.ITreeLog
    {
        static long[] _off = new long[1 << 16]; static int[] _len = new int[1 << 16]; static int _n;
        static string[] _keys = new string[64]; static int[] _at = new int[64]; static int _k;
        static readonly object _l = new();
        public void OnTree(long off, int len)
        {
            lock (_l)
            {
                if (_n == _off.Length) { var o = new long[_n * 2]; Array.Copy(_off, o, _n); _off = o; var l = new int[_n * 2]; Array.Copy(_len, l, _n); _len = l; }   // (plain copies: no generic Array.Resize instance in the AOT images)
                _off[_n] = off; _len[_n] = len; _n++;
            }
        }
        public static void Mark(string key)
        {
            lock (_l)
            {
                if (_k == _keys.Length) { var ks = new string[_k * 2]; Array.Copy(_keys, ks, _k); _keys = ks; var at = new int[_k * 2]; Array.Copy(_at, at, _k); _at = at; }
                _keys[_k] = key; _at[_k] = _n; _k++;
            }
        }
        public static void Write(string path)
        {
            lock (_l)
            {
                if (_n == 0) { Log.Warn("[k144] ahead: no tree was read: no route written"); return; }
                // segment 0 = everything before the first scene load the game asks for (the boot's own objects, level0); empty segments are kept (their keys place the loads)
                int nSeg = _k + 1;
                var dir = new MemoryStream();
                var id = System.Text.Encoding.UTF8.GetBytes(PackAssets.Reader.AheadIdentity);
                Span<byte> t = stackalloc byte[4];
                BinaryPrimitives.WriteUInt16LittleEndian(t, (ushort)id.Length); dir.Write(t[..2]); dir.Write(id);
                for (int s = 0; s < nSeg; s++)
                {
                    var kb = System.Text.Encoding.UTF8.GetBytes(s == 0 ? "boot" : _keys[s - 1]);
                    int a = s == 0 ? 0 : _at[s - 1], b = s == nSeg - 1 ? _n : _at[s];
                    BinaryPrimitives.WriteUInt16LittleEndian(t, (ushort)kb.Length); dir.Write(t[..2]); dir.Write(kb);
                    BinaryPrimitives.WriteInt32LittleEndian(t, b - a); dir.Write(t);
                }
                var d = dir.ToArray();
                var o = new byte[20 + d.Length + _n * 8 + 4];
                BinaryPrimitives.WriteUInt32LittleEndian(o, Magic); BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(4), Version); BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(8), nSeg);
                BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(12), _n); BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(16), d.Length);
                d.CopyTo(o, 20);
                long payload = PackAssets.Reader.PayloadOffset; int p = 20 + d.Length;
                for (int i = 0; i < _n; i++, p += 8) { BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(p), checked((uint)(_off[i] - payload))); BinaryPrimitives.WriteInt32LittleEndian(o.AsSpan(p + 4), _len[i]); }
                uint h = 2166136261u; for (int i = 0; i < p; i++) { h ^= o[i]; h *= 16777619u; }
                BinaryPrimitives.WriteUInt32LittleEndian(o.AsSpan(p), h);
                File.WriteAllBytes(path, o);
                long bytes = 0; for (int i = 0; i < _n; i++) bytes += _len[i];
                var sb = new System.Text.StringBuilder();
                for (int s = 0; s < nSeg; s++) { int a = s == 0 ? 0 : _at[s - 1], b = s == nSeg - 1 ? _n : _at[s]; sb.Append(s == 0 ? "boot" : _keys[s - 1]).Append(' ').Append(b - a).Append("; "); }
                Log.Info("[k144] ahead: route written to " + path + ": " + nSeg.ToString() + " scene loads, " + _n.ToString() + " records (" + (bytes / 1048576.0).ToString("F1") + " MiB), " + o.Length.ToString() + " B, pack " + PackAssets.Reader.AheadIdentity + " -- " + sb.ToString());
            }
        }
    }
}
#endif   // (SHEPHERD_NO_K144AHEAD, vita/shepherd/build.sh SHEPHERD_K144_AHEAD_CODE=0: no kit 14.4 ahead code -- every use is under the same #if)
