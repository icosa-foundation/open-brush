// Copyright 2026 The Open Brush Authors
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

namespace TiltBrush.FrameAnimation
{
    /// Logical identity and mutable-content boundary for one animation drawing.
    ///
    /// An unmaterialized drawing owns authored strokes in drawing-local coordinates.
    public sealed class FrameDrawing
    {
        public AnimationDrawingId Id { get; }
        public CanvasScript Canvas { get; private set; }
        public long ContentRevision { get; private set; }

        // Undo can bring back a drawing that was detached during a rename.
        // Avoid a Unity name lookup for every drawing on every timeline edit.
        private string m_AppliedTrackName;
        internal void ApplyTrackName(string name)
        {
            if (name == null || m_AppliedTrackName == name || Canvas == null) return;
            Canvas.gameObject.name = name;
            m_AppliedTrackName = name;
        }

        // Allocate the pose and stroke array only for drawings that lack a Unity canvas.
        private sealed class StrokeSource
        {
            internal readonly Stroke[] Strokes;
            internal readonly TrTransform Pose;

            internal StrokeSource(Stroke[] strokes, TrTransform pose) => (Strokes, Pose) = (strokes, pose);
        }

        private StrokeSource m_Source;
        internal Stroke[] UnmaterializedStrokes => m_Source?.Strokes;
        internal TrTransform? UnmaterializedPose => m_Source?.Pose;
        internal bool HasUnmaterializedContent => UnmaterializedStrokes != null &&
            UnmaterializedStrokes.Any(stroke => stroke.m_NodeByTime.List != null);

        internal FrameDrawing(AnimationDrawingId id, Stroke[] strokes, TrTransform pose)
        {
            Id = id;
            m_Source = new StrokeSource(strokes, pose);
        }

        internal FrameDrawing(AnimationDrawingId id, CanvasScript canvas)
        {
            if (id.IsEmpty) throw new ArgumentException("A drawing requires a non-empty ID.", nameof(id));
            Id = id;
            AttachCanvas(canvas);
        }

        internal void AttachCanvas(CanvasScript canvas, bool deferred = false)
        {
            Canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
            // The mesh may omit a short stroke that was present in the source.
            // Validate the first canvas projection against the actual geometry.
            if (m_Source != null && !deferred) MarkContentChanged();
            m_Source = null;
        }

        internal void RemoveUnmaterializedStrokesFromMemory()
        {
            if (UnmaterializedStrokes == null) return;
            var memory = SketchMemoryScript.m_Instance;
            foreach (var stroke in UnmaterializedStrokes)
            {
                if (stroke.m_NodeByTime.List == memory.GetMemoryList) memory.RemoveMemoryObject(stroke);
            }
        }

        // Quill imports have identical timestamps. Keep their stable order without
        // walking the entire sketch to resolve ties for each drawing.
        internal IEnumerable<Stroke> StoredPaintInMemoryOrder() =>
            InMemoryOrder(UnmaterializedStrokes.Where(stroke => stroke.m_NodeByTime.List != null));

        internal static IEnumerable<Stroke> InMemoryOrder(IEnumerable<Stroke> strokes) =>
            strokes.OrderBy(s => s.m_ControlPoints?.Length > 0 ? s.HeadTimestampMs : 0u)
                .ThenBy(s => s.m_MemoryOrder);

        internal void MarkContentChanged()
        {
            ContentRevision++;
        }
    }
}
