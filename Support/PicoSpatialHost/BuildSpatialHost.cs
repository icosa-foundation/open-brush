using System;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

public static class BuildSpatialHost
{
    public static void Export()
    {
        var target = NamedBuildTarget.Android;
        PlayerSettings.productName = "Open Brush Unity Host";
        PlayerSettings.SetApplicationIdentifier(target, "com.openbrush.meshbench.unity");
        PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel35;
        PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
        PlayerSettings.SetManagedStrippingLevel(target, ManagedStrippingLevel.Minimal);
        var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        new GameObject("Host").AddComponent<SpatialHostProbe>();
        EditorSceneManager.SaveScene(scene, "Assets/Host.unity");
        EditorUserBuildSettings.exportAsGoogleAndroidProject = true;
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
            scenes = new[] { "Assets/Host.unity" }, locationPathName = "AndroidHost",
            target = BuildTarget.Android, options = BuildOptions.None
        });
        Debug.Log($"[OBUnityHost] Export {report.summary.result}");
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Unity library export failed");
    }
}
