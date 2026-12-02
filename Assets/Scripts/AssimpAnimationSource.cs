// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using UnityEngine;

namespace TiltBrush
{
    // Keep source curves for runtime export, which cannot read Unity clip curves
    // through AnimationUtility. Serialized references also survive hidden clones.
    internal sealed class AssimpAnimationSource : MonoBehaviour
    {
        [SerializeField] internal AssimpNative.AnimationData[] Clips;
        [SerializeField] internal Transform[] Nodes;
        [SerializeField] internal Matrix4x4 Basis;
        [SerializeField] internal float Units;
        [SerializeField] internal Mesh[] Meshes;
        [SerializeField] internal string[] MeshNames;
        [Serializable] internal sealed class MorphDefaults { public float[] Weights; public string[] Names; }
        [SerializeField] internal MorphDefaults[] DefaultMorphWeights;
    }
}
