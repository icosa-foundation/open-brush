// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksModeButton : ToolButton
    {
        [SerializeField] private BlocksTool.EditMode m_Mode;
        private BlocksTool m_Tool;

        protected override void Start()
        {
            base.Start();
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            if (m_Mode == BlocksTool.EditMode.Select) m_Tool.SelectionIcon = m_ButtonTexture;
            m_Tool.ModeChanged += UpdateVisuals;
            UpdateVisuals();
        }

        protected override void OnDestroy()
        {
            if (m_Tool != null) m_Tool.ModeChanged -= UpdateVisuals;
            base.OnDestroy();
        }

        protected override void OnButtonPressed()
        {
            // ToolButton handles activation and pressing the current tool again to leave it.
            if (!m_ToggleActive || m_Tool.Mode == m_Mode) base.OnButtonPressed();
            m_Tool.SelectMode(m_Mode, m_ButtonTexture);
            if (SketchSurfacePanel.m_Instance.ActiveTool == m_Tool) m_Tool.ShowCurrentMode();
        }

        public override void UpdateVisuals()
        {
            base.UpdateVisuals();
            SetButtonSelected(m_ToggleActive && m_Tool != null && m_Tool.Mode == m_Mode);
        }
    }
}
