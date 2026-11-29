namespace Shepherd.Engine.Runtime;

/// <summary>kit #4 New Game scope (vita/notes/kit4-intro-plan.md section 5): the intro does not fit in the Vita's memory yet (its
/// Follower skeleton data alone runs the 124 MiB GC heap out while it is read), so a kit #4 app ends the session cleanly -- green, the
/// way SHEPHERD_STOP_AT ends a run -- at the moment the game asks for the intro scene, instead of a load that cannot finish. Without
/// the stop the game would go on into the intro's load: with the kit #4 `newgame` pack that is MISSING-from-pack errors, failed
/// Addressables preloads and an endless loading screen; with the `intro` pack, the memory guard's red END.
/// The trigger is the game's own announcement, the earliest moment the engine learns the destination: its transition logs
/// "Loading scene &lt;name&gt;" when the fade starts (f2916 of the New Game route) and "SceneToLoad&lt;name&gt;" after the buffer scene,
/// both before anything of the scene is requested; a LoadSceneAsync of the scene itself is the fallback (a game that logs neither).
/// SHEPHERD_STOP_SCENE (env file): unset = "Game Biome Intro" in the Vita profile (nothing in an app the host marks as played through,
/// see WalkPassed), nothing on the Mac default; empty or 0 = no stop
/// (the intro's load runs, for measurement); any other text = the scene name to stop at. Only ends the session: no game state changes.
/// [ProfileOnly]: reads no property-bag keys (its literals stay out of the V3 diet's scan).</summary>
[ProfileOnly]
public static class SceneStop
{
    /// <summary>The host's word (SHEPHERD_K15_WALK_PASSED; "k15" is a leftover build label): "1" = this app has been played through
    /// on the device, so an unset SHEPHERD_STOP_SCENE means no stop -- a start without an env file plays on, as on the PC; "0" = it has,
    /// but the env file switched that off (SHEPHERD_K15_PLAINSTART=0 on the Vita host); unset = it has not: the default stop stays.
    /// SHEPHERD_STOP_SCENE=&lt;scene&gt; stops any app at that scene.</summary>
    static readonly string WalkPassedRaw = Environment.GetEnvironmentVariable("SHEPHERD_K15_WALK_PASSED");
    static readonly bool WalkPassed = WalkPassedRaw == "1";
    static readonly string Scene = Environment.GetEnvironmentVariable("SHEPHERD_STOP_SCENE") is { } v
        ? (v.Trim() is "0" or "off" ? "" : v.Trim()) : (Profile.Vita && !WalkPassed ? "Game Biome Intro" : "");
    public static bool Hit { get; private set; }

    /// <summary>A Debug.Log line of the game (Impl/AppIcalls Internal_Log).</summary>
    public static void OnGameLog(string msg)
    {
        if (Scene.Length == 0 || Hit || msg == null || !msg.Contains(Scene, StringComparison.Ordinal)) return;
        if (msg.Contains("Loading scene", StringComparison.Ordinal) || msg.Contains("SceneToLoad", StringComparison.Ordinal)) Stop($"the game announced the scene ('{msg}')");
    }

    /// <summary>SceneManager.LoadSceneAsync / LoadScene of <paramref name="name"/> (Impl/BundleIcalls), before anything of it is read.</summary>
    public static void OnLoadScene(string name)
    {
        if (Scene.Length == 0 || Hit || name == null || !name.Contains(Scene, StringComparison.Ordinal)) return;
        Stop($"LoadSceneAsync('{name}')");
    }

    static void Stop(string why)
    {
        Hit = true;
        Log.Info($"[scenestop] END intro at frame {Time.FrameCount}: the game reached '{Scene}' ({why}): the session ends here, cleanly, after this frame (" +
                 (Environment.GetEnvironmentVariable("SHEPHERD_STOP_SCENE") != null ? "SHEPHERD_STOP_SCENE names this scene"
                  : WalkPassedRaw == "0" ? "the default stop: this app's plain start was switched back (SHEPHERD_K15_PLAINSTART=0)"
                  : "the default stop: this app is not marked as played through on the device") +
                 "; SHEPHERD_STOP_SCENE=0 in the env file goes on into the load).");
        Boot.QuitRequested = true;
    }
}
