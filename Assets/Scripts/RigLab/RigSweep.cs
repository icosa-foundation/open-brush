// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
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
        bool sweeping, previousTrigger, previousGrip, waitRelease, gripLatch, wandLatch;
        Vector3 previousTip;
        Quaternion handAtGrab;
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
            forwardOffset = (float)Field<BaseStrokeIntersectionTool>("m_PointerForwardOffset").GetValue(tool);
            range = tool.m_SizeRange;
            radius = Mathf.Clamp(tool.GetSize(), range.x, range.y);
            cool = tool.m_ToolColdMaterial;
            hot = tool.m_ToolHotMaterial;
            orbVisual = Element(transform, "Rig selection sphere", Vector3.zero).transform;
            orbVisual.gameObject.SetActive(false);
            Renderer CopyPart(string field)
            {
                var src = (Renderer)Field<ToggleStrokeModificationTool>(field).GetValue(tool);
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
            orbSkin = CopyPart("m_OnMesh");
            orbRotor = CopyPart("m_OnRotationMesh");
            orbSpin = orbRotor.transform;
            sweepOutline = new RigLines(orbVisual, "Selection volume", new Color(1, 1, 1, .75f), true);
            sweepOutline.material.renderQueue = 3974;
            sweepOutline.Ring(Vector3.zero, Vector3.right, Vector3.up, 1, .029f);
            sweepOutline.Ring(Vector3.zero, Vector3.right, Vector3.forward, 1, .014f);
            sweepOutline.Ring(Vector3.zero, Vector3.up, Vector3.forward, 1, .014f);
            sweepOutline.Flush();
            Debug.Log("[RigLab] Native selection visuals: " + orbSkin.name + " / " + orbRotor.name + " size=" + radius + " offset=" + forwardOffset);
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
        public static bool AdjustOrb(float amount)
        {
            if (!Posing)
                return false;
            var s = Instance;
            s.radius = Mathf.Clamp(s.radius + amount * (s.range.y - s.range.x), s.range.x, s.range.y);
            return true;
        }

        // Ordinary grips are consumed before Open Brush can latch onto a model or the
        // canvas. The non-brush hand can still pick up the floating control panel.
        public static bool ReserveGrip(ControllerInfo info)
        {
            var s = Instance;
            if (!s || (!s.poseEnabled && !s.gripLatch && !s.wandLatch))
                return false;
            bool brush = ReferenceEquals(info, InputManager.Brush);
            bool wand = ReferenceEquals(info, InputManager.Wand);
            if (!brush && !wand)
                return false;
            if (!Posing)
            {
                if (brush)
                    return s.gripLatch = s.gripLatch && info.GetVrInput(VrInput.Grip);
                return s.wandLatch = s.wandLatch && info.GetVrInput(VrInput.Grip);
            }
            if (brush)
                return true;
            var controls = SketchControlsScript.m_Instance;
            return !controls || (!controls.IsHoldingWidget(InputManager.ControllerName.Wand) &&
                !(controls.GetPotentialGrabWidget(InputManager.ControllerName.Wand) is PanelWidget));
        }
        public static bool BlockPanel(BasePanel panel) => Posing &&
            (panel.Type != WindPanel && panel.Type != LibraryPanel || Instance.sweeping || Instance.heldBone);
        public static GrabWidgetData FilterCandidate(GrabWidgetData candidate) =>
            Posing && !(candidate?.m_WidgetScript is PanelWidget) ? null : candidate;

        void BeginPose()
        {
            var controls = SketchControlsScript.m_Instance;
            if (controls.IsUserInteractingWithAnyWidget() && !controls.IsUserGrabbingAnyPanel())
            {
                ControllerConsoleScript.m_Instance.AddNewLine(RigText.Pick("Release the model before posing", "请先松开模型，再进入骨骼摆姿"));
                return;
            }
            MakeOrb();
            StopGesture(true);
            poseEnabled = true;
            waitRelease = true;
            gripLatch = wandLatch = false;
            rig.Pause();
            // A GPU intersection from the previous tool can be cached for three frames.
            Field<SketchControlsScript>("m_BackupBrushGrabData").SetValue(controls, null);
            Field<SketchControlsScript>("m_BackupWandGrabData").SetValue(controls, null);
            SilenceTool();
        }
        void SilenceTool()
        {
            var surface = SketchSurfacePanel.m_Instance;
            if (!surface)
                return;
            surface.RequestHideActiveTool(true);
            if (!surface.ActiveTool.ToolHidden())
                surface.ActiveTool.HideTool(true);
            var pointers = PointerManager.m_Instance;
            pointers.RequestPointerRendering(false);
            pointers.AllowPointerPreviewLine(false);
            pointers.EnableLine(false);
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
            }
            if (orbVisual)
                orbVisual.gameObject.SetActive(false);
        }
        void EndPose()
        {
            if (!poseEnabled)
                return;
            poseEnabled = false;
            StopGesture(true);
            gripLatch = InputManager.Brush != null && InputManager.Brush.GetVrInput(VrInput.Grip);
            wandLatch = InputManager.Wand != null && InputManager.Wand.GetVrInput(VrInput.Grip);
            var surface = SketchSurfacePanel.m_Instance;
            if (!surface)
                return;
            surface.ActiveTool?.EatInput();
            bool ui = SketchControlsScript.m_Instance.IsUserInteractingWithUI();
            surface.RequestHideActiveTool(ui);
            PointerManager.m_Instance.AllowPointerPreviewLine(!ui);
            PointerManager.m_Instance.RequestPointerRendering(!ui && surface.ShouldShowPointer());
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
        RigModel Sweep(Vector3 a, Vector3 b, float size, bool commit)
        {
            hovered.Clear();
            RigModel target = commit ? pickedModel : null;
            int seed = target == null ? -1 : sweepSeed;
            if (target == null)
            {
                float best = float.PositiveInfinity;
                foreach (var model in rigs)
                {
                    if (!model.Live)
                        continue;
                    for (int i = 0; i < model.joints.Count; i++)
                    {
                        int candidate = HitBone(model, i, a, b, size, out float dist, true);
                        if (candidate < 0 || dist >= best)
                            continue;
                        best = dist;
                        target = model;
                        seed = candidate;
                    }
                }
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
                    if (target != rig)
                        SelectRig(target);
                    if (target.Running)
                        target.Pause();
                    SelectJoint(seed);
                }
                picked.Add(hit);
            }
            if (!PreviewVR && picked.Count > old)
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, .025f);
            return target;
        }
        void BeginTurn(Quaternion hand)
        {
            if (picked.Count == 0 || pickedModel != rig || !rig.Live)
                return;
            roots.Clear();
            foreach (int id in picked)
            {
                var j = rig.joints[id];
                if (!j.bone)
                    continue;
                int p = j.parent;
                while (p >= 0 && !picked.Contains(p))
                    p = rig.joints[p].parent;
                if (p >= 0)
                    continue;
                roots.Add(new RotationRoot { joint = j, id = id });
            }
            if (roots.Count == 0)
                return;
            Remember();
            handAtGrab = hand;
            // Topological order: freeze wind only within the turned subtrees while gripping.
            for (int i = 0; i < rig.joints.Count; i++)
            {
                var j = rig.joints[i];
                j.held = picked.Contains(i) || (j.parent >= 0 && rig.joints[j.parent].held);
                if (j.held)
                {
                    j.primed = false;
                    j.ApplyPose();
                }
            }
            // Calibrate once per grip after any held spring chains are back in FK.
            for (int i = 0; i < roots.Count; i++)
            {
                var root = roots[i];
                root.Calibrate(hand, GripShaft(root.id));
                roots[i] = root;
            }
        }
        void RotateHeld(Quaternion hand)
        {
            var delta = hand * Quaternion.Inverse(handAtGrab);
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
            roots.Clear();
        }
        RigModel hoverModel;
        void Gesture(Vector3 tip, Quaternion orientation, bool trigger, bool grip)
        {
            if (pickedModel != null && (!pickedModel.Live || pickedModel != rig))
                StopGesture(true);
            if (grip)
            {
                sweeping = false;
                hovered.Clear();
                if (!previousGrip)
                    BeginTurn(orientation);
                if (heldBone)
                    RotateHeld(orientation);
            }
            else
            {
                if (previousGrip)
                    FinishTurn();
                if (trigger && !previousTrigger)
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
            }
            previousGrip = grip;
            previousTrigger = trigger;
            previousTip = tip;
        }
        void UpdateSweep()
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
            var gaze = SketchControlsScript.m_Instance.GazeObjectTransform();
            bool pointingAtPanel = gaze != null && (gaze == vrPanel.transform || (libraryPanel && gaze == libraryPanel.transform));
            if (!heldBone && !sweeping && pointingAtPanel)
            {
                StopGesture(false);
                waitRelease = trigger || grip;
                return;
            }
            if (waitRelease)
            {
                if (trigger || grip)
                    return;
                waitRelease = false;
            }
            var point = tip.position + tip.forward * forwardOffset;
            Gesture(point, tip.rotation, trigger, grip);
            PlaceOrb(point, tip.rotation, sweeping || heldBone);
        }
    }
}
#endif
