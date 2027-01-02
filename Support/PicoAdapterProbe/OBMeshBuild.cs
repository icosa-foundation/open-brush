using System;
using System.Linq;
using ByteDance.PICO.XR;
using ByteDance.PICO.XR.Editor;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;
using UnityEngine.SceneManagement;

public static class OBMeshBuild
{
    public static void Configure()
    {
        const BuildTargetGroup group = BuildTargetGroup.Android;
        var target = NamedBuildTarget.Android;
        PlayerSettings.productName = "OB Unity Mesh Test";
        PlayerSettings.SetApplicationIdentifier(target, "com.openbrush.unitymeshbench");
        PlayerSettings.SetScriptingBackend(target, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.minSdkVersion = (AndroidSdkVersions)35;
        PlayerSettings.Android.targetSdkVersion = (AndroidSdkVersions)35;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetManagedStrippingLevel(target, ManagedStrippingLevel.Minimal);
        EditorUserBuildSettings.buildAppBundle = false;
        if (!EditorBuildSettings.TryGetConfigObject<XRGeneralSettingsPerBuildTarget>(
            XRGeneralSettings.k_SettingsKey, out var configs))
        {
            configs = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            AssetDatabase.CreateAsset(configs, "Assets/OBXR.asset");
            EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, configs, true);
        }
        if (!configs.HasManagerSettingsForBuildTarget(group))
            configs.CreateDefaultManagerSettingsForBuildTarget(group);
        var manager = configs.SettingsForBuildTarget(group).Manager;
        if (!manager.activeLoaders.Any(l => l is PXR_Loader) &&
            !XRPackageMetadataStore.AssignLoader(manager, typeof(PXR_Loader).FullName, group))
            throw new Exception("[OBMeshBuild] Cannot assign PICO loader");
        var settings = PXR_Settings.GetSettings();
        if (settings == null)
        {
            settings = ScriptableObject.CreateInstance<PXR_Settings>();
            AssetDatabase.CreateAsset(settings, "Assets/OBPico.asset");
            EditorBuildSettings.AddConfigObject("ByteDance.PICO.XR.Settings", settings, true);
        }
        settings.appMode = PXR_Settings.AppMode.Spatial;
        EditorUtility.SetDirty(settings);
        EditorUtility.SetDirty(configs);
        EditorUtility.SetDirty(manager);
        PXR_ProjectSetting.GetProjectConfig().isSpatialAdapter = true;
        PXR_ProjectSetting.SaveAssets();
        PXR_Utils.UpdateSDKSymbols();
        AssetDatabase.SaveAssets();
        Debug.Log($"[OBMeshBuild] {settings.appMode} symbols {PlayerSettings.GetScriptingDefineSymbols(target)}");
    }

    public static void Build()
    {
        if (!PlayerSettings.GetScriptingDefineSymbols(NamedBuildTarget.Android).Split(';').Contains("PICO_MS_SDK"))
            throw new Exception("[OBMeshBuild] Missing PICO_MS_SDK");
        PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
        PlayerSettings.SplashScreen.show = false;
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
        Debug.Log($"[OBMeshBuild] appMode={PXR_Settings.GetSettings().appMode} package={PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android)}");
        if (!EditorApplication.ExecuteMenuItem("Open Brush/PICO Spatial/Create Mesh Benchmark"))
            throw new Exception("[OBMeshBuild] Missing menu item");
        string path = SceneManager.GetActiveScene().path;
        if (!path.Contains("PicoMeshBenchmark")) throw new Exception($"Scene {path}");
        var graph = Environment.GetEnvironmentVariable("OB_PROBE_GRAPH");
        if (graph == "Viewer")
        {
            var material = new Material(Shader.Find("Universal Render Pipeline/Lit"));
            AssetDatabase.CreateAsset(material, AssetDatabase.GenerateUniqueAssetPath("Assets/Scenes/Viewer.mat"));
            GameObject.Find("Ribbon target").GetComponent<MeshRenderer>().sharedMaterial = material;
            UnityEditor.SceneManagement.EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
        }
        else if (graph == "Wire")
            ProbeBlend.AddSurfaceControls(GameObject.Find("Ribbon target").GetComponent<MeshRenderer>());
        else if (!string.IsNullOrEmpty(graph))
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>($"Assets/ProbeVariants/{graph}.shadergraph");
            if (!shader || ShaderUtil.ShaderHasError(shader))
                throw new Exception($"[OBMeshBuild] Invalid shader graph {graph}");
            var renderer = GameObject.Find("Ribbon target").GetComponent<MeshRenderer>();
            var material = renderer.sharedMaterial;
            if (graph == "Probe_Particles" || graph == "Opaque_Electricity" || graph == "Probe_Fire")
            {
                var marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
                marker.name = "Shader probe reference";
                marker.transform.SetParent(renderer.transform, false);
                marker.transform.localPosition = new Vector3(.105f, .075f, 0);
                marker.transform.localScale = Vector3.one * .04f;
                marker.GetComponent<MeshRenderer>().sharedMaterial = material;
                if (Environment.GetEnvironmentVariable("OB_BLEND_PROBE") == "1")
                    ProbeBlend.Add(renderer.transform, material);
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, AssetDatabase.GenerateUniqueAssetPath("Assets/Scenes/UVControl.mat"));
                renderer.sharedMaterial = material;
                UnityEditor.SceneManagement.EditorSceneManager.SaveScene(SceneManager.GetActiveScene());
            }
            material.shader = shader;
            if (graph == "Probe_Fire")
            {
                const string fire = "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders/2_UnlitSpecials/Fire";
                var source = AssetDatabase.LoadAssetAtPath<Material>($"{fire}/Fire.mat");
                if (!source || !source.GetTexture("_MainTex")) throw new Exception("[OBMeshBuild] Missing Fire material");
                material.SetTexture("_Texture2D", source.GetTexture("_MainTex"));
                material.SetFloat("_Scroll1", source.GetFloat("_Scroll1"));
                material.SetFloat("_Scroll2", source.GetFloat("_Scroll2"));
                material.SetFloat("_Emission_Gain", source.GetFloat("_EmissionGain"));
                material.SetFloat("_Displacement", source.GetFloat("_DisplacementIntensity"));
                Debug.Log($"[OBMeshBuild] Fire texture={material.GetTexture("_Texture2D").name} scroll={material.GetFloat("_Scroll1")}");
            }
            EditorUtility.SetDirty(material);
            AssetDatabase.SaveAssets();
            Debug.Log($"[OBMeshBuild] Using {shader.name} on {material.name}");
        }
        EditorBuildSettings.scenes = new[] { new EditorBuildSettingsScene(path, true) };
        Debug.Log($"[OBMeshBuild] Building {path}");
        var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions {
            extraScriptingDefines = graph switch
            {
                "Probe_Particles" => new[] { "OB_PROBE_UV", "OB_PROBE_PARTICLES" },
                "Viewer" => new[] { "OB_PROBE_UV", "OB_PROBE_WIRE", "OB_PROBE_VIEWER" },
                "Wire" => new[] { "OB_PROBE_UV", "OB_PROBE_WIRE" },
                "Probe_Fire" => new[] { "OB_PROBE_UV", "OB_PROBE_FIRE" },
                "Packed_Electricity" or "Control_Electricity" or "Opaque_Electricity" => new[] { "OB_PROBE_UV" },
                _ => Array.Empty<string>()
            },
            scenes = new[] {path}, locationPathName = "OBMesh.apk",
            target = BuildTarget.Android, options = BuildOptions.None });
        Debug.Log($"[OBMeshBuild] {report.summary.result}, {report.summary.totalErrors} errors");
        if (report.summary.result != BuildResult.Succeeded) throw new Exception("Build failed");
    }
}
