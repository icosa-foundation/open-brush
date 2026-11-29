// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using static TiltBrush.ExportUtils;

namespace TiltBrush
{
    public static class AssimpFbxDiagnostics
    {
        public static void BatchSmoke()
        {
            ConfigurePlugin("Assets/Plugins/Assimp/Windows/x86_64/OpenBrushAssimp.dll", true);
            ConfigurePlugin("Assets/Plugins/Assimp/Android/arm64-v8a/libOpenBrushAssimp.so", false);
            AssimpNative.ResetAvailability();
            string input = Argument("-obFbxInput", "OB_FBX_SMOKE_INPUT");
            string output = Argument("-obFbxOutput", "OB_FBX_SMOKE_OUTPUT");
            if (string.IsNullOrEmpty(input) || string.IsNullOrEmpty(output)) throw new InvalidOperationException("Set the FBX smoke input and output paths");
            string result = RunSmoke(input, output);
            File.WriteAllText($"{output}.report.json", result);
        }

        static string Argument(string flag, string environment)
        {
            string[] args = System.Environment.GetCommandLineArgs();
            int index = Array.IndexOf(args, flag);
            return index >= 0 && index + 1 < args.Length ? args[index + 1] : System.Environment.GetEnvironmentVariable(environment);
        }

        static void ConfigurePlugin(string path, bool windows)
        {
            var importer = UnityEditor.AssetImporter.GetAtPath(path) as UnityEditor.PluginImporter;
            if (importer == null) throw new InvalidOperationException($"Native FBX plugin not imported: {path}");
            importer.SetCompatibleWithAnyPlatform(false);
            importer.SetCompatibleWithEditor(windows);
            if (windows)
            {
                importer.SetEditorData("OS", "Windows"); importer.SetEditorData("CPU", "x86_64");
                importer.SetCompatibleWithPlatform(UnityEditor.BuildTarget.StandaloneWindows64, true);
                importer.SetPlatformData(UnityEditor.BuildTarget.StandaloneWindows64, "CPU", "x86_64");
            }
            else
            {
                importer.SetCompatibleWithPlatform(UnityEditor.BuildTarget.Android, true);
                importer.SetPlatformData(UnityEditor.BuildTarget.Android, "CPU", "ARM64");
            }
            importer.SaveAndReimport();
        }

        [Serializable]
        class Report
        {
            public bool available;
            public int instances, uniqueMeshes, vertices, uv0Dimension, uv1Dimension;
            public string output;
        }

        // Editor-only vertical slice, callable through Pipeline eval. It creates
        // temporary objects and cleans them up without saving the active scene.
        public static string RunSmoke(string inputPath, string outputPath)
        {
            if (!AssimpNative.IsAvailable) throw new InvalidOperationException("Assimp FBX plugin is unavailable");
            GameObject imported = null;
            SceneStatePayload payload = null;
            var meshes = new HashSet<Mesh>();
            var materials = new HashSet<Material>();
            var textures = new HashSet<Texture>();
            try
            {
                var settings = UnityEditor.AssetDatabase.FindAssets("t:TbtSettings")
                    .Select(UnityEditor.AssetDatabase.GUIDToAssetPath)
                    .Select(UnityEditor.AssetDatabase.LoadAssetAtPath<TiltBrushToolkit.TbtSettings>)
                    .First(item => item != null && item.m_PbrOpaqueDoubleSided.material != null && item.m_PbrOpaqueDoubleSided.descriptor != null);
                var loaded = new AssimpFbxReader(inputPath, settings).Import(); imported = loaded.Item1;
                var collector = loaded.Item3;
                var filters = imported.GetComponentsInChildren<MeshFilter>(true);
                payload = new SceneStatePayload(AxisConvention.kFbxAccordingToUnity, null);
                var group = new GroupPayload { id = 0 }; payload.groups.Add(group);
                var pools = new Dictionary<(Mesh, IExportableMaterial), GeometryPool>();
                Matrix4x4 fromUnity = AxisConvention.GetFromUnity(payload.axes);
                Matrix4x4 toUnity = AxisConvention.GetToUnity(payload.axes);
                foreach (var filter in filters)
                {
                    Mesh mesh = filter.sharedMesh; meshes.Add(mesh);
                    Material material = filter.GetComponent<MeshRenderer>().sharedMaterial; materials.Add(material);
                    foreach (string property in material.GetTexturePropertyNames())
                    {
                        Texture texture = material.GetTexture(property);
                        if (texture != null) textures.Add(texture);
                    }
                    var exportable = collector.GetExportableMaterial(material);
                    var key = (mesh, exportable);
                    if (!pools.TryGetValue(key, out var pool))
                    {
                        pool = GeometryPool.FromMesh(mesh, new GeometryPool.VertexLayout?[] { exportable.VertexLayout }, Color.white, true)[0];
                        ExportUtils.ConvertUnitsAndChangeBasis(pool, payload);
                        if (payload.reverseWinding) ExportUtils.ReverseTriangleWinding(pool, 1, 2);
                        pools.Add(key, pool);
                    }
                    Matrix4x4 transform = fromUnity * filter.transform.localToWorldMatrix * toUnity;
                    transform.m03 *= App.UNITS_TO_METERS; transform.m13 *= App.UNITS_TO_METERS; transform.m23 *= App.UNITS_TO_METERS;
                    group.brushMeshes.Add(new BrushMeshPayload(0)
                    {
                        nodeName = filter.name, geometryName = mesh.name,
                        geometry = pool, exportableMaterial = exportable, xform = transform
                    });
                }
                Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath)));
                ExportAssimpFbx.ExportPayload(payload, outputPath, true);
                var first = filters.First().sharedMesh;
                var report = new Report
                {
                    available = true, instances = filters.Length, uniqueMeshes = meshes.Count,
                    vertices = first.vertexCount, output = outputPath,
                    uv0Dimension = first.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord0),
                    uv1Dimension = first.GetVertexAttributeDimension(UnityEngine.Rendering.VertexAttribute.TexCoord1)
                };
                string json = JsonUtility.ToJson(report);
                Debug.Log($"[AssimpFBX] Unity roundtrip: {json}");
                return json;
            }
            finally
            {
                payload?.Destroy();
                if (imported != null) UnityEngine.Object.DestroyImmediate(imported);
                foreach (var mesh in meshes) if (mesh != null) UnityEngine.Object.DestroyImmediate(mesh);
                foreach (var material in materials) if (material != null) UnityEngine.Object.DestroyImmediate(material);
                foreach (var texture in textures) if (texture != null) UnityEngine.Object.DestroyImmediate(texture);
            }
        }
    }
}
#endif
