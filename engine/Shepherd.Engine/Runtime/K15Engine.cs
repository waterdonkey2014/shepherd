using System.Reflection;
using System.Runtime.CompilerServices;

namespace Shepherd.Engine.Runtime;

/// <summary>Kit 15, track engine (vita/notes/kit15-engine.md): the engine rows' switches, read once at start from the environment (the app's
/// env file on the Vita). <c>SHEPHERD_K15_ENGINE=0</c> turns every engine row of this track off (= kit 14.4); each row also has its own switch.
/// (ProfileOnly: switch names and log text only -- the V3 diet's literal scan skips it.)
/// <list type="bullet">
/// <item><c>SHEPHERD_K15_CHURN</c> (default on; <c>=0</c> = kit 14.4): "No per-frame memory churn in the engine" -- the engine's own
/// allocations in its answers to the game's per-frame calls, each replaced by the same answer without a new object (section 4 of the note):
/// a MaterialPropertyBlock's / AnimationCurve's native handle read without a box (<see cref="HandleField"/>: the field read at the runtime's
/// own offset, not FieldInfo.GetValue); a renderer's property block copy kept when the block set again holds exactly the same entries (the same
/// keys, each value the same reference or a box of the same type with the same bits); an AnimationCurve's keys sorted without LINQ (the same
/// stable order: float.CompareTo, ties in their given order) and kept when the sorted keys are bit-identical to the stored ones;
/// Canvas.renderMode, Screen.fullScreenMode and Canvas.renderingDisplaySize answered with one shared box per value (the rewritten stub unboxes
/// at once: Runtime/Boxes.cs's rule); GetComponents(Type, list) on one object filled straight into the caller's list (the same components in
/// the same order). What the game sees and computes is unchanged by construction; the counters below say how often each path ran.
/// <c>=negctl</c> (TEST ONLY, the identity gates' negative control): a property block set again with the same keys keeps the old copy even
/// when a value differs -- the records must then differ.</item>
/// </list></summary>
[ProfileOnly]
public static class K15Engine
{
    static string Env(string k) => Environment.GetEnvironmentVariable(k);
    public static readonly bool Track = Env("SHEPHERD_K15_ENGINE") != "0";
    /// <summary>"No per-frame memory churn in the engine" (class comment).</summary>
    public static readonly bool Churn = Track && Env("SHEPHERD_K15_CHURN") != "0";
    /// <summary>SHEPHERD_K15_CHURN=negctl: the seeded fault of the negative control (test only).</summary>
    public static readonly bool NegCtl = Churn && Env("SHEPHERD_K15_CHURN") == "negctl";

    // counters (main thread mostly; Interlocked where an icall may come from another thread)
    public static long MpbKept, MpbCopied, CurveKept, CurveSorted, SharedBoxes, CompsFilled;

    public static string Describe() =>
        "[k15] engine track: " + (!Track ? "OFF (SHEPHERD_K15_ENGINE=0: kit 14.4's engine paths)" :
        "per-frame churn cut " + (Churn ? "ON (SHEPHERD_K15_CHURN=0 = kit 14.4)" : "off (SHEPHERD_K15_CHURN=0)") + (NegCtl ? " -- NEGATIVE CONTROL (a block's changed values kept stale)" : ""));

    public static string Summary() => !Churn ? null :
        "[k15] churn: property blocks kept " + Interlocked.Read(ref MpbKept) + " / copied " + Interlocked.Read(ref MpbCopied) +
        ", curve keys kept " + Interlocked.Read(ref CurveKept) + " / sorted into a new array " + Interlocked.Read(ref CurveSorted) +
        ", shared boxes " + Interlocked.Read(ref SharedBoxes) + ", component lists filled in place " + Interlocked.Read(ref CompsFilled) +
        ", handle offsets (property block / curve; -1 reflection, -3 accessor) " + MpbHandle.Off + " / " + CurveHandle.Off;

    // ---------------------------------------------------------------- the native handle without a box
    /// <summary>A Unity object's private native handle field (<c>IntPtr m_Ptr</c>) read without FieldInfo.GetValue's box. On Mono (the Vita) the
    /// field is read at the runtime's own offset for it (RuntimeFieldInfo.GetFieldOffset, the offset Runtime/FieldCopy.cs's clone copy uses),
    /// through Unsafe intrinsics the AOT compiler expands inline -- no call the AOT images leave out (an UnsafeAccessor extern is one: this
    /// toolchain never precompiles it, so each call would enter the JIT or the interpreter). The offset is taken once per field and accepted
    /// only when the field is an IntPtr and its first non-zero value read both ways agrees; otherwise the field is read through reflection, as
    /// kit 14.4 did. On CoreCLR (the Mac: no GetFieldOffset) TryRead says no and the caller reads it with its UnsafeAccessor.</summary>
    public sealed class HandleField
    {
        sealed class Raw { public byte B; }
        readonly FieldInfo _f;
        volatile int _off = -2;   // >= 0: the field's offset; -2 not taken yet; -1 by reflection; -3 the caller's accessor (CoreCLR)
        static readonly bool MonoOffsets = typeof(FieldInfo).Assembly.GetType("System.Reflection.RuntimeFieldInfo")?.GetMethod("GetFieldOffset", BindingFlags.Instance | BindingFlags.NonPublic, null, Type.EmptyTypes, null) != null;
        public HandleField(Type t) { _f = t.GetField("m_Ptr", BindingFlags.Instance | BindingFlags.NonPublic); }
        public bool TryRead(object o, out IntPtr p)
        {
            int off = _off;
            if (off >= 0) { p = Unsafe.As<byte, IntPtr>(ref Unsafe.Add(ref Unsafe.As<Raw>(o).B, off)); return true; }
            if (off == -3) { p = IntPtr.Zero; return false; }
            p = (IntPtr)_f.GetValue(o);
            if (off == -2 && p != IntPtr.Zero)   // (not decided on a zero handle: the next call measures)
            {
                int m = _f.FieldType == typeof(IntPtr) ? FieldCopy.Offset(_f) : -1;
                _off = m >= 0 ? (Unsafe.As<byte, IntPtr>(ref Unsafe.Add(ref Unsafe.As<Raw>(o).B, m)) == p ? m : -1) : MonoOffsets ? -1 : -3;
            }
            return true;
        }
        /// <summary>For the end line: the offset, or -1 (reflection), -2 (never read), -3 (the caller's accessor: CoreCLR).</summary>
        public int Off => _off;
    }
    public static readonly HandleField MpbHandle = new(typeof(UnityEngine.MaterialPropertyBlock)), CurveHandle = new(typeof(UnityEngine.AnimationCurve));

    // ---------------------------------------------------------------- shared answers
    static readonly object[] RenderModeBox = { UnityEngine.RenderMode.ScreenSpaceOverlay, UnityEngine.RenderMode.ScreenSpaceCamera, UnityEngine.RenderMode.WorldSpace };
    /// <summary>A RenderMode answer as one shared box per value (the same value; an unknown value keeps its own box; an answer that already is
    /// the shared box is not counted again).</summary>
    public static object Box(object v)
    {
        if (v is UnityEngine.RenderMode m && (uint)m < (uint)RenderModeBox.Length)
        {
            var b = RenderModeBox[(int)m];
            if (!ReferenceEquals(v, b)) Interlocked.Increment(ref SharedBoxes);
            return b;
        }
        return v;
    }
    public static object Box(UnityEngine.RenderMode m)
    {
        if ((uint)m < (uint)RenderModeBox.Length) { Interlocked.Increment(ref SharedBoxes); return RenderModeBox[(int)m]; }
        return m;
    }
    static readonly object[] FsmBox = { UnityEngine.FullScreenMode.ExclusiveFullScreen, UnityEngine.FullScreenMode.FullScreenWindow, UnityEngine.FullScreenMode.MaximizedWindow, UnityEngine.FullScreenMode.Windowed };
    public static object Box(UnityEngine.FullScreenMode m)
    {
        if ((uint)m < (uint)FsmBox.Length) { Interlocked.Increment(ref SharedBoxes); return FsmBox[(int)m]; }
        return m;
    }
    sealed class V2Box { public readonly int X, Y; public readonly object Box; public V2Box(int x, int y, object b) { X = x; Y = y; Box = b; } }
    static V2Box _v2;   // (immutable: a reader on another thread sees a whole pair or the one before)
    /// <summary>A Vector2 answer (an out value the stub reads back at once) as one shared box while the value stays the same, bit for bit.</summary>
    public static object Box(UnityEngine.Vector2 v)
    {
        int x = BitConverter.SingleToInt32Bits(v.x), y = BitConverter.SingleToInt32Bits(v.y);
        var c = _v2;
        if (c != null && c.X == x && c.Y == y) { Interlocked.Increment(ref SharedBoxes); return c.Box; }
        _v2 = c = new V2Box(x, y, v);
        return c.Box;
    }

    /// <summary>Do two property blocks hold exactly the same entries? A value is the same when it is the same reference, or a box of the same
    /// type with the same bits (float / int / Vector4 / Color / Matrix4x4: what the block's setters store).</summary>
    public static bool SameBlock(Dictionary<int, object> a, Dictionary<int, object> b)
    {
        if (a == null || b == null || a.Count != b.Count) return false;
        foreach (var kv in b)
        {
            if (!a.TryGetValue(kv.Key, out var x)) return false;
            if (!NegCtl && !SameValue(x, kv.Value)) return false;
        }
        return true;
    }
    static unsafe bool SameValue(object x, object y)
    {
        if (ReferenceEquals(x, y)) return true;
        if (x == null || y == null || x.GetType() != y.GetType()) return false;
        switch (x)
        {
            case float f: { float g = (float)y; return *(int*)&f == *(int*)&g; }
            case int i: return i == (int)y;
            case UnityEngine.Vector4 v: { var w = (UnityEngine.Vector4)y; return SameBytes(&v, &w, sizeof(UnityEngine.Vector4)); }
            case UnityEngine.Color c: { var d = (UnityEngine.Color)y; return SameBytes(&c, &d, sizeof(UnityEngine.Color)); }
            case UnityEngine.Matrix4x4 m: { var n = (UnityEngine.Matrix4x4)y; return SameBytes(&m, &n, sizeof(UnityEngine.Matrix4x4)); }
            default: return false;   // (any other kind: not the same -- a fresh copy, as kit 14.4)
        }
    }
    /// <summary>The same n bytes at a and b (word by word, then any tail byte by byte).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)] public static unsafe bool SameBytes(void* a, void* b, int n)
    {
        int* x = (int*)a, y = (int*)b; int k = n >> 2;
        for (int i = 0; i < k; i++) if (x[i] != y[i]) return false;
        for (int i = k << 2; i < n; i++) if (((byte*)a)[i] != ((byte*)b)[i]) return false;
        return true;
    }
}
