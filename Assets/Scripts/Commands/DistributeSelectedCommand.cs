// Copyright 2022 The Tilt Brush Authors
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

using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    public class DistributeSelectedCommand : BaseCommand
    {
        private readonly List<(Stroke Stroke, TrTransform Step)> m_Strokes = new();
        private readonly List<(GrabWidget Widget, TrTransform Before, TrTransform Step)> m_Widgets = new();

        public DistributeSelectedCommand(int axis, BoundsTypes boundsType, BaseCommand parent = null) : base(parent)
        {
            // Measure both types in selection space. A widget's transform origin
            // need not be its visible center, especially for imported models.
            float Anchor(Bounds bounds) => boundsType switch
            {
                BoundsTypes.Min => bounds.min[axis],
                BoundsTypes.Max => bounds.max[axis],
                _ => bounds.center[axis]
            };

            var selection = SelectionManager.m_Instance;
            var items = new List<(Stroke Stroke, GrabWidget Widget, Bounds Bounds)>();
            foreach (var stroke in selection.SelectedStrokes)
                items.Add((stroke, null, stroke.CanvasBounds));
            foreach (var widget in selection.GetValidSelectedWidgets())
                items.Add((null, widget, widget.GetBounds_SelectionCanvasSpace()));
            if (items.Count < 3) return;

            var sorted = items.OrderBy(item => Anchor(item.Bounds)).ToArray();
            float start = Anchor(sorted[0].Bounds);
            float step = (Anchor(sorted[^1].Bounds) - start) / (sorted.Length - 1);
            float edge = sorted[0].Bounds.max[axis];
            float gap = 0;
            if (boundsType == BoundsTypes.Gaps)
            {
                float free = sorted[^1].Bounds.min[axis] - edge;
                for (int i = 1; i < sorted.Length - 1; ++i) free -= sorted[i].Bounds.size[axis];
                gap = free / (sorted.Length - 1);
            }

            // Keep the outer two items fixed. Only the interior needs Undo data.
            for (int i = 1; i < sorted.Length - 1; ++i)
            {
                var (stroke, widget, bounds) = sorted[i];
                float target = start + step * i;
                if (boundsType == BoundsTypes.Gaps)
                {
                    target = edge + gap + bounds.extents[axis];
                    edge = target + bounds.extents[axis];
                }
                float anchor = Anchor(bounds);
                if (Mathf.Approximately(target, anchor)) continue;
                var offset = Vector3.zero;
                offset[axis] = target - anchor;
                var delta = TrTransform.T(offset);
                if (stroke != null) m_Strokes.Add((stroke, delta));
                else m_Widgets.Add((widget, widget.LocalTransform, delta));
            }

            TransformSymmetryCopiesCommand.ForSelectionEdit(m_Strokes, this);
            TransformWidgetPeersCommand.ForEdits(m_Widgets.Select(item => (item.Widget, item.Step)), this);
        }

        public override bool IsAvailable => m_Strokes.Count > 0 || m_Widgets.Count > 0;
        public override bool NeedsSave => true;

        protected override void OnRedo()
        {
            foreach (var (stroke, step) in m_Strokes) stroke.Recreate(step);
            foreach (var (widget, before, step) in m_Widgets) widget.LocalTransform = step * before;
        }

        protected override void OnUndo()
        {
            foreach (var (stroke, step) in m_Strokes) stroke.Recreate(step.inverse);
            foreach (var (widget, before, _) in m_Widgets) widget.LocalTransform = before;
        }
    }
} // namespace TiltBrush
