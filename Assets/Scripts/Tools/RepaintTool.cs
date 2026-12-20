// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{

    public class RepaintTool : StrokeModificationTool
    {
        public float m_SpinSpeedAcceleration;
        public float m_MaxSpinSpeed;
        public float m_SpinSpeedDecay;
        private float m_SpinSpeedVel;
        private float m_SpinSpeed;
        private float m_SpinAmount;
        private readonly VoxToolTarget m_VoxTarget = new();
        private readonly HashSet<ModelWidget> m_RecoloredVoxWidgets = new();
        private Color32 m_VoxColor;

        public override void EnableTool(bool enable)
        {
            base.EnableTool(enable);
            m_VoxTarget.Clear();
            m_RecoloredVoxWidgets.Clear();
        }

        override protected void Awake()
        {
            base.Awake();

            PointerManager.m_Instance.OnPointerColorChange += UpdateMaterialColors;
            // Modify an instance of the materials, not the original materials
            m_ToolColdMaterial = Instantiate(m_ToolColdMaterial);
            m_ToolHotMaterial = Instantiate(m_ToolHotMaterial);
            m_ToolTransform.GetComponent<Renderer>().material = m_ToolColdMaterial;
            UpdateMaterialColors();
        }

        void UpdateMaterialColors()
        {
            m_ToolColdMaterial.color = PointerManager.m_Instance.PointerColor;
            m_ToolHotMaterial.SetColor("_BorderColor", PointerManager.m_Instance.PointerColor);
            m_ToolHotMaterial.SetColor("_BorderColor2", PointerManager.m_Instance.PointerColor);
        }

        override public void HideTool(bool bHide)
        {
            base.HideTool(bHide);
            if (bHide) m_RecoloredVoxWidgets.Clear();
            if (m_SketchSurface.IsInFreePaintMode())
            {
                m_ToolTransform.GetComponent<Renderer>().enabled = !bHide;
            }
        }

        override public void IntersectionHappenedThisFrame()
        {
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        override protected bool HandleNonGpuWidgetIntersections(Vector3 center_GS, float radius_GS)
        {
            // Batched GPU detection already supplies model widget hits. The CPU stroke
            // paths need their own occupied-cell query for voxel recoloring.
            if (!PointerManager.m_Instance.RecolorOn ||
                (App.Config.m_UseBatchedBrushes && App.Config.m_GpuIntersectionEnabled)) return false;
            return m_VoxTarget.TryFindCell(m_CurrentCanvas, center_GS, radius_GS, out var voxel) &&
                HandleIntersectionWithWidget(voxel.Widget);
        }

        override protected bool HandleIntersectionWithWidget(GrabWidget widget)
        {
            // Rebrush, resize and jitter have no voxel equivalent.
            if (!PointerManager.m_Instance.RecolorOn || widget is not ModelWidget modelWidget ||
                modelWidget.Pinned || m_RecoloredVoxWidgets.Contains(modelWidget)) return false;
            var document = m_VoxTarget.GetDocument(modelWidget);
            if (document == null) return false;
            Color32 color = App.BrushColor.CurrentColor;
            bool changed = VoxToolTarget.Edit(modelWidget, document, vox => vox.RecolorAllVoxels(color));
            m_RecoloredVoxWidgets.Add(modelWidget);
            if (changed) PlayModifyStrokeSound();
            return changed;
        }

        override protected void UpdateDetection()
        {
            Color32 color = App.BrushColor.CurrentColor;
            if (!IsHot || !color.Equals(m_VoxColor)) m_RecoloredVoxWidgets.Clear();
            m_VoxColor = color;
            // If we just went cold, reset our detection lists.
            // This is done before base.UpdateDetection() because our m_ToolWasHot flag is
            // updated in that call.
            if (m_ToolWasHot && !IsHot)
            {
                ClearGpuFutureLists();
            }

            base.UpdateDetection();
        }

        override protected void UpdateAudioVisuals()
        {
            bool bToolHot = IsHot;
            if (bToolHot != m_ToolWasHot)
            {
                m_ToolTransform.GetComponent<Renderer>().material =
                    bToolHot ? m_ToolHotMaterial : m_ToolColdMaterial;
            }

            RequestPlayAudio(bToolHot);

            if (IsHot)
            {
                m_SpinSpeedVel -= m_SpinSpeedAcceleration * Time.deltaTime;
                m_SpinSpeed = m_SpinSpeed + m_SpinSpeedVel * Time.deltaTime;
                if (m_SpinSpeed < -m_MaxSpinSpeed || m_SpinSpeed > m_MaxSpinSpeed)
                {
                    m_SpinSpeed = Mathf.Clamp(m_SpinSpeed, -m_MaxSpinSpeed, m_MaxSpinSpeed);
                    m_SpinSpeedVel = 0.0f;
                }
            }
            else
            {
                float speedDelta = m_SpinSpeedDecay * Time.deltaTime;
                m_SpinSpeed = Mathf.Sign(m_SpinSpeed) * Mathf.Max(Mathf.Abs(m_SpinSpeed) - speedDelta, 0.0f);
                m_SpinSpeedVel = 0.0f;
                m_BatchFilter = null;
            }
            m_SpinAmount += m_SpinSpeed * Time.deltaTime;
        }

        override protected void SnapIntersectionObjectToController()
        {
            if (m_LockToController)
            {
                Vector3 toolPos = InputManager.Brush.Geometry.ToolAttachPoint.position +
                    InputManager.Brush.Geometry.ToolAttachPoint.forward * m_PointerForwardOffset;
                m_ToolTransform.position = toolPos;

                Quaternion qTool = InputManager.Brush.Geometry.ToolAttachPoint.rotation *
                    Quaternion.AngleAxis(m_SpinAmount, Vector3.forward);
                m_ToolTransform.rotation = qTool;
            }
            else
            {
                transform.position = SketchSurfacePanel.m_Instance.transform.position;
                transform.rotation = SketchSurfacePanel.m_Instance.transform.rotation;
            }
        }

        internal static bool CanRepaintImmPaint
        {
            get
            {
                // Position jitter can modify control points independently of the jitter toggle.
                var pm = PointerManager.m_Instance;
                if (pm == null || pm.JitterOn || pm.positionJitter != 0) return false;
                if (!pm.RebrushOn) return pm.RecolorOn || pm.ResizeOn;

                // Check the same destination brush as MemorizeStrokeRepaint before picking.
                // An unsupported destination needs the canvas for the entire combined edit.
                var brush = pm.GetPointer(InputManager.ControllerName.Brush)?.CurrentBrush;
                return brush != null && FrameAnimation.ImmAnimationTrackSnapshot.SupportsBrush(brush.m_Guid);
            }
        }

        protected override bool UseImmStrokeIntersections => CanRepaintImmPaint;

        protected override bool HandleImmStrokeIntersections(List<Stroke> strokes)
        {
            var pm = PointerManager.m_Instance;
            bool changed = false;
            foreach (var stroke in strokes)
                changed |= SketchMemoryScript.m_Instance.MemorizeStrokeRepaint(
                    stroke, pm.RecolorOn, pm.RebrushOn, pm.ResizeOn);
            if (changed) PlayModifyStrokeSound();
            return changed;
        }

        override protected bool HandleIntersectionWithBatchedStroke(BatchSubset rGroup)
        {
            if (altSelect)
            {
                if (m_BatchFilter == null && rGroup.m_ParentBatch != null)
                    m_BatchFilter = rGroup.m_ParentBatch;

                if (!ReferenceEquals(m_BatchFilter, rGroup.m_ParentBatch))
                    return true;
            }
            else
                m_BatchFilter = null;
            var pm = PointerManager.m_Instance;
            var didRepaint = SketchMemoryScript.m_Instance.MemorizeStrokeRepaint(
                rGroup.m_Stroke, pm.RecolorOn, pm.RebrushOn, pm.ResizeOn, pm.JitterOn);
            if (didRepaint) { PlayModifyStrokeSound(); }
            return didRepaint;
        }

        override protected bool HandleIntersectionWithSolitaryObject(GameObject rGameObject)
        {
            var pm = PointerManager.m_Instance;
            var didRepaint = SketchMemoryScript.m_Instance.MemorizeStrokeRepaint(
                rGameObject, pm.RecolorOn, pm.RebrushOn, pm.ResizeOn, pm.JitterOn);
            if (didRepaint) { PlayModifyStrokeSound(); }
            return didRepaint;
        }

        override public void AssignControllerMaterials(InputManager.ControllerName controller)
        {
            if (controller == InputManager.ControllerName.Brush)
            {
                InputManager.Brush.Geometry.ShowBrushSizer();
            }
        }

    }
} // namespace TiltBrush
