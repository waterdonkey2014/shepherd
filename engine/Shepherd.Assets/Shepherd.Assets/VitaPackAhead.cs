using System.Buffers.Binary;
namespace Shepherd.Assets;
#if !SHEPHERD_NO_K144AHEAD

/// <summary>Device kit 14.4, track ahead (vita/notes/kit14-4-ahead.md): VALUE TREES DECODED AHEAD, as data only. A route is a tape of the
/// pack records a run decoded as value trees (<see cref="PackReader.ReadTree"/>: offset, length), in the order it asked for them. One worker
/// thread walks the tape ahead of the reading thread: it reads each record's bytes from the card itself (the chunked pack: the chunk read and
/// decoded on the worker, its hash checked there), decodes the record's value tree with the reader's own decoder under the reader's lock,
/// and keeps the tree until the reading thread asks for that record -- which then gets the tree at once instead of a card read, a chunk
/// decode and a tree decode. Nothing else moves: a tree is a pure function of the record's bytes and the pack's tables (the same decoder, the
/// same string table, the same lock), every tree is handed out once, no object is created early, no game code runs early. A record the
/// worker has not reached (or is not on the tape) is read and decoded by the reading thread exactly as before.
/// The trees waiting are bounded by a budget in record bytes (the worker waits when it is full); trees the reader passed without taking
/// are dropped (<see cref="Slack"/> records behind its position). Plain arrays and one interface (no new generic instantiation: eboot span).
/// A window's tape costs 20 B a record (offset 8, length 4, the tree slot 4, the duplicate link 4: 32-bit) plus an offset table of
/// 12 B a slot with at least two slots a record (44 B a record for a power-of-two count): 2,048 records = 88 KiB, 32,768 = 1.4 MiB.
/// The worker's priority: made below normal, but on the Vita the pin (the engine's PinWorker -> the host's shepherd_vita_pin) raises
/// every worker on the latency-tolerant core to the main thread's priority, this one included -- so it shares that core at EQUAL
/// priority with the other pinned workers. That is kept on purpose: the decode runs under the reader's lock, which the reading thread
/// also needs, and a lower-priority worker preempted there by another worker would hold the reading thread behind that worker's work;
/// at equal priority a decode (pure computation, no blocking call) runs to its end, so another worker waits at most one record's decode
/// (one record is never over the budget in force: TreeAhead.Budget / TreeAhead.TightBudget).</summary>
public sealed unsafe partial class PackReader
{
    /// <summary>Every <see cref="ReadTree"/> call, in call order (the route's recording; null = none). Called from the reading thread.</summary>
    public interface ITreeLog { void OnTree(long offset, int length); }
    public static ITreeLog TreeLog;
    /// <summary>The reader found the ahead worker's window used up (inside <see cref="ReadTree"/>, on the reading thread): the driver may
    /// make the next window (<see cref="MakeTreeAhead"/>) before the read goes on. Null = none.</summary>
    public interface ITreeFeed { void OnWindowEnd(); }
    public static ITreeFeed TreeFeed;
    /// <summary>Called first thing on the ahead worker with its name (the engine pins it).</summary>
    public static Action<string> OnTreeAheadThread;

    uint _aTocHash;
    /// <summary>Which pack this is, for a route file: the TOC's checksum, the file's size, the chunk table's checksum (as <c>Identity</c>, in every build).</summary>
    public string AheadIdentity => _aTocHash.ToString("x8") + "-" + (PayloadOffset + PayloadSize).ToString() + (_v2 ? "-c" + _cTableHash.ToString("x8") : "");

    public sealed class TreeAhead
    {
        public const int Slack = 2048, Lead = 16;
        readonly PackReader _r;
        readonly long[] _off; readonly int[] _len; readonly int _n;
        readonly TypeTreeObject[] _tree;      // a tree waiting for the reader (null: not decoded, taken or dropped)
        readonly int[] _dup;                  // the next tape index with the same offset (-1 = none)
        readonly long[] _key; readonly int[] _val; readonly int _mask;   // open addressing: offset + 1 -> the FIRST tape index with it
        readonly object _a = new();
        int _next, _pos, _tail, _cur = -1;    // the worker's next record; the reader's position; the sweep's; the record being decoded
        bool _curDrop;
        long _held; long _budget;
        bool _paused = true, _stop, _ready, _failed;
        Thread _thread; readonly int _stack;
        byte[] _buf = new byte[8192];
        byte* _st, _tile; int _tileChunk = -1;
        /// <summary>The budget while the GC heap is above <see cref="TightHeapBytes"/> (0 = no such rule): the worker samples the heap every 64
        /// records, so the rule also holds in the middle of a load. The heap read is sgen's own figure at its last collection
        /// (<see cref="HeapBytes"/>: no lock, no walk) -- never GC.GetTotalMemory, which walks every major-heap block under the GC lock.</summary>
        public long TightBudget, TightHeapBytes; public long TightFlips; bool _tightNow; int _sample;
        /// <summary>The GC heap as sgen measured it at its last collection (major blocks + large objects: the heartbeat's "heap@gc"). Reads the
        /// struct sgen fills (GC.GetGCMemoryInfo): no lock, no heap walk.</summary>
        public static long HeapBytes() => GC.GetGCMemoryInfo().HeapSizeBytes;
        /// <summary>Check mode (a test arm): a tree served is decoded again by the reading thread and compared value by value.</summary>
        public bool Check;
        /// <summary>The check arm's negative control: one served tree in 1,024 is altered before the compare, deep inside it, the kind of
        /// change taken in turn (<see cref="NegKinds"/>); every altered tree must be caught (and the arm ends in a FAIL line).</summary>
        public bool NegCtl;
        /// <summary>The negative control's kinds: a float's bits, a byte array's byte, a list's length, a value compared by Equals (an int,
        /// a string or a PPtr), the root's byte count. Per kind: trees altered, trees caught by the compare.</summary>
        public static readonly string[] NegKinds = { "float bits", "byte arrays", "list lengths", "values (int / string / PPtr)", "root byte count" };
        public readonly long[] NegAltered = new long[5], NegCaught = new long[5];
        int _negPending;   // (kinds whose turn found none in its tree: looked for in the next trees until one is altered)
        // statistics (under _a)
        public long Decoded, DecodedBytes, Served, ServedBytes, Missed, Dropped, DroppedBytes, InFlight, Jumps, Waits, CardReads, CardBytes, Checked, CheckBad, PeakHeld;
        public double ReadMs, DecodeMs; public long AllocBytes, TooBig, TooBigBytes;
        public string Failure;

        public int Count => _n;
        /// <summary>Record bytes of trees that may wait (the worker waits at it; lowering it drops nothing).</summary>
        public long Budget { get { lock (_a) return _budget; } set { lock (_a) { _budget = value; Monitor.PulseAll(_a); } } }
        public long Held { get { lock (_a) return _held; } }
        public int WorkerAt { get { lock (_a) return _next; } }
        public bool Tight { get { lock (_a) return _tightNow; } }
        public int ReaderAt { get { lock (_a) return _pos; } }
        /// <summary>The worker ended on a record that did not read or decode (<see cref="Failure"/>): this window serves nothing more.</summary>
        public bool Failed { get { lock (_a) return _failed; } }
        /// <summary>What this window holds besides its trees (the Vita's 32-bit sizes): the tape and its offset table, and the native staging
        /// while it is made. The worker's stack (the caller's size) comes on top while its thread lives.</summary>
        public long Footprint { get { lock (_a) return (long)_n * 20 + (long)(_mask + 1) * 12 + (_st != null ? RunMax + (long)_r._tile : 0); } }

        public TreeAhead(PackReader r, long[] off, int[] len, int n, long budgetBytes, int stackBytes)
        {
            _r = r; _off = off; _len = len; _n = n; _budget = budgetBytes; _stack = stackBytes;
            _tree = new TypeTreeObject[n]; _dup = new int[n];
            int cap = 16; while (cap < n * 2) cap <<= 1;
            _key = new long[cap]; _val = new int[cap]; _mask = cap - 1;
            var last = new int[cap];   // per slot: the last tape index with that offset (the chain's end while it is built)
            for (int i = 0; i < n; i++)
            {
                _dup[i] = -1;
                long k = off[i] + 1; int s = H(k);
                for (;; s = (s + 1) & _mask)
                {
                    if (_key[s] == 0) { _key[s] = k; _val[s] = i; last[s] = i; break; }
                    if (_key[s] == k) { _dup[last[s]] = i; last[s] = i; break; }
                }
            }
        }
        int H(long k) => (int)((uint)((int)k ^ (int)(k >> 32)) * 2654435761u >> 7) & _mask;
        int First(long off)
        {
            long k = off + 1;
            for (int s = H(k); ; s = (s + 1) & _mask) { if (_key[s] == 0) return -1; if (_key[s] == k) return _val[s]; }
        }

        /// <summary>The reading thread: the tree of the record at <paramref name="off"/> when it waits here (handed out once), else null.</summary>
        public TypeTreeObject Take(long off, int len, out bool end)
        {
            end = false;
            lock (_a)
            {
                if (_paused) return null;
                var t0 = TakeLocked(off, len);
                // the window is used up (the worker at its end, nothing waiting, nothing in flight): the driver may hand the reader the next one now
                end = t0 == null && _next >= _n && _held == 0 && _cur < 0;
                return t0;
            }
        }
        TypeTreeObject TakeLocked(long off, int len)
        {
            {
                int i = First(off);
                if (i < 0) { Missed++; return null; }
                int near = -1;
                for (int j = i; j >= 0; j = _dup[j])
                {
                    if (j < _tail) continue;
                    var t = _tree[j];
                    if (t != null && _len[j] == len)
                    {
                        _tree[j] = null; _held -= _len[j]; Served++; ServedBytes += _len[j];
                        Advance(j);
                        Monitor.PulseAll(_a);
                        return t;
                    }
                    if (near < 0 && j + Slack >= _pos && j <= _pos + Slack) near = j;
                }
                Missed++;
                if (near >= 0)
                {   // the reader decodes this record itself: the worker is behind (or at it) -- it goes on a little past the reader
                    if (near == _cur) { _curDrop = true; InFlight++; }
                    if (near >= _next - 1) { int to = Math.Min(_n, near + 1 + Lead); if (to > _next) { _next = to; Jumps++; } }
                    Advance(near);
                    Monitor.PulseAll(_a);
                }
                return null;
            }
        }
        void Advance(int j)
        {
            if (j + 1 > _pos) _pos = j + 1;
            for (int lim = _pos - Slack; _tail < lim; _tail++)
                if (_tree[_tail] != null) { _held -= _len[_tail]; Dropped++; DroppedBytes += _len[_tail]; _tree[_tail] = null; }
        }

        /// <summary>The worker goes (on) from tape index <paramref name="at"/>: what waits is dropped when the position moves.</summary>
        public void Start(int at)
        {
            lock (_a)
            {
                if (_failed || _stop) return;
                if (at < 0) at = 0; if (at > _n) at = _n;
                if (_paused || at != _pos) { DropAllLocked(); _next = _pos = _tail = at; }
                _paused = false;
                Monitor.PulseAll(_a);
            }
            if (_thread == null)
            {   // (below normal as made; on the Vita the pin then raises it to the main thread's priority, as every pinned worker: the class summary says why)
                _thread = new Thread(Loop, _stack) { IsBackground = true, Name = "shepherd-ahead", Priority = ThreadPriority.BelowNormal };
                _thread.Start();
                lock (_a) while (!_ready) Monitor.Wait(_a);   // (the main thread waits for its start-up: a fixed point of the allocation order)
            }
        }
        /// <summary>The worker stops after the record it is at; every waiting tree is dropped. Returns the record bytes let go.</summary>
        public long Pause()
        {
            lock (_a)
            {
                long b = _held;
                _paused = true; DropAllLocked();
                if (_cur >= 0) _curDrop = true;
                Monitor.PulseAll(_a);
                return b;
            }
        }
        public bool Paused { get { lock (_a) return _paused; } }
        void DropAllLocked()
        {
            for (int i = _tail; i < _next && i < _n; i++)
                if (_tree[i] != null) { _held -= _len[i]; Dropped++; DroppedBytes += _len[i]; _tree[i] = null; }
        }
        /// <summary>The end (the reader is disposed): the worker ends, its staging is freed.</summary>
        public void Stop()
        {
            lock (_a) { _stop = true; _paused = true; DropAllLocked(); Monitor.PulseAll(_a); }
        }
        /// <summary>The worker's native staging buffers given back while it is paused (made again on its next read). Returns the bytes freed.</summary>
        public long ReleaseStaging()
        {
            lock (_a)
            {
                if (!_paused || _cur >= 0 || _st == null) return 0;
                System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)_st); System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)_tile);
                _st = null; _tile = null; _tileChunk = -1;
                return RunMax + (long)_r._tile;
            }
        }

        /// <summary>Check mode, the reading thread under the reader's lock: a served tree against the reader's own decode of the same record
        /// (<paramref name="mine"/>, the one returned). The negative control alters every 1,024th served tree first.</summary>
        internal void Compare(TypeTreeObject ahead, TypeTreeObject mine, string what)
        {
            int kind = -1;
            if (NegCtl && (Checked & 1023) == 7)
            {
                long n = 0; for (int k = 0; k < 5; k++) n += NegAltered[k];
                int want = (int)(n % 5);
                kind = NegAlter(ahead, want);
                if (kind != want && want < 4) _negPending |= 1 << want;   // (that kind is not in this tree: the next trees are searched for it)
            }
            else if (NegCtl && _negPending != 0)
                for (int k = 0; k < 4 && kind < 0; k++)
                    if ((_negPending & (1 << k)) != 0 && Alter(ahead, k)) { kind = k; _negPending &= ~(1 << k); }
            var diff = TreeDiff(ahead, mine);
            Checked++;
            if (kind >= 0) { NegAltered[kind]++; if (diff != null) NegCaught[kind]++; }
            if (diff != null) { CheckBad++; Failure ??= "check: " + what + " " + diff; }
        }
        /// <summary>The negative control's change (the served tree only: it is never handed out in check mode): the first value of kind
        /// <paramref name="want"/> (then the next kinds in turn) found depth first is REPLACED in its own container -- never changed in place,
        /// as the reader shares float boxes between trees. Returns the kind used (4, the root's byte count, always applies).</summary>
        static int NegAlter(TypeTreeObject t, int want)
        {
            for (int k = 0; want < 4 && k < 4; k++) { int kind = (want + k) % 4; if (Alter(t, kind)) return kind; }
            t.BytesRead++;
            return 4;
        }
        static bool Alter(object node, int kind)
        {
            if (node is TypeTreeObject t)
            {
                for (int i = 0; i < t.Count; i++)
                {
                    var v = t.Values[i];
                    if (Leaf(v, kind, out var nv))
                    {
                        var key = t.Keys[i]; var first = t[key];
                        t.Set(key, nv);
                        if (ReferenceEquals(t.Values[i], nv)) return true;
                        t.Set(key, first);   // (a repeated key: the first one put back, the search goes on)
                        continue;
                    }
                    if ((v is TypeTreeObject || v is List<object>) && Alter(v, kind)) return true;
                }
                return false;
            }
            if (node is List<object> l)
                for (int i = 0; i < l.Count; i++)
                {
                    var v = l[i];
                    if (Leaf(v, kind, out var nv)) { l[i] = nv; return true; }
                    if ((v is TypeTreeObject || v is List<object>) && Alter(v, kind)) return true;
                }
            return false;
        }
        static bool Leaf(object v, int kind, out object nv)
        {
            nv = null;
            switch (kind)
            {
                case 0: if (v is float f) { nv = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(f) ^ 1); return true; } return false;
                case 1: if (v is byte[] b && b.Length > 0) { var c = (byte[])b.Clone(); c[0] ^= 1; nv = c; return true; } return false;
                case 2: if (v is List<object> l && l.Count > 0) { var c = new List<object>(l.Count); for (int j = 0; j < l.Count - 1; j++) c.Add(l[j]); nv = c; return true; } return false;
                case 3: if (v is int i) { nv = i + 1; return true; } if (v is string s) { nv = s + "\u0001"; return true; } if (v is PPtr p) { nv = new PPtr(p.FileId, p.PathId + 1); return true; } return false;
            }
            return false;
        }

        void Loop()
        {
            try { OnTreeAheadThread?.Invoke("shepherd-ahead"); } catch { }
            lock (_a) { _ready = true; Monitor.PulseAll(_a); }
            for (;;)
            {
                int i;
                lock (_a)
                {
                    _cur = -1;
                    if (TightHeapBytes > 0 && (_sample++ & 63) == 0)
                    {
                        bool tight = HeapBytes() > TightHeapBytes;
                        if (tight != _tightNow) { _tightNow = tight; TightFlips++; }
                    }
                    // (at the budget the worker waits for the reader's next take; while tight it looks at the heap again every 250 ms at most --
                    //  sgen's figure at its last collection: no lock, no walk)
                    while (!_stop && (_paused || _next >= _n || (_held > 0 && _held + _len[_next] > (_tightNow ? TightBudget : _budget))))
                    {
                        if (!_paused && _next < _n) Waits++;
                        if (_tightNow && !_paused && _next < _n) { Monitor.Wait(_a, 250); _tightNow = HeapBytes() > TightHeapBytes; if (!_tightNow) TightFlips++; }
                        else Monitor.Wait(_a);
                    }
                    if (_stop) break;
                    i = _next++; _cur = i; _curDrop = false;
                    if (_tree[i] != null || i < _tail) continue;
                    // one record never takes more than the whole budget: a bigger one is the loader's to read (the trees waiting stay within the budget)
                    if (_len[i] > (_tightNow ? TightBudget : _budget)) { TooBig++; TooBigBytes += _len[i]; continue; }
                }
                TypeTreeObject t = null; int l = _len[i];
                try
                {
                    long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    var rec = RecordBytes(_off[i], l);
                    long t1 = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool drop; lock (_a) drop = _curDrop || _paused;
#if !SHEPHERD_EBOOT
                    long al0 = GC.GetAllocatedBytesForCurrentThread();
#endif
                    if (!drop) t = _r.DecodeTreeAhead(rec);
#if !SHEPHERD_EBOOT
                    AllocBytes += GC.GetAllocatedBytesForCurrentThread() - al0;   // (tool builds: the managed bytes a decode allocates -- the budget's calibration)
#endif
                    long t2 = System.Diagnostics.Stopwatch.GetTimestamp();
                    lock (_a) { ReadMs += (t1 - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; DecodeMs += (t2 - t1) * 1000.0 / System.Diagnostics.Stopwatch.Frequency; }
                }
                catch (Exception e)
                {   // a record that does not read or decode: the worker ends for good; the reading thread reads it itself (and reports the fault as before)
                    lock (_a) { _failed = true; _paused = true; Failure = "record " + i.ToString() + " (" + _off[i].ToString() + "+" + l.ToString() + "): " + e.GetBaseException().Message; DropAllLocked(); _cur = -1; }
                    break;
                }
                lock (_a)
                {
                    if (t != null && !_curDrop && !_paused && i >= _tail)
                    {
                        _tree[i] = t; _held += l; Decoded++; DecodedBytes += l;
                        if (_held > PeakHeld) PeakHeld = _held;
                    }
                    else if (t != null) { Dropped++; DroppedBytes += l; }
                    _cur = -1;
                }
            }
            lock (_a)
            {
                _cur = -1;
                if (_st != null) { System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)_st); System.Runtime.InteropServices.Marshal.FreeHGlobal((IntPtr)_tile); _st = null; _tile = null; }
            }
        }

        /// <summary>The record's bytes for the worker: the card (background reads), never the reader's pages, the preload's store or the read log.</summary>
        ReadOnlySpan<byte> RecordBytes(long off, int len)
        {
            var r = _r;
            if (off < r.PayloadOffset || len <= 0 || off + len > r.PayloadOffset + r.PayloadSize) throw new InvalidDataException("outside the payload");
            if (!r._v2)
            {
                if (_buf.Length < len) _buf = new byte[Math.Max(len, _buf.Length * 2)];
                int done = 0;
                while (done < len)
                {
                    IoLanes.BgGate();
                    int k = RandomAccess.Read(r._h, _buf.AsSpan(done, Math.Min(128 << 10, len - done)), off + done);
                    if (k <= 0) throw new EndOfStreamException("past the end");
                    done += k; CardReads++; CardBytes += k;
                }
                return _buf.AsSpan(0, len);
            }
            lock (_a) { if (_st == null) { _st = (byte*)System.Runtime.InteropServices.Marshal.AllocHGlobal(RunMax); _tile = (byte*)System.Runtime.InteropServices.Marshal.AllocHGlobal(r._tile); _tileChunk = -1; } }
            long rel = off - r.PayloadOffset;
            int c = _tileChunk >= 0 && rel >= r._cLog[_tileChunk] && rel < r._cLog[_tileChunk] + r._cLen[_tileChunk] ? _tileChunk : r.FindChunk(rel);
            int from = (int)(rel - r._cLog[c]);
            if (from + len <= r._cLen[c]) { Chunk(c); return new ReadOnlySpan<byte>(_tile + from, len); }
            if (_buf.Length < len) _buf = new byte[Math.Max(len, _buf.Length * 2)];
            int got = 0;
            fixed (byte* d = _buf)
                while (got < len)
                {
                    Chunk(c);
                    int n = Math.Min(len - got, r._cLen[c] - from);
                    Buffer.MemoryCopy(_tile + from, d + got, n, n);
                    got += n; from = 0; c++;
                }
            return _buf.AsSpan(0, len);
        }
        void Chunk(int c)
        {
            if (c == _tileChunk) return;
            var r = _r;
            _tileChunk = -1;
            IoLanes.BgGate();
            r.ReadPhys(r._cAt[c], new Span<byte>(_st, r._cSLen[c]));
            r.DecodeChunk(c, _st, _tile, 2);   // (decoder context 2: the background readers'; its decoded hash is checked here, on the worker)
            _tileChunk = c; CardReads++; CardBytes += r._cSLen[c];
        }
    }

    TreeAhead _ahead; bool _aChecking;
    partial void AheadDispose() { _ahead?.Stop(); }
    /// <summary>The trees-ahead worker of this reader over a route's tape (made paused: <see cref="TreeAhead.Start"/> lets it go).</summary>
    public TreeAhead MakeTreeAhead(long[] off, int[] len, int n, long budgetBytes, int stackBytes)
    {
        _ahead?.Stop();
        return _ahead = new TreeAhead(this, off, len, n, budgetBytes, stackBytes);
    }
    public TreeAhead Ahead => _ahead;
    /// <summary>The worker ends, what waits is dropped; the reader reads as before.</summary>
    public void DropTreeAhead() { _ahead?.Stop(); _ahead = null; }

    /// <summary>A record's value tree from its bytes, for the ahead worker: <see cref="ReadTree"/>'s own steps under the reader's lock (the
    /// decoder, the string table and the shared boxes are the reader's; the record header carries everything else).</summary>
    TypeTreeObject DecodeTreeAhead(ReadOnlySpan<byte> rec)
    {
        lock (_lock) return DecodeRecord(rec);
    }

    /// <summary>The steps of <see cref="ReadTree"/> after the record's bytes are in hand (the caller holds the lock). The record's script
    /// flag is taken from its lengths (a record is exactly header 12 B + [m_Script 12 B] + tree + raw + image descriptor: anything else throws,
    /// and the reading thread reads that record itself).</summary>
    TypeTreeObject DecodeRecord(ReadOnlySpan<byte> rec)
    {
        int tree = BinaryPrimitives.ReadInt32LittleEndian(rec), raw = BinaryPrimitives.ReadInt32LittleEndian(rec[4..]), image = BinaryPrimitives.ReadInt32LittleEndian(rec[8..]);
        int script = rec.Length - 12 - tree - raw - image;
        if (tree <= 0 || raw < 0 || image < 0 || (script != 0 && script != 12)) throw new InvalidDataException("pack: not a tree record");
        int treeAt = 12 + script, imageAt = treeAt + tree + raw;
        var d = new Decoder(this, rec.Slice(treeAt, tree));
        var t = d.Value() as TypeTreeObject ?? throw new InvalidDataException("pack: record is not a struct");
        t.BytesRead = tree;
        if (image >= 28)
        {
            var im = rec.Slice(imageAt, image);
            int fmt = BinaryPrimitives.ReadInt32LittleEndian(im), w = BinaryPrimitives.ReadInt32LittleEndian(im[4..]), hh = BinaryPrimitives.ReadInt32LittleEndian(im[8..]);
            uint fl = BinaryPrimitives.ReadUInt32LittleEndian(im[12..]); int len = BinaryPrimitives.ReadInt32LittleEndian(im[16..]);
            long off = BinaryPrimitives.ReadInt64LittleEndian(im[20..]);
            t.Add(ImageKey, new PackImage(this, PayloadOffset + off, len, fmt, w, hh, (fl & VitaPackFormat.ImageTopDown) != 0));
        }
        return t;
    }

    /// <summary>Check mode: two trees value by value (kinds, keys, order, bits). Null = equal, else where they differ.</summary>
    public static string TreeDiff(object a, object b, string at = "")
    {
        if (a == null || b == null) return a == b ? null : at + ": null vs value";
        if (a.GetType() != b.GetType()) return at + ": " + a.GetType().Name + " vs " + b.GetType().Name;
        switch (a)
        {
            case TypeTreeObject ta:
            {
                var tb = (TypeTreeObject)b;
                if (ta.TypeName != tb.TypeName || ta.Count != tb.Count || ta.BytesRead != tb.BytesRead) return at + ": struct " + ta.TypeName + "/" + ta.Count.ToString() + " vs " + tb.TypeName + "/" + tb.Count.ToString();
                for (int i = 0; i < ta.Count; i++)
                {
                    if (ta.Keys[i] != tb.Keys[i]) return at + ": key " + ta.Keys[i] + " vs " + tb.Keys[i];
                    var d = TreeDiff(ta.Values[i], tb.Values[i], at + "/" + ta.Keys[i]);
                    if (d != null) return d;
                }
                return null;
            }
            case List<object> la:
            {
                var lb = (List<object>)b;
                if (la.Count != lb.Count) return at + ": list " + la.Count.ToString() + " vs " + lb.Count.ToString();
                for (int i = 0; i < la.Count; i++) { var d = TreeDiff(la[i], lb[i], at + "[" + i.ToString() + "]"); if (d != null) return d; }
                return null;
            }
            case byte[] ba: return ba.AsSpan().SequenceEqual((byte[])b) ? null : at + ": bytes";
            case float fa: return BitConverter.SingleToInt32Bits(fa) == BitConverter.SingleToInt32Bits((float)b) ? null : at + ": float bits";
            case double da: return BitConverter.DoubleToInt64Bits(da) == BitConverter.DoubleToInt64Bits((double)b) ? null : at + ": double bits";
            case PackImage ia: { var ib = (PackImage)b; return ia.ToString() == ib.ToString() && ia.Offset == ib.Offset && ia.Reader == ib.Reader ? null : at + ": image"; }
            default: return a.Equals(b) ? null : at + ": " + a.ToString() + " vs " + b.ToString();
        }
    }
}
#endif
