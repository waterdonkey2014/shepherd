using System.Runtime.CompilerServices;
namespace Shepherd.Engine.Native;

/// <summary>Kit 14.4 cprep (vita/shepherd/k144_cprep.c, Render/SceneRenderer.K144CPrep.cs): the field offsets the engine's native drawing prep reads
/// its records at, measured on the running runtime. An object reference points at the word that identifies its class (CoreCLR's method table,
/// Mono's vtable); a field's offset is its address minus that. Every class with private fields the C code reads fills its own entries (its
/// K144Layout method), so a renamed or removed field is a compile error there and a moved one is simply measured where it now is.
/// The index names are the C file's L_* enum, in the same order (generated from it; the C side's count and API number are compared at start).</summary>
public static unsafe class K144Off
{
    public const int ApiVersion = 4;
    public const int
        Api = 0, Ptrsize = 1, ODestroyed = 2, OPtr = 3, OManaged = 4, CGo = 5, CAh = 6,
        GComponents = 7, GActive = 8, GLayer = 9, GScene = 10, ListItems = 11, ArrData = 12, ArrLen = 13,
        RPropsver = 14, RWc = 15, TParent = 16, TMemo = 17, TSortgroup = 18, MVer = 19, MWvself = 20,
        MWvparentver = 21, MWv = 22, MWvepoch = 23, MWvparent = 24, MLtwkey = 25, MPoskey = 26, MLtw = 27,
        MPos = 28, WVer = 29, WValid = 30, WKind = 31, WEn = 32, WSplive = 33, WHascol = 34,
        WFx = 35, WFy = 36, WManaged = 37, WSv = 38, WSp = 39, WNs = 40, WCol = 41,
        WShared = 42, WM0 = 43, WMat = 44, WMatset = 45, WShname = 46, WBlend = 47, WOrder = 48,
        WLayer = 49, WLayfn = 50, WLayn = 51, STexture = 52, SVertices = 53, SUv = 54, STriangles = 55,
        SCullof = 56, SCullmin = 57, SCullmax = 58, XLoaded = 59, MatShader = 60, ShName = 61, UCachedptr = 62,
        LrMemo = 63, LrEpoch = 64, SgSeq = 65, SgStamp = 66, SgChain = 67, ISize = 68, ILayer = 69,
        IOrder = 70, IDist = 71, ISeq = 72, IMesh = 73, IFx = 74, IFy = 75, ICol = 76,
        IBlend = 77, ILw = 78, IGroups = 79, IR = 80, SgLayer = 81, SgOrder = 82, SgDist = 83,
        WPassidx = 84, Mx = 85,
        Count = 97;
    sealed class Raw { public byte B; }
    /// <summary>The field's offset from the object's reference (the object is pinned through the field while both addresses are taken).</summary>
    public static int Of<T>(object o, ref T field)
    {
        fixed (byte* pf = &Unsafe.As<T, byte>(ref field)) { byte* po = *(byte**)Unsafe.AsPointer(ref o); return checked((int)(pf - po)); }
    }
    /// <summary>The word an object's reference points at: its class (the same for every instance of one class, and of no other).</summary>
    public static IntPtr ClassWord(object o)
    {
        fixed (byte* pin = &Unsafe.As<Raw>(o).B) { byte* po = *(byte**)Unsafe.AsPointer(ref o); return *(IntPtr*)po; }
    }
    /// <summary>An object's address as it is NOW (only for comparisons and for calls made while the object is pinned or nothing can move).</summary>
    public static IntPtr Addr(object o) => o == null ? IntPtr.Zero : *(IntPtr*)Unsafe.AsPointer(ref o);
    /// <summary>A field of a struct: its offset from the struct's start.</summary>
    public static int In<TS, T>(ref TS s, ref T field) where TS : struct => checked((int)Unsafe.ByteOffset(ref Unsafe.As<TS, byte>(ref s), ref Unsafe.As<T, byte>(ref field)));
}
