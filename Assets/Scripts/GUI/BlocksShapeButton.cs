// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksShapeButton : LongPressButton
    {
        [SerializeField] private int m_Preset;
        [SerializeField] private Transform m_ListPickerPopup;
        private BlocksTool m_Tool;
        private BlocksTool.ShapeOptions m_Options;

        protected override void Start()
        {
            base.Start();
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            m_Options = m_Tool.OptionsFor(m_Preset);
            m_Tool.ShapeChanged += RefreshSelection;
            RefreshSelection();
        }

        protected override void OnDestroy()
        {
            if (m_Tool != null) m_Tool.ShapeChanged -= RefreshSelection;
            base.OnDestroy();
        }

        private void RefreshSelection()
        {
            SetButtonSelected(m_Tool.ShapePreset == m_Preset);
            SetExtraDescriptionText($"{m_Options.Labels[m_Options.Selected]} (hold to change)");
        }

        protected override void OnLongPress()
        {
            var panel = m_Manager.GetPanelForPopUps();
            if (panel == null) return;
            panel.CreatePopUp(m_ListPickerPopup.gameObject, Vector3.zero, false, true);
            panel.PositionPopUp(transform.position + transform.forward * panel.PopUpOffset);
            ResetState();
            if (panel.PanelPopUp is StringItemPickerPopup popup)
            {
                popup.Configure(m_Options.Labels, m_Options.Selected, OnOptionSelected);
            }
        }

        private void OnOptionSelected(int index)
        {
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            m_Tool.SelectShape(m_Preset, index);
        }

        protected override void OnButtonPressed()
        {
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            m_Tool.SelectShape(m_Preset);
        }
    }
}
