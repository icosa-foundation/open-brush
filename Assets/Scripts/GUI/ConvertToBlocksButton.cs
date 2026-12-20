// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;

namespace TiltBrush
{
    public sealed class ConvertToBlocksButton : OptionButton
    {
        public override void GainFocus()
        {
            var selection = ModelWidget.InspectBlocksSelection();
            if (selection.Blocked)
                SetDescriptionText("Conversion unavailable", "Use an unpinned layer model outside multiplayer.");
            else if (selection.Total == 0)
            {
                bool editing = SketchSurfacePanel.m_Instance.ActiveTool is BlocksTool tool && tool.HasMeshSelection;
                SetDescriptionText(editing ? "Already editable" : "Convert to Blocks",
                    "Select models, shapes, SVG images or brush strokes.");
            }
            else if (selection.Editable == selection.Total)
                SetDescriptionText("Already editable", "Use Blocks Select to pick individual meshes.");
            else
            {
                string title = selection.Count == 0 ? "Nothing to convert" :
                    selection.Count == selection.Total ? $"Convert to Blocks ({selection.Count})" :
                    $"Convert to Blocks ({selection.Count} of {selection.Total})";
                var convert = new List<string>();
                var skip = new List<string>();
                void Add(List<string> list, int count, string label)
                {
                    if (count > 0) list.Add(count == 1 ? $"1 {label}" : $"{count} {label}s");
                }
                Add(convert, selection.Models, "model");
                Add(convert, selection.Voxels, "voxel model");
                Add(convert, selection.Svgs, "SVG");
                Add(convert, selection.Shapes, "shape");
                Add(convert, selection.Hulls, "hull");
                Add(convert, selection.Surfaces, "stroke");
                Add(convert, selection.Native, "Blocks import");
                Add(skip, selection.Editable, "editable model");
                Add(skip, selection.Images, "image");
                Add(skip, selection.Videos, "video");
                Add(skip, selection.Strokes, "stroke");
                Add(skip, selection.Other, "unsupported object");
                if (selection.Models + selection.Hulls + selection.Surfaces > 0) convert.Add("flat colours only");
                string detail = string.Join(", ", convert);
                if (skip.Count > 0) detail = $"{detail}  Skip {string.Join(", ", skip)}".TrimStart();
                SetDescriptionText(title, detail);
            }
            base.GainFocus();
        }
    }
}
