// Kit 15 studies (ledger rows "Parallelism census" and "Speculation study"): the recording harness. MAC ONLY, a test tool: this assembly is
// never built into an eboot and no app references it. An instrumented COPY of the game's script assembly (vita/tools/k15spec/Tool, `instr`;
// owner-local, never in git) calls these hooks; the engine is not changed, the hooks only read, and the Update / LateUpdate / FixedUpdate
// bodies the engine skips as empty are left unwrapped so it still skips them (Tool/Instr.cs; verify round) -- so the game makes the calls and
// computes the values it always does (the gates: the stream and physics hashes of an instrumented run equal the plain run's; engine.log's
// "empty messages skipped" and the skeleton join's "callbacks checked" equal the plain run's).
//
// A "unit" = one script call the engine makes into the game's code (depth 0 -> 1): an Update / LateUpdate / FixedUpdate, a coroutine step, a
// lifecycle message, a physics callback, a tween / event callback. Per unit, inside the recording windows (SHEPHERD_K15_SPEC_WIN, in
// UnityEngine.Time.frameCount frames), the recorder keeps
//   - every shared location read before the unit wrote it (an INPUT) and every location written: (object, field) for the game's own class
//     fields, a static field, an array (whole), an engine / library object (whole: one key per object), and a few global keys (the physics world,
//     the scene structure, time, input, a library type's statics);
//   - its order-sensitive acts by kind (random draws, spawn / destroy / SetActive / SetParent / enabled / AddComponent, coroutine starts and
//     stops, Invoke, messages, UnityEvents, delegate calls, audio commands, tween commands, physics queries, logs, wall-clock / playhead reads;
//     a new engine object or a copy getter's copy counts as a spawn: Tool/Shared.cs), its allocations;
//   - how many recorded reads / writes it made in all (the tracking a speculative run would pay for);
//   - its wall time (only meaningful in the `time` variant, where nothing but the unit entries is instrumented).
// One binary record per unit -> <SHEPHERD_K15_SPEC_OUT>/win-<from>-<to>.bin; names -> types.tsv. Replayed offline by `Tool replay`.
//
// INERT BY CONSTRUCTION: the recorder never makes the runtime hand out an identity hash code (they come from a per-thread sequence: one
// extra call shifts every later one, and reference-keyed sets of the game could then iterate in another order). So: objects are numbered by
// ADDRESS (a table rebuilt from weak GC handles after every collection), types by their handle value, no reflection and no expression
// compiling (UnityEngine is referenced at build time), no file is opened before the process ends (records are kept in memory chunks),
// names are read at the end. What it cannot hide is its own run time, and on the kit 15 route (to f20500) the wall time changes what the
// game does in one place (a plain run slowed ~14x is identical to f18720): the dungeon's build (BiomeGenerator.GenerateRoutine yields whenever a whole millisecond of its Stopwatch has passed, from frame 18721),
// so a run slow enough there -- recorded or plain: a plain run slowed ~14x does the same, frame for frame -- builds the dungeon over other
// frames than a fast one (vita/notes/kit15-studies.md section 1). Gate a recording of that stretch against the plain run's hash.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace K15Spec
{
    public static class Rec
    {
        // ---- act kinds (keep in step with Tool/Shared.cs) ----
        public const int A_RNG = 0, A_SPAWN = 1, A_DESTROY = 2, A_SETACTIVE = 3, A_SETPARENT = 4, A_ENABLE = 5, A_ADDCOMP = 6, A_CORO_START = 7, A_CORO_STOP = 8,
            A_INVOKE = 9, A_MESSAGE = 10, A_EVENT = 11, A_DELEGATE = 12, A_AUDIO = 13, A_TWEEN = 14, A_PHYSQ = 15, A_LOG = 16, A_ALLOC = 17, A_UNKRECV = 18,
            A_TIMESET = 19, A_STATICW = 20, A_FIND = 21, A_LOCK = 22, A_WALL = 23, A_N = 24;
        // ---- key space: (object id << 24) | field. object ids 0..15 are reserved ----
        const long O_STATIC = 0, O_GLOBAL = 1, O_LIBTYPE = 2;
        public const int G_PHYS = 1, G_RNG = 2, G_STRUCT = 3, G_AUDIO = 4, G_TIME = 7, G_INPUT = 8;
        const int F_WHOLE = 0xFFFFFE, F_STRUCT = 0xFFFFFC, F_LIVE = 0xFFFFFD;
        static ulong K(long o, int f) => ((ulong)o << 24) | (uint)(f & 0xFFFFFF);

        static readonly int MainTid = Environment.CurrentManagedThreadId;   // the type is first touched by the first instrumented call: the engine's main thread (checked: 'other-thread calls' in the summary)
        static int _depth; static bool _on, _unitOpen; static long _otherThread;
        static readonly string Out = Environment.GetEnvironmentVariable("SHEPHERD_K15_SPEC_OUT");
        static readonly bool Timing = Environment.GetEnvironmentVariable("SHEPHERD_K15_SPEC_MODE") == "time";
        static readonly List<(int a, int b)> Wins = ParseWins(Environment.GetEnvironmentVariable("SHEPHERD_K15_SPEC_WIN"));
        // object numbers: by address, valid until the next collection (then rebuilt from the weak handles)
        static readonly Dictionary<IntPtr, int> AddrIx = new Dictionary<IntPtr, int>(1 << 16); static readonly List<GCHandle> Handles = new List<GCHandle>(1 << 16);
        static readonly List<int> TypeOfId = new List<int>(1 << 16); static int _gcEpoch = -1; static long _rebuilds;
        static readonly Dictionary<IntPtr, int> TypeIds = new Dictionary<IntPtr, int>(); static readonly List<Type> Types = new List<Type>();
        // the time variant: the wrapped methods called inside a unit (probe methods), by (unit entry, method): calls, inclusive ticks
        static readonly Dictionary<long, (long calls, long ticks)> Nested = new Dictionary<long, (long, long)>(); static readonly long[] NStack = new long[256]; static int _nsp;
        static int _frame = -1, _win = -1; static Chunks _w; static readonly List<(string name, Chunks data)> Files = new List<(string, Chunks)>(); static long _units, _unitsRec, _orphan, _frames;
        // the copy getters (Renderer.material / .materials, MeshFilter.mesh): what each receiver returned last (object numbers)
        static readonly Dictionary<long, long> LastCopy = new Dictionary<long, long>(); static long _cgCalls, _cgMade, _cgFirst;
        // the open unit
        static int _uMid, _uType; static long _uOwner, _uT0; static int _uSeq, _uR, _uW;
        static readonly Dictionary<ulong, byte> Set = new Dictionary<ulong, byte>(1024);
        static readonly int[] Acts = new int[A_N];
        static readonly List<(int frame, int units, double ms)> Index = new List<(int, int, double)>(1 << 15);
        static int _ixFrame = -1, _ixUnits; static long _ixT0;

        /// <summary>The records of one window, kept in memory until the process ends (no file work while the game runs).</summary>
        sealed class Chunks
        {
            const int Size = 4 << 20; public readonly List<byte[]> Full = new List<byte[]>(); byte[] _cur = new byte[Size]; int _n;
            void Room(int k) { if (_n + k > Size) { var c = new byte[_n]; Buffer.BlockCopy(_cur, 0, c, 0, _n); Full.Add(c); _n = 0; } }
            public void I32(int v) { Room(4); _cur[_n] = (byte)v; _cur[_n + 1] = (byte)(v >> 8); _cur[_n + 2] = (byte)(v >> 16); _cur[_n + 3] = (byte)(v >> 24); _n += 4; }
            public void U16(ushort v) { Room(2); _cur[_n] = (byte)v; _cur[_n + 1] = (byte)(v >> 8); _n += 2; }
            public void U8(byte v) { Room(1); _cur[_n++] = v; }
            public void I64(long v) { I32((int)v); I32((int)(v >> 32)); }
            public void WriteTo(Stream s) { foreach (var c in Full) s.Write(c, 0, c.Length); s.Write(_cur, 0, _n); }
        }

        static Rec()
        {
            if (Out == null) return;
            AppDomain.CurrentDomain.ProcessExit += (s, e) => Close();
        }
        static List<(int, int)> ParseWins(string s)
        {
            var l = new List<(int, int)>(); if (string.IsNullOrEmpty(s)) return l;
            foreach (var p in s.Split(',')) { var q = p.Split('-'); if (q.Length == 2 && int.TryParse(q[0], out var a) && int.TryParse(q[1], out var b)) l.Add((a, b)); }
            return l;
        }
        static int TypeId(Type t)
        {
            var h = t.TypeHandle.Value;
            if (!TypeIds.TryGetValue(h, out var id)) { id = Types.Count; TypeIds[h] = id; Types.Add(t); }
            return id;
        }
        static void Rebuild(int epoch)
        {
            AddrIx.Clear(); _rebuilds++;
            for (int i = 0; i < Handles.Count; i++)
            {
                var h = Handles[i]; if (!h.IsAllocated) continue;
                object t = h.Target; if (t == null) { h.Free(); Handles[i] = default; continue; }
                AddrIx[Unsafe.As<object, IntPtr>(ref t)] = i;
            }
            _gcEpoch = epoch;
        }
        /// <summary>The object's number (16 + its index) and its type number. No identity hash is asked for.</summary>
        static long IdOf(object o, out int type)
        {
            while (true)
            {
                int c0 = GC.CollectionCount(0);
                if (c0 != _gcEpoch) Rebuild(c0);
                IntPtr a = Unsafe.As<object, IntPtr>(ref o);
                if (!AddrIx.TryGetValue(a, out int ix))
                {
                    if (GC.CollectionCount(0) != c0) continue;   // (the table may have been stale for this lookup: look again before giving a new number)
                    ix = Handles.Count; Handles.Add(GCHandle.Alloc(o, GCHandleType.Weak)); TypeOfId.Add(TypeId(o.GetType())); AddrIx[a] = ix;
                }
                if (GC.CollectionCount(0) == c0) { type = TypeOfId[ix]; return ix + 16; }
            }
        }
        static long IdOf(object o) => IdOf(o, out _);

        // ---- unit boundaries ----
        public static void Enter(int mid, object self)
        {
            if (Environment.CurrentManagedThreadId != MainTid) { _otherThread++; return; }
            if (_depth++ != 0) { if (Timing && _unitOpen && _nsp < 127) { NStack[2 * _nsp] = mid; NStack[2 * _nsp + 1] = Stopwatch.GetTimestamp(); _nsp++; } return; }
            if (Out == null) return;
            int f = UnityEngine.Time.frameCount;
            if (f != _frame) NewFrame(f);
            _units++; _ixUnits++;
            if (!_on) return;
            _unitOpen = true; _uMid = mid; _uSeq++;
            if (self != null) { _uOwner = IdOf(self, out _uType); } else { _uOwner = 0; _uType = -1; }
            Set.Clear(); Array.Clear(Acts, 0, A_N); _uR = _uW = 0;
            _uT0 = Stopwatch.GetTimestamp();
        }
        public static void Exit()
        {
            if (Environment.CurrentManagedThreadId != MainTid) return;
            if (--_depth != 0)
            {
                if (_depth < 0) _depth = 0;
                else if (Timing && _unitOpen && _nsp > 0 && _depth <= 127) { _nsp--; long k = ((long)_uMid << 32) | (uint)NStack[2 * _nsp]; Nested.TryGetValue(k, out var v); Nested[k] = (v.calls + 1, v.ticks + Stopwatch.GetTimestamp() - NStack[2 * _nsp + 1]); }
                return;
            }
            _nsp = 0;
            if (!_unitOpen) return;
            long t1 = Stopwatch.GetTimestamp(); _unitOpen = false; _unitsRec++;
            var w = _w; w.I32(_frame); w.I32(_uSeq); w.I32(_uMid); w.I32(_uType); w.I64(_uOwner); w.I64(t1 - _uT0);
            for (int i = 0; i < A_N; i++) w.U16((ushort)Math.Min(Acts[i], 65535));
            w.I32(_uR); w.I32(_uW); w.I32(Set.Count);
            foreach (var kv in Set) { w.I64((long)kv.Key); w.U8(kv.Value); }
        }
        static void NewFrame(int f)
        {
            long t = Stopwatch.GetTimestamp();
            if (_ixFrame >= 0) Index.Add((_ixFrame, _ixUnits, (t - _ixT0) * 1000.0 / Stopwatch.Frequency));
            _ixT0 = t; _ixFrame = f; _ixUnits = 0; _frame = f; _frames++; _uSeq = 0;
            int win = -1; for (int i = 0; i < Wins.Count; i++) if (f >= Wins[i].a && f <= Wins[i].b) win = i;
            if (win != _win)
            {
                _w = null; _win = win;
                if (win >= 0) { _w = new Chunks(); Files.Add(($"win-{Wins[win].a}-{Wins[win].b}.bin", _w)); _w.I32(0x4B313553); _w.I64(Stopwatch.Frequency); _w.I32(Timing ? 1 : 0); }
            }
            _on = win >= 0;
        }
        static void Close()
        {
            try
            {
                Directory.CreateDirectory(Out);
                foreach (var (name, data) in Files) using (var fs = File.Create(Path.Combine(Out, name))) data.WriteTo(fs);
                using (var ix = new StreamWriter(Path.Combine(Out, "index.tsv"))) { ix.WriteLine("# frame\tunits\tms from this frame's first unit to the next frame's (wall)"); foreach (var r in Index) ix.WriteLine($"{r.frame}\t{r.units}\t{r.ms:F3}"); }
                using (var t = new StreamWriter(Path.Combine(Out, "types.tsv"))) for (int i = 0; i < Types.Count; i++) t.WriteLine(i + "\t" + (Types[i].FullName ?? Types[i].Name));
                using (var b = new BinaryWriter(File.Create(Path.Combine(Out, "objtypes.bin")))) foreach (var t in TypeOfId) b.Write(t);
                if (Timing) using (var t = new StreamWriter(Path.Combine(Out, "nested.tsv"))) foreach (var kv in Nested) t.WriteLine($"{kv.Key >> 32}\t{(int)kv.Key}\t{kv.Value.calls}\t{kv.Value.ticks * 1000.0 / Stopwatch.Frequency:F3}");
                File.WriteAllText(Path.Combine(Out, "summary.txt"), $"frames {_frames}\nunits {_units}\nunits recorded {_unitsRec}\ncopy getters in the windows {_cgCalls} calls, {_cgMade} counted as a copy made ({_cgFirst} of them the first call seen from that receiver)\nhooks outside any unit (orphans) {_orphan}\ncalls on other threads {_otherThread}\nobjects numbered {Handles.Count}\naddress table rebuilds (collections seen) {_rebuilds}\nmode {(Timing ? "time" : "rw")}\n");
            }
            catch (Exception e) { Console.Error.WriteLine("[k15spec] close: " + e); }
        }

        // ---- accesses ----
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        static bool Live() { if (!_on) return false; if (Environment.CurrentManagedThreadId != MainTid) return false; if (!_unitOpen) { _orphan++; return false; } return true; }
        static void Rd(ulong k) { _uR++; if (!Set.ContainsKey(k)) Set[k] = 1; }
        static void Wr(ulong k) { _uW++; Set.TryGetValue(k, out var v); Set[k] = (byte)(v | 2); }
        /// <summary>A read of a class field of the game's (the object, the field's number).</summary>
        public static void R(object o, int f) { if (!Live() || o == null) return; Rd(K(IdOf(o), f)); }
        public static void W(object o, int f) { if (!Live() || o == null) return; Wr(K(IdOf(o), f)); }
        /// <summary>A write whose object could not be captured (the field's number alone: it clashes with every object's field).</summary>
        public static void WU(int f) { if (!Live()) return; Wr(K(O_STATIC, f)); Acts[A_UNKRECV]++; }
        public static void RS(int f) { if (!Live()) return; Rd(K(O_STATIC, f)); }
        public static void WS(int f) { if (!Live()) return; Wr(K(O_STATIC, f)); }
        /// <summary>An array read / write (the whole array is one location).</summary>
        public static void RA(object a) { if (!Live() || a == null) return; Rd(K(IdOf(a), F_WHOLE)); }
        public static void WA(object a) { if (!Live() || a == null) return; Wr(K(IdOf(a), F_WHOLE)); }
        /// <summary>A call into an engine / library object: the whole object read / written.</summary>
        public static void XR(object o) { if (!Live() || o == null) return; Rd(K(IdOf(o), F_WHOLE)); }
        public static void XW(object o) { if (!Live() || o == null) return; Wr(K(IdOf(o), F_WHOLE)); }
        /// <summary>An engine object's place in the scene (its components, its active / enabled state, its name) read / changed; its being alive read.</summary>
        public static void SR(object o) { if (!Live() || o == null) return; Rd(K(IdOf(o), F_STRUCT)); }
        public static void SW(object o) { if (!Live() || o == null) return; Wr(K(IdOf(o), F_STRUCT)); }
        public static void LV(object o) { if (!Live() || o == null) return; Rd(K(IdOf(o), F_LIVE)); }
        /// <summary>A world-space read of a transform: it and every ancestor.</summary>
        public static void TR(object t)
        {
            if (!Live() || t == null) return;
            Rd(K(IdOf(t), F_WHOLE));
            var tr = t as UnityEngine.Transform; if (tr is null) return;
            try { for (int i = 0; i < 64; i++) { tr = tr.parent; if (tr is null) break; Rd(K(IdOf(tr), F_WHOLE)); } } catch (Exception) { }   // (the parent getter is engine code: none of it is recorded)
        }
        /// <summary>A global key read / written (G_*), or a library type's statics (type number from the tool).</summary>
        public static void GR(int g) { if (!Live()) return; Rd(K(O_GLOBAL, g)); }
        public static void GW(int g) { if (!Live()) return; Wr(K(O_GLOBAL, g)); }
        public static void LR(int t) { if (!Live()) return; Rd(K(O_LIBTYPE, t)); }
        public static void LW(int t) { if (!Live()) return; Wr(K(O_LIBTYPE, t)); Acts[A_STATICW]++; }
        /// <summary>An order-sensitive act (A_*).</summary>
        public static void Act(int a) { if (!Live()) return; Acts[a]++; }
        public static void Alloc() { if (!_on) return; if (Environment.CurrentManagedThreadId != MainTid || !_unitOpen) return; Acts[A_ALLOC]++; }
        /// <summary>After a copy getter (Renderer.material / .materials, MeshFilter.mesh; verify round, finding 5): the engine makes the receiver
        /// its own copy on the first use (an engine object: the next instance id), later calls return that copy. A result this receiver has not
        /// returned before is counted as a copy made -- a spawn, and a write of the receiver; the first call seen from a receiver counts too
        /// (its copy may be older than the recording: conservative). An array result (.materials) is judged by its first element.</summary>
        public static void CG(object result, object receiver)
        {
            if (!Live() || receiver == null) return;
            object r = result is object[] oa ? (oa.Length > 0 ? oa[0] : null) : result; if (r == null) return;
            _cgCalls++; long rid = IdOf(receiver), mid = IdOf(r);
            bool seen = LastCopy.TryGetValue(rid, out var prev);
            if (seen && prev == mid) return;
            LastCopy[rid] = mid; _cgMade++; if (!seen) _cgFirst++;
            Acts[A_SPAWN]++; Wr(K(rid, F_WHOLE));
        }
    }
}
