// SPDX-License-Identifier: Apache-2.0
using UnityEngine;
using UnityEngine.InputSystem;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        bool poseEnabled;
        RigLines skeleton, chain, selection, contour;
        public static bool Posing => Instance != null && Instance.poseEnabled && Instance.rig != null &&
            Instance.rig.Live;
        internal bool EditingModel => PickingBone || GestureActive || editingControl || drag != Drag.None;

        internal void ActivateModel(ModelWidget widget)
        {
            if (rig != null && rig.widget == widget && rig.Live) return;
            if (EditingModel) return;
            var target = GetOrCreateRig(widget);
            if (target == rig) return;
            if (poseEnabled) EndPose();
            SelectRig(target);
        }

        internal bool CanRetarget => rig?.human?.Valid == true;
        internal bool IsActiveRig(ModelWidget widget) => rig != null && rig.Live && rig.widget == widget;

        internal void BrowseLibrary(bool motions)
        {
            if (catalog.Count == 0) OpenBook();
            ShowLibraryTab(motions);
        }

        void UpdateVr()
        {
            if (App.CurrentState != App.AppState.Standard)
            {
                EndPose();
                return;
            }
            if (Keyboard.current != null && Keyboard.current.f8Key.wasPressedThisFrame)
                OpenPoseLibrary();
            if (poseEnabled && (rig == null || !rig.Live)) EndPose();
        }

        void DrawVrBones()
        {
            bool binding = (PickingBone || showBindingTarget) && RigidBinding && rig.Live;
            if (!Posing && !binding)
            {
                if (skeleton != null && skeleton.obj.activeSelf)
                {
                    skeleton.obj.SetActive(false);
                    chain.obj.SetActive(false);
                    selection.obj.SetActive(false);
                    contour.obj.SetActive(false);
                }
                return;
            }
            if (skeleton == null)
            {
                contour = new RigLines(transform, "Rig outline", new Color(0, 0, 0, .92f), true);
                contour.material.renderQueue = 3969;
                skeleton = new RigLines(transform, "Rig skeleton", new Color(.88f, .88f, .88f, .94f), true);
                chain = new RigLines(transform, "Dynamic joints", new Color(.46f, .46f, .46f, .93f), true);
                selection = new RigLines(transform, "Selected joints", Color.white, true);
                selection.material.renderQueue = 3973;
            }
            int target = binding ? (PickingBone ? candidateBone : rig.Selected) : -1;
            selection.material.color = binding ? Color.cyan : Color.white;
            skeleton.obj.SetActive(true);
            chain.obj.SetActive(true);
            selection.obj.SetActive(true);
            contour.obj.SetActive(true);
            float radius = Mathf.Clamp((Eye.transform.position - rig.widget.transform.position).magnitude * .0047f, .012f, .07f);
            for (int i = 0; i < rig.joints.Count; i++)
            {
                var j = rig.joints[i];
                if (!j.bone)
                    continue;
                bool marked = binding ? i == target : rig == pickedModel && picked.Contains(i);
                bool hover = !binding && rig == hoverModel && hovered.Contains(i);
                // After confirmation keep only the target and its outgoing segments visible.
                bool targetOnly = binding && !PickingBone;
                if (targetOnly && !marked && j.parent != target) continue;
                var lines = marked ? selection : j.dynamic ? chain : skeleton;
                float dot = radius * (marked ? 1.75f : hover ? 1.25f : 1);
                if (!targetOnly || marked)
                {
                    contour.Dot(j.bone.position, dot + radius * .5f);
                    lines.Dot(j.bone.position, dot);
                }
                if (j.parent >= 0 && (!targetOnly || j.parent == target) && j.skirt == rig.joints[j.parent].skirt)
                {
                    bool lit = binding ? j.parent == target : rig == pickedModel && picked.Contains(j.parent);
                    var shaft = lit ? selection : j.dynamic ? chain : skeleton;
                    float width = radius * (lit ? .64f : .25f);
                    contour.Tube(rig.joints[j.parent].bone.position, j.bone.position, width + radius * .28f);
                    shaft.Tube(rig.joints[j.parent].bone.position, j.bone.position, width);
                }
                if (marked || hover)
                {
                    var eye = Eye.transform;
                    float ring = radius * (marked ? 2.9f : 1.95f);
                    contour.Ring(j.bone.position, eye.right, eye.up, ring, radius * .55f);
                    selection.Ring(j.bone.position, eye.right, eye.up, ring, radius * .25f);
                }
            }
            contour.Flush();
            skeleton.Flush();
            chain.Flush();
            selection.Flush();
        }
    }
}
