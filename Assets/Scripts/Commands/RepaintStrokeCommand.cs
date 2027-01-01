// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    public class RepaintStrokeCommand : BaseCommand
    {
        private List<Stroke> m_TargetStrokes;
        private List<Color> m_StartColors;
        private List<Guid> m_StartGuids;
        private List<float> m_StartSizes;
        private List<Color> m_EndColors;
        private List<Guid> m_EndGuids;
        private List<float> m_EndSizes;
        private Dictionary<Stroke, List<Color32?>> m_OriginalPointColors;

        // Quill brushes store the visible color and opacity at each control point.
        // Ordinary Open Brush tints keep their existing relationship to the base color.
        private static bool UsesQuillColors(Stroke stroke)
        {
            if (stroke.m_ColorOverrideMode != ColorOverrideMode.Replace ||
                stroke.m_OverrideColors == null || stroke.m_OverrideColors.Count == 0) return false;
            var prefab = BrushCatalog.m_Instance.GetBrush(stroke.m_BrushGuid)?.m_BrushPrefab;
            return prefab != null && prefab.GetComponent<BaseBrushScript>() is QuillFlatBrush or QuillTubeBrush;
        }

        internal static bool WouldRecolor(Stroke stroke, Color desired)
        {
            if (stroke.m_Color != desired) return true;
            if (!UsesQuillColors(stroke)) return false;
            Color32 rgb = desired;
            foreach (var sample in stroke.m_OverrideColors)
            {
                if (sample is Color32 c && (c.r != rgb.r || c.g != rgb.g || c.b != rgb.b)) return true;
            }
            return false;
        }

        private void RememberPointColors()
        {
            foreach (var stroke in m_TargetStrokes)
            {
                if (!UsesQuillColors(stroke)) continue;
                m_OriginalPointColors ??= new Dictionary<Stroke, List<Color32?>>();
                m_OriginalPointColors[stroke] = stroke.m_OverrideColors.ToList();
            }
        }

        public RepaintStrokeCommand(
            Stroke stroke, Color newcolor, Guid newGuid, float newSize, BaseCommand parent = null,
            bool recolor = false) : base(parent)
        {
            m_TargetStrokes = new List<Stroke> { stroke };

            m_StartColors = new List<Color> { stroke.m_Color };
            m_StartGuids = new List<Guid> { stroke.m_BrushGuid };
            m_StartSizes = new List<float> { stroke.m_BrushSize };

            m_EndColors = new List<Color> { newcolor };
            m_EndGuids = new List<Guid> { newGuid };
            m_EndSizes = new List<float> { newSize };
            if (recolor) RememberPointColors();
        }

        public RepaintStrokeCommand(List<Stroke> strokes, List<Color> newcolors, List<Guid> newGuids, List<float> newSizes,
            BaseCommand parent = null, bool recolor = false) : base(parent)
        {
            m_TargetStrokes = strokes;

            m_StartColors = strokes.Select(s => s.m_Color).ToList();
            m_StartGuids = strokes.Select(s => s.m_BrushGuid).ToList();
            m_StartSizes = strokes.Select(s => s.m_BrushSize).ToList();

            m_EndColors = newcolors.ToList();
            m_EndGuids = newGuids.ToList();
            m_EndSizes = newSizes.ToList();
            if (recolor) RememberPointColors();
        }

        // A deferred drawing has no canvas to identify its owner on Undo or Redo.
        // Store the drawing ID, never a native ordinal or a frame that can be retimed.
        internal FrameAnimation.AnimationDrawingId StoredDrawingId { get; }

        internal RepaintStrokeCommand(Stroke stroke, Color color, FrameAnimation.AnimationDrawingId drawing)
            : this(stroke, color, stroke.m_BrushGuid, stroke.m_BrushSize, recolor: true)
        {
            StoredDrawingId = drawing;
        }

        internal IReadOnlyList<Stroke> TargetStrokes => m_TargetStrokes;

        internal bool ChangesBrushOrSize()
        {
            for (int i = 0; i < m_TargetStrokes.Count; ++i)
                if (m_StartGuids[i] != m_EndGuids[i] || m_StartSizes[i] != m_EndSizes[i]) return true;
            return false;
        }

        public override bool NeedsSave { get { return true; } }

        private void ApplyColorAndBrushToObject(Stroke stroke, Color color, Guid brushGuid, float brushSize, bool undo)
        {
            var clamped = ColorPickerUtils.ClampLuminance(
                color, BrushCatalog.m_Instance.GetBrush(brushGuid).m_ColorLuminanceMin);
            stroke.RebuildPreservingVisibility(() =>
            {
                stroke.m_Color = clamped;
                stroke.m_BrushGuid = brushGuid;
                stroke.m_BrushSize = brushSize;
                if (m_OriginalPointColors == null ||
                    !m_OriginalPointColors.TryGetValue(stroke, out var original)) return;

                var colors = original.ToList();
                if (!undo)
                {
                    Color32 rgb = clamped;
                    for (int i = 0; i < colors.Count; ++i)
                    {
                        if (colors[i] is Color32 sample)
                            colors[i] = new Color32(rgb.r, rgb.g, rgb.b, sample.a);
                    }
                }
                stroke.m_OverrideColors = colors;
            });
        }

        protected override void OnRedo()
        {
            for (var i = 0; i < m_TargetStrokes.Count; i++)
            {
                ApplyColorAndBrushToObject(m_TargetStrokes[i], m_EndColors[i], m_EndGuids[i], m_EndSizes[i], undo: false);
            }
        }

        protected override void OnUndo()
        {
            for (var i = 0; i < m_TargetStrokes.Count; i++)
            {
                ApplyColorAndBrushToObject(m_TargetStrokes[i], m_StartColors[i], m_StartGuids[i], m_StartSizes[i], undo: true);
            }
        }
    }
} // namespace TiltBrush
