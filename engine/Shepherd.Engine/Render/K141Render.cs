namespace Shepherd.Engine.Render;

/// <summary>Kit 14.1 track render (vita/notes/kit14-1-render.md): the world pass's speed rows. Every row is exact (the same draws, in the same
/// order, with the same vertices: pictures and records unchanged), ON by default, each with its own switch back, all under one master.
/// SHEPHERD_K141_RENDER=0 = every row off = kit 14's world pass (and none of the rows' bookkeeping runs: the scene / activeness epochs are not
/// kept, a released mesh keeps its stream-hash id).
/// Rows:
/// - SHEPHERD_K141_SCENEWALK=0 off: the world pass reads only the world renderers that can be drawn -- in a scene, active in the hierarchy --
///   from lists kept while nothing they depend on changes (SceneRenderer.K141.cs). The registry's world renderer list also holds every prefab /
///   asset renderer the bundles loaded (asset space: ~52 % of the ~15,300 the intro walks a frame) and the inactive ones (~35 %), each of
///   which the walk read and dropped on every camera pass (MEASURED-M); with the row it reads ~2,000.
/// - SHEPHERD_K141_KEYARTREFILL=0 / SHEPHERD_K141_KEYARTMEMO=0 off: the owner-local Key Art's two rows (Derived WorldLooksK13.cs): a changed
///   crowd batch refilled into its own array, and the crowd's uniforms read once per material and pass.
/// - SHEPHERD_K141_MESHTABLE=0 off: the GL backend's static meshes (IGpuMesh) in a table keyed by the array (no linear list; the same GL
///   calls). Opt-in, NOT a default: SHEPHERD_K141_MESHKEEP=1 keeps a freed mesh's buffer object for the next mesh (no glGenBuffers /
///   glDeleteBuffers a frame while the menu's crowd batches change) -- the pictures and the draw stream are the same, the GL call record is
///   not (fewer buffer calls, other object names).
/// The profiler's world-pass sub-zones have their own switch (Diag.K7Prof.Sub, SHEPHERD_K141_ZONES=0), independent of the master.</summary>
[ProfileOnly]
public static class K141Render
{
    /// <summary>SHEPHERD_K141_RENDER: unset / 1 = the rows as their own lines say; 0 = every row off (kit 14).</summary>
    public static bool Master => K141Rows.Master;
    /// <summary>SHEPHERD_K141_SCENEWALK: the world pass walks the in-scene world renderers only. Off under the registry check
    /// (SHEPHERD_CHECK_REG=1 compares every Snapshot) and with the visibility row (SHEPHERD_K8_VISIBILITY: its callbacks run inside the walk).</summary>
    public static readonly bool SceneWalk = K141Rows.SceneWalkRow && !Native.RegistryCheck.On && !Runtime.Visibility.On;
    /// <summary>SHEPHERD_K141_SCENEWALK=check (Mac tests): every pass that uses a list also runs the full walk's first tests over the snapshot
    /// before it (the list's records against them) and after it (every record they pass was read) and counts the records that disagree
    /// ([k141] lines; 0 expected).</summary>
    public static readonly bool SceneWalkCheck = SceneWalk && Environment.GetEnvironmentVariable("SHEPHERD_K141_SCENEWALK") is { } c && c.Trim() == "check";
#if !SHEPHERD_EBOOT
    /// <summary>SHEPHERD_K141_SWFALL=1 (Mac test only, with =check): every list walk moves an epoch itself at a record that changes from pass to
    /// pass (the first, the middle, after the last), so the walk takes its fallback -- the rest of the snapshot, every test -- on every list
    /// walk; the after-walk check then proves no record the full walk reads was skipped. (The epochs only date the lists: moving one changes
    /// nothing else, so the pictures and the draw stream must equal the OFF arm's.)</summary>
    public static readonly bool SwFallTest = SceneWalkCheck && Environment.GetEnvironmentVariable("SHEPHERD_K141_SWFALL") == "1";
#endif
    /// <summary>SHEPHERD_K141_MESHTABLE: the static meshes' table and the buffer objects kept for reuse.</summary>
    public static readonly bool MeshTable = K141Rows.Row("SHEPHERD_K141_MESHTABLE");
    /// <summary>SHEPHERD_K141_MESHKEEP=1 (opt-in, with the table): a freed static mesh's buffer object kept for the next one.</summary>
    public static readonly bool MeshKeep = MeshTable && Environment.GetEnvironmentVariable("SHEPHERD_K141_MESHKEEP") is { } k && k.Trim() == "1";
    static string Arm(bool on) => on ? "ON" : "off";
    /// <summary>The line the engine log carries once, at the first world pass, in every arm (the master OFF included): what this run's rows are.
    /// The two owner-local rows are read here with the Derived DLL's own rule (its line, '[k141] owner-local Key Art rows', is its own say).</summary>
    internal static string Describe() => "[k141] render rows: master " + (Master ? "ON" : "OFF (SHEPHERD_K141_RENDER=0: kit 14's world pass)")
        + "; the in-scene walk " + (SceneWalk ? SceneWalkCheck ? "ON + check" : "ON" : K141Rows.SceneWalkRow ? "off (a check mode that walks the registry itself)" : "off")
#if !SHEPHERD_EBOOT
        + (SwFallTest ? " + the forced fallback (SHEPHERD_K141_SWFALL=1, test)" : "")
#endif
        + ", the static mesh table " + (MeshTable ? MeshKeep ? "ON + buffers kept (SHEPHERD_K141_MESHKEEP=1)" : "ON" : "off")
        + ", the owner-local Key Art refill " + Arm(K141Rows.Row("SHEPHERD_K141_KEYARTREFILL")) + " and uniform memo " + Arm(K141Rows.Row("SHEPHERD_K141_KEYARTMEMO"))
        + "; the profiler's world-pass sub-zones " + (Diag.K7Prof.Sub ? "ON" : Diag.K7Prof.On ? "off (SHEPHERD_K141_ZONES=0)" : "off (no profiler)")
        + " (SHEPHERD_K141_SCENEWALK=0 / SHEPHERD_K141_MESHTABLE=0 / SHEPHERD_K141_KEYARTREFILL=0 / SHEPHERD_K141_KEYARTMEMO=0 / SHEPHERD_K141_RENDER=0 = kit 14)";
}

/// <summary>Kit 14.1 render: the rows' environment switches alone -- no other type is touched, so any static initializer may read them
/// (Native/Objects.cs's GameObject setters do, from the first scene load on, without starting K141Render's own initializer early).</summary>
[ProfileOnly]
public static class K141Rows
{
    /// <summary>SHEPHERD_K141_RENDER: unset / anything but "0" = on.</summary>
    public static readonly bool Master = Environment.GetEnvironmentVariable("SHEPHERD_K141_RENDER") is not { } m || m.Trim() != "0";
    /// <summary>A row: the master on and its env line unset or anything but "0".</summary>
    internal static bool Row(string name)
    {
        if (!Master) return false;
        var v = Environment.GetEnvironmentVariable(name);
        return v is not { Length: > 0 } || v.Trim() != "0";
    }
    /// <summary>SHEPHERD_K141_SCENEWALK's own line (K141Render.SceneWalk adds the check modes that turn the walk lists off): with it off the
    /// GameObject setters keep no scene / activeness epochs (NGameObject.SceneEpoch / ActiveEpoch), as in kit 14.</summary>
    public static readonly bool SceneWalkRow = Row("SHEPHERD_K141_SCENEWALK");
}
