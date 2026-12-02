// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Unity.Collections;
using UnityEngine;

namespace TiltBrush
{
    // Builds deformation data after every source node exists, so skins can bind
    // bones located after their mesh in the imported hierarchy.
    internal static class AssimpModelAnimation
    {
        internal sealed class Deformation
        {
            public string MeshName;
            public int[] Bones;
            public float[] Defaults;
            public string[] TargetNames;
            public int MaxInfluences;
        }

        internal static Matrix4x4 ConvertMatrix(Matrix4x4 source, Matrix4x4 basis, float units)
        {
            var result = basis * source * basis.inverse;
            result.m03 *= units; result.m13 *= units; result.m23 *= units;
            return result;
        }
        internal static Quaternion ConvertRotation(Quaternion rotation, Matrix4x4 basis)
        {
            // Import/export bases are orthogonal signed axis permutations. The
            // quaternion vector part is axial: a reflection also flips its sign.
            // Mapping components avoids lossy matrix-to-quaternion extraction.
            var vector = basis.MultiplyVector(new Vector3(rotation.x, rotation.y, rotation.z)) * Mathf.Sign(basis.determinant);
            return new Quaternion(vector.x, vector.y, vector.z, rotation.w);
        }

        internal static Deformation BuildDeformation(AssimpImportScene scene, int index,
            Mesh mesh, Matrix4x4 basis, float units)
        {
            var info = scene.Data.Meshes[index];
            var bones = new AssimpNative.BoneData[info.BoneCount];
            for (int i = 0; i < bones.Length; ++i) bones[i] = scene.CopyBone(index, i);
            if (bones.Length > 0) SetSkin(mesh, bones, basis, units);
            var defaults = new float[info.MeshAnimationAttachmentCount];
            var targetNames = new string[info.MeshAnimationAttachmentCount];
            // FBX targets use replacement attributes with additive weights.
            // Vertex blends (1) and normalized morphing (2) need separate handling.
            if (info.MeshAnimationAttachmentCount > 0 && (int)info.MorphMethod != 0 && (int)info.MorphMethod != 3)
                throw new InvalidDataException($"Unsupported FBX morph method {(int)info.MorphMethod} on '{info.Name}'");
            for (int i = 0; i < defaults.Length; ++i)
            {
                var target = scene.CopyMorphTarget(index, i);
                targetNames[i] = target.Name;
                defaults[i] = target.Weight * 100;
                // Index suffix makes every Unity binding unique, including empty
                // or duplicate authored names. Source target index is preserved.
                string name = $"{target.Name}_{i}";
                var positions = Deltas(target.Positions, mesh.vertices, basis, units) ?? new Vector3[mesh.vertexCount];
                var normals = Deltas(target.Normals, mesh.normals, basis, 1);
                var tangents = mesh.tangents.Select(t => new Vector3(t.x, t.y, t.z)).ToArray();
                mesh.AddBlendShapeFrame(name, 100, positions, normals,
                    Deltas(target.Tangents, tangents, basis, 1));
            }
            return new Deformation
            {
                MeshName = info.Name, Bones = bones.Select(b => b.Node).ToArray(), Defaults = defaults, TargetNames = targetNames,
                MaxInfluences = bones.SelectMany(b => b.Weights).Where(w => w.Weight > 0)
                    .GroupBy(w => w.Vertex).Select(g => g.Count()).DefaultIfEmpty(0).Max()
            };
        }

        internal static Vector3[] Deltas(float[] absolute, Vector3[] baseline, Matrix4x4 basis, float units)
        {
            // A missing target attribute inherits the base value, hence zero delta.
            if (absolute == null) return null;
            if (absolute.Length != checked(baseline.Length * 3))
                throw new InvalidDataException("Morph attribute differs from the base mesh");
            var deltas = new Vector3[baseline.Length];
            for (int i = 0; i < deltas.Length; ++i)
                deltas[i] = basis.MultiplyVector(new Vector3(absolute[i * 3], absolute[i * 3 + 1], absolute[i * 3 + 2])) * units - baseline[i];
            return deltas;
        }

        internal static void SetSkin(Mesh mesh, AssimpNative.BoneData[] bones, Matrix4x4 basis, float units)
        {
            var perVertex = new List<BoneWeight1>[mesh.vertexCount];
            var bindPoses = new Matrix4x4[bones.Length + 1];
            for (int i = 0; i < bones.Length; ++i)
            {
                bindPoses[i] = ConvertMatrix(AssimpModelReader.FromRows(bones[i].InverseBind), basis, units);
                foreach (var weight in bones[i].Weights)
                {
                    if (weight.Vertex < 0 || weight.Vertex >= perVertex.Length || float.IsNaN(weight.Weight) ||
                        float.IsInfinity(weight.Weight) || weight.Weight < 0)
                        throw new InvalidDataException("Invalid FBX skin weight");
                    if (weight.Weight == 0) continue;
                    var list = perVertex[weight.Vertex] ?? (perVertex[weight.Vertex] = new List<BoneWeight1>());
                    list.Add(new BoneWeight1 { boneIndex = i, weight = weight.Weight });
                }
            }
            // Vertices without authored weights stay in mesh-local space. The
            // final bone is bound to each renderer's own transform.
            bindPoses[bones.Length] = Matrix4x4.identity;
            var allWeights = new List<BoneWeight1>();
            var counts = new byte[mesh.vertexCount];
            for (int i = 0; i < counts.Length; ++i)
            {
                var list = perVertex[i];
                if (list == null) list = new List<BoneWeight1> { new BoneWeight1 { boneIndex = bones.Length, weight = 1 } };
                if (list.Count > byte.MaxValue) throw new InvalidDataException("FBX vertex has more than 255 bone influences");
                float total = list.Sum(w => w.weight);
                if (!(total > 0) || float.IsInfinity(total)) throw new InvalidDataException("Invalid FBX skin weight sum");
                foreach (var w in list.OrderByDescending(w => w.weight))
                    allWeights.Add(new BoneWeight1 { boneIndex = w.boneIndex, weight = w.weight / total });
                counts[i] = (byte)list.Count;
            }
            mesh.bindposes = bindPoses;
            using (var nativeCounts = new NativeArray<byte>(counts, Allocator.Temp))
            using (var nativeWeights = new NativeArray<BoneWeight1>(allWeights.ToArray(), Allocator.Temp))
                mesh.SetBoneWeights(nativeCounts, nativeWeights);
        }

        internal static SkinnedMeshRenderer BindRenderer(GameObject target, Mesh mesh,
            Deformation deformation, GameObject[] nodes)
        {
            if (deformation.Bones.Length == 0 && deformation.Defaults.Length == 0) return null;
            var previous = target.GetComponent<MeshRenderer>();
            var materials = previous.sharedMaterials;
            var properties = new MaterialPropertyBlock(); previous.GetPropertyBlock(properties);
            // Imported objects are newly allocated and have not been adopted yet.
            UnityEngine.Object.DestroyImmediate(previous);
            UnityEngine.Object.DestroyImmediate(target.GetComponent<MeshFilter>());
            var renderer = target.AddComponent<SkinnedMeshRenderer>();
            renderer.sharedMesh = mesh; renderer.sharedMaterials = materials;
            renderer.SetPropertyBlock(properties);
            if (deformation.Bones.Length > 0)
            {
                var transforms = new Transform[deformation.Bones.Length + 1];
                for (int i = 0; i < deformation.Bones.Length; ++i)
                {
                    int node = deformation.Bones[i];
                    if (node < 0 || node >= nodes.Length) throw new InvalidDataException("Invalid FBX bone node");
                    transforms[i] = nodes[node].transform;
                }
                transforms[deformation.Bones.Length] = target.transform;
                renderer.bones = transforms;
                renderer.rootBone = nodes[0].transform;
                // BoneWeight1 retains all imported influences. Actual playback
                // also depends on the project's skin-weight quality setting.
                renderer.quality = SkinQuality.Auto;
            }
            for (int i = 0; i < deformation.Defaults.Length; ++i) renderer.SetBlendShapeWeight(i, deformation.Defaults[i]);
            renderer.localBounds = mesh.bounds;
            renderer.updateWhenOffscreen = true;
            return renderer;
        }
    }
}
