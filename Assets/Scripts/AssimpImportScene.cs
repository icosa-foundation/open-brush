// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Assimp;
using Assimp.Configs;
using Assimp.Unmanaged;
using UnityEngine;

namespace TiltBrush
{
    // AssimpNetter owns the C API marshalling. Unity conversion stays in the model reader.
    internal sealed partial class AssimpImportScene : IDisposable
    {
        internal readonly Assimp.Scene Data;
        internal readonly List<Node> Nodes = new List<Node>();
        internal readonly List<int> Parents = new List<int>();
        readonly string m_Extension;

        internal static bool IsAvailable
        {
            get
            {
#if UNITY_EDITOR_WIN || UNITY_STANDALONE_WIN || UNITY_ANDROID
                try { EnsureLibrary(); return true; }
                catch (DllNotFoundException) { return false; }
                catch (EntryPointNotFoundException) { return false; }
                catch (BadImageFormatException) { return false; }
#else
                return false;
#endif
            }
        }

        static void EnsureLibrary()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            // Unity IL2CPP reports Android's OS name as "unknown" to RuntimeInformation.
            UnmanagedLibrary.PlatformOverride = Platform.Linux;
#endif
            if (AssimpLibrary.Instance.IsLibraryLoaded) return;
#if UNITY_ANDROID && !UNITY_EDITOR
            const string path = "libassimp.so";
#else
            string path = Path.Combine(Application.dataPath,
                Application.isEditor ? "Plugins/Assimp/Windows/x86_64/assimp-vc143-mt.dll" : "Plugins/x86_64/assimp-vc143-mt.dll");
#endif
            if (!AssimpLibrary.Instance.LoadLibrary(path)) throw new DllNotFoundException($"Could not load Assimp: {path}");
        }

        internal static bool SupportsExtension(string extension) => IsAvailable && AssimpLibrary.Instance.IsExtensionSupported(extension);

        internal AssimpImportScene(string path, bool animated)
        {
            EnsureLibrary();
            m_Extension = Path.GetExtension(path).ToLowerInvariant();
            using (var context = new AssimpContext())
            {
                // Import the real hierarchy, not Assimp's generated skeleton visualization mesh.
                context.SetConfig(new BooleanPropertyConfig("IMPORT_NO_SKELETON_MESHES", true));
                context.SetConfig(new BooleanPropertyConfig("IMPORT_FBX_PRESERVE_PIVOTS", true));
                context.SetConfig(new BooleanPropertyConfig("AI_CONFIG_IMPORT_FBX_IGNORE_UP_DIRECTION", true));
                foreach (string key in new[] { "IMPORT_FBX_READ_ANIMATIONS", "IMPORT_FBX_REQUIRE_LINEAR_ANIMATION", "IMPORT_FBX_REQUIRE_SUPPORTED_DEFORMATION" })
                    context.SetConfig(new BooleanPropertyConfig(key, animated));
                context.SetConfig(new IntegerPropertyConfig("PP_SBP_REMOVE", (int)(Assimp.PrimitiveType.Point | Assimp.PrimitiveType.Line)));
                Data = context.ImportFile(path, PostProcessSteps.Triangulate | PostProcessSteps.SortByPrimitiveType | PostProcessSteps.ValidateDataStructure);
            }
            if (Data?.RootNode == null) throw new InvalidDataException("Assimp returned no model hierarchy");
            var stack = new Stack<(Node node, int parent)>();
            stack.Push((Data.RootNode, -1));
            while (stack.Count > 0)
            {
                var entry = stack.Pop();
                int parent = Nodes.Count;
                Nodes.Add(entry.node); Parents.Add(entry.parent);
                for (int i = entry.node.ChildCount - 1; i >= 0; --i) stack.Push((entry.node.Children[i], parent));
            }
        }

        // ImportFile has already copied and released the native aiScene.
        public void Dispose() { }
        internal int AnimationCount => Data.AnimationCount;
        internal void Counts(out int meshes, out int materials, out int nodes)
        { meshes = Data.MeshCount; materials = Data.MaterialCount; nodes = Nodes.Count; }

        internal AssimpData.Settings GetSettings()
        {
            if (m_Extension == ".stl") return new AssimpData.Settings { UnitMeters = .001f, RightAxis = 0, RightSign = 1, UpAxis = 2, UpSign = 1, FrontAxis = 1, FrontSign = 1 };
            var settings = new AssimpData.Settings { UnitMeters = m_Extension == ".fbx" ? .01f : 1, RightAxis = 0, RightSign = 1, UpAxis = 1, UpSign = 1, FrontAxis = 2, FrontSign = -1 };
            if (m_Extension != ".fbx") return settings;
            settings.UnitMeters = (float)Metadata("UnitScaleFactor", 1) * .01f;
            settings.RightAxis = (int)Metadata("CoordAxis", 0); settings.RightSign = (int)Metadata("CoordAxisSign", 1);
            settings.UpAxis = (int)Metadata("UpAxis", 1); settings.UpSign = (int)Metadata("UpAxisSign", 1);
            settings.FrontAxis = (int)Metadata("FrontAxis", 2); settings.FrontSign = (int)Metadata("FrontAxisSign", -1);
            return settings;
        }
        double Metadata(string key, double fallback) => Data.Metadata.TryGetValue(key, out var value) ? Convert.ToDouble(value.Data) : fallback;

        internal static float[] Rows(System.Numerics.Matrix4x4 m) => new[] {
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
            m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
        internal static float[] Vectors(IList<System.Numerics.Vector3> values) => values == null || values.Count == 0 ? null : values.SelectMany(v => new[] { v.X, v.Y, v.Z }).ToArray();

        int NodeIndex(string name)
        {
            int result = -1;
            for (int i = 0; i < Nodes.Count; ++i)
            {
                if (Nodes[i].Name != name) continue;
                if (result >= 0) throw new InvalidDataException($"Ambiguous animation/bone node: {name}");
                result = i;
            }
            if (result < 0) throw new InvalidDataException($"Missing animation/bone node: {name}");
            return result;
        }

        internal AssimpData.BoneData CopyBone(int mesh, int bone)
        {
            var source = Data.Meshes[mesh].Bones[bone];
            return new AssimpData.BoneData
            {
                Node = NodeIndex(source.Name), InverseBind = Rows(source.OffsetMatrix),
                Weights = source.VertexWeights.Select(w => new AssimpData.VertexWeight { Vertex = w.VertexID, Weight = w.Weight }).ToArray()
            };
        }
        internal AssimpData.MorphTargetData CopyMorphTarget(int mesh, int target)
        {
            var source = Data.Meshes[mesh].MeshAnimationAttachments[target];
            return new AssimpData.MorphTargetData
            {
                Name = source.Name, Weight = source.Weight,
                Positions = Vectors(source.Vertices), Normals = Vectors(source.Normals), Tangents = Vectors(source.Tangents), Bitangents = Vectors(source.BiTangents)
            };
        }
        internal AssimpData.AnimationData CopyAnimation(int clip)
        {
            var source = Data.Animations[clip];
            if (source.MeshAnimationChannelCount != 0) throw new InvalidDataException("FBX vertex-cache animation is not supported");
            return new AssimpData.AnimationData
            {
                Name = source.Name, Duration = source.DurationInTicks, TicksPerSecond = source.TicksPerSecond,
                Nodes = source.NodeAnimationChannels.Select(c => new AssimpData.NodeChannelData
                {
                    Info = new AssimpData.NodeChannelInfo
                    {
                        Node = NodeIndex(c.NodeName), Positions = c.PositionKeyCount, Rotations = c.RotationKeyCount,
                        Scales = c.ScalingKeyCount, PreState = (int)c.PreState, PostState = (int)c.PostState
                    },
                    Positions = c.PositionKeys.Select(VectorKey).ToArray(), Scales = c.ScalingKeys.Select(VectorKey).ToArray(),
                    Rotations = c.RotationKeys.Select(k => new AssimpData.TransformKey { Time = k.Time, X = k.Value.X, Y = k.Value.Y, Z = k.Value.Z, W = k.Value.W, Interpolation = (int)k.Interpolation }).ToArray()
                }).ToArray(),
                Morphs = source.MeshMorphAnimationChannels.Select(c => new AssimpData.MorphChannelData
                {
                    MeshName = c.Name, MeshIndices = MorphBindings(c),
                    Keys = c.MeshMorphKeys.Select(k => new AssimpData.MorphKeyData { Time = k.Time, Targets = k.Values.ToArray(), Weights = k.Weights.ToArray() }).ToArray()
                }).ToArray()
            };
        }
        static AssimpData.TransformKey VectorKey(VectorKey k) => new AssimpData.TransformKey { Time = k.Time, X = k.Value.X, Y = k.Value.Y, Z = k.Value.Z, Interpolation = (int)k.Interpolation };

        int[] MorphBindings(MeshMorphAnimationChannel channel)
        {
            if (string.IsNullOrEmpty(channel.Name)) throw new InvalidDataException("Empty morph animation binding");
            var meshes = Enumerable.Range(0, Data.MeshCount).Where(i => Data.Meshes[i].Name == channel.Name).ToList();
            if (meshes.Count == 0)
                foreach (var node in Nodes)
                    for (int i = 0; i < node.MeshCount; ++i)
                        if (channel.Name == $"{node.Name}*{i}" && !meshes.Contains(node.MeshIndices[i])) meshes.Add(node.MeshIndices[i]);
            if (meshes.Count == 0) throw new InvalidDataException($"Unresolved morph animation binding: {channel.Name}");
            foreach (int mesh in meshes)
            {
                int targets = Data.Meshes[mesh].MeshAnimationAttachmentCount;
                if (targets == 0) throw new InvalidDataException("Morph animation mesh has no targets");
                foreach (var key in channel.MeshMorphKeys)
                {
                    if (key.Values.Count != key.Weights.Count) throw new InvalidDataException("Missing morph key buffer");
                    for (int i = 0; i < key.Values.Count; ++i)
                        if (key.Values[i] < 0 || key.Values[i] >= targets || double.IsNaN(key.Weights[i]) || double.IsInfinity(key.Weights[i]))
                            throw new InvalidDataException("Invalid morph target/weight binding");
                }
            }
            return meshes.ToArray();
        }
    }
}
