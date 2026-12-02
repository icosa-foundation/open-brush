// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    internal static class ExportAssimpAnimation
    {
        internal static void Write(AssimpNative.Scene scene, Transform root, int parent, string prefix,
            Matrix4x4 basis, float units, Func<Renderer, Mesh, int[]> writeMeshes, Func<string, string> clipName)
        {
            if (!AssimpNative.SupportsAnimationExport) throw new NotSupportedException("Animated FBX export requires bridge ABI 9");
            if (root == null) throw new InvalidDataException("Animated model hierarchy is missing");
            var source = root.GetComponent<AssimpAnimationSource>();
            var script = root.GetComponentInChildren<ObjModelScript>(true);
            var renderers = new List<Renderer>();
            if (script != null)
            {
                foreach (var filter in script.m_MeshChildren ?? Array.Empty<MeshFilter>())
                {
                    var renderer = filter.GetComponent<MeshRenderer>();
                    if (renderer != null) renderers.Add(renderer);
                }
                renderers.AddRange(script.m_SkinnedMeshChildren ?? Array.Empty<SkinnedMeshRenderer>());
            }
            else renderers.AddRange(root.GetComponentsInChildren<Renderer>(true).Where(r => r is MeshRenderer || r is SkinnedMeshRenderer));
            renderers = renderers.Where(r => r != null && r.enabled && r.gameObject.activeInHierarchy).ToList();
            var required = new HashSet<Transform> { root };
            void Require(Transform target)
            {
                if (target == null) throw new InvalidDataException("Animated model references a missing node");
                while (target != root)
                {
                    if (target == null) throw new InvalidDataException("Animation/bone target is outside the exported model");
                    required.Add(target); target = target.parent;
                }
            }
            foreach (var renderer in renderers)
            {
                Require(renderer.transform);
                if (renderer is SkinnedMeshRenderer skin) foreach (var bone in skin.bones) Require(bone);
            }
            if (source != null) foreach (var node in source.Nodes) Require(node);
            var nodes = new Dictionary<Transform, int>();
            foreach (var node in root.GetComponentsInChildren<Transform>(true))
            {
                if (!required.Contains(node)) continue;
                var local = Matrix4x4.TRS(node.localPosition, node.localRotation, node.localScale);
                int outputParent = node == root ? parent : nodes[node.parent];
                nodes.Add(node, scene.AddNode($"{prefix}_node_{nodes.Count}_{node.name}", outputParent, -1,
                    AssimpModelReader.ToRows(AssimpModelAnimation.ConvertMatrix(local, basis, units))));
            }
            var outputMeshes = new Dictionary<Mesh, List<int>>();
            int rendererIndex = 0;
            foreach (var renderer in renderers)
            {
                var skin = renderer as SkinnedMeshRenderer;
                var mesh = skin != null ? skin.sharedMesh : renderer.GetComponent<MeshFilter>()?.sharedMesh;
                if (mesh == null) continue;
                var outputs = writeMeshes(renderer, mesh);
                if (!outputMeshes.TryGetValue(mesh, out var instances)) outputMeshes.Add(mesh, instances = new List<int>());
                int sourceMesh = source != null ? Array.IndexOf(source.Meshes, mesh) : -1;
                var defaults = sourceMesh >= 0 && source.DefaultMorphWeights != null && sourceMesh < source.DefaultMorphWeights.Length
                    ? source.DefaultMorphWeights[sourceMesh] : null;
                for (int submesh = 0; submesh < outputs.Length; ++submesh)
                {
                    int output = outputs[submesh]; instances.Add(output);
                    scene.AddNode($"{prefix}_mesh_{rendererIndex}_{submesh}", nodes[renderer.transform], output,
                        AssimpModelReader.ToRows(Matrix4x4.identity));
                    if (skin != null) WriteSkin(scene, output, skin, nodes, basis, units);
                    WriteMorphs(scene, output, mesh, skin, defaults, basis, units);
                }
                rendererIndex++;
            }
            if (source == null)
            {
                if (root.GetComponentInChildren<PlayGltfAnimationClip>(true)?.Initialized == true)
                    throw new NotSupportedException("This model has no retained source curves for runtime FBX animation export");
                return;
            }
            var animationBasis = basis * source.Basis;
            foreach (var clip in source.Clips)
            {
                int output = scene.AddAnimation(clipName(string.IsNullOrEmpty(clip.Name) ? "animation" : clip.Name),
                    clip.Duration, clip.TicksPerSecond == 0 ? 25 : clip.TicksPerSecond);
                foreach (var channel in clip.Nodes)
                {
                    if (channel.Info.Node < 0 || channel.Info.Node >= source.Nodes.Length)
                        throw new InvalidDataException("Invalid retained animation node");
                    scene.AddNodeChannel(output, nodes[source.Nodes[channel.Info.Node]],
                        ConvertChannel(channel, animationBasis, source.Units * units));
                }
                foreach (var channel in clip.Morphs)
                {
                    bool matched = false;
                    var bindings = channel.MeshIndices ?? Enumerable.Range(0, source.Meshes.Length)
                        .Where(i => source.MeshNames[i] == channel.MeshName).ToArray();
                    foreach (int i in bindings)
                    {
                        if (i < 0 || i >= source.Meshes.Length) throw new InvalidDataException("Invalid retained morph mesh index");
                        if (!outputMeshes.TryGetValue(source.Meshes[i], out var meshes)) continue;
                        foreach (int mesh in meshes) scene.AddMorphChannel(output, mesh, channel.Keys);
                        matched = true;
                    }
                    if (!matched) throw new InvalidDataException($"Retained morph channel has no exported mesh: {channel.MeshName}");
                }
            }
        }

        static void WriteSkin(AssimpNative.Scene scene, int mesh, SkinnedMeshRenderer renderer,
            Dictionary<Transform, int> nodes, Matrix4x4 basis, float units)
        {
            var source = renderer.sharedMesh;
            var bindPoses = source.bindposes; var bones = renderer.bones;
            if (bones.Length == 0 && bindPoses.Length == 0) return;
            if (bones.Length != bindPoses.Length) throw new InvalidDataException("Skin bone and bind-pose counts differ");
            var weights = new List<AssimpNative.VertexWeight>[bones.Length];
            for (int i = 0; i < weights.Length; ++i) weights[i] = new List<AssimpNative.VertexWeight>();
            var counts = source.GetBonesPerVertex(); var all = source.GetAllBoneWeights();
            int offset = 0;
            for (int vertex = 0; vertex < counts.Length; ++vertex)
                for (int j = 0; j < counts[vertex]; ++j)
                {
                    var weight = all[offset++];
                    if (weight.boneIndex < 0 || weight.boneIndex >= bones.Length) throw new InvalidDataException("Invalid exported bone index");
                    if (weight.weight > 0) weights[weight.boneIndex].Add(new AssimpNative.VertexWeight { Vertex = vertex, Weight = weight.weight });
                }
            for (int i = 0; i < bones.Length; ++i)
            {
                if (weights[i].Count == 0) continue;
                if (!nodes.TryGetValue(bones[i], out int node)) throw new InvalidDataException("Exported skin bone is outside model hierarchy");
                scene.AddBone(mesh, node, AssimpModelReader.ToRows(AssimpModelAnimation.ConvertMatrix(bindPoses[i], basis, units)), weights[i].ToArray());
            }
        }
        static void WriteMorphs(AssimpNative.Scene scene, int output, Mesh mesh, SkinnedMeshRenderer renderer,
            AssimpAnimationSource.MorphDefaults defaults, Matrix4x4 basis, float units)
        {
            if (mesh.blendShapeCount == 0) return;
            var positions = mesh.vertices; var normals = mesh.normals; var tangents = mesh.tangents;
            for (int target = 0; target < mesh.blendShapeCount; ++target)
            {
                if (mesh.GetBlendShapeFrameCount(target) != 1 || Mathf.Abs(mesh.GetBlendShapeFrameWeight(target, 0) - 100) > 1e-5f)
                    throw new NotSupportedException("FBX export of multi-frame or non-100-percent blend shapes requires explicit support");
                var dp = new Vector3[mesh.vertexCount]; var dn = new Vector3[mesh.vertexCount]; var dt = new Vector3[mesh.vertexCount];
                mesh.GetBlendShapeFrameVertices(target, 0, dp, dn, dt);
                float[] Convert(Vector3[] baseline, Vector3[] delta, float scale)
                {
                    if (baseline.Length == 0) return null;
                    var result = new float[checked(baseline.Length * 3)];
                    for (int i = 0; i < baseline.Length; ++i)
                    {
                        var v = basis.MultiplyVector(baseline[i] + delta[i]) * scale;
                        result[i * 3] = v.x; result[i * 3 + 1] = v.y; result[i * 3 + 2] = v.z;
                    }
                    return result;
                }
                float weight = defaults?.Weights != null && target < defaults.Weights.Length ? defaults.Weights[target] : renderer != null ? renderer.GetBlendShapeWeight(target) : 0;
                string name = defaults?.Names != null && target < defaults.Names.Length ? defaults.Names[target] : mesh.GetBlendShapeName(target);
                scene.AddMorphTarget(output, name, weight / 100, mesh.vertexCount,
                    Convert(positions, dp, units), Convert(normals, dn, 1),
                    Convert(tangents.Select(t => new Vector3(t.x, t.y, t.z)).ToArray(), dt, 1));
            }
        }
        internal static AssimpNative.NodeChannelData ConvertChannel(AssimpNative.NodeChannelData source, Matrix4x4 basis, float units)
        {
            AssimpNative.TransformKey[] Convert(AssimpNative.TransformKey[] keys, int kind)
            {
                return keys.Select(key =>
                {
                    if (kind == 1)
                    {
                        var q = AssimpModelAnimation.ConvertRotation(new Quaternion(key.X, key.Y, key.Z, key.W), basis);
                        key.X = q.x; key.Y = q.y; key.Z = q.z; key.W = q.w;
                    }
                    else
                    {
                        var v = new Vector3(key.X, key.Y, key.Z);
                        v = kind == 0 ? basis.MultiplyVector(v) * units : new Vector3(
                            Mathf.Abs(basis.m00) * v.x + Mathf.Abs(basis.m01) * v.y + Mathf.Abs(basis.m02) * v.z,
                            Mathf.Abs(basis.m10) * v.x + Mathf.Abs(basis.m11) * v.y + Mathf.Abs(basis.m12) * v.z,
                            Mathf.Abs(basis.m20) * v.x + Mathf.Abs(basis.m21) * v.y + Mathf.Abs(basis.m22) * v.z);
                        key.X = v.x; key.Y = v.y; key.Z = v.z;
                    }
                    return key;
                }).ToArray();
            }
            return new AssimpNative.NodeChannelData
            {
                Info = source.Info, Positions = Convert(source.Positions, 0),
                Rotations = Convert(source.Rotations, 1), Scales = Convert(source.Scales, 2)
            };
        }
    }
}
