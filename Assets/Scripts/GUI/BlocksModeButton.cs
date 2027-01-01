// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksModeButton : ToolButton
    {
        [SerializeField] private BlocksTool.EditMode m_Mode;
        private BlocksTool m_BlocksTool;

        protected override void Start()
        {
            base.Start();
            m_BlocksTool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            m_BlocksTool.ModeChanged += UpdateVisuals;
            UpdateVisuals();
        }

        protected override void OnDestroy()
        {
            if (m_BlocksTool != null) m_BlocksTool.ModeChanged -= UpdateVisuals;
            base.OnDestroy();
        }

        protected override void OnButtonPressed()
        {
            // ToolButton handles activation and pressing the current tool again to leave it.
            if (!m_ToggleActive || m_BlocksTool.Mode == m_Mode) base.OnButtonPressed();
            m_BlocksTool.SelectMode(m_Mode);
        }

        public override void UpdateVisuals()
        {
            base.UpdateVisuals();
            SetButtonSelected(m_ToggleActive && m_BlocksTool != null && m_BlocksTool.Mode == m_Mode);
        }
    }
}
