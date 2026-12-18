// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

namespace TiltBrush
{
    public sealed class BlocksShapeTray : BaseTray
    {
        private BlocksTool m_Tool;

        protected override void Start()
        {
            base.Start();
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(m_ShowOnToolType);
            m_Tool.ModeChanged += OnToolChanged;
            OnToolChanged();
        }

        protected override void OnToolChanged()
        {
            if (m_Tool == null) return;
            EnableTray(SketchSurfacePanel.m_Instance.ActiveTool == m_Tool &&
                (m_Tool.Mode == BlocksTool.EditMode.PlaceShape || m_Tool.Mode == BlocksTool.EditMode.Boolean));
        }

        protected override void OnDestroy()
        {
            if (m_Tool != null) m_Tool.ModeChanged -= OnToolChanged;
            base.OnDestroy();
        }
    }
}
