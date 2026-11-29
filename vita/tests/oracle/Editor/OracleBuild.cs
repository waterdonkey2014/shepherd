// Kit #7 tests track: the oracle project's editor side (E1's E1Build pattern): the boot scene with OracleMain, the player settings, and the
// macOS Mono players (arm64 = this Mac's architecture, x64 = the second reference; stripping off, as the game's player).
using System;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

public static class OracleBuild
{
    static string Root => Environment.GetEnvironmentVariable("ORACLE_BUILD") ?? "$SHEPHERD_WORK/kit7/tests-work/oracle/build/";

    static void Setup()
    {
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("OracleMain").AddComponent<OracleMain>();
        EditorSceneManager.SaveScene(scene, "Assets/OracleBoot.unity");
        // (kit 15 route) a scene of probe hierarchies for -lifescene (OracleMain): the order of Awake / OnEnable for objects LOADED from a scene
        // file (their instance ids come from the load, not from runtime creation): L0 active (woken by the scene's load), L1..L5 inactive
        var life = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        BuildLifeScene();
        EditorSceneManager.SaveScene(life, "Assets/LifeScene.unity");
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene("Assets/OracleBoot.unity", true), new EditorBuildSettingsScene("Assets/LifeScene.unity", true) };
        PlayerSettings.companyName = "ShepherdOracle"; PlayerSettings.productName = "Oracle";
        PlayerSettings.runInBackground = true; PlayerSettings.fullScreenMode = FullScreenMode.Windowed;
        PlayerSettings.defaultScreenWidth = 320; PlayerSettings.defaultScreenHeight = 240; PlayerSettings.resizableWindow = false;
        PlayerSettings.SetScriptingBackend(BuildTargetGroup.Standalone, ScriptingImplementation.Mono2x);
        PlayerSettings.SetManagedStrippingLevel(BuildTargetGroup.Standalone, ManagedStrippingLevel.Disabled);
        PlayerSettings.SetApiCompatibilityLevel(BuildTargetGroup.Standalone, ApiCompatibilityLevel.NET_Standard);
        PlayerSettings.usePlayerLog = true;
        AssetDatabase.SaveAssets();
    }
    static void BuildLifeScene()
    {
        var r = new ShepherdOracle.Rng(15);
        int[] types = { 0, 2, 3, 2, 3, 4 };
        for (int k = 0; k < 6; k++)
        {
            var objs = new System.Collections.Generic.List<GameObject>(); int n = 3 + r.Int(5);
            for (int i = 0; i < n; i++)
            {
                var g = new GameObject("L" + k + "o" + i); if (i > 0) g.transform.SetParent(objs[r.Int(i)].transform, false); objs.Add(g);
                int ns = 1 + r.Int(3);
                for (int c = 0; c < ns; c++)
                {
                    int t = types[r.Int(types.Length)];
                    ShepherdOracle.LifeProbe p;
                    switch (t) { case 0: p = g.AddComponent<ShepherdOracle.LifeProbeM5>(); break; case 2: p = g.AddComponent<ShepherdOracle.LifeProbeZa>(); break; case 3: p = g.AddComponent<ShepherdOracle.LifeProbeZb>(); break; default: p = g.AddComponent<ShepherdOracle.LifeProbeP3>(); break; }
                    p.Id = c + (t == 0 ? "m5" : t == 2 ? "za" : t == 3 ? "zb" : "p3");
                }
            }
            if (k > 0) objs[0].SetActive(false);
        }
    }
    static void SetArch(string arch)
    {
        var t = Type.GetType("UnityEditor.OSXStandalone.UserBuildSettings, UnityEditor.OSXStandalone.Extensions");
        var p = t?.GetProperty("architecture", BindingFlags.Public | BindingFlags.Static);
        if (p != null) p.SetValue(null, Enum.Parse(p.PropertyType, arch == "arm64" ? "ARM64" : "x64"));
        else EditorUserBuildSettings.SetPlatformSettings("Standalone", "Architecture", arch == "arm64" ? "ARM64" : "x64");
        Debug.Log("Oracle: architecture " + arch);
    }
    static bool Build(string arch)
    {
        SetArch(arch);
        var rep = BuildPipeline.BuildPlayer(new BuildPlayerOptions { scenes = new[] { "Assets/OracleBoot.unity", "Assets/LifeScene.unity" }, locationPathName = Root + arch + "/Oracle.app", target = BuildTarget.StandaloneOSX, options = BuildOptions.None });
        Debug.Log("Oracle: build " + arch + " -> " + rep.summary.result + " errors=" + rep.summary.totalErrors + " size=" + rep.summary.totalSize);
        return rep.summary.result == UnityEditor.Build.Reporting.BuildResult.Succeeded;
    }
    public static void BuildBoth() { AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate); Setup(); bool ok = Build("arm64") && Build("x64"); EditorApplication.Exit(ok ? 0 : 1); }
    public static void BuildArm64() { AssetDatabase.Refresh(ImportAssetOptions.ForceUpdate); Setup(); EditorApplication.Exit(Build("arm64") ? 0 : 1); }
}
