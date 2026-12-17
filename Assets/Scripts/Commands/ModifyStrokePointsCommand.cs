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

using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    public class ModifyStrokePointsCommand : BaseCommand
    {
        private readonly Stroke m_TargetStroke;
        internal Stroke TargetStroke => m_TargetStroke;
        private PointerManager.ControlPoint[] m_StartPoints;
        private PointerManager.ControlPoint[] m_EndPoints;
        private readonly bool m_Remapped;
        private readonly bool[] m_StartDrops;
        private readonly List<Color32?> m_StartColors;
        private readonly List<Color32?> m_EndColors;

        public ModifyStrokePointsCommand(Stroke stroke, PointerManager.ControlPoint[] newControlPoints, BaseCommand parent = null) : base(parent)
        {
            m_TargetStroke = stroke;
            m_StartPoints = (PointerManager.ControlPoint[])stroke.m_ControlPoints.Clone();
            m_EndPoints = newControlPoints;
        }

        // Reshape keeps the same point count. Inserts and trims also need to
        // remap Quill's color samples and invalidate the old simplification mask.
        internal ModifyStrokePointsCommand(Stroke stroke, PointerManager.ControlPoint[] points,
            IReadOnlyList<int> sourceIndices, BaseCommand parent) : this(stroke, points, parent)
        {
            m_Remapped = true;
            m_StartDrops = (bool[])stroke.m_ControlPointsToDrop?.Clone();
            if (stroke.m_OverrideColors == null) return;
            m_StartColors = new List<Color32?>(stroke.m_OverrideColors);
            m_EndColors = new List<Color32?>(points.Length);
            foreach (int index in sourceIndices)
                m_EndColors.Add((uint)index < (uint)m_StartColors.Count ? m_StartColors[index] : null);
        }

        public override bool NeedsSave { get { return true; } }

        public void UpdateEndPoints(PointerManager.ControlPoint[] newControlPoints)
        {
            m_EndPoints = newControlPoints;
        }

        private void ApplyNewPositionsToStroke(PointerManager.ControlPoint[] points, bool undo)
        {
            m_TargetStroke.RebuildPreservingVisibility(() =>
            {
                m_TargetStroke.m_ControlPoints = points;
                if (!m_Remapped) return;
                m_TargetStroke.m_ControlPointsToDrop = undo && m_StartDrops != null
                    ? (bool[])m_StartDrops.Clone() : new bool[points.Length];
                var colors = undo ? m_StartColors : m_EndColors;
                m_TargetStroke.m_OverrideColors = colors == null ? null : new List<Color32?>(colors);
            });
            if (m_TargetStroke.Canvas == App.Scene.SelectionCanvas)
                SelectionManager.m_Instance.UpdateSelectionWidget();
        }

        protected override void OnRedo()
        {
            ApplyNewPositionsToStroke(m_EndPoints, undo: false);
        }

        protected override void OnUndo()
        {
            ApplyNewPositionsToStroke(m_StartPoints, undo: true);
        }
    }
} // namespace TiltBrush
