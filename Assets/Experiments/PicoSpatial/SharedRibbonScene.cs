#if UNITY_EDITOR
using ByteDance.PICO.SpatialAdapter;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace TiltBrush.PicoSpatial
{
    internal static class SharedRibbonScene
    {
        [MenuItem("Open Brush/PICO Spatial/Create Shared Ribbon Probe")]
        private static void Create() => CreateScene(false);

        [MenuItem("Open Brush/PICO Spatial/Create Mesh Benchmark")]
        private static void Benchmark() => CreateScene(true);

        private static void CreateScene(bool benchmark)
        {
            var shader = Shader.Find("Universal Render Pipeline/Unlit");
            if (shader == null) { throw new System.InvalidOperationException("URP Unlit is required."); }
            var config = AssetDatabase.LoadAssetAtPath<SpatialCameraConfiguration>(
                "Packages/com.bytedance.pico.spatialadapter/Resources/Default Spatial Camera Configuration.asset");
            if (config == null) { throw new System.InvalidOperationException("Missing PICO volume configuration."); }
            if (!EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo()) { return; }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            var path = AssetDatabase.GenerateUniqueAssetPath(benchmark
                ? "Assets/Scenes/PicoMeshBenchmark.unity" : "Assets/Scenes/PicoSharedRibbon.unity");
            var camera = new GameObject("Shared Space volume").AddComponent<SpatialCamera>();
            camera.OutputConfiguration = config;
            camera.OpenWindowOnLoad = true;
            camera.Dimensions = Vector3.one;

            var target = new GameObject("Ribbon target");
            target.AddComponent<BoxCollider>().size = Vector3.one * 0.8f;
            var probe = target.AddComponent<SharedRibbonProbe>();
            var mesh = new Mesh { name = "Reference strip" };
            probe.CreateReferenceStrip(mesh);
            if (benchmark)
            {
                Object.DestroyImmediate(probe);
                var runner = target.AddComponent<SpatialMeshBenchmark>();
                runner.Fixture = AssetDatabase.LoadAssetAtPath<TextAsset>(
                    "Assets/Experiments/PicoSpatial/ribbon.bytes");
                if (!runner.Fixture) { throw new System.IO.FileNotFoundException("Missing ribbon.bytes"); }
            }
            var material = new Material(shader) { name = "Double sided cyan" };
            material.SetFloat("_Cull", (float)CullMode.Off);
            material.SetColor("_BaseColor", Color.cyan);
            AssetDatabase.CreateAsset(mesh, AssetDatabase.GenerateUniqueAssetPath(
                System.IO.Path.ChangeExtension(path, ".asset")));
            AssetDatabase.CreateAsset(material, AssetDatabase.GenerateUniqueAssetPath(
                System.IO.Path.ChangeExtension(path, ".mat")));
            target.GetComponent<MeshFilter>().sharedMesh = mesh;
            target.GetComponent<MeshRenderer>().sharedMaterial = material;
            if (!EditorSceneManager.SaveScene(scene, path))
            {
                throw new System.InvalidOperationException($"Could not save {path}");
            }
            Debug.Log($"[OBSharedRibbon] Created {path}. Build this scene alone in PICO Spatial mode.");
        }
    }
}
#endif

