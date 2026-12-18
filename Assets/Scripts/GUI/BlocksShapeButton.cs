// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksShapeButton : BaseButton
    {
        [SerializeField] private int m_Preset;
        private BlocksTool m_Tool;

        protected override void Start()
        {
            base.Start();
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            m_Tool.ShapeChanged += RefreshSelection;
            RefreshSelection();
        }

        protected override void OnDestroy()
        {
            if (m_Tool != null) m_Tool.ShapeChanged -= RefreshSelection;
            base.OnDestroy();
        }

        private void RefreshSelection() => SetButtonSelected(m_Tool.ShapePreset == m_Preset);

        protected override void OnButtonPressed()
        {
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            m_Tool.SelectShape(m_Preset);
        }
    }
}
