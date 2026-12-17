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
using com.google.apps.peltzer.client.model.core;
using OpenBrush.Multiplayer;
using UnityEngine;

namespace TiltBrush
{

    public class EraserTool : StrokeModificationTool
    {
        private bool m_DeletePart;
        private bool m_DissolvedThisPress;
        private LineRenderer m_PartOutline;
        private Material m_PartMaterial;
        private readonly BlocksTargetPreview m_BlocksPreview = new();
        private readonly BlocksResultPreview m_DissolvePreview = new();
        private BlocksTool.FaceHit m_DissolveHover;
        private MMesh m_DissolveResult;
        private bool m_DissolveAllowNoncoplanar;

        private void ClearDissolvePreview()
        {
            m_DissolvePreview.Clear();
            m_DissolveHover = default;
            m_DissolveResult = null;
        }

        private MMesh ResolveDissolve(BlocksTool.FaceHit hit, bool preview)
        {
            bool allowNoncoplanar = Config.AllowNoncoplanarFaces;
            if (allowNoncoplanar != m_DissolveAllowNoncoplanar ||
                hit.Widget != m_DissolveHover.Widget || hit.Part != m_DissolveHover.Part ||
                hit.Mesh != m_DissolveHover.Mesh ||
                hit.Face != m_DissolveHover.Face || hit.Kind != m_DissolveHover.Kind || hit.Index != m_DissolveHover.Index)
            {
                ClearDissolvePreview();
                m_DissolveAllowNoncoplanar = allowNoncoplanar;
                m_DissolveHover = hit;
                m_DissolveResult = ModelWidget.PreviewDissolve(hit, reportError: !preview);
            }
            if (preview && m_DissolveResult != null)
            {
                if (!m_DissolvePreview.HasGeometry)
                {
                    var doc = hit.Widget.EditableBlocksDocument ?? hit.Widget.Model.BlocksSource;
                    var meshes = new List<MMesh>(doc.meshes);
                    meshes[meshes.IndexOf(hit.Mesh)] = m_DissolveResult;
                    m_DissolvePreview.Build(hit.Widget, doc, meshes);
                }
                m_DissolvePreview.Draw(hit.LocalToWorld * Matrix4x4.Scale(Vector3.one * App.METERS_TO_UNITS) *
                    hit.Mesh.GetTransform().inverse);
            }
            return m_DissolveResult;
        }

        protected override void UpdateDetection()
        {
            if (!IsHot) m_DissolvedThisPress = false;
            if (PartModeSwitchPressed())
            {
                m_DeletePart = !m_DeletePart;
                ShowTargetMode(m_DeletePart ? "Delete Part" : "Erase Whole");
            }
            if (m_DeletePart && !m_DissolvedThisPress && !ToolHidden() &&
                BlocksTool.FindToolFace(m_ToolTransform.position, GetSize(), App.Scene.ActiveCanvas,
                    out var hover, pickParts: true))
            {
                if (m_PartOutline == null)
                {
                    var child = new GameObject("Delete Part preview");
                    child.transform.SetParent(transform, false);
                    m_PartOutline = child.AddComponent<LineRenderer>();
                    m_PartMaterial = new Material(Shader.Find("Unlit/Color")) { color = Color.cyan };
                    m_PartOutline.sharedMaterial = m_PartMaterial;
                    m_PartOutline.useWorldSpace = true;
                    m_PartOutline.widthMultiplier = 0.002f * App.METERS_TO_UNITS;
                }
                // Restore renderers before applying the edit, but keep the validated
                // revision until detection confirms which element was pressed.
                if (IsHot) m_DissolvePreview.Clear();
                else ResolveDissolve(hover, preview: true);
                m_PartMaterial.color = !IsHot && m_DissolveResult == null ? Color.red : Color.cyan;
                m_PartOutline.enabled = true;
                BlocksTool.DrawPartOutline(m_PartOutline, hover, Matrix4x4.identity);
            }
            else
            {
                ClearDissolvePreview();
                if (m_PartOutline != null) m_PartOutline.enabled = false;
            }
            if (!m_DeletePart && !IsHot && !ToolHidden() &&
                BlocksTool.FindToolFace(m_ToolTransform.position, GetSize(), App.Scene.ActiveCanvas, out var whole))
                m_BlocksPreview.Draw(whole, true, new Color(1, 0.15f, 0.07f, 0.55f));
            base.UpdateDetection();
        }

        protected override void OnDestroy()
        {
            if (m_PartMaterial != null) Destroy(m_PartMaterial);
            m_BlocksPreview.Dispose();
            m_DissolvePreview.Dispose();
            base.OnDestroy();
        }
        public float m_MaxSpinSpeed;
        public float m_SpinSpeedAcceleration;
        public float m_SpinSpeedDecay;
        private float m_SpinSpeed;
        private float m_SpinSpeedVel;
        private float m_SpinAmount;

        override public void HideTool(bool bHide)
        {
            base.HideTool(bHide);
            if (bHide) HidePartPreview();
            if (m_SketchSurface.IsInFreePaintMode())
            {
                m_ToolTransform.GetComponent<Renderer>().enabled = !bHide;
            }
        }

        private void HidePartPreview()
        {
            ClearDissolvePreview();
            if (m_PartOutline != null) m_PartOutline.enabled = false;
        }

        private void OnDisable() => HidePartPreview();

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) HidePartPreview();
        }

        override protected void UpdateAudioVisuals()
        {
            bool bToolHot = IsHot;
            if (bToolHot != m_ToolWasHot)
            {
                m_ToolTransform.GetComponent<Renderer>().material =
                    bToolHot ? m_ToolHotMaterial : m_ToolColdMaterial;
                RequestPlayAudio(bToolHot);
            }

            if (bToolHot)
            {
                m_SpinSpeedVel += (m_SpinSpeedAcceleration * Time.deltaTime);
                m_SpinSpeed = Mathf.Min(m_SpinSpeed + m_SpinSpeedVel * Time.deltaTime, m_MaxSpinSpeed);
            }
            else
            {
                m_SpinSpeed = Mathf.Max(m_SpinSpeed - m_SpinSpeedDecay * Time.deltaTime, 0.0f);
                m_SpinSpeedVel = 0.0f;
                // TODO: Can we find a better place for this? Ah crap mom is gonna get mad dinner is getting cold!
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
                m_ToolTransform.rotation = InputManager.Brush.Geometry.ToolAttachPoint.rotation *
                    Quaternion.AngleAxis(m_SpinAmount, Vector3.forward);
            }
            else
            {
                transform.position = SketchSurfacePanel.m_Instance.transform.position;
                transform.rotation = SketchSurfacePanel.m_Instance.transform.rotation;
            }
        }

        override public void IntersectionHappenedThisFrame()
        {
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.05f);
        }

        override protected bool HandleNonGpuWidgetIntersections(Vector3 center_GS, float radius_GS)
        {
            if (BlocksTool.FindToolFace(center_GS, radius_GS, m_CurrentCanvas, out var face, pickParts: m_DeletePart))
                return EraseMesh(face);
            return IntersectNonGpuModelWidgets(center_GS, radius_GS);
        }

        override protected bool HandleIntersectionWithWidget(GrabWidget widget)
        {
            if (widget is ModelWidget model && model.Model?.BlocksSource != null && string.IsNullOrEmpty(model.Subtree))
                return BlocksTool.FindToolFace(m_ToolTransform.position, GetSize(), m_CurrentCanvas,
                    out var face, model, pickParts: m_DeletePart) && EraseMesh(face);
            if (widget is MediaWidget && !widget.Pinned)
            {
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(new HideWidgetCommand(widget));
                AudioManager.m_Instance.ShowHideWidget(false, transform.position);
                PlayModifyStrokeSound();
                return true;
            }
            return false;
        }

        private bool EraseMesh(BlocksTool.FaceHit hit)
        {
            if (m_DeletePart)
            {
                if (m_DissolvedThisPress) return false;
                var result = ResolveDissolve(hit, preview: false);
                if (result == null || !hit.Widget.DissolveBlocksPart(hit, result)) return false;
                ClearDissolvePreview();
                m_DissolvedThisPress = true;
            }
            else if (!hit.Widget.EraseBlocksMesh(hit.Mesh.id)) return false;
            AudioManager.m_Instance.ShowHideWidget(false, transform.position);
            PlayModifyStrokeSound();
            return true;
        }

        override protected bool HandleIntersectionWithBatchedStroke(BatchSubset rGroup)
        {
            if (!rGroup.m_Active)
            {
                // Subset has already been deleted.
                // Collision detection is async and has latency, so theoretically we should expect this case.
                // However, in practice it's currently not possible; so flag it as unexpected.
                Debug.LogWarningFormat(
                    "{0}: Unexpected: deleting already-deleted stroke @ {1}",
                    rGroup.m_ParentBatch.ParentPool.Name, Time.frameCount);
                return false;
            }

            if (altSelect)
            {
                if (m_BatchFilter == null && rGroup.m_ParentBatch != null)
                    m_BatchFilter = rGroup.m_ParentBatch;

                if (!ReferenceEquals(m_BatchFilter, rGroup.m_ParentBatch))
                    return true;
            }
            else
                m_BatchFilter = null;

            if (m_DeletePart) return EraseStrokeSpan(rGroup.m_Stroke);
            SketchMemoryScript.m_Instance.MemorizeDeleteSelection(rGroup.m_Stroke);
            PlayModifyStrokeSound();
            return true;
        }

        override protected bool HandleIntersectionWithSolitaryObject(GameObject rGameObject)
        {
            if (m_DeletePart) return EraseStrokeSpan(rGameObject.GetComponent<BaseBrushScript>()?.Stroke);
            SketchMemoryScript.m_Instance.MemorizeDeleteSelection(rGameObject);
            PlayModifyStrokeSound();
            return true;
        }

        private bool EraseStrokeSpan(Stroke stroke)
        {
            if (stroke == null || SelectionManager.m_Instance.HasSelection ||
                MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM) return false;
            var pieces = StrokeCropping.CropStrokesToSphere(m_ToolTransform.position, GetSize(),
                new[] { stroke }, keepInside: false);
            if (pieces.Contains(stroke)) return false;
            PlayModifyStrokeSound();
            return true;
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
