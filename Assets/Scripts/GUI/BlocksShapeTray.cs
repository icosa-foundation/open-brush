// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

namespace TiltBrush
{
    public sealed class BlocksShapeTray : SlicedTray
    {
        private BlocksTool m_Tool;

        protected override void Start()
        {
            base.Start();
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(m_ShowOnToolType);
            m_Tool.ModeChanged += OnToolChanged;
            OnToolChanged();
        }

        protected override void OnToolChanged() => RefreshForTool();

        internal void RefreshForTool()
        {
            if (m_Tool == null) return;
            bool show = SketchSurfacePanel.m_Instance.ActiveTool == m_Tool &&
                (m_Tool.Mode == BlocksTool.EditMode.PlaceShape || m_Tool.Mode == BlocksTool.EditMode.Boolean);
            if (show) transform.parent.GetComponentInChildren<MaterialsTray>(true)?.EnableTray(false);
            EnableTray(show);
        }

        protected override void OnDestroy()
        {
            if (m_Tool != null) m_Tool.ModeChanged -= OnToolChanged;
            base.OnDestroy();
        }
    }
}
