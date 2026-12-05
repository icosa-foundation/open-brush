// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;

namespace TiltBrush
{
    internal static class AssimpData
    {
        internal static readonly string[] CandidateExtensions = { ".fbx", ".3ds", ".stl" };

        internal struct MaterialInfo
        {
            public float R, G, B, A, EmissionR, EmissionG, EmissionB, Metallic, Roughness;
            public float SpecularR, SpecularG, SpecularB, Shininess, NormalScale, OcclusionStrength, AlphaCutoff;
            public int TwoSided, AlphaMode;
            public float SpecularStrength;
            public float BumpScale;
            public int Properties;
        }
        internal struct MaterialTextureInfo
        {
            public int UvChannel, WrapU, WrapV, Mapping, Flags;
            public float OffsetX, OffsetY, ScaleX, ScaleY, Rotation, Strength;
            public int Operation, Layers;
            public float AxisX, AxisY, AxisZ;
        }
        internal struct MaterialExtensions
        {
            public float Clearcoat, ClearcoatRoughness, ClearcoatNormalScale;
            public float SheenR, SheenG, SheenB, SheenRoughness, Transmission, Thickness;
            public float AttenuationR, AttenuationG, AttenuationB, AttenuationDistance, Ior, Anisotropy, AnisotropyRotation, SpecularWeight;
            public int Flags;
            internal static MaterialExtensions Default => new MaterialExtensions
            {
                ClearcoatNormalScale = 1, SheenRoughness = 1, AttenuationR = 1, AttenuationG = 1, AttenuationB = 1,
                AttenuationDistance = float.PositiveInfinity, Ior = 1.5f, SpecularWeight = 1
            };
        }
        internal enum MaterialSlot
        {
            BaseColor, Normal, Emission, Metallic, Roughness, Occlusion, Opacity,
            Specular, Shininess, MetallicRoughness, Height,
            Clearcoat, ClearcoatRoughness, ClearcoatNormal, SheenColor, SheenRoughness,
            Transmission, Thickness, Anisotropy, SpecularWeight
        }
        internal struct Settings
        {
            public float UnitMeters;
            public int RightAxis, RightSign, UpAxis, UpSign, FrontAxis, FrontSign;
        }

        [Serializable]
        internal struct NodeChannelInfo
        {
            public int Node, Positions, Rotations, Scales, PreState, PostState;
        }
        [Serializable]
        internal struct TransformKey
        {
            public double Time;
            public float X, Y, Z, W;
            public int Interpolation;
        }
        internal struct VertexWeight
        {
            public int Vertex;
            public float Weight;
        }

        // Managed source data used while constructing Unity animation clips and deformation.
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

    }
}
