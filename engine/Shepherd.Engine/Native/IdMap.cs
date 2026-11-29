using System.Collections;
namespace Shepherd.Engine.Native;

/// <summary>Kit 14.4 mem, row (a) -- the engine object diet (vita/notes/kit14-4-mem.md): <see cref="Objects.ById"/>, the instance-id map, as a
/// compact table. With many records the map is the engine's single biggest record structure: .NET 8's Dictionary&lt;int, NObj&gt; keeps ONE
/// entry array of 16-byte entries (hash code, next, key, value) sized to a prime at least twice its count at its last growth and a bucket
/// array of the same length, both in the large-object space once they pass 8,000 bytes, and each growth holds the old and the new arrays at
/// once (the measured sizes are in the note).
///
/// This table keeps exactly the Dictionary's observable behaviour for what the engine does with the map -- the same answers to every lookup,
/// the same entry index for every key (an insert takes the most recently freed entry, else the next unused one; a removal frees its entry;
/// an overwrite keeps it), and so the same enumeration order (entry index order, freed entries skipped), which is FindObjectsOfType's order
/// and the one <see cref="NObj.Slot"/> / Registry mirror -- and the same enumerator rules (an insert during an enumeration makes the
/// enumerator throw, a removal or an overwrite does not; the Dictionary's version rule). What changes is only the storage: 12-byte entries
/// (key, next, value: the int key is its own hash) in chunks of 665 (7,996-byte arrays: sgen's 8000-byte slot, never the large-object space),
/// a chunk added when the entries run out (no copy, no prime doubling), and a power-of-two bucket table (a multiplicative hash of the key)
/// grown at an average chain of 1.5 -- itself in chunks of 1,996 heads (8,000-byte arrays; verify round: a flat bucket array is a large
/// object from 2,048 buckets on, and its growth to 262,144 buckets is one 1 MiB + 16 B request, the kind a full pool refuses). Nothing in
/// the table is a large object. The Dictionary's own 1-based buckets, the free list coded in <c>next</c> (StartOfFreeList - index) and the
/// enumerator's version check are kept as the Dictionary has them.
///
/// SHEPHERD_K144_IDMAP=0 (env file): the Dictionary itself (kit 14.3). =check: both, every operation applied to both and compared (every
/// lookup's answer, every insert's entry index against the Dictionary's next free one, every Values copy element for element): a test mode,
/// the differences counted on the [k144] end line (must be 0). =negctl (test only: the check's negative control): check mode with a seeded
/// fault -- an insert takes the SECOND most recently freed entry when two or more are free -- so the differences must NOT be 0.
/// Not thread-safe, as the Dictionary was not, and MAIN THREAD ONLY: a reader on another thread during a growth could read the old bucket
/// table with the new shift and throw (IndexOutOfRange) where the Dictionary's reader would only miss. No other thread reads the map today;
/// a later one must not without a lock.</summary>
public sealed class IdMap
{
    /// <summary>The row's mode: 1 = the compact table (default), 0 = the Dictionary (kit 14.3), 2 = check (both, compared), 3 = negctl (check
    /// with the seeded fault; test only).</summary>
    public static readonly int Mode = ReadMode();
    static int ReadMode()
    {
        var v = (Environment.GetEnvironmentVariable("SHEPHERD_K144_IDMAP") ?? "").Trim().ToLowerInvariant();
        return v == "0" ? 0 : v == "check" ? 2 : v == "negctl" ? 3 : 1;
    }
    static readonly bool NegCtl = Mode == 3;

    const int StartOfFreeList = -3;   // (the Dictionary's: a free entry's next = StartOfFreeList - the next free index)
    internal const int Chunk = 665;   // 16 + 665 * 12 = 7,996 B: sgen's largest small-object slot (8000 B)
    internal const uint HeadChunk = 1996;   // 16 + 1,996 * 4 = 8,000 B: the bucket table's chunks, the same slot (verify round)
    internal struct Entry { public int Key; public int Next; public NObj Value; }

    readonly Dictionary<int, NObj> _d;           // Mode 0, 2 and 3
    readonly bool _compact;                      // Mode 1, 2 and 3
    Entry[][] _ch = new Entry[16][]; int _nch;    // the chunks
    int[][] _bk = NewHeads(1024); int _nb = 1024, _shift = 32 - 10;   // the bucket heads (1-based entry index, as the Dictionary's) in chunks; _nb a power of two
    int _count, _freeList = -1, _freeCount, _version;

    public IdMap()
    {
        if (Mode != 1) _d = new Dictionary<int, NObj>();
        _compact = Mode != 0;
    }

    ref Entry E(int i) => ref _ch[i / Chunk][i - i / Chunk * Chunk];
    uint Bucket(int key) => ((uint)key * 0x9E3779B9u) >> _shift;
    /// <summary>Bucket b's head (1-based entry index; 0 = empty).</summary>
    ref int Head(uint b) => ref _bk[b / HeadChunk][b % HeadChunk];
    /// <summary>A bucket table of nb heads in chunks of <see cref="HeadChunk"/> (the last one shorter): no array over 8,000 bytes.</summary>
    static int[][] NewHeads(int nb)
    {
        int nc = (int)(((uint)nb + HeadChunk - 1) / HeadChunk); var t = new int[nc][];
        for (int c = 0; c < nc; c++) t[c] = new int[Math.Min((int)HeadChunk, nb - c * (int)HeadChunk)];
        return t;
    }

    public int Count => _compact ? _count - _freeCount : _d.Count;

    /// <summary>The compact table's entry index for key, or -1.</summary>
    int Find(int key)
    {
        int i = Head(Bucket(key)) - 1;
        while (i >= 0) { ref var e = ref E(i); if (e.Key == key) return i; i = e.Next; }
        return -1;
    }

    public bool TryGetValue(int key, out NObj value)
    {
        if (!_compact) return _d.TryGetValue(key, out value);
        int i = Find(key);
        value = i >= 0 ? E(i).Value : null;
        if (_d != null && (_d.TryGetValue(key, out var dv) != i >= 0 || !ReferenceEquals(dv, value))) Diff("lookup", key);
        return i >= 0;
    }

    public bool ContainsKey(int key)
    {
        if (!_compact) return _d.ContainsKey(key);
        bool r = Find(key) >= 0;
        if (_d != null && _d.ContainsKey(key) != r) Diff("contains", key);
        return r;
    }

    /// <summary>The indexer's set (Dictionary: TryInsert with OverwriteExisting): an existing key's entry gets the value in place; a new key
    /// takes the most recently freed entry, else the next unused one.</summary>
    public NObj this[int key]
    {
        get { if (TryGetValue(key, out var v)) return v; throw new KeyNotFoundException($"The given key '{key}' was not present in the dictionary."); }
        set
        {
            if (!_compact) { _d[key] = value; return; }
            bool had = _d != null && Find(key) >= 0;
            Set(key, value);
            if (_d != null)
            {
                if (_d.ContainsKey(key) != had) Diff("set", key);
                _d[key] = value;
                if (_d.Count != Count) Diff("set count", key);
                if ((++_checkSets & 255) == 0) CheckAll();
            }
        }
    }
    /// <summary>The entry index of key in the compact table (-1: none / mode 0): Objects.Bind's check against its slot mirror (check mode).</summary>
    internal int IndexOf(int key) => _compact ? Find(key) : -1;
    long _checkSets;
    /// <summary>Check mode, every 256th set: both tables enumerated in full, element for element (the Dictionary's real entry order).</summary>
    void CheckAll()
    {
        var e = _d.Values.GetEnumerator(); var m = new Enumerator(this); int k = 0;
        while (true)
        {
            bool a = e.MoveNext(), b = m.MoveNext();
            if (a != b) { Diff("enumeration length", k); return; }
            if (!a) break;
            if (!ReferenceEquals(e.Current, m.Current)) { Diff("enumeration order", k); return; }
            k++;
        }
        FullChecks++;
    }

    void Set(int key, NObj value)
    {
        ref int h = ref Head(Bucket(key));
        for (int i = h - 1; i >= 0;) { ref var e = ref E(i); if (e.Key == key) { e.Value = value; return; } i = e.Next; }   // overwrite: no version bump
        int index;
        if (_freeCount > 0)
        {
            index = _freeList;
            if (NegCtl && _freeCount > 1) { int s = StartOfFreeList - E(index).Next; E(index).Next = E(s).Next; index = s; }   // (negctl: the seeded fault)
            else _freeList = StartOfFreeList - E(index).Next;
            _freeCount--;
        }
        else
        {
            index = _count;
            if (index == _nch * Chunk) AddChunk();
            _count = index + 1;
        }
        ref var n = ref E(index);
        n.Key = key; n.Value = value; n.Next = h - 1; h = index + 1;   // (h: the head's slot -- AddChunk does not move the bucket table)
        _version++;
        if (Count > _nb + (_nb >> 1)) Rehash();
    }

    void AddChunk()
    {
        if (_nch == _ch.Length) Array.Resize(ref _ch, _ch.Length * 2);
        _ch[_nch++] = new Entry[Chunk];
    }

    /// <summary>Twice the buckets; every live entry re-linked in index order (entry indices, and so the enumeration order, unchanged). The new
    /// table is made in full before any entry changes: an allocation failure leaves the map as it was (the next insert tries again).</summary>
    void Rehash()
    {
        int nb = _nb * 2, shift = _shift - 1; var t = NewHeads(nb);
        for (int i = 0; i < _count; i++)
        {
            ref var e = ref E(i);
            if (e.Next < -1) continue;   // a free entry
            uint b = ((uint)e.Key * 0x9E3779B9u) >> shift; ref int h = ref t[b / HeadChunk][b % HeadChunk];
            e.Next = h - 1; h = i + 1;
        }
        _bk = t; _nb = nb; _shift = shift;
        Rehashes++;
    }

    public bool Remove(int key)
    {
        if (!_compact) return _d.Remove(key);
        bool r = RemoveCompact(key);
        if (_d != null && _d.Remove(key) != r) Diff("remove", key);
        return r;
    }
    bool RemoveCompact(int key)
    {
        ref int h = ref Head(Bucket(key)); int last = -1;
        for (int i = h - 1; i >= 0;)
        {
            ref var e = ref E(i);
            if (e.Key == key)
            {
                if (last < 0) h = e.Next + 1; else E(last).Next = e.Next;
                e.Next = StartOfFreeList - _freeList; e.Value = null;   // (the Dictionary clears a removed entry's reference: no record kept alive)
                _freeList = i; _freeCount++;
                return true;   // (no version bump: the Dictionary's Remove leaves enumerators valid)
            }
            last = i; i = e.Next;
        }
        return false;
    }

    // ---- the values in entry order (Dictionary.ValueCollection) ----
    ValueView _values;
    public ValueView Values => _values ??= new ValueView(this);

    public sealed class ValueView : IEnumerable<NObj>
    {
        readonly IdMap _m;
        internal ValueView(IdMap m) { _m = m; }
        public int Count => _m.Count;
        public Enumerator GetEnumerator() => new(_m);
        IEnumerator<NObj> IEnumerable<NObj>.GetEnumerator() => new Enumerator(_m);
        IEnumerator IEnumerable.GetEnumerator() => new Enumerator(_m);
        /// <summary>Dictionary.ValueCollection.CopyTo: the live values in entry order from a[at] on.</summary>
        public void CopyTo(NObj[] a, int at)
        {
            var m = _m;
            if (!m._compact) { m._d.Values.CopyTo(a, at); return; }
            if (a == null) throw new ArgumentNullException(nameof(a));
            if ((uint)at > (uint)a.Length) throw new ArgumentOutOfRangeException(nameof(at));
            if (a.Length - at < m.Count) throw new ArgumentException("Destination array is not long enough to copy all the items in the collection. Check array index and length.");
            int k = at;
            for (int c = 0, i = 0; c < m._nch && i < m._count; c++)
            {
                var ch = m._ch[c];
                for (int j = 0; j < ch.Length && i < m._count; j++, i++) if (ch[j].Next >= -1) a[k++] = ch[j].Value;
            }
            if (m._d != null)
            {
                var b = new NObj[m._d.Count]; m._d.Values.CopyTo(b, 0);
                if (b.Length != k - at) m.Diff("copy count", b.Length);
                else for (int i = 0; i < b.Length; i++) if (!ReferenceEquals(b[i], a[at + i])) { m.Diff("copy order", i); break; }
            }
        }
    }

    /// <summary>Dictionary.ValueCollection.Enumerator: entry order, freed entries skipped; an insert since the enumerator was made throws
    /// (InvalidOperationException, the Dictionary's message), as the Dictionary's version check does. Mode 0: the Dictionary's own.</summary>
    public struct Enumerator : IEnumerator<NObj>
    {
        readonly IdMap _m; readonly int _version; int _index; NObj _current;
        Dictionary<int, NObj>.ValueCollection.Enumerator _de; readonly bool _dict;
        internal Enumerator(IdMap m)
        {
            _m = m; _version = m._version; _index = 0; _current = null; _dict = !m._compact;
            _de = _dict ? m._d.Values.GetEnumerator() : default;
        }
        public NObj Current => _dict ? _de.Current : _current;
        object IEnumerator.Current => Current;
        public bool MoveNext()
        {
            if (_dict) return _de.MoveNext();
            var m = _m;
            if (_version != m._version) throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
            while ((uint)_index < (uint)m._count)
            {
                ref var e = ref m.E(_index++);
                if (e.Next >= -1) { _current = e.Value; return true; }
            }
            _index = m._count + 1; _current = null;
            return false;
        }
        public void Reset()
        {
            if (_dict) { ((IEnumerator)_de).Reset(); return; }
            if (_version != _m._version) throw new InvalidOperationException("Collection was modified; enumeration operation may not execute.");
            _index = 0; _current = null;
        }
        public void Dispose() { if (_dict) _de.Dispose(); }
    }

    // ---- counters (the [k144] end line) ----
    public static long Rehashes, Diffs, FullChecks;
    static int _diffLines;
    void Diff(string what, int key)
    {
        Diffs++;
        if (_diffLines++ < 8) Log.Warn($"[k144] id table {(NegCtl ? "NEGCTL" : "CHECK")}: {what} differs (key / index {key}) f{Runtime.Time.FrameCount}");
    }
    /// <summary>The table's memory on the Vita (32-bit Mono, DERIVED from its sizes): entry chunks in sgen's 8000-byte slot, the bucket table's
    /// chunks (16-byte header + 4 B a head) and the two chunk tables; and the Dictionary's for the same history (its prime-sized entry and
    /// bucket arrays: 16-byte header + 16 B / 4 B each).</summary>
    public string Describe()
    {
        if (!_compact)
        {
            int cap = DictCapacity(_d);
            return $"the Dictionary (SHEPHERD_K144_IDMAP=0): {_d.Count:N0} entries, capacity {cap:N0} ({(16 + 16L * cap + 16 + 4L * cap) / 1024:N0} KiB, 32-bit)";
        }
        long chunks = 8000L * _nch, heads = 16 + 4L * _bk.Length, table = 16 + 4L * _ch.Length;
        foreach (var c in _bk) heads += 16 + 4L * c.Length;
        return $"compact: {Count:N0} entries ({_count:N0} used, {_freeCount:N0} free), {_nch:N0} chunks of {Chunk} ({chunks / 1024:N0} KiB) + {_nb:N0} buckets in {_bk.Length:N0} chunks " +
               $"({heads / 1024:N0} KiB) + the chunk table ({table / 1024.0:N1} KiB) = {(chunks + heads + table) / 1024:N0} KiB (32-bit, DERIVED; no large object); {Rehashes} rehashes, the next above {_nb + (_nb >> 1):N0} entries" +
               (_d != null ? $"; {(NegCtl ? "NEGCTL (test: a seeded fault, differences expected)" : "CHECK mode")}: the Dictionary beside it, capacity {DictCapacity(_d):N0}; {FullChecks:N0} full order checks; {Diffs} differences" : "");
    }
    static int DictCapacity(Dictionary<int, NObj> d) => d.EnsureCapacity(0);
}
