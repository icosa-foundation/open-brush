// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    internal sealed partial class RigModel
    {
        readonly List<(SkinnedMeshRenderer skin, Mesh source, Mesh pose)> skirtMeshes =
            new List<(SkinnedMeshRenderer, Mesh, Mesh)>();
        public int SkirtMounts
        {
            get; private set;
        }
        public int SkirtWeights
        {
            get; private set;
        }
        static bool SkirtName(string raw)
        {
            string n = raw.ToLowerInvariant();
            return n.Contains("skirt") || n.Contains("裙") || n.Contains("スカート") ||
                n.Contains("치마") || n.Contains("dresshem") || n.Contains("dress_hem");
        }
        static bool UpperLeg(string raw)
        {
            string n = raw.ToLowerInvariant().Replace("_", "").Replace(" ", "").Replace("-", "");
            return n.Contains("upperleg") || n.Contains("upleg") || n.Contains("thigh") ||
                n.Contains("大腿") || n.Contains("太もも") || n.Contains("上足");
        }
        static bool Pelvis(string raw)
        {
            var n = raw.ToLowerInvariant();
            return n.Contains("hips") || n.Contains("pelvis") || n.Contains("骨盆") || n.Contains("腰");
        }
        // A number of VRM exporters parent the front/back skirt chains directly
        // under the thigh. Change the FK frame only, never rename/reparent nodes in
        // the original hierarchy (animation paths and shared prefabs stay intact).
        void ConfigureSkirts()
        {
            var hips = new Dictionary<Transform, Transform>();
            var skirts = new HashSet<Transform>();
            foreach (var j in joints)
            {
                int parent = j.parent;
                j.skirt = SkirtName(j.label) || (parent >= 0 && joints[parent].skirt);
                if (!j.skirt)
                    continue;
                skirts.Add(j.bone);
                if (parent < 0 || joints[parent].skirt)
                    continue;
                int leg = parent;
                while (leg >= 0 && !UpperLeg(joints[leg].label) && !Pelvis(joints[leg].label))
                    leg = joints[leg].parent;
                if (leg < 0 || !UpperLeg(joints[leg].label))
                    continue;
                int hip = joints[leg].parent;
                while (hip >= 0 && !Pelvis(joints[hip].label))
                    hip = joints[hip].parent;
                if (hip < 0)
                    hip = joints[leg].parent;
                if (hip < 0)
                    continue;
                j.parent = hip;
                j.mount = joints[hip].bone;
                j.originalPosition = j.bone.localPosition;
                j.originalRotation = j.bone.localRotation;
                j.mountPosition = j.mount.InverseTransformPoint(j.bone.position);
                j.rest = Quaternion.Inverse(j.mount.rotation) * j.bone.rotation;
                hips[joints[leg].bone] = j.mount;
                SkirtMounts++;
            }
            if (hips.Count == 0)
                return;
            foreach (var j in joints)
                j.depth = j.parent < 0 ? 0 : joints[j.parent].depth + 1;
            foreach (var skin in skins)
            {
                try
                {
                    CorrectSkirtWeights(skin, hips, skirts);
                }
                catch (Exception e) { Debug.LogWarning("[RigLab] Retained imported weights: " + e.Message); }
            }
            Debug.Log("[RigLab] Independent skirt anchors=" + SkirtMounts + " adjusted garment vertices=" + SkirtWeights);
        }
        static int Index(BoneWeight w, int n) => n == 0 ? w.boneIndex0 : n == 1 ? w.boneIndex1 : n == 2 ? w.boneIndex2 : w.boneIndex3;
        static float Amount(BoneWeight w, int n) => n == 0 ? w.weight0 : n == 1 ? w.weight1 : n == 2 ? w.weight2 : w.weight3;
        void CorrectSkirtWeights(SkinnedMeshRenderer skin, Dictionary<Transform, Transform> hips, HashSet<Transform> skirts)
        {
            var mesh = skin.sharedMesh;
            if (!mesh || !mesh.isReadable)
                return;
            // Preserve high-influence source meshes instead of truncating them to four weights.
            var counts = mesh.GetBonesPerVertex();
            for (int i = 0; i < counts.Length; i++)
                if (counts[i] > 4)
                    return;
            var bones = skin.bones;
            var toHip = new Dictionary<int, int>();
            var skirt = new HashSet<int>();
            for (int i = 0; i < bones.Length; i++)
            {
                if (!bones[i])
                    continue;
                if (skirts.Contains(bones[i]))
                    skirt.Add(i);
                if (hips.TryGetValue(bones[i], out var hip))
                {
                    int index = Array.IndexOf(bones, hip);
                    if (index >= 0)
                        toHip[i] = index;
                }
            }
            if (toHip.Count == 0 || skirt.Count == 0)
                return;
            var weights = mesh.boneWeights;
            if (weights.Length != mesh.vertexCount)
                return;
            var isSkirt = new bool[weights.Length];
            var isLeg = new bool[weights.Length];
            for (int v = 0; v < weights.Length; v++)
            {
                for (int k = 0; k < 4; k++)
                {
                    if (Amount(weights[v], k) <= 0)
                        continue;
                    var index = Index(weights[v], k);
                    if (skirt.Contains(index))
                        isSkirt[v] = true;
                    if (toHip.ContainsKey(index))
                        isLeg[v] = true;
                }
            }
            // The skin and the skirt may share the same renderer. Limit remapping to
            // genuine mixed skirt influences and garment submeshes containing skirt bones.
            var mats = skin.sharedMaterials;
            var garment = new bool[weights.Length];
            for (int s = 0; s < mesh.subMeshCount && s < mats.Length; s++)
            {
                if (!mats[s])
                    continue;
                string name = mats[s].name.ToLowerInvariant();
                if (!SkirtName(name) && !name.Contains("cloth") && !name.Contains("dress"))
                    continue;
                var indices = mesh.GetTriangles(s);
                if (!indices.Any(i => isSkirt[i]))
                    continue;
                foreach (int i in indices)
                    garment[i] = true;
            }
            int changes = 0;
            var indices4 = new int[4];
            var values4 = new float[4];
            for (int v = 0; v < weights.Length; v++)
            {
                if (!isLeg[v] || (!isSkirt[v] && !garment[v]))
                    continue;
                var w = weights[v];
                int used = 0;
                Array.Clear(values4, 0, 4);
                for (int k = 0; k < 4; k++)
                {
                    float value = Amount(w, k);
                    if (value <= 0)
                        continue;
                    int id = Index(w, k);
                    if (toHip.TryGetValue(id, out var h))
                        id = h;
                    int dst = Array.IndexOf(indices4, id, 0, used);
                    if (dst < 0)
                    {
                        dst = used++;
                        indices4[dst] = id;
                    }
                    values4[dst] += value;
                }
                Array.Sort(values4, indices4);
                weights[v] = new BoneWeight
                {
                    weight0 = values4[3], boneIndex0 = indices4[3], weight1 = values4[2], boneIndex1 = indices4[2],
                    weight2 = values4[1], boneIndex2 = indices4[1], weight3 = values4[0], boneIndex3 = indices4[0]
                };
                changes++;
            }
            if (changes == 0)
                return;
            var copy = Object.Instantiate(mesh);
            copy.name = mesh.name + " (RigLab pose)";
            copy.boneWeights = weights;
            skirtMeshes.Add((skin, mesh, copy));
            SkirtWeights += changes;
            skin.gameObject.AddComponent<RigGarmentMesh>().owned = copy;
        }
        void UseGarmentBind(bool edit)
        {
            foreach (var m in skirtMeshes)
                if (m.skin && m.source && m.pose)
                    m.skin.sharedMesh = edit ? m.pose : m.source;
        }
    }

    public sealed class RigGarmentMesh : MonoBehaviour
    {
        [NonSerialized] public Mesh owned;
        void OnDestroy()
        {
            if (owned)
                Destroy(owned);
        }
    }
}
#endif
