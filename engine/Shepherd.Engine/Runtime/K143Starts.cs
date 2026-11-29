using Shepherd.Engine.Native;
namespace Shepherd.Engine.Runtime;

/// <summary>Kit 14.3 prep, row (b) (vita/notes/kit14-3-prep.md): the Start pass without re-visiting behaviours that wait, disabled, for their first Start.
///
/// Before (and with SHEPHERD_K143_STARTS=0): Lifecycle's PendingStart list held every behaviour enabled before its first Start; each frame's Start pass
/// copied the whole list, sorted it stably by the type's script order, visited every entry and put back every one still disabled (never started, not
/// destroyed). A scene's object pools enable and disable thousands of behaviours that never start, so the pass visited them all, every frame, to start
/// none of them (the device's intro room: 7.8 ms a frame in 'Start calls' with no Start called, kit 14.2 STEP 1).
///
/// Now such an entry is PARKED where the pass meets it (taken out of the list) and is visited again only when its behaviour is enabled again; the pass
/// visits only the other entries. The Starts, their frames and their order are the old list's exactly. Why: the pass orders by (script order, list
/// position) with a stable sort; leaving out entries that start nothing does not change the order of the others -- as long as every entry carries the
/// position it would have had in the old list. Each entry carries a 64-bit tick T, and the pass's order is (script order, T): an entry added outside a
/// pass gets a T above every other (the old list's append); a parked entry keeps its T (the old list put it back at its visit, after every entry before
/// it and before every entry after it -- the same relative place); an entry added by a Start call during the pass gets a T just after every entry of
/// its script order the pass has already visited (the parked ones included, as the old pass re-added them) and every earlier add of that order in this
/// pass, and before every one it has not visited yet -- where the old list's append put it. A parked behaviour enabled again goes back with its T: into
/// this pass's remaining entries if the pass has not reached its place yet (the old pass would visit and start it there), else into the next pass.
/// The duplicates the old list kept (a behaviour enabled again before its first Start had an entry per enable) are kept the same way.
/// When two ticks leave no room between them, every tick in use is renumbered in order (only their order is ever compared).
///
/// SHEPHERD_K143_STARTS=0 = the old list (Lifecycle, unchanged). Mac only: SHEPHERD_K143_STARTS=test runs the model test (random enables, disables,
/// destroys and Start calls that do the same, against the old list's algorithm) and exits; =negctl / negadd / negunpark / negnewt break its rules (the
/// test must FAIL under each).</summary>
[ProfileOnly]
public sealed class K143Starts
{
    public static readonly string Mode = Environment.GetEnvironmentVariable("SHEPHERD_K143_STARTS")?.Trim() ?? "";
    /// <summary>The row: unset / anything but "0" = on.</summary>
    public static readonly bool On = Mode != "0";
#if !SHEPHERD_EBOOT
    /// <summary>Mac negative control (=negctl): a Start call's add of a later script order gets a tick above every other (the outside rule) -- the
    /// model test and a route whose Starts enable later-order behaviours must then differ from the old list.</summary>
    internal static readonly bool NegCtl = Mode == "negctl" || Mode.StartsWith("neg");
    /// <summary>The three rules broken one at a time (each must make the model test FAIL): negadd = an in-pass add gets a tick above every other;
    /// negunpark = a parked behaviour enabled again never rejoins the running pass; negnewt = it rejoins with a new tick (its old place lost).</summary>
    internal static readonly bool NegAdd = Mode is "negctl" or "negadd", NegUnpark = Mode is "negctl" or "negunpark", NegNewT = Mode == "negnewt";
#else
    internal const bool NegCtl = false, NegAdd = false, NegUnpark = false, NegNewT = false;
#endif
    readonly long Step = 1L << 32;      // between two outside adds
    readonly long SeqStep = 1L << 16;   // between two adds that follow each other inside one gap
    public K143Starts() { }
    /// <summary>(the model test: small steps, so that renumbering happens often)</summary>
    internal K143Starts(long step, long seqStep) { Step = step; SeqStep = seqStep; }

    // the next pass's entries that are not parked (in add order; sorted when the pass starts)
    NMono[] _lm = new NMono[64]; int[] _lk = new int[64]; long[] _lt = new long[64]; int _ln;
    // this pass's entries, sorted by (key, T); _cur = the one being visited
    NMono[] _sm = new NMono[64]; int[] _sk = new int[64]; long[] _st = new long[64]; int _sn, _cur = -1; bool _inPass;
    // parked entries: per key, sorted by T
    sealed class Park { public long[] T = new long[16]; public NMono[] M = new NMono[16]; public int N; }
    readonly Dictionary<int, Park> _park = new();
    // a behaviour's parked entries: the first one's T here, any more in _more (the old list's duplicates); its key is For(m).Order
    readonly Dictionary<NMono, long> _parkT = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<NMono, List<long>> _more = new(ReferenceEqualityComparer.Instance);
    readonly Dictionary<int, long> _passAdd = new();   // per key, the largest T an add got during this pass
    long _g;   // the largest T handed out
    int _parked;
    /// <summary>Counters for the profiler / the end line: entries visited by passes, parked, taken back, renumberings.</summary>
    public long Visited, ParkedTotal, Unparked, Renumbers, Passes;
    /// <summary>How often the in-pass rules ran: parked entries taken back into the running pass, adds during a pass of a later / the same script
    /// order (placed between ticks), of an earlier one (after all).</summary>
    public long UnparkedIntoPass, PassAddsBetween, PassAddsAfter;

    /// <summary>Entries the next pass would visit (the parked ones are not counted: a pass with none of the others starts nothing).</summary>
    public int Live => _ln;
    public int Parked => _parked;

    /// <summary>Lifecycle.Enable of a behaviour not yet started (the old PendingStart.Add): its parked entries (if any) go back, and one entry is added.</summary>
    public void Enable(NMono m, int key)
    {
        if (_parked > 0 && _parkT.TryGetValue(m, out long t0))
        {
            _parkT.Remove(m); Unpark(m, key, t0);
            if (_more.TryGetValue(m, out var ts)) { _more.Remove(m); foreach (var t in ts) Unpark(m, key, t); }
        }
        LiveAdd(m, key, NewT(key));
    }
    /// <summary>The destroy paths (the old PendingStart.Remove): every entry of m outside this pass's array goes (a destroyed behaviour's entries
    /// start nothing; the old list dropped the rest at its next visit).</summary>
    public void Removed(NMono m)
    {
        if (_parked > 0 && _parkT.TryGetValue(m, out long t0))
        {
            _parkT.Remove(m); int key = KeyOf(m); ParkRemove(key, t0);
            if (_more.TryGetValue(m, out var ts)) { _more.Remove(m); foreach (var t in ts) ParkRemove(key, t); }
        }
        for (int i = _ln - 1; i >= 0; i--)
            if (ReferenceEquals(_lm[i], m)) { _ln--; Array.Copy(_lm, i + 1, _lm, i, _ln - i); Array.Copy(_lk, i + 1, _lk, i, _ln - i); Array.Copy(_lt, i + 1, _lt, i, _ln - i); _lm[_ln] = null; }
    }
    /// <summary>The key of a parked behaviour (Lifecycle's script order); set by the owner.</summary>
    public Func<NMono, int> KeyOf;

    /// <summary>The pass begins: the live entries become this pass's array, sorted by (key, T).</summary>
    public void Begin()
    {
        Passes++;
        int n = _ln;
        if (_sm.Length < n) { int c = Math.Max(n, _sm.Length * 2); _sm = new NMono[c]; _sk = new int[c]; _st = new long[c]; }
        Array.Copy(_lm, _sm, n); Array.Copy(_lk, _sk, n); Array.Copy(_lt, _st, n);
        Array.Clear(_lm, 0, n); _ln = 0; _sn = n;
        SortPass();
        _cur = -1; _inPass = true; _passAdd.Clear();
    }
    /// <summary>The next behaviour to start, in the old pass's order (entries that wait disabled are parked on the way); false at the end.</summary>
    public bool Next(out NMono m)
    {
        while (++_cur < _sn)
        {
            var x = _sm[_cur]; Visited++;
            if (x.Destroyed || x.Started || !x.IsEnabledCalled) { if (!x.Started && !x.Destroyed) ParkAdd(x, _sk[_cur], _st[_cur]); continue; }
            m = x; return true;
        }
        m = null; return false;
    }
    /// <summary>The pass ends (also after an exception: the rest of the array is dropped as the old pass's buffer was cleared).</summary>
    public void End()
    {
        // (an exception escaping a Start call ends the pass early in the old code too: its finally cleared the copy and the entries not yet
        //  visited were lost from the list -- the same here)
        Array.Clear(_sm, 0, _sn); _sn = 0; _cur = -1; _inPass = false; _passAdd.Clear();
    }

    // ---------- ticks ----------
    long NewT(int kx)
    {
        if (!_inPass || NegAdd) return _g += Step;   // outside a pass: after every entry (the old list's append)
        int ky = _sk[_cur]; long ty = _st[_cur];
        if (kx < ky) { PassAddsAfter++; return PassAdd(kx, _g += Step); }   // its order was visited already: after all of it
        for (int tries = 0; ; tries++)
        {
            ky = _sk[_cur]; ty = _st[_cur];
            bool hasLb = _passAdd.TryGetValue(kx, out long lb);
            if (kx == ky && (!hasLb || ty > lb)) { lb = ty; hasLb = true; }
            long ub = long.MaxValue;
            int j = FirstKeyFrom(kx, _cur + 1); if (j < _sn && _sk[j] == kx) ub = _st[j];
            if (_park.TryGetValue(kx, out var p) && p.N > 0)
            {
                int s = kx == ky ? Succ(p, ty) : 0;
                if (s < p.N && p.T[s] < ub) ub = p.T[s];
            }
            if (ub == long.MaxValue) { PassAddsAfter++; return PassAdd(kx, _g += Step); }   // nothing of its order after this point
            if (!hasLb) lb = ub - 2 * SeqStep;   // nothing of its order before it in the list: anything below the first unvisited one
            if (ub - lb >= 2) { PassAddsBetween++; return PassAdd(kx, lb + Math.Min((ub - lb) / 2, SeqStep)); }
            if (tries > 0) { Fault("no room after renumbering"); return _g += Step; }
            Renumber();
        }
    }
    long PassAdd(int k, long t) { if (!_passAdd.TryGetValue(k, out long o) || t > o) _passAdd[k] = t; return t; }
    /// <summary>The first index in [from, _sn) whose key is &gt;= k (the pass array is sorted by key).</summary>
    int FirstKeyFrom(int k, int from)
    {
        int lo = from, hi = _sn;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (_sk[mid] < k) lo = mid + 1; else hi = mid; }
        return lo;
    }
    /// <summary>The first parked index whose T is &gt; t.</summary>
    static int Succ(Park p, long t)
    {
        int lo = 0, hi = p.N;
        while (lo < hi) { int mid = (lo + hi) >> 1; if (p.T[mid] <= t) lo = mid + 1; else hi = mid; }
        return lo;
    }
    void LiveAdd(NMono m, int key, long t)
    {
        if (_ln == _lm.Length) { int c = _lm.Length * 2; Array.Resize(ref _lm, c); Array.Resize(ref _lk, c); Array.Resize(ref _lt, c); }
        _lm[_ln] = m; _lk[_ln] = key; _lt[_ln] = t; _ln++;
    }
    /// <summary>A parked entry of m goes back: into this pass's remaining entries when the pass has not reached its place (key, t), else to the next pass.</summary>
    void Unpark(NMono m, int key, long t)
    {
        ParkRemove(key, t); Unparked++;
        if (NegNewT) t = _g += Step;
        if (_inPass && !NegUnpark && (key > _sk[_cur] || key == _sk[_cur] && t > _st[_cur]))
        {
            // its sorted place among the entries not visited yet
            int i = FirstKeyFrom(key, _cur + 1);
            while (i < _sn && _sk[i] == key && _st[i] < t) i++;
            if (_sn == _sm.Length) { int c = _sm.Length * 2; Array.Resize(ref _sm, c); Array.Resize(ref _sk, c); Array.Resize(ref _st, c); }
            Array.Copy(_sm, i, _sm, i + 1, _sn - i); Array.Copy(_sk, i, _sk, i + 1, _sn - i); Array.Copy(_st, i, _st, i + 1, _sn - i);
            _sm[i] = m; _sk[i] = key; _st[i] = t; _sn++; UnparkedIntoPass++;
        }
        else LiveAdd(m, key, t);
    }
    void ParkAdd(NMono m, int key, long t)
    {
        if (!_park.TryGetValue(key, out var p)) _park[key] = p = new Park();
        int i = Succ(p, t);
        if (p.N == p.T.Length) { int c = p.T.Length * 2; Array.Resize(ref p.T, c); Array.Resize(ref p.M, c); }
        Array.Copy(p.T, i, p.T, i + 1, p.N - i); Array.Copy(p.M, i, p.M, i + 1, p.N - i);
        p.T[i] = t; p.M[i] = m; p.N++; _parked++; ParkedTotal++;
        if (!_parkT.TryAdd(m, t)) { if (!_more.TryGetValue(m, out var ts)) _more[m] = ts = new List<long>(2); ts.Add(t); }
    }
    void ParkRemove(int key, long t)
    {
        var p = _park[key]; int i = Succ(p, t) - 1;   // (T is unique: the entry with exactly t)
        if (i < 0 || p.T[i] != t) { Fault("a parked entry is missing"); return; }
        p.N--; Array.Copy(p.T, i + 1, p.T, i, p.N - i); Array.Copy(p.M, i + 1, p.M, i, p.N - i); p.M[p.N] = null; _parked--;
    }

    /// <summary>An impossible state (a bug of this row): the model test throws; a run logs it once (FAIL line: report it) and goes on.</summary>
    internal bool Strict;
    int _faults;
    void Fault(string what)
    {
        if (Strict) throw new InvalidOperationException("K143Starts: " + what);
        if (_faults++ == 0) Log.Warn($"FAIL [k143] the Start pass's queue: {what} -- report it (SHEPHERD_K143_STARTS=0 = the old list)");
    }

    /// <summary>The pass array sorted by (key, T): an insertion sort over the add order (the live entries come mostly in key order), a merge sort
    /// past a budget. T is unique, so the order is the one total order of the pairs.</summary>
    void SortPass()
    {
        int n = _sn; long moves = 0, budget = 8L * n + 4096;
        for (int i = 1; i < n; i++)
        {
            int k = _sk[i]; long t = _st[i];
            if (Less(_sk[i - 1], _st[i - 1], k, t)) continue;
            var x = _sm[i]; int j = i - 1;
            while (j >= 0 && Less(k, t, _sk[j], _st[j])) { _sk[j + 1] = _sk[j]; _st[j + 1] = _st[j]; _sm[j + 1] = _sm[j]; j--; }
            _sk[j + 1] = k; _st[j + 1] = t; _sm[j + 1] = x;
            if ((moves += i - 1 - j) > budget) { MergeSort(n); return; }
        }
    }
    static bool Less(int ka, long ta, int kb, long tb) => ka < kb || ka == kb && ta < tb;
    void MergeSort(int n)
    {
        var bm = new NMono[n]; var bk = new int[n]; var bt = new long[n];
        for (int w = 1; w < n; w *= 2)
        {
            for (int lo = 0; lo < n; lo += 2 * w)
            {
                int mid = Math.Min(lo + w, n), hi = Math.Min(lo + 2 * w, n), i = lo, j = mid, o = lo;
                while (i < mid && j < hi) { if (Less(_sk[j], _st[j], _sk[i], _st[i])) { bm[o] = _sm[j]; bk[o] = _sk[j]; bt[o++] = _st[j++]; } else { bm[o] = _sm[i]; bk[o] = _sk[i]; bt[o++] = _st[i++]; } }
                while (i < mid) { bm[o] = _sm[i]; bk[o] = _sk[i]; bt[o++] = _st[i++]; }
                while (j < hi) { bm[o] = _sm[j]; bk[o] = _sk[j]; bt[o++] = _st[j++]; }
            }
            Array.Copy(bm, _sm, n); Array.Copy(bk, _sk, n); Array.Copy(bt, _st, n);
        }
    }

    /// <summary>Every tick in use renumbered, per key, in its order (their relative order within a key is all that is ever compared).</summary>
    void Renumber()
    {
        Renumbers++;
        var byKey = new Dictionary<int, List<long>>();
        void Note(int k, long t) { if (!byKey.TryGetValue(k, out var l)) byKey[k] = l = new List<long>(); l.Add(t); }
        for (int i = 0; i < _ln; i++) Note(_lk[i], _lt[i]);
        for (int i = 0; i < _sn; i++) Note(_sk[i], _st[i]);
        foreach (var (k, p) in _park) for (int i = 0; i < p.N; i++) Note(k, p.T[i]);
        foreach (var (k, t) in _passAdd) Note(k, t);
        var map = new Dictionary<int, long[]>(); long g = 0;
        foreach (var (k, l) in byKey)
        {
            l.Sort(); int u = 0;
            for (int i = 0; i < l.Count; i++) if (i == 0 || l[i] != l[u - 1]) l[u++] = l[i];
            var a = new long[u]; for (int i = 0; i < u; i++) a[i] = l[i];
            map[k] = a; g = Math.Max(g, (u + 1) * Step);
        }
        long Map(int k, long t) => (Array.BinarySearch(map[k], t) + 1) * Step;
        for (int i = 0; i < _ln; i++) _lt[i] = Map(_lk[i], _lt[i]);
        for (int i = 0; i < _sn; i++) _st[i] = Map(_sk[i], _st[i]);
        foreach (var (k, p) in _park) for (int i = 0; i < p.N; i++) p.T[i] = Map(k, p.T[i]);
        foreach (var k in _passAdd.Keys.ToArray()) _passAdd[k] = Map(k, _passAdd[k]);
        foreach (var m in _parkT.Keys.ToArray()) _parkT[m] = Map(KeyOf(m), _parkT[m]);
        foreach (var (m, ts) in _more) { int k = KeyOf(m); for (int i = 0; i < ts.Count; i++) ts[i] = Map(k, ts[i]); }
        _g = g;
    }
}
