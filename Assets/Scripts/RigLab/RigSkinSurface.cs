// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    // Nearest-triangle lookup in the model's bind space. Built only for a bind or reload.
    internal sealed class RigSkinSurface
    {
        struct Triangle
        {
            public int a, b, c;
            public Vector3 center;
        }

        sealed class Node
        {
            public Bounds bounds;
            public Node left, right;
            public int start, end;
        }

        readonly List<Vector3> vertices = new List<Vector3>();
        readonly List<BoneWeight> weights = new List<BoneWeight>();
        readonly List<Triangle> triangles = new List<Triangle>();
        readonly Node tree;
        internal readonly Transform[] bones;
        internal readonly Matrix4x4[] bindposes;

        // UnityGLTF keeps glTF inverse bind matrices in scene space. The skinned
        // mesh node's transform (often a scaled armature) must not be applied again.
        internal static Matrix4x4 ModelFromMesh(Transform root, SkinnedMeshRenderer skin)
        {
            return root.TryGetComponent<UnityGLTF.InstantiatedGLTFObject>(out _)
                ? Matrix4x4.identity
                : root.worldToLocalMatrix * skin.transform.localToWorldMatrix;
        }

        internal RigSkinSurface(Transform root, IEnumerable<SkinnedMeshRenderer> skins)
        {
            var palette = new List<Transform>();
            var matrices = new List<Matrix4x4>();
            foreach (var skin in skins)
            {
                if (!skin || !skin.sharedMesh || !skin.enabled) continue;
                var mesh = skin.sharedMesh;
                if (!mesh.isReadable) continue;
                var sourceWeights = mesh.boneWeights;
                var sourceBones = skin.bones;
                var bind = mesh.bindposes;
                if (sourceWeights.Length != mesh.vertexCount || bind.Length != sourceBones.Length) continue;
                var local = ModelFromMesh(root, skin);
                int vertexBase = vertices.Count, boneBase = palette.Count;
                foreach (var vertex in mesh.vertices) vertices.Add(local.MultiplyPoint3x4(vertex));
                var inverse = local.inverse;
                for (int i = 0; i < bind.Length; ++i)
                {
                    palette.Add(sourceBones[i]);
                    matrices.Add(bind[i] * inverse);
                }
                foreach (var source in sourceWeights)
                {
                    var w = source;
                    w.boneIndex0 += boneBase;
                    w.boneIndex1 += boneBase;
                    w.boneIndex2 += boneBase;
                    w.boneIndex3 += boneBase;
                    weights.Add(w);
                }
                var indices = mesh.triangles;
                for (int i = 0; i + 2 < indices.Length; i += 3)
                {
                    int a = vertexBase + indices[i], b = vertexBase + indices[i + 1], c = vertexBase + indices[i + 2];
                    triangles.Add(new Triangle
                    {
                        a = a, b = b, c = c,
                        center = (vertices[a] + vertices[b] + vertices[c]) / 3
                    });
                }
            }
            if (triangles.Count == 0) throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_NO_SURFACE"));
            bones = palette.ToArray();
            bindposes = matrices.ToArray();
            tree = Build(0, triangles.Count);
        }

        // Split along the longest axis and search the nearer child first.
        static readonly IComparer<Triangle>[] axes = {
            Comparer<Triangle>.Create((a,b) => a.center.x.CompareTo(b.center.x)),
            Comparer<Triangle>.Create((a,b) => a.center.y.CompareTo(b.center.y)),
            Comparer<Triangle>.Create((a,b) => a.center.z.CompareTo(b.center.z))
        };

        Node Build(int start, int end)
        {
            var node = new Node
            {
                start = start, end = end,
                bounds = new Bounds(vertices[triangles[start].a], Vector3.zero)
            };
            for (int i = start; i < end; ++i)
            {
                var t = triangles[i];
                node.bounds.Encapsulate(vertices[t.a]);
                node.bounds.Encapsulate(vertices[t.b]);
                node.bounds.Encapsulate(vertices[t.c]);
            }
            if (end - start <= 12) return node;
            var size = node.bounds.size;
            int axis = size.x >= size.y ? 0 : 1;
            if (size.z > size[axis]) axis = 2;
            triangles.Sort(start, end - start, axes[axis]);
            int middle = start + (end - start) / 2;
            node.left = Build(start, middle);
            node.right = Build(middle, end);
            return node;
        }

        // Closest point expressed as barycentric weights, including edge and vertex regions.
        internal static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            var ab = b - a;
            var ac = c - a;
            var n = Vector3.Cross(ab, ac);
            float area = n.sqrMagnitude;
            if (area > 0)
            {
                float v = Vector3.Dot(Vector3.Cross(p - a, ac), n) / area;
                float w = Vector3.Dot(Vector3.Cross(ab, p - a), n) / area;
                if (v >= 0 && w >= 0 && v + w <= 1) return new Vector3(1 - v - w, v, w);
            }
            float Edge(Vector3 origin, Vector3 edge) => edge.sqrMagnitude == 0 ? 0 :
                Mathf.Clamp01(Vector3.Dot(p - origin, edge) / edge.sqrMagnitude);
            float x = Edge(a, ab), y = Edge(a, ac), z = Edge(b, c - b);
            float dx = (a + x * ab - p).sqrMagnitude, dy = (a + y * ac - p).sqrMagnitude;
            float dz = (b + z * (c - b) - p).sqrMagnitude;
            if (dz < dx && dz < dy) return new Vector3(0, 1 - z, z);
            return dx < dy ? new Vector3(1 - x, x, 0) : new Vector3(1 - y, 0, y);
        }

        void Search(Node node, Vector3 p, ref float best, ref Triangle hit, ref Vector3 bary)
        {
            if (node.bounds.SqrDistance(p) >= best) return;
            if (node.left != null)
            {
                bool left = node.left.bounds.SqrDistance(p) <= node.right.bounds.SqrDistance(p);
                Search(left ? node.left : node.right, p, ref best, ref hit, ref bary);
                Search(left ? node.right : node.left, p, ref best, ref hit, ref bary);
                return;
            }
            for (int i = node.start; i < node.end; ++i)
            {
                var t = triangles[i];
                var a = vertices[t.a];
                var b = vertices[t.b];
                var c = vertices[t.c];
                var q = Closest(p, a, b, c);
                float d = (q.x * a + q.y * b + q.z * c - p).sqrMagnitude;
                if (d >= best) continue;
                best = d;
                hit = t;
                bary = q;
            }
        }

        // At most twelve influences per triangle. Merge repeated bones before keeping the top four.
        struct Influence { public int bone; public float weight; }
        readonly Influence[] influences = new Influence[12];
        int count;

        void Add(int bone, float amount)
        {
            if (amount <= 0 || bone < 0 || bone >= bones.Length || !bones[bone]) return;
            for (int i = 0; i < count; ++i)
                if (influences[i].bone == bone) { influences[i].weight += amount; return; }
            influences[count++] = new Influence { bone = bone, weight = amount };
        }

        void Blend(BoneWeight w, float amount)
        {
            Add(w.boneIndex0, amount * w.weight0);
            Add(w.boneIndex1, amount * w.weight1);
            Add(w.boneIndex2, amount * w.weight2);
            Add(w.boneIndex3, amount * w.weight3);
        }

        internal BoneWeight Sample(Vector3 p)
        {
            float best = float.PositiveInfinity;
            Triangle t = default;
            Vector3 q = default;
            Search(tree, p, ref best, ref t, ref q);
            count = 0;
            Blend(weights[t.a], q.x);
            Blend(weights[t.b], q.y);
            Blend(weights[t.c], q.z);
            float sum = 0;
            for (int i = 0; i < 4; ++i)
            {
                if (i >= count) { influences[i] = default; continue; }
                for (int j = i + 1; j < count; ++j)
                    if (influences[j].weight > influences[i].weight)
                        (influences[i], influences[j]) = (influences[j], influences[i]);
                sum += influences[i].weight;
            }
            if (!(sum > 0)) throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_NO_SURFACE"));
            return new BoneWeight
            {
                boneIndex0 = influences[0].bone, weight0 = influences[0].weight / sum,
                boneIndex1 = influences[1].bone, weight1 = influences[1].weight / sum,
                boneIndex2 = influences[2].bone, weight2 = influences[2].weight / sum,
                boneIndex3 = influences[3].bone, weight3 = influences[3].weight / sum
            };
        }
    }
}
