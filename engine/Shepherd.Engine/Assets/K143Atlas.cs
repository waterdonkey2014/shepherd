using System.Collections;
using System.Reflection;
using System.Runtime.CompilerServices;
using Shepherd.Assets;
using Shepherd.Engine.Native;
using UPPtr = Shepherd.Assets.PPtr;

namespace Shepherd.Engine.Assets;

/// <summary>Kit 14.3 ui (SHEPHERD_K143_ATLAS, default on; =0 = kit 14.2): Unity's late-binding sprite atlases.
///
/// A sprite packed into a SpriteAtlas whose "Include in Build" is off is stored with no atlas pointer (m_SpriteAtlas null) and no texture in
/// its own render data -- only the atlas's tag (m_AtlasTags) and its key into the atlas's render-data map (m_RenderDataKey). Unity asks the
/// game for such an atlas through SpriteAtlasManager.atlasRequested(tag, Register) (the managed RequestAtlas; with no listener Unity logs
/// "SpriteAtlasManager.atlasRequested wasn't listened to while &lt;tag&gt; requested."); the game loads the atlas however it likes and hands it
/// to Register, which binds every waiting sprite of that tag to the atlas's render data (texture, texture rect, packing) and then raises
/// atlasRegistered (the managed PostRegisteredAtlas: uGUI's Image rebuilds the textureless images it tracks, SpriteAtlas.CanBindTo deciding
/// which). A sprite of a registered tag that loads later binds at once, with no request.
///
/// Before this the engine had none of it: such sprites kept a null texture, uGUI drew them with no texture (Image.mainTexture = the sprite's
/// null texture), and the GL backend drew that as a solid rectangle of the vertex colour where the picture should be.
///
/// Here: <see cref="Created"/> (Loader.CreateSprite, a sprite with no texture) notes a late sprite, its tags and its key, or binds it to a
/// registered atlas of one of its tags. The requests are made at the next frame start (<see cref="FrameStart"/>, main thread): once per tag that
/// got a new waiting sprite since the last start and is not registered (Unity asks when the sprite loads -- in its integration step; asking
/// here, outside the loader, never runs game code inside an asset load the game itself is in the middle of; the game's answer is asynchronous
/// either way). <see cref="Register"/> reads the atlas's m_Tag and m_RenderDataMap (the record's tree, read once), binds the waiting sprites
/// with Loader.CreateSprite's own render-data statements (<see cref="Loader.ApplyRenderData"/>: an atlas sprite of an included atlas gets
/// exactly these fields), then calls PostRegisteredAtlas. <see cref="CanBindTo"/>: the atlas's tag is one of the sprite's tags and the sprite's
/// key is in its map. A render-data map is found by the loader's own rule (<see cref="Find"/>). A map read (Register's, or one re-read for a
/// late sprite of a registered tag) is kept to the next frame start, so a run of sprites loaded in one frame reads it once. A geometry the
/// engine had derived from the unbound sprite (EnsureGeometry: its uvs over a missing texture) is dropped at the bind and derived again from
/// the bound fields on its next use (the draw caches key on the arrays' and the texture's references, both new).</summary>
[ProfileOnly]
public static class K143Atlas
{
    public static readonly bool On = Runtime.K143Settings.Master && Environment.GetEnvironmentVariable("SHEPHERD_K143_ATLAS") != "0";
    /// <summary>Work is waiting for the next frame start (a request, or a frame's kept maps to drop): one bool test there.</summary>
    public static bool Pending;

    sealed class Waiting { public NSprite Sprite; public TypeTreeObject Key; public string[] Tags; }
    sealed class Reg { public NObj Atlas; public string Tag; public SerializedFile File; public IList Map; public Dictionary<string, TypeTreeObject> Index; public object GuidKeys; }
    static readonly Dictionary<string, List<Waiting>> _wait = new(StringComparer.Ordinal);
    static readonly Dictionary<string, Reg> _reg = new(StringComparer.Ordinal);   // per tag: the first atlas registered under it (no map kept)
    static readonly List<string> _ask = new();
    /// <summary>Every late sprite's tags and key as read at its load (CanBindTo answers from them without re-reading the sprite's record).</summary>
    static readonly ConditionalWeakTable<NSprite, Waiting> _info = new();
    /// <summary>Atlas maps read in this frame (Register's; one re-read for a late sprite of a registered tag): dropped at the next frame start.</summary>
    static readonly List<Reg> _frameMaps = new();
    static Reg _now;   // the registration Register is announcing (its map read), else null
    static readonly object _lk = new();   // (the loader runs on the main thread; the lock makes a load on another thread safe too)
    static long _late, _boundAtLoad, _boundAtRegister, _notInMap, _requests, _unheard, _registers, _geomReset, _mapReads, _mapReuse, _canBind, _canBindNow, _canBindReads;
    static bool _said;

    /// <summary>Loader.CreateSprite: a sprite whose render data has no texture. Late-binding = no atlas pointer and at least one atlas tag.</summary>
    internal static void Created(NSprite sp, TypeTreeObject d)
    {
        if (d == null || !(d.TryGet("m_AtlasTags", out var tv) && tv is IList tl && tl.Count > 0)) return;
        if (d.TryGet("m_SpriteAtlas", out var ap) && ap is UPPtr p && !p.IsNull) return;   // (an included atlas the loader did not find: not this rule)
        var tags = new string[tl.Count]; for (int i = 0; i < tags.Length; i++) tags[i] = tl[i] as string ?? "";
        var key = d.TryGet("m_RenderDataKey", out var kv) ? kv as TypeTreeObject : null;
        lock (_lk) CreatedLocked(sp, tags, key);
    }
    static void CreatedLocked(NSprite sp, string[] tags, TypeTreeObject key)
    {
        _late++;
        if (!_said) { _said = true; Log.Info($"[k143] late-binding sprite atlases ON: the first such sprite '{sp.Name}' (tag '{tags[0]}'); requested at the next frame start through SpriteAtlasManager.atlasRequested, bound at SpriteAtlasManager.Register (SHEPHERD_K143_ATLAS=0: never requested, the sprites stay textureless = kit 14.2)"); }
        var w = new Waiting { Sprite = sp, Key = key, Tags = tags };
        if (!_info.TryGetValue(sp, out _)) _info.Add(sp, w);
        foreach (var tag in tags)
            if (_reg.TryGetValue(tag, out var r) && Find(MapOf(r), key) is { } rd) { Bind(sp, r, rd); _boundAtLoad++; return; }
        foreach (var tag in tags)
        {
            if (!_wait.TryGetValue(tag, out var l)) _wait[tag] = l = new List<Waiting>();
            if (l.Count >= 64 && (l.Count & (l.Count - 1)) == 0) l.RemoveAll(x => x.Sprite.Destroyed);   // (prune at powers of two: an atlas never registered cannot pin every sprite of its tag)
            l.Add(w);
            if (!_reg.ContainsKey(tag) && !_ask.Contains(tag)) { _ask.Add(tag); Pending = true; }
        }
    }

    static MethodInfo _request, _post;
    static string Ms(long t0) => ((System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " ms";
    static MethodInfo Mgr(string name) => typeof(UnityEngine.Sprite).Assembly.GetType("UnityEngine.U2D.SpriteAtlasManager")?.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public);

    /// <summary>The frame start (main thread): the last frame's kept maps dropped; the managed SpriteAtlasManager.RequestAtlas(tag) for every tag
    /// noted since the last start.</summary>
    public static void FrameStart()
    {
        if (Environment.CurrentManagedThreadId != Impl.Core.MainThread) return;
        string[] ask;
        lock (_lk) { Pending = false; _frameMaps.Clear(); if (_ask.Count == 0) return; ask = _ask.ToArray(); _ask.Clear(); }
        _request ??= Mgr("RequestAtlas");
        foreach (var tag in ask)
        {
            int n;
            lock (_lk) { if (_reg.ContainsKey(tag)) continue; n = _wait.TryGetValue(tag, out var l) ? l.Count : 0; }   // (registered since it was noted: no request)
            _requests++;
            bool heard; long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            try { heard = _request?.Invoke(null, new object[] { tag }) is true; }
            catch (Exception e) { Log.Exception(e is TargetInvocationException t && t.InnerException != null ? t.InnerException : e, $"[k143] SpriteAtlasManager.RequestAtlas('{tag}')"); heard = true; }
            if (!heard) { _unheard++; Log.Warn($"SpriteAtlasManager.atlasRequested wasn't listened to while {tag} requested."); }
            Log.Info($"[k143] f{Runtime.Time.FrameCount}: atlas '{tag}' requested ({n} sprite(s) waiting); {(heard ? "the game's handler has it" : "no handler (Unity's warning above)")} ({Ms(t0)} incl. the handler{(_reg.ContainsKey(tag) ? " and the register it made" : "")})");
        }
    }

    /// <summary>SpriteAtlasManager.Register(SpriteAtlas) (internal static extern in Unity; the delegate the game's handler calls).</summary>
    [Icall("UnityEngine.U2D.SpriteAtlasManager::Register")]
    static object Register(object[] a)
    {
        if (!On) return null;
        var atlas = Objects.Get(a[0]);
        if (atlas == null) return null;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        var t = atlas.SourceTree(transient: true);
        var tag = t != null && t.TryGet("m_Tag", out var tg) ? tg as string : null;
        if (tag == null) { Log.Warn($"[k143] SpriteAtlasManager.Register: '{atlas.Name}' has no tag in its record: nothing bound"); return null; }
        _registers++;
        // this atlas's map for the binds below, for CanBindTo while atlasRegistered runs, and for a late sprite of the tag loaded later in this
        // frame (kept to the next frame start); the registration kept for the tag is the first atlas registered under it (no map)
        var r = new Reg { Atlas = atlas, Tag = tag, File = atlas.SourceFile as SerializedFile, Map = t.TryGet("m_RenderDataMap", out var mv) ? mv as IList : null };
        r.Index = IndexOf(r.Map, out r.GuidKeys);
        int bound = 0, missing = 0, gone = 0; var names = new System.Text.StringBuilder();
        lock (_lk)
        {
        if (!_reg.ContainsKey(tag)) _reg[tag] = new Reg { Atlas = atlas, Tag = tag, File = r.File };
        _now = r;
        _frameMaps.Add(r); Pending = true;
        if (_wait.TryGetValue(tag, out var l))
        {
            foreach (var w in l)
            {
                if (w.Sprite.Destroyed) { gone++; continue; }
                if (w.Sprite.Texture != null) continue;   // (bound through another of its tags)
                if (Find(r, w.Key) is { } rd) { Bind(w.Sprite, r, rd); if (bound++ < 8) names.Append(bound == 1 ? " (" : ", ").Append('\'').Append(w.Sprite.Name).Append('\''); } else { missing++; _notInMap++; }
            }
            _wait.Remove(tag);
            _boundAtRegister += bound;
        }
        }
        Log.Info($"[k143] f{Runtime.Time.FrameCount}: atlas '{tag}' ('{atlas.Name}', {r.Map?.Count ?? 0} sprites in its map) registered by the game: {bound} waiting sprite(s) bound{(bound > 0 ? names.Append(bound > 8 ? ", ...)" : ")").ToString() : "")}, {missing} not in its map, {gone} destroyed before; so far {_late} late sprites, {_boundAtLoad} bound at load to a registered atlas ({_mapReads} map re-read(s), {_mapReuse} from a map read in the same frame), {_boundAtRegister} at a register, {_requests} request(s), {_geomReset} derived geometr(ies) dropped; {Ms(t0)} before atlasRegistered");
        _post ??= Mgr("PostRegisteredAtlas");
        long c0 = _canBind, n0 = _canBindNow, r0 = _canBindReads, t1 = System.Diagnostics.Stopwatch.GetTimestamp();
        try { _post?.Invoke(null, new object[] { atlas.Managed }); }
        catch (Exception e) { Log.Exception(e is TargetInvocationException ti && ti.InnerException != null ? ti.InnerException : e, "[k143] SpriteAtlasManager.PostRegisteredAtlas"); }
        finally { _now = null; }
        if (_canBind > c0) Log.Info($"[k143] f{Runtime.Time.FrameCount}: atlasRegistered '{tag}': {_canBind - c0} CanBindTo call(s), {_canBindNow - n0} answered from the register's map, {_canBindReads - r0} record read(s); {Ms(t1)} in the handlers");
        return null;
    }

    /// <summary>SpriteAtlas.CanBindTo(Sprite): the atlas's tag is one of the sprite's atlas tags and the sprite's render-data key is in the atlas's
    /// map. Inside Register's atlasRegistered (uGUI asks once per tracked textureless image) the atlas's tag and map are the register's and a late
    /// sprite's tags and key are the ones read at its load: no record is read. Otherwise the records are read as before.</summary>
    [Icall("UnityEngine.U2D.SpriteAtlas::CanBindTo")]
    static object CanBindTo(object[] a)
    {
        var atlas = Objects.Get(a[0]); var sp = Objects.Get(a[1]) as NSprite;
        if (atlas == null || sp == null) return false;
        _canBind++;
        var now = _now; Reg map;
        if (now != null && ReferenceEquals(now.Atlas, atlas)) { map = now; _canBindNow++; }
        else
        {
            var at = atlas.SourceTree(transient: true); _canBindReads++;
            if (at == null || !(at.TryGet("m_Tag", out var tg) && tg is string ts)) return false;
            map = new Reg { Tag = ts, Map = at.TryGet("m_RenderDataMap", out var mv) ? mv as IList : null };
            map.Index = IndexOf(map.Map, out map.GuidKeys);
        }
        TypeTreeObject key;
        Waiting w; bool known; lock (_lk) known = _info.TryGetValue(sp, out w);
        if (known) { if (Array.IndexOf(w.Tags, map.Tag) < 0) return false; key = w.Key; }
        else
        {
            var st = sp.SourceTree(transient: true); _canBindReads++;
            if (st == null || !(st.TryGet("m_AtlasTags", out var tv) && tv is IList tl) || !tl.Contains(map.Tag)) return false;
            key = st.TryGet("m_RenderDataKey", out var kv) ? kv as TypeTreeObject : null;
        }
        return Find(map, key) != null;
    }

    /// <summary>A registration with its atlas's render-data map: as Register read it this frame, a map re-read this frame, or re-read now from the
    /// atlas's record (kept to the next frame start: a run of late sprites of the tag loaded in one frame reads it once).</summary>
    static Reg MapOf(Reg r)
    {
        if (r.Map != null) return r;
        foreach (var m in _frameMaps) if (ReferenceEquals(m.Atlas, r.Atlas)) { _mapReuse++; return m; }
        var t = r.Atlas.Destroyed ? null : r.Atlas.SourceTree(transient: true);
        _mapReads++;
        var map = t != null && t.TryGet("m_RenderDataMap", out var mv) ? mv as IList : null;
        var k = new Reg { Atlas = r.Atlas, Tag = r.Tag, File = r.File, Map = map };
        k.Index = IndexOf(map, out k.GuidKeys);
        _frameMaps.Add(k); Pending = true;
        return k;
    }

    static void Bind(NSprite sp, Reg r, TypeTreeObject rd)
    {
        if (sp.Vertices != null) { sp.Vertices = null; sp.Uv = null; sp.Triangles = null; _geomReset++; }   // (derived over the missing texture: derived again on its next use)
        Loader.ApplyRenderData(sp, r.File, rd);
        if (sp.TextureRect.width <= 0) sp.TextureRect = sp.Rect;
#if !SHEPHERD_EBOOT
        if (sp.Texture != null) _boundTex.Add(sp.Texture);   // (Mac tests: RenderCheck's SHEPHERD_STREAM_HASH_LOCAL column)
#endif
    }

    /// <summary>The render data of a key, by Loader.CreateSprite's rule: with SHEPHERD_K10 create programs on (TreeIdx.On), the atlas's map indexed
    /// (the first entry of each key, the key as its canonical string) when the map has that form AND the sprite's key has it (Loader.AtlasKey
    /// with the map's shared key list); otherwise the first entry Loader.KeyEq matches (the loader's walk) -- also when the map is indexed but the
    /// key is of another form (a key read from another source than the map's).</summary>
    static TypeTreeObject Find(Reg r, TypeTreeObject key)
    {
        if (key == null || r.Map == null) return null;
        if (r.Index != null && Loader.AtlasKey(key, r.GuidKeys) is { } k) return r.Index.TryGetValue(k, out var e) ? (e.TryGet("second", out var s) ? s as TypeTreeObject : null) : null;
        foreach (var o in r.Map) if (o is TypeTreeObject e2 && e2.TryGet("first", out var f) && Loader.KeyEq(f as TypeTreeObject, key)) return e2.TryGet("second", out var s2) ? s2 as TypeTreeObject : null;
        return null;
    }
    /// <summary>Loader.AtlasIndexOf's index (the same rules), or null: no index (TreeIdx off) or a map not of that form.</summary>
    static Dictionary<string, TypeTreeObject> IndexOf(IList map, out object guidKeys)
    {
        guidKeys = null;
        if (map == null || !TreeIdx.On) return null;
        var ix = new Dictionary<string, TypeTreeObject>(StringComparer.Ordinal);
        foreach (var o in map)
        {
            if (o is not TypeTreeObject e) continue;
            if (!e.TryGet("first", out var fo) || fo is not TypeTreeObject a) continue;
            if (!a.TryGet("first", out var go) || go is not TypeTreeObject g) return null;
            if (guidKeys == null) { guidKeys = g.Keys; if (g.Keys.Distinct().Count() != g.Keys.Count) return null; }
            else if (!ReferenceEquals(guidKeys, g.Keys)) return null;
            var k = Loader.AtlasKey(a, guidKeys);
            if (k == null) return null;
            ix.TryAdd(k, e);
        }
        return guidKeys == null ? null : ix;
    }

#if !SHEPHERD_EBOOT
    // ---- Mac test driver hooks (Diag/K6Probe "latebind ..."; not in the eboots) ----
    static readonly HashSet<NTexture> _boundTex = new();
    /// <summary>The backend handles the textures bound so far have now (RenderCheck's SHEPHERD_STREAM_HASH_LOCAL count; any thread).</summary>
    internal static HashSet<IntPtr> TestTexHandles()
    {
        var h = new HashSet<IntPtr>();
        lock (_lk) foreach (var t in _boundTex) { if (t.Cached && t.CacheH != IntPtr.Zero) h.Add(t.CacheH); if (t.CachedSdf && t.CacheHSdf != IntPtr.Zero) h.Add(t.CacheHSdf); }
        return h;
    }
    /// <summary>The sprites waiting for an atlas (every tag), distinct.</summary>
    internal static List<NSprite> TestWaiting() { lock (_lk) return _wait.Values.SelectMany(l => l).Select(w => w.Sprite).Where(s => !s.Destroyed).Distinct().ToList(); }
    /// <summary>The atlas registered under a tag, or null.</summary>
    internal static NObj TestAtlas(string tag) { lock (_lk) return _reg.TryGetValue(tag, out var r) ? r.Atlas : null; }
    internal static string TestCounts() => $"late {_late}, bound at load {_boundAtLoad} ({_mapReads} map re-reads, {_mapReuse} from a map read this frame), bound at a register {_boundAtRegister}, not in map {_notInMap}, derived geometries dropped {_geomReset}, CanBindTo {_canBind} ({_canBindNow} from the register's map, {_canBindReads} record reads)";
    /// <summary>An atlas's record as read now (the caller compares entries of one read).</summary>
    internal static TypeTreeObject TestTree(NObj atlas) => atlas.SourceTree(transient: true);
    /// <summary>The render data Find gives a key in an atlas tree's map: through the index rule (walk = false) or the KeyEq walk only (walk = true).</summary>
    internal static TypeTreeObject TestFind(TypeTreeObject atlasTree, TypeTreeObject key, bool walk, out bool indexed)
    {
        var r = new Reg { Map = atlasTree != null && atlasTree.TryGet("m_RenderDataMap", out var mv) ? mv as IList : null };
        if (!walk) r.Index = IndexOf(r.Map, out r.GuidKeys);
        indexed = r.Index != null;
        return Find(r, key);
    }
    /// <summary>The map entries' keys of an atlas tree.</summary>
    internal static List<TypeTreeObject> TestKeys(TypeTreeObject atlasTree) => atlasTree != null && atlasTree.TryGet("m_RenderDataMap", out var mv) && mv is IList l ? l.OfType<TypeTreeObject>().Select(e => e.TryGet("first", out var f) ? f as TypeTreeObject : null).Where(k => k != null).ToList() : new();
    /// <summary>A late sprite's key as read at its load (null if not a late sprite).</summary>
    internal static TypeTreeObject TestKeyOf(NSprite sp) { lock (_lk) return _info.TryGetValue(sp, out var w) ? w.Key : null; }
#endif
}
