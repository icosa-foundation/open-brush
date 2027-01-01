// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        readonly HashSet<int> picked = new HashSet<int>();
        readonly HashSet<int> hovered = new HashSet<int>();
        readonly List<RotationRoot> roots = new List<RotationRoot>();
        RigModel pickedModel;
        bool sweeping, previousTrigger, previousGrip, waitRelease;
        Vector3 previousTip;
        Quaternion handAtGrab;
        LimbDrag limbDrag;
        bool heldBone => roots.Count != 0;
        float radius = .24f, forwardOffset = .1f;
        Vector2 range = new Vector2(.1f, .38f);
        Transform orbVisual, orbSpin;
        RigLines sweepOutline;
        Renderer orbSkin, orbRotor;
        Material cool, hot;
        float spin;
        bool orbHot;

        // Borrow only the selector's two render meshes. No regular selection, audio,
        // stroke intersection or widget manipulation component is attached to the orb.
        void MakeOrb()
        {
            if (orbVisual)
                return;
            var tool = SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.SelectionTool) as SelectionTool;
            if (!tool)
                tool = UnityEngine.Object.FindAnyObjectByType<SelectionTool>(FindObjectsInactive.Include);
            if (!tool)
                throw new InvalidOperationException("Selection tool visual missing");
            forwardOffset = tool.PointerOffset;
            range = tool.m_SizeRange;
            radius = Mathf.Clamp(tool.GetSize(), range.x, range.y);
            cool = tool.m_ToolColdMaterial;
            hot = tool.m_ToolHotMaterial;
            orbVisual = Element(transform, "Rig selection sphere", Vector3.zero).transform;
            orbVisual.gameObject.SetActive(false);
            Renderer CopyPart(Renderer src)
            {
                var go = Element(orbVisual, src.name, src.transform.localPosition);
                go.transform.localRotation = src.transform.localRotation;
                go.transform.localScale = src.transform.localScale;
                go.AddComponent<MeshFilter>().sharedMesh = src.GetComponent<MeshFilter>().sharedMesh;
                var dst = go.AddComponent<MeshRenderer>();
                dst.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                dst.receiveShadows = false;
                dst.sharedMaterial = cool;
                return dst;
            }
            orbSkin = CopyPart(tool.ActiveMesh);
            orbRotor = CopyPart(tool.RotationMesh);
            orbSpin = orbRotor.transform;
            sweepOutline = new RigLines(orbVisual, "Selection volume", new Color(1, 1, 1, .75f), true);
            sweepOutline.material.renderQueue = 3974;
            sweepOutline.Ring(Vector3.zero, Vector3.right, Vector3.up, 1, .029f);
            sweepOutline.Ring(Vector3.zero, Vector3.right, Vector3.forward, 1, .014f);
            sweepOutline.Ring(Vector3.zero, Vector3.up, Vector3.forward, 1, .014f);
            sweepOutline.Flush();
        }
        void PlaceOrb(Vector3 center, Quaternion rotation, bool active)
        {
            orbVisual.gameObject.SetActive(true);
            orbVisual.SetPositionAndRotation(center, rotation);
            orbVisual.localScale = Vector3.one * radius;
            if (active != orbHot)
            {
                orbHot = active;
                orbSkin.sharedMaterial = orbRotor.sharedMaterial = active ? hot : cool;
                sweepOutline.material.color = active ? Color.white : new Color(1, 1, 1, .75f);
            }
            spin = (spin + Time.unscaledDeltaTime * (active ? 650 : 75)) % 360;
            orbSpin.localRotation = Quaternion.AngleAxis(spin, Vector3.forward);
        }
        internal event Action BoneSelectionChanged;
        internal int SelectedBoneCount => pickedModel != null && pickedModel == rig && rig.Live
            ? picked.Count : 0;
        internal string SelectedBoneName => SelectedBoneCount == 1 ? rig.joints[sweepSeed].label : null;

        internal void ResetSelectedBones()
        {
            if (SelectedBoneCount == 0 || GestureActive) return;
            CheckPoseEdits();
            PauseForEdit();
            // Mounted joints use their parent's world frame. Apply parents first.
            for (int i = 0; i < rig.joints.Count; ++i)
                if (picked.Contains(i)) rig.ResetJoint(i);
            CheckPoseEdits();
        }

        internal bool GestureActive => sweeping || heldBone;
        internal float OrbSize => Mathf.InverseLerp(range.x, range.y, radius);
        internal void AdjustOrb(float amount) => radius = Mathf.Lerp(range.x, range.y, OrbSize + amount);

        void BeginPose()
        {
            var controls = SketchControlsScript.m_Instance;
            if (controls.IsUserInteractingWithAnyWidget() && !controls.IsUserGrabbingAnyPanel())
            {
                ControllerConsoleScript.m_Instance.AddNewLine(RigText.Get("RIGLAB_RELEASE_THE_MODEL_BEFORE_POSING"));
                return;
            }
            SketchSurfacePanel.m_Instance.EnableSpecificTool(BaseTool.ToolType.PoseTool);
        }

        internal void SetPosing(bool enabled)
        {
            if (poseEnabled == enabled) return;
            StopGesture(true);
            poseEnabled = enabled;
            if (!enabled) CancelStrokePick();
            BoneSettingsChanged?.Invoke();
            if (enabled)
            {
                MakeOrb();
                waitRelease = true;
            }
            else if (SketchControlsScript.m_Instance)
            {
                SketchControlsScript.m_Instance.EatGrabInput();
            }
        }

        internal void SuspendGesture()
        {
            StopGesture(false);
            waitRelease = true;
        }

        void StopGesture(bool clear)
        {
            sweeping = false;
            previousGrip = previousTrigger = false;
            FinishTurn();
            hovered.Clear();
            if (clear)
            {
                picked.Clear();
                pickedModel = null;
                BoneSelectionChanged?.Invoke();
            }
            if (orbVisual)
                orbVisual.gameObject.SetActive(false);
        }
        void EndPose()
        {
            if (poseEnabled) SketchSurfacePanel.m_Instance.EnableDefaultTool();
        }

        static float PointDistance2(Vector3 p, Vector3 from, Vector3 to)
        {
            Vector3 a = to - from;
            return (p - from - a * Mathf.Clamp01(Vector3.Dot(p - from, a) / Mathf.Max(1e-12f, a.sqrMagnitude))).sqrMagnitude;
        }
        // Minimum squared distance between the swept sphere's path and a bone shaft.
        // Check all four boundaries as well as the interior line/line minimum.
        static float ShaftDistance2(Vector3 a, Vector3 b, Vector3 x, Vector3 y)
        {
            var u = b - a;
            var v = y - x;
            var w = a - x;
            float aa = u.sqrMagnitude, bb = Vector3.Dot(u, v), cc = v.sqrMagnitude;
            float dd = Vector3.Dot(u, w), ee = Vector3.Dot(v, w);
            float det = aa * cc - bb * bb;
            if (det > 1e-10f)
            {
                float t = (bb * ee - cc * dd) / det, s = (aa * ee - bb * dd) / det;
                if (t >= 0 && t <= 1 && s >= 0 && s <= 1)
                    return (w + t * u - s * v).sqrMagnitude;
            }
            return Mathf.Min(Mathf.Min(PointDistance2(a, x, y), PointDistance2(b, x, y)),
                Mathf.Min(PointDistance2(x, a, b), PointDistance2(y, a, b)));
        }
        int HitBone(RigModel model, int id, Vector3 a, Vector3 b, float size, out float dist, bool precise = false)
        {
            var j = model.joints[id];
            dist = float.PositiveInfinity;
            if (!j.bone)
                return -1;
            Vector3 tip = j.bone.position;
            dist = PointDistance2(tip, a, b);
            int point = dist <= size * size ? id : -1;
            if (!precise && point >= 0)
                return point;
            if (j.parent < 0 || j.skirt != model.joints[j.parent].skirt)
                return point;
            var parent = model.joints[j.parent].bone;
            if (!parent)
                return point;
            var basePos = parent.position;
            float length = (tip - basePos).magnitude;
            // The joint owns its own neighborhood. The shaft turns around its proximal joint.
            if (length < 1e-5f || (!precise && length <= size * 1.55f))
                return point;
            float trim = precise ? Mathf.Min(.28f * length, .72f * size) : 1.45f * size;
            var end = tip + (basePos - tip) * (trim / length);
            float line = ShaftDistance2(a, b, basePos, end);
            if (line >= dist || line > size * size)
                return point;
            dist = line;
            return j.parent;
        }
        int sweepSeed = -1;
        Vector3 firstContact;
        bool extended;
        static bool Compatible(RigModel model, int seed, int id)
        {
            if (seed < 0)
                return true;
            if (model.joints[seed].skirt != model.joints[id].skirt)
                return false;
            if (model.joints[seed].dynamic == model.joints[id].dynamic)
                return true;
            // Do not pick loose strands hanging across a structural bone.
            // A chain attached below the starting joint can still be swept in.
            for (int parent = model.joints[id].parent; parent >= 0; parent = model.joints[parent].parent)
                if (parent == seed)
                    return true;
            return false;
        }
        int NearestBone(Vector3 a, Vector3 b, float size)
        {
            int seed = -1;
            float best = float.PositiveInfinity;
            for (int i = 0; i < rig.joints.Count; i++)
            {
                int candidate = HitBone(rig, i, a, b, size, out float dist, true);
                if (candidate < 0 || dist >= best)
                    continue;
                best = dist;
                seed = candidate;
            }
            return seed;
        }

        RigModel Sweep(Vector3 a, Vector3 b, float size, bool commit)
        {
            hovered.Clear();
            RigModel target = commit ? pickedModel : null;
            int seed = target == null ? -1 : sweepSeed;
            if (target == null)
            {
                seed = NearestBone(a, b, size);
                if (seed < 0) return null;
                target = rig;
            }
            if (target == null || !target.Live)
                return null;
            if (commit && pickedModel == null)
            {
                firstContact = b;
                extended = (b - a).sqrMagnitude > size * size * .16f;
            }
            if (commit && (b - firstContact).sqrMagnitude > size * size * .16f)
                extended = true;
            bool pointPick = !commit || !extended;
            int old = picked.Count;
            for (int i = 0; i < target.joints.Count; i++)
            {
                int hit = HitBone(target, i, a, b, size, out _, pointPick);
                if (hit < 0 || (pointPick && hit != seed) || !Compatible(target, seed, hit))
                    continue;
                hovered.Add(hit);
                if (!commit)
                    continue;
                if (pickedModel == null)
                {
                    pickedModel = target;
                    sweepSeed = seed;
                    SelectJoint(seed);
                }
                picked.Add(hit);
            }
            if (picked.Count > old)
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, .025f);
            return target;
        }
        void BeginTurn(Vector3 controller, Quaternion hand)
        {
            if (picked.Count == 0 || pickedModel != rig || !rig.Live)
                return;
            roots.Clear();
            PauseForEdit();
            handAtGrab = hand;
            // Parents precede children. Freeze the whole subtree, but rotate only its root.
            for (int i = 0; i < rig.joints.Count; i++)
            {
                var joint = rig.joints[i];
                bool parentHeld = joint.parent >= 0 && rig.joints[joint.parent].held;
                joint.held = joint.bone && (parentHeld || picked.Contains(i));
                if (!joint.held) continue;

                joint.primed = false;
                joint.ApplyPose();
                if (!parentHeld) roots.Add(new RotationRoot(joint));
            }
            if (picked.Count == 1 && roots.Count == 1 && picked.Contains(sweepSeed))
                limbDrag = LimbDrag.Begin(rig, sweepSeed, roots[0], controller);
        }

        void MoveHeld(Vector3 controller, Quaternion hand)
        {
            var delta = hand * Quaternion.Inverse(handAtGrab);
            if (limbDrag != null)
            {
                limbDrag.Move(controller, delta);
                return;
            }
            foreach (var root in roots)
            {
                root.Turn(delta);
            }
        }
        void FinishTurn()
        {
            if (pickedModel != null && heldBone)
                foreach (var j in pickedModel.joints)
                    j.held = false;
            limbDrag = null;
            roots.Clear();
            CheckPoseEdits();
        }
        RigModel hoverModel;
        void Gesture(Vector3 tip, Vector3 controller, Quaternion orientation, bool trigger, bool grip)
        {
            if (pickedModel != null && (!pickedModel.Live || pickedModel != rig))
                StopGesture(true);
            if (grip)
            {
                sweeping = false;
                hovered.Clear();
                if (!previousGrip)
                    BeginTurn(controller, orientation);
                if (heldBone)
                    MoveHeld(controller, orientation);
            }
            else
            {
                if (previousGrip)
                    FinishTurn();
                bool started = trigger && !previousTrigger;
                int previousCount = picked.Count;
                if (started)
                {
                    picked.Clear();
                    pickedModel = null;
                    sweeping = true;
                    previousTip = tip;
                }
                if (!trigger)
                    sweeping = false;
                // Don't connect across lost tracking / teleport discontinuities.
                var start = sweeping && (tip - previousTip).sqrMagnitude < 16 ? previousTip : tip;
                hoverModel = Sweep(start, tip, radius, sweeping);
                if (started || picked.Count != previousCount) BoneSelectionChanged?.Invoke();
            }
            previousGrip = grip;
            previousTrigger = trigger;
            previousTip = tip;
        }
        internal void UpdateSweep()
        {
            var brush = InputManager.Brush;
            if (brush == null || !brush.IsTrackedObjectValid || !brush.Geometry)
            {
                StopGesture(false);
                waitRelease = true;
                return;
            }
            var tip = brush.Geometry.ToolAttachPoint;
            bool trigger = brush.GetCommand(InputManager.SketchCommands.Activate);
            bool grip = brush.GetVrInput(VrInput.Grip);
            if (waitRelease)
            {
                if (trigger || grip)
                    return;
                waitRelease = false;
            }
            var point = tip.position + tip.forward * forwardOffset;
            if (PickingStroke)
            {
                PlaceOrb(point, tip.rotation, trigger);
                if (grip || BoundStrokeCount == 0) CancelStrokePick();
                else if (trigger) PickStroke(new Ray(point, tip.forward), radius);
                if (grip || trigger) waitRelease = true;
                return;
            }
            // Translation comes from the tracked grip, not the forward-offset selection orb.
            Gesture(point, brush.Transform.position, tip.rotation, trigger, grip);
            PlaceOrb(point, tip.rotation, sweeping || heldBone);
        }
    }
}
