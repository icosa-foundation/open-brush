// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace TiltBrush
{
    internal static partial class AssimpNative
    {
        internal static bool SupportsAnimation => IsAvailable && ob_fbx_abi() == 8;
        [StructLayout(LayoutKind.Sequential)]
        internal struct AnimationInfo
        {
            public IntPtr Name;
            public double Duration, TicksPerSecond;
            public int NodeChannels, MorphChannels, MeshChannels;
        }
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
        internal struct MeshDeformationInfo
        {
            public IntPtr Name;
            public int Bones, Targets, Method;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct BoneInfo
        {
            public int Node, Weights;
            public IntPtr InverseBind;
        }
        [StructLayout(LayoutKind.Sequential)]
        internal struct VertexWeight
        {
            public int Vertex;
            public float Weight;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct MorphTargetInfo
        {
            public IntPtr Name;
            public int Vertices;
            public float Weight;
            public IntPtr Positions, Normals, Tangents, Bitangents;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct MorphChannelInfo
        {
            public IntPtr MeshName;
            public int Keys;
        }
        [StructLayout(LayoutKind.Sequential)]
        struct MorphKeyInfo
        {
            public double Time;
            public int Count;
            public IntPtr Targets, Weights;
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
            internal static Scene LoadAnimated(string path)
            {
                if (ob_fbx_abi() != 8) throw new NotSupportedException("Animated FBX loading requires Assimp bridge ABI 8");
                return Wrap(ob_fbx_load_animated(path));
            }
            internal int AnimationCount => Check(ob_animation_count(this));
            internal MeshDeformationInfo GetMeshDeformation(int mesh)
            {
                Check(ob_mesh_deformation(this, mesh, out var info)); return info;
            }
            internal AnimationData CopyAnimation(int clip)
            {
                Check(ob_animation(this, clip, out var info));
                if (info.MeshChannels != 0)
                    throw new InvalidDataException("FBX vertex-cache animation is not supported");
                var data = new AnimationData
                {
                    Name = Utf8(info.Name), Duration = info.Duration, TicksPerSecond = info.TicksPerSecond,
                    Nodes = new NodeChannelData[info.NodeChannels], Morphs = new MorphChannelData[info.MorphChannels]
                };
                for (int i = 0; i < data.Nodes.Length; ++i)
                {
                    Check(ob_node_channel(this, clip, i, out var channel));
                    data.Nodes[i] = new NodeChannelData
                    {
                        Info = channel, Positions = CopyKeys(clip, i, 0, channel.Positions),
                        Rotations = CopyKeys(clip, i, 1, channel.Rotations), Scales = CopyKeys(clip, i, 2, channel.Scales)
                    };
                }
                for (int i = 0; i < data.Morphs.Length; ++i)
                {
                    Check(ob_morph_channel(this, clip, i, out var channel));
                    var keys = new MorphKeyData[channel.Keys];
                    data.Morphs[i] = new MorphChannelData { MeshName = Utf8(channel.MeshName), Keys = keys };
                    for (int j = 0; j < keys.Length; ++j)
                    {
                        Check(ob_morph_key(this, clip, i, j, out var key));
                        var weights = new double[key.Count];
                        if (key.Count > 0)
                        {
                            if (key.Weights == IntPtr.Zero) throw new InvalidDataException("Missing morph weights");
                            Marshal.Copy(key.Weights, weights, 0, key.Count);
                        }
                        keys[j] = new MorphKeyData { Time = key.Time, Targets = Integers(key.Targets, key.Count), Weights = weights };
                    }
                }
                return data;
            }
            TransformKey[] CopyKeys(int clip, int channel, int kind, int count)
            {
                var keys = new TransformKey[count];
                for (int i = 0; i < count; ++i) Check(ob_transform_key(this, clip, channel, kind, i, out keys[i]));
                return keys;
            }
            internal BoneData CopyBone(int mesh, int bone)
            {
                Check(ob_bone(this, mesh, bone, out var info));
                var weights = new VertexWeight[info.Weights];
                for (int i = 0; i < weights.Length; ++i) Check(ob_vertex_weight(this, mesh, bone, i, out weights[i]));
                return new BoneData { Node = info.Node, InverseBind = Floats(info.InverseBind, 16), Weights = weights };
            }
            internal MorphTargetData CopyMorphTarget(int mesh, int target)
            {
                Check(ob_morph_target(this, mesh, target, out var info));
                int count = checked(info.Vertices * 3);
                return new MorphTargetData
                {
                    Name = Utf8(info.Name), Weight = info.Weight, Positions = Floats(info.Positions, count),
                    Normals = Floats(info.Normals, count), Tangents = Floats(info.Tangents, count), Bitangents = Floats(info.Bitangents, count)
                };
            }
        }

        [DllImport(Library, CallingConvention = Convention)] static extern IntPtr ob_fbx_load_animated([MarshalAs(UnmanagedType.LPUTF8Str)] string path);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_animation_count(Scene scene);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_animation(Scene scene, int clip, out AnimationInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_node_channel(Scene scene, int clip, int channel, out NodeChannelInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_transform_key(Scene scene, int clip, int channel, int kind, int key, out TransformKey info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_mesh_deformation(Scene scene, int mesh, out MeshDeformationInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_bone(Scene scene, int mesh, int bone, out BoneInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_vertex_weight(Scene scene, int mesh, int bone, int weight, out VertexWeight info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_morph_target(Scene scene, int mesh, int target, out MorphTargetInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_morph_channel(Scene scene, int clip, int channel, out MorphChannelInfo info);
        [DllImport(Library, CallingConvention = Convention)] static extern int ob_morph_key(Scene scene, int clip, int channel, int key, out MorphKeyInfo info);
    }
}
