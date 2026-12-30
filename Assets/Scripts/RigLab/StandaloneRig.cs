// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    // Stored on the model template. Unity remaps the joint references for each instance.
    internal sealed class StandaloneRig : MonoBehaviour
    {
        [SerializeField] private Transform[] m_Joints;
        [SerializeField] private Matrix4x4[] m_Rest;
        [SerializeField] private Bounds m_Bounds;

        internal Transform[] Joints => m_Joints;
        internal Bounds Bounds => m_Bounds;

        internal static bool Attach(GameObject root, IEnumerable<Transform> candidates)
        {
            var joints = candidates.Where(t => t && t != root.transform && t.IsChildOf(root.transform))
                .Distinct().ToArray();
            if (joints.Length < 2) return false;

            var included = new HashSet<Transform>(joints);
            if (!joints.Any(j => included.Contains(j.parent))) return false;
            var local = root.transform.worldToLocalMatrix;
            var rest = joints.Select(j => local * j.localToWorldMatrix).ToArray();
            var bounds = new Bounds(rest[0].GetColumn(3), Vector3.zero);
            foreach (var matrix in rest) bounds.Encapsulate(matrix.GetColumn(3));
            float span = bounds.size.magnitude;
            if (!(span > 0) || float.IsInfinity(span)) return false;

            // A straight chain still needs a grabbable volume on the other two axes.
            bounds.Expand(span * .06f);
            var rig = root.AddComponent<StandaloneRig>();
            rig.m_Joints = joints;
            rig.m_Rest = rest;
            rig.m_Bounds = bounds;
            return true;
        }

        internal void GetRestTransforms(Dictionary<Transform, Matrix4x4> result)
        {
            var world = transform.localToWorldMatrix;
            for (int i = 0; i < m_Joints.Length; i++)
                result.Add(m_Joints[i], world * m_Rest[i]);
        }

        // A skeleton has no visible renderer to prompt the first hover.
        // Only the library thumbnail needs geometry. In the sketch Rig Lab draws the live joints.
        internal void CreatePreview()
        {
            var lines = new RigLines(transform, "Rig preview", Color.white);
            var positions = new Dictionary<Transform, Vector3>();
            float radius = m_Bounds.size.magnitude * .012f;
            for (int i = 0; i < m_Joints.Length; i++)
                positions.Add(m_Joints[i], m_Rest[i].GetColumn(3));
            foreach (var joint in m_Joints)
            {
                var point = positions[joint];
                lines.Dot(point, radius);
                if (positions.TryGetValue(joint.parent, out var parent))
                    lines.Tube(parent, point, radius * .65f);
            }
            lines.Flush();
            lines.obj.AddComponent<AssimpModelResources>().Initialize(new UnityEngine.Object[]
            {
                lines.obj.GetComponent<MeshFilter>().sharedMesh, lines.material
            });
        }

        private void Start()
        {
            var widget = GetComponentInParent<ModelWidget>();
            if (widget && widget.ExportModelRoot == transform && RigLab.Instance)
                RigLab.Instance.GetOrCreateRig(widget);
        }
    }
}
