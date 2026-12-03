// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksModeButton : BaseButton
    {
        [SerializeField] private BlocksTool.EditMode m_Mode;
        private BlocksTool m_Tool;

        protected override void Start()
        {
            base.Start();
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            m_Tool.ModeChanged += RefreshSelection;
            RefreshSelection();
        }

        protected override void OnDestroy()
        {
            if (m_Tool != null) m_Tool.ModeChanged -= RefreshSelection;
            base.OnDestroy();
        }

        protected override void OnButtonPressed() => m_Tool.SelectMode(m_Mode);

        private void RefreshSelection() => SetButtonSelected(m_Tool.Mode == m_Mode);
    }
}
