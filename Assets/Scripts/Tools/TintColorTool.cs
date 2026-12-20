// Copyright 2026 The Open Brush Authors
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
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    /// Paints per-control-point color overrides inside the tool radius.
    /// Thumbstick press toggles between applying and clearing overrides.
    public class TintColorTool : ToggleStrokeModificationTool
    {
        [SerializeField] private Texture2D m_IconReplace;
        [SerializeField] private Texture2D m_IconClear;

        private bool m_ClearMode;
        private bool m_OwnsUndoGroup;
        private readonly Dictionary<Stroke, ModifyStrokePointColorsCommand> m_ActiveTintCommands = new();
        // Per linked group in the current drag: the copy that drives it (the first touched) and
        // the derivation that carries its colours to the other copies.
        private readonly Dictionary<SymmetryStrokeGroup, RederiveSymmetryGroupCommand> m_ActiveDerives = new();
        public float EffectAmount { get; set; } = 1f;

        protected override bool IsOn()
        {
            return !m_ClearMode;
        }

        public override void OnUpdateDetection()
        {
            if (!m_CurrentlyHot && m_ToolWasHot)
            {
                ResetToolRotation();
                ClearGpuFutureLists();
            }

            if (InputManager.m_Instance.GetCommandDown(InputManager.SketchCommands.Activate))
            {
                m_ActiveTintCommands.Clear();
                m_ActiveDerives.Clear();
                if (ApiManager.Instance.ActiveUndo == null)
                {
                    ApiManager.Instance.StartUndo();
                    m_OwnsUndoGroup = true;
                }
            }
            else if (m_OwnsUndoGroup && !InputManager.m_Instance.GetCommand(InputManager.SketchCommands.Activate))
            {
                EndOwnedUndoGroup();
            }
            else if (!InputManager.m_Instance.GetCommand(InputManager.SketchCommands.Activate))
            {
                m_ActiveTintCommands.Clear();
                m_ActiveDerives.Clear();
            }

            if (InputManager.m_Instance.GetCommandDown(InputManager.SketchCommands.ToggleReshape))
            {
                m_ClearMode = !m_ClearMode;
                StartToggleAnimation();
            }
        }

        public override void EnableTool(bool bEnable)
        {
            if (!bEnable)
            {
                EndOwnedUndoGroup();
            }
            base.EnableTool(bEnable);
        }

        public override void HideTool(bool bHide)
        {
            if (bHide)
            {
                EndOwnedUndoGroup();
            }
            base.HideTool(bHide);
        }

        protected override void OnAnimationSwitch()
        {
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, m_HapticsToggleOn);
        }

        // Keep the existing batch detector for ordinary canvases, including linked strokes.
        protected override bool UseImmStrokeIntersections =>
            App.Scene.animationUI_manager?.IsEditingDeferredPaint(m_CurrentCanvas) == true;

        protected override bool HandleImmStrokeIntersections(List<Stroke> strokes)
        {
            var pose = m_CurrentCanvas.Pose;
            bool changed = TintDeferredPaint(strokes, pose.inverse * m_ToolTransform.position,
                GetSize() / pose.scale, InputManager.Brush.GetTriggerRatio(), !m_ClearMode);
            if (changed) PlayTintFeedback();
            return changed;
        }

        internal bool TintDeferredPaint(List<Stroke> strokes, Vector3 toolPos, float radius,
            float pressure, bool applyingTint)
        {
            bool grouped = ApiManager.Instance.ActiveUndo != null;
            List<Stroke> changed = null;
            foreach (var stroke in strokes)
            {
                if (!TintStroke(stroke, toolPos, radius, pressure, applyingTint)) continue;
                // The intersection buffer is reused immediately. The projection needs its
                // own stable list until the next native update.
                (changed ??= new List<Stroke>()).Add(stroke);
            }
            if (changed == null) return false;
            if (grouped) App.Scene.animationUI_manager.PreviewDeferredTint(changed);
            return true;
        }

        protected override bool HandleIntersectionWithBatchedStroke(BatchSubset rGroup)
        {
            var pose = m_CurrentCanvas.Pose;
            bool changed = TintStroke(rGroup.m_Stroke, pose.inverse * m_ToolTransform.position,
                GetSize() / pose.scale, InputManager.Brush.GetTriggerRatio(), !m_ClearMode);
            if (changed) PlayTintFeedback();
            return changed;
        }

        private void PlayTintFeedback()
        {
            PlayModifyStrokeSound();
            InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, m_HapticsToggleOn);
        }

        private bool TintStroke(Stroke stroke, Vector3 toolPos, float maxDistance, float pressure, bool applyingTint)
        {
            int controlPointCount = stroke.m_ControlPoints.Length;
            if (controlPointCount == 0)
            {
                return false;
            }

            List<Color32?> newOverrideColors = stroke.m_OverrideColors != null &&
                                               stroke.m_OverrideColors.Count == controlPointCount
                ? stroke.m_OverrideColors.ToList()
                : new List<Color32?>(new Color32?[controlPointCount]);
            bool strokeIsModified = false;
            Color tintColor = PointerManager.m_Instance.PointerColor;
            Color baseColor = stroke.m_Color;
            float amount = pressure * EffectAmount * 0.5f;
            ColorOverrideMode targetMode = stroke.m_ColorOverrideMode;

            for (int i = 0; i < controlPointCount; i++)
            {
                float distance = Vector3.Distance(stroke.m_ControlPoints[i].m_Pos, toolPos);
                if (distance > maxDistance)
                {
                    continue;
                }

                if (applyingTint)
                {
                    if (targetMode != ColorOverrideMode.Replace)
                    {
                        // Preserve the visible colors of untouched points before changing the
                        // stroke-wide interpretation of overrides created by another source.
                        for (int j = 0; j < newOverrideColors.Count; j++)
                        {
                            if (newOverrideColors[j].HasValue)
                            {
                                newOverrideColors[j] = stroke.GetColor(j);
                            }
                        }
                        targetMode = ColorOverrideMode.Replace;
                        strokeIsModified = true;
                    }
                    Color existing = newOverrideColors[i].HasValue
                        ? (Color)newOverrideColors[i].Value
                        : baseColor;
                    // Lerp RGB only — preserve alpha (used by QuillFlatBrush for per-vertex opacity)
                    Color32 blended = Color.Lerp(existing, tintColor, amount);
                    blended.a = newOverrideColors[i].HasValue
                        ? newOverrideColors[i].Value.a
                        : ((Color32)baseColor).a;
                    if (!newOverrideColors[i].HasValue || !newOverrideColors[i].Value.Equals(blended))
                    {
                        newOverrideColors[i] = blended;
                        strokeIsModified = true;
                    }
                }
                else if (newOverrideColors[i].HasValue)
                {
                    newOverrideColors[i] = null;
                    strokeIsModified = true;
                }
            }

            if (!applyingTint && !newOverrideColors.Any(c => c.HasValue))
            {
                if (stroke.m_OverrideColors != null || targetMode != ColorOverrideMode.None)
                {
                    newOverrideColors = null;
                    targetMode = ColorOverrideMode.None;
                    strokeIsModified = true;
                }
            }

            if (strokeIsModified)
            {
                var undoParent = ApiManager.Instance.ActiveUndo;

                // A linked group is tinted through one copy, the first the drag touches; the
                // other copies are derived from it, so touching them directly does nothing.
                var group = SymmetryPeerEditing.IsLinked(stroke) ? stroke.SymmetryPeerGroup : null;
                if (group != null && undoParent != null &&
                    m_ActiveDerives.TryGetValue(group, out var activeDerive) &&
                    !ReferenceEquals(activeDerive.Source, stroke))
                {
                    return false;
                }

                ModifyStrokePointColorsCommand cmd;
                if (undoParent == null)
                {
                    cmd = new ModifyStrokePointColorsCommand(stroke, newOverrideColors, targetMode);
                    if (group != null) { RederiveSymmetryGroupCommand.Appearance(stroke, cmd); }
                    SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
                }
                else
                {
                    if (!m_ActiveTintCommands.TryGetValue(stroke, out cmd))
                    {
                        cmd = new ModifyStrokePointColorsCommand(
                            stroke, newOverrideColors, targetMode, undoParent);
                        m_ActiveTintCommands.Add(stroke, cmd);
                    }
                    else
                    {
                        cmd.UpdateEndState(newOverrideColors, targetMode);
                    }
                    if (group != null && !m_ActiveDerives.TryGetValue(group, out var derive))
                    {
                        // Before the tint is applied, so the instance data predates it.
                        derive = RederiveSymmetryGroupCommand.Appearance(stroke, undoParent);
                        m_ActiveDerives.Add(group, derive);
                    }
                    // Apply changes immediately while keeping this command inside the active undo group.
                    cmd.Redo();
                    if (group != null) { m_ActiveDerives[group].Refresh(); }
                }
            }

            return strokeIsModified;
        }

        public override void AssignControllerMaterials(InputManager.ControllerName controller)
        {
            if (controller == InputManager.ControllerName.Brush)
            {
                InputManager.Brush.Geometry.ShowTintMode(!m_ClearMode,
                    m_ClearMode ? m_IconClear : m_IconReplace);
            }
        }

        private void EndOwnedUndoGroup()
        {
            if (m_OwnsUndoGroup)
            {
                BaseCommand undoGroup = ApiManager.Instance.ActiveUndo;
                ApiManager.Instance.ActiveUndo = null;
                if (undoGroup != null && undoGroup.HasChildren)
                {
                    SketchSurfacePanel.m_Instance.m_LastCommand = undoGroup;
                    SketchMemoryScript.m_Instance.RecordCommand(undoGroup);
                }
                m_OwnsUndoGroup = false;
            }
            m_ActiveTintCommands.Clear();
            m_ActiveDerives.Clear();
        }
    }
} // namespace TiltBrush
