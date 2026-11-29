using System.Buffers.Binary;
using System.Diagnostics;
using System.Reflection;
using System.Text;
using Shepherd.Hooks;
namespace Shepherd.Engine.Runtime;

/// <summary>Device kit 14.4, track boot, row (a) (vita/notes/kit14-4-boot.md, "the icall table baked on the Mac"): IcallRegistry's bound table
/// without building it. Every start the device made the table again -- the rows' name maps, ~1,270 [Icall] binds by key, the property-bag hooks
/// (AutoProps: a type lookup by name and a method lookup per instance get/set row) and the inert stubs (20 prefixes against every row's key) --
/// "registry up in 1,933-3,804 ms" in the 14.3 device logs, ~1 s of it the binds' name maps, AutoProps and the stubs (STEP 3: names 43, auto-props
/// 375, inert stubs 215 ms) and, on the first start after an install, the [Icall] type scan (+1.1 s: the scan cache is keyed by the engine's build).
///
/// The bound table = what fills each icall id: an [Icall] hook (bound in the scan's order, physics and polygon-path hooks included), a property-bag
/// hook (kind, the bag key, the value type), an inert stub (a constant or a handle from the shared counter), or nothing. It depends on the engine's
/// build (its module id and Shepherd.Hooks'), the manifest's rows (the icalls.json content hash icalls.bin carries), the profile, the physics level
/// and its core, the polygon-path row, and the assemblies loaded when the registry starts (their names, order and module ids: AutoProps finds types
/// by name in that list). A start that made the table the slow way writes it (cache/icalls/table-&lt;engine MVID&gt;-&lt;profile&gt;-&lt;key&gt;.bin, engine
/// data + bag keys + type names, owner-local: the keys come from the game's DLLs' hook names); &lt;key&gt; = a hash of everything above but the engine
/// build (fix round: two apps with one engine build -- Play MT and game AOT -- or a test arm's env each find their own file, never refuse or overwrite
/// another's; at most four files per engine build are kept). A file of this key that is refused (damaged, another version, a token or a type that no
/// longer resolves) is replaced by this start's slow path when it was refused before any assembly load, and removed (made again by the next start)
/// when it was refused after them -- it never stays dead. The kit ships the files made by a VLX boot of each app (the
/// Vita runtime on the Mac: the same code path); a later start whose file matches all of the above replays it: the same assembly loads in the same
/// order, then each recorded bind (the hook's token resolved and its name checked, one delegate per bind as the slow path makes, the same ids, the
/// same "no such hook" lines), the property-bag and stub hooks from the same factories the slow path uses (Icalls/AutoProps.cs), the same counts,
/// getter keys, guard count and stub counter. Everything is resolved and checked before the first slot is written; a mismatch = the slow path, as
/// kit 14.3.
/// Switches (env file): SHEPHERD_K144_ICTABLE=1 (default, Vita profile) | 0 = kit 14.3 (the scan cache + the slow path; no file) | check = the slow
/// path AND the file replayed into a second table, the two compared slot by slot (a "[k144] icall table CHECK" line; the file is written when
/// missing); SHEPHERD_K144_ICTABLE_NEGCTL=1 (TEST, with check) changes one recorded slot: the check must FAIL. SHEPHERD_K144_BOOT=0 = kit 14.3.</summary>
[ProfileOnly]
public static partial class IcallTableCache
{
    static string Env(string n) => (Environment.GetEnvironmentVariable(n) ?? "").Trim().ToLowerInvariant();
    static readonly string Setting = Env("SHEPHERD_K144_ICTABLE");
    static readonly bool Master = Env("SHEPHERD_K144_BOOT") is not ("0" or "off");
#if SHEPHERD_NO_K144BOOT
    const bool NoCode = true;   // (fix round: this app's engine was built without the row's file code -- SHEPHERD_K144_BOOT_CODE=0, build.sh: kit 14.3's registry)
#else
    const bool NoCode = false;
#endif
    public static readonly bool Off = NoCode || !Master || Setting is "0" or "off";
    public static readonly bool Check = !Off && Setting == "check";
    public const byte KNone = 0, KGet = 2, KGetInj = 3, KSet = 4, KConst = 5, KPtr = 6;
    public static string Note;   // the registry's line: where the table came from
    public static string LastFile;   // the file name Load looked for (cache/icalls/)

    // ---------------------------------------------------------------- what the slow path did (recorded while it runs)
    public sealed class Recorder
    {
        public readonly List<(MethodInfo m, string key, int[] ids)> Binds = new();
        public readonly byte[] Kind; public readonly string[] Key; public readonly Type[] Rt; public readonly object[] Val;
        public readonly List<string> GetterKeys = new();
        public int PhysSkipped, PolyBound, PolyStart; public long Counter = -1; public bool Poly, Sim;
        public List<(string name, Guid mvid)> Before, After;
        public Recorder(int rows) { Kind = new byte[rows]; Key = new string[rows]; Rt = new Type[rows]; Val = new object[rows]; }
        public void Bind(MethodInfo m, string key, List<int> ids) => Binds.Add((m, key, ids?.ToArray()));
        public void PhysSkip() => PhysSkipped++;
        public void GetterKey(string k) => GetterKeys.Add(k);
        public void Slot(int id, byte kind, string key, Type rt) { Kind[id] = kind; Key[id] = key; Rt[id] = rt; }
        public void Stub(int id, bool ptr, object val) { Kind[id] = ptr ? KPtr : KConst; Val[id] = ptr ? null : val; }
        public void StubCounter(long v) => Counter = v;
    }

    public static List<(string name, Guid mvid)> Loaded() => AsList(AppDomain.CurrentDomain.GetAssemblies());

    /// <summary>The table as the file records it, every piece resolved and checked; null + why = the slow path. load: the recorded assembly loads are
    /// made (in order) -- the only effect before the caller writes a slot.</summary>
    public sealed class Plan
    {
        public (MethodInfo m, string key, int[] ids)[] Binds; public int PolyBound, PolyStart; public byte[] Kind; public string[] Key; public Type[] Rt; public object[] Val;
        public List<string> GetterKeys; public int PhysSkipped; public long Counter; public int Loads;
        public double MsRead, MsParse, MsTokens, MsLoads, MsTypes;   // (fix round: the file's load in parts, for the registry's line)
    }
    static List<(string name, Guid mvid)> AsList(Assembly[] a)
    {
        var l = new List<(string, Guid)>(a.Length);
        foreach (var x in a) l.Add((x.FullName, x.ManifestModule.ModuleVersionId));
        return l;
    }
}
