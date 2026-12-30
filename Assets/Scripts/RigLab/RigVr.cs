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

        void DrawSkeletons()
        {
            bool any = false;
            // The open desktop editor already draws its own interactive skeleton.
            if (App.CurrentState == App.AppState.Standard && (NativePanels || !open))
            {
                bool binding = (PickingBone || showBindingTarget) && RigidBinding;
                foreach (var model in rigs)
                {
                    bool posing = model == rig && Posing;
                    bool picking = model == rig && binding;
                    if ((!model.ShowBones && !posing && !picking) || !model.Live) continue;
                    if (!any) BeginSkeletons(binding);
                    any = true;
                    DrawSkeleton(model, posing, picking);
                }
            }

            if (any)
            {
                contour.Flush();
                skeleton.Flush();
                chain.Flush();
                selection.Flush();
            }
            else if (skeleton != null && skeleton.obj.activeSelf)
            {
                skeleton.obj.SetActive(false);
                chain.obj.SetActive(false);
                selection.obj.SetActive(false);
                contour.obj.SetActive(false);
            }
        }

        void BeginSkeletons(bool binding)
        {
            if (skeleton == null)
            {
                contour = new RigLines(transform, "Rig outline", new Color(0, 0, 0, .92f), true);
                contour.material.renderQueue = 3969;
                skeleton = new RigLines(transform, "Rig skeleton", new Color(.88f, .88f, .88f, .94f), true);
                chain = new RigLines(transform, "Dynamic joints", new Color(.46f, .46f, .46f, .93f), true);
                selection = new RigLines(transform, "Selected joints", Color.white, true);
                selection.material.renderQueue = 3973;
            }
            selection.material.color = binding ? Color.cyan : Color.white;
            skeleton.obj.SetActive(true);
            chain.obj.SetActive(true);
            selection.obj.SetActive(true);
            contour.obj.SetActive(true);
        }

        void DrawSkeleton(RigModel model, bool posing, bool binding)
        {
            int target = binding ? (PickingBone ? candidateBone : model.Selected) : -1;
            float radius = Mathf.Clamp((Eye.transform.position - model.widget.transform.position).magnitude * .0047f, .012f, .07f);
            for (int i = 0; i < model.joints.Count; i++)
            {
                var j = model.joints[i];
                if (!j.bone)
                    continue;
                bool marked = binding ? i == target : posing && model == pickedModel && picked.Contains(i);
                bool hover = !binding && posing && model == hoverModel && hovered.Contains(i);
                // Keep the full guide visible if requested, even after confirming a rigid target.
                bool targetOnly = binding && !PickingBone && !model.ShowBones;
                if (targetOnly && !marked && j.parent != target) continue;
                var lines = marked ? selection : j.dynamic ? chain : skeleton;
                float dot = radius * (marked ? 1.75f : hover ? 1.25f : 1);
                if (!targetOnly || marked)
                {
                    contour.Dot(j.bone.position, dot + radius * .5f);
                    lines.Dot(j.bone.position, dot);
                }
                if (j.parent >= 0 && (!targetOnly || j.parent == target) && j.skirt == model.joints[j.parent].skirt)
                {
                    bool lit = binding ? j.parent == target : posing && model == pickedModel && picked.Contains(j.parent);
                    var shaft = lit ? selection : j.dynamic ? chain : skeleton;
                    float width = radius * (lit ? .64f : .25f);
                    contour.Tube(model.joints[j.parent].bone.position, j.bone.position, width + radius * .28f);
                    shaft.Tube(model.joints[j.parent].bone.position, j.bone.position, width);
                }
                if (marked || hover)
                {
                    var eye = Eye.transform;
                    float ring = radius * (marked ? 2.9f : 1.95f);
                    contour.Ring(j.bone.position, eye.right, eye.up, ring, radius * .55f);
                    selection.Ring(j.bone.position, eye.right, eye.up, ring, radius * .25f);
                }
            }
        }
    }
}
