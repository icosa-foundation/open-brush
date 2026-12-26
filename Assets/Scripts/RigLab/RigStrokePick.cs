// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        internal bool PickingStroke { get; private set; }
        bool temporaryPoseTool;

        internal void ToggleStrokePick()
        {
            if (PickingStroke) { CancelStrokePick(); return; }
            if (BoundStrokeCount == 0) return;
            if (NativePanels)
            {
                temporaryPoseTool = !poseEnabled;
                if (temporaryPoseTool) BeginPose();
                if (!poseEnabled) { temporaryPoseTool = false; return; }
                SuspendGesture();
            }
            PickingStroke = true;
            NotifySkinChanged();
        }

        void CancelStrokePick()
        {
            if (!PickingStroke) return;
            PickingStroke = false;
            if (temporaryPoseTool && poseEnabled)
            {
                EndPose();
                SketchSurfacePanel.m_Instance.EatToolsInput();
            }
            temporaryPoseTool = false;
            NotifySkinChanged();
        }

        void PickStroke(Ray ray, float size = 0)
        {
            RunSkinAction(skin =>
            {
                if (skin.UnbindAt(ray, size)) CancelStrokePick();
                else BookNotice(RigText.Get("RIGLAB_SKIN_PICK_HINT"));
            });
        }
    }

    internal sealed partial class RigStrokeSkin
    {
        sealed class BoundBatch
        {
            public readonly SkinnedMeshRenderer renderer;
            public readonly List<(int end, Stroke stroke)> ranges = new();

            public BoundBatch(SkinnedMeshRenderer renderer) => this.renderer = renderer;
        }

        // Desktop picks along a ray. The VR orb picks the closest surface within its radius.
        static float Distance(Ray ray, bool orb, Vector3 a, Vector3 b, Vector3 c)
        {
            if (orb)
            {
                var q = RigSkinSurface.Closest(ray.origin, a, b, c);
                return (a * q.x + b * q.y + c * q.z - ray.origin).sqrMagnitude;
            }
            // Double-sided ray/triangle intersection for ribbon brushes.
            var ab = b - a;
            var ac = c - a;
            var p = Vector3.Cross(ray.direction, ac);
            float det = Vector3.Dot(ab, p);
            if (det == 0) return float.PositiveInfinity;
            var offset = ray.origin - a;
            float u = Vector3.Dot(offset, p) / det;
            if (u < 0 || u > 1) return float.PositiveInfinity;
            var cross = Vector3.Cross(offset, ab);
            float v = Vector3.Dot(ray.direction, cross) / det;
            if (v < 0 || u + v > 1) return float.PositiveInfinity;
            float t = Vector3.Dot(ac, cross) / det;
            return t >= 0 ? t : float.PositiveInfinity;
        }

        internal bool UnbindAt(Ray ray, float radius)
        {
            if (pending || bindings.Count == 0) return false;
            var mesh = new Mesh();
            try
            {
                var (group, stroke) = Pick(ray, radius, mesh);
                if (group == null) return false;
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new UnbindStrokeCommand(this, group, stroke));
                return true;
            }
            finally { Object.Destroy(mesh); }
        }

        (Binding, Stroke) Pick(Ray ray, float radius, Mesh mesh)
        {
            bool orb = radius > 0;
            float best = orb ? radius * radius : float.PositiveInfinity;
            Binding hit = null;
            Stroke picked = null;
            var vertices = new List<Vector3>();
            var indices = new List<int>();
            foreach (var group in bindings)
            foreach (var batch in group.batches)
            {
                var renderer = batch.renderer;
                if (!renderer || !renderer.enabled) continue;
                // Bake only on a press. Transform once per vertex into the orb/ray's space.
                renderer.BakeMesh(mesh, false);
                mesh.GetVertices(vertices);
                mesh.GetTriangles(indices, 0);
                var world = renderer.transform.localToWorldMatrix;
                for (int i = 0; i < vertices.Count; ++i)
                    vertices[i] = world.MultiplyPoint3x4(vertices[i]);
                int index = 0;
                foreach (var range in batch.ranges)
                {
                    for (; index < range.end; index += 3)
                    {
                        float d = Distance(ray, orb, vertices[indices[index]],
                            vertices[indices[index + 1]], vertices[indices[index + 2]]);
                        if (d >= best) continue;
                        best = d;
                        hit = group;
                        picked = range.stroke;
                    }
                }
            }
            return (hit, picked);
        }

        sealed class UnbindStrokeCommand : BaseCommand
        {
            readonly RigStrokeSkin skin;
            readonly Binding[] before, after;
            public override bool NeedsSave => true;

            public UnbindStrokeCommand(RigStrokeSkin skin, Binding group, Stroke stroke)
            {
                this.skin = skin;
                before = new[] { group };
                after = group.strokes.Length == 1 ? System.Array.Empty<Binding>() : new[]
                {
                    new Binding
                    {
                        id = group.id, modelFromCanvas = group.modelFromCanvas,
                        joint = group.joint, boneFromModel = group.boneFromModel,
                        boneFalloff = group.boneFalloff,
                        strokes = group.strokes.Where(s => s != stroke).ToArray()
                    }
                };
            }

            void Replace(Binding[] from, Binding[] to)
            {
                skin.Remove(from);
                try { skin.Add(to); }
                catch
                {
                    skin.Add(from);
                    throw;
                }
            }

            protected override void OnRedo() => Replace(before, after);
            protected override void OnUndo() => Replace(after, before);
        }
    }
}
