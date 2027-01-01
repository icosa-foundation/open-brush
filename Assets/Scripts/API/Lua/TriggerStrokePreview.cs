// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    // Preview geometry lives in the canvas batches but never enters sketch memory or undo.
    internal sealed class TriggerStrokePreview
    {
        private readonly HashSet<Stroke> m_Generated = new();
        private readonly HashSet<Stroke> m_Hidden = new();
        private readonly Dictionary<Stroke, Stroke> m_Replacements = new();

        public bool IsHidden(Stroke stroke) => m_Hidden.Contains(stroke);
        public bool IsGenerated(Stroke stroke) => m_Generated.Contains(stroke);

        public void Draw(List<TrTransform> points, string brush, float size, Color color, CanvasScript canvas)
        {
            if (points.Count < 2 || size <= 0 || !SketchControlsScript.m_Instance.IsViewOnly) return;
            var descriptor = ApiMethods.LookupBrushDescriptor(brush);
            if (descriptor == null) return;
            var stroke = new Stroke
            {
                m_IntendedCanvas = canvas,
                m_BrushGuid = descriptor.m_Guid,
                m_BrushSize = size,
                m_BrushScale = 1,
                m_Color = color,
                m_ControlPoints = new PointerManager.ControlPoint[points.Count],
                m_ControlPointsToDrop = new bool[points.Count]
            };
            for (int i = 0; i < points.Count; ++i)
            {
                var point = points[i];
                stroke.m_ControlPoints[i] = new PointerManager.ControlPoint
                {
                    m_Pos = point.translation, m_Orient = point.rotation,
                    m_Pressure = point.scale, m_TimestampMs = (uint)i
                };
            }
            m_Generated.Add(stroke);
            stroke.Recreate(canvas: canvas);
        }

        private void RemoveReplacement(Stroke source)
        {
            if (!m_Replacements.Remove(source, out var copy)) return;
            m_Generated.Remove(copy);
            copy.Uncreate();
        }

        public void Hide(Stroke source)
        {
            if (!SketchControlsScript.m_Instance.IsViewOnly || source == null) return;
            RemoveReplacement(source);
            if (source.IsGeometryEnabled && m_Hidden.Add(source)) source.Hide(true);
        }

        public void Show(Stroke source)
        {
            if (source == null) return;
            RemoveReplacement(source);
            if (m_Hidden.Remove(source) && source.m_Type != Stroke.Type.NotCreated &&
                !source.IsGeometryEnabled) source.Hide(false);
        }

        public void Replace(Stroke source, List<TrTransform> points)
        {
            if (source == null || !SketchControlsScript.m_Instance.IsViewOnly) return;
            Hide(source);
            if (!m_Hidden.Contains(source) || points.Count < 2) return;
            var copy = new Stroke(source) { m_IntendedCanvas = source.Canvas };
            var count = Mathf.Min(points.Count, copy.m_ControlPoints.Length);
            System.Array.Resize(ref copy.m_ControlPoints, count);
            copy.m_ControlPointsToDrop = new bool[count];
            for (int i = 0; i < count; ++i)
            {
                copy.m_ControlPoints[i].m_Pos = points[i].translation;
                copy.m_ControlPoints[i].m_Orient = points[i].rotation;
            }
            m_Replacements.Add(source, copy);
            m_Generated.Add(copy);
            copy.Recreate(canvas: source.Canvas);
        }

        public void Clear()
        {
            foreach (var stroke in m_Generated) stroke.Uncreate();
            m_Generated.Clear();
            m_Replacements.Clear();
            foreach (var stroke in m_Hidden)
                if (stroke.m_Type != Stroke.Type.NotCreated && !stroke.IsGeometryEnabled) stroke.Hide(false);
            m_Hidden.Clear();
        }
    }
}
