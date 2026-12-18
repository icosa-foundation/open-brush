// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using TiltBrush.MeshEditing;

namespace TiltBrush
{
    // Use the normal picker, with the selected solid in the icon tooltip instead
    // of a text label. Opening or dismissing the list does not change the preset.
    public sealed class BlocksSolidButton : OpenListPickerPopupButton
    {
        private BlocksTool m_Tool;

        protected override void Start()
        {
            base.Start();
            m_Items = new List<string>(ProceduralShapes.SolidNames);
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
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
            ItemIndex = m_Tool.SolidIndex;
            SetDescriptionText("Platonic solid", m_Items[ItemIndex]);
            SetButtonSelected(m_Tool.ShapePreset == ProceduralShapes.PlatonicPreset);
        }

        public override void OnItemSelected(int itemIndex)
        {
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            m_Tool.SelectShape(ProceduralShapes.PlatonicPreset, itemIndex);
        }
    }
}
