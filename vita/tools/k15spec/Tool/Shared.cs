// Kit 15 studies: what the recorder (../Rec/Rec.cs) and the tool share. Keep the numbers in step with Rec.cs.
public static class Acts
{
    public const int RNG = 0, SPAWN = 1, DESTROY = 2, SETACTIVE = 3, SETPARENT = 4, ENABLE = 5, ADDCOMP = 6, CORO_START = 7, CORO_STOP = 8, INVOKE = 9, MESSAGE = 10,
        EVENT = 11, DELEGATE = 12, AUDIO = 13, TWEEN = 14, PHYSQ = 15, LOG = 16, ALLOC = 17, UNKRECV = 18, TIMESET = 19, STATICW = 20, FIND = 21, LOCK = 22, WALL = 23, N = 24;
    public static readonly string[] Names = { "random draw", "spawn", "destroy", "SetActive", "SetParent", "enabled set", "AddComponent", "coroutine start", "coroutine stop", "Invoke",
        "message", "UnityEvent", "delegate call", "audio command", "tween command", "physics query", "log", "allocation", "receiver unknown", "time set", "library static write", "scene search", "lock", "wall-clock read" };
    public const int G_PHYS = 1, G_RNG = 2, G_STRUCT = 3, G_AUDIO = 4, G_TIME = 7, G_INPUT = 8;
}
/// <summary>What one call into code outside the instrumented assembly does, as far as its name tells (the tool's table; the study's model).</summary>
public enum Recv { None, R, W, TR, StructR, StructW, LiveR, ArrR, ArrW }
public struct Effect
{
    public Recv Recv; public int Act; public int GlobalR, GlobalW; public bool LibR, LibW; public bool Pure; public bool Arg0;   // Arg0: a static call whose first argument is the object touched
    /// <summary>A getter that makes the receiver its own copy on first use (Renderer.material / .materials, MeshFilter.mesh): the recorder
    /// counts a spawn when the call returns an object it had not seen this receiver return (Rec.CG; the instrumenter hooks the result).</summary>
    public bool CopyGet;
    public static Effect P => new Effect { Pure = true, Act = -1 };
}
public static class Model
{
    static readonly string[] ReadPrefixes = { "get_", "Get", "Is", "Has", "Contains", "TryGet", "Find", "IndexOf", "LastIndexOf", "Compare", "Equals", "op_", "To", "Peek", "Exists", "Evaluate",
        "Sample", "Can", "Any", "All", "Count", "First", "Last", "Max", "Min", "Sum", "Where", "Select", "OrderBy", "Lookup", "Calculate", "Calc", "World", "Screen", "Viewport", "Inverse", "Transform", "Closest", "Raycast", "Overlap", "Distance" };
    public static bool ReadLike(string n) { foreach (var p in ReadPrefixes) if (n.StartsWith(p, StringComparison.Ordinal)) return true; return false; }
    static readonly HashSet<string> PureTypes = new() { "System.String", "System.Object", "System.Math", "System.MathF", "UnityEngine.Mathf", "System.Type", "System.Enum", "System.Convert", "System.BitConverter",
        "System.Runtime.CompilerServices.RuntimeHelpers", "System.Delegate", "System.MulticastDelegate", "System.Exception", "System.Nullable", "System.EventArgs", "System.Char", "System.Activator",
        "System.Collections.Generic.EqualityComparer`1", "System.Collections.Generic.Comparer`1", "System.ValueType", "System.Array/Empty", "System.GC", "System.Attribute", "System.Reflection.MemberInfo",
        "System.IDisposable", "System.Threading.Thread", "System.StringComparer", "System.Globalization.CultureInfo", "System.IO.Path", "System.Text.Encoding",
        "UnityEngine.WaitForSeconds", "UnityEngine.WaitForEndOfFrame", "UnityEngine.WaitForFixedUpdate", "UnityEngine.WaitForSecondsRealtime", "UnityEngine.WaitUntil", "UnityEngine.WaitWhile",
        "UnityEngine.YieldInstruction", "UnityEngine.CustomYieldInstruction", "UnityEngine.LayerMask", "System.Runtime.CompilerServices.AsyncTaskMethodBuilder", "System.NotSupportedException",
        "System.Environment", "System.Runtime.InteropServices.Marshal", "System.Threading.Volatile", "UnityEngine.GeometryUtility", "UnityEngine.ColorUtility", "UnityEngine.RectTransformUtility",
        "UnityEngine.Bounds", "UnityEngine.Rect", "UnityEngine.AnimationCurve/Static" };
    static readonly HashSet<string> PureNames = new() { "PropertyToID", "StringToHash", "NameToLayer", "LayerToName", "NameToID" };
    static readonly HashSet<string> TrWorld = new() { "get_position", "get_rotation", "get_eulerAngles", "get_lossyScale", "get_localToWorldMatrix", "get_worldToLocalMatrix", "get_up", "get_right", "get_forward",
        "TransformPoint", "TransformDirection", "TransformVector", "InverseTransformPoint", "InverseTransformDirection", "InverseTransformVector", "get_root", "IsChildOf" };
    static readonly HashSet<string> TrStruct = new() { "SetParent", "set_parent", "SetSiblingIndex", "SetAsFirstSibling", "SetAsLastSibling", "DetachChildren" };
    static readonly HashSet<string> BaseStructR = new() { "get_transform", "get_gameObject", "GetComponent", "GetComponents", "GetComponentInChildren", "GetComponentsInChildren", "GetComponentInParent",
        "GetComponentsInParent", "TryGetComponent", "get_name", "get_tag", "CompareTag", "GetInstanceID", "get_enabled", "get_isActiveAndEnabled", "get_activeSelf", "get_activeInHierarchy", "get_layer",
        "get_hideFlags", "GetHashCode", "Equals", "ToString", "get_scene", "get_isStatic", "get_rectTransform", "get_useGUILayout" };

    // Kit 15 studies verify round (finding 5): calls that make an ENGINE object -- it gets the next instance id, handed out in creation order, so
    // they are spawns by kit 7's rule (the call made with `newobj` on a UnityEngine.Object type, and these static makers) -- and reads of a clock
    // that runs on its own (the wall clock, an audio / video playhead): a unit that reads one ahead of its turn reads another value, so it is
    // order-sensitive (the WALL act). Time.realtimeSinceStartup is the wall clock on the device's play clock (Mac drives: the frame clock's
    // virtual one, so the routes stay frame-exact); Time.time / unscaledTime / deltaTime are set once a frame (the engine's Time.BeginFrame):
    // ordinary inputs.
    static readonly HashSet<string> StaticMakers = new() { "UnityEngine.ScriptableObject::CreateInstance", "UnityEngine.Sprite::Create", "UnityEngine.Texture2D::CreateExternalTexture",
        "UnityEngine.RenderTexture::GetTemporary", "UnityEngine.Mesh::Instantiate" };
    static readonly HashSet<string> CopyGetters = new() { "UnityEngine.Renderer::get_material", "UnityEngine.Renderer::get_materials", "UnityEngine.MeshFilter::get_mesh" };
    static readonly HashSet<string> WallReads = new() { "UnityEngine.Time::get_realtimeSinceStartup", "UnityEngine.Time::get_realtimeSinceStartupAsDouble", "System.DateTime::get_Now",
        "System.DateTime::get_UtcNow", "System.DateTime::get_Today", "System.DateTimeOffset::get_Now", "System.DateTimeOffset::get_UtcNow", "System.Environment::get_TickCount",
        "System.Environment::get_TickCount64", "UnityEngine.AudioSource::get_time", "UnityEngine.AudioSource::get_timeSamples", "UnityEngine.Video.VideoPlayer::get_time",
        "UnityEngine.Video.VideoPlayer::get_frame", "UnityEngine.Video.VideoPlayer::get_clockTime" };

    /// <summary>type = the callee's declaring type (full name, generic arity kept), name = its name, valueType = a struct's method, isStatic;
    /// isCtor = a constructor (also a base constructor called from a derived one), isNew = the call is a `newobj` (a new object is made),
    /// engineObj = the type derives from UnityEngine.Object.</summary>
    public static Effect Classify(string type, string name, bool isStatic, bool valueType, bool isCtor, bool isNew = false, bool engineObj = false)
    {
        var e = new Effect { Act = -1 };
        if (type == "UnityEngine.Random" || type == "UnityEngine.Random/State") { e.Act = Acts.RNG; e.GlobalW = Acts.G_RNG; e.GlobalR = Acts.G_RNG; return e; }
        string tn = type + "::" + name;
        if (WallReads.Contains(tn)) { e.Act = Acts.WALL; e.GlobalR = type == "UnityEngine.AudioSource" ? Acts.G_AUDIO : type.StartsWith("UnityEngine.Video", StringComparison.Ordinal) ? 0 : Acts.G_TIME; if (!isStatic && !valueType) e.Recv = Recv.R; return e; }
        if (type == "System.Diagnostics.Stopwatch")
        {   // a stopwatch: a new one is private; Start / Stop / Restart / StartNew / an Elapsed read / GetTimestamp read the wall clock; Reset is a write of the object
            if (isCtor || name is "get_IsRunning" or "get_Frequency" or "get_IsHighResolution") return Effect.P;
            if (name == "Reset") { e.Recv = Recv.W; return e; }
            e.Act = Acts.WALL; e.GlobalR = Acts.G_TIME; if (!isStatic) e.Recv = name.StartsWith("get_", StringComparison.Ordinal) ? Recv.R : Recv.W; return e;
        }
        if (isNew && engineObj && type != "UnityEngine.GameObject") { e.Act = Acts.SPAWN; return e; }   // new Material / Texture2D / Mesh / RenderTexture ...: an engine object, its id in creation order
        if (StaticMakers.Contains(tn)) { e.Act = Acts.SPAWN; return e; }
        if (CopyGetters.Contains(tn) && !isStatic) { e.Recv = Recv.R; e.CopyGet = true; return e; }
        if (valueType && !type.StartsWith("FMOD", StringComparison.Ordinal) && !type.StartsWith("DG.Tweening", StringComparison.Ordinal)) return Effect.P;
        if (PureTypes.Contains(type) || (isStatic && PureNames.Contains(name))) return Effect.P;
        if (type.StartsWith("System.Threading.Monitor", StringComparison.Ordinal) || type == "System.Threading.Interlocked") { e.Act = Acts.LOCK; return e; }
        if (type.StartsWith("FMOD", StringComparison.Ordinal) || type.StartsWith("UnityEngine.Audio", StringComparison.Ordinal))
        { if (ReadLike(name) && !isCtor) { e.GlobalR = Acts.G_AUDIO; return e; } e.Act = Acts.AUDIO; e.GlobalW = Acts.G_AUDIO; return e; }
        if (type.StartsWith("DG.Tweening", StringComparison.Ordinal))
        { if ((name.StartsWith("Is", StringComparison.Ordinal) || name.StartsWith("get_", StringComparison.Ordinal) || name.StartsWith("Get", StringComparison.Ordinal)) && !isCtor) { e.Recv = isStatic ? Recv.None : Recv.R; e.LibR = isStatic; return e; } e.Act = Acts.TWEEN; e.Recv = isStatic || valueType ? Recv.None : Recv.W; return e; }
        if (type == "UnityEngine.Debug" || type == "UnityEngine.Logger") { e.Act = Acts.LOG; return e; }
        if (type == "UnityEngine.Time") { if (name.StartsWith("set_", StringComparison.Ordinal)) { e.GlobalW = Acts.G_TIME; e.Act = Acts.TIMESET; } else e.GlobalR = Acts.G_TIME; return e; }
        if (type == "UnityEngine.Input" || type.StartsWith("Rewired.", StringComparison.Ordinal) || type.StartsWith("UnityEngine.InputSystem", StringComparison.Ordinal))
        { if (ReadLike(name)) e.GlobalR = Acts.G_INPUT; else e.GlobalW = Acts.G_INPUT; return e; }
        if (type == "UnityEngine.Physics2D" || type == "UnityEngine.Physics")
        {
            if (name.Contains("cast", StringComparison.OrdinalIgnoreCase) || name.StartsWith("Overlap", StringComparison.Ordinal) || name.StartsWith("GetContacts", StringComparison.Ordinal) || name.StartsWith("IsTouching", StringComparison.Ordinal) || name.StartsWith("Distance", StringComparison.Ordinal) || name.StartsWith("ClosestPoint", StringComparison.Ordinal))
            { e.Act = Acts.PHYSQ; e.GlobalR = Acts.G_PHYS; return e; }
            if (ReadLike(name)) e.GlobalR = Acts.G_PHYS; else e.GlobalW = Acts.G_PHYS; return e;
        }
        if (type.StartsWith("UnityEngine.Rigidbody", StringComparison.Ordinal) || type.StartsWith("UnityEngine.Collider", StringComparison.Ordinal) || (type.StartsWith("UnityEngine.", StringComparison.Ordinal) && type.EndsWith("Collider2D", StringComparison.Ordinal)))
        {
            if (!isStatic && BaseStructR.Contains(name)) { e.Recv = Recv.StructR; return e; }
            if (name.Contains("Cast", StringComparison.Ordinal) || name.StartsWith("Overlap", StringComparison.Ordinal) || name.StartsWith("IsTouching", StringComparison.Ordinal) || name.StartsWith("GetContacts", StringComparison.Ordinal)) { e.Act = Acts.PHYSQ; e.GlobalR = Acts.G_PHYS; e.Recv = Recv.R; return e; }
            if (ReadLike(name)) { e.Recv = Recv.R; return e; }
            e.Recv = Recv.W; e.GlobalW = Acts.G_PHYS; if (name == "set_enabled") e.Act = Acts.ENABLE; return e;
        }
        if (type == "UnityEngine.Object")
        {
            switch (name)
            {
                case "Instantiate": e.Act = Acts.SPAWN; e.GlobalW = Acts.G_STRUCT; return e;
                case "Destroy": e.Act = Acts.DESTROY; return e;   // (deferred to the frame's end: nothing in the frame's scripts sees it)
                case "DestroyImmediate": e.Act = Acts.DESTROY; e.GlobalW = Acts.G_STRUCT; e.Recv = Recv.StructW; e.Arg0 = true; return e;
                case "DontDestroyOnLoad": e.Act = Acts.SETPARENT; e.GlobalW = Acts.G_STRUCT; return e;
                case "op_Implicit": case "op_Equality": case "op_Inequality": e.Recv = Recv.LiveR; e.Arg0 = true; return e;
            }
            if (name.StartsWith("FindObject", StringComparison.Ordinal) || name.StartsWith("FindAnyObject", StringComparison.Ordinal) || name.StartsWith("FindFirstObject", StringComparison.Ordinal)) { e.Act = Acts.FIND; e.GlobalR = Acts.G_STRUCT; return e; }
            if (!isStatic && BaseStructR.Contains(name)) { e.Recv = Recv.StructR; return e; }
            if (!isStatic) { e.Recv = ReadLike(name) ? Recv.StructR : Recv.StructW; return e; }
            return Effect.P;
        }
        if (type == "UnityEngine.GameObject")
        {
            if (isCtor) { e.Act = Acts.SPAWN; e.GlobalW = Acts.G_STRUCT; return e; }
            if (isStatic) { e.Act = Acts.FIND; e.GlobalR = Acts.G_STRUCT; return e; }
            if (name == "SetActive") { e.Act = Acts.SETACTIVE; e.Recv = Recv.StructW; e.GlobalW = Acts.G_STRUCT; return e; }
            if (name == "AddComponent") { e.Act = Acts.ADDCOMP; e.Recv = Recv.StructW; e.GlobalW = Acts.G_STRUCT; return e; }
            if (name is "SendMessage" or "BroadcastMessage" or "SendMessageUpwards") { e.Act = Acts.MESSAGE; return e; }
            e.Recv = ReadLike(name) ? Recv.StructR : Recv.StructW; return e;
        }
        if (type is "UnityEngine.MonoBehaviour" or "UnityEngine.Behaviour" or "UnityEngine.Component")
        {
            if (name.StartsWith("StartCoroutine", StringComparison.Ordinal)) { e.Act = Acts.CORO_START; return e; }
            if (name.StartsWith("StopCoroutine", StringComparison.Ordinal) || name == "StopAllCoroutines") { e.Act = Acts.CORO_STOP; return e; }
            if (name is "Invoke" or "InvokeRepeating" or "CancelInvoke" or "IsInvoking") { e.Act = Acts.INVOKE; return e; }
            if (name is "SendMessage" or "BroadcastMessage" or "SendMessageUpwards") { e.Act = Acts.MESSAGE; return e; }
            if (name == "set_enabled") { e.Act = Acts.ENABLE; e.Recv = Recv.StructW; e.GlobalW = Acts.G_STRUCT; return e; }
            if (isCtor) return Effect.P;
            e.Recv = ReadLike(name) ? Recv.StructR : Recv.StructW; return e;
        }
        if (type == "UnityEngine.Transform" || type == "UnityEngine.RectTransform")
        {
            if (isStatic || isCtor) return Effect.P;
            if (TrStruct.Contains(name)) { e.Act = Acts.SETPARENT; e.Recv = Recv.W; e.GlobalW = Acts.G_STRUCT; return e; }
            if (TrWorld.Contains(name)) { e.Recv = Recv.TR; return e; }
            if (BaseStructR.Contains(name)) { e.Recv = Recv.StructR; return e; }
            if (name is "Find" or "GetChild" or "get_childCount" or "get_parent" or "GetSiblingIndex" or "GetEnumerator") { e.Recv = Recv.StructR; return e; }
            e.Recv = ReadLike(name) ? Recv.R : Recv.W; return e;
        }
        if (type.StartsWith("UnityEngine.Events.UnityEvent", StringComparison.Ordinal)) { if (name == "Invoke") { e.Act = Acts.EVENT; e.Recv = Recv.R; return e; } e.Recv = ReadLike(name) ? Recv.R : Recv.W; return e; }
        if (type == "System.Linq.Enumerable") { e.Recv = Recv.R; e.Arg0 = true; return e; }
        if (isStatic && type.EndsWith("Extensions", StringComparison.Ordinal)) { e.Recv = ReadLike(name) ? Recv.R : Recv.W; e.Arg0 = true; return e; }   // (an extension method: its first argument is the object)
        if (type == "System.Array" && isStatic) { e.Recv = name is "IndexOf" or "LastIndexOf" or "BinarySearch" or "Exists" or "Find" or "FindIndex" or "Copy" or "ConstrainedCopy" or "TrueForAll" ? Recv.ArrR : Recv.ArrW; e.Arg0 = true; return e; }
        if (isCtor) return Effect.P;   // (a new library object: private until stored somewhere, and the store is recorded)
        if (isStatic) { if (ReadLike(name)) e.LibR = true; else e.LibW = true; return e; }
        if (BaseStructR.Contains(name) && type.StartsWith("UnityEngine.", StringComparison.Ordinal)) { e.Recv = Recv.StructR; return e; }
        if (name == "set_enabled" && type.StartsWith("UnityEngine.", StringComparison.Ordinal)) { e.Recv = Recv.W; e.Act = Acts.ENABLE; return e; }
        e.Recv = ReadLike(name) ? Recv.R : Recv.W; return e;
    }
}
