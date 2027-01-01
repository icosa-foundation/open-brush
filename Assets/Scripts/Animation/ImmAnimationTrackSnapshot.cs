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
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using Unity.Profiling;
using UnityEngine;

namespace TiltBrush.FrameAnimation
{
    // Belongs to a single tool gesture. Never carry native hits or ordinals between samples.
    internal sealed class ImmStrokeSweep
    {
        private AnimationDrawingId m_Drawing;
        private long m_Revision;
        private int m_Frame, m_Tick;
        private TrTransform m_Pose;
        private Vector3 m_Tip;
        private float m_Radius;

        internal void Reset() => m_Drawing = default;

        internal Vector3? Advance(AnimationDrawingId drawing, long revision, int frame, int tick,
            TrTransform pose, Vector3 tip, float radius)
        {
            bool continuous = !m_Drawing.IsEmpty && drawing == m_Drawing && revision == m_Revision &&
                frame == m_Frame && tick == m_Tick + 1 && pose == m_Pose && radius == m_Radius;
            Vector3? start = continuous && !tip.Equals(m_Tip) ? m_Tip : (Vector3?)null;
            m_Drawing = drawing;
            m_Revision = revision;
            m_Frame = frame;
            m_Tick = tick;
            m_Pose = pose;
            m_Tip = tip;
            m_Radius = radius;
            return start;
        }
    }

    /// <summary>Canvas-local Quill paint and exposure handles for one Open Brush track.</summary>
    internal sealed class ImmAnimationTrackSnapshot
    {
        internal static readonly ProfilerMarker FullProjectionMarker =
            new ProfilerMarker("OB_IMM_ANIMATION.ProjectFullDrawing");
        internal static readonly ProfilerMarker MembershipProjectionMarker =
            new ProfilerMarker("Open Brush IMM Stroke Membership Projection");
        internal static readonly ProfilerMarker TailProjectionMarker =
            new ProfilerMarker("OB_IMM_ANIMATION.ProjectTailEdit");

        private static readonly Dictionary<Guid, BrushSectionType> s_Sections =
            new Dictionary<Guid, BrushSectionType>
            {
                { new Guid(Quill.BRUSH_QUILL_CYLINDER), BrushSectionType.Circle },
                { new Guid(Quill.BRUSH_QUILL_ELLIPSE), BrushSectionType.Ellipse },
                { new Guid(Quill.BRUSH_QUILL_CUBE), BrushSectionType.Square },
                { new Guid(Quill.BRUSH_QUILL_RIBBON), BrushSectionType.Segment }
            };

        internal static bool SupportsBrush(Guid brush) => s_Sections.ContainsKey(brush);

        internal readonly struct Recolor
        {
            public readonly IReadOnlyList<Stroke> Strokes;
            public readonly AnimationDrawingId DrawingId;
            public readonly long Before, After;
            public readonly bool FromSelection;

            private Recolor(IReadOnlyList<Stroke> strokes, AnimationDrawingId drawingId, long before, long after,
                bool fromSelection)
            {
                Strokes = strokes;
                DrawingId = drawingId;
                Before = before;
                After = after;
                FromSelection = fromSelection;
            }

            internal Recolor Advance(IReadOnlyList<Stroke> strokes, AnimationDrawingId id, long before, long after,
                bool fromSelection = false)
            {
                if (DrawingId != id || (!FromSelection && After != before))
                    return new Recolor(strokes, id, before, after, fromSelection);

                // Several commands may arrive before the next IMM update. Keep every changed
                // stroke since the projected revision, including repeated edits to one stroke.
                var combined = new HashSet<Stroke>(Strokes);
                combined.UnionWith(strokes);
                return new Recolor(new List<Stroke>(combined), id, Before, after, FromSelection || fromSelection);
            }
        }

        // Selection changes and reshape commands can share a preview update. Reuse
        // projections only when the tracked strokes account for every intervening revision.
        internal sealed class StrokeChanges
        {
            internal readonly FrameDrawing Drawing;
            internal readonly long Before;
            internal long After;
            internal bool MayChangeMembership;
            internal bool HasTransfers;
            internal bool OnlyDeferredEdits;
            internal readonly HashSet<Stroke> Strokes = new(new ReferenceComparer<Stroke>());

            internal StrokeChanges(FrameDrawing drawing, long before)
            {
                Drawing = drawing;
                Before = before;
            }
        }

        internal static readonly ProfilerMarker TransformProjectionMarker =
            new ProfilerMarker("OB_IMM_ANIMATION.ProjectTransformedStrokes");

        internal readonly struct StrokeMembershipEdit
        {
            public readonly Stroke Stroke, Modified;
            public readonly AnimationDrawingId DrawingId;
            public readonly long Before, After;

            private StrokeMembershipEdit(Stroke stroke, AnimationDrawingId id, long before, long after, Stroke modified)
            {
                Stroke = stroke;
                Modified = modified;
                DrawingId = id;
                Before = before;
                After = after;
            }

            public StrokeMembershipEdit Advance(Stroke stroke, AnimationDrawingId id, long before, long after,
                Stroke modified = null)
            {
                // Snip creates the second stroke before the command is recorded. Fold that
                // addition into the edit only if no unrelated revision intervened.
                bool consecutive = Stroke == stroke && DrawingId == id && After == before &&
                    (Modified == null || Modified == modified);
                return new StrokeMembershipEdit(stroke, id, consecutive ? Before : before, after, modified);
            }
        }

        private const int MaxStrokes = 65536;
        private const int MaxPoints = 1048576;
        private readonly Dictionary<long, Stroke[]> m_StrokeOrder;
        private readonly AnimationTimelineModel.Track m_Track;
        private readonly List<ImmAnimationMedia> m_Media;
        private readonly Dictionary<long, ImmLivePaintTrack.Drawing> m_ById;

        internal bool HasMedia => m_Media != null;
        public long[] Frames { get; }
        public ImmLivePaintTrack.Drawing[] Drawings { get; }

        public ImmLivePaintTrack.Layer Layer { get; private set; }

        internal bool TryUpdateMedia(ImmLivePaintTrack player, FrameDrawing drawing, Media2dWidget widget)
        {
            if (m_Media == null) return false;
            for (int i = 0; i < m_Media.Count; ++i)
            {
                var entry = m_Media[i];
                // Two widgets can use the same image or audio asset on one drawing.
                if (entry.Widget != widget || entry.Drawing != drawing.Id.Value) continue;
                if (!entry.TryRefresh(drawing.Canvas, out var next) ||
                    !player.TryUpdateMedia(Layer, i, entry.Drawing, next.Properties, out var updated))
                    return false;
                Layer = updated;
                m_Media[i] = next;
                return true;
            }
            return false;
        }

        private ImmAnimationTrackSnapshot(AnimationTimelineModel.Track track, long[] frames,
            Dictionary<long, ImmLivePaintTrack.Drawing> byId, Dictionary<long, Stroke[]> strokeOrder,
            List<ImmAnimationMedia> media, ImmAnimationTrackSnapshot previous)
        {
            m_Track = track;
            m_ById = byId;
            m_StrokeOrder = strokeOrder;
            Frames = frames;
            Drawings = new ImmLivePaintTrack.Drawing[byId.Count];
            byId.Values.CopyTo(Drawings, 0);
            m_Media = media;
            if (!TryReuseLayer(previous))
                Layer = ImmAnimationMedia.CreateLayer(track.Id, Drawings, Frames, media);
        }

        // Undo can request geometry verification on every track. Keep each unchanged
        // layer, including paint-only tracks, since SetTracks pauses the audio clock.
        // Media must still be rechecked even when stroke revisions match.
        // On resume we also have a player and can apply the final pose of a paused
        // edit. Reject paint or timing changes before touching any native slot.
        internal bool TryReuseLayer(ImmAnimationTrackSnapshot previous, ImmLivePaintTrack player = null)
        {
            if (previous == null || m_Track.Id != previous.m_Track.Id ||
                m_Media?.Count != previous.m_Media?.Count || m_ById.Count != previous.m_ById.Count)
                return false;
            foreach (var pair in m_ById)
            {
                // Drawing zero is always the empty placeholder for gaps and padding.
                if (pair.Key != 0 && (!previous.m_ById.TryGetValue(pair.Key, out var oldPaint) ||
                    pair.Value != oldPaint)) return false;
            }
            if (Frames != previous.Frames && !Frames.SequenceEqual(previous.Frames)) return false;
            var layer = previous.Layer;
            for (int i = 0; i < (m_Media?.Count ?? 0); ++i)
            {
                var before = previous.m_Media[i];
                var after = m_Media[i];
                if (before.Drawing != after.Drawing) return false;
                if (before.Properties.Equals(after.Properties)) continue;
                if (player == null || before.Widget != after.Widget ||
                    !player.TryUpdateMedia(layer, i, after.Drawing, after.Properties, out layer))
                    return false;
            }
            Layer = layer;
            return true;
        }

        // Sparse edits can replace every Track instance even when only one track changed.
        // Check spans and drawing revisions before allocating a dense frame table again.
        private bool Matches(AnimationTimelineModel.Track track, int length,
            Func<AnimationDrawingId, FrameDrawing> resolve, Func<CanvasScript, bool> hasWidgets)
        {
            if (m_Media != null || m_Track.Id != track.Id || Frames.Length != length ||
                m_Track.Spans.Count != track.Spans.Count) return false;
            for (int i = 0; i < track.Spans.Count; ++i)
            {
                var span = track.Spans[i];
                var previous = m_Track.Spans[i];
                if (span.StartFrame != previous.StartFrame || span.Duration != previous.Duration ||
                    !span.Value.Equals(previous.Value)) return false;
                var id = span.Value.DrawingId;
                if (span.Value.Deleted || id.IsEmpty) continue;
                var drawing = resolve(id);
                if (drawing == null || (drawing.Canvas == null
                        ? !drawing.HasUnmaterializedContent : hasWidgets(drawing.Canvas)) ||
                    !m_ById.TryGetValue(id.Value, out var paint) || paint.Revision != drawing.ContentRevision)
                    return false;
            }
            return true;
        }

        // IMM previews a whole compatible track. If any authored drawing cannot be projected
        // (for example because of a brush, widget, or path), Open Brush renders the track.
        public static bool TryCreate(AnimationTimelineModel.Track track,
            Func<AnimationDrawingId, FrameDrawing> resolve, Func<CanvasScript, IEnumerable<Stroke>> strokes,
            Func<CanvasScript, bool> hasWidgets, out ImmAnimationTrackSnapshot snapshot,
            ImmAnimationTrackSnapshot previous = null, Action<FrameDrawing> verifyCachedGeometry = null,
            Recolor recolor = default, StrokeMembershipEdit membership = default, StrokeChanges changes = null,
            IReadOnlyDictionary<FrameDrawing, StrokeChanges> crops = null, int timelineLength = 0,
            Func<CanvasScript, IEnumerable<GrabWidget>> widgets = null,
            Action<int, int, string> reportFallback = null)
        {
            snapshot = null;
            if (track == null || !track.Visible || track.Deleted || track.Length == 0) return false;

            // Report the first blocking exposure during projection, without a second scan.
            bool Fallback(int frame, string reason)
            {
                reportFallback?.Invoke(track.Id, frame, reason);
                return false;
            }
            if (Math.Max(track.Length, timelineLength) > 1000000)
                return Fallback(-1, "Timeline exceeds the IMM limit of one million frames.");

            // All layers in a document seek together. A shorter Open Brush track ends in
            // blanks, so it must neither repeat nor hold its final drawing to fill the gap.
            int length = Math.Max(track.Length, timelineLength);
            if (previous != null && verifyCachedGeometry == null && previous.Matches(track, length, resolve, hasWidgets))
            {
                snapshot = previous;
                return true;
            }

            List<ImmAnimationMedia> media = null;
            var byId = new Dictionary<long, ImmLivePaintTrack.Drawing>();
            var blankIds = new HashSet<long>();
            var strokeOrder = new Dictionary<long, Stroke[]>();
            foreach (var span in track.Spans)
            {
                var value = span.Value;
                if (value.Deleted || value.DrawingId.IsEmpty)
                {
                    blankIds.Add(0);
                    continue;
                }
                // Camera paths animate the canvas pose. The manager supplies it every
                // presentation tick, including between frames of a held drawing.
                if (value.PathToken != null && value.PathToken is not CameraPathWidget)
                    return Fallback(span.StartFrame, "Unsupported path type.");

                long id = value.DrawingId.Value;
                if (blankIds.Contains(id)) continue;
                if (!byId.ContainsKey(id))
                {
                    var drawing = resolve(value.DrawingId);
                    if (drawing == null || (drawing.Canvas == null && !drawing.HasUnmaterializedContent))
                        return Fallback(span.StartFrame, "Drawing has no attached canvas or source strokes.");
                    if (drawing.Canvas == null && value.PathToken != null)
                        return Fallback(span.StartFrame, "Animated paths require an attached canvas.");
                    bool hasMedia = drawing.Canvas != null && hasWidgets(drawing.Canvas);
                    if (hasMedia)
                    {
                        if (widgets == null) return Fallback(span.StartFrame, "Widget data unavailable.");
                        media ??= new List<ImmAnimationMedia>();
                        int count = media.Count;
                        foreach (var widget in widgets(drawing.Canvas))
                            if (!ImmAnimationMedia.TryAdd(id, drawing.Canvas, widget, previous?.m_Media, media, out var reason))
                                return Fallback(span.StartFrame, reason);
                        if (count == media.Count) return Fallback(span.StartFrame, "No compatible media.");
                    }
                    ImmLivePaintTrack.Drawing paint = default;
                    bool cached = previous != null && previous.m_Track.Id == track.Id &&
                        previous.m_ById.TryGetValue(id, out paint) && paint.Revision == drawing.ContentRevision;
                    var order = paint == null ? null : previous.m_StrokeOrder[id];
                    bool canProjectChanges = !cached && verifyCachedGeometry == null && paint != null &&
                        !recolor.FromSelection && changes?.Drawing == drawing &&
                        changes.Before == paint.Revision && changes.After == drawing.ContentRevision;
                    if (!cached && verifyCachedGeometry == null && paint != null && !recolor.FromSelection &&
                        recolor.DrawingId == drawing.Id && recolor.Before == paint.Revision &&
                        recolor.After == drawing.ContentRevision &&
                        TryRecolor(drawing, recolor.Strokes, order, paint, out var updated))
                    {
                        paint = updated;
                    }
                    else if (canProjectChanges && changes.OnlyDeferredEdits &&
                        changes.Strokes.All(s => s.IsDeferredPaint && s.Canvas == drawing.Canvas &&
                            s.m_NodeByTime.List != null) &&
                        TryProjectStrokeChanges(changes, order, order, paint, out var repainted))
                    {
                        // Repaint and Reshape preserve timestamps, order and membership of deferred paint.
                        // Reuse the immutable order across the hold, just as for a colour-only edit.
                        paint = repainted;
                    }
                    else if (!cached || verifyCachedGeometry != null)
                    {
                        var previousOrder = order;
                        // Only strokes explicitly owned by this exposure and still in
                        // sketch memory are live. Erased strokes can also lack geometry.
                        order = drawing.Canvas != null ? strokes(drawing.Canvas).ToArray()
                            : drawing.StoredPaintInMemoryOrder().ToArray();
                        bool canReuseProjection = verifyCachedGeometry == null && paint != null &&
                            membership.DrawingId == drawing.Id && membership.Before == paint.Revision &&
                            membership.After == drawing.ContentRevision;
                        if (!(canReuseProjection && TryProjectMembershipEdit(membership,
                                  previousOrder, order, paint, out var current)) &&
                            !(canProjectChanges &&
                              TryProjectStrokeChanges(changes, previousOrder, order, paint, out current)) &&
                            !(verifyCachedGeometry == null && paint != null && crops != null &&
                              crops.TryGetValue(drawing, out var crop) && crop.Before == paint.Revision &&
                              crop.After == drawing.ContentRevision &&
                              TryProjectCrop(crop, previousOrder, order, paint, out current)) &&
                            !TryProjectDrawing(id, drawing.ContentRevision, order, out current, out var rejected))
                        {
                            if (cached) verifyCachedGeometry(drawing);
                            if (rejected == null) return Fallback(span.StartFrame, "Drawing exceeds IMM stroke or point limits.");
                            if (SupportsBrush(rejected.m_BrushGuid))
                                return Fallback(span.StartFrame, "Unsupported stroke geometry.");
                            var brush = BrushCatalog.m_Instance?.GetBrush(rejected.m_BrushGuid);
                            return Fallback(span.StartFrame, $"Unsupported brush {brush?.DurableName ?? rejected.m_BrushGuid.ToString()}.");
                        }
                        if (!cached)
                        {
                            // Selection moves change the revision before and after repainting.
                            // Check the rebuilt drawing against the previous native membership.
                            paint = recolor.FromSelection && recolor.DrawingId == drawing.Id && paint != null &&
                                previousOrder.SequenceEqual(order)
                                ? ReconcileSelectionRecolor(recolor.Strokes, order, paint, current)
                                : current;
                        }
                        else if (!SamePaint(paint.Strokes, current.Strokes))
                        {
                            // Undo of an opaque/compound command can change a canvas without a
                            // stroke notification. Only invalidate revisions for actual changes.
                            verifyCachedGeometry(drawing);
                            paint = new ImmLivePaintTrack.Drawing(id, drawing.ContentRevision,
                                current.Strokes, current.BiggestStroke);
                        }
                    }
                    if (paint.Strokes.Length == 0 && !hasMedia)
                    {
                        // Editable empty canvases and sparse blanks share a native drawing.
                        blankIds.Add(id);
                        continue;
                    }
                    byId.Add(id, paint);
                    strokeOrder.Add(id, order);
                }
            }

            if (byId.Count == 0) return false;
            var frames = GetFrameTable(track, length, byId, previous);
            if (blankIds.Count > 0 || length > track.Length)
            {
                byId.Add(0, new ImmLivePaintTrack.Drawing(0, 0, Array.Empty<ImmLiveDrawingEdits.Stroke>(), 0));
            }
            snapshot = new ImmAnimationTrackSnapshot(track, frames, byId, strokeOrder, media, previous);
            return true;
        }

        // IMM needs a dense table, but editing a stroke or widget rarely changes
        // timing. Compare sparse spans only after the whole track qualifies. An
        // emptied drawing can turn into a blank without changing the timeline.
        private static long[] GetFrameTable(AnimationTimelineModel.Track track, int length,
            Dictionary<long, ImmLivePaintTrack.Drawing> drawings, ImmAnimationTrackSnapshot previous)
        {
            long DrawingId(AnimationTimelineModel.Span span)
            {
                var id = span.Value.DrawingId;
                return span.Value.Deleted || id.IsEmpty || !drawings.ContainsKey(id.Value) ? 0 : id.Value;
            }

            if (previous != null && previous.Frames.Length == length &&
                previous.m_Track.Spans.Count == track.Spans.Count)
            {
                bool matches = true;
                for (int i = 0; i < track.Spans.Count; i++)
                {
                    var span = track.Spans[i];
                    var old = previous.m_Track.Spans[i];
                    if (old.StartFrame == span.StartFrame && old.Duration == span.Duration &&
                        previous.Frames[span.StartFrame] == DrawingId(span)) continue;
                    matches = false;
                    break;
                }
                if (matches) return previous.Frames;
            }

            var frames = new long[length];
            foreach (var span in track.Spans)
            {
                long id = DrawingId(span);
                if (id != 0) Array.Fill(frames, id, span.StartFrame, span.Duration);
            }
            return frames;
        }

        // The generated document is presented as a unit. Avoid switching any
        // media transport or displaying an unprojected edit during a grip.
        internal bool HasGripSource(long drawing, long revision) =>
            m_Media == null && m_ById.TryGetValue(drawing, out var paint) && paint.Revision == revision;

        internal bool TryGetStrokeOrder(FrameDrawing drawing, out IReadOnlyList<Stroke> order)
        {
            order = null;
            if (!m_ById.TryGetValue(drawing.Id.Value, out var paint) ||
                paint.Revision != drawing.ContentRevision ||
                !m_StrokeOrder.TryGetValue(drawing.Id.Value, out var strokes)) return false;
            order = strokes;
            return true;
        }

        // Resolve the entire result before any tool command can change the drawing.
        internal bool TryQueryStrokes(ImmLivePaintTrack player, int frame, FrameDrawing drawing,
            Vector3 centerCS, float radiusCS, ImmLiveDrawingEdits.QueryShape shape,
            ref ImmLiveDrawingEdits.StrokeHit[] hits, List<Stroke> matches, Vector3? sweepStartCS,
            out bool pending) =>
            TryQueryProjection(player, frame, drawing.Id, drawing.ContentRevision, centerCS, radiusCS,
                shape, ref hits, matches, sweepStartCS, out pending);

        // A masked edit session keeps the original projection alive. All ordinals
        // still belong to its immutable order, never the changing canvas list.
        internal bool TryQueryProjection(ImmLivePaintTrack player, int frame, AnimationDrawingId drawingId,
            long revision, Vector3 centerCS, float radiusCS, ImmLiveDrawingEdits.QueryShape shape,
            ref ImmLiveDrawingEdits.StrokeHit[] hits, List<Stroke> matches, Vector3? sweepStartCS,
            out bool pending)
        {
            pending = false;
            matches.Clear();
            long id = drawingId.Value;
            if ((uint)frame >= (uint)Frames.Length || Frames[frame] != id || m_Media != null ||
                !m_ById.TryGetValue(id, out var paint) || paint.Revision != revision ||
                !m_StrokeOrder.TryGetValue(id, out var order) || order.Length != paint.Strokes.Length) return false;
            if (!player.PrepareFrame(frame))
            {
                pending = player.Error == null;
                return false;
            }

            // Stopped playback hides the native document. The host checks visibility and
            // exposure, so query the drawing directly without the preview's zero opacity.
            var query = new ImmLiveDrawingEdits.StrokeQuery
            {
                Shape = sweepStartCS.HasValue ? ImmLiveDrawingEdits.QueryShape.SweptSphere : shape,
                From = ToImm(sweepStartCS ?? centerCS),
                To = ToImm(centerCS),
                Radius = radiusCS
            };
            int status = player.QueryStrokes(frame, Layer, query, hits, out var stats);
            if (status != 0)
            {
                pending = status == -4;
                return false;
            }
            if (stats.Count > order.Length ||
                (shape == ImmLiveDrawingEdits.QueryShape.Nearest && stats.Count > 1)) return false;
            if (stats.Count > hits.Length)
            {
                // Overflow reports the required count. Discard the partial buffer and
                // retry on the same layer and revision before dispatching any edits.
                uint required = stats.Count;
                hits = new ImmLiveDrawingEdits.StrokeHit[Math.Max(hits.Length * 2, (int)required)];
                status = player.QueryStrokes(frame, Layer, query, hits, out stats);
                // Presentation can change between the size probe and the retry.
                // Leave the edit open and resolve fresh ordinals on the next sample.
                if (status != 0)
                {
                    pending = status == -4;
                    return false;
                }
                if (stats.Count != required) return false;
            }

            // Only this snapshot maps native ordinals to Open Brush strokes. The native
            // sphere result is unique and sorted. Reject an invalid batch as a unit.
            for (int i = 0; i < stats.Count; ++i)
            {
                uint ordinal = hits[i].Ordinal;
                if (ordinal >= order.Length || order[ordinal] == null ||
                    (i > 0 && ordinal <= hits[i - 1].Ordinal)) return false;
            }
            for (int i = 0; i < stats.Count; ++i) matches.Add(order[hits[i].Ordinal]);
            return true;
        }

        internal bool TrySampleColor(AnimationDrawingId drawing, ImmLiveDrawingEdits.StrokeHit hit,
            out Color color)
        {
            color = default;
            if (!m_ById.TryGetValue(drawing.Value, out var paint) || hit.Ordinal >= paint.Strokes.Length)
                return false;
            // Native segments index the projected points, which omit dropped control points.
            var points = paint.Strokes[hit.Ordinal].Points;
            if (hit.Segment >= points.Length - 1 || !(hit.Fraction >= 0 && hit.Fraction <= 1)) return false;
            var from = points[hit.Segment];
            var to = points[hit.Segment + 1];
            color = Color.Lerp(from.Color, to.Color, hit.Fraction).gamma;
            color.a = Mathf.Lerp(from.Alpha, to.Alpha, hit.Fraction);
            return true;
        }

        internal bool TryGetMaskOrdinals(AnimationDrawingId id, HashSet<Stroke> masked, out int[] indices)
        {
            indices = null;
            return m_StrokeOrder.TryGetValue(id.Value, out var order) &&
                TryGetStrokeOrdinals(order, masked, out indices);
        }

        internal bool TryGetGripOrdinals(StrokeChanges changes, out int[] indices)
        {
            indices = null;
            return m_StrokeOrder.TryGetValue(changes.Drawing.Id.Value, out var order) &&
                TryGetStrokeOrdinals(order, changes.Strokes, out indices);
        }

        // Native ordinals belong to one projected drawing. Selection order and
        // the current canvas order can both change while the user is gripping.
        // Never return a partial selection: a preview mask would leave a duplicate
        // visible, and a partial recolor would diverge from the editable sketch.
        internal static bool TryGetStrokeOrdinals(Stroke[] order, IReadOnlyCollection<Stroke> selected,
            out int[] ordinals)
        {
            ordinals = null;
            if (selected.Count == 0 || selected.Count > order.Length) return false;
            var remaining = new HashSet<Stroke>(selected);
            if (remaining.Count != selected.Count || remaining.Contains(null)) return false;

            var indices = new int[remaining.Count];
            int count = 0;
            for (int i = 0; i < order.Length; ++i)
            {
                if (!remaining.Remove(order[i])) continue;
                indices[count++] = i;
                if (count == indices.Length)
                {
                    ordinals = indices;
                    return true;
                }
            }
            return false;
        }

        // A color-only edit preserves the ordered stroke membership, widths and geometry limits.
        // Recreate the target from its effective per-point colors and share all other immutable arrays.
        private static bool TryRecolor(FrameDrawing drawing, IReadOnlyList<Stroke> strokes, Stroke[] order,
            ImmLivePaintTrack.Drawing previous, out ImmLivePaintTrack.Drawing updated)
        {
            updated = null;
            if (strokes.Count == 1)
            {
                if (!TryProjectRecoloredStroke(drawing, strokes[0], order, previous, out int index, out var projected))
                    return false;

                updated = ImmLivePaintTrack.Drawing.WithRecoloredStroke(previous, drawing.ContentRevision, index, projected);
                return true;
            }

            if (!TryGetStrokeOrdinals(order, strokes, out var indices)) return false;
            var replacements = new Dictionary<int, ImmLiveDrawingEdits.Stroke>(indices.Length);
            foreach (int index in indices)
            {
                if (!TryProjectRecoloredStroke(drawing, order[index], previous.Strokes[index], out var projected))
                    return false;
                replacements.Add(index, projected);
            }

            updated = ImmLivePaintTrack.Drawing.WithRecoloredStrokes(previous, drawing.ContentRevision, replacements);
            return true;
        }

        private static bool TryProjectRecoloredStroke(FrameDrawing drawing, Stroke stroke, Stroke[] order,
            ImmLivePaintTrack.Drawing previous, out int index, out ImmLiveDrawingEdits.Stroke projected)
        {
            index = Array.IndexOf(order, stroke);
            projected = default;
            return index >= 0 && TryProjectRecoloredStroke(drawing, stroke, previous.Strokes[index], out projected);
        }

        private static bool TryProjectRecoloredStroke(FrameDrawing drawing, Stroke stroke,
            ImmLiveDrawingEdits.Stroke old, out ImmLiveDrawingEdits.Stroke projected)
        {
            projected = default;
            // Membership was checked against this same drawing's projected order.
            // Unopened paint is live in memory even though it has no geometry.
            bool live = drawing.Canvas == null
                ? drawing.UnmaterializedStrokes != null && stroke.m_Type == Stroke.Type.NotCreated &&
                  stroke.m_NodeByTime.List != null
                : IncludeSourceStroke(stroke);
            if (!live || stroke.Canvas != drawing.Canvas ||
                !TryProjectStroke(stroke, out projected, out _)) return false;
            if (old.Brush != projected.Brush || old.Points.Length != projected.Points.Length) return false;
            for (int i = 0; i < old.Points.Length; i++)
                if (old.Points[i].Width != projected.Points[i].Width) return false;
            return true;
        }

        private static ImmLivePaintTrack.Drawing ReconcileSelectionRecolor(
            IReadOnlyList<Stroke> targets, Stroke[] order, ImmLivePaintTrack.Drawing previous,
            ImmLivePaintTrack.Drawing current)
        {
            if (previous.BiggestStroke != current.BiggestStroke) return current;
            var remaining = new HashSet<Stroke>(targets);
            var replacements = new Dictionary<int, ImmLiveDrawingEdits.Stroke>(remaining.Count);
            for (int i = 0; i < order.Length; ++i)
            {
                if (remaining.Remove(order[i])) replacements.Add(i, current.Strokes[i]);
                else if (!SamePaint(previous.Strokes[i], current.Strokes[i])) return current;
            }

            return remaining.Count == 0
                ? ImmLivePaintTrack.Drawing.WithRecoloredStrokes(previous, current.Revision, replacements)
                : current;
        }

        private static bool SamePaint(ImmLiveDrawingEdits.Stroke[] before, ImmLiveDrawingEdits.Stroke[] after)
        {
            if (before.Length != after.Length) return false;
            for (int i = 0; i < before.Length; ++i)
                if (!SamePaint(before[i], after[i])) return false;
            return true;
        }

        private static bool SamePaint(ImmLiveDrawingEdits.Stroke a, ImmLiveDrawingEdits.Stroke b)
        {
            if (a.Brush != b.Brush || a.Visibility != b.Visibility || a.Points.Length != b.Points.Length)
                return false;
            for (int i = 0; i < a.Points.Length; ++i)
            {
                PaintPoint p = a.Points[i], q = b.Points[i];
                if (!p.Position.Equals(q.Position) || !p.Normal.Equals(q.Normal) ||
                    !p.Direction.Equals(q.Direction) || !p.Color.Equals(q.Color) ||
                    p.Alpha != q.Alpha || p.Width != q.Width || p.Length != q.Length || p.Time != q.Time)
                    return false;
            }
            return true;
        }

        // Masked erases and selection commands can be undone before the next preview.
        // Compare the final orders and only publish a pure ordered insertion or removal.
        private static bool TryProjectMembershipBatch(StrokeChanges edits, Stroke[] before, Stroke[] after,
            ImmLivePaintTrack.Drawing previous, out ImmLivePaintTrack.Drawing result)
        {
            result = null;
            if (after.Length == 0 || after.Length > MaxStrokes) return false;
            using var projection = MembershipProjectionMarker.Auto();
            bool insert = after.Length > before.Length;
            var longer = insert ? after : before;
            var retained = insert ? before : after;
            var indices = new int[longer.Length - retained.Length];
            var added = insert ? new ImmLiveDrawingEdits.Stroke[indices.Length] : null;
            float biggest = insert ? previous.BiggestStroke : 0;
            int changed = 0, points = 0;
            for (int i = 0; i < longer.Length; ++i)
            {
                int j = i - changed;
                var stroke = longer[i];
                bool touched = edits.Strokes.Contains(stroke);
                if (touched && SymmetryPeerEditing.IsLinked(stroke)) return false;
                if (j >= retained.Length || stroke != retained[j])
                {
                    if (!touched || changed >= indices.Length) return false;
                    indices[changed] = i;
                    if (insert)
                    {
                        if (!TryProjectStroke(stroke, out added[changed], out float width)) return false;
                        biggest = Mathf.Max(biggest, width);
                        points += added[changed].Points.Length;
                        if (points > MaxPoints) return false;
                    }
                    ++changed;
                    continue;
                }

                var cached = previous.Strokes[insert ? j : i];
                // Duplicating may also bake a transform into the originals.
                if (touched && (!TryProjectStroke(stroke, out var current, out _) || !SamePaint(cached, current)))
                    return false;
                if (insert)
                {
                    points += cached.Points.Length;
                    if (points > MaxPoints) return false;
                }
                else if (biggest < previous.BiggestStroke)
                {
                    foreach (var point in cached.Points) biggest = Mathf.Max(biggest, point.Width);
                }
            }
            if (changed != indices.Length) return false;
            result = insert
                ? ImmLivePaintTrack.Drawing.WithInsertedStrokes(previous, edits.After, indices, added, biggest)
                : ImmLivePaintTrack.Drawing.WithoutStrokes(previous, edits.After, indices, biggest);
            return true;
        }

        private static bool TryProjectStrokeChanges(StrokeChanges edits, Stroke[] before, Stroke[] after,
            ImmLivePaintTrack.Drawing previous, out ImmLivePaintTrack.Drawing result)
        {
            result = null;
            if (edits.MayChangeMembership && before.Length != after.Length)
                return TryProjectMembershipBatch(edits, before, after, previous, out result);
            if (before != after && !before.SequenceEqual(after)) return false;
            using var projection = TransformProjectionMarker.Auto();
            var replacements = new Dictionary<int, ImmLiveDrawingEdits.Stroke>(edits.Strokes.Count);
            bool changedBrush = false;
            bool replacedWidest = false;
            float biggest = 0;
            // The common single-stroke case only needs one reference lookup.
            bool single = edits.Strokes.Count == 1;
            int start = single ? Array.IndexOf(after, edits.Strokes.First()) : 0;
            if (start < 0) return false;
            for (int i = start; i < after.Length && replacements.Count < edits.Strokes.Count; ++i)
            {
                if (!single && !edits.Strokes.Contains(after[i])) continue;
                // Symmetry can move peers that did not change canvas. Reproject those drawings in full.
                if (SymmetryPeerEditing.IsLinked(after[i]) ||
                    !TryProjectStroke(after[i], out var stroke, out float width) ||
                    stroke.Points.Length != previous.Strokes[i].Points.Length) return false;
                changedBrush |= stroke.Brush != previous.Strokes[i].Brush;
                replacements.Add(i, stroke);
                biggest = Mathf.Max(biggest, width);
                // The packing scale can only shrink if this batch replaces a previous
                // maximum. Check the old points of the edited strokes first.
                if (!replacedWidest && biggest < previous.BiggestStroke)
                {
                    foreach (var point in previous.Strokes[i].Points)
                    {
                        if (point.Width != previous.BiggestStroke) continue;
                        replacedWidest = true;
                        break;
                    }
                }
            }
            if (replacements.Count == 0 || replacements.Count != edits.Strokes.Count) return false;

            if (!replacedWidest) biggest = Mathf.Max(biggest, previous.BiggestStroke);
            // When shrinking a maximum, stop as soon as a retained stroke ties it.
            for (int i = 0; i < after.Length && biggest < previous.BiggestStroke; ++i)
            {
                if (replacements.ContainsKey(i)) continue;
                foreach (var point in previous.Strokes[i].Points)
                    biggest = Mathf.Max(biggest, point.Width);
            }
            if (changedBrush)
            {
                // A different section shape cannot be transformed in place. Replace the
                // affected sections at their original ordinals in one native edit.
                var indices = replacements.Keys.OrderBy(i => i).ToArray();
                var strokes = indices.Select(i => replacements[i]).ToArray();
                result = ImmLivePaintTrack.Drawing.WithSplicedStrokes(previous, edits.After,
                    indices, indices, strokes, biggest);
            }
            else
            {
                result = ImmLivePaintTrack.Drawing.WithTransformedStrokes(previous, edits.After, replacements, biggest);
            }
            return true;
        }

        private static bool TryProjectCrop(StrokeChanges crop, Stroke[] before, Stroke[] after,
            ImmLivePaintTrack.Drawing previous, out ImmLivePaintTrack.Drawing result)
        {
            result = null;
            // A blank exposure is handled by the existing shared blank drawing path.
            if (after.Length == 0 || after.Length > MaxStrokes) return false;
            int[] ChangedIndices(Stroke[] order) => Enumerable.Range(0, order.Length)
                .Where(i => crop.Strokes.Contains(order[i])).ToArray();

            // A crop may remove, trim or split each source into any number of fragments.
            // Use the actual time order for both sides, including on Undo and Redo.
            return TryProjectSplice(crop.After, before, after, previous, ChangedIndices(before),
                ChangedIndices(after), out result);
        }

        private static bool TryProjectSplice(long revision, Stroke[] before, Stroke[] after,
            ImmLivePaintTrack.Drawing previous, int[] removed, int[] positions, out ImmLivePaintTrack.Drawing result)
        {
            result = null;
            if (removed.Length == 0 && positions.Length == 0) return false;
            using var projection = MembershipProjectionMarker.Auto();
            var inserted = new ImmLiveDrawingEdits.Stroke[positions.Length];
            int src = 0, dst = 0, erase = 0, add = 0, pointCount = 0;
            float biggest = 0;
            // Compare both orders with the command targets excluded. Every retained
            // stroke must still have the same neighbors among the retained strokes.
            while (src < before.Length || dst < after.Length)
            {
                if (erase < removed.Length && removed[erase] == src)
                {
                    ++erase;
                    ++src;
                    continue;
                }
                if (add < positions.Length && positions[add] == dst)
                {
                    if (!TryProjectStroke(after[dst], out inserted[add], out float width)) return false;
                    biggest = Mathf.Max(biggest, width);
                    pointCount += inserted[add].Points.Length;
                    ++add;
                    ++dst;
                }
                else
                {
                    if (src == before.Length || dst == after.Length || before[src] != after[dst]) return false;
                    var cached = previous.Strokes[src++];
                    ++dst;
                    pointCount += cached.Points.Length;
                    if (biggest < previous.BiggestStroke)
                        foreach (var point in cached.Points) biggest = Mathf.Max(biggest, point.Width);
                }
                if (pointCount > MaxPoints) return false;
            }
            if (erase != removed.Length || add != positions.Length) return false;
            if (positions.Length == 0)
                result = ImmLivePaintTrack.Drawing.WithoutStrokes(previous, revision, removed, biggest);
            else if (removed.Length == 0)
                result = ImmLivePaintTrack.Drawing.WithInsertedStrokes(previous, revision, positions, inserted, biggest);
            else
                result = ImmLivePaintTrack.Drawing.WithSplicedStrokes(previous, revision, removed, positions, inserted, biggest);
            return true;
        }

        private static bool TryProjectMembershipEdit(StrokeMembershipEdit membership, Stroke[] before, Stroke[] after,
            ImmLivePaintTrack.Drawing previous, out ImmLivePaintTrack.Drawing result)
        {
            result = null;
            bool insert = after.Length == before.Length + 1 && after.Length <= MaxStrokes;
            bool remove = before.Length == after.Length + 1;
            if (!insert && !remove) return false;
            if (membership.Modified != null)
            {
                // Snip and Join rewrite the survivor, which can move in timestamp order.
                var one = insert ? before : after;
                var two = insert ? after : before;
                int survivor = Array.IndexOf(one, membership.Modified);
                int a = Array.IndexOf(two, membership.Modified);
                int b = Array.IndexOf(two, membership.Stroke);
                if (survivor < 0 || a < 0 || b < 0 || a == b) return false;
                var single = new[] { survivor };
                var pair = new[] { Math.Min(a, b), Math.Max(a, b) };
                return TryProjectSplice(membership.After, before, after, previous,
                    insert ? single : pair, insert ? pair : single, out result);
            }

            long revision = membership.After;
            var edited = membership.Stroke;
            var retained = insert ? before : after;
            var withEditedStroke = insert ? after : before;
            int editedIndex = Array.IndexOf(withEditedStroke, edited);
            if (editedIndex < 0) return false;
            bool tail = editedIndex == retained.Length;
            using var projection = (tail ? TailProjectionMarker : MembershipProjectionMarker).Auto();
            for (int i = 0; i < retained.Length; ++i)
                if (retained[i] != withEditedStroke[i < editedIndex ? i : i + 1]) return false;

            float biggest = 0;
            ImmLiveDrawingEdits.Stroke inserted = default;
            if (insert)
            {
                if (!TryProjectStroke(edited, out inserted, out biggest)) return false;
                int pointCount = inserted.Points.Length;
                foreach (var stroke in previous.Strokes) pointCount += stroke.Points.Length;
                if (pointCount > MaxPoints) return false;
                biggest = Mathf.Max(biggest, previous.BiggestStroke);
            }
            else
            {
                // Removing a stroke cannot exceed the point budget or increase the maximum width.
                for (int i = 0; i < retained.Length && biggest < previous.BiggestStroke; ++i)
                {
                    int oldIndex = i < editedIndex ? i : i + 1;
                    foreach (var point in previous.Strokes[oldIndex].Points)
                    {
                        biggest = Mathf.Max(biggest, point.Width);
                        if (biggest == previous.BiggestStroke) break;
                    }
                }
            }

            if (tail)
            {
                result = insert
                    ? ImmLivePaintTrack.Drawing.WithAppendedStroke(previous, revision, inserted, biggest)
                    : ImmLivePaintTrack.Drawing.WithoutLastStroke(previous, revision, biggest);
                return true;
            }

            result = insert
                ? ImmLivePaintTrack.Drawing.WithInsertedStroke(previous, revision, editedIndex, inserted, biggest)
                : ImmLivePaintTrack.Drawing.WithoutStroke(previous, revision, editedIndex, biggest);
            return true;
        }


        // Projection uses authored control points. Callers loading a paint drawing can supply
        // its ordered strokes before creating any Canvas, brush GameObjects or Unity meshes.
        internal static bool TryProjectDrawing(long drawingId, long revision, Stroke[] source,
            out ImmLivePaintTrack.Drawing result) =>
            TryProjectDrawing(drawingId, revision, source, out result, out _);

        private static bool TryProjectDrawing(long drawingId, long revision, Stroke[] source,
            out ImmLivePaintTrack.Drawing result, out Stroke rejected)
        {
            rejected = null;
            using var projection = FullProjectionMarker.Auto();
            result = default;
            if (source.Length > MaxStrokes) return false;
            var strokes = new ImmLiveDrawingEdits.Stroke[source.Length];
            float biggest = 0;
            int pointCount = 0;
            for (int i = 0; i < source.Length; ++i)
            {
                if (!TryProjectStroke(source[i], out strokes[i], out float width))
                {
                    rejected = source[i];
                    return false;
                }
                pointCount += strokes[i].Points.Length;
                if (pointCount > MaxPoints) return false;
                biggest = Mathf.Max(biggest, width);
            }
            result = new ImmLivePaintTrack.Drawing(drawingId, revision, strokes, biggest);
            return true;
        }

        // An active batched stroke can contain no triangles (e.g. a too-short mark).
        // Keep unsupported active strokes in the stream so they still trigger canvas fallback.
        internal static bool IncludeSourceStroke(Stroke stroke)
        {
            if (stroke.IsDeferredPaint) return true;
            if (!stroke.IsGeometryEnabled) return false;
            if (!SupportsBrush(stroke.m_BrushGuid)) return true;
            if (stroke.m_Type == Stroke.Type.BatchedBrushStroke)
            {
                var subset = stroke.m_BatchSubset;
                return subset.m_VertLength > 0 && subset.m_nTriIndex >= 3;
            }
            return stroke.m_Object.TryGetComponent<GeometryBrush>(out var geometry) &&
                geometry.NumVerts > 0 && geometry.NumTris >= 3;
        }

        internal static bool TryProjectStroke(Stroke stroke, out ImmLiveDrawingEdits.Stroke result, out float biggest)
        {
            result = default;
            biggest = 0;
            if (stroke == null || !s_Sections.TryGetValue(stroke.m_BrushGuid, out var section)) return false;
            var controlPoints = stroke.m_ControlPoints;
            var dropped = stroke.m_ControlPointsToDrop;
            float maxRadius = stroke.SizeInLocalSpace * 0.5f;
            if (controlPoints == null || controlPoints.Length < 2 || !(maxRadius > 0) ||
                float.IsInfinity(maxRadius) || (dropped != null && dropped.Length != controlPoints.Length))
                return false;

            var points = new List<PaintPoint>(Math.Min(controlPoints.Length, 8192));
            float length = 0;
            uint startTime = 0;
            for (int i = 0; i < controlPoints.Length; ++i)
            {
                if (dropped != null && dropped[i]) continue;
                if (points.Count == 8192) return false;
                var cp = controlPoints[i];
                Vector3 position = ToImm(cp.m_Pos);
                // Quill brushes use the control point's orientation directly and linear pressure for radius.
                Vector3 normal = ToImm(cp.m_Orient * Vector3.up);
                Vector3 direction = ToImm(cp.m_Orient * Vector3.forward);
                if (!Finite(position) || !Finite(normal) || !Finite(direction) ||
                    !(cp.m_Pressure >= 0 && cp.m_Pressure <= 1)) return false;

                if (points.Count == 0) startTime = cp.m_TimestampMs;
                else length += Vector3.Distance(points[points.Count - 1].Position, position);
                if (float.IsInfinity(length) || cp.m_TimestampMs < startTime) return false;
                float width = maxRadius * cp.m_Pressure;
                biggest = Mathf.Max(biggest, width);
                Color srgb = stroke.GetColor(i);
                points.Add(new PaintPoint
                {
                    Position = position, Normal = normal, Direction = direction,
                    Color = srgb.linear, Alpha = srgb.a, Width = width, Length = length,
                    Time = (cp.m_TimestampMs - startTime) * 0.001f
                });
            }
            if (points.Count < 2 || length <= 0 || biggest <= 0 || !HasNativeSectionPlanes(points)) return false;
            result = new ImmLiveDrawingEdits.Stroke(section, VisibilityType.Always, points.ToArray());
            return true;
        }

        // Open Brush permits a tilted section at each control point. IMM always places the
        // section perpendicular to its computed tangent. The editable Quill importer builds
        // the same tangent from the two adjacent directions; other orientations stay on Canvas.
        private static bool HasNativeSectionPlanes(List<PaintPoint> points)
        {
            Vector3 previous = Vector3.zero;
            for (int first = 0; first < points.Count;)
            {
                int next = first + 1;
                while (next < points.Count && points[next].Position.Equals(points[first].Position)) ++next;
                Vector3? delta = next < points.Count ? points[next].Position - points[first].Position : null;
                if (!TrySectionTangent(delta, ref previous, out var tangent)) return false;
                for (int i = first; i < next; ++i)
                {
                    // Tolerate unit-quaternion rounding in .tilt saves.
                    if (Vector3.Dot(points[i].Direction, tangent) < 0.9999f) return false;
                }
                first = next;
            }
            return true;
        }

        // IMM bisects unit segment directions, even for unequal lengths. Use the same
        // rule in canvas space when sculpting and in reflected space when validating.
        private static bool TrySectionTangent(Vector3? delta, ref Vector3 previous, out Vector3 tangent)
        {
            const float directionEpsilon = 1e-7f; // PaintGeometry::ComputeTangent
            tangent = default;
            Vector3 outgoing = Vector3.zero;
            if (delta.HasValue)
            {
                float length = delta.Value.magnitude;
                if (length < directionEpsilon) return false;
                outgoing = delta.Value / length;
            }
            Vector3 bisector = previous + outgoing;
            float magnitude = bisector.magnitude;
            if (!(magnitude > directionEpsilon)) return false;
            tangent = bisector / magnitude;
            previous = outgoing;
            return true;
        }

        internal static void AlignReshapedSections(PointerManager.ControlPoint[] points, bool[] dropped)
        {
            Vector3 previous = Vector3.zero;
            for (int first = 0; first < points.Length;)
            {
                if (dropped != null && dropped[first]) { ++first; continue; }
                int next = first + 1;
                while (next < points.Length && ((dropped != null && dropped[next]) ||
                    points[next].m_Pos.Equals(points[first].m_Pos))) ++next;
                Vector3? delta = next < points.Length ? points[next].m_Pos - points[first].m_Pos : null;
                if (!TrySectionTangent(delta, ref previous, out var tangent)) return;
                for (int i = first; i < next; ++i)
                {
                    if (dropped != null && dropped[i]) continue;
                    // Minimal rotation preserves brush roll, including intentional Grab twist.
                    var forward = points[i].m_Orient * Vector3.forward;
                    if (Vector3.Dot(forward, tangent) < 0.9999f)
                        points[i].m_Orient = Quaternion.FromToRotation(forward, tangent) * points[i].m_Orient;
                }
                first = next;
            }
        }

        // The IMM player reflects document Z on the way into Unity. Widths and positions
        // already share Open Brush canvas units; the host supplies this canvas's world transform.
        private static Vector3 ToImm(Vector3 v) => new Vector3(v.x, v.y, -v.z);

        internal static ImmAuthoringTransform ToImmPose(Transform local, float scale) =>
            ToImmPose(local.localPosition, local.localRotation, scale);

        internal static ImmAuthoringTransform ToImmPose(Vector3 position, Quaternion rotation, float scale)
        {
            return new ImmAuthoringTransform
            {
                Position = ToImm(position),
                Rotation = new Quaternion(-rotation.x, -rotation.y, rotation.z, rotation.w),
                Scale = scale
            };
        }
        private static bool Finite(Vector3 v) => !float.IsNaN(v.sqrMagnitude) && !float.IsInfinity(v.sqrMagnitude);
    }
}
