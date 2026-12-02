// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TiltBrush
{
    internal static partial class AssimpNative
    {
        internal static bool SupportsAnimationExport => IsAvailable && ob_fbx_abi() >= 9;
        [StructLayout(LayoutKind.Sequential)]
        [Serializable]
        internal struct NodeChannelInfo
        {
            public int Node, Positions, Rotations, Scales, PreState, PostState;
        }
        [StructLayout(LayoutKind.Sequential)]
        [Serializable]
        internal struct TransformKey
        {
            public double Time;
            public float X, Y, Z, W;
            public int Interpolation;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct VertexWeight
        {
            public int Vertex;
            public float Weight;
        }

        // These records own managed copies; they can be retained after Scene.Dispose.
        [Serializable]
        internal sealed class AnimationData
        {
            public string Name;
            public double Duration, TicksPerSecond;
            public NodeChannelData[] Nodes;
            public MorphChannelData[] Morphs;
        }
        [Serializable]
        internal sealed class NodeChannelData
        {
            public NodeChannelInfo Info;
            public TransformKey[] Positions, Rotations, Scales;
        }
        internal sealed class BoneData
        {
            public int Node;
            public float[] InverseBind;
            public VertexWeight[] Weights;
        }
        internal sealed class MorphTargetData
        {
            public string Name;
            public float Weight;
            public float[] Positions, Normals, Tangents, Bitangents;
        }
        [Serializable]
        internal sealed class MorphChannelData
        {
            public string MeshName;
            public int[] MeshIndices;
            public MorphKeyData[] Keys;
        }
        [Serializable]
        internal sealed class MorphKeyData
        {
            public double Time;
            public int[] Targets;
            public double[] Weights;
        }

        internal sealed partial class Scene
        {
            internal int AddAnimation(string name, double duration, double ticksPerSecond)
            {
                RequireAnimationExport();
                return Check(ob_add_animation(this, name, duration, ticksPerSecond));
            }
            internal void AddNodeChannel(int clip, int node, NodeChannelData channel)
            {
                RequireAnimationExport();
                var positions = channel.Positions ?? Array.Empty<TransformKey>();
                var rotations = channel.Rotations ?? Array.Empty<TransformKey>();
                var scales = channel.Scales ?? Array.Empty<TransformKey>();
                Check(ob_add_node_channel(this, clip, node, channel.Info.PreState, channel.Info.PostState,
                    positions.Length, positions, rotations.Length, rotations, scales.Length, scales));
            }
            internal void AddBone(int mesh, int node, float[] inverseBind, VertexWeight[] weights)
            {
                RequireAnimationExport(); Require(inverseBind, 16, nameof(inverseBind));
                if (weights == null) throw new ArgumentNullException(nameof(weights));
                Check(ob_add_bone(this, mesh, node, inverseBind, weights.Length, weights));
            }
            internal void AddMorphTarget(int mesh, string name, float weight, int vertices,
                float[] positions, float[] normals = null, float[] tangents = null)
            {
                RequireAnimationExport();
                if (vertices < 0) throw new ArgumentOutOfRangeException(nameof(vertices));
                int count = checked(vertices * 3);
                Optional(positions, count, nameof(positions)); Optional(normals, count, nameof(normals));
                Optional(tangents, count, nameof(tangents));
                Check(ob_add_morph_target(this, mesh, name, weight, vertices, positions, normals, tangents));
            }
            internal void AddMorphChannel(int clip, int mesh, MorphKeyData[] keys)
            {
                RequireAnimationExport();
                if (keys == null) throw new ArgumentNullException(nameof(keys));
                var times = new double[keys.Length]; var offsets = new int[checked(keys.Length + 1)];
                for (int i = 0; i < keys.Length; ++i)
                {
                    if (keys[i]?.Targets == null || keys[i].Weights == null || keys[i].Targets.Length != keys[i].Weights.Length)
                        throw new ArgumentException("Morph key target and weight counts differ", nameof(keys));
                    times[i] = keys[i].Time; offsets[i + 1] = checked(offsets[i] + keys[i].Targets.Length);
                }
                var targets = new int[offsets[keys.Length]]; var weights = new double[targets.Length];
                for (int i = 0; i < keys.Length; ++i)
                {
                    Array.Copy(keys[i].Targets, 0, targets, offsets[i], keys[i].Targets.Length);
                    Array.Copy(keys[i].Weights, 0, weights, offsets[i], keys[i].Weights.Length);
                }
                Check(ob_add_morph_channel(this, clip, mesh, keys.Length, times, offsets, targets.Length, targets, weights));
            }
            static void RequireAnimationExport()
            {
                if (!SupportsAnimationExport) throw new NotSupportedException("Animated FBX writing requires Assimp bridge ABI 9");
            }
        }

        [DllImport(Library, CallingConvention = Convention)] static extern int ob_add_animation(Scene scene, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, double duration, double ticksPerSecond);
        [DllImport(Library, CallingConvention = Convention)]
        static extern int ob_add_node_channel(Scene scene, int clip, int node, int preState, int postState,
            int positions, [In] TransformKey[] positionKeys, int rotations, [In] TransformKey[] rotationKeys, int scales, [In] TransformKey[] scaleKeys);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_add_bone(Scene scene, int mesh, int node, [In] float[] inverseBind, int weights, [In] VertexWeight[] vertexWeights);
        [DllImport(Library, CallingConvention = Convention)]
        static extern int ob_add_morph_target(Scene scene, int mesh, [MarshalAs(UnmanagedType.LPUTF8Str)] string name, float weight,
            int vertices, [In] float[] positions, [In] float[] normals, [In] float[] tangents);
        [DllImport(Library, CallingConvention = Convention)]
        static extern int ob_add_morph_channel(Scene scene, int clip, int mesh, int keys,
            [In] double[] times, [In] int[] offsets, int values, [In] int[] targets, [In] double[] weights);
    }
}
