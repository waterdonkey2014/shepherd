using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Shepherd.Engine.Native;
using UnityEngine;
namespace Shepherd.Engine.Render;

/// <summary>Kit 14.4 cprep (vita/notes/kit14-4-cprep.md; charter rule 13): the world pass's drawing prep in native C (vita/shepherd/k144_cprep.c,
/// engine code, game-neutral).
///
/// The walk. DrawWorld walks one world renderer after another: its GameObject's scene / activeness / layer, the world-pass cache's kept
/// property-bag reads, the sprite / texture / material records, the world matrix, the frustum test, the sort keys, the draw item. Kit 14.3 split
/// that into Peek (one record's reads made without any write) and PrepApply (the walk's own steps with the answer) and read whole chunks ahead on
/// spare cores (exact on the device, no gain: the reads were the same managed code, three cores taking turns on one cache). Now the C file does
/// Peek and PrepApply for a RUN of consecutive walk-list records in one call and stops at the first record whose reading would write anything
/// but a memo's validation stamp (a cache not filled, a memo not current, a lookup, a load, a mesh, a sprite shape = game code): the walk reads
/// that record itself, exactly as before, and the next call starts after it. Nothing runs between a record's reads and its apply, so there is
/// no re-check (kit 14.3's re-checks guarded a chunk read ahead of game code).
///
/// How C reads managed records. Every field offset is measured on the running runtime (Native/K144Off.cs: each class fills its own entries), the
/// assumptions that are not measurements (an array's length word, the same element offset for every reference array, one class word per class,
/// the structs' float order) are self-tested at start, and the calls are made WITHOUT a GC transition (SuppressGCTransition: the thread stays in
/// the runtime's cooperative state, so no collection can start and no object can move until the call returns). The C code writes only
/// non-reference fields (the activeInHierarchy stamps -- NTransform.Compute's own writes --, the transform memo's validation epoch --
/// WorldStampFull's last line --, a SortingGroup's first sequence number, a draw item's numbers); the references an item needs (its renderer,
/// sprite and material records, its group chain) and the walk list's new entries are stored here, by managed code, from the call's index
/// lists. A self-test that fails, a missing library or a size mismatch turns the row off for the session (one FAIL line): the walk as before.
///
/// The sort. SortWorldK9's steps (the camera's last order as the start, repaired by insertion, the merge sort when the repair is long) and its
/// comparison (KCmp / GCmp) in C over the draw items and the SortingGroup records in place; the comparison is a strict total order, so the
/// permutation is the managed sort's. The kept order (references) is written here.
///
/// Switches (env file lines, read once): SHEPHERD_K144_CPREP=0 = the walk as kit 14.2 walked (kit 14.3's chunks: SHEPHERD_K143_PREP=1, now off
/// by default -- on the device the workers' guard, an in-run A/B, lost every window it judged and parked them); =check: every list record's native
/// answer (made dry: nothing written) compared with what the managed walk then does -- the counters' steps, the walk list's add, the group
/// stamps, the item bit for bit --, the draws are the walk's. SHEPHERD_K144_CSORT=0 = the managed sort; =check: both, permutations compared (the
/// managed one drawn). SHEPHERD_K144_CPREP_STAMP=0: the C walk validates the transform memo without stamping it; SHEPHERD_K144_CPREP_PREFETCH=0: it does not preload the
/// records a few places ahead (the same answers; the device's A/B measures it). Mac tests: =negctl (one bit of
/// every 64th item's sort depth flipped: the gates must FAIL), =checkneg (=check with that flip: the check must count differences).</summary>
[ProfileOnly]
public static unsafe class K144CPrep
{
    public static readonly string Mode = (Environment.GetEnvironmentVariable("SHEPHERD_K144_CPREP") ?? "").Trim();
    public static readonly string SortMode = (Environment.GetEnvironmentVariable("SHEPHERD_K144_CSORT") ?? "").Trim();
    /// <summary>The row asked for: unset / anything but "0".</summary>
    public static readonly bool Row = Mode != "0", SortRowAsked = SortMode != "0";
#if !SHEPHERD_EBOOT
    public static readonly bool Check = Mode == "check" || Mode == "checkneg";
    internal static readonly bool NegCtl = Mode == "negctl" || Mode == "checkneg";
#else
    public static readonly bool Check = Mode == "check";
    internal const bool NegCtl = false;
#endif
    public static readonly bool SortCheck = SortMode == "check";
    public static readonly bool Stamp = Environment.GetEnvironmentVariable("SHEPHERD_K144_CPREP_STAMP") != "0";
    /// <summary>SHEPHERD_K144_CPREP_PREFETCH=0: the C walk does not ask the records a few places ahead into the cache (reads and preload hints only:
    /// the answers are the same either way; the device's A/B says what it gives -- the Mac and the Vita model cannot).</summary>
    public static readonly bool Prefetch = Environment.GetEnvironmentVariable("SHEPHERD_K144_CPREP_PREFETCH") != "0";
    /// <summary>Records per call at most (a call holds collections off: ~1 us a record on the device).</summary>
    public const int MaxRun = 512;

    // ---- the native side ----
    [StructLayout(LayoutKind.Sequential)]
    internal struct Ctx
    {
        public void* List; public int* Pos; public byte* Items; public int* Fix; public int* P2; public int* AddQ; public float* Fp, Fpa;
        public void* VtRenderer, VtTransform, VtSprite, VtLazyRef, VtSGroup, StrDefault, StrEmpty, LayFn;
        public long Writes, LiveEpoch, AhHits, AhWalks;
        public int Mask, Groups, SgStamp, HierEpoch, LayN, Flags;
        public int B2, N2, Cap2;
        public int InMask, NoScene, Inactive, N, Seq, Culled, ItemCap;
        public int NFix, NAdd, Why;
        public float CamX, CamY, CamZ;
        public int Dry, DryKind, DryGrpWrites, DryHasGroup, DryStale;
        public void* DryNs, DryMat, DryChain;
        public long StRecords, StHandled, StStamped, StChainLinks;
    }
    [StructLayout(LayoutKind.Sequential)]
    internal struct SortCtx
    {
        public byte* Items; public int* O, Tmp; public void* Prev; public int* SeedAt; public void* VtRenderer;
        public long Cmps;
        public int N, PrevN, Stamp, HavePrev, Seeded, Full, RepairLong, Pad;
    }
    internal const int FStamp = 1, FShapes = 2, FResolve = 4, FNeg = 8, FPrefetch = 16;

#if SHEPHERD_EBOOT
    [DllImport("__Internal", EntryPoint = "shepgl_k144_api"), SuppressGCTransition] static extern int VitaApi(int* out4);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_walk"), SuppressGCTransition] static extern int VitaWalk(int* L, Ctx* c, int from, int to);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_sort"), SuppressGCTransition] static extern void VitaSort(int* L, SortCtx* s, void* keys);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_floatbits"), SuppressGCTransition] static extern void VitaFloatBits(uint* out2);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_structs"), SuppressGCTransition] static extern int VitaStructs(Ctx* c, SortCtx* s);
#else
    // (Mac: the '__Internal' imports are reached only through these never-inlined wrappers -- CoreCLR's optimizing JIT binds an inlined
    // SuppressGCTransition import while it compiles the CALLER, so a Release engine's Bind / Walk failed with DllNotFoundException and the row
    // turned itself off; the Mac calls the test library's exports instead and never these. The eboot's declarations above are unchanged.)
    [DllImport("__Internal", EntryPoint = "shepgl_k144_api"), SuppressGCTransition] static extern int VitaApiI(int* out4);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_walk"), SuppressGCTransition] static extern int VitaWalkI(int* L, Ctx* c, int from, int to);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_sort"), SuppressGCTransition] static extern void VitaSortI(int* L, SortCtx* s, void* keys);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_floatbits"), SuppressGCTransition] static extern void VitaFloatBitsI(uint* out2);
    [DllImport("__Internal", EntryPoint = "shepgl_k144_structs"), SuppressGCTransition] static extern int VitaStructsI(Ctx* c, SortCtx* s);
    [MethodImpl(MethodImplOptions.NoInlining)] static int VitaApi(int* out4) => VitaApiI(out4);
    [MethodImpl(MethodImplOptions.NoInlining)] static int VitaWalk(int* L, Ctx* c, int from, int to) => VitaWalkI(L, c, from, to);
    [MethodImpl(MethodImplOptions.NoInlining)] static void VitaSort(int* L, SortCtx* s, void* keys) => VitaSortI(L, s, keys);
    [MethodImpl(MethodImplOptions.NoInlining)] static void VitaFloatBits(uint* out2) => VitaFloatBitsI(out2);
    [MethodImpl(MethodImplOptions.NoInlining)] static int VitaStructs(Ctx* c, SortCtx* s) => VitaStructsI(c, s);
#endif
#if !SHEPHERD_EBOOT
    static delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, int> _macApi;
    static delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, Ctx*, int, int, int> _macWalk;
    static delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, SortCtx*, void*, void> _macSort;
    static delegate* unmanaged[Cdecl, SuppressGCTransition]<uint*, void> _macFloat;
    static bool _mac; static void* _macStructs;
#endif
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal static int Walk(int from, int to)
    {
#if !SHEPHERD_EBOOT
        if (_mac) return _macWalk(L, C, from, to);
#endif
        return VitaWalk(L, C, from, to);
    }
    internal static void Sort(SortCtx* s, void* keys)
    {
#if !SHEPHERD_EBOOT
        if (_mac) { _macSort(L, s, keys); return; }
#endif
        VitaSort(L, s, keys);
    }

    /// <summary>The layout table, the walk's context and the scratch lists: native memory (never moved), made once.</summary>
    internal static int* L; internal static Ctx* C; internal static int* Fix, AddQ; internal static byte* DryItem; internal static void* Keys; internal static int KeysCap;
    internal static IntPtr VtRenderer;

    /// <summary>Why the row is off although asked for (null: it runs). The same conditions as kit 14.3's reads (the world-pass cache, the
    /// activeInHierarchy stamps, none of the test modes whose reads compare as they go) -- but no need for the multicore pipeline.</summary>
    public static readonly string Blocked = Init();
    public static readonly bool On = Blocked == null;
    /// <summary>The C sort: the walk's row on (the same layout table) and the managed sort in its default shape (kit #9's seed + packed keys, no check).</summary>
    public static readonly bool SortOn = On && SortRowAsked && Runtime.K9Engine.Sort && Runtime.K9Engine.Hot && !Runtime.K9Engine.SortCheck && !Runtime.K9Engine.HotCheck;

    static string Init()
    {
        if (!Row) return "SHEPHERD_K144_CPREP=0";
        string why =
            !HotCfg.On ? "SHEPHERD_HOTSPOTS=0 (no world-pass cache)" : HotCfg.Check ? "SHEPHERD_HOTSPOT_CHECK=1" : HopCheck.On ? "SHEPHERD_HOPFIX_CHECK=1" :
            !NTransform.AhOn || Runtime.K9Engine.StampsCheck ? "no activeInHierarchy stamps (SHEPHERD_K9_STAMPS)" : !NTransform.K144HotCfg ? "no transform memo shortcut" :
            Runtime.Visibility.On ? "SHEPHERD_K8_VISIBILITY=1" : Diag.K7.CullOff ? "SHEPHERD_K7_CULL=off" : K11World.Reuse || K11World.GpuProj || K11World.Tie ? "kit #11's reuse / GPU projection / tie order" :
            !K141Render.SceneWalk ? "no walk lists (SHEPHERD_K141_SCENEWALK)" : K141Render.SceneWalkCheck ? "SHEPHERD_K141_SCENEWALK=check" :
#if !SHEPHERD_EBOOT
            // (the poke switch read from the environment, NOT through K143Prep.Poke: that would start K143Prep's static init inside this one, and K143Prep.Blocked
            // would then read this class's On before it is set -- false -- and say kit 14.3's row is on beside the native walk: seen on the Mac, verify round)
            Diag.K13WorldDump.On ? "SHEPHERD_K13_WDUMP (Mac)" : int.TryParse(Environment.GetEnvironmentVariable("SHEPHERD_K143_PREP_POKE"), out var pk) && pk > 0 ? "SHEPHERD_K143_PREP_POKE (Mac test of kit 14.3's chunks)" :
#endif
            null;
        if (why != null) return why;
        try { return Bind() ?? Measure(); }
        catch (Exception e) { return Fail($"{e.GetType().Name}: {e.Message}"); }
    }
    static string Fail(string what) { _fail = what; return "the native prep is not usable here: " + what; }
    static string _fail;

    /// <summary>The C file's answer: linked into the eboot (the Vita host), or the Mac's test library (SHEPHERD_K144_LIB).</summary>
    static string Bind()
    {
        int* o4 = stackalloc int[4];
        if (Diag.VitaHost.On) { try { VitaApi(o4); } catch (EntryPointNotFoundException) { return "no native prep in this build (a build without the GL host)"; } }
        else
        {
#if !SHEPHERD_EBOOT
            var lib = Environment.GetEnvironmentVariable("SHEPHERD_K144_LIB");
            if (string.IsNullOrEmpty(lib)) return "Mac: no SHEPHERD_K144_LIB (the native prep's test library)";
            var h = NativeLibrary.Load(lib);
            _macApi = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, int>)NativeLibrary.GetExport(h, "shepgl_k144_api");
            _macWalk = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, Ctx*, int, int, int>)NativeLibrary.GetExport(h, "shepgl_k144_walk");
            _macSort = (delegate* unmanaged[Cdecl, SuppressGCTransition]<int*, SortCtx*, void*, void>)NativeLibrary.GetExport(h, "shepgl_k144_sort");
            _macFloat = (delegate* unmanaged[Cdecl, SuppressGCTransition]<uint*, void>)NativeLibrary.GetExport(h, "shepgl_k144_floatbits");
            _macStructs = (void*)NativeLibrary.GetExport(h, "shepgl_k144_structs");
            _mac = true; _macApi(o4);
#else
            return "not under the Vita host";
#endif
        }
        // every field where the C code reads it: marked values at both ends and in the middle of each run of one type (the sizes alone do not say)
        Ctx c = default; SortCtx s = default;
        c.List = (void*)0x1010; c.Fpa = (float*)0x1080; c.VtRenderer = (void*)0x1090; c.LayFn = (void*)0x10f0; c.Writes = 0x1122334455667788L; c.AhWalks = 0x2233445566778899L;
        c.Mask = 101; c.Flags = 106; c.B2 = 107; c.Cap2 = 109; c.InMask = 110; c.ItemCap = 116; c.NFix = 117; c.Why = 119; c.CamX = 1.5f; c.CamZ = 3.5f; c.Dry = 120; c.DryStale = 124;
        c.DryNs = (void*)0x2010; c.DryChain = (void*)0x2030; c.StRecords = 0x3344556677889900L; c.StChainLinks = 0x4455667788990011L;
        s.Items = (byte*)0x3010; s.VtRenderer = (void*)0x3060; s.Cmps = 0x5566778899001122L; s.N = 201; s.HavePrev = 204; s.Seeded = 205; s.Pad = 208;
        int sb;
#if !SHEPHERD_EBOOT
        if (_mac) sb = ((delegate* unmanaged[Cdecl, SuppressGCTransition]<Ctx*, SortCtx*, int>)_macStructs)(&c, &s); else
#endif
        sb = VitaStructs(&c, &s);
        if (sb != 0) return Fail($"the C file's context structs are not the engine's (field groups 0x{sb:x})");
        if (o4[0] != K144Off.ApiVersion || o4[1] != K144Off.Count || o4[2] != sizeof(Ctx) || o4[3] != sizeof(SortCtx))
            return Fail($"the C file and the engine disagree (API {o4[0]} / {K144Off.ApiVersion}, layout entries {o4[1]} / {K144Off.Count}, context {o4[2]} / {sizeof(Ctx)} B, sort context {o4[3]} / {sizeof(SortCtx)} B)");
        return null;
    }

    /// <summary>The layout table measured, and the assumptions that are not measurements tested.</summary>
    static string Measure()
    {
        L = (int*)NativeMemory.AllocZeroed((nuint)K144Off.Count, sizeof(int)); C = (Ctx*)NativeMemory.AllocZeroed(1, (nuint)sizeof(Ctx));
        Fix = (int*)NativeMemory.AllocZeroed(MaxRun * 2, sizeof(int)); AddQ = (int*)NativeMemory.AllocZeroed(MaxRun, sizeof(int));
        L[K144Off.Api] = K144Off.ApiVersion; L[K144Off.Ptrsize] = sizeof(void*);
        var o = (NObj)RuntimeHelpers.GetUninitializedObject(typeof(NObj));
        L[K144Off.ODestroyed] = K144Off.Of(o, ref o.Destroyed); L[K144Off.OPtr] = K144Off.Of(o, ref o.Ptr); L[K144Off.OManaged] = K144Off.Of(o, ref o.Managed);
        var r = (NRenderer)RuntimeHelpers.GetUninitializedObject(typeof(NRenderer));
        L[K144Off.CGo] = K144Off.Of(r, ref r.Go); L[K144Off.RPropsver] = K144Off.Of(r, ref r.PropsVer); L[K144Off.RWc] = K144Off.Of(r, ref r.WC);
        NGameObject.K144Layout(L); NTransform.K144Layout(L); SceneRenderer.WCache.K144Layout(L); Assets.LazyRef.K144Layout(L);
        var ns = (NSprite)RuntimeHelpers.GetUninitializedObject(typeof(NSprite));
        L[K144Off.STexture] = K144Off.Of(ns, ref ns.Texture); L[K144Off.SVertices] = K144Off.Of(ns, ref ns.Vertices); L[K144Off.SUv] = K144Off.Of(ns, ref ns.Uv); L[K144Off.STriangles] = K144Off.Of(ns, ref ns.Triangles);
        L[K144Off.SCullof] = K144Off.Of(ns, ref ns.CullOf); L[K144Off.SCullmin] = K144Off.Of(ns, ref ns.CullMin); L[K144Off.SCullmax] = K144Off.Of(ns, ref ns.CullMax);
        var nt = (NTexture)RuntimeHelpers.GetUninitializedObject(typeof(NTexture)); L[K144Off.XLoaded] = K144Off.Of(nt, ref nt.Loaded);
        var nm = (NMaterial)RuntimeHelpers.GetUninitializedObject(typeof(NMaterial)); L[K144Off.MatShader] = K144Off.Of(nm, ref nm.Shader);
        var sh = (NShader)RuntimeHelpers.GetUninitializedObject(typeof(NShader)); L[K144Off.ShName] = K144Off.Of(sh, ref sh.ShaderName);
        var spr = (Sprite)RuntimeHelpers.GetUninitializedObject(typeof(Sprite)); L[K144Off.UCachedptr] = Objects.K144CachedPtrOff(spr);
        var mt = (Material)RuntimeHelpers.GetUninitializedObject(typeof(Material)); var tx = (Texture2D)RuntimeHelpers.GetUninitializedObject(typeof(Texture2D));
        string bad = SceneRenderer.K144Layout(L);   // (the draw item, the SortingGroup record, the arrays, the matrix)
        if (bad != null) return Fail(bad);
        // a List<NComponent>'s backing array (NGameObject.Components; no accessor reaches a generic class's private field on .NET 8): the one word of
        // the list object that holds the address of the array its span starts in -- found on one list, tested on a second
        int li = ListItemsOff(new List<NComponent>(4) { r }); L[K144Off.ListItems] = li;
        if (li <= 0 || ListItemsOff(new List<NComponent>(9) { r2List(), r }) != li) return Fail("a List's backing array is not at one findable offset");
        // -- the assumptions --
        if (Objects.K144CachedPtrOff(mt) != L[K144Off.UCachedptr] || Objects.K144CachedPtrOff(tx) != L[K144Off.UCachedptr]) return Fail("m_CachedPtr is not at one offset for every UnityEngine.Object");
        if (sizeof(bool) != 1 || sizeof(Color) != 16 || sizeof(Matrix4x4) != 64 || sizeof(Vector3) != 12 || sizeof(Vector2) != 8) return Fail("a struct's size is not the C file's");
        var v2 = new Vector2(1f, 2f); var v3 = new Vector3(1f, 2f, 3f); var cl = new Color(1f, 2f, 3f, 4f); float* f = (float*)&v2;
        if (f[0] != 1f || f[1] != 2f) return Fail("Vector2 is not (x, y)");
        f = (float*)&v3; if (f[0] != 1f || f[1] != 2f || f[2] != 3f) return Fail("Vector3 is not (x, y, z)");
        f = (float*)&cl; if (f[0] != 1f || f[1] != 2f || f[2] != 3f || f[3] != 4f) return Fail("Color is not (r, g, b, a)");
        // one class word per class, and no other class's
        var r2 = (NRenderer)RuntimeHelpers.GetUninitializedObject(typeof(NRenderer)); var nc = (NComponent)RuntimeHelpers.GetUninitializedObject(typeof(NComponent));
        var t1 = (NTransform)RuntimeHelpers.GetUninitializedObject(typeof(NTransform)); var t2 = (NTransform)RuntimeHelpers.GetUninitializedObject(typeof(NTransform));
        var lr = (Assets.LazyRef)RuntimeHelpers.GetUninitializedObject(typeof(Assets.LazyRef));
        VtRenderer = K144Off.ClassWord(r); C->VtRenderer = (void*)VtRenderer; C->VtTransform = (void*)K144Off.ClassWord(t1); C->VtSprite = (void*)K144Off.ClassWord(spr); C->VtLazyRef = (void*)K144Off.ClassWord(lr);
        C->VtSGroup = (void*)SceneRenderer.K144SGroupWord();
        if (K144Off.ClassWord(r2) != VtRenderer || K144Off.ClassWord(t2) != (IntPtr)C->VtTransform || K144Off.ClassWord(nc) == VtRenderer || K144Off.ClassWord(nc) == (IntPtr)C->VtTransform
            || VtRenderer == (IntPtr)C->VtTransform || VtRenderer == IntPtr.Zero || K144Off.ClassWord(mt) == (IntPtr)C->VtSprite)
            return Fail("an object's first word does not identify its class");
        // (a class word equal to a class's own means exactly that class. NRenderer, Sprite, LazyRef and SGroup are tested for "is" by it, so they must
        //  be sealed; a record of a subclass of NTransform would only be left to the managed walk: no scan of the assembly's types is needed)
        if (!typeof(NRenderer).IsSealed || !typeof(Sprite).IsSealed || !typeof(Assets.LazyRef).IsSealed || !SceneRenderer.K144SGroupSealed) return Fail("a record class the C file tests by its class word is not sealed");
        if (SceneRenderer.WCache.K144ValidBits != (1 | 2 << 4 | 4 << 8 | 8 << 12 | 16 << 16 | 32 << 20 | 64 << 24)) return Fail("the world-pass cache's valid bits are not the C file's");
        // the float rules: the C file's two probes on this thread against the managed code's (K142World.FloatBits)
        uint* fb = stackalloc uint[2];
#if !SHEPHERD_EBOOT
        if (_mac) _macFloat(fb); else
#endif
        VitaFloatBits(fb);
        var mf = K142World.FloatBits();
        FloatLine = $"1e-30 x 1e-10 = 0x{fb[0]:x8}, NaN(0x123) + 1 = 0x{fb[1]:x8} in C against 0x{mf.Den:x8} / 0x{mf.NaN:x8} in managed code";
        if ((int)fb[0] != mf.Den || (int)fb[1] != mf.NaN) return Fail("the C file's float rules are not the managed code's on this thread (" + FloatLine + ")");
        DryItem = (byte*)NativeMemory.AllocZeroed((nuint)L[K144Off.ISize], 1);
        return null;
    }
    internal static string FloatLine;
    static NComponent r2List() => (NComponent)RuntimeHelpers.GetUninitializedObject(typeof(NComponent));
    sealed class RawPin { public byte B; }
    /// <summary>The offset of the word in a (non-empty) list object that points at its backing array; -1 = none or more than one.</summary>
    static int ListItemsOff(List<NComponent> list)
    {
        var span = CollectionsMarshal.AsSpan(list); int found = -1;
        fixed (byte* pl = &Unsafe.As<RawPin>(list).B) fixed (IntPtr* pe = &Unsafe.As<NComponent, IntPtr>(ref MemoryMarshal.GetReference(span)))
        {
            byte* arr = (byte*)pe - L[K144Off.ArrData]; byte* lo = (byte*)K144Off.Addr(list);
            for (int off = sizeof(void*), end = sizeof(void*) == 8 ? 24 : 20; off + sizeof(void*) <= end; off += sizeof(void*))   // (inside the object: its header word, the array, the count, the version)
                if (*(byte**)(lo + off) == arr) { if (found >= 0) return -1; found = off; }
        }
        return found;
    }

    // ---- counters (the [k144] lines; the profiler's count rows) ----
    internal static long Passes, PassesManaged, Calls, Records, Handled, Stamped, ChainLinks, Items, ListAdds, Grown, Ticks, CheckCompared, CheckDiffs, CheckDeclined, CheckRefsSkipped;
    internal static long Sorts, SortTicks, SortCmps, SortCheckDiffs;
    internal static readonly long[] Why = new long[24];
    static readonly string[] WhyNames = { "?", "?", "no world-pass cache", "kind / enabled not cached", "?", "mesh", "?", "sprite shape", "sprite / colour / flips / materials not cached or not bound", "texture not loaded / bound",
        "geometry not built", "world matrix not memoized", "bounds not memoized", "blend / sort keys not cached", "position not memoized", "?", "(the items grown)", "(the walk list grown)", "not a renderer record",
        "stamp disagreed", "no transform record", "?", "?", "?" };
    static string WhyLine() { var b = new System.Text.StringBuilder(); for (int i = 0; i < Why.Length; i++) if (Why[i] > 0) b.Append(b.Length > 0 ? ", " : "").Append(WhyNames[i]).Append(' ').Append(Why[i]); return b.ToString(); }

    static long Left() { long n = 0; for (int i = 0; i < Why.Length; i++) if (i != 16 && i != 17) n += Why[i]; return n; }
    static bool _said;
    internal static void Say()
    {
        if (_said) return; _said = true;
        if (_fail != null) Log.Warn($"FAIL [k144] native drawing prep: {_fail} -- the world walk and the sort run as managed code, as before (the same pictures); report it");
        Log.Info(On ? $"[k144] native drawing prep ON: the world walk's list records read and applied by the engine's C code in runs (at most {MaxRun} records a call, no GC transition; {K144Off.Count} offsets measured, {sizeof(void*)}-byte references; float rules: {FloatLine}){(Stamp ? "" : " (SHEPHERD_K144_CPREP_STAMP=0: the transform memo validated without its stamp)")}{(Prefetch ? ", the records ahead preloaded (SHEPHERD_K144_CPREP_PREFETCH=0 = not)" : " (SHEPHERD_K144_CPREP_PREFETCH=0: no preload of the records ahead)")}{(Check ? " (=check: every record's native answer made dry and compared with the walk's; the draws are the walk's)" : "")}{(NegCtl ? " (NEGATIVE CONTROL: a sort depth bit flipped)" : "")}; the sort {(SortOn ? "in C" + (SortCheck ? " (=check: the managed sort too, permutations compared, the managed one drawn)" : "") : "managed (SHEPHERD_K144_CSORT=0 or not kit #9's default sort)")}; SHEPHERD_K144_CPREP=0 = the walk as before"
                     : $"[k144] native drawing prep off ({Blocked}): the world walk reads every renderer in managed code, as before");
    }
    internal static string Summary()
    {
        if (!_said) return null;
        double f = 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        return $"[k144] native drawing prep: {Passes} passes with native runs ({PassesManaged} walked wholly by managed code: a snapshot walk), {Calls} calls, {Handled} records read and applied in C ({Items} draw items, {ListAdds} walk-list adds), " +
               $"{Left()} left to the managed walk because: {WhyLine()}; transform memo links validated {ChainLinks} ({Stamped} stamped); buffers grown {Grown}" +
               (Ticks > 0 ? $"; time in the calls and their fix-ups {Ticks * f:F1} ms (profiler on)" : "") +
               (Check ? $"; check: {CheckCompared} answers compared, {CheckDiffs} differ ({CheckDeclined} records the C code left to the walk, {CheckRefsSkipped} items' record addresses not compared: a collection ran in between)" : "") +
               $"; sort: {Sorts} passes sorted in C ({SortCmps} comparisons{(SortTicks > 0 ? $", {SortTicks * f:F1} ms (profiler on)" : "")})" + (SortCheck ? $", check: {SortCheckDiffs} permutations differ" : "");
    }
}

public static partial class SceneRenderer
{
    /// <summary>The draw item, the SortingGroup record, the reference arrays and the matrix: their entries of the layout table, and the tests of
    /// what is assumed about arrays. Null = fine.</summary>
    internal static unsafe string K144Layout(int* L)
    {
        var it = default(WItem);
        L[K144Off.ISize] = Unsafe.SizeOf<WItem>();
        L[K144Off.ILayer] = K144Off.In(ref it, ref it.Layer); L[K144Off.IOrder] = K144Off.In(ref it, ref it.Order); L[K144Off.IDist] = K144Off.In(ref it, ref it.Dist); L[K144Off.ISeq] = K144Off.In(ref it, ref it.Seq);
        L[K144Off.IMesh] = K144Off.In(ref it, ref it.Mesh); L[K144Off.IFx] = K144Off.In(ref it, ref it.Fx); L[K144Off.IFy] = K144Off.In(ref it, ref it.Fy); L[K144Off.ICol] = K144Off.In(ref it, ref it.Col);
        L[K144Off.IBlend] = K144Off.In(ref it, ref it.Blend); L[K144Off.ILw] = K144Off.In(ref it, ref it.Lw); L[K144Off.IGroups] = K144Off.In(ref it, ref it.Groups); L[K144Off.IR] = K144Off.In(ref it, ref it.R);
        var g = new SGroup();
        L[K144Off.SgSeq] = K144Off.Of(g, ref g.Seq); L[K144Off.SgStamp] = K144Off.Of(g, ref g.Stamp); L[K144Off.SgChain] = K144Off.Of(g, ref g.Chain);
        L[K144Off.SgLayer] = K144Off.Of(g, ref g.Layer); L[K144Off.SgOrder] = K144Off.Of(g, ref g.Order); L[K144Off.SgDist] = K144Off.Of(g, ref g.Dist);
        // the matrix: m[row][col] for rows 0..2, by its named fields
        var m = default(Matrix4x4); int* X = L + K144Off.Mx;
        X[0] = K144Off.In(ref m, ref m.m00); X[1] = K144Off.In(ref m, ref m.m01); X[2] = K144Off.In(ref m, ref m.m02); X[3] = K144Off.In(ref m, ref m.m03);
        X[4] = K144Off.In(ref m, ref m.m10); X[5] = K144Off.In(ref m, ref m.m11); X[6] = K144Off.In(ref m, ref m.m12); X[7] = K144Off.In(ref m, ref m.m13);
        X[8] = K144Off.In(ref m, ref m.m20); X[9] = K144Off.In(ref m, ref m.m21); X[10] = K144Off.In(ref m, ref m.m22); X[11] = K144Off.In(ref m, ref m.m23);
        // arrays: element 0's offset (one for every reference array) and the length word (the word before the elements)
        var a0 = new NObj[3]; var a1 = new NComponent[7]; var a2 = new Material[1]; var a3 = new SGroup[5]; var a4 = new Vector2[2]; var a5 = new Vector2[0]; var a6 = new SGroup[0];
        int d = K144Off.Of(a0, ref a0[0]); L[K144Off.ArrData] = d; L[K144Off.ArrLen] = d - sizeof(void*);
        if (K144Off.Of(a1, ref a1[0]) != d || K144Off.Of(a2, ref a2[0]) != d || K144Off.Of(a3, ref a3[0]) != d) return "reference arrays do not keep their elements at one offset";
        int lo = L[K144Off.ArrLen];
        if (K144Len(a0, lo) != 3 || K144Len(a1, lo) != 7 || K144Len(a2, lo) != 1 || K144Len(a3, lo) != 5 || K144Len(a4, lo) != 2 || K144Len(a5, lo) != 0 || K144Len(a6, lo) != 0) return "an array's length is not in the word before its elements";
        return null;
    }
    static unsafe int K144Len(Array a, int off) { fixed (byte* pin = &Unsafe.As<K144Pin>(a).B) { byte* p = (byte*)K144Off.Addr(a); return *(int*)(p + off); } }
    sealed class K144Pin { public byte B; }
    internal static IntPtr K144SGroupWord() => K144Off.ClassWord(new SGroup());
    internal static bool K144SGroupSealed => typeof(SGroup).IsSealed;

    // ---------------- the walk ----------------
    static bool _cwGroups;
    /// <summary>A pass's walk starts: whether its walk-list records go through the native runs (false: the walk as before).</summary>
    static unsafe bool CwBegin(int mask, bool groups, Vector3 cam, int swm)
    {
        K144CPrep.Say();
        if (!K144CPrep.On || _cwBusy) return false;   // (a world pass inside the walk -- game code rendering a camera: that pass walks as before)
        if (swm == 0) { K144CPrep.PassesManaged++; return false; }   // (the snapshot walk that builds the walk lists: rare, managed)
        var c = K144CPrep.C;
        c->Mask = mask; c->Groups = groups ? 1 : 0; c->CamX = cam.x; c->CamY = cam.y; c->CamZ = cam.z; _cwGroups = groups;
        c->Flags = (K144CPrep.Stamp ? K144CPrep.FStamp : 0) | (K144CPrep.Prefetch ? K144CPrep.FPrefetch : 0) | (SpriteShapes.On ? K144CPrep.FShapes : 0) | (K144CPrep.NegCtl ? K144CPrep.FNeg : 0);
        K144CPrep.Passes++; _cwBusy = true;
        if (Diag.K7Prof.Sub) { _cw0[0] = K144CPrep.Records; _cw0[1] = K144CPrep.Handled; _cw0[2] = K144CPrep.Calls; _cw0[3] = K144CPrep.Ticks; }
        return true;
    }
    static bool _cwBusy; static readonly long[] _cw0 = new long[4];
    static void CwEnd()
    {
        _cwBusy = false;
        if (Diag.K7Prof.Sub)
        {
            Diag.K7Prof.Count(Diag.K7Prof.CCwRecords, K144CPrep.Records - _cw0[0]); Diag.K7Prof.Count(Diag.K7Prof.CCwHandled, K144CPrep.Handled - _cw0[1]);
            Diag.K7Prof.Count(Diag.K7Prof.CCwCalls, K144CPrep.Calls - _cw0[2]); Diag.K7Prof.Count(Diag.K7Prof.CCwUs, (K144CPrep.Ticks - _cw0[3]) * 1000000 / System.Diagnostics.Stopwatch.Frequency);
        }
    }

    /// <summary>The call's context: everything the C code reads that is not a record (the pass's constants were set by CwBegin).</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static unsafe void CwGlobals(K144CPrep.Ctx* c)
    {
        c->Writes = NTransform.WritesNow; c->LiveEpoch = Assets.Loader.LiveEpoch; c->HierEpoch = NTransform.HierEpoch; c->SgStamp = _sgStamp; c->LayN = Assets.Loader.SortingLayers.Count;
        if (Runtime.Conv.ResolveRef != null && !RenderCheck.On) c->Flags |= K144CPrep.FResolve; else c->Flags &= ~K144CPrep.FResolve;
    }

    /// <summary>Walk-list records [si, wn): as many as the C code can take from si on, applied in order; returns the first record it left (wn: none).
    /// The caller reads that record itself. The references the run's items and walk-list adds need are stored here.</summary>
    static unsafe int CwRun(NObj[] wl, int[] wp, int si, int wn, ref int inMask, ref int noScene, ref int inactive, ref int n, ref int seq)
    {
        var c = K144CPrep.C; bool prof = Diag.K7Prof.Sub; long t0 = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        CwGlobals(c);
        c->Dry = 0; c->InMask = inMask; c->NoScene = noScene; c->Inactive = inactive; c->N = n; c->Seq = seq; c->Culled = _culled;
        c->AhHits = Runtime.K9Engine.AhHits; c->AhWalks = Runtime.K9Engine.AhWalks;
        c->Fix = K144CPrep.Fix; c->AddQ = K144CPrep.AddQ;
        string sd = "Sprites/Default", se = ""; var fn = SortingLayerValue;
        while (true)
        {
            int to = Math.Min(wn, si + K144CPrep.MaxRun), n0 = c->N, n20 = _n2, k;
            c->B2 = _b2 ? 1 : 0; c->N2 = _n2; c->Cap2 = _b2 ? _l2.Length : 0; c->ItemCap = _wi.Length;
            fixed (IntPtr* pl = &Unsafe.As<NObj, IntPtr>(ref wl[0])) fixed (int* pp = &wp[0]) fixed (byte* pi = &Unsafe.As<WItem, byte>(ref _wi[0])) fixed (float* pf = &_fp[0], pa = &_fpa[0]) fixed (int* p2 = _b2 ? _p2 : wp)
            fixed (char* psd = sd, pse = se) fixed (byte* pfn = &Unsafe.As<K144Pin>(fn).B)
            {
                c->List = pl; c->Pos = pp; c->Items = pi; c->Fp = pf; c->Fpa = pa; c->P2 = p2;
                c->StrDefault = (void*)K144Off.Addr(sd); c->StrEmpty = (void*)K144Off.Addr(se); c->LayFn = (void*)K144Off.Addr(fn);
                k = K144CPrep.Walk(si, to);
            }
            K144CPrep.Calls++;
            // the references (managed stores): the run's items, the walk list's new entries
            int nf = c->NFix; int* fx = K144CPrep.Fix;
            for (int i = 0; i < nf; i++)
            {
                var nr = Unsafe.As<NRenderer>(wl[fx[2 * i]]); var wc = nr.WC; ref var it = ref _wi[n0 + i];
                it.R = nr; it.Sprite = wc.K144Ns; it.Mat = wc.K144Mat; it.Shape = null;
                it.Groups = fx[2 * i + 1] != 0 ? Unsafe.As<SGroup>(nr.Go.Transform.SortGroup).Chain : null;
            }
            int na = c->NAdd; int* aq = K144CPrep.AddQ;
            for (int i = 0; i < na; i++) _l2[n20 + i] = wl[aq[i]];
            _n2 = c->N2;
            K144CPrep.Items += nf; K144CPrep.ListAdds += na;
            si = k;
            int why = c->Why;
            if (k < to)
            {
                if (why == 16) { Item(c->N); K144CPrep.Grown++; continue; }   // (the items full: grown as Item(n) grows them, the record again)
                if (why == 17) { SwGrow(ref _l2, ref _p2, _n2); K144CPrep.Grown++; continue; }   // (the walk list full: grown as SwAdd2 grows it)
                if ((uint)why < 24) K144CPrep.Why[why]++; else K144CPrep.Why[0]++;
                break;
            }
            if (k >= wn) break;
        }
        inMask = c->InMask; noScene = c->NoScene; inactive = c->Inactive; n = c->N; seq = c->Seq; _culled = c->Culled;
        Runtime.K9Engine.AhHits = c->AhHits; Runtime.K9Engine.AhWalks = c->AhWalks;
        K144CPrep.Records = c->StRecords; K144CPrep.Handled = c->StHandled; K144CPrep.Stamped = c->StStamped; K144CPrep.ChainLinks = c->StChainLinks;
        if (prof) K144CPrep.Ticks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        return si;
    }

    // ---------------- =check ----------------
    static bool _ccOn; static int _ccInMask, _ccNoScene, _ccInactive, _ccN, _ccSeq, _ccCulled, _ccN2, _ccGc, _ccKind, _ccNeg; static long _ccHits;   // the walk's state before the record
    static int _caInMask, _caNoScene, _caInactive, _caN, _caSeq, _caCulled, _caN2, _caStale, _caHasGroup, _caGrpWrites; static long _caHits; static IntPtr _caNs, _caMat, _caChain;   // the C code's dry answer
    /// <summary>=check, before the walk reads list record si itself: the C code's answer for it, made dry (nothing written to any record or list).</summary>
    static unsafe void CwCheckBefore(NObj[] wl, int[] wp, int si, int inMask, int noScene, int inactive, int n, int seq)
    {
        var c = K144CPrep.C; CwGlobals(c);
        c->Dry = 1; c->DryKind = 0; c->DryGrpWrites = 0; c->DryHasGroup = 0; c->DryStale = 0; c->DryNs = c->DryMat = c->DryChain = null;
        c->InMask = inMask; c->NoScene = noScene; c->Inactive = inactive; c->N = 0; c->Seq = seq; c->Culled = _culled; c->ItemCap = 1;
        c->AhHits = Runtime.K9Engine.AhHits; c->AhWalks = Runtime.K9Engine.AhWalks; c->B2 = _b2 ? 1 : 0; c->N2 = _n2; c->Cap2 = _b2 ? _l2.Length + 1 : 0;
        c->Fix = K144CPrep.Fix; c->AddQ = K144CPrep.AddQ; c->Items = K144CPrep.DryItem;
        new Span<byte>(K144CPrep.DryItem, K144CPrep.L[K144Off.ISize]).Clear();
        string sd = "Sprites/Default", se = ""; var fn = SortingLayerValue; int k;
        _ccGc = GC.CollectionCount(0);
        fixed (IntPtr* pl = &Unsafe.As<NObj, IntPtr>(ref wl[0])) fixed (int* pp = &wp[0]) fixed (float* pf = &_fp[0], pa = &_fpa[0])
        fixed (char* psd = sd, pse = se) fixed (byte* pfn = &Unsafe.As<K144Pin>(fn).B)
        {
            c->List = pl; c->Pos = pp; c->Fp = pf; c->Fpa = pa; c->P2 = null;
            c->StrDefault = (void*)K144Off.Addr(sd); c->StrEmpty = (void*)K144Off.Addr(se); c->LayFn = (void*)K144Off.Addr(fn);
            k = K144CPrep.Walk(si, si + 1);
        }
        K144CPrep.Records = c->StRecords; K144CPrep.Handled = c->StHandled; K144CPrep.ChainLinks = c->StChainLinks;
        _ccOn = k == si + 1;
        if (!_ccOn) { K144CPrep.CheckDeclined++; int why = c->Why; if ((uint)why < 24) K144CPrep.Why[why]++; else K144CPrep.Why[0]++; return; }
        _ccInMask = inMask; _ccNoScene = noScene; _ccInactive = inactive; _ccN = n; _ccSeq = seq; _ccCulled = _culled; _ccN2 = _n2; _ccHits = Runtime.K9Engine.AhHits; _ccKind = c->DryKind;
        _caInMask = c->InMask; _caNoScene = c->NoScene; _caInactive = c->Inactive; _caN = n + c->N; _caSeq = c->Seq; _caCulled = c->Culled; _caN2 = c->N2; _caHits = c->AhHits; _caStale = c->DryStale;
        _caHasGroup = c->DryHasGroup; _caGrpWrites = c->DryGrpWrites; _caNs = (IntPtr)c->DryNs; _caMat = (IntPtr)c->DryMat; _caChain = (IntPtr)c->DryChain;
        // the group stamps the walk is about to set for this record (the same state the C code read)
        _ccNeg = -1;
        if (c->DryKind == 8 && _cwGroups && wl[si] is NRenderer r && r.Go != null && MemberOf(r.Go.Transform) is { } g) { _ccNeg = 0; foreach (var x in g.Chain) if (x.Seq < 0) _ccNeg++; }
    }
    /// <summary>=check, after the walk read the record: what the walk did against the C code's dry answer.</summary>
    static unsafe void CwCheckAfter(int inMask, int noScene, int inactive, int n, int seq)
    {
        if (!_ccOn) return; _ccOn = false;
        K144CPrep.CheckCompared++; int* L = K144CPrep.L;
        bool ok = inMask == _caInMask && noScene == _caNoScene && inactive == _caInactive && n == _caN && seq == _caSeq && _culled == _caCulled && _n2 == _caN2
                  && (_caStale != 0 || Runtime.K9Engine.AhHits == _caHits)   // (a stale stamp: the walk computes it -- not a hit)
                  && (_ccNeg < 0 ? _caHasGroup == 0 : _caHasGroup != 0 && _caGrpWrites == _ccNeg);
        string what = ok ? null : "the counters' steps / the walk list / the group stamps";
        if (ok && n > _ccN)
        {
            ref var it = ref _wi[_ccN]; byte* a = K144CPrep.DryItem;
            fixed (byte* w = &Unsafe.As<WItem, byte>(ref it))
            {
                ok = *(int*)(w + L[K144Off.ILayer]) == *(int*)(a + L[K144Off.ILayer]) && *(int*)(w + L[K144Off.IOrder]) == *(int*)(a + L[K144Off.IOrder]) && *(int*)(w + L[K144Off.IDist]) == *(int*)(a + L[K144Off.IDist])
                     && *(int*)(w + L[K144Off.ISeq]) == *(int*)(a + L[K144Off.ISeq]) && w[L[K144Off.IMesh]] == a[L[K144Off.IMesh]] && w[L[K144Off.IFx]] == a[L[K144Off.IFx]] && w[L[K144Off.IFy]] == a[L[K144Off.IFy]]
                     && *(uint*)(w + L[K144Off.IBlend]) == *(uint*)(a + L[K144Off.IBlend])
                     && new ReadOnlySpan<byte>(w + L[K144Off.ICol], 16).SequenceEqual(new ReadOnlySpan<byte>(a + L[K144Off.ICol], 16))
                     && new ReadOnlySpan<byte>(w + L[K144Off.ILw], 64).SequenceEqual(new ReadOnlySpan<byte>(a + L[K144Off.ILw], 64));
            }
            if (!ok) what = "the item's numbers";
            else if (it.Shape != null) { ok = false; what = "the item's shape"; }
            else if (GC.CollectionCount(0) != _ccGc) K144CPrep.CheckRefsSkipped++;   // (the addresses the C code saw may have moved)
            else if (K144Off.Addr(it.Sprite) != _caNs || K144Off.Addr(it.Mat) != _caMat || K144Off.Addr(it.Groups) != _caChain) { ok = false; what = "the item's records"; }
        }
        if (!ok && K144CPrep.CheckDiffs++ < 20)
            Log.Warn($"[k144] native prep check: a record of kind {_ccKind} -- the C code's answer differs from the walk in {what} (steps walk / C: mask {inMask - _ccInMask}/{_caInMask - _ccInMask} scene {noScene - _ccNoScene}/{_caNoScene - _ccNoScene} inactive {inactive - _ccInactive}/{_caInactive - _ccInactive} items {n - _ccN}/{_caN - _ccN} seq {seq - _ccSeq}/{_caSeq - _ccSeq} culled {_culled - _ccCulled}/{_caCulled - _ccCulled} list adds {_n2 - _ccN2}/{_caN2 - _ccN2})");
    }

    // ---------------- the sort ----------------
    /// <summary>SortWorldK9 (kit #9's default: the seed + the packed keys) with its loops in C: the same start, repair, fallback and counters.</summary>
    static unsafe int[] SortWorldK144(int n, NBehaviour cam)
    {
        if (_wOrder.Length < n) { _wOrder = new int[n * 2]; _wTmp = new int[n * 2]; _wPrevN = -1; }
        var o = _wOrder; bool prof = Diag.K7Prof.Sub; long t0 = prof ? System.Diagnostics.Stopwatch.GetTimestamp() : 0;
        // Seed's own first lines (the camera's kept order, the pass stamp, the marks' length)
        CamOrder co = null; bool have = HotCfg.On && cam != null && _camOrder.TryGetValue(cam, out co) && co.N != 0; int st = 0;
        if (have)
        {
            st = ++_passStamp; if (st == int.MaxValue) { _passStamp = 0; Array.Clear(_seedAt); have = false; }
            else if (_seedAt.Length < n) _seedAt = new int[Math.Max(n, _seedAt.Length * 2)];
        }
        if (K144CPrep.KeysCap < n) { if (K144CPrep.Keys != null) NativeMemory.Free(K144CPrep.Keys); K144CPrep.KeysCap = Math.Max(n * 2, 512); K144CPrep.Keys = NativeMemory.Alloc((nuint)K144CPrep.KeysCap, 24); }
        K144CPrep.SortCtx s = default;
        var prev = have ? co.R : _cwNoPrev;
        fixed (byte* pi = &Unsafe.As<WItem, byte>(ref _wi[0])) fixed (int* po = &o[0], pt = &_wTmp[0], ps = &_seedAt[0]) fixed (IntPtr* pr = &Unsafe.As<NComponent, IntPtr>(ref prev[0]))
        {
            s.Items = pi; s.O = po; s.Tmp = pt; s.Prev = pr; s.SeedAt = ps; s.VtRenderer = (void*)K144CPrep.VtRenderer;
            s.N = n; s.PrevN = have ? co.N : 0; s.Stamp = st; s.HavePrev = have ? 1 : 0;
            K144CPrep.Sort(&s, K144CPrep.Keys);
        }
        if (s.Seeded != 0) Runtime.K9Engine.SortSeeded++;
        if (s.Full != 0) Runtime.K9Engine.SortFull++;
        if (s.RepairLong != 0) Runtime.K9Engine.SortRepairLong++;
        K144CPrep.Sorts++; K144CPrep.SortCmps += s.Cmps;
        _wPrevN = n;
        if (K144CPrep.SortCheck) CwSortCheck(o, n, cam);
        if (K9Seed) Keep(o, n, cam);
        if (prof) { long dt = System.Diagnostics.Stopwatch.GetTimestamp() - t0; K144CPrep.SortTicks += dt; Diag.K7Prof.Count(Diag.K7Prof.CCwSortUs, dt * 1000000 / System.Diagnostics.Stopwatch.Frequency); Diag.K7Prof.Count(Diag.K7Prof.CCwSortCmps, s.Cmps); }
        return o;
    }
    static readonly NComponent[] _cwNoPrev = new NComponent[1];
    /// <summary>=check: kit #8's sort of the same items (index start, merge sort, the draw items' WCmp); a different permutation is counted, the managed one drawn.</summary>
    static void CwSortCheck(int[] o, int n, NBehaviour cam)
    {
        if (_wChk.Length < n) _wChk = new int[n * 2];
        var tmp = new int[n];
        for (int k = 0; k < n; k++) _wChk[k] = k;
        MergeSort(_wChk, tmp, 0, n);
        for (int k = 0; k < n; k++) if (_wChk[k] != o[k]) { if (K144CPrep.SortCheckDiffs++ < 20) Log.Warn($"[k144] native sort check: the C permutation differs from the managed sort's at place {k} of {n}"); Array.Copy(_wChk, o, n); return; }
    }
}
