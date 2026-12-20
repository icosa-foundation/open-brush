// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

namespace TiltBrush
{
    public sealed class ConvertToBlocksButton : OptionButton
    {
        public override void GainFocus()
        {
            var selection = ModelWidget.InspectBlocksSelection();
            if (selection.Blocked)
                SetDescriptionText("Convert to Blocks", selection.BlockedReason);
            else if (selection.Total == 0)
            {
                bool editing = SketchSurfacePanel.m_Instance.ActiveTool is BlocksTool tool && tool.HasMeshSelection;
                if (editing) SetDescriptionText("Already editable");
                else SetDescriptionText("Convert to Blocks", "Select objects first");
            }
            else if (selection.Editable == selection.Total)
                SetDescriptionText("Already editable");
            else if (selection.Count == 0)
                SetDescriptionText("Nothing to convert");
            else
            {
                int skipped = selection.Total - selection.Count;
                string count = skipped == 0 ? $"{selection.Count}" : $"{selection.Count}/{selection.Total}";
                bool flat = selection.Models + selection.Hulls + selection.Surfaces > 0;
                SetDescriptionText($"Convert to Blocks ({count})", flat ? "Flat colours only" : null);
            }
            base.GainFocus();
        }
    }
}
