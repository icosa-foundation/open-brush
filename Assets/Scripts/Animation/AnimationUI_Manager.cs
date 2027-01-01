// Copyright 2023 The Open Brush Authors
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

using System.Collections;
using ImmPlayer;
using ImmPlayer.Authoring;
using System.Collections.Generic;
using UnityEngine;
using System;
using TMPro;
using System.Linq;
#if UNITY_EDITOR
using UnityEditor;
#endif
using UnityEngine.Profiling;

namespace TiltBrush.FrameAnimation
{
    internal sealed class DrawingBindingException : InvalidOperationException
    {
        internal DrawingBindingException(string message) : base(message) { }
    }

    public class AnimationUI_Manager : MonoBehaviour
    {
        int m_Fps = 8;
        float m_FrameOn;
        double m_PlaybackStartSeconds;
        long m_PlaybackLoop;
        float m_FrameOffset = 1.22f;
        int m_TrackScrollOffset;
        int m_previousTrackScrollOffset = 0;

        bool m_Playing;
        internal bool IsPlaying => m_Playing;
        internal bool IsScrubbing => m_Scrolling;
        internal int TimelineRevision { get; private set; }
        internal event Action<bool> PlaybackChanged;
        bool m_Scrolling;
        int m_PreviousShowingFrame = -1;
        int m_PreviousCanvasBatches;
        CanvasScript m_LastCanvas;
        internal CanvasScript AnimationPathCanvas { get; private set; }
        private CameraPathWidget m_VisibleMotionPath;
        bool m_AnimationMode = true;
        float m_SliderFrameSize = 0.12f; // Visual size of frame on timeline
        float m_TimelineOffset;

        [Header("IMM Paint Playback")]
        [Tooltip("Enable IMM preview for compatible tracks even if the user config flag is off.")]
        [SerializeField] bool m_UseImmPaintTrack;
        bool? m_ImmPlaybackOverride;
        internal bool ImmPlaybackEnabled => m_ImmPlaybackOverride ?? (m_UseImmPaintTrack ||
            (App.Instance != null && App.UserConfig?.Flags.UseImmAnimationPlayback == true));

        // This is a preview preference for the current timeline. The editable
        // drawings, their history and the user's saved configuration stay intact.
        internal void SetImmPlaybackOverride(bool? enabled)
        {
            if (GetChanging()) return;
            bool previous = ImmPlaybackEnabled;
            m_ImmPlaybackOverride = enabled;
            bool current = ImmPlaybackEnabled;
            // Explicitly enabling a failed player retries it. Leave a working
            // document intact when a script repeats the same preference.
            if (previous == current && ImmPlaybackError == null) return;
            if (previous) DisposeImmTrack();
            if (current) m_ImmStructureDirty = true;
        }

        [Tooltip("Preview all compatible tracks (-1), or isolate a zero-based track index for diagnostics.")]
        [SerializeField, Min(-1)] int m_ImmPaintTrackIndex = -1;
        int? m_ImmTrackedIndex;
        bool m_ImmStructureDirty;
        int m_ImmPresentedFrame = -1;
        ImmLivePaintTrack.Layer[] m_PresentedImmLayers;
        ImmLivePaintTrack.Layer m_ImmGripLayer;
        long m_ImmGripRevision;
        internal bool ImmFramePresented => m_ImmPresentedFrame >= 0 &&
            m_PresentedImmLayers == m_ImmLayers && m_ImmPresentedFrame == FrameOn;
        Dictionary<int, ImmAnimationTrackSnapshot> m_ImmSnapshots = new();
        ImmLivePaintTrack.Layer[] m_ImmLayers = Array.Empty<ImmLivePaintTrack.Layer>();
        ImmAuthoringTransform[] m_ImmLayerPoses = Array.Empty<ImmAuthoringTransform>();
        ImmLivePaintTrack m_ImmPlayer;
        ImmLiveDrawingEdits.StrokeHit[] m_ImmPickHits = new ImmLiveDrawingEdits.StrokeHit[1];
        ImmLiveDrawingEdits.StrokeHit[] m_ImmSphereHits = new ImmLiveDrawingEdits.StrokeHit[16];
        readonly List<Stroke> m_ImmNearest = new(1);
        ImmPlayerManager m_ImmManager;
        NativeImmRenderer m_ImmRenderer;
        HashSet<CanvasScript> m_ImmSuppressedCanvases = new();
        HashSet<CanvasScript> m_ImmPreviewCanvases = new();
        readonly HashSet<AnimationDrawingId> m_ImmSourceDrawingIds = new();
        bool m_ImmDrawingDirty;
        bool m_ImmHasWidgetCandidates;
        // Slider controls send values without an end event. Group nearby samples into
        // one edit, including linked widgets, and wait for actual grabs to end.
        readonly HashSet<Media2dWidget> m_ImmMediaChanges = new();
        readonly Dictionary<AnimationDrawingId, double> m_ImmMediaEdits = new();
        readonly Dictionary<int, ImmAnimationTrackSnapshot> m_ImmEditingSnapshots = new();
        bool m_VerifyImmGeometry;
        ImmAnimationTrackSnapshot.Recolor m_ImmRecolor;
        ImmAnimationTrackSnapshot.StrokeMembershipEdit m_ImmStrokeMembership;
        ImmAnimationTrackSnapshot.StrokeChanges m_ImmStrokeChanges;
        Dictionary<FrameDrawing, ImmAnimationTrackSnapshot.StrokeChanges> m_ImmCrops;
        string m_ImmInitializationError;
        // Native exceptions can contain local filenames. Keep their details in
        // the player log and expose only the failing stage to scripts and HTTP.
        internal string ImmPlaybackError => !ImmPlaybackEnabled ? null :
            m_ImmInitializationError ?? (m_ImmPlayer?.Error != null ? "IMM playback failed." : null);
        // Query on demand. The native counter walks sound layers under the
        // player lock. Canvas audio and hardware mixer voices are separate.
        internal int? ImmActiveSourceChannels =>
            ImmPlaybackEnabled && m_ImmPlayer != null && m_ImmPlayer.TryGetActiveSourceChannels(out int channels)
                ? channels : (int?)null;
        string m_ImmReportedError;
        readonly Dictionary<int, (int Index, int Frame, string Reason)> m_ImmFallbacks = new();

        [Header("Animation Performance Diagnostics")]
        [SerializeField] bool m_LogPerformanceStats;
        [SerializeField] bool m_UseDifferentialPlayback = true;
        [SerializeField] bool m_ShareEmptyCanvases = true;
        [SerializeField] bool m_ValidateSparseTimeline;
        [SerializeField] bool m_UseDrawingRenderProxies;
        [SerializeField, Min(1)] int m_TimelineFramePoolSize = 10;
        AnimationPerformanceStats m_PerformanceStats;
        readonly Dictionary<CanvasScript, bool> m_DrawingOccupancy = new();
        readonly Dictionary<CanvasScript, HashSet<Stroke>> m_CanvasStrokes = new();
        readonly Dictionary<CanvasScript, HashSet<GrabWidget>> m_CanvasWidgets = new();
        readonly AnimationTimelineModel m_SparseTimeline = new();
        readonly FrameDrawingRepository m_Drawings = new();
        readonly Dictionary<AnimationDrawingId,
            (long Revision, FrameDrawingProxyCompatibility Compatibility)>
            m_ProxyCompatibility = new();
        readonly List<(int TrackId, FrameDrawing Drawing)> m_ProxyVisibleEntries = new();
        readonly HashSet<AnimationDrawingId> m_ProxyIneligibleDrawings = new();
        FrameDrawingPlaybackProxyController m_PlaybackProxies;
        bool m_ProxyVisibilityApplied;
        int m_ProxyClassificationCount;
        AnimationDrawingId m_AuthoringDrawingId;
        long m_AuthoringBaselineRevision;
        readonly AnimationDrawingReferenceTracker m_DrawingReferences = new();
        readonly HashSet<AnimationDrawingId> m_PendingDrawingDestruction = new();
        readonly HashSet<AnimationDrawingId> m_PendingDrawingDemotion = new();
        readonly HashSet<CanvasScript> m_CanvasesBeingDestroyed = new();
        readonly HashSet<CanvasScript> m_PendingEmptyCanvasDestruction = new();
        readonly HashSet<CameraPathWidget> m_PathsHiddenByTrackDeletion = new();
        readonly Dictionary<int, CanvasScript> m_EmptyCanvasByTrackId = new();
        readonly Dictionary<int, string> m_TrackNames = new();
        readonly Dictionary<CanvasScript, int> m_EmptyCanvasTrackIds = new();
        readonly HashSet<CanvasScript> m_EmptyCanvases = new();
        SketchMemoryScript m_SubscribedMemory;
        bool m_ContentIndexInitialized;
        bool m_SparseTimelineDirty = true;
        int m_CachedTimelineLength;
        internal bool HasStoredPaint { get; private set; }
        int m_NextTrackId = 1;
        long m_NextDrawingId = 1;
        long m_NextEmptySpanId = 1;

        private sealed class DrawingReferenceLease : IDisposable
        {
            private Action m_Release;

            internal DrawingReferenceLease(Action release)
            {
                m_Release = release;
            }

            public void Dispose()
            {
                Action release = m_Release;
                m_Release = null;
                release?.Invoke();
            }
        }

        public List<Track> Timeline;
        public GameObject timelineRef;
        public GameObject timelineNotchPrefab;
        public GameObject timelineFramePrefab;
        public GameObject timelineField;
        public GameObject textRef;
        public GameObject deleteFrameButton;
        public GameObject frameButtonPrefab;
        public List<GameObject> timelineNotches;
        public List<GameObject> timelineFrameObjects;
        public List<GameObject> trackNodesWidget;
        public GameObject frameNotchesWidget;

        internal int FrameOn => Math.Clamp((int)m_FrameOn, 0, GetTimelineLength() - 1);
        internal int AppliedFrameForStats => m_PreviousShowingFrame;

#if UNITY_EDITOR
        internal void ConfigurePlaybackDiagnosticsForTests(bool enabled, bool differential)
        {
            m_PerformanceStats ??= new AnimationPerformanceStats(this);
            m_LogPerformanceStats = enabled;
            m_PerformanceStats.Enabled = enabled;
            m_UseDifferentialPlayback = differential;
        }

        internal void ResetPlaybackDiagnosticsForTests()
        {
            m_PerformanceStats?.ResetCounters();
        }

        internal AnimationPerformanceStats.CounterSnapshot CapturePlaybackDiagnosticsForTests()
        {
            return m_PerformanceStats?.CaptureCounters() ?? default;
        }

        internal void ConfigureEmptyCanvasSharingForTests(bool enabled)
        {
            m_ShareEmptyCanvases = enabled;
        }

        internal void ApplyPlaybackFrameForTests(int frameIndex)
        {
            m_FrameOn = frameIndex;
            FocusFrame(frameIndex, forceFullVisibilityRefresh: false, playbackUpdate: true);
        }

        internal bool RemoveDrawingCanvasIndexForTests(CanvasScript canvas)
        {
            return m_Drawings.RemoveCanvasIndexForTests(canvas);
        }

        internal bool TryGetFrameDrawingForTests(CanvasScript canvas, out FrameDrawing drawing)
        {
            return m_Drawings.TryGet(canvas, out drawing);
        }

        internal void ConfigureDrawingRenderProxiesForTests(bool enabled)
        {
            m_UseDrawingRenderProxies = enabled;
            if (!enabled) RestoreCanvasPlaybackRendering();
        }

        internal int GetVisibleDrawingRenderProxyCountForTests()
        {
            return m_PlaybackProxies?.VisibleProxyCount ?? 0;
        }

        internal bool TryGetDrawingRenderProxyForTests(
            int trackId, out CanvasBatchRenderProxy proxy)
        {
            proxy = null;
            return m_PlaybackProxies != null && m_PlaybackProxies.TryGetProxy(trackId, out proxy);
        }

        internal (int Classifications, int Synchronizations)
            GetDrawingRenderProxyWorkCountsForTests()
        {
            return (m_ProxyClassificationCount, m_PlaybackProxies?.SynchronizationCount ?? 0);
        }

        internal bool TryGetAuthoringDrawingStateForTests(
            out AnimationDrawingId drawingId, out bool dirty)
        {
            drawingId = m_AuthoringDrawingId;
            dirty = IsAuthoringDrawingDirty;
            return !drawingId.IsEmpty;
        }

        internal void SynchronizePlaybackProxyTransformsForTests()
        {
            m_PlaybackProxies?.SynchronizeVisibleTransforms();
        }

        internal int GetDrawingRenderProxyObjectCountForTests()
        {
            return m_PlaybackProxies?.ObjectCount ?? 0;
        }
#endif

        public struct Frame
        {
            public bool Visible;
            public bool Deleted;
            public bool FrameExists;
            public CanvasScript Canvas;
            internal AnimationDrawingId DrawingId;
            public CameraPathWidget AnimatedPath;
            internal long SpanIdentity;
            public long EmptySpanId
            {
                get => DrawingId.IsEmpty ? SpanIdentity : 0;
                set => SpanIdentity = value;
            }
        }

        /// Frame-coordinate adapter backed by one projected record per sparse span. Indexing is
        /// logarithmic in span count; allocating one Frame per timeline cell is deliberately
        /// avoided. Full enumeration remains available only for legacy callers that explicitly
        /// request every coordinate.
        public sealed class FrameProjection : IReadOnlyList<Frame>
        {
            private readonly List<ProjectedSpan> m_Spans = new();
            public int Count { get; private set; }
            internal int SpanCount => m_Spans.Count;

            internal readonly struct ProjectedSpan
            {
                internal int StartFrame { get; }
                internal int Duration { get; }
                internal int EndFrameExclusive => StartFrame + Duration;
                internal Frame Frame { get; }

                internal ProjectedSpan(int startFrame, int duration, Frame frame)
                {
                    StartFrame = startFrame;
                    Duration = duration;
                    Frame = frame;
                }
            }

            public Frame this[int index] => Resolve(index).Frame;

            internal ProjectedSpan Resolve(int index)
            {
                if (index < 0 || index >= Count)
                {
                    throw new ArgumentOutOfRangeException(nameof(index));
                }
                int low = 0;
                int high = m_Spans.Count - 1;
                while (low <= high)
                {
                    int middle = low + ((high - low) / 2);
                    ProjectedSpan span = m_Spans[middle];
                    if (index < span.StartFrame) high = middle - 1;
                    else if (index >= span.EndFrameExclusive) low = middle + 1;
                    else return span;
                }
                throw new InvalidOperationException(
                    $"Projected animation frame {index} has no containing span");
            }

            internal IEnumerable<Frame> SpanFrames => m_Spans.Select(span => span.Frame);

            internal void AddSpan(int duration, Frame frame)
            {
                if (duration <= 0) throw new ArgumentOutOfRangeException(nameof(duration));
                m_Spans.Add(new ProjectedSpan(Count, duration, frame));
                Count += duration;
            }

            internal int FindIndex(Predicate<Frame> match)
            {
                if (match == null) throw new ArgumentNullException(nameof(match));
                foreach (ProjectedSpan span in m_Spans)
                {
                    if (match(span.Frame)) return span.StartFrame;
                }
                return -1;
            }

            public IEnumerator<Frame> GetEnumerator()
            {
                foreach (ProjectedSpan span in m_Spans)
                {
                    for (int frame = 0; frame < span.Duration; frame++) yield return span.Frame;
                }
            }

            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        public struct DeletedFrame
        {
            public Frame Frame;
            public int Length;
            public (int, int) Location;
        }

        public struct DeleteFrameOperation
        {
            public (int, int) Location;
            public CameraPathWidget RemovedPath;
            internal bool PathWasActive;
            internal AnimationTimelineModel.Snapshot PreviousTimeline;
            internal List<CanvasScript> CreatedCanvases;
            internal List<CanvasScript> DisplacedCanvases;

            public bool Succeeded => PreviousTimeline != null;
        }

        public struct AddFrameOperation
        {
            public (int, int) Location;
            internal AnimationTimelineOperations.EmptyKeyInsertion Insertion;

            public bool Succeeded => Insertion != null;
        }

        public struct FrameLengthOperation
        {
            public (int, int) Location;
            internal AnimationTimelineModel.Snapshot PreviousTimeline;
            internal List<CanvasScript> CreatedCanvases;
            internal List<CanvasScript> DisplacedCanvases;

            public bool Succeeded => PreviousTimeline != null;
        }

        public sealed class KeyFrameOperation
        {
            public (int, int) Location;
            public CanvasScript CreatedCanvas;
            public List<Stroke> CreatedStrokes;
            internal List<SymmetryMirror> CreatedMirrors;
            internal BaseCommand CreatedPaths;
            internal bool Applied = true;
            internal AnimationTimelineModel.Snapshot InactiveTimeline;
            internal List<AnimationDrawingId> CreatedDrawings;
            internal List<AnimationDrawingId> DisplacedDrawings;

            public bool Succeeded => InactiveTimeline != null;
        }

        public struct Track
        {
            public int Id;
            public FrameProjection Frames;
            public bool Visible;
            public bool Deleted;
        }

        public Frame NewFrame(CanvasScript canvas)
        {
            Frame thisframeLayer = default;
            thisframeLayer.Canvas = canvas;
            thisframeLayer.Visible = App.Scene.IsLayerVisible(canvas);
            thisframeLayer.Deleted = false;
            thisframeLayer.FrameExists = true;
            thisframeLayer.AnimatedPath = null;
            thisframeLayer.EmptySpanId = m_EmptyCanvases.Contains(canvas) ? m_NextEmptySpanId++ : 0;
            return thisframeLayer;
        }

        Track NewTrack()
        {
            Track thisFrame;
            thisFrame.Id = m_NextTrackId++;
            thisFrame.Frames = new FrameProjection();
            thisFrame.Visible = true;
            thisFrame.Deleted = false;
            return thisFrame;
        }

        void Awake()
        {
            App.Scene.animationUI_manager = this;
            m_PerformanceStats = new AnimationPerformanceStats(this)
            {
                Enabled = m_LogPerformanceStats
            };
        }

        internal ImmCameraPreview CameraPreview { get; private set; }
        internal ImmCameraPreview GetCameraPreview() => CameraPreview ??= new ImmCameraPreview();

        private void OnDisable()
        {
            CameraPreview?.Stop();
            RemoveMemorySubscriptions();
            m_EditedPaths.Clear();
            if (m_PerformanceStats != null) m_PerformanceStats.Enabled = false;
            CommitAuthoringDrawing();
            DisposePlaybackProxies();
        }

        private void EnsureMemorySubscriptions()
        {
            if (m_SubscribedMemory == SketchMemoryScript.m_Instance) return;
            RemoveMemorySubscriptions();
            m_SubscribedMemory = SketchMemoryScript.m_Instance;
            if (m_SubscribedMemory == null) return;
            m_SubscribedMemory.CommandPerformed += OnSketchCommandChanged;
            m_SubscribedMemory.CommandUndo += OnSketchHistoryChanged;
            m_SubscribedMemory.CommandRedo += OnSketchHistoryChanged;
        }

        private void RemoveMemorySubscriptions()
        {
            if (m_SubscribedMemory == null) return;
            m_SubscribedMemory.CommandPerformed -= OnSketchCommandChanged;
            m_SubscribedMemory.CommandUndo -= OnSketchHistoryChanged;
            m_SubscribedMemory.CommandRedo -= OnSketchHistoryChanged;
            m_SubscribedMemory = null;
        }

        private void OnSketchHistoryChanged(BaseCommand command)
        {
            if (InvalidateSketchCommand(command) || !m_ImmTrackedIndex.HasValue || command?.NeedsSave != true) return;

            // For compound edits and commands without public targets, compare geometry
            // once. Only drawings whose source changed acquire a new native revision.
            m_VerifyImmGeometry = true;
            m_ImmDrawingDirty = true;
        }

        private void OnSketchCommandChanged(BaseCommand command) => InvalidateSketchCommand(command);

        // Return true when the changed drawing is fully identified, including during Undo and Redo.
        private bool InvalidateSketchCommand(BaseCommand command)
        {
            // Stroke and widget add/remove/canvas-transfer notifications maintain the ownership
            // index. Repaint, delete, grouping, duplication and their undo/redo paths can also
            // change render data without changing ownership. They operate on the bound authoring
            // drawing, so invalidate that one drawing rather than scanning every animation frame.
            InvalidateDrawingOccupancy();
            // Split changes the exposure table and owns the new drawing. On undo the
            // selected source drawing is untouched; selection transfers notify their canvases.
            if (command is SplitFrameCommand && command.ChildrenCount == 0) return true;
            // The layer panel and scripts can clear a drawing on another track.
            // Undo can also run after the playhead has moved away from that drawing.
            if (command is ClearLayerCommand clear && clear.ChildrenCount == 0 &&
                m_Drawings.TryGet(clear.TargetCanvas, out var cleared))
            {
                MarkDrawingContentChanged(cleared);
                return true;
            }
            // A hidden widget remains parented to its drawing for Undo. Neither hiding
            // nor restoring it changes ownership, even when editing another frame.
            if (command is HideWidgetCommand hide && hide.Widget != null &&
                hide.Widget is not CameraPathWidget && hide.Widget.transform.parent != null &&
                m_Drawings.TryGet(hide.Widget.Canvas, out var hiddenOwner))
            {
                MarkDrawingContentChanged(hiddenOwner);
                if (!hide.HasChildren) return true;
            }
            // Property and pose setters also run on Undo/Redo. No paint rescan is needed.
            if (command != null && !command.HasChildren)
            {
                var target = command is MoveWidgetCommand move ? move.Widget :
                    (command as WidgetPropertyCommand.IChange)?.Driver;
                if (target is ImageWidget || target is SoundClipWidget) return true;
                // Path edits notify their owning path directly and never change paint.
                if (command is BaseKnotCommand or CreatePathKnotCommand or RemovePathKnotCommand
                    or TransformCameraPathCommand) return true;
            }
            if (m_ImmTrackedIndex.HasValue && command is BrushStrokeCommand brush && command.ChildrenCount == 0 &&
                m_Drawings.TryGet(brush.m_Stroke.Canvas, out var strokeOwner))
            {
                if (m_ImmPaintEdit?.Drawing == strokeOwner && brush.m_Stroke.m_Type == Stroke.Type.NotCreated)
                {
                    var changes = MarkStrokeChange(strokeOwner, preserveEdit: true);
                    SyncDeferredVisibility(m_ImmPaintEdit, brush.m_Stroke, changes);
                    return true;
                }
                MarkStrokeMembershipChanged(strokeOwner, brush.m_Stroke);
                return true;
            }
            // The reshape tool records one child per stroke in a drag. Only a plain group
            // has no other effects of its own. Mixed groups keep the normal verification path.
            var group = m_ImmTrackedIndex.HasValue && command?.GetType() == typeof(BaseCommand) && command.HasChildren
                ? command.Children : null;
            var leaf = group?.Count == 1 ? group[0] : command;
            if (leaf is RepaintStrokeCommand { HasChildren: false } stored &&
                !stored.StoredDrawingId.IsEmpty && m_Drawings.TryGet(stored.StoredDrawingId, out var sourceDrawing) &&
                sourceDrawing.Canvas == null)
            {
                MarkRepainted(sourceDrawing, stored.TargetStrokes, selected: false, changesGeometry: false);
                return true;
            }
            var edit = m_ImmPaintEdit;
            if (edit != null && command != null)
            {
                bool DeferredDelete(BaseCommand item) => item is DeleteStrokeCommand { HasChildren: false } erased &&
                    erased.m_TargetStroke.Canvas == edit.Drawing.Canvas &&
                    erased.m_TargetStroke.m_Type == Stroke.Type.NotCreated;
                if (DeferredDelete(leaf) || (group != null && group.All(DeferredDelete)))
                {
                    var changes = MarkStrokeChange(edit.Drawing, preserveEdit: true);
                    if (group == null) SyncDeferredVisibility(edit, ((DeleteStrokeCommand)leaf).m_TargetStroke, changes);
                    else foreach (var child in group)
                        SyncDeferredVisibility(edit, ((DeleteStrokeCommand)child).m_TargetStroke, changes);
                    return true;
                }
            }
            // A crop may span multiple drawings, including ones other than the active frame.
            // Each application already notified its owners, even for a complete deletion.
            if (m_ImmTrackedIndex.HasValue && (leaf is CropStrokesCommand { HasChildren: false } ||
                (group != null && group.All(child => child is CropStrokesCommand { HasChildren: false }))))
                return true;
            if (m_ImmTrackedIndex.HasValue && (group?[0] ?? command) is ModifyStrokePointsCommand first &&
                TryMarkReshapedStrokes(first, group))
                return true;
            // These commands move strokes through a temporary or selection canvas. The
            // canvas notifications already invalidated the drawing, including on Undo/Redo.
            if (m_ImmStrokeChanges?.HasTransfers == true && m_ImmStrokeChanges.Drawing.Id == m_AuthoringDrawingId &&
                m_ImmStrokeChanges.After == m_ImmStrokeChanges.Drawing.ContentRevision && leaf?.ChildrenCount == 0 &&
                (leaf is TransformItemsCommand || leaf is TransformSelectionCommand || leaf is SelectCommand ||
                 leaf is MoveWidgetCommand { Widget: SelectionWidget }))
                return true;
            // Deleted strokes and hidden duplicates can stay on the selection canvas.
            // Include their visibility changes even when there is no canvas transfer on Undo.
            if (m_ImmTrackedIndex.HasValue && leaf?.ChildrenCount == 0 &&
                (leaf is DeleteSelectionCommand || leaf is DuplicateSelectionCommand) &&
                m_Drawings.TryGet(m_AuthoringDrawingId, out FrameDrawing ownerDrawing) &&
                m_ImmSourceDrawingIds.Contains(ownerDrawing.Id))
            {
                var selectionTargets = leaf is DeleteSelectionCommand removal ? removal.StrokeOnlyTargets
                    : ((DuplicateSelectionCommand)leaf).StrokeOnlyCopies(ownerDrawing.Canvas);
                if (selectionTargets is { Count: > 0 } && selectionTargets.All(stroke => !SymmetryPeerEditing.IsLinked(stroke) &&
                    (leaf is DuplicateSelectionCommand || stroke.m_PreviousCanvas == ownerDrawing.Canvas)))
                {
                    var changes = MarkStrokeChange(ownerDrawing);
                    changes.Strokes.UnionWith(selectionTargets);
                    changes.MayChangeMembership = true;
                    return true;
                }
            }
            // The two-stroke update below cannot account for every removed stroke
            // in a range. Refresh just the owning drawing, even after a frame change.
            if (leaf is JoinStrokeCommand range && range.RangeTarget is Stroke survivor)
            {
                var owner = survivor.Canvas == App.Scene.SelectionCanvas ? survivor.m_PreviousCanvas : survivor.Canvas;
                if (m_Drawings.TryGet(owner, out var joinedDrawing))
                {
                    MarkDrawingContentChanged(joinedDrawing);
                    return true;
                }
            }
            // Snip and Join change membership and rewrite the surviving stroke together.
            // Re-read both in timeline order on Undo/Redo. Other drawings and linked groups
            // still use the existing verification and Canvas fallback.
            if (m_ImmTrackedIndex.HasValue && leaf?.ChildrenCount == 0 &&
                (leaf is SnipStrokeCommand || leaf is JoinStrokeCommand))
            {
                var (modified, other) = leaf is SnipStrokeCommand snip
                    ? snip.UnlinkedTargets : ((JoinStrokeCommand)leaf).UnlinkedTargets;
                if (modified?.Canvas != null && other?.Canvas == modified.Canvas && modified != other &&
                    m_Drawings.TryGet(modified.Canvas, out var spliceOwner) &&
                    m_ImmSourceDrawingIds.Contains(spliceOwner.Id))
                {
                    MarkStrokeMembershipChanged(spliceOwner, other, modified);
                    return true;
                }
            }
            if (m_ImmTrackedIndex.HasValue && leaf is DeleteStrokeCommand delete && leaf.ChildrenCount == 0 &&
                delete.m_TargetStroke?.Canvas != null && m_Drawings.TryGet(delete.m_TargetStroke.Canvas, out var erasedOwner))
            {
                MarkStrokeMembershipChanged(erasedOwner, delete.m_TargetStroke);
                return true;
            }
            if (m_ImmTrackedIndex.HasValue && GetPaintTargets(leaf, group, out bool changesGeometry) is { Count: > 0 } targets)
            {
                var canvas = targets[0].Canvas;
                bool selected = canvas == App.Scene.SelectionCanvas;
                var ownerCanvas = selected ? targets[0].m_PreviousCanvas : canvas;
                if (m_Drawings.TryGet(ownerCanvas, out var owner) &&
                    targets.All(stroke => stroke.Canvas == canvas && (!selected || stroke.m_PreviousCanvas == ownerCanvas)))
                {
                    MarkRepainted(owner, targets, selected, changesGeometry);
                    return true;
                }

                // A compound command can reference several owners. The interactive
                // Repaint tool still only queries the active canvas.
                var owners = new HashSet<FrameDrawing>();
                foreach (var stroke in targets)
                {
                    var source = stroke.Canvas == App.Scene.SelectionCanvas ? stroke.m_PreviousCanvas : stroke.Canvas;
                    if (m_Drawings.TryGet(source, out var target)) owners.Add(target);
                }
                if (owners.Count > 0)
                {
                    foreach (var target in owners) MarkDrawingContentChanged(target);
                    return true;
                }
            }
            if (command?.NeedsSave == true &&
                m_Drawings.TryGet(m_AuthoringDrawingId, out FrameDrawing drawing))
            {
                MarkDrawingContentChanged(drawing);
            }
            return false;
        }

        private static IReadOnlyList<Stroke> GetPaintTargets(BaseCommand leaf, IReadOnlyList<BaseCommand> group,
            out bool changesGeometry)
        {
            changesGeometry = false;
            if (leaf is RepaintStrokeCommand repaint && !repaint.HasChildren)
            {
                changesGeometry = repaint.ChangesBrushOrSize();
                return repaint.TargetStrokes;
            }

            // Repaint Selected uses one command. The tool batches a command per stroke.
            // Jitter and linked copies can add other commands, so reject mixed groups.
            if (group?[0] is RepaintStrokeCommand)
            {
                var strokes = new List<Stroke>(group.Count);
                foreach (var child in group)
                {
                    if (child is not RepaintStrokeCommand edit || edit.HasChildren) return null;
                    changesGeometry |= edit.ChangesBrushOrSize();
                    strokes.AddRange(edit.TargetStrokes);
                }
                return strokes;
            }

            // Tint records one command per touched stroke when the drag ends. Only use the
            // color path when that accounts for every edit, including any linked copies.
            if ((group?[0] ?? leaf) is not ModifyStrokePointColorsCommand first) return null;
            if (group == null)
                return first.HasChildren || SymmetryPeerEditing.IsLinked(first.TargetStroke)
                    ? null : new[] { first.TargetStroke };

            var targets = new Stroke[group.Count];
            for (int i = 0; i < group.Count; ++i)
            {
                if (group[i] is not ModifyStrokePointColorsCommand tint || tint.HasChildren ||
                    SymmetryPeerEditing.IsLinked(tint.TargetStroke)) return null;
                targets[i] = tint.TargetStroke;
            }
            return targets;
        }

        private void InvalidateDrawingOccupancy()
        {
            m_DrawingOccupancy.Clear();
        }

        public void NotifyDrawingContentChanged(CanvasScript canvas) => NotifyDrawingContentChanged(canvas, null);

        private void NotifyDrawingContentChanged(CanvasScript canvas, Stroke addedStroke, Stroke transferred = null)
        {
            if (canvas == null) return;
            m_DrawingOccupancy.Remove(canvas);
            if (m_Drawings.TryGet(canvas, out FrameDrawing drawing))
            {
                if (addedStroke != null)
                {
                    long before = drawing.ContentRevision;
                    MarkStrokeMembershipChanged(drawing, addedStroke);
                    // Creation of each fragment is part of the same crop. Never bridge an
                    // intervening edit, even if the next addition belongs to this crop.
                    if (m_ImmCrops != null && m_ImmCrops.TryGetValue(drawing, out var crop) &&
                        crop.After == before && crop.Strokes.Contains(addedStroke))
                        crop.After = drawing.ContentRevision;
                }
                else if (transferred != null && m_ImmSourceDrawingIds.Contains(drawing.Id))
                {
                    var changes = MarkStrokeChange(drawing,
                        m_ImmPaintEdit?.Masked.Contains(transferred) == true);
                    changes.Strokes.Add(transferred);
                    changes.HasTransfers = true;
                }
                else MarkDrawingContentChanged(drawing);
                if (App.Scene != null && App.Scene.ActiveCanvas == canvas)
                {
                    BindAuthoringCanvas(canvas);
                }
            }
        }

        internal void NotifyStrokeCrop(Dictionary<Stroke, List<Stroke>> replacements, bool independent)
        {
            if (!m_ImmTrackedIndex.HasValue) return;
            foreach (var group in replacements.GroupBy(entry => entry.Key.Canvas))
            {
                if (group.Key == null || !m_Drawings.TryGet(group.Key, out var drawing)) continue;
                m_DrawingOccupancy.Remove(group.Key);
                long before = drawing.ContentRevision;
                MarkDrawingContentChanged(drawing);
                if (!independent || !m_ImmSourceDrawingIds.Contains(drawing.Id) ||
                    group.Any(entry => entry.Key.SymmetryPeerGroup != null ||
                        entry.Value.Any(part => part.Canvas != group.Key || part.SymmetryPeerGroup != null)))
                    continue;

                m_ImmCrops ??= new Dictionary<FrameDrawing, ImmAnimationTrackSnapshot.StrokeChanges>();
                if (!m_ImmCrops.TryGetValue(drawing, out var crop) || crop.After != before)
                    m_ImmCrops[drawing] = crop = new ImmAnimationTrackSnapshot.StrokeChanges(drawing, before);
                foreach (var entry in group)
                {
                    crop.Strokes.Add(entry.Key);
                    crop.Strokes.UnionWith(entry.Value);
                }
                crop.After = drawing.ContentRevision;
            }
        }

        private bool TryMarkReshapedStrokes(ModifyStrokePointsCommand first, IReadOnlyList<BaseCommand> group)
        {
            var canvas = first.TargetStroke?.Canvas;
            if (canvas == null || !m_Drawings.TryGet(canvas, out var drawing) ||
                !m_ImmSourceDrawingIds.Contains(drawing.Id)) return false;

            // A linked peer or another command can change strokes that aren't named here.
            // Validate the entire gesture before recording a single revision for the drawing.
            if (group == null)
            {
                if (first.HasChildren || SymmetryPeerEditing.IsLinked(first.TargetStroke)) return false;
                MarkReshaped(drawing, first.TargetStroke.IsDeferredPaint).Strokes.Add(first.TargetStroke);
                return true;
            }
            bool deferred = true;
            foreach (var child in group)
            {
                if (child is not ModifyStrokePointsCommand edit || edit.HasChildren ||
                    edit.TargetStroke?.Canvas != canvas || SymmetryPeerEditing.IsLinked(edit.TargetStroke))
                    return false;
                deferred &= edit.TargetStroke.IsDeferredPaint;
            }
            var changes = MarkReshaped(drawing, deferred);
            foreach (ModifyStrokePointsCommand edit in group) changes.Strokes.Add(edit.TargetStroke);
            return true;
        }

        private ImmAnimationTrackSnapshot.StrokeChanges MarkReshaped(FrameDrawing drawing, bool deferred)
        {
            deferred &= m_ImmPaintEdit?.Drawing == drawing && !m_ImmPaintEdit.HasReturnedPaint &&
                !SelectionReferencesCanvas(drawing.Canvas);
            if (deferred) m_ImmPaintEdit.Reproject = true;
            return MarkStrokeChange(drawing, deferredEdit: deferred);
        }

        // Grab can keep moving captured points after the tip leaves the stroke. Collect
        // changes at command application, then publish the whole batch in RefreshEditedPaint.
        internal void PreviewDeferredReshape(Stroke stroke)
        {
            var edit = m_ImmPaintEdit;
            if (edit == null || edit.Invalid || !stroke.IsDeferredPaint || stroke.Canvas != edit.Drawing.Canvas)
                return;
            // Each tool update can move several strokes before the next projection.
            var changes = m_ImmStrokeChanges;
            if (!edit.Reproject || changes?.Drawing != edit.Drawing || !changes.OnlyDeferredEdits ||
                changes.After != edit.Drawing.ContentRevision)
                changes = MarkReshaped(edit.Drawing, true);
            changes.Strokes.Add(stroke);
        }

        private ImmAnimationTrackSnapshot.StrokeChanges MarkStrokeChange(FrameDrawing drawing,
            bool preserveEdit = false, bool deferredEdit = false)
        {
            long before = drawing.ContentRevision;
            MarkDrawingContentChanged(drawing, preserveEdit || deferredEdit);
            if (m_ImmStrokeChanges?.Drawing != drawing || m_ImmStrokeChanges.After != before)
            {
                m_ImmStrokeChanges = new ImmAnimationTrackSnapshot.StrokeChanges(drawing, before)
                {
                    OnlyDeferredEdits = deferredEdit
                };
            }
            else
            {
                // A transfer or materialized edit requires a fresh membership check.
                m_ImmStrokeChanges.OnlyDeferredEdits &= deferredEdit;
            }
            m_ImmStrokeChanges.After = drawing.ContentRevision;
            return m_ImmStrokeChanges;
        }

        internal bool IsEditingDeferredPaint(CanvasScript canvas) =>
            m_ImmPaintEdit != null && m_ImmPaintEdit.Drawing.Canvas == canvas;

        internal bool CanScanDeferredPaint(CanvasScript canvas, bool altSelect)
        {
            var edit = m_ImmPaintEdit;
            if (edit == null || edit.Drawing.Canvas != canvas) return false;
            if (!altSelect && CanContinueImmPaint(edit) && !edit.HasReturnedPaint &&
                !SelectionReferencesCanvas(canvas))
                return ImmFramePresented && edit.Masked.Count == 0;
            FinishImmPaintEdit();
            return false;
        }

        internal void PreviewDeferredTint(IReadOnlyList<Stroke> changed)
        {
            // Tint applies samples immediately but records one undo group on release.
            // Publish each changed sample so the artist can see the colour build up.
            var edit = m_ImmPaintEdit;
            if (edit == null || edit.Invalid || changed.Count == 0 ||
                !changed.All(s => s.Canvas == edit.Drawing.Canvas && s.IsDeferredPaint)) return;
            MarkRepainted(edit.Drawing, changed, selected: false, changesGeometry: false);
        }

        private void MarkRepainted(FrameDrawing owner, IReadOnlyList<Stroke> targets, bool selected,
            bool changesGeometry)
        {
            long before = owner.ContentRevision;
            var edit = m_ImmPaintEdit;
            bool deferred = edit != null && edit.Drawing == owner && !selected && !edit.HasReturnedPaint &&
                targets.All(stroke => stroke.IsDeferredPaint) && !SelectionReferencesCanvas(owner.Canvas);
            if (deferred) edit.Reproject = true;
            if (changesGeometry && m_ImmSourceDrawingIds.Contains(owner.Id))
            {
                // Reproject changed widths and sections, including on undo/redo. An open
                // drawing keeps its untouched paint in IMM until the replacement is ready.
                MarkStrokeChange(owner, deferredEdit: deferred).Strokes.UnionWith(targets);
                return;
            }
            MarkDrawingContentChanged(owner, preserveEdit: deferred);
            if (m_ImmSourceDrawingIds.Contains(owner.Id))
                m_ImmRecolor = m_ImmRecolor.Advance(targets, owner.Id, before, owner.ContentRevision, selected);
        }

        private void MarkDrawingContentChanged(FrameDrawing drawing) =>
            MarkDrawingContentChanged(drawing, false);

        private void MarkDrawingContentChanged(FrameDrawing drawing, bool preserveEdit)
        {
            if (m_ImmPaintEdit != null && !preserveEdit && m_ImmSourceDrawingIds.Contains(drawing.Id))
                m_ImmPaintEdit.Invalid = true;
            drawing.MarkContentChanged();
            m_ProxyCompatibility.Remove(drawing.Id);
            if (m_ImmSourceDrawingIds.Contains(drawing.Id)) m_ImmDrawingDirty = true;
        }

        private void MarkStrokeMembershipChanged(FrameDrawing drawing, Stroke stroke, Stroke modified = null)
        {
            long before = drawing.ContentRevision;
            var edit = m_ImmPaintEdit;
            bool append = modified == null && edit?.Drawing == drawing && edit.Pending?.Contains(stroke) == true;
            if (append) edit.Reproject = true;
            MarkDrawingContentChanged(drawing, preserveEdit: append);
            if (m_ImmSourceDrawingIds.Contains(drawing.Id))
                m_ImmStrokeMembership = m_ImmStrokeMembership.Advance(
                    stroke, drawing.Id, before, drawing.ContentRevision, modified);
        }

        public void NotifyCanvasWillBeDestroyed(CanvasScript canvas)
        {
            if (canvas != null)
            {
                m_DeferredCanvases.Remove(canvas);
                m_CanvasesBeingDestroyed.Add(canvas);
                m_AnimatedCanvasPoses.Remove(canvas);
            }
        }

        public void NotifyStrokeAdded(Stroke stroke)
        {
            if (stroke?.Canvas == null) return;
            EnsureDrawingContentIndex();
            AddIndexedContent(m_CanvasStrokes, stroke.Canvas, stroke);
            NotifyDrawingContentChanged(stroke.Canvas, stroke);
        }

        public void NotifyStrokeRemoved(Stroke stroke)
        {
            if (stroke?.Canvas == null) return;
            CanvasScript canvas = stroke.Canvas;
            EnsureDrawingContentIndex();
            RemoveIndexedContent(m_CanvasStrokes, canvas, stroke);
            NotifyDrawingContentChanged(canvas);
            TryDemoteDrawingCanvas(canvas);
        }

        public void NotifyStrokeCanvasChanged(
            Stroke stroke, CanvasScript previousCanvas, CanvasScript nextCanvas)
        {
            if (stroke == null || previousCanvas == nextCanvas) return;
            EnsureDrawingContentIndex();
            if (previousCanvas != null)
            {
                RemoveIndexedContent(m_CanvasStrokes, previousCanvas, stroke);
                NotifyDrawingContentChanged(previousCanvas, null, stroke);
            }
            if (nextCanvas != null)
            {
                AddIndexedContent(m_CanvasStrokes, nextCanvas, stroke);
                if (m_ImmPaintEdit != null && nextCanvas == m_ImmPaintEdit.Drawing.Canvas &&
                    m_ImmPaintEdit.Masked.Contains(stroke))
                    m_ImmPaintEdit.HasReturnedPaint = true;
                NotifyDrawingContentChanged(nextCanvas, null, stroke);
            }
        }

        public void NotifyWidgetAdded(GrabWidget widget)
        {
            // CameraPathWidget registers from Awake before its caller has parented it to a
            // Canvas. Exclude camera paths before querying GrabWidget.Canvas, whose getter
            // requires a parent transform.
            if (widget == null || widget is CameraPathWidget || widget.transform.parent == null) return;
            CanvasScript canvas = widget.Canvas;
            if (canvas == null) return;
            EnsureDrawingContentIndex();
            AddIndexedContent(m_CanvasWidgets, canvas, widget);
            NotifyDrawingContentChanged(canvas);
        }

        internal bool TryGetMediaDrawing(Media2dWidget widget, out FrameDrawing drawing)
        {
            drawing = null;
            if (widget == null || widget.transform.parent == null) return false;
            var canvas = widget.Canvas;
            return canvas != null && m_Drawings.TryGet(canvas, out drawing);
        }

        internal void NotifyImmMediaChanged(Media2dWidget widget, bool continuous)
        {
            // Media settings do not change paint geometry. Recheck rejected tracks too,
            // since restoring a compatible setting can bring the track back into IMM.
            if (!ImmPlaybackEnabled || !TryGetMediaDrawing(widget, out var drawing) ||
                !m_ImmSourceDrawingIds.Contains(drawing.Id)) return;

            m_ImmHasWidgetCandidates = true;
            if (!GetChanging()) return; // The editable canvas is visible. Resume rechecks it.
            if (continuous) m_ImmMediaChanges.Add(widget);
            else m_ImmDrawingDirty = true;
        }

        private void FlushImmMediaChanges()
        {
            // A move command can set size, position and rotation separately. Project the
            // final widget state once, before the native tick or LateUpdate handoff.
            if (m_ImmMediaChanges.Count == 0) return;
            foreach (var widget in m_ImmMediaChanges)
            {
                if (!TryGetMediaDrawing(widget, out var drawing) ||
                    !m_ImmSourceDrawingIds.Contains(drawing.Id)) continue;
                bool pending = m_ImmMediaEdits.ContainsKey(drawing.Id);
                if (!pending && TryUpdateImmMedia(drawing, widget)) continue;
                // Unsupported edits (including gain changes) stay on the canvas until
                // the gesture settles. A failed native write also comes through here.
                m_ImmMediaEdits[drawing.Id] = Time.unscaledTimeAsDouble + Media2dWidget.EditSettleSeconds;
                if (!pending) m_ImmDrawingDirty = true;
            }
            m_ImmMediaChanges.Clear();
        }

        private bool TryUpdateImmMedia(FrameDrawing drawing, Media2dWidget widget)
        {
            if (m_ImmPlayer == null || m_ImmStructureDirty || m_SparseTimelineDirty ||
                !m_SparseTimeline.TryGetDrawingLocation(drawing.Id, out (int, int) location) ||
                !m_ImmSnapshots.TryGetValue(m_SparseTimeline.Tracks[location.Item1].Id, out var snapshot))
                return false;
            int index = Array.IndexOf(m_ImmLayers, snapshot.Layer);
            if (index < 0 || !snapshot.TryUpdateMedia(m_ImmPlayer, drawing, widget)) return false;
            m_ImmLayers[index] = snapshot.Layer;
            return true;
        }

        private void FinishImmMediaEdits()
        {
            if (m_ImmMediaEdits.Count == 0) return;
            // Each drawing settles independently. Holding a speaker on one track must
            // not keep a second track on its canvas after its slider has been released.
            List<AnimationDrawingId> finished = null;
            bool preview = GetChanging();
            double now = Time.unscaledTimeAsDouble;
            foreach (var edit in m_ImmMediaEdits)
            {
                if (preview && (now < edit.Value || HasGrabbedMedia(edit.Key))) continue;
                (finished ??= new List<AnimationDrawingId>()).Add(edit.Key);
            }
            if (finished == null) return;
            foreach (var id in finished) m_ImmMediaEdits.Remove(id);
            m_ImmDrawingDirty = true;
        }

        private bool HasGrabbedMedia(AnimationDrawingId id)
        {
            if (!m_Drawings.TryGet(id, out var drawing) || drawing.Canvas == null ||
                !m_CanvasWidgets.TryGetValue(drawing.Canvas, out var widgets)) return false;
            foreach (var widget in widgets)
                if (widget != null && widget is Media2dWidget media &&
                    media.isActiveAndEnabled && media.IsMediaGrabbed) return true;
            return false;
        }

        public void NotifyWidgetRemoved(GrabWidget widget)
        {
            if (widget == null || widget is CameraPathWidget || widget.transform.parent == null) return;
            CanvasScript canvas = widget.Canvas;
            if (canvas == null) return;
            EnsureDrawingContentIndex();
            RemoveIndexedContent(m_CanvasWidgets, canvas, widget);
            NotifyDrawingContentChanged(canvas);
            TryDemoteDrawingCanvas(canvas);
        }

        public void NotifyWidgetCanvasChanged(
            GrabWidget widget, CanvasScript previousCanvas, CanvasScript nextCanvas)
        {
            if (widget == null || widget is CameraPathWidget || widget.transform.parent == null) return;
            EnsureDrawingContentIndex();
            if (previousCanvas != null)
            {
                RemoveIndexedContent(m_CanvasWidgets, previousCanvas, widget);
                NotifyDrawingContentChanged(previousCanvas);
            }
            if (nextCanvas != null)
            {
                AddIndexedContent(m_CanvasWidgets, nextCanvas, widget);
                NotifyDrawingContentChanged(nextCanvas);
            }
        }

        private static void AddIndexedContent<T>(
            Dictionary<CanvasScript, HashSet<T>> index, CanvasScript canvas, T content)
        {
            if (!index.TryGetValue(canvas, out HashSet<T> contents))
            {
                contents = new HashSet<T>();
                index.Add(canvas, contents);
            }
            contents.Add(content);
        }

        private static void RemoveIndexedContent<T>(
            Dictionary<CanvasScript, HashSet<T>> index, CanvasScript canvas, T content)
        {
            if (!index.TryGetValue(canvas, out HashSet<T> contents)) return;
            contents.Remove(content);
            if (contents.Count == 0) index.Remove(canvas);
        }

        private void EnsureDrawingContentIndex()
        {
            if (m_ContentIndexInitialized) return;
            m_CanvasStrokes.Clear();
            m_CanvasWidgets.Clear();
            if (SketchMemoryScript.m_Instance != null)
            {
                AnimationPerformanceStats.RecordGlobalStrokeScan();
                foreach (Stroke stroke in SketchMemoryScript.m_Instance.GetMemoryList)
                {
                    if (stroke.Canvas != null)
                    {
                        AddIndexedContent(m_CanvasStrokes, stroke.Canvas, stroke);
                    }
                }
            }
            if (Timeline != null)
            {
                foreach (CanvasScript canvas in Timeline
                    .SelectMany(track => track.Frames.SpanFrames)
                    .Select(frame => frame.Canvas)
                    .Where(canvas => canvas != null)
                    .Distinct())
                {
                    foreach (GrabWidget widget in canvas.GetComponentsInChildren<GrabWidget>(true))
                    {
                        if (widget is CameraPathWidget) continue;
                        AddIndexedContent(m_CanvasWidgets, canvas, widget);
                    }
                }
            }
            m_ContentIndexInitialized = true;
        }

        private void InvalidateTimelineStructure()
        {
            m_SparseTimelineDirty = true;
            InvalidateDrawingOccupancy();
        }

        private void InvalidateTimelineProjection()
        {
            InvalidateDrawingOccupancy();
        }

        private AnimationDrawingId GetOrCreateDrawingId(CanvasScript canvas)
        {
            if (canvas == null || m_EmptyCanvases.Contains(canvas)) return AnimationDrawingId.Empty;
            return m_Drawings.GetOrCreate(
                canvas, () => new AnimationDrawingId(m_NextDrawingId++)).Id;
        }

        private void EnsureSparseTimeline()
        {
            if (!m_SparseTimelineDirty) return;

            if (Timeline != null)
            {
                for (int trackIndex = 0; trackIndex < Timeline.Count; trackIndex++)
                {
                    Track track = Timeline[trackIndex];
                    if (track.Id != 0) continue;
                    track.Id = m_NextTrackId++;
                    Timeline[trackIndex] = track;
                }
            }
            RebuildEmptyCanvasRegistry();
            var trackIds = new List<int>();
            var trackVisibility = new List<bool>();
            var trackDeletion = new List<bool>();
            var modelFrames = new List<IReadOnlyList<AnimationTimelineModel.FrameValue>>();
            if (Timeline != null)
            {
                for (int trackIndex = 0; trackIndex < Timeline.Count; trackIndex++)
                {
                    Track track = Timeline[trackIndex];
                    trackIds.Add(track.Id);
                    trackVisibility.Add(track.Visible);
                    trackDeletion.Add(track.Deleted);
                    modelFrames.Add(track.Frames.Select(frame =>
                        new AnimationTimelineModel.FrameValue(
                            frame.Canvas == null ? frame.DrawingId : GetOrCreateDrawingId(frame.Canvas),
                            frame.Deleted, frame.FrameExists,
                            frame.AnimatedPath, frame.SpanIdentity)).ToList());
                }
            }

            m_SparseTimeline.Rebuild(trackIds, trackVisibility, trackDeletion, modelFrames);
            TimelineRevision++;
            m_CachedTimelineLength = m_SparseTimeline.Length;
            m_SparseTimelineDirty = false;
            InvalidateImmStructure();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (m_ValidateSparseTimeline) ValidateSparseTimelineProjection();
#endif
        }

        private AnimationTimelineModel.FrameValue NewEmptyFrameValue()
        {
            return new AnimationTimelineModel.FrameValue(
                AnimationDrawingId.Empty, spanIdentity: m_NextEmptySpanId++);
        }

        private AnimationTimelineModel.FrameValue NewDrawingFrameValue(CanvasScript canvas)
        {
            return new AnimationTimelineModel.FrameValue(GetOrCreateDrawingId(canvas));
        }

        private void ApplySparseTimelineEdit(
            Action<List<AnimationTimelineModel.EditableTrack>> edit)
        {
            Profiler.BeginSample("OB_ANIM_SCALE.SparseEditAndProjection");
            EnsureSparseTimeline();
            m_SparseTimeline.ApplyEdit(edit);
            RebuildFrameCoordinateAdapter();
            Profiler.EndSample();
        }

        private static void TransformSparseRange(
            AnimationTimelineModel.SparseFrameList frames, int startFrame, int duration,
            Func<AnimationTimelineModel.FrameValue, AnimationTimelineModel.FrameValue> transform)
        {
            int endFrame = startFrame + duration;
            foreach (AnimationTimelineModel.Span span in frames.Spans.ToList())
            {
                int replaceStart = Math.Max(startFrame, span.StartFrame);
                int replaceEnd = Math.Min(endFrame, span.EndFrameExclusive);
                if (replaceStart >= replaceEnd) continue;
                frames.ReplaceRange(
                    replaceStart, replaceEnd - replaceStart, transform(span.Value));
            }
        }

        private bool IsSparseFrameFilled(AnimationTimelineModel.FrameValue value)
        {
            if (value.PathToken != null) return true;
            return m_Drawings.TryGet(value.DrawingId, out var drawing) &&
                (drawing.HasUnmaterializedContent || GetFrameFilledWithoutStats(drawing.Canvas));
        }

        private int GetSparseTimelineContentLength(
            List<AnimationTimelineModel.EditableTrack> tracks)
        {
            return AnimationTimelineOperations.GetContentLength(tracks, IsSparseFrameFilled);
        }

        private void PadSparseTracks(
            List<AnimationTimelineModel.EditableTrack> tracks, int length)
        {
            AnimationTimelineOperations.PadTracks(tracks, length, NewEmptyFrameValue);
        }

        private void RebuildFrameCoordinateAdapter(bool bindingNativePaint = false)
        {
            TimelineRevision++;
            m_CachedTimelineLength = m_SparseTimeline.Length;
            m_SparseTimelineDirty = false;

            // SketchMemory checks for content every frame. Count stored paint while
            // projecting the live exposures, excluding drawings owned only by Undo.
            HasStoredPaint = false;
            List<Track> previousTimeline = Timeline;
            var previousEmptyCanvases = new HashSet<CanvasScript>(m_EmptyCanvases);
            Timeline = new List<Track>(m_SparseTimeline.Tracks.Count);
            for (int trackIndex = 0; trackIndex < m_SparseTimeline.Tracks.Count; trackIndex++)
            {
                AnimationTimelineModel.Track sparseTrack = m_SparseTimeline.Tracks[trackIndex];
                Timeline.Add(new Track
                {
                    Id = sparseTrack.Id,
                    Frames = new FrameProjection(),
                    Visible = sparseTrack.Visible,
                    Deleted = sparseTrack.Deleted,
                });

                m_TrackNames.TryGetValue(sparseTrack.Id, out string name);
                foreach (AnimationTimelineModel.Span span in sparseTrack.Spans)
                {
                    m_Drawings.TryGet(span.Value.DrawingId, out var drawing);
                    drawing?.ApplyTrackName(name);
                    if (!HasStoredPaint && !sparseTrack.Deleted && drawing?.HasUnmaterializedContent == true)
                        HasStoredPaint = true;
                    CanvasScript canvas = drawing?.Canvas;
                    if (span.Value.DrawingId.IsEmpty)
                    {
                        CanvasScript preferredCanvas = null;
                        if (!m_ShareEmptyCanvases && previousTimeline != null)
                        {
                            int previousTrackIndex = previousTimeline.FindIndex(
                                track => track.Id == sparseTrack.Id);
                            if (previousTrackIndex < 0 && span.StartFrame == 0)
                            {
                                // AddLayerNow already allocated the first canvas. The
                                // importer and layer commands keep that exact reference.
                                m_EmptyCanvasByTrackId.TryGetValue(sparseTrack.Id, out preferredCanvas);
                            }
                            else if (previousTrackIndex >= 0 &&
                                span.StartFrame < previousTimeline[previousTrackIndex].Frames.Count)
                            {
                                CanvasScript candidate = previousTimeline[previousTrackIndex]
                                    .Frames[span.StartFrame].Canvas;
                                if (candidate != null && previousEmptyCanvases.Contains(candidate))
                                {
                                    preferredCanvas = candidate;
                                }
                            }
                        }
                        canvas = GetOrCreateEmptyCanvas(trackIndex, preferredCanvas);
                    }
                    Timeline[trackIndex].Frames.AddSpan(span.Duration, new Frame
                    {
                        Visible = sparseTrack.Visible,
                        Deleted = span.Value.Deleted,
                        FrameExists = span.Value.FrameExists,
                        Canvas = canvas,
                        DrawingId = span.Value.DrawingId,
                        AnimatedPath = span.Value.PathToken as CameraPathWidget,
                        SpanIdentity = span.Value.SpanIdentity,
                    });
                }
            }

            RebuildEmptyCanvasRegistry();
            foreach (CanvasScript unusedCanvas in previousEmptyCanvases.Where(
                canvas => canvas != null && !m_EmptyCanvases.Contains(canvas)))
            {
                DestroyTimelineCanvas(unusedCanvas);
            }
            InvalidateTimelineProjection();
            // Binding the active native drawing only adds a canvas and pose.
            // Its exposure table and projected stroke identities are unchanged.
            if (!bindingNativePaint) InvalidateImmStructure();
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            if (m_ValidateSparseTimeline) ValidateSparseTimelineProjection();
#endif
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        [ContextMenu("Validate Sparse Animation Timeline")]
        private void ValidateSparseTimeline()
        {
            EnsureSparseTimeline();
            ValidateSparseTimelineProjection();
        }

        private void ValidateSparseTimelineProjection()
        {
            if (Timeline == null || m_SparseTimeline.Tracks.Count != Timeline.Count)
            {
                Debug.LogError(
                    $"{AnimationPerformanceStats.LogPrefix} sparseMismatch=trackCount");
                return;
            }

            var expectedDrawingLocations = new Dictionary<AnimationDrawingId, (int, int)>();
            for (int trackIndex = 0; trackIndex < Timeline.Count; trackIndex++)
            {
                Track denseTrack = Timeline[trackIndex];
                AnimationTimelineModel.Track sparseTrack = m_SparseTimeline.Tracks[trackIndex];
                if (sparseTrack.Id != denseTrack.Id || sparseTrack.Visible != denseTrack.Visible ||
                    sparseTrack.Deleted != denseTrack.Deleted ||
                    sparseTrack.Length != denseTrack.Frames.Count)
                {
                    Debug.LogError(
                        $"{AnimationPerformanceStats.LogPrefix} sparseMismatch=track track={trackIndex}");
                    return;
                }

                for (int frameIndex = 0; frameIndex < denseTrack.Frames.Count; frameIndex++)
                {
                    Frame denseFrame = denseTrack.Frames[frameIndex];
                    AnimationDrawingId drawingId;
                    if (denseFrame.EmptySpanId != 0)
                    {
                        if (denseFrame.Canvas == null ||
                            !m_EmptyCanvases.Contains(denseFrame.Canvas))
                        {
                            Debug.LogError(
                                $"{AnimationPerformanceStats.LogPrefix} sparseMismatch=emptyCanvasRegistry track={trackIndex} frame={frameIndex}");
                            return;
                        }
                        drawingId = AnimationDrawingId.Empty;
                    }
                    else if (!denseFrame.DrawingId.IsEmpty && denseFrame.Canvas == null &&
                        m_Drawings.TryGet(denseFrame.DrawingId, out var detached) &&
                        detached.UnmaterializedStrokes != null)
                    {
                        drawingId = detached.Id;
                    }
                    else if (denseFrame.Canvas == null ||
                        !m_Drawings.TryGetDrawingId(denseFrame.Canvas, out drawingId) ||
                        !m_Drawings.TryGetCanvas(drawingId, out CanvasScript indexedCanvas) ||
                        indexedCanvas != denseFrame.Canvas)
                    {
                        Debug.LogError(
                            $"{AnimationPerformanceStats.LogPrefix} sparseMismatch=drawingRegistry track={trackIndex} frame={frameIndex}");
                        return;
                    }
                    if (!drawingId.IsEmpty && !expectedDrawingLocations.ContainsKey(drawingId))
                    {
                        expectedDrawingLocations.Add(drawingId, (trackIndex, frameIndex));
                    }
                    var expected = new AnimationTimelineModel.FrameValue(
                        drawingId, denseFrame.Deleted,
                        denseFrame.FrameExists, denseFrame.AnimatedPath, denseFrame.SpanIdentity);
                    if (!sparseTrack.TryResolve(
                            frameIndex, out AnimationTimelineModel.Span sparseSpan) ||
                        !sparseSpan.Value.Equals(expected))
                    {
                        Debug.LogError(
                            $"{AnimationPerformanceStats.LogPrefix} sparseMismatch=frame track={trackIndex} frame={frameIndex}");
                        return;
                    }
                }
            }

            foreach (KeyValuePair<AnimationDrawingId, (int, int)> expected in
                expectedDrawingLocations)
            {
                if (!m_SparseTimeline.TryGetDrawingLocation(
                        expected.Key, out (int, int) indexedLocation) ||
                    indexedLocation != expected.Value)
                {
                    Debug.LogError(
                        $"{AnimationPerformanceStats.LogPrefix} sparseMismatch=drawingLocation drawing={expected.Key.Value}");
                    return;
                }
            }

            Debug.Log($"{AnimationPerformanceStats.LogPrefix} sparseValidation=passed");
            ValidateDrawingContentIndexes();
        }

        private void ValidateDrawingContentIndexes()
        {
            EnsureDrawingContentIndex();
            var expectedStrokes = new Dictionary<CanvasScript, HashSet<Stroke>>();
            if (SketchMemoryScript.m_Instance != null)
            {
                AnimationPerformanceStats.RecordGlobalStrokeScan();
                foreach (Stroke stroke in SketchMemoryScript.m_Instance.GetMemoryList)
                {
                    if (stroke.Canvas != null)
                    {
                        AddIndexedContent(expectedStrokes, stroke.Canvas, stroke);
                    }
                }
            }

            var expectedWidgets = new Dictionary<CanvasScript, HashSet<GrabWidget>>();
            if (Timeline != null)
            {
                var canvasesToValidate = new HashSet<CanvasScript>(Timeline
                    .SelectMany(track => track.Frames.SpanFrames)
                    .Select(frame => frame.Canvas)
                    .Where(canvas => canvas != null));
                canvasesToValidate.UnionWith(
                    m_Drawings.Canvases.Where(canvas => canvas != null));
                if (App.Scene?.SelectionCanvas != null)
                {
                    canvasesToValidate.Add(App.Scene.SelectionCanvas);
                }
                foreach (CanvasScript canvas in canvasesToValidate)
                {
                    foreach (GrabWidget widget in canvas.GetComponentsInChildren<GrabWidget>(true))
                    {
                        if (widget is CameraPathWidget) continue;
                        AddIndexedContent(expectedWidgets, canvas, widget);
                    }
                }
            }

            if (!ContentIndexesMatch(m_CanvasStrokes, expectedStrokes) ||
                !ContentIndexesMatch(m_CanvasWidgets, expectedWidgets))
            {
                Debug.LogError(
                    $"{AnimationPerformanceStats.LogPrefix} indexMismatch=drawingContent");
                return;
            }
            Debug.Log($"{AnimationPerformanceStats.LogPrefix} indexValidation=passed");
        }

        private static bool ContentIndexesMatch<T>(
            Dictionary<CanvasScript, HashSet<T>> actual,
            Dictionary<CanvasScript, HashSet<T>> expected)
        {
            return actual.Count == expected.Count && expected.All(pair =>
                actual.TryGetValue(pair.Key, out HashSet<T> contents) &&
                contents.SetEquals(pair.Value));
        }
#endif

        private void RebuildEmptyCanvasRegistry()
        {
            m_EmptyCanvasByTrackId.Clear();
            m_EmptyCanvasTrackIds.Clear();
            m_EmptyCanvases.Clear();
            if (Timeline == null) return;

            foreach (Track track in Timeline)
            {
                if (track.Frames == null) continue;
                foreach (Frame frame in track.Frames.SpanFrames)
                {
                    if (frame.EmptySpanId == 0 || frame.Canvas == null) continue;
                    m_EmptyCanvases.Add(frame.Canvas);
                    m_EmptyCanvasTrackIds[frame.Canvas] = track.Id;
                    if (!m_EmptyCanvasByTrackId.ContainsKey(track.Id))
                    {
                        m_EmptyCanvasByTrackId.Add(track.Id, frame.Canvas);
                    }
                }
            }
        }

        private CanvasScript GetCanvasForDrawing(AnimationDrawingId drawingId)
        {
            return m_Drawings.TryGetCanvas(drawingId, out CanvasScript canvas) ? canvas : null;
        }

        internal bool TryGetDrawingIdForStats(
            CanvasScript canvas, out AnimationDrawingId drawingId)
        {
            drawingId = default;
            return m_Drawings.TryGetDrawingId(canvas, out drawingId);
        }

        private void DestroyTimelineCanvas(CanvasScript canvas)
        {
            if (TryDetachTimelineCanvas(canvas, false)) App.Scene.DestroyCanvas(canvas);
        }

        private void DestroyTimelineCanvases(IEnumerable<CanvasScript> candidates, bool force = false)
        {
            var detached = new HashSet<CanvasScript>();
            foreach (var canvas in candidates)
            {
                if (!detached.Contains(canvas) && TryDetachTimelineCanvas(canvas, force))
                    detached.Add(canvas);
            }
            if (detached.Count > 0) App.Scene.DestroyCanvases(detached);
        }

        private bool TryDetachTimelineCanvas(CanvasScript canvas, bool force)
        {
            if (canvas == null || canvas == App.Scene.MainCanvas) return false;
            bool isDrawing = m_Drawings.TryGetDrawingId(
                canvas, out AnimationDrawingId drawingId);
            if (!force && !isDrawing && App.Scene != null && App.Scene.ActiveCanvas == canvas)
            {
                m_PendingEmptyCanvasDestruction.Add(canvas);
                return false;
            }
            m_PendingEmptyCanvasDestruction.Remove(canvas);
            if (isDrawing)
            {
                EnsureSparseTimeline();
                bool activeTimelineOwner = m_SparseTimeline.TryGetDrawingLocation(drawingId, out _);
                bool activeEditingOwner = App.Scene != null && App.Scene.ActiveCanvas == canvas;
                if (!force && (activeTimelineOwner || activeEditingOwner ||
                    m_DrawingReferences.IsRetained(drawingId)))
                {
                    m_PendingDrawingDestruction.Add(drawingId);
                    return false;
                }
                m_PendingDrawingDestruction.Remove(drawingId);
                m_PendingDrawingDemotion.Remove(drawingId);
                m_ProxyCompatibility.Remove(drawingId);
                if (m_AuthoringDrawingId == drawingId) CommitAuthoringDrawing();
                m_Drawings.Remove(drawingId);
            }
            m_EmptyCanvases.Remove(canvas);
            m_EmptyCanvasTrackIds.Remove(canvas);
            m_CanvasStrokes.Remove(canvas);
            m_CanvasWidgets.Remove(canvas);
            m_DrawingOccupancy.Remove(canvas);
            foreach (int trackId in m_EmptyCanvasByTrackId
                .Where(pair => pair.Value == canvas)
                .Select(pair => pair.Key)
                .ToList())
            {
                m_EmptyCanvasByTrackId.Remove(trackId);
            }

            return true;
        }

        private CanvasScript GetOrCreateEmptyCanvas(int trackIndex, CanvasScript preferredCanvas = null)
        {
            if (trackIndex < 0) return preferredCanvas;
            int trackId;
            if (trackIndex < m_SparseTimeline.Tracks.Count)
            {
                trackId = m_SparseTimeline.Tracks[trackIndex].Id;
            }
            else if (Timeline != null && trackIndex < Timeline.Count)
            {
                trackId = Timeline[trackIndex].Id;
            }
            else
            {
                return preferredCanvas;
            }
            if (!m_ShareEmptyCanvases)
            {
                CanvasScript distinctCanvas = preferredCanvas != null
                    ? preferredCanvas
                    : App.Scene.AddCanvas();
                if (preferredCanvas == null && m_TrackNames.TryGetValue(trackId, out var name))
                    distinctCanvas.gameObject.name = name;
                m_EmptyCanvases.Add(distinctCanvas);
                m_EmptyCanvasTrackIds[distinctCanvas] = trackId;
                if (!m_EmptyCanvasByTrackId.ContainsKey(trackId))
                {
                    m_EmptyCanvasByTrackId.Add(trackId, distinctCanvas);
                }
                return distinctCanvas;
            }
            if (m_EmptyCanvasByTrackId.TryGetValue(trackId, out CanvasScript canvas) && canvas != null)
            {
                return canvas;
            }

            bool createdCanvas = preferredCanvas == null;
            canvas = preferredCanvas != null ? preferredCanvas : App.Scene.AddCanvas();
            m_EmptyCanvasByTrackId[trackId] = canvas;
            m_EmptyCanvases.Add(canvas);
            m_EmptyCanvasTrackIds[canvas] = trackId;
            if (createdCanvas)
            {
                canvas.gameObject.name = m_TrackNames.TryGetValue(trackId, out var label)
                    ? label : $"Animation Empty Track {trackId}";
            }
            return canvas;
        }

        internal sealed class DrawingAttachment : IDisposable
        {
            private readonly AnimationUI_Manager m_Manager;
            private readonly int m_TrackId;
            private readonly AnimationTimelineModel.Span m_Empty;
            private readonly AnimationTimelineModel.FrameValue m_Filled;
            private readonly CanvasScript m_Canvas;
            private bool m_Attached;

            internal DrawingAttachment(AnimationUI_Manager manager, int trackId,
                AnimationTimelineModel.Span empty, CanvasScript canvas, AnimationDrawingId drawingId)
            {
                m_Manager = manager;
                m_TrackId = trackId;
                m_Empty = empty;
                m_Canvas = canvas;
                m_Filled = empty.Value.WithDrawing(drawingId);
                manager.m_DrawingReferences.Retain(drawingId);
            }

            internal int ValidateBinding(bool attaching)
            {
                var expected = attaching ? m_Empty.Value : m_Filled;
                if (!m_Manager.m_SparseTimeline.TryGetTrackIndex(m_TrackId, out int track) ||
                    !m_Manager.m_SparseTimeline.TryResolve(track, m_Empty.StartFrame, out var actual) ||
                    actual.StartFrame != m_Empty.StartFrame || actual.Duration != m_Empty.Duration ||
                    !actual.Value.Equals(expected))
                {
                    throw new DrawingBindingException(
                        $"[OB_DRAWING_ATTACHMENT] Track {m_TrackId}, exposure {m_Empty.Value.SpanIdentity} at {m_Empty.StartFrame}, drawing {m_Filled.DrawingId}: unexpected binding during replay");
                }
                return track;
            }

            internal void SetAttached(bool attached)
            {
                if (attached == m_Attached) return;
                int track = ValidateBinding(attached);
                int playhead = m_Manager.FrameOn;
                bool onTrack = m_Manager.IsTimelineLocationValid(track, playhead);
                var previousCanvas = onTrack ? m_Manager.Timeline[track].Frames[playhead].Canvas : null;
                bool activeTrack = previousCanvas != null && previousCanvas == App.Scene.ActiveCanvas;
                m_Manager.ApplySparseTimelineEdit(tracks => tracks[track].Frames.ReplaceRange(
                    m_Empty.StartFrame, m_Empty.Duration, attached ? m_Filled : m_Empty.Value));
                m_Attached = attached;
                var currentCanvas = onTrack ? m_Manager.Timeline[track].Frames[playhead].Canvas : null;
                if (!attached) m_Canvas.gameObject.SetActive(false);
                if (currentCanvas != previousCanvas)
                {
                    if (activeTrack) App.Scene.ActiveCanvas = currentCanvas;
                    m_Manager.FocusFrame(playhead, updateTimelineLayout: false);
                }
                else if (activeTrack && currentCanvas == m_Canvas)
                {
                    // The first stroke adopts the already displayed authoring canvas.
                    m_Manager.BindAuthoringCanvas(currentCanvas);
                }
            }

            internal void ValidateChange(bool attached)
            {
                if (attached != m_Attached) ValidateBinding(attached);
            }

            public void Dispose()
            {
                if (m_Manager == null || m_Canvas == null ||
                    !m_Manager.m_Drawings.TryGetCanvas(m_Filled.DrawingId, out var registered) ||
                    registered != m_Canvas) return;
                m_Manager.ReleaseDrawingForEditing(m_Canvas);
                if (m_Manager.m_Drawings.TryGetCanvas(m_Filled.DrawingId, out registered) &&
                    !m_Manager.m_SparseTimeline.TryGetDrawingLocation(m_Filled.DrawingId, out _))
                    m_Manager.DestroyTimelineCanvas(m_Canvas);
            }
        }

        internal void CommitUnrecordedDrawingEdit(CanvasScript canvas)
        {
            AttachEmptyExposure(canvas)?.Dispose();
        }

        internal sealed class EmptyExposure
        {
            internal readonly int TrackId;
            internal readonly AnimationTimelineModel.Span Span;

            internal EmptyExposure(int trackId, AnimationTimelineModel.Span span)
            {
                TrackId = trackId;
                Span = span;
            }
        }

        internal EmptyExposure CaptureEmptyExposure(CanvasScript populatedCanvas)
        {
            if (populatedCanvas == null || !m_EmptyCanvases.Contains(populatedCanvas)) return null;
            EnsureSparseTimeline();
            var (trackIndex, selectedFrame) = GetCanvasLocation(populatedCanvas);
            if (!m_SparseTimeline.TryResolve(trackIndex, selectedFrame, out var selectedSpan) ||
                !selectedSpan.Value.DrawingId.IsEmpty || (m_ShareEmptyCanvases && selectedFrame != FrameOn))
                throw new DrawingBindingException(
                    $"[OB_DRAWING_ATTACHMENT] Cannot identify the intended empty exposure on track {trackIndex} at frame {selectedFrame} for {populatedCanvas.name}");
            return new EmptyExposure(Timeline[trackIndex].Id, selectedSpan);
        }

        internal CanvasScript ResolveEditCanvas(EmptyExposure target)
        {
            if (m_SparseTimeline.TryGetTrackIndex(target.TrackId, out int track) &&
                m_SparseTimeline.TryResolve(track, target.Span.StartFrame, out var current) &&
                current.StartFrame == target.Span.StartFrame && current.Duration == target.Span.Duration &&
                current.Value.Equals(target.Span.Value.WithDrawing(current.Value.DrawingId)))
                return Timeline[track].Frames[current.StartFrame].Canvas;
            throw new DrawingBindingException(
                $"[OB_DRAWING_ATTACHMENT] Track {target.TrackId}, exposure {target.Span.Value.SpanIdentity} at {target.Span.StartFrame} changed before the edit");
        }

        internal DrawingAttachment AttachEmptyExposure(CanvasScript populatedCanvas, EmptyExposure target = null)
        {
            target ??= CaptureEmptyExposure(populatedCanvas);
            if (target == null) return null;
            if (ResolveEditCanvas(target) != populatedCanvas)
                throw new DrawingBindingException(
                    $"[OB_DRAWING_ATTACHMENT] Canvas {populatedCanvas.name} no longer owns exposure {target.Span.Value.SpanIdentity} on track {target.TrackId}");
            if (!m_EmptyCanvases.Contains(populatedCanvas)) return null;
            int trackId = target.TrackId;
            var selectedSpan = target.Span;
            m_SparseTimeline.TryGetTrackIndex(trackId, out int trackIndex);
            m_EmptyCanvasByTrackId.TryGetValue(trackId, out var previousPlaceholder);
            var previousActiveCanvas = App.Scene.ActiveCanvas;
            CanvasScript replacement = null;
            // A new layer usually has one empty hold. Creating a spare canvas
            // for it only to destroy it would rescan every stroke in the sketch.
            if (m_ShareEmptyCanvases && m_SparseTimeline.Tracks[trackIndex].Spans.Any(
                span => span.StartFrame != selectedSpan.StartFrame && span.Value.DrawingId.IsEmpty))
            {
                replacement = App.Scene.AddCanvas();
                replacement.gameObject.name = populatedCanvas.gameObject.name;
                replacement.LocalPose = populatedCanvas.LocalPose;
                replacement.gameObject.SetActive(false);
            }
            m_EmptyCanvases.Remove(populatedCanvas);
            m_EmptyCanvasTrackIds.Remove(populatedCanvas);
            if (replacement != null)
            {
                m_EmptyCanvasByTrackId[Timeline[trackIndex].Id] = replacement;
                m_EmptyCanvases.Add(replacement);
                m_EmptyCanvasTrackIds[replacement] = Timeline[trackIndex].Id;
            }
            else
            {
                m_EmptyCanvasByTrackId.Remove(Timeline[trackIndex].Id);
            }

            AnimationDrawingId drawingId = GetOrCreateDrawingId(populatedCanvas);
            var attachment = new DrawingAttachment(this, trackId, selectedSpan,
                populatedCanvas, drawingId);
            try
            {
                attachment.SetAttached(true);
                return attachment;
            }
            catch
            {
                m_DrawingReferences.Release(drawingId);
                if (m_AuthoringDrawingId == drawingId) CommitAuthoringDrawing();
                m_Drawings.Remove(drawingId);
                m_EmptyCanvases.Add(populatedCanvas);
                m_EmptyCanvasTrackIds[populatedCanvas] = trackId;
                m_EmptyCanvasByTrackId[trackId] = previousPlaceholder ?? populatedCanvas;
                ApplySparseTimelineEdit(tracks => tracks[trackIndex].Frames.ReplaceRange(
                    selectedSpan.StartFrame, selectedSpan.Duration, selectedSpan.Value));
                App.Scene.ActiveCanvas = previousActiveCanvas;
                throw;
            }
        }

        // Install newly read, live strokes in the sketch's normal time-ordered memory list.
        // Uncreated strokes elsewhere in that list can be erased or waiting for sketch playback.
        // Only explicit drawing membership makes a stroke without geometry eligible to save.
        internal void SetUnmaterializedDrawing(int trackIndex, int frameIndex, IEnumerable<Stroke> strokes,
            TrTransform pose)
        {
            EnsureSparseTimeline();
            if (!m_SparseTimeline.TryResolve(trackIndex, frameIndex, out var span) ||
                !span.Value.DrawingId.IsEmpty || span.Value.PathToken != null)
                throw new InvalidOperationException("An unmaterialized drawing needs an empty exposure.");

            var drawing = StoreDrawing(strokes, pose);
            ApplySparseTimelineEdit(tracks => TransformSparseRange(tracks[trackIndex].Frames,
                span.StartFrame, span.Duration, value => new AnimationTimelineModel.FrameValue(
                    drawing.Id, value.Deleted, value.FrameExists, value.PathToken)));
        }

        private FrameDrawing StoreDrawing(IEnumerable<Stroke> strokes, TrTransform pose)
        {
            var source = strokes.ToArray();
            if (source.Length == 0 || source.Any(s => s == null || s.Canvas != null ||
                s.m_Type != Stroke.Type.NotCreated || s.m_NodeByTime.List != null ||
                s.m_ControlPoints == null || s.m_ControlPoints.Length == 0) ||
                source.Distinct().Count() != source.Length)
                throw new ArgumentException("Expected distinct, newly read strokes.", nameof(strokes));

            var drawing = new FrameDrawing(new AnimationDrawingId(m_NextDrawingId++), source, pose);
            try
            {
                foreach (var stroke in source) SketchMemoryScript.m_Instance.MemoryListAdd(stroke);
            }
            catch
            {
                drawing.RemoveUnmaterializedStrokesFromMemory();
                throw;
            }
            m_Drawings.AddUnmaterialized(drawing);
            return drawing;
        }

        internal bool IsLiveDrawingCanvas(CanvasScript canvas)
        {
            // Selection and newly created content can live outside the drawing
            // repository. Only filter canvases that the timeline actually owns.
            if (!m_Drawings.TryGetDrawingId(canvas, out var id)) return true;
            EnsureSparseTimeline();
            return m_SparseTimeline.TryGetDrawingLocation(id, out var location) &&
                !m_SparseTimeline.Tracks[location.Item1].Deleted;
        }

        // Only a whole-sketch query needs to open every stored drawing. Indexed
        // API edits should leave unrelated Quill holds without meshes.
        internal void PrepareDrawingsForEditing(IEnumerable<Stroke> requested = null)
        {
            if (m_ImmPaintEdit != null && (requested == null || requested.Any(s =>
                s.IsDeferredPaint && s.Canvas == m_ImmPaintEdit.Drawing.Canvas))) FinishImmPaintEdit();
            if (m_DeferredCanvases.Count != 0)
            {
                if (requested == null)
                {
                    foreach (var canvas in m_DeferredCanvases.ToArray()) RestoreDeferredCanvas(canvas);
                }
                else
                {
                    foreach (var stroke in requested)
                        if (stroke.IsDeferredPaint) RestoreDeferredCanvas(stroke.Canvas);
                }
            }
            if (!HasStoredPaint) return;
            var missing = requested?.Where(s => s.m_Type == Stroke.Type.NotCreated && s.Canvas == null)
                .ToHashSet();
            if (missing?.Count == 0) return;
            EnsureSparseTimeline();
            try
            {
                foreach (var track in m_SparseTimeline.Tracks)
                {
                    if (track.Deleted) continue;
                    foreach (var span in track.Spans)
                    {
                        if (m_Drawings.TryGet(span.Value.DrawingId, out var drawing) &&
                            drawing.HasUnmaterializedContent &&
                            (missing == null || drawing.UnmaterializedStrokes.Any(missing.Contains)))
                            AttachStoredDrawing(drawing, track.Id, visible: false);
                    }
                }
            }
            finally
            {
                RebuildFrameCoordinateAdapter();
            }
            if (!GetChanging()) FocusFrame(FrameOn);
        }

        // Keep one immutable native projection while the eraser or selection tool
        // owns an open drawing. The canvas supplies pose and ownership. Only ink
        // handed to the host is masked in the original native drawing.
        private sealed class ImmPaintEdit
        {
            internal FrameDrawing Drawing;
            internal ImmAnimationTrackSnapshot Snapshot;
            internal int Frame, TrackId;
            internal long ProjectedRevision, SweepRevision;
            internal bool Reproject;
            internal List<Stroke> Pending;
            internal readonly HashSet<Stroke> Masked = new();
            internal float Started;
            internal bool Invalid;
            internal bool MaskDirty;
            internal bool HasReturnedPaint;
        }

        private ImmPaintEdit m_ImmPaintEdit;
        private Stroke m_FirstImmStroke;

        private static void SyncDeferredVisibility(ImmPaintEdit edit, Stroke stroke,
            ImmAnimationTrackSnapshot.StrokeChanges changes)
        {
            // The mask gives immediate feedback. Keep the affected strokes until publication
            // so leaving the frame or undoing a published erase can send one batch to IMM.
            changes.MayChangeMembership = true;
            changes.Strokes.Add(stroke);
            if (!stroke.IsDeferredPaint) edit.MaskDirty |= edit.Masked.Add(stroke);
            else if (edit.Masked.Remove(stroke)) edit.MaskDirty = true;
            // A newer projection may have already dropped the hidden stroke.
            else edit.Reproject = true;
        }

        internal void StageImmPaintStroke(Stroke stroke)
        {
            if (!ImmPlaybackEnabled || Timeline == null || GetChanging() || !App.Config.m_UseBatchedBrushes ||
                SketchSurfacePanel.m_Instance?.ActiveTool is not FreePaintTool || stroke.Canvas != App.ActiveCanvas)
                return;

            // The initial command runs before insertion in SketchMemory and
            // simplification. Keep its subset alive until IMM presents the result.
            var edit = m_ImmPaintEdit;
            if (edit == null) m_FirstImmStroke = stroke;
            else if (edit.Drawing.Canvas == stroke.Canvas)
                (edit.Pending ??= new List<Stroke>()).Add(stroke);
        }

        // The canvas index also includes strokes drawn after the original import.
        // Discard native ordinals and masks when leaving the exposure.
        private readonly HashSet<CanvasScript> m_DeferredCanvases = new();
        // Solitary brush detection only visits GameObjects, so it needs real geometry.
        private static bool IsPaintEditTool =>
            App.Config.m_UseBatchedBrushes && SketchSurfacePanel.m_Instance != null &&
            (SketchSurfacePanel.m_Instance.ActiveTool is FreePaintTool or EraserTool or SelectionTool or DropperTool or TintColorTool or ReshapeTool ||
             (SketchSurfacePanel.m_Instance.ActiveTool is RepaintTool && RepaintTool.CanRepaintImmPaint));

        private bool CanOpenImmPaint(FrameDrawing drawing, int trackId, int frame, Stroke first = null)
        {
            if (m_ImmPaintEdit != null || !IsPaintEditTool || !ImmPlaybackEnabled || GetChanging() ||
                m_ImmPlayer == null || m_ImmPlayer.Error != null || m_ImmStructureDirty ||
                m_ImmDrawingDirty || m_VerifyImmGeometry || m_ImmGripLayer != null ||
                !m_ImmSnapshots.TryGetValue(trackId, out var source) ||
                (uint)frame >= (uint)source.Frames.Length || source.Frames[frame] != drawing.Id.Value ||
                !source.HasGripSource(drawing.Id.Value, drawing.ContentRevision) ||
                !source.TryGetStrokeOrder(drawing, out var order) || order.Count == 0 ||
                m_ImmSnapshots.Values.Any(snapshot => snapshot.HasMedia)) return false;

            // Group expansion and linked copies can reach strokes outside the
            // queried drawing. Their established canvas handlers need geometry.
            foreach (var stroke in order)
            {
                if (stroke == first) continue;
                if (stroke.Group != SketchGroupTag.None || stroke.SymmetryPeerGroup != null ||
                    stroke.m_Type != Stroke.Type.NotCreated || stroke.Canvas != drawing.Canvas ||
                    (drawing.Canvas != null && !stroke.IsDeferredPaint)) return false;
            }
            return true;
        }

        internal bool HasReturnedPaint(CanvasScript canvas) =>
            m_ImmPaintEdit?.HasReturnedPaint == true && m_ImmPaintEdit.Drawing.Canvas == canvas;

        internal bool OwnsDeferredPaint(Stroke stroke) =>
            (m_ImmPaintEdit != null && m_ImmPaintEdit.Drawing.Canvas == stroke.Canvas) ||
            (stroke.Canvas != null && m_DeferredCanvases.Contains(stroke.Canvas));

        private void LeaveImmPaintFrame()
        {
            // Hide clears native grip masks. Do it before a seek or a new canvas
            // attachment, even if the next frame holds the very same drawing.
            if (m_ImmGripLayer != null) HideImmTrack();
            var edit = m_ImmPaintEdit;
            if (edit == null) return;
            if (edit.Invalid || edit.HasReturnedPaint || edit.Pending?.Count > 0 ||
                SelectionReferencesCanvas(edit.Drawing.Canvas))
            {
                FinishImmPaintEdit();
                return;
            }

            m_ImmPaintEdit = null;
            m_ImmPlayer?.Hide();
            RestoreImmCanvas();
            m_DeferredCanvases.Add(edit.Drawing.Canvas);
            // Publish masked deletes before preparing another drawing in the shared document.
            if (m_ImmPlayer != null && m_ImmDrawingDirty && !m_SparseTimelineDirty && !m_ImmStructureDirty)
                RefreshImmSnapshots();
        }

        private void RestoreDeferredCanvas(CanvasScript canvas, int trackId = -1, int frame = -1)
        {
            if (canvas == null || !m_DeferredCanvases.Contains(canvas) ||
                !m_Drawings.TryGet(canvas, out var drawing)) return;
            if (frame >= 0 && CanOpenImmPaint(drawing, trackId, frame))
                StartImmPaintEdit(drawing, trackId, frame);
            else
                MaterializeCanvasPaint(drawing);
            m_DeferredCanvases.Remove(canvas);
        }

        private void StartImmPaintEdit(FrameDrawing drawing, int trackId, int frame)
        {
            m_ImmPaintEdit = new ImmPaintEdit
            {
                Drawing = drawing, Snapshot = m_ImmSnapshots[trackId],
                Frame = frame, TrackId = trackId, ProjectedRevision = drawing.ContentRevision,
                SweepRevision = drawing.ContentRevision, Started = Time.realtimeSinceStartup
            };
        }

        internal void FinishImmPaintEdit()
        {
            var edit = m_ImmPaintEdit;
            if (edit == null) return;
            m_ImmPaintEdit = null;
            m_ImmPlayer?.Hide();
            // Materializing can resubmit the track and clear the original load error.
            ReportImmPlaybackError();
            RestoreImmCanvas();
            MaterializeCanvasPaint(edit.Drawing);
        }

        private void MaterializeCanvasPaint(FrameDrawing drawing)
        {
            // Recreating brushes can touch the canvas index. Freeze membership
            // in sketch order first, excluding hidden Undo entries.
            var paint = GetOrderedDrawingStrokes(drawing.Canvas, memoryOnly: true)
                .Where(stroke => stroke.IsDeferredPaint).ToArray();
            foreach (var stroke in paint) stroke.MaterializePaint();
            // Newly generated brushes can drop a short mark. Verify their real
            // geometry before using the projection for the next preview.
            MarkDrawingContentChanged(drawing);
            m_DrawingOccupancy.Remove(drawing.Canvas);
        }

        private CanvasScript AttachStoredDrawing(FrameDrawing drawing, int trackId, bool visible,
            int editFrame = -1)
        {
            var contentCanvas = App.Scene.AddCanvas();
            contentCanvas.gameObject.name = $"Animation Drawing Track {trackId}";
            contentCanvas.LocalPose = drawing.UnmaterializedPose.Value;
            contentCanvas.gameObject.SetActive(visible);
            var source = drawing.UnmaterializedStrokes;
            bool defer = editFrame >= 0 && CanOpenImmPaint(drawing, trackId, editFrame);
            try
            {
                foreach (var stroke in source)
                {
                    if (stroke.m_NodeByTime.List == null) continue;
                    if (defer)
                    {
                        stroke.IsDeferredPaint = true;
                        stroke.SetParent(contentCanvas);
                    }
                    else stroke.Recreate(canvas: contentCanvas);
                }
            }
            catch
            {
                foreach (var stroke in source.Where(s => s.Canvas == contentCanvas))
                {
                    stroke.IsDeferredPaint = false;
                    stroke.Uncreate();
                    stroke.SetParent(null);
                }
                contentCanvas.BatchManager.ResetPools();
                Destroy(contentCanvas.gameObject);
                throw;
            }
            m_Drawings.AttachCanvas(drawing, contentCanvas, deferred: defer);
            if (defer) StartImmPaintEdit(drawing, trackId, editFrame);
            foreach (var stroke in source)
                if (stroke.IsGeometryEnabled) TiltMeterScript.m_Instance.AdjustMeter(stroke, up: true);
            return contentCanvas;
        }

        public CanvasScript GetOrCreateContentCanvas(int trackIndex, int frameIndex)
        {
            EnsureSparseTimeline();
            if (!m_SparseTimeline.TryResolve(
                trackIndex, frameIndex, out AnimationTimelineModel.Span span))
            {
                return App.Scene.MainCanvas;
            }

            CanvasScript existing = GetCanvasForDrawing(span.Value.DrawingId);
            if (existing != null) return existing;

            Track track = Timeline[trackIndex];
            CanvasScript emptyCanvas = track.Frames[span.StartFrame].Canvas;
            bool materializingCurrentSpan =
                FrameOn >= span.StartFrame && FrameOn < span.StartFrame + span.Duration;
            if (m_Drawings.TryGet(span.Value.DrawingId, out var drawing) && drawing.UnmaterializedStrokes != null)
            {
                var attached = AttachStoredDrawing(drawing, track.Id,
                    !track.Deleted && track.Visible && materializingCurrentSpan);
                // The sparse exposure already owns the drawing. Only the canvas changed.
                RebuildFrameCoordinateAdapter();
                if (materializingCurrentSpan) FocusFrame(FrameOn);
                return attached;
            }

            bool materializingActiveCanvas =
                materializingCurrentSpan && App.Scene.ActiveCanvas == emptyCanvas;
            CanvasScript contentCanvas = App.Scene.AddCanvas();
            contentCanvas.gameObject.name = emptyCanvas != null
                ? emptyCanvas.gameObject.name
                : $"Animation Drawing Track {track.Id}";
            if (emptyCanvas != null)
            {
                contentCanvas.LocalPose = emptyCanvas.LocalPose;
                contentCanvas.gameObject.SetActive(!track.Deleted && track.Visible &&
                    FrameOn >= span.StartFrame && FrameOn < span.StartFrame + span.Duration);
            }
            var drawingId = GetOrCreateDrawingId(contentCanvas);
            ApplySparseTimelineEdit(tracks =>
            {
                TransformSparseRange(
                    tracks[trackIndex].Frames, span.StartFrame, span.Duration,
                    value => new AnimationTimelineModel.FrameValue(
                        drawingId, value.Deleted, value.FrameExists, value.PathToken));
            });
            if (materializingCurrentSpan)
            {
                if (materializingActiveCanvas) App.Scene.ActiveCanvas = contentCanvas;
                FocusFrame(FrameOn);
            }
            return contentCanvas;
        }

        // A canvas identifies the start of a hold for serialization. Editing
        // commands must restore the artist's exact frame within that hold.
        internal (int Track, int Frame) GetActiveFrameLocation()
        {
            var canvas = App.Scene.ActiveCanvas;
            var location = GetCanvasLocation(canvas);
            if (location.Item1 < 0) return location;
            var playhead = (location.Item1, FrameOn);
            return LocationStillMatches(canvas, playhead) ? playhead : location;
        }

        internal (int Track, FrameProjection.ProjectedSpan Span) GetActiveHold()
        {
            // Playback may leave an earlier canvas bound while IMM presents the
            // current drawing. Use the canvas only to identify the track.
            int track = GetCanvasLocation(App.Scene.ActiveCanvas).Item1;
            int frame = FrameOn;
            return IsTimelineLocationValid(track, frame) && !Timeline[track].Deleted
                ? (track, Timeline[track].Frames.Resolve(frame))
                : (-1, default);
        }

        private bool LocationStillMatches(CanvasScript canvas, (int, int) location)
        {
            return location.Item1 >= 0 && location.Item1 < Timeline.Count &&
                location.Item2 >= 0 && location.Item2 < Timeline[location.Item1].Frames.Count &&
                Timeline[location.Item1].Frames[location.Item2].Canvas == canvas;
        }

        public void StartTimeline()
        {
            CameraPreview?.Stop();
            // The old timeline is being discarded. Do not recreate it during teardown.
            m_ImmPaintEdit = null;
            m_FirstImmStroke = null;
            m_DeferredCanvases.Clear();
            CommitAuthoringDrawing();
            DisposePlaybackProxies();
            m_ImmPlaybackOverride = null;
            DestroyPreviousTimelineCanvases();
            foreach (var drawing in m_Drawings.Drawings) drawing.RemoveUnmaterializedStrokesFromMemory();
            InvalidateTimelineStructure();
            m_TrackNames.Clear();
            m_EmptyCanvasByTrackId.Clear();
            m_EmptyCanvasTrackIds.Clear();
            m_EmptyCanvases.Clear();
            m_Drawings.Clear();
            HasStoredPaint = false;
            m_ProxyCompatibility.Clear();
            m_DrawingReferences.Clear();
            m_PendingDrawingDestruction.Clear();
            m_PendingDrawingDemotion.Clear();
            m_CanvasesBeingDestroyed.Clear();
            m_PendingEmptyCanvasDestruction.Clear();
            m_PathsHiddenByTrackDeletion.Clear();
            m_CanvasStrokes.Clear();
            m_CanvasWidgets.Clear();
            m_ContentIndexInitialized = false;
            m_NextTrackId = 1;
            m_NextDrawingId = 1;
            m_NextEmptySpanId = 1;
            Timeline = new List<Track>();
            Track mainTrack = NewTrack();
            m_TrackNames[mainTrack.Id] = App.Scene.m_MainCanvas.name;
            Frame originFrame = NewFrame(App.Scene.m_MainCanvas);
            mainTrack.Frames.AddSpan(1, originFrame);
            Timeline.Add(mainTrack);
            App.Scene.animationUI_manager = this;
            m_FrameOn = 0;
            FocusFrame(0);
            timelineNotches = new List<GameObject>();
            timelineFrameObjects = new List<GameObject>();
            ResetTimeline();

            if (AnimationPathCanvas == null)
            {
                var paths = new GameObject("AnimationPaths");
                paths.transform.SetParent(App.Scene.transform, worldPositionStays: false);
                AnimationPathCanvas = paths.AddComponent<CanvasScript>();
            }
        }

        private void DestroyPreviousTimelineCanvases()
        {
            var previousCanvases = new HashSet<CanvasScript>();
            if (Timeline != null)
            {
                foreach (CanvasScript canvas in Timeline
                    .SelectMany(track => track.Frames?.SpanFrames ?? Enumerable.Empty<Frame>())
                    .Select(frame => frame.Canvas))
                {
                    if (canvas != null) previousCanvases.Add(canvas);
                }
            }
            previousCanvases.UnionWith(m_Drawings.Canvases.Where(canvas => canvas != null));
            previousCanvases.UnionWith(m_PendingEmptyCanvasDestruction.Where(
                canvas => canvas != null));
            previousCanvases.Remove(App.Scene?.m_MainCanvas);
            previousCanvases.Remove(App.Scene?.SelectionCanvas);
            // ResetLayers may already have scheduled these canvases for destruction this frame.
            previousCanvases.ExceptWith(m_CanvasesBeingDestroyed);
            DestroyTimelineCanvases(previousCanvases, force: true);
        }

        private void HideFrame(int hidingFrame, int frameOn)
        {
            foreach (Track track in Timeline)
            {
                m_PerformanceStats?.RecordHideFrameVisit();
                if (hidingFrame >= track.Frames.Count) { continue; }
                var canvas = track.Frames[hidingFrame].Canvas;
                if (canvas == null || (frameOn < track.Frames.Count && canvas == track.Frames[frameOn].Canvas)) continue;

                m_PerformanceStats?.RecordCanvasVisibilityRequest();
                App.Scene.HideCanvas(canvas);
            }
        }

        private void ShowFrame(int frameIndex)
        {
            if (m_PreviousShowingFrame == frameIndex) return;

            for (int i = 0; i < Timeline.Count; i++)
            {
                if (frameIndex >= Timeline[i].Frames.Count) { continue; }
                Frame thisFrame = Timeline[i].Frames[frameIndex];
                if (thisFrame.Canvas == null) continue;
                if (Timeline[i].Visible && !thisFrame.Deleted && !Timeline[i].Deleted)
                {
                    m_PerformanceStats?.RecordCanvasVisibilityRequest();
                    App.Scene.ShowCanvas(thisFrame.Canvas);
                }
                else
                {
                    m_PerformanceStats?.RecordCanvasVisibilityRequest();
                    App.Scene.HideCanvas(thisFrame.Canvas);
                }
            }
            m_PreviousShowingFrame = frameIndex;
        }

        public bool GetFrameFilled(int track, int frame)
        {
            m_PerformanceStats?.RecordOccupancyQuery();
            if (track < 0 || track >= Timeline.Count ||
                frame < 0 || frame >= Timeline[track].Frames.Count)
            {
                return false;
            }

            Frame timelineFrame = Timeline[track].Frames[frame];
            return timelineFrame.AnimatedPath != null || GetFrameFilledWithoutStats(timelineFrame.Canvas) ||
                (timelineFrame.Canvas == null && m_Drawings.TryGet(timelineFrame.DrawingId, out var drawing) &&
                 drawing.HasUnmaterializedContent);
        }

        internal bool GetFrameFilledWithoutStats(CanvasScript canvas)
        {
            if (canvas == null) return false;
            return CanvasHasActiveContent(canvas) || SelectionReferencesCanvas(canvas);
        }

        internal static bool SelectionReferencesCanvas(CanvasScript canvas)
        {
            // Selection can change its source canvases without moving anything on those canvases.
            // Only cache content physically on the drawing.
            var selection = SelectionManager.m_Instance;
            return selection != null && selection.HasSelection &&
                (selection.SelectedStrokes.Any(stroke => stroke.m_PreviousCanvas == canvas) ||
                 selection.SelectedWidgets.Any(widget => widget != null && widget.m_PreviousCanvas == canvas));
        }

        private bool CanvasHasActiveContent(CanvasScript canvas)
        {
            if (m_DrawingOccupancy.TryGetValue(canvas, out bool occupied)) return occupied;
            EnsureDrawingContentIndex();
            bool hasActiveStrokes = m_CanvasStrokes.TryGetValue(
                canvas, out HashSet<Stroke> strokes) && strokes.Any(stroke =>
                (stroke.IsDeferredPaint || stroke.IsGeometryEnabled) &&
                (stroke.m_Type != Stroke.Type.BatchedBrushStroke ||
                    stroke.m_BatchSubset.m_VertLength > 0));
            bool hasActiveWidgets = m_CanvasWidgets.TryGetValue(
                canvas, out HashSet<GrabWidget> widgets) && widgets.Any(widget => IsActiveDrawingWidget(widget, canvas));
            occupied = hasActiveStrokes || hasActiveWidgets;
            m_DrawingOccupancy[canvas] = occupied;
            return occupied;
        }

        internal void GetDrawingContentCountsForStats(
            CanvasScript canvas, out int strokeCount, out int widgetCount)
        {
            EnsureDrawingContentIndex();
            strokeCount = m_CanvasStrokes.TryGetValue(canvas, out HashSet<Stroke> strokes)
                ? strokes.Count
                : 0;
            widgetCount = m_CanvasWidgets.TryGetValue(canvas, out HashSet<GrabWidget> widgets)
                ? widgets.Count
                : 0;
        }

        public bool GetFrameFilled(CanvasScript canvas)
        {
            (int, int) loc = GetCanvasLocation(canvas);
            return GetFrameFilled(loc.Item1, loc.Item2);
        }

        private bool IsTimelineLocationValid(int track, int frame)
        {
            return track >= 0 && track < Timeline.Count &&
                frame >= 0 && frame < Timeline[track].Frames.Count;
        }

        // An explicit coordinate can point anywhere in a hold. Resolve the key once
        // so its duration is always measured from the first frame of that same span.
        private bool TryGetEditSpan(int track, int frame, out (int Track, int Start) index,
            out FrameProjection.ProjectedSpan span)
        {
            if (track == -1 || frame == -1) (track, frame) = GetCanvasLocation(App.Scene.ActiveCanvas);
            if (!IsTimelineLocationValid(track, frame))
            {
                index = (-1, -1);
                span = default;
                return false;
            }
            span = Timeline[track].Frames.Resolve(frame);
            index = (track, span.StartFrame);
            return true;
        }

        public bool CanAddKeyFrame(int track, int frame) => IsTimelineLocationValid(track, frame);

        public bool CanDeleteKeyFrame(int track, int frame)
        {
            return IsTimelineLocationValid(track, frame) &&
                (track != 0 || Timeline[track].Frames.Resolve(frame).StartFrame != 0) && GetFrameFilled(track, frame);
        }

        public bool CanMoveKeyFrame(bool moveRight, int track, int frame)
        {
            if (!IsTimelineLocationValid(track, frame) || !GetFrameFilled(track, frame))
            {
                return false;
            }

            return CanMoveSpan(moveRight, track, Timeline[track].Frames.Resolve(frame));
        }

        private bool CanMoveSpan(bool moveRight, int track, FrameProjection.ProjectedSpan span)
        {
            if (!moveRight) return span.StartFrame > 0 && !GetFrameFilled(track, span.StartFrame - 1);
            return span.EndFrameExclusive >= Timeline[track].Frames.Count ||
                !GetFrameFilled(track, span.EndFrameExclusive);
        }

        public bool CanSplitKeyFrame(int track, int frame, int? splitFrame = null)
        {
            if (!IsTimelineLocationValid(track, frame) || !GetFrameFilled(track, frame))
            {
                return false;
            }

            return CanSplitSpan(Timeline[track].Frames.Resolve(frame), splitFrame ?? FrameOn);
        }

        private static bool CanSplitSpan(FrameProjection.ProjectedSpan span, int position)
        {
            return position > span.StartFrame && position < span.EndFrameExclusive;
        }

        public bool CanDuplicateKeyFrame(int track, int frame)
        {
            return IsTimelineLocationValid(track, frame) && GetFrameFilled(track, frame);
        }

        internal CameraPathWidget GetActiveMotionPath()
        {
            if (Timeline == null || GetTimelineLength() == 0) return null;
            var (track, span) = GetActiveHold();
            return track < 0 || span.Frame.Deleted ? null : span.Frame.AnimatedPath;
        }

        // Duplicated holds can have exactly overlapping curves. Keep every widget
        // alive for playback and saving, but only expose the active hold's controls.
        internal void RefreshMotionPathControls()
        {
            var widgets = WidgetManager.m_Instance;
            var active = widgets != null && widgets.CameraPathsVisible && !GetChanging()
                ? GetActiveMotionPath() : null;
            if (active != null && !active.gameObject.activeSelf) active = null;
            if (active == m_VisibleMotionPath) return;
            bool editingMotion = m_VisibleMotionPath != null && widgets != null &&
                widgets.GetCurrentCameraPath()?.WidgetScript == m_VisibleMotionPath;
            if (m_VisibleMotionPath != null) m_VisibleMotionPath.Path.SetKnotsActive(false);
            m_VisibleMotionPath = active;
            if (active != null) active.Path.SetKnotsActive(true);
            if (editingMotion) widgets.SetCurrentCameraPath(active);
        }

        public void DetachAnimationPath(CameraPathWidget path)
        {
            var affected = new HashSet<CanvasScript>();
            ApplySparseTimelineEdit(tracks =>
            {
                foreach (var track in tracks)
                {
                    foreach (var span in track.Frames.Spans.ToList())
                    {
                        if (span.Value.PathToken != path) continue;
                        var canvas = GetCanvasForDrawing(span.Value.DrawingId);
                        if (canvas != null) affected.Add(canvas);
                        TransformSparseRange(track.Frames, span.StartFrame, span.Duration,
                            value => new AnimationTimelineModel.FrameValue(value.DrawingId,
                                value.Deleted, value.FrameExists, null, value.SpanIdentity));
                    }
                }
            });
            // Hidden drawings can also retain a pose from an earlier playhead visit.
            foreach (var canvas in affected) RestoreCanvasBasePose(canvas);
            RefreshMotionPathControls();
        }

        internal CameraPathWidget AttachAnimationPath(CameraPathWidget pathwidget, int trackNum, int frameNum)
        {
            GameObject moveTransform = pathwidget.gameObject;
            moveTransform.transform.SetParent(AnimationPathCanvas.transform);

            pathwidget.SetPathAnimation(true);

            pathwidget.Path.timelineLocation = (trackNum, frameNum);

            CameraPathWidget previousPath = Timeline[trackNum].Frames[frameNum].AnimatedPath;
            int endFrame = GetFollowingFrameIndex(trackNum, frameNum).Item2;
            ApplySparseTimelineEdit(tracks =>
            {
                TransformSparseRange(
                    tracks[trackNum].Frames, frameNum, endFrame - frameNum,
                    value => new AnimationTimelineModel.FrameValue(
                        value.DrawingId, value.Deleted, value.FrameExists,
                        pathwidget, value.SpanIdentity));
            });
            RefreshMotionPathControls();
            if (pathwidget != m_VisibleMotionPath) pathwidget.Path.SetKnotsActive(false);
            // Undo can restore a path while playback is stopped midway through a hold.
            int current = FrameOn;
            if (current >= frameNum && current < endFrame)
                UpdateLayerTransform(Timeline[trackNum].Frames.Resolve(current));
            return previousPath;
        }

        public CameraPathWidget CreateAnimationPath()
        {
            var (track, span) = GetActiveHold();
            if (track < 0 || span.Frame.Deleted || !GetFrameFilled(track, span.StartFrame)) return null;

            var widget = ReplaceAnimationPath(track, span, null);
            WidgetManager.m_Instance.SetCurrentCameraPath(widget);
            ResetTimeline();
            return widget;
        }

        private CreateWidgetCommand CopyMotionPath(CameraPathWidget source, (int, int) location,
            BaseCommand parent = null) =>
            new CreateWidgetCommand(source.CopyForCanvas(AnimationPathCanvas), AnimationPathCanvas, parent, location);

        internal CameraPathWidget ReplaceAnimationPath(int track, FrameProjection.ProjectedSpan span,
            CameraPathWidget source)
        {
            // Hide first so one Undo removes the new path before restoring the old motion.
            // Both the path tool and scripts attach at the start of the entire hold.
            var edit = new BaseCommand();
            var previous = span.Frame.AnimatedPath;
            if (previous != null) new HideWidgetCommand(previous, edit);
            var location = (track, span.StartFrame);
            var create = source == null
                ? new CreateWidgetCommand(edit, location)
                : CopyMotionPath(source, location, edit);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(edit);
            return (CameraPathWidget)create.Widget;
        }

        public void AddAnimationPath(CameraPathWidget pathwidget, int trackNum, int frameNum)
        {
            CameraPathWidget previousPath = Timeline[trackNum].Frames[frameNum].AnimatedPath;
            if (previousPath != null)
            {
                WidgetManager.m_Instance.DeleteCameraPath(previousPath);
            }

            AttachAnimationPath(pathwidget, trackNum, frameNum);
        }

        public CanvasScript AddLayerRefresh(CanvasScript canvasAdding)
        {
            EnsureSparseTimeline();
            int timelineLength = GetTimelineLength();
            Track addingTrack = NewTrack();
            m_TrackNames[addingTrack.Id] = canvasAdding.name;
            m_EmptyCanvasByTrackId[addingTrack.Id] = canvasAdding;
            m_EmptyCanvases.Add(canvasAdding);
            AnimationTimelineModel.FrameValue emptyValue = NewEmptyFrameValue();
            ApplySparseTimelineEdit(tracks =>
            {
                tracks.Add(new AnimationTimelineModel.EditableTrack(
                    addingTrack.Id, true, false,
                    AnimationTimelineModel.SparseFrameList.FromRepeatedValue(
                        emptyValue, timelineLength)));
            });
            ResetTimeline();
            return canvasAdding;
        }

        public void ConfigureLegacyAnimationTracks(
            IReadOnlyList<IReadOnlyList<int>> frameLengths,
            IReadOnlyList<bool> trackVisibility)
        {
            ConfigureAnimationTracks(frameLengths, trackVisibility, "legacyTimelineLoad");
        }

        public void ConfigureAnimationTracks(
            IReadOnlyList<IReadOnlyList<int>> spanDurations,
            IReadOnlyList<bool> trackVisibility,
            string performanceOperation = "sparseTimelineLoad", bool alignTracks = false)
        {
            using AnimationPerformanceStats.OperationTimer operationTimer =
                AnimationPerformanceStats.MeasureOperation(performanceOperation);
            if (spanDurations == null) throw new ArgumentNullException(nameof(spanDurations));
            if (trackVisibility == null) throw new ArgumentNullException(nameof(trackVisibility));
            if (spanDurations.Count != trackVisibility.Count)
            {
                throw new ArgumentException(
                    "Animation span durations and visibility must have equal track counts");
            }

            TrTransform mainCanvasPose = App.Scene.MainCanvas.LocalPose;
            ApplySparseTimelineEdit(tracks =>
            {
                while (tracks.Count < spanDurations.Count)
                {
                    tracks.Add(new AnimationTimelineModel.EditableTrack(
                        m_NextTrackId++, visible: true, deleted: false,
                        frames: new List<AnimationTimelineModel.FrameValue>
                        {
                            NewEmptyFrameValue()
                        }));
                }
                for (int trackIndex = 0; trackIndex < spanDurations.Count; trackIndex++)
                {
                    tracks[trackIndex].Visible = trackVisibility[trackIndex];
                    if (spanDurations[trackIndex].Count == 0) continue;
                    tracks[trackIndex].Frames.Clear();
                    foreach (int serializedDuration in spanDurations[trackIndex])
                    {
                        tracks[trackIndex].Frames.InsertRepeat(
                            tracks[trackIndex].Frames.Count,
                            Math.Max(1, serializedDuration), NewEmptyFrameValue());
                    }
                }
                // A loaded track can end before the playhead. Give its missing tail one
                // blank exposure so editing there never targets the previous drawing.
                if (alignTracks && tracks.Count > 0)
                    PadSparseTracks(tracks, tracks.Max(track => track.Frames.Count));
            });
            if (spanDurations.Count > 0 && spanDurations[0].Count > 0)
            {
                foreach (CanvasScript canvas in Timeline[0].Frames.SpanFrames
                    .Select(frame => frame.Canvas).Where(canvas => canvas != null).Distinct())
                {
                    canvas.LocalPose = mainCanvasPose;
                }
            }
        }

        public (int, int) GetCanvasLocation(CanvasScript canvas)
        {
            EnsureSparseTimeline();
            m_PerformanceStats?.RecordLocationQuery(0);
            if (canvas == null) return (-1, -1);
            if (m_EmptyCanvases.Contains(canvas))
            {
                if (!m_EmptyCanvasTrackIds.TryGetValue(canvas, out int trackId) ||
                    !m_SparseTimeline.TryGetTrackIndex(trackId, out int trackIndex))
                {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                    return RebuildTimelineIndexesFromFrameAdapter(canvas);
#else
                    return (-1, -1);
#endif
                }
                if (!m_ShareEmptyCanvases)
                {
                    int frameIndex = Timeline[trackIndex].Frames.FindIndex(
                        frame => frame.Canvas == canvas);
                    return frameIndex >= 0 ? (trackIndex, frameIndex) : (-1, -1);
                }
                if (FrameOn >= 0 &&
                    m_SparseTimeline.TryResolve(
                        trackIndex, FrameOn, out AnimationTimelineModel.Span currentSpan) &&
                    currentSpan.Value.DrawingId.IsEmpty)
                {
                    return (trackIndex, FrameOn);
                }
                AnimationTimelineModel.Span firstEmptySpan = m_SparseTimeline.Tracks[trackIndex]
                    .Spans.FirstOrDefault(span => span.Value.DrawingId.IsEmpty);
                return firstEmptySpan.Duration > 0
                    ? (trackIndex, firstEmptySpan.StartFrame)
                    : (-1, -1);
            }

            if (!m_Drawings.TryGetDrawingId(canvas, out AnimationDrawingId drawingId))
            {
#if UNITY_EDITOR || DEVELOPMENT_BUILD
                return RebuildTimelineIndexesFromFrameAdapter(canvas);
#else
                return (-1, -1);
#endif
            }
            if (m_SparseTimeline.TryGetDrawingLocation(drawingId, out (int, int) location) &&
                LocationStillMatches(canvas, location))
            {
                return location;
            }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
            return RebuildTimelineIndexesFromFrameAdapter(canvas);
#else
            return (-1, -1);
#endif
        }

#if UNITY_EDITOR || DEVELOPMENT_BUILD
        private (int, int) RebuildTimelineIndexesFromFrameAdapter(CanvasScript canvas)
        {
            int cellsVisited = 0;
            (int, int) scannedLocation = (-1, -1);
            if (Timeline != null)
            {
                for (int trackIndex = 0; trackIndex < Timeline.Count; trackIndex++)
                {
                    cellsVisited += Timeline[trackIndex].Frames.SpanCount;
                    int frameIndex = Timeline[trackIndex].Frames.FindIndex(
                        frame => frame.Canvas == canvas);
                    if (frameIndex >= 0)
                    {
                        scannedLocation = (trackIndex, frameIndex);
                        break;
                    }
                }
            }
            m_PerformanceStats?.RecordLocationCellsVisited(cellsVisited);
            if (scannedLocation.Item1 < 0) return scannedLocation;

            Debug.LogWarning(
                $"{AnimationPerformanceStats.LogPrefix} rebuildingTimelineIndexes canvas={canvas.name}");
            RebuildEmptyCanvasRegistry();
            if (!m_EmptyCanvases.Contains(canvas))
            {
                if (!m_Drawings.TryGetDrawingId(canvas, out AnimationDrawingId drawingId))
                {
                    if (m_Drawings.TryRepairCanvasIndex(canvas, out FrameDrawing repairedDrawing))
                    {
                        drawingId = repairedDrawing.Id;
                    }
                    else
                    {
                        drawingId = GetOrCreateDrawingId(canvas);
                    }
                }
            }
            InvalidateTimelineStructure();
            EnsureSparseTimeline();
            if (!m_Drawings.TryGetDrawingId(canvas, out AnimationDrawingId rebuiltDrawingId))
            {
                return scannedLocation;
            }
            return m_SparseTimeline.TryGetDrawingLocation(
                rebuiltDrawingId, out (int, int) rebuiltLocation)
                ? rebuiltLocation
                : scannedLocation;
        }
#endif

        public (int, int) GetAnimationPathLocation(CameraPath path)
        {
            EnsureSparseTimeline();
            for (int track = 0; track < m_SparseTimeline.Tracks.Count; track++)
            {
                if (m_SparseTimeline.Tracks[track].Deleted) continue;
                foreach (var span in m_SparseTimeline.Tracks[track].Spans)
                {
                    if (!span.Value.Deleted && span.Value.PathToken is CameraPathWidget widget &&
                        widget.Path == path) return (track, span.StartFrame);
                }
            }
            return (-1, -1);
        }

        public (int, int) GetSerializableTimelineLocation((int, int) runtimeLocation)
        {
            EnsureSparseTimeline();
            int runtimeTrack = runtimeLocation.Item1;
            if (!m_SparseTimeline.TryGetSerializableTrackIndex(
                runtimeTrack, out int serializedTrack))
            {
                return (-1, -1);
            }
            return (serializedTrack, runtimeLocation.Item2);
        }

        public (int, int) GetSerializableCanvasLocation(CanvasScript canvas)
        {
            return GetSerializableTimelineLocation(GetCanvasLocation(canvas));
        }

        internal int? GetLayerTrackId(CanvasScript canvas)
        {
            if (Timeline == null || Timeline.Count == 0) return null;
            int trackIndex = GetCanvasLocation(canvas).Item1;
            return trackIndex >= 0 ? Timeline[trackIndex].Id : (int?)null;
        }

        internal Func<CanvasScript> CaptureStoredDrawing(AnimationDrawingId id)
        {
            // A script can keep a layer list across edits. Resolve the original
            // drawing after a move, never a new drawing occupying its old slot.
            if (!m_Drawings.TryGet(id, out var source)) return null;
            // A saved Lua list must not keep discarded stroke data alive after Undo history clears.
            var original = new WeakReference<FrameDrawing>(source);
            return () =>
            {
                if (this == null || !original.TryGetTarget(out var expected)) return null;
                EnsureSparseTimeline();
                if (!m_Drawings.TryGet(id, out var current) || current != expected ||
                    !m_SparseTimeline.TryGetDrawingLocation(id, out var location) ||
                    Timeline[location.Item1].Deleted) return null;
                return GetTimelineCanvas(location.Item1, location.Item2);
            };
        }

        internal CanvasScript GetTrackCanvasAtPlayhead(int trackId)
        {
            EnsureSparseTimeline();
            if (!m_SparseTimeline.TryGetTrackIndex(trackId, out int trackIndex) ||
                Timeline[trackIndex].Deleted) return null;
            int frame = FrameOn;
            return IsTimelineLocationValid(trackIndex, frame) ? GetTimelineCanvas(trackIndex, frame) : null;
        }

        public CanvasScript GetTimelineCanvas(int trackIndex, int frameIndex)
        {
            EnsureSparseTimeline();
            if (m_SparseTimeline.TryResolve(trackIndex, frameIndex, out AnimationTimelineModel.Span span))
            {
                CanvasScript canvas = GetCanvasForDrawing(span.Value.DrawingId);
                if (canvas != null) return canvas;
                if (!span.Value.DrawingId.IsEmpty) return GetOrCreateContentCanvas(trackIndex, frameIndex);
                return !m_ShareEmptyCanvases && frameIndex < Timeline[trackIndex].Frames.Count
                    ? Timeline[trackIndex].Frames[frameIndex].Canvas
                    : GetOrCreateEmptyCanvas(trackIndex);
            }
            return App.Scene.MainCanvas;
        }

        public List<List<CanvasScript>> GetTrackCanvases()
        {
            EnsureSparseTimeline();
            var timelineCanvases = new List<List<CanvasScript>>();
            for (int l = 0; l < GetTimelineLength(); l++)
            {
                var canvasFrames = new List<CanvasScript>();
                for (int i = 0; i < Timeline.Count; i++)
                {
                    if (l >= Timeline[i].Frames.Count || Timeline[i].Deleted == true) { continue; }
                    canvasFrames.Add(GetTimelineCanvas(i, l));
                }
                timelineCanvases.Add(canvasFrames);
            }
            return timelineCanvases;
        }

        public IEnumerable<(CanvasScript Canvas, int Frame, int Track)>
            GetAnimationDrawingSaveLocations()
        {
            foreach (var (drawing, location) in GetDrawingsForSave())
                if (drawing.Canvas != null) yield return (drawing.Canvas, location.Frame, location.Track);
        }

        private IEnumerable<(FrameDrawing Drawing, AnimationTimelineModel.SerializableDrawingLocation Location)>
            GetDrawingsForSave()
        {
            EnsureSparseTimeline();
            foreach (AnimationTimelineModel.SerializableDrawingLocation location in
                m_SparseTimeline.EnumerateSerializableDrawingLocations())
            {
                if (m_Drawings.TryGet(location.DrawingId, out var drawing)) yield return (drawing, location);
            }
        }

        internal IEnumerable<(Stroke Stroke, (int Track, int Frame)? Location)> GetStrokeSaveLocations(
            IEnumerable<Stroke> strokes)
        {
            var canvases = new Dictionary<CanvasScript, (int Track, int Frame)>();
            var unmaterialized = new Dictionary<Stroke, (int Track, int Frame)>();
            foreach (var (drawing, exposure) in GetDrawingsForSave())
            {
                var location = (exposure.Track, exposure.Frame);
                // Held or repeated drawings use their first saved exposure.
                if (drawing.Canvas != null) canvases.TryAdd(drawing.Canvas, location);
                else if (drawing.UnmaterializedStrokes != null)
                {
                    foreach (var stroke in drawing.UnmaterializedStrokes) unmaterialized.TryAdd(stroke, location);
                }
            }
            foreach (var stroke in strokes)
            {
                var canvas = stroke.Canvas;
                if (canvas == App.Scene.SelectionCanvas) canvas = stroke.m_PreviousCanvas;
                if ((canvas != null && (stroke.IsDeferredPaint || stroke.IsGeometryEnabled) &&
                    canvases.TryGetValue(canvas, out var location)) ||
                    (canvas == null && stroke.m_Type == Stroke.Type.NotCreated && unmaterialized.TryGetValue(stroke, out location)))
                    yield return (stroke, location);
                else
                    yield return (stroke, null);
            }
        }

        internal void SetTrackName(int trackIndex, string name)
        {
            if (name == null) return;
            var track = Timeline[trackIndex];
            m_TrackNames[track.Id] = name;
            TimelineRevision++;
            foreach (var canvas in track.Frames.SpanFrames.Select(frame => frame.Canvas).Distinct())
            {
                if (canvas == null) continue;
                if (m_Drawings.TryGet(canvas, out var drawing)) drawing.ApplyTrackName(name);
                else canvas.gameObject.name = name;
            }
        }

        // Layer metadata and stroke locations must follow the same non-deleted
        // tracks, even when no canvas exists at the playhead or IMM hides it.
        internal LayerMetadata GetTrackLayerSerialized(int trackIndex)
        {
            var track = Timeline[trackIndex];
            int frame = FrameOn;
            var current = frame < track.Frames.Count ? track.Frames[frame] : default;
            var canvas = current.Canvas;
            if (!m_TrackNames.TryGetValue(track.Id, out string name))
            {
                var named = canvas != null ? canvas :
                    track.Frames.SpanFrames.Select(f => f.Canvas).FirstOrDefault(c => c != null);
                name = named != null ? named.name : $"Layer {trackIndex}";
            }
            return new LayerMetadata
            {
                Visible = track.Visible,
                Name = name,
                Transform = canvas != null ? GetCanvasBasePose(canvas) :
                    m_Drawings.TryGet(current.DrawingId, out var drawing)
                        ? drawing.UnmaterializedPose ?? TrTransform.identity : TrTransform.identity
            };
        }

        public List<AnimationSpanMetadata> GetTrackSpansSerialized(int trackIndex)
        {
            EnsureSparseTimeline();
            return m_SparseTimeline.Tracks[trackIndex].Spans.Select(span =>
            {
                CanvasScript canvas = GetCanvasForDrawing(span.Value.DrawingId);
                return new AnimationSpanMetadata
                {
                    Duration = span.Duration,
                    Transform = canvas != null ? GetCanvasBasePose(canvas) :
                        m_Drawings.TryGet(span.Value.DrawingId, out var drawing) ? drawing.UnmaterializedPose : (TrTransform?)null
                };
            }).ToList();
        }

        public List<int> GetTrackFrameLengths(int trackIndex)
        {
            EnsureSparseTimeline();
            if (trackIndex < 0 || trackIndex >= m_SparseTimeline.Tracks.Count)
            {
                return new List<int>();
            }
            return m_SparseTimeline.Tracks[trackIndex].Spans
                .Select(span => span.Duration)
                .ToList();
        }

        internal void GetSparseTimelineCounts(out int spanCount, out int emptySpanCount)
        {
            EnsureSparseTimeline();
            spanCount = m_SparseTimeline.Tracks.Sum(track => track.Spans.Count);
            emptySpanCount = m_SparseTimeline.Tracks.Sum(track =>
                track.Spans.Count(span => span.Value.DrawingId.IsEmpty));
        }

        internal int GetSparseEmptyCellCount()
        {
            EnsureSparseTimeline();
            return m_SparseTimeline.Tracks.Sum(track => track.Spans
                .Where(span => !IsSparseFrameFilled(span.Value))
                .Sum(span => span.Duration));
        }

        public List<int> ActiveTrackIndexes()
        {
            EnsureSparseTimeline();
            List<int> activeTrackIndexes = new();
            for (int trackIndex = 0; trackIndex < m_SparseTimeline.Tracks.Count; trackIndex++)
            {
                if (m_SparseTimeline.Tracks[trackIndex].Deleted) continue;
                activeTrackIndexes.Add(trackIndex);
            }
            return activeTrackIndexes;
        }

        public void UpdateLayerVisibilityRefresh(CanvasScript canvas)
        {
            bool visible = canvas.gameObject.activeSelf;
            (int, int) canvasIndex = GetCanvasLocation(canvas);

            if (canvasIndex.Item2 != -1)
            {
                SetTrackVisibility(canvasIndex.Item1, visible);
            }
        }

        internal bool IsPresentedByImm(CanvasScript canvas) => m_ImmSuppressedCanvases.Contains(canvas);

        // A submitted snapshot may still be preparing. Match the actual presented
        // frame and drawing, including deferred paint with no canvas to suppress.
        internal bool IsImmDrawingPresented(int trackId, int frame, AnimationDrawingId drawing) =>
            frame >= 0 && frame == m_ImmPresentedFrame && m_PresentedImmLayers == m_ImmLayers && !drawing.IsEmpty &&
            m_ImmSnapshots.TryGetValue(trackId, out var snapshot) &&
            frame < snapshot.Frames.Length && snapshot.Frames[frame] == drawing.Value;

        internal (string Reason, int? Frame) LastImmFallback(int index)
        {
            var track = Timeline[index];
            if (!ImmPlaybackEnabled || !IsImmCandidate(index) || !track.Visible || track.Deleted ||
                !m_ImmFallbacks.TryGetValue(track.Id, out var fallback)) return default;
            return (fallback.Reason, fallback.Frame < 0 ? (int?)null : fallback.Frame);
        }

        public void SetTrackVisibility(int trackIndex, bool visible)
        {
            EnsureSparseTimeline();
            if (trackIndex < 0 || trackIndex >= m_SparseTimeline.Tracks.Count) return;
            var track = m_SparseTimeline.Tracks[trackIndex];
            if (track.Visible == visible) return;
            ApplySparseTimelineEdit(tracks => tracks[trackIndex].Visible = visible);
            if (visible && !GetChanging()) RestoreVisibleDrawingCanvases();

            if (m_ImmTrackedIndex.HasValue && GetChanging() && !track.Deleted &&
                track.TryResolve(FrameOn, out var span) && !span.Value.Deleted)
                SetCanvasActive(GetCanvasForDrawing(span.Value.DrawingId), visible);
        }

        public void MarkLayerAsDeleteRefresh(CanvasScript canvas)
        {
            (int, int) canvasIndex = GetCanvasLocation(canvas);
            if (canvasIndex.Item2 != -1)
            {
                bool deletingActiveTrack = GetCanvasLocation(App.Scene.ActiveCanvas).Item1 == canvasIndex.Item1;
                SetTrackDeleted(canvasIndex.Item1, true);
                if (deletingActiveTrack) App.Scene.ActiveCanvas = GetTimelineCanvas(0, FrameOn);
                m_PreviousShowingFrame = -1;
                FocusFrame(FrameOn);
            }
            ResetTimeline();
        }

        public void MarkLayerAsNotDeleteRefresh(CanvasScript canvas)
        {
            (int, int) canvasIndex = GetCanvasLocation(canvas);
            if (canvasIndex.Item2 != -1)
            {
                SetTrackDeleted(canvasIndex.Item1, false);
                m_PreviousShowingFrame = -1;
                FocusFrame(FrameOn);
            }
            ResetTimeline();
        }

        private void SetTrackDeleted(int trackIndex, bool deleted)
        {
            ApplySparseTimelineEdit(tracks => tracks[trackIndex].Deleted = deleted);
            var paths = m_SparseTimeline.Tracks[trackIndex].Spans
                .Where(span => !span.Value.Deleted)
                .Select(span => span.Value.PathToken).OfType<CameraPathWidget>().Distinct();
            foreach (var path in paths)
            {
                if (deleted)
                {
                    if (path.gameObject.activeSelf && GetAnimationPathLocation(path.Path).Item1 < 0)
                    {
                        m_PathsHiddenByTrackDeletion.Add(path);
                        SetAnimationPathActive(path, false);
                    }
                }
                else if (m_PathsHiddenByTrackDeletion.Remove(path))
                {
                    SetAnimationPathActive(path, true);
                }
            }
        }

        private void SetAnimationPathActive(CameraPathWidget path, bool active)
        {
            if (active) path.gameObject.SetActive(true);
            TiltMeterScript.m_Instance.AdjustMeterWithWidget(path.GetTiltMeterCost(), up: active);
            if (!active) path.gameObject.SetActive(false);
            RefreshMotionPathControls();
            WidgetManager.m_Instance.ValidateCurrentCameraPath();
            if (active) App.Switchboard.TriggerCameraPathCreated();
            else App.Switchboard.TriggerCameraPathDeleted();
        }

        public int GetTimelineLength()
        {
            EnsureSparseTimeline();
            return m_CachedTimelineLength;
        }

        public void ResetTimeline()
        {
            Profiler.BeginSample("OB_ANIM_SCALE.StructuralTimelineRefresh");
            InvalidateTimelineProjection();
            m_PerformanceStats?.RecordTimelineReset();
            UpdateNodes();
            UpdateTimelineSlider();
            UpdateTimelineNob();
            UpdateTrackScroll();
            UpdateUI();
            App.Scene.TriggerLayersUpdate();
            Profiler.EndSample();
        }

        private void RefreshTimelineScroll()
        {
            UpdateNodes();
            UpdateTimelineSlider();
            UpdateTrackScroll();
            UpdateUI(updateTimelineLayout: false);
        }

        private void RefreshTimelineOccupancy()
        {
            InvalidateDrawingOccupancy();
            UpdateNodes();
            UpdateUI(updateTimelineLayout: false);
        }

        private void UpdateNodes()
        {
            Profiler.BeginSample("OB_ANIM_SCALE.VisibleTimelineCells");
            const float frameSpacing = 0.1971429f;
            int timelineLength = GetTimelineLength();
            int poolSize = Math.Max(1, m_TimelineFramePoolSize);
            int firstVisibleFrame = GetFirstPooledTimelineFrame(timelineLength, poolSize);

            while (frameNotchesWidget.transform.childCount < poolSize)
            {
                Instantiate(timelineNotchPrefab, frameNotchesWidget.transform, false);
            }
            for (int slot = 0; slot < frameNotchesWidget.transform.childCount; slot++)
            {
                Transform notch = frameNotchesWidget.transform.GetChild(slot);
                int frameIndex = firstVisibleFrame + slot;
                bool visible = slot < poolSize && frameIndex < timelineLength;
                notch.gameObject.SetActive(visible);
                if (!visible) continue;
                notch.localPosition = new Vector3(frameIndex * frameSpacing, 0, 0.0087f);
                notch.FindChild("Num").GetComponent<TextMeshPro>().text = $"{frameIndex + 1}";
            }

            List<int> activeTrackIndexes = ActiveTrackIndexes();
            (int, int) activeCanvasLocation = GetCanvasLocation(App.Scene.ActiveCanvas);

            foreach (GameObject trackNodes in trackNodesWidget)
            {
                trackNodes.SetActive(false);
            }

            int start = Math.Clamp(-m_TrackScrollOffset, 0, activeTrackIndexes.Count);
            int end = Math.Min(start + trackNodesWidget.Count, activeTrackIndexes.Count);
            for (int localIndex = 0; localIndex < end - start; localIndex++)
            {
                int activeTrackIndex = start + localIndex;
                if (activeTrackIndex < 0 || activeTrackIndex >= activeTrackIndexes.Count) continue;

                int scrolledTrack = activeTrackIndexes[activeTrackIndex];
                if (scrolledTrack < 0 || scrolledTrack >= Timeline.Count) continue;

                int trackFrameCount = Timeline[scrolledTrack].Frames.Count;
                if (trackFrameCount > 0)
                {
                    trackNodesWidget[localIndex].SetActive(true);
                    Transform trackTransform = trackNodesWidget[localIndex].transform;
                    while (trackTransform.childCount < poolSize)
                    {
                        GameObject newFrame = Instantiate(
                            frameButtonPrefab, trackTransform, false);
                        newFrame.transform.localScale = new Vector3(0.16175f, 0.16175f, 0.16175f);
                    }

                    for (int slot = 0; slot < trackTransform.childCount; slot++)
                    {
                        Transform frameWrapper = trackTransform.GetChild(slot);
                        Transform frameButton = frameWrapper.GetChild(0);
                        int frameIndex = firstVisibleFrame + slot;
                        bool frameExists = slot < poolSize && frameIndex < trackFrameCount;
                        frameWrapper.gameObject.SetActive(frameExists);
                        if (!frameExists) continue;
                        frameWrapper.localPosition = new Vector3(
                            frameIndex * frameSpacing, 0, -0.029f);

                        foreach (Transform buttonState in frameButton)
                        {
                            buttonState.gameObject.SetActive(false);
                        }
                        frameButton.GetComponent<FrameButton>().SetButtonCoordinate(
                            scrolledTrack, frameIndex);

                        bool filled = GetFrameFilled(scrolledTrack, frameIndex);
                        bool backwardsConnect = frameIndex > 0 &&
                            FramesShareSpan(scrolledTrack, frameIndex, frameIndex - 1);
                        bool forwardConnect = frameIndex < trackFrameCount - 1 &&
                            FramesShareSpan(scrolledTrack, frameIndex, frameIndex + 1);
                        frameButton.GetChild(Convert.ToInt32(filled)).gameObject.SetActive(true);

                        int backBox = 6;
                        frameButton.GetChild(backBox).gameObject.SetActive(true);

                        Color backColor;
                        if (filled)
                        {
                            if (Timeline[scrolledTrack].Frames[frameIndex].Canvas == App.Scene.ActiveCanvas)
                            {
                                backColor = new Color(150 / 255f, 150 / 255f, 150 / 255f);
                            }
                            else
                            {
                                backColor = Color.black;
                            }
                        }
                        else
                        {
                            if (activeCanvasLocation.Item1 == scrolledTrack && frameIndex == FrameOn)
                            {
                                backColor = new Color(150 / 255f, 150 / 255f, 150 / 255f);
                            }
                            else
                            {
                                backColor = Color.black;
                            }
                        }

                        frameButton.GetChild(backBox).gameObject.GetComponent<SpriteRenderer>().color = backColor;
                        frameButton.GetChild(backBox + 1).gameObject.GetComponent<SpriteRenderer>().color = backColor;
                        frameButton.GetChild(backBox + 2).gameObject.GetComponent<SpriteRenderer>().color = backColor;

                        if (backwardsConnect)
                        {
                            frameButton.GetChild(Convert.ToInt32(filled) + 2).gameObject.SetActive(true);
                            frameButton.GetChild(backBox + 1).gameObject.SetActive(true);
                        }

                        if (forwardConnect)
                        {
                            frameButton.GetChild(Convert.ToInt32(filled) + 4).gameObject.SetActive(true);
                            frameButton.GetChild(backBox + 2).gameObject.SetActive(true);
                        }
                    }
                }
            }
            Profiler.EndSample();
        }

        private int GetFirstPooledTimelineFrame(int timelineLength, int poolSize)
        {
            if (timelineLength <= poolSize) return 0;
            int firstFrame = Mathf.FloorToInt(m_TimelineOffset / m_SliderFrameSize) - 1;
            return Math.Clamp(firstFrame, 0, timelineLength - poolSize);
        }

        public void UpdateTrackScroll(int scrollOffset, float scrollHeight)
        {
            m_TrackScrollOffset = scrollOffset;
            for (int i = 0; i < timelineFrameObjects.Count; i++)
            {
                GameObject frameWrapper = timelineFrameObjects[i].transform.GetChild(0).gameObject;

                for (int c = 0; c < frameWrapper.transform.GetChildCount(); c++)
                {
                    GameObject frameObject = frameWrapper.transform.GetChild(c).gameObject;
                    Vector3 thisPos = frameObject.transform.localPosition;
                    thisPos.y = -scrollOffset * m_FrameOffset;
                    frameObject.transform.localPosition = thisPos;

                    int thisFrameOffset = c + scrollOffset;
                    if (thisFrameOffset >= 7 || thisFrameOffset < 0)
                    {
                        frameObject.SetActive(false);
                    }
                    else
                    {
                        frameObject.SetActive(true);
                    }
                }
            }
        }

        public void UpdateTrackScroll()
        {
            int scrollOffsetLocal = m_TrackScrollOffset;
            for (int i = 0; i < timelineFrameObjects.Count; i++)
            {
                GameObject frameWrapper = timelineFrameObjects[i].transform.GetChild(0).gameObject;

#if UNITY_EDITOR
                EditorGUIUtility.PingObject(frameWrapper);
#endif
                for (int c = 0; c < frameWrapper.transform.GetChildCount(); c++)
                {
                    GameObject frameObject = frameWrapper.transform.GetChild(c).gameObject;

                    Vector3 thisPos = frameObject.transform.localPosition;
                    thisPos.y = -scrollOffsetLocal * m_FrameOffset;
                    frameObject.transform.localPosition = thisPos;

                    int thisFrameOffset = c + scrollOffsetLocal;

                    if (thisFrameOffset >= 7 || thisFrameOffset < 0)
                    {
                        frameObject.SetActive(false);
                    }
                    else
                    {
                        frameObject.SetActive(true);
                    }
                }
            }
        }

        public void UpdateTimelineSlider()
        {
            float meshLength = timelineRef.GetComponent<TimelineSlider>().m_MeshScale.x;
            for (int t = 0; t < timelineField.transform.childCount; t++)
            {
                Transform trackT = timelineField.transform.GetChild(t);
                Vector3 newPosition;
                Quaternion quaternion;
                trackT.GetLocalPositionAndRotation(out newPosition, out quaternion);

                newPosition.x = (-m_TimelineOffset * meshLength) - 0.8f; // 1.64567f is mesh length; -0.8f is the X position on the prefab
                                                                         // TODO: probably need to get a global for this...
                trackT.localPosition = newPosition;
                trackT.localRotation = quaternion;

                for (int f = 0; f < trackT.transform.childCount; f++)
                {
                    Vector3 nodeVector = trackT.GetChild(f).transform.position;
                    Vector3 relativePosition = timelineField.transform.InverseTransformPoint(nodeVector);

                    trackT.GetChild(f).gameObject.SetActive(relativePosition.x >= -0.85f && relativePosition.x <= 0.85f);
                }
            }
        }

        // Squash and duplicate read the source points directly. Iterating their
        // inputs must not start an interactive edit on each background frame.
        private CanvasScript ResolveCopySource(int track, int frame)
        {
            var canvas = Timeline[track].Frames[frame].Canvas;
            return canvas != null ? canvas : GetOrCreateContentCanvas(track, frame);
        }

        // Newly read drawings may still have their strokes in memory without a Canvas.
        // Attach only when an edit needs the drawing. Scrubbing stays read-only.
        private CanvasScript ResolveEditingCanvas(int track, int frame)
        {
            var target = Timeline[track].Frames[frame];
            if ((m_ImmGripLayer != null && (m_ImmPresentedFrame != frame || App.ActiveCanvas != target.Canvas)) ||
                (m_ImmPaintEdit != null && (m_ImmPaintEdit.Frame != frame ||
                 m_ImmPaintEdit.Drawing.Canvas != target.Canvas))) LeaveImmPaintFrame();
            if (target.Canvas != null)
            {
                RestoreDeferredCanvas(target.Canvas, Timeline[track].Id, frame);
                return target.Canvas;
            }
            if (Timeline[track].Visible && !target.Deleted && !Timeline[track].Deleted &&
                m_Drawings.TryGet(target.DrawingId, out var drawing) && drawing.HasUnmaterializedContent)
            {
                var canvas = AttachStoredDrawing(drawing, Timeline[track].Id, true, frame);
                RebuildFrameCoordinateAdapter(bindingNativePaint: m_ImmPaintEdit != null);
                return canvas;
            }
            return GetOrCreateContentCanvas(track, frame);
        }

        public void SelectTimelineFrame(int trackNum, int frameNum)
        {
            if (!IsTimelineLocationValid(trackNum, frameNum)) return;

            App.Scene.ActiveCanvas = ResolveEditingCanvas(trackNum, frameNum);
            m_FrameOn = Math.Clamp((int)frameNum, 0, Timeline[trackNum].Frames.Count - 1);
            FocusFrame(frameNum);
            RefreshMotionPathControls();
            UpdateNodes();
            UpdateTimelineNob();
        }

        public void UpdateTimelineNob()
        {
            float newVal = (float)(m_FrameOn - 0.01) * m_SliderFrameSize - m_TimelineOffset;

            if (newVal >= 0.9f)
            {
                m_TimelineOffset += newVal - 0.9f;
            }

            if (newVal <= 0.1f)
            {
                m_TimelineOffset += newVal - 0.1f;
            }

            float max = m_SliderFrameSize * (float)GetTimelineLength() - 1;
            m_TimelineOffset = Math.Clamp(m_TimelineOffset, 0, max < 0 ? 0 : max);

            float clampedval = (float)newVal;
            clampedval = Math.Clamp(clampedval, 0, 1);
            timelineRef.GetComponent<TimelineSlider>().SetSliderValue(clampedval);
        }

        public void updateFrameInfo()
        {
            float adjustedFrameOn = Math.Min(m_FrameOn + 1, GetTimelineLength());
            textRef.GetComponent<TextMeshPro>().text = (adjustedFrameOn.ToString("0")) + " / " + GetTimelineLength();
        }

        public void UpdateUI(bool timelineInput = false, bool updateTimelineLayout = true)
        {
            updateFrameInfo();
            float previousTimelineOffset = m_TimelineOffset;
            if (!timelineInput) UpdateTimelineNob();
            bool viewportChanged = !Mathf.Approximately(
                previousTimelineOffset, m_TimelineOffset);
            if (viewportChanged) UpdateNodes();
            if (updateTimelineLayout || viewportChanged)
            {
                UpdateTimelineSlider();
            }

            deleteFrameButton.GetComponent<RemoveKeyFrameButton>().SetButtonAvailable(
                App.Scene.ActiveCanvas != null && App.Scene.ActiveCanvas != Timeline[0].Frames[0].Canvas &&
                GetFrameFilled(App.Scene.ActiveCanvas)
            );
        }

        public void focusFrameNum(int frameNum)
        {
            FocusFrame(frameNum);
        }

        public IEnumerable<CanvasScript> ResidentDrawingCanvases => m_Drawings.Canvases
            .Concat(m_EmptyCanvases).Concat(m_PendingEmptyCanvasDestruction);

        public bool IsCanvasVisibleAtCurrentFrame(CanvasScript canvas)
        {
            return GetVisibleCanvasesAtFrame(FrameOn, includeEmptyCanvases: true).Contains(canvas);
        }

        private HashSet<CanvasScript> GetVisibleCanvasesAtFrame(
            int frameIndex, bool includeEmptyCanvases = false)
        {
            EnsureSparseTimeline();
            var visibleCanvases = new HashSet<CanvasScript>();
            for (int trackIndex = 0; trackIndex < m_SparseTimeline.Tracks.Count; trackIndex++)
            {
                AnimationTimelineModel.Track track = m_SparseTimeline.Tracks[trackIndex];
                if (!track.Visible || track.Deleted ||
                    !track.TryResolve(frameIndex, out AnimationTimelineModel.Span span))
                {
                    continue;
                }

                CanvasScript canvas = GetCanvasForDrawing(span.Value.DrawingId);
                if (span.Value.DrawingId.IsEmpty && includeEmptyCanvases)
                    canvas = Timeline[trackIndex].Frames[frameIndex].Canvas;
                if (!span.Value.Deleted && canvas != null)
                {
                    visibleCanvases.Add(canvas);
                }
            }
            return visibleCanvases;
        }

        internal void SuspendCanvasSounds(CanvasScript canvas)
        {
            EnsureDrawingContentIndex();
            if (!m_CanvasWidgets.TryGetValue(canvas, out var widgets)) return;
            foreach (var widget in widgets)
            {
                if (widget is SoundClipWidget sound && sound != null && sound.isActiveAndEnabled)
                    sound.SoundClipController?.SuspendForCanvas();
            }
        }

        private void SetCanvasActive(CanvasScript canvas, bool active)
        {
            if (canvas == null || canvas.gameObject.activeSelf == active ||
                (active && m_ImmSuppressedCanvases.Contains(canvas))) return;
            m_PerformanceStats?.RecordCanvasVisibilityRequest();
            App.Scene.SetCanvasVisibility(canvas, active);
        }

        private void ApplyDifferentialFrameVisibility(int previousFrame, int nextFrame)
        {
            HashSet<CanvasScript> previousCanvases = GetVisibleCanvasesAtFrame(previousFrame);
            HashSet<CanvasScript> nextCanvases = GetVisibleCanvasesAtFrame(nextFrame);
            var canvasesToHide = new List<CanvasScript>();
            var canvasesToShow = new List<CanvasScript>();
            AnimationSetDiff.GetChanges(
                previousCanvases, nextCanvases, canvasesToHide, canvasesToShow);

            foreach (CanvasScript canvas in canvasesToHide)
            {
                SetCanvasActive(canvas, false);
            }
            foreach (CanvasScript canvas in canvasesToShow)
            {
                SetCanvasActive(canvas, true);
            }
        }

        private void ApplyFullFrameVisibility(int frameIndex, bool includeEmptyCanvases = true)
        {
            HashSet<CanvasScript> visibleCanvases = GetVisibleCanvasesAtFrame(
                frameIndex, includeEmptyCanvases);
            foreach (CanvasScript canvas in m_Drawings.Canvases
                .Concat(includeEmptyCanvases ? m_EmptyCanvases : Enumerable.Empty<CanvasScript>())
                .Where(canvas => canvas != null)
                .Distinct())
            {
                SetCanvasActive(canvas, visibleCanvases.Contains(canvas));
            }
        }

        private void ApplyLegacyFrameVisibility(int frameIndex)
        {
            for (int i = 0; i < GetTimelineLength(); i++)
            {
                if (i != frameIndex) HideFrame(i, frameIndex);
            }
            ShowFrame(frameIndex);
        }

        private FrameDrawingProxyCompatibility ClassifyDrawingForProxy(
            FrameDrawing drawing, bool hasAnimatedPath)
        {
            if (m_ProxyCompatibility.TryGetValue(
                    drawing.Id, out var cachedCompatibility) &&
                cachedCompatibility.Revision == drawing.ContentRevision)
            {
                return cachedCompatibility.Compatibility;
            }
            EnsureDrawingContentIndex();
            IEnumerable<Stroke> strokes = m_CanvasStrokes.TryGetValue(
                drawing.Canvas, out HashSet<Stroke> drawingStrokes)
                ? drawingStrokes
                : Enumerable.Empty<Stroke>();
            IEnumerable<GrabWidget> widgets = m_CanvasWidgets.TryGetValue(
                drawing.Canvas, out HashSet<GrabWidget> drawingWidgets)
                ? drawingWidgets
                : Enumerable.Empty<GrabWidget>();
            FrameDrawingProxyCompatibility compatibility = FrameDrawingProxyClassifier.Classify(
                drawing, strokes, widgets, hasAnimatedPath, supportsAnimatedPath: true);
            m_ProxyClassificationCount++;
            m_ProxyCompatibility[drawing.Id] = (drawing.ContentRevision, compatibility);
            return compatibility;
        }

        private void ApplyPlaybackProxyVisibility(int frameIndex)
        {
            m_PlaybackProxies ??= new FrameDrawingPlaybackProxyController();
            m_PlaybackProxies.BeginFrame();
            m_ProxyVisibleEntries.Clear();
            m_ProxyIneligibleDrawings.Clear();
            for (int trackIndex = 0; trackIndex < m_SparseTimeline.Tracks.Count; trackIndex++)
            {
                AnimationTimelineModel.Track track = m_SparseTimeline.Tracks[trackIndex];
                if (!track.Visible || track.Deleted ||
                    !track.TryResolve(frameIndex, out AnimationTimelineModel.Span span) ||
                    span.Value.Deleted || span.Value.DrawingId.IsEmpty ||
                    !m_Drawings.TryGet(span.Value.DrawingId, out FrameDrawing drawing) || drawing.Canvas == null)
                {
                    continue;
                }
                bool eligible = ClassifyDrawingForProxy(
                    drawing, hasAnimatedPath: span.Value.PathToken != null).IsEligible;
                m_ProxyVisibleEntries.Add((track.Id, drawing));
                if (!eligible || (ImmPlaybackEnabled && IsImmCandidate(trackIndex)))
                    m_ProxyIneligibleDrawings.Add(drawing.Id);
            }

            foreach (var entry in m_ProxyVisibleEntries)
            {
                bool useProxy = !m_ProxyIneligibleDrawings.Contains(entry.Drawing.Id) &&
                    m_PlaybackProxies.TryShow(entry.TrackId, entry.Drawing, out _);
                SetCanvasActive(entry.Drawing.Canvas, !useProxy);
            }
            m_PlaybackProxies.EndFrame();
            m_ProxyVisibilityApplied = m_PlaybackProxies.VisibleProxyCount > 0;
        }

        private void RestoreCanvasPlaybackRendering()
        {
            if (!m_ProxyVisibilityApplied) return;
            m_PlaybackProxies?.HideAll();
            m_ProxyVisibilityApplied = false;
            ApplyFullFrameVisibility(FrameOn, includeEmptyCanvases: false);
        }

        private bool IsAuthoringDrawingDirty =>
            !m_AuthoringDrawingId.IsEmpty &&
            m_Drawings.TryGet(m_AuthoringDrawingId, out FrameDrawing drawing) &&
            drawing.ContentRevision != m_AuthoringBaselineRevision;

        private void BindAuthoringCanvas(CanvasScript canvas)
        {
            EnsureMemorySubscriptions();
            if (canvas == null || !m_Drawings.TryGet(canvas, out FrameDrawing drawing))
            {
                CommitAuthoringDrawing();
                return;
            }
            if (drawing.Id == m_AuthoringDrawingId) return;
            CommitAuthoringDrawing();
            m_AuthoringDrawingId = drawing.Id;
            m_AuthoringBaselineRevision = drawing.ContentRevision;
        }

        private void CommitAuthoringDrawing()
        {
            m_AuthoringDrawingId = default;
            m_AuthoringBaselineRevision = 0;
        }

        internal static bool TryRetainForAnimation(out ImmPlayerManager manager, out NativeImmRenderer renderer) =>
            TryRetainForAnimation(out manager, out renderer, out _);

        private static bool TryRetainForAnimation(out ImmPlayerManager manager, out NativeImmRenderer renderer,
            out string error)
        {
            manager = null;
            renderer = null;
            error = null;
            if (!(UnityEngine.Rendering.GraphicsSettings.currentRenderPipeline is UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset))
            {
                error = "IMM playback requires the Universal Render Pipeline.";
                return false;
            }
            // The camera can arrive later during startup. Retry automatically.
            var camera = App.VrSdk?.GetVrCamera();
            if (camera == null) return false;
            var player = ImmPlayerManager.Instance;
            if (!player.IsInitialized && !player.Initialize())
            {
                error = "IMM player initialization failed.";
                return false;
            }
            renderer = NativeImmRenderer.Retain(camera, player);
            manager = player;
            return true;
        }

        private void InvalidateImmStructure()
        {
            m_ImmStructureDirty = true;
            // A native drawing can be visible before it has a canvas to suppress.
            if (m_ImmPresentedFrame < 0) return;

            // A camera can render before LateUpdate projects the new timeline. Retire
            // removed, hidden or reordered native layers immediately. An unrelated
            // canvas-only edit can keep displaying the current native frame.
            int index = 0;
            foreach (var track in m_SparseTimeline.Tracks)
            {
                if (!m_ImmSnapshots.TryGetValue(track.Id, out var snapshot)) continue;
                if (!track.Visible || track.Deleted || m_ImmLayers[index] != snapshot.Layer)
                {
                    HideImmTrack();
                    return;
                }
                ++index;
            }
            if (index != m_ImmLayers.Length) HideImmTrack();
        }

        private bool IsImmCandidate(int index) => m_ImmPaintTrackIndex == -1 || index == m_ImmPaintTrackIndex;

        // The document follows the scene. Each track follows its exposed canvas, so
        // moving on a path never bakes a pose into the editable points or media.
        private bool TryGetImmPose(AnimationDrawingId id, out CanvasScript canvas, out ImmAuthoringTransform pose)
        {
            pose = default;
            canvas = null;
            if (!m_Drawings.TryGet(id, out var drawing)) return false;
            canvas = drawing.Canvas;
            if (canvas == null)
            {
                if (!(drawing.UnmaterializedPose is TrTransform stored)) return false;
                pose = ImmAnimationTrackSnapshot.ToImmPose(stored.translation, stored.rotation, stored.scale);
                return pose.IsFinite();
            }
            if (canvas.transform.parent != App.Scene.transform) return false;
            var local = canvas.transform;
            var scale = local.localScale;
            if (!Mathf.Approximately(scale.x, scale.y) || !Mathf.Approximately(scale.x, scale.z))
                return false;
            pose = ImmAnimationTrackSnapshot.ToImmPose(local, scale.x);
            return pose.IsFinite();
        }

        private bool CanProjectImmPoses(AnimationTimelineModel.Track track, ImmAnimationTrackSnapshot snapshot)
        {
            foreach (var span in track.Spans)
            {
                if (snapshot.Frames[span.StartFrame] != 0 &&
                    !TryGetImmPose(span.Value.DrawingId, out _, out _))
                {
                    ReportImmFallback(track.Id, span.StartFrame, "Canvas needs a valid pose and uniform scale under the scene.");
                    return false;
                }
            }
            return true;
        }

        private void RefreshImmSnapshots()
        {
            EnsureDrawingContentIndex();
            m_ImmSourceDrawingIds.Clear();
            m_ImmHasWidgetCandidates = false;
            // A deferred track cannot take part in this geometry verification. Discard
            // its cached snapshot so a compound Undo cannot bring stale paint back.
            if (m_VerifyImmGeometry) m_ImmEditingSnapshots.Clear();
            var snapshots = new Dictionary<int, ImmAnimationTrackSnapshot>();
            var layers = new List<ImmLivePaintTrack.Layer>();
            var tracks = m_SparseTimeline.Tracks;
            for (int index = 0; index < tracks.Count; ++index)
            {
                var track = tracks[index];
                if (!IsImmCandidate(index) || !track.Visible || track.Deleted) continue;
                // Watch rejected tracks too. Removing their last incompatible stroke or
                // widget can make them eligible without changing the timeline structure.
                bool editing = false;
                foreach (var span in track.Spans)
                {
                    m_ImmSourceDrawingIds.Add(span.Value.DrawingId);
                    if (m_ImmMediaEdits.Count != 0 && m_ImmMediaEdits.ContainsKey(span.Value.DrawingId))
                        editing = true;
                }

                m_ImmSnapshots.TryGetValue(track.Id, out var previous);
                if (editing)
                {
                    // Let the canvas show every intermediate value. Retain the immutable
                    // pixels and PCM so a pose or gain edit need not decode them again.
                    if (previous != null && !m_VerifyImmGeometry) m_ImmEditingSnapshots[track.Id] = previous;
                    m_ImmHasWidgetCandidates = true;
                    continue;
                }
                if (previous == null && m_ImmEditingSnapshots.TryGetValue(track.Id, out previous))
                    m_ImmEditingSnapshots.Remove(track.Id);
                if (!ImmAnimationTrackSnapshot.TryCreate(track,
                        id => m_Drawings.TryGet(id, out var drawing) ? drawing : null,
                        GetImmStrokes, HasImmWidgetContent, out var snapshot, previous,
                        m_VerifyImmGeometry ? MarkDrawingContentChanged : null, m_ImmRecolor,
                        m_ImmStrokeMembership, m_ImmStrokeChanges, m_ImmCrops, m_CachedTimelineLength,
                        GetImmWidgets, ReportImmFallback) || !CanProjectImmPoses(track, snapshot)) continue;
                if (m_ImmFallbacks.Remove(track.Id))
                    Debug.Log($"[OB_IMM_ANIMATION] Track {index + 1} is eligible for IMM preview again.");

                // While stopped, the canvas owns the entire gesture. On resume the full
                // projection checks compatibility first, then applies only the final poses.
                // If any slot fails, retain the fresh layer and SetTracks below replaces it.
                if (m_ImmPlayer != null && previous != null && previous.Layer != snapshot.Layer &&
                    layers.Count < m_ImmLayers.Length && m_ImmLayers[layers.Count] == previous.Layer &&
                    snapshot.TryReuseLayer(previous, m_ImmPlayer))
                    m_ImmLayers[layers.Count] = snapshot.Layer;
                snapshots.Add(track.Id, snapshot);
                layers.Add(snapshot.Layer);
            }
            // An edit to a canvas-only track should not hide or seek the shared document.
            // Compare in timeline order so reordering layers still changes the projection.
            bool changed = !layers.SequenceEqual(m_ImmLayers);
            m_ImmSnapshots = snapshots;
            if (m_ImmMediaEdits.Count == 0) m_ImmEditingSnapshots.Clear();
            if (changed)
            {
                m_ImmLayers = layers.ToArray();
                if (m_ImmLayerPoses.Length != m_ImmLayers.Length)
                    m_ImmLayerPoses = new ImmAuthoringTransform[m_ImmLayers.Length];
            }
            m_ImmTrackedIndex = m_ImmPaintTrackIndex;
            m_ImmStructureDirty = false;
            m_ImmRecolor = default;
            m_ImmStrokeMembership = default;
            m_ImmStrokeChanges = null;
            m_ImmCrops = null;
            m_ImmDrawingDirty = false;
            m_VerifyImmGeometry = false;
            if (changed && m_ImmLayers.Length != 0 && m_ImmPlayer != null)
            {
                ReportImmPlaybackError();
                m_ImmPlayer.SetTracks(m_ImmLayers);
            }
        }

        // While paused, selected strokes draw on the selection canvas. Keep the last
        // native drawing so a recolor can update it once those strokes return home.
        private bool IsEditingImmSelection()
        {
            var selection = SelectionManager.m_Instance;
            return selection != null && selection.SelectedStrokes.Any(stroke =>
                stroke.m_PreviousCanvas != null && m_Drawings.TryGet(stroke.m_PreviousCanvas, out var drawing) &&
                m_ImmSourceDrawingIds.Contains(drawing.Id));
        }

        private bool TryGetPaintTarget(int trackIndex, int frame, out int trackId, out FrameDrawing drawing)
        {
            trackId = default;
            drawing = null;
            if (GetChanging() || Timeline == null) return false;
            EnsureSparseTimeline();
            if (!m_SparseTimeline.TryResolve(trackIndex, frame, out var span) || span.Value.Deleted ||
                !m_Drawings.TryGet(span.Value.DrawingId, out drawing)) return false;
            var track = m_SparseTimeline.Tracks[trackIndex];
            trackId = track.Id;
            return !track.Deleted && track.Visible &&
                (drawing.Canvas == null || !SelectionReferencesCanvas(drawing.Canvas));
        }

        // Only the hidden IMM preview seeks. Never move the timeline, attach a
        // canvas or queue an edit to run later against a different revision.
        internal string RecolorFrameAt(int trackIndex, int frame, Vector3 point, float radius, Color color)
        {
            if (!ImmPlaybackEnabled || ImmPlaybackError != null || radius < 0 || !float.IsFinite(radius) ||
                !float.IsFinite(point.x) || !float.IsFinite(point.y) || !float.IsFinite(point.z) ||
                m_ImmGripLayer != null || m_ImmPresentedFrame >= 0 ||
                !TryGetPaintTarget(trackIndex, frame, out int trackId, out var drawing))
                return "unavailable";
            if (m_VerifyImmGeometry || m_ImmStructureDirty || m_ImmDrawingDirty ||
                m_ImmTrackedIndex != m_ImmPaintTrackIndex) return "pending";
            if (m_ImmPlayer == null || !m_ImmSnapshots.TryGetValue(trackId, out var snapshot))
                return "unavailable";

            if (!snapshot.TryQueryStrokes(m_ImmPlayer, frame, drawing, point, radius,
                ImmLiveDrawingEdits.QueryShape.Nearest, ref m_ImmPickHits, m_ImmNearest, null, out bool pending))
                return pending ? "pending" : "unavailable";
            if (m_ImmNearest.Count == 0) return "miss";
            var stroke = m_ImmNearest[0];
            m_ImmNearest.Clear();
            return RecolorDrawingStroke(drawing, stroke, color);
        }

        // Edit a held drawing in place. Resolving its timeline canvas would build
        // every brush mesh just to change one stroke's color.
        internal bool RecolorFrameStroke(int trackIndex, int frame, int ordinal, Color color)
        {
            if (ordinal < 0 || !TryGetPaintTarget(trackIndex, frame, out int trackId, out var drawing))
                return false;
            Stroke stroke;
            if (!m_VerifyImmGeometry && !m_ImmStructureDirty && !m_ImmDrawingDirty &&
                m_ImmSnapshots.TryGetValue(trackId, out var snapshot) &&
                snapshot.TryGetStrokeOrder(drawing, out var order))
            {
                if (ordinal >= order.Count) return false;
                stroke = order[ordinal];
            }
            else if (drawing.Canvas != null)
                stroke = GetImmStrokes(drawing.Canvas).ElementAtOrDefault(ordinal);
            else
                stroke = drawing.UnmaterializedStrokes == null ? null :
                    drawing.StoredPaintInMemoryOrder().ElementAtOrDefault(ordinal);

            return RecolorDrawingStroke(drawing, stroke, color) == "changed";
        }

        private static string RecolorDrawingStroke(FrameDrawing drawing, Stroke stroke, Color color)
        {
            if (stroke == null || SymmetryPeerEditing.IsLinked(stroke) ||
                (stroke.m_Type == Stroke.Type.BatchedBrushStroke && stroke.m_BatchSubset?.m_ParentBatch == null) ||
                stroke.Canvas != drawing.Canvas || BrushCatalog.m_Instance.GetBrush(stroke.m_BrushGuid) == null)
                return "unavailable";
            if (drawing.Canvas == null
                ? stroke.m_Type != Stroke.Type.NotCreated || stroke.m_NodeByTime.List == null
                : !stroke.IsDeferredPaint && !stroke.IsGeometryEnabled) return "unavailable";
            if (!RepaintStrokeCommand.WouldRecolor(stroke, color)) return "unchanged";

            var command = drawing.Canvas == null
                ? new RepaintStrokeCommand(stroke, color, drawing.Id)
                : new RepaintStrokeCommand(stroke, color, stroke.m_BrushGuid, stroke.m_BrushSize, recolor: true);
            return SketchMemoryScript.m_Instance.PerformAndRecordCommand(command) ? "changed" : "unavailable";
        }

        internal bool TryPickImmStroke(CanvasScript canvas, Vector3 center, float radius, out Stroke stroke) =>
            TryPickImmStroke(canvas, center, radius, out stroke, out _);

        internal bool TryPickImmStroke(CanvasScript canvas, Vector3 center, float radius, out Stroke stroke,
            out Color color)
        {
            stroke = null;
            color = default;
            if (m_ImmPaintEdit is { } edit && edit.Drawing.Canvas == canvas)
            {
                if (!edit.HasReturnedPaint && CanContinueImmPaint(edit))
                {
                    if (!ImmFramePresented) return true;
                    if (TrySampleStoredPaint(edit, center, radius, out stroke, out color)) return true;
                }
                // Compare returned meshes and the rest of the paint in one picking pass.
                FinishImmPaintEdit();
                return false;
            }
            if (!TryQueryImmStrokes(canvas, center, radius, ImmLiveDrawingEdits.QueryShape.Nearest,
                ref m_ImmPickHits, m_ImmNearest, null, out color)) return false;
            if (m_ImmNearest.Count == 0) return true;
            stroke = m_ImmNearest[0];
            m_ImmNearest.Clear();
            return true;
        }

        private bool TrySampleStoredPaint(ImmPaintEdit edit, Vector3 center, float radius,
            out Stroke stroke, out Color color)
        {
            stroke = null;
            color = default;
            var drawing = edit.Drawing;
            var pose = drawing.Canvas.Pose;
            // Direct drawing queries can include masked originals. A hidden nearest
            // stroke must not occlude visible paint underneath the eyedropper.
            var shape = edit.Masked.Count == 0 ? ImmLiveDrawingEdits.QueryShape.Nearest :
                ImmLiveDrawingEdits.QueryShape.Sphere;
            if (!edit.Snapshot.TryQueryProjection(m_ImmPlayer, edit.Frame, drawing.Id, edit.ProjectedRevision,
                pose.inverse * center, radius / pose.scale, shape, ref m_ImmPickHits, m_ImmNearest,
                null, out bool pending)) return pending;
            int best = -1;
            for (int i = 0; i < m_ImmNearest.Count; ++i)
            {
                if (edit.Masked.Contains(m_ImmNearest[i])) continue;
                if (best < 0 || m_ImmPickHits[i].DistanceSquared < m_ImmPickHits[best].DistanceSquared)
                    best = i;
            }
            var candidate = best >= 0 ? m_ImmNearest[best] : null;
            m_ImmNearest.Clear();
            if (candidate == null) return true;
            if (!candidate.IsDeferredPaint || candidate.Canvas != drawing.Canvas ||
                candidate.m_NodeByTime.List == null ||
                !edit.Snapshot.TrySampleColor(drawing.Id, m_ImmPickHits[best], out color)) return false;
            stroke = candidate;
            return true;
        }

        internal bool TryGetImmStrokeIntersections(CanvasScript canvas, Vector3 center, float radius,
            List<Stroke> matches, ImmStrokeSweep sweep = null)
        {
            if (m_ImmPaintEdit != null && m_ImmPaintEdit.Drawing.Canvas == canvas && sweep != null)
            {
                if (TryTouchStoredPaint(m_ImmPaintEdit, center, radius, matches, sweep)) return true;
                matches.Clear();
                FinishImmPaintEdit();
                sweep.Reset();
                return false;
            }
            if (TryQueryImmStrokes(canvas, center, radius, ImmLiveDrawingEdits.QueryShape.Sphere,
                ref m_ImmSphereHits, matches, sweep, out _)) return true;
            sweep?.Reset();
            return false;
        }

        private bool TryQueryImmStrokes(CanvasScript canvas, Vector3 center, float radius,
            ImmLiveDrawingEdits.QueryShape shape, ref ImmLiveDrawingEdits.StrokeHit[] hits,
            List<Stroke> matches, ImmStrokeSweep sweep, out Color color)
        {
            color = default;
            matches.Clear();
            if (m_ImmPlayer == null || !ImmPlaybackEnabled || Timeline == null || GetChanging() ||
                m_ImmGripLayer != null || m_ImmPresentedFrame >= 0 || m_ImmDrawingDirty ||
                m_ImmStructureDirty || m_SparseTimelineDirty || m_VerifyImmGeometry ||
                m_ImmTrackedIndex != m_ImmPaintTrackIndex || canvas == null ||
                !canvas.gameObject.activeInHierarchy || !m_Drawings.TryGet(canvas, out var drawing) ||
                !m_SparseTimeline.TryGetDrawingLocation(drawing.Id, out var location) ||
                SelectionReferencesCanvas(canvas)) return false;

            int frame = FrameOn;
            var track = m_SparseTimeline.Tracks[location.Item1];
            if (track.Deleted || !track.Visible || !track.TryResolve(frame, out var span) ||
                span.Value.Deleted || span.Value.DrawingId != drawing.Id ||
                !m_ImmSnapshots.TryGetValue(track.Id, out var snapshot) ||
                !TryGetImmPose(drawing.Id, out _, out _)) return false;

            // Editing tools also act on widgets. Keep their normal detection path
            // whenever the canvas could contain a target outside the paint projection.
            bool editing = shape == ImmLiveDrawingEdits.QueryShape.Sphere;
            if (editing && (!m_ContentIndexInitialized ||
                (m_CanvasWidgets.TryGetValue(canvas, out var widgets) && widgets.Count != 0))) return false;

            var pose = canvas.Pose;
            var tip = pose.inverse * center;
            float radiusCS = radius / pose.scale;
            var start = sweep?.Advance(drawing.Id, drawing.ContentRevision, frame, Time.frameCount,
                pose, tip, radiusCS);
            if (!snapshot.TryQueryStrokes(m_ImmPlayer, frame, drawing, tip,
                radiusCS, shape, ref hits, matches, start, out _)) return false;
            foreach (var hit in matches)
            {
                // A detached subset has no canvas. Check it before reading Stroke.Canvas.
                bool valid = hit.m_Type == Stroke.Type.BatchedBrushStroke
                    ? hit.m_BatchSubset?.m_ParentBatch != null && ReferenceEquals(hit.m_BatchSubset.m_Stroke, hit)
                    : !editing;
                if (valid && hit.IsGeometryEnabled && hit.Canvas == canvas) continue;
                matches.Clear();
                return false;
            }
            return editing || matches.Count == 0 || snapshot.TrySampleColor(drawing.Id, hits[0], out color);
        }

        private bool CanContinueImmPaint(ImmPaintEdit edit)
        {
            return !edit.Invalid && IsPaintEditTool && !GetChanging() && ImmPlaybackEnabled &&
                !m_ImmStructureDirty && !m_SparseTimelineDirty && !m_VerifyImmGeometry &&
                m_ImmTrackedIndex == m_ImmPaintTrackIndex && m_ImmPlayer != null &&
                m_ImmPlayer.Error == null && FrameOn == edit.Frame &&
                edit.Drawing.Canvas != null && App.ActiveCanvas == edit.Drawing.Canvas;
        }

        private bool TryStartPaintOnCanvas(Stroke first)
        {
            if (first.m_Type != Stroke.Type.BatchedBrushStroke || first.m_BatchSubset?.m_ParentBatch == null ||
                first.Canvas != App.ActiveCanvas || !m_Drawings.TryGet(first.Canvas, out var drawing) ||
                !m_SparseTimeline.TryGetDrawingLocation(drawing.Id, out var location)) return false;
            int trackId = m_SparseTimeline.Tracks[location.Item1].Id;
            if (!CanOpenImmPaint(drawing, trackId, FrameOn, first)) return false;
            StartImmPaintEdit(drawing, trackId, FrameOn);
            m_ImmPaintEdit.Pending = new List<Stroke> { first };
            return true;
        }

        private static bool CanReleasePaintMeshes(ImmPaintEdit edit)
        {
            if (edit.Pending == null || edit.Pending.Count == 0) return true;
            if (!edit.Snapshot.TryGetStrokeOrder(edit.Drawing, out var order) || order.Count == 0)
                return false;
            // Usually the last stroke is the new one. Imported timestamps can
            // place it earlier. Never release a stroke absent from the native layer.
            foreach (var stroke in edit.Pending)
            {
                if (stroke.m_Type != Stroke.Type.BatchedBrushStroke || stroke.m_BatchSubset?.m_ParentBatch == null ||
                    stroke.Canvas != edit.Drawing.Canvas || stroke.Group != SketchGroupTag.None ||
                    stroke.SymmetryPeerGroup != null || stroke.m_NodeByTime.List == null ||
                    !stroke.IsGeometryEnabled || (order[order.Count - 1] != stroke && !order.Contains(stroke)))
                    return false;
            }
            return true;
        }

        private bool PresentImmPaintEdit(ImmPaintEdit edit)
        {
            // A stroke can finish after BeforeGlobalWork in this Unity frame.
            RefreshEditedPaint(edit);
            if (!CanContinueImmPaint(edit) || !TryGetImmPreview(edit.Frame, false, out var placement))
                return false;
            if (!m_ImmPlayer.PrepareFrame(edit.Frame))
                return !ImmFramePresented && m_ImmPlayer.Error == null &&
                    Time.realtimeSinceStartup - edit.Started < 2f;
            if (!CanReleasePaintMeshes(edit) || !ApplyEditMask(edit) ||
                !m_ImmPlayer.TryPresent(edit.Frame, placement, m_ImmLayerPoses)) return false;
            if (edit.Pending?.Count > 0)
            {
                foreach (var stroke in edit.Pending)
                {
                    TiltMeterScript.m_Instance.AdjustMeter(stroke, up: false);
                    stroke.Uncreate();
                    stroke.IsDeferredPaint = true;
                }
                edit.Pending.Clear();
            }
            m_ImmPresentedFrame = edit.Frame;
            m_ImmReportedError = null;
            m_PresentedImmLayers = m_ImmLayers;
            // The edit canvas stays active for the tool and for strokes returned
            // from the selection. Their originals remain masked in IMM.
            m_ImmPreviewCanvases.Remove(edit.Drawing.Canvas);
            ApplyImmCanvasVisibility();
            return true;
        }

        private bool TryTouchStoredPaint(ImmPaintEdit edit, Vector3 center, float radius,
            List<Stroke> matches, ImmStrokeSweep sweep)
        {
            matches.Clear();
            if (!CanContinueImmPaint(edit)) return false;
            if (!ImmFramePresented) return true; // Waiting for the first native seek.
            if (!ApplyEditMask(edit)) return false;
            var drawing = edit.Drawing;
            var pose = drawing.Canvas.Pose;
            var tip = pose.inverse * center;
            float size = radius / pose.scale;
            var tool = SketchSurfacePanel.m_Instance.ActiveTool;
            bool changesPaint = tool is RepaintTool or TintColorTool or ReshapeTool;
            if (changesPaint && (edit.HasReturnedPaint || SelectionReferencesCanvas(drawing.Canvas))) return false;
            // Tint and Reshape calculate influence at the current tip, not along a sweep.
            var start = tool is TintColorTool or ReshapeTool ? null : sweep.Advance(drawing.Id, edit.SweepRevision, edit.Frame,
                Time.frameCount, pose, tip, size);
            if (!edit.Snapshot.TryQueryProjection(m_ImmPlayer, edit.Frame, drawing.Id, edit.ProjectedRevision,
                tip, size, ImmLiveDrawingEdits.QueryShape.Sphere, ref m_ImmSphereHits, matches, start,
                out bool pending)) return pending;

            // Never act on a hit twice. Queries without CurrentExposure can
            // include masked originals, including deleted and selected strokes.
            matches.RemoveAll(stroke => edit.Masked.Contains(stroke));
            if (matches.Count == 0) return true;
            foreach (var stroke in matches)
            {
                if (!stroke.IsDeferredPaint || stroke.Canvas != drawing.Canvas ||
                    stroke.m_NodeByTime.List == null) return false;
            }
            // Only erase and selection take hits out of the visible native drawing.
            if (changesPaint) return true;
            edit.Masked.UnionWith(matches);
            edit.MaskDirty = true;
            return ApplyEditMask(edit);
        }

        private bool ApplyEditMask(ImmPaintEdit edit)
        {
            if (!edit.MaskDirty) return true;
            bool applied = edit.Masked.Count == 0 ? m_ImmPlayer.ClearGripMasks() :
                edit.Snapshot.TryGetMaskOrdinals(edit.Drawing.Id, edit.Masked, out var indices) &&
                m_ImmPlayer.TrySetGripMasks(edit.Frame, (edit.Snapshot.Layer, indices));
            if (applied) edit.MaskDirty = false;
            return applied;
        }

        private void RefreshEditedPaint(ImmPaintEdit edit)
        {
            if (!edit.Reproject || !CanContinueImmPaint(edit)) return;
            if (edit.HasReturnedPaint || SelectionReferencesCanvas(edit.Drawing.Canvas) ||
                ((edit.MaskDirty || edit.Masked.Count != 0) && !m_ImmPlayer.ClearGripMasks()))
            {
                edit.Invalid = true;
                return;
            }

            // Publish once for the complete command batch, including Undo/Redo.
            // The new projection excludes erased strokes. Old ordinals cannot be reused.
            RefreshImmSnapshots();
            var drawing = edit.Drawing;
            if (!m_ImmSnapshots.TryGetValue(edit.TrackId, out var snapshot) ||
                (uint)edit.Frame >= (uint)snapshot.Frames.Length || snapshot.Frames[edit.Frame] != drawing.Id.Value ||
                !snapshot.HasGripSource(drawing.Id.Value, drawing.ContentRevision))
            {
                edit.Invalid = true;
                return;
            }
            if (edit.Masked.Count != 0 || edit.Pending?.Count > 0)
                edit.SweepRevision = drawing.ContentRevision;
            edit.Masked.Clear();
            edit.MaskDirty = false;
            edit.Reproject = false;
            edit.Snapshot = snapshot;
            edit.ProjectedRevision = drawing.ContentRevision;
            edit.Started = Time.realtimeSinceStartup;
            m_ImmPlayer.PrepareFrame(edit.Frame);
        }

        private void PrepareImmFrame()
        {
            if (m_ImmPaintEdit != null)
            {
                RefreshEditedPaint(m_ImmPaintEdit);
                return;
            }
            FlushImmMediaChanges();
            bool preview = GetChanging();
            // End a cancelled or released grip before pumping a pending revision.
            // Deferred erase and selection masks are owned by the paint edit above.
            if (m_ImmGripLayer != null && (preview || !IsGrippingImmSelection())) HideImmTrack();
            bool changed = m_ImmDrawingDirty;
            if ((!changed && !preview) || !ImmPlaybackEnabled || m_ImmPlayer == null || Timeline == null ||
                m_SparseTimelineDirty || m_ImmStructureDirty || m_ImmTrackedIndex != m_ImmPaintTrackIndex) return;

            // Submit the entire gesture before the native tick. LateUpdate owns the canvas handoff.
            if (changed && (preview || !IsEditingImmSelection())) RefreshImmSnapshots();
            if (m_ImmLayers.Length == 0) return;
            if (preview) m_ImmPlayer.PrepareFrame(FrameOn);
            else if (changed) m_ImmPlayer.Pump();
        }

        private bool TryGetImmPreview(int frame, bool nativePlayback, out Matrix4x4 documentToWorld)
        {
            documentToWorld = App.Scene.transform.localToWorldMatrix;
            int layer = 0;
            bool hasContent = false;
            m_ImmPreviewCanvases.Clear();
            if (frame < 0 || frame >= m_CachedTimelineLength) return false;
            var tracks = m_SparseTimeline.Tracks;
            for (int i = 0; i < tracks.Count; ++i)
            {
                var track = tracks[i];
                if (!m_ImmSnapshots.TryGetValue(track.Id, out var snapshot)) continue;
                // Preserve SetTracks order across blanks and canvas-only tracks.
                if (layer >= m_ImmLayers.Length || m_ImmLayers[layer] != snapshot.Layer) return false;
                int slot = layer++;
                if (snapshot.Frames[frame] == 0)
                {
                    m_ImmLayerPoses[slot] = ImmAuthoringTransform.Identity;
                    continue;
                }
                if (!track.TryResolve(frame, out var span)) return false;
                if (!TryGetImmPose(span.Value.DrawingId, out var canvas, out m_ImmLayerPoses[slot]))
                {
                    // Re-evaluate eligibility if a canvas was reparented or distorted.
                    m_ImmDrawingDirty = true;
                    return false;
                }
                hasContent = true;
                if (canvas == null) continue;
                // On a native clock tick the incoming drawing is still inactive. Confirm
                // presentation before FocusFrame can wake its suspended AudioSources.
                bool enteringFrame = nativePlayback && frame != m_PreviousShowingFrame;
                if (!enteringFrame && !canvas.gameObject.activeSelf &&
                    !m_ImmSuppressedCanvases.Contains(canvas)) return false;
                if (!m_ImmPreviewCanvases.Add(canvas)) return false;
            }
            // A completely blank exposure is still a valid native frame. Keep the clock
            // running across the gap instead of pausing, seeking and restarting the voices.
            return layer == m_ImmLayers.Length && (nativePlayback || hasContent);
        }

        // LateUpdate coalesces notifications from one command (including Split, Undo and Redo)
        // and observes the playhead after Update has advanced it.
        private void LateUpdate()
        {
            CameraPreview?.PrepareCapture();
            // Track switches outside the timeline and playback can also change the active hold.
            if (m_VisibleMotionPath != null || WidgetManager.m_Instance?.CameraPathsVisible == true)
                RefreshMotionPathControls();
            // A stopped playhead has no playback tick. Coalesce knot drag samples before
            // either the canvas or the IMM preview renders the edited path.
            if (!m_Playing && m_EditedPaths.Count != 0)
                EvaluateLayerTransforms(editedOnly: true);
            UpdateImmPlayback();
            if (GetChanging()) RestoreVisibleDrawingCanvases();
            if (CameraPreview != null && CameraPreview.Status != null && GetTimelineLength() > 0)
                CameraPreview.Update(FrameOn, m_Fps);
        }

        private void UpdateImmPlayback()
        {
            var first = m_FirstImmStroke;
            m_FirstImmStroke = null;
            if (m_ImmPaintEdit != null)
            {
                if (PresentImmPaintEdit(m_ImmPaintEdit)) return;
                FinishImmPaintEdit();
            }
            if (!ImmPlaybackEnabled || Timeline == null)
            {
                if (m_ImmTrackedIndex.HasValue) DisposeImmTrack();
                return;
            }

            EnsureSparseTimeline();
            FlushImmMediaChanges();
            FinishImmMediaEdits();
            if (m_ImmStructureDirty || m_ImmTrackedIndex != m_ImmPaintTrackIndex ||
                (m_ImmDrawingDirty && (GetChanging() || !IsEditingImmSelection())))
                RefreshImmSnapshots();
            if (m_ImmLayers.Length == 0)
            {
                if (m_ImmPlayer != null) ReleaseImmPlayer();
                return;
            }
            if (m_ImmPlayer == null)
            {
                if (m_ImmInitializationError != null) return;
                try
                {
                    if (!TryRetainForAnimation(out m_ImmManager, out m_ImmRenderer,
                        out m_ImmInitializationError))
                    {
                        ReportImmPlaybackError();
                        return;
                    }
                    m_ImmPlayer = new ImmLivePaintTrack(m_ImmManager, m_Fps);
                    m_ImmManager.BeforeGlobalWork += PrepareImmFrame;
                    m_ImmPlayer.SetTracks(m_ImmLayers);
                }
                catch (Exception error)
                {
                    m_ImmInitializationError = "IMM playback initialization failed.";
                    ReleaseImmPlayer();
                    ReportImmPlaybackError(error);
                    return;
                }
            }

            if (first != null && TryStartPaintOnCanvas(first))
            {
                if (PresentImmPaintEdit(m_ImmPaintEdit)) return;
                FinishImmPaintEdit();
            }

            // IMM just evaluated this tick. Use its audio clock for every track, including
            // canvas fallbacks. Preserve the fractional frame if the host takes over.
            // Update and LateUpdate see the same unscaled time for this Unity frame.
            if (m_Playing && m_ImmPlayer.TryGetPlaybackFrame(out float audioFrame))
            {
                m_PlaybackStartSeconds = Time.unscaledTimeAsDouble - audioFrame / (double)m_Fps;
                AdvancePlayback(audioFrame, nativePlayback: true);
                return;
            }
            PresentImmFrame(nativePlayback: false);
        }

        // The selection canvas owns the moving geometry. Use the previous
        // projection only if transfers into this selection account for every
        // change to its drawing, and all other exposed layers are current.
        private bool TryPrepareImmGrip(int frame)
        {
            var changes = m_ImmStrokeChanges;
            var selection = SelectionManager.m_Instance;
            if (selection == null || selection.SelectedWidgets.Any() || changes == null ||
                !changes.HasTransfers || changes.MayChangeMembership || m_VerifyImmGeometry ||
                changes.Drawing.ContentRevision != changes.After ||
                changes.After - changes.Before != changes.Strokes.Count) return false;

            ImmAnimationTrackSnapshot source = null;
            foreach (var snapshot in m_ImmSnapshots.Values)
            {
                long id = snapshot.Frames[frame];
                if (id == 0) continue;
                if (!m_Drawings.TryGet(new AnimationDrawingId(id), out var drawing) ||
                    drawing.Canvas == null) return false;
                bool selected = drawing == changes.Drawing;
                if (!snapshot.HasGripSource(id, selected ? changes.Before : drawing.ContentRevision))
                    return false;
                if (selected) source = snapshot;
            }
            if (source == null) return false;
            if (m_ImmGripLayer == source.Layer && m_ImmGripRevision == changes.After &&
                ImmFramePresented) return true;

            // Only scan the selected strokes when installing a new mask.
            if (!changes.Strokes.SetEquals(selection.SelectedStrokes) ||
                !m_ImmPlayer.PrepareFrame(frame) ||
                !source.TryGetGripOrdinals(changes, out var indices) ||
                !m_ImmPlayer.TrySetGripMasks(frame, (source.Layer, indices))) return false;
            m_ImmGripLayer = source.Layer;
            m_ImmGripRevision = changes.After;
            return true;
        }

        private bool IsGrippingImmSelection() =>
            m_ImmStrokeChanges?.HasTransfers == true &&
            m_ImmStrokeChanges.Drawing.Canvas == App.ActiveCanvas &&
            SketchControlsScript.m_Instance != null &&
            SketchControlsScript.m_Instance.IsUserInteractingWithSelectionWidget();

        private void PresentImmFrame(bool nativePlayback)
        {
            int frame = FrameOn;
            bool changing = GetChanging();
            if (changing && m_ImmGripLayer != null) HideImmTrack();
            bool gripping = !changing && IsGrippingImmSelection();
            if ((changing || gripping) && TryGetImmPreview(frame, nativePlayback, out var documentToWorld) &&
                (!gripping || TryPrepareImmGrip(frame)))
            {
                // Hide only canvases represented by this exact frame and presented revision.
                // Native edits publish together. Open Brush still owns editing and Undo.
                if (m_ImmPlayer.TryPresent(frame, documentToWorld, m_ImmLayerPoses))
                {
                    m_ImmPresentedFrame = frame;
                    m_ImmReportedError = null;
                    m_PresentedImmLayers = m_ImmLayers;
                    ApplyImmCanvasVisibility();
                    // SetCanvasActive suspends the original AudioSources before IMM starts.
                    if (m_Playing) m_ImmPlayer.PlayAudio();
                }
                else
                {
                    RestoreImmCanvas();
                    ReportImmPlaybackError();
                }
                return;
            }
            HideImmTrack();
            m_ImmPlayer.Pump();
            ReportImmPlaybackError();
        }

        // Track IDs survive reordering. Log changes once using the visible timeline
        // numbers, without adding a scan or exposing media filenames in player logs.
        private void ReportImmFallback(int trackId, int frame, string reason)
        {
            if (!m_SparseTimeline.TryGetTrackIndex(trackId, out int index)) return;
            var current = (index, frame, reason);
            if (m_ImmFallbacks.TryGetValue(trackId, out var previous) && previous == current) return;
            m_ImmFallbacks[trackId] = current;
            string location = frame < 0 ? "" : $" Frame {frame + 1}.";
            Debug.Log($"[OB_IMM_ANIMATION] Track {index + 1} uses Open Brush playback.{location} {reason}");
        }

        private void ReportImmPlaybackError(Exception cause = null)
        {
            // Waiting for the camera, native load or a seek is normal. Report a failure
            // only once until a frame is presented or the player is released.
            string error = m_ImmInitializationError ?? m_ImmPlayer?.Error;
            if (error == null || error == m_ImmReportedError) return;
            m_ImmReportedError = error;
            Debug.LogWarning($"[OB_IMM_ANIMATION] Using canvas playback. {cause?.Message ?? error}");
            if (ControllerConsoleScript.m_Instance != null)
                ControllerConsoleScript.m_Instance.AddNewLine(
                    "IMM unavailable. Using Open Brush playback.", bNotify: true);
        }

        internal IEnumerable<Stroke> GetDrawingMemoryStrokes(CanvasScript canvas)
        {
            // Layer APIs require editable brush geometry. Do not
            // let them interpret an unbuilt brush as a deleted Undo entry.
            if (m_ImmPaintEdit != null && m_ImmPaintEdit.Drawing.Canvas == canvas)
                FinishImmPaintEdit();
            RestoreDeferredCanvas(canvas);
            return GetOrderedDrawingStrokes(canvas, memoryOnly: true);
        }

        private IEnumerable<Stroke> GetOrderedDrawingStrokes(CanvasScript canvas, bool memoryOnly)
        {
            EnsureDrawingContentIndex();
            if (!m_CanvasStrokes.TryGetValue(canvas, out var indexed)) return Enumerable.Empty<Stroke>();

            // Memory includes hidden strokes for Undo, but never in-progress geometry.
            // Large drawings can cost more to sort than a single pass over memory.
            IEnumerable<Stroke> strokes;
            if (memoryOnly)
            {
                var memory = SketchMemoryScript.m_Instance.GetMemoryList;
                if (indexed.Count > 1 && indexed.Count * Math.Log(indexed.Count, 2) > memory.Count)
                {
                    AnimationPerformanceStats.RecordGlobalStrokeScan();
                    return memory.Where(s => s.Canvas == canvas);
                }
                strokes = indexed.Where(s => s.m_NodeByTime?.List == memory);
            }
            else
            {
                strokes = indexed.Where(ImmAnimationTrackSnapshot.IncludeSourceStroke);
            }

            return FrameDrawing.InMemoryOrder(strokes);
        }

        internal IEnumerable<Stroke> GetImmStrokes(CanvasScript canvas) =>
            GetOrderedDrawingStrokes(canvas, memoryOnly: false);

        // A converted native reference stays registered for Undo. Exclude the hidden
        // source, but keep widgets whose parent canvas is suppressed during playback.
        private static bool IsActiveDrawingWidget(GrabWidget widget, CanvasScript canvas) =>
            widget != null && widget.gameObject.activeSelf && widget.transform.IsChildOf(canvas.transform);

        private bool HasImmWidgetContent(CanvasScript canvas)
        {
            if (!m_CanvasWidgets.TryGetValue(canvas, out var widgets) || widgets.Count == 0)
                return false;

            // Undo can restore a hidden widget without changing canvas membership.
            // Recheck on resume even if every widget is currently hidden.
            m_ImmHasWidgetCandidates = true;
            return widgets.Any(widget => IsActiveDrawingWidget(widget, canvas));
        }

        private IEnumerable<GrabWidget> GetImmWidgets(CanvasScript canvas) =>
            m_CanvasWidgets[canvas].Where(widget => IsActiveDrawingWidget(widget, canvas))
                .OrderBy(widget => widget.transform.GetSiblingIndex());

        private void ApplyImmCanvasVisibility()
        {
            // Swap reusable sets before restoring anything, so SetCanvasActive can expose
            // former layers without briefly waking held canvases on the next frame.
            (m_ImmSuppressedCanvases, m_ImmPreviewCanvases) = (m_ImmPreviewCanvases, m_ImmSuppressedCanvases);
            HashSet<CanvasScript> visible = null;
            bool restoredMedia = false;
            foreach (var canvas in m_ImmPreviewCanvases)
            {
                if (canvas == null || m_ImmSuppressedCanvases.Contains(canvas) ||
                    Timeline == null || GetTimelineLength() == 0) continue;
                visible ??= GetVisibleCanvasesAtFrame(FrameOn);
                if (!visible.Contains(canvas)) continue;
                SetCanvasActive(canvas, true);
                if (m_Playing && m_CanvasWidgets.ContainsKey(canvas)) restoredMedia = true;
            }
            foreach (var canvas in m_ImmSuppressedCanvases) SetCanvasActive(canvas, false);
            // A canvas waking mid-hold has an old transport position. Catch up
            // only cues leaving IMM, without restarting other canvas tracks.
            if (restoredMedia) TriggerCanvasCues(-1, m_ImmPreviewCanvases);
            m_ImmPreviewCanvases.Clear();
        }

        private void RestoreImmCanvas()
        {
            m_ImmPresentedFrame = -1;
            m_ImmGripLayer = null;
            m_PresentedImmLayers = null;
            m_ImmPreviewCanvases.Clear();
            if (m_ImmSuppressedCanvases.Count != 0) ApplyImmCanvasVisibility();
        }

        private void HideImmTrack()
        {
            if (m_ImmPaintEdit != null)
            {
                FinishImmPaintEdit();
                return;
            }
            m_ImmPlayer?.Hide();
            RestoreImmCanvas();
        }

        private void ReleaseImmPlayer()
        {
            if (m_ImmManager != null) m_ImmManager.BeforeGlobalWork -= PrepareImmFrame;
            m_ImmManager = null;
            HideImmTrack();
            m_ImmPlayer?.Dispose();
            m_ImmPlayer = null;
            if (m_ImmRenderer != null) m_ImmRenderer.Release();
            m_ImmRenderer = null;
            m_ImmReportedError = null;
        }

        private void DisposeImmTrack()
        {
            ReleaseImmPlayer();
            m_ImmTrackedIndex = null;
            m_ImmSnapshots.Clear();
            m_ImmFallbacks.Clear();
            m_ImmMediaChanges.Clear();
            m_ImmMediaEdits.Clear();
            m_ImmEditingSnapshots.Clear();
            m_ImmLayers = Array.Empty<ImmLivePaintTrack.Layer>();
            m_ImmLayerPoses = Array.Empty<ImmAuthoringTransform>();
            m_ImmRecolor = default;
            m_ImmStrokeMembership = default;
            m_ImmStrokeChanges = null;
            m_ImmCrops = null;
            m_ImmSourceDrawingIds.Clear();
            m_ImmHasWidgetCandidates = false;
            m_ImmDrawingDirty = false;
            m_VerifyImmGeometry = false;
            m_ImmInitializationError = null;
        }

        private void DisposePlaybackProxies()
        {
            DisposeImmTrack();
            m_PlaybackProxies?.Dispose();
            m_PlaybackProxies = null;
            m_ProxyVisibilityApplied = false;
        }

        private void FocusFrame(
            int frameIndex, bool timelineInput = false, bool forceFullVisibilityRefresh = true,
            bool playbackUpdate = false, bool updateTimelineLayout = true)
        {
            if (!playbackUpdate && !GetChanging() && frameIndex == FrameOn)
                RestoreVisibleDrawingCanvases(refreshFocus: false);
            m_PerformanceStats?.RecordFocusFrame();
            Profiler.BeginSample("OB_ANIM_SCALE.FocusFrame");

            int previousFrame = m_PreviousShowingFrame;
            bool usePlaybackProxies = m_UseDrawingRenderProxies && playbackUpdate;
            if (!usePlaybackProxies && m_ProxyVisibilityApplied)
            {
                forceFullVisibilityRefresh = true;
            }
            Profiler.BeginSample("OB_ANIM_SCALE.FrameVisibility");
            if (!m_UseDifferentialPlayback)
            {
                ApplyLegacyFrameVisibility(frameIndex);
            }
            else if (forceFullVisibilityRefresh || previousFrame < 0)
            {
                ApplyFullFrameVisibility(frameIndex, includeEmptyCanvases: !playbackUpdate);
            }
            else
            {
                ApplyDifferentialFrameVisibility(previousFrame, frameIndex);
            }
            if (usePlaybackProxies)
            {
                ApplyPlaybackProxyVisibility(frameIndex);
            }
            else if (m_ProxyVisibilityApplied)
            {
                RestoreCanvasPlaybackRendering();
            }
            Profiler.EndSample();

            Profiler.BeginSample("OB_ANIM_SCALE.ActiveCanvasRebuild");
            App.Scene.m_LayerCanvases = new List<CanvasScript>();
            for (int i = 0; i < Timeline.Count; i++)
            {
                if (frameIndex >= Timeline[i].Frames.Count) continue;

                if (i == 0)
                {
                    App.Scene.CurrentMainCanvas = Timeline[i].Frames[frameIndex].Canvas;
                    continue;
                }
                CanvasScript canvas = Timeline[i].Frames[frameIndex].Canvas;
                if (canvas != null) App.Scene.m_LayerCanvases.Add(canvas);
            }

            (int, int) previousActiveCanvas = GetCanvasLocation(App.Scene.ActiveCanvas);
            if (previousActiveCanvas.Item1 != -1 && frameIndex < Timeline[previousActiveCanvas.Item1].Frames.Count)
            {
                CanvasScript nextActiveCanvas = Timeline[previousActiveCanvas.Item1].Frames[frameIndex].Canvas;
                if (nextActiveCanvas != null) App.Scene.ActiveCanvas = nextActiveCanvas;
            }
            Profiler.EndSample();

            m_PreviousShowingFrame = frameIndex;
            if (!playbackUpdate)
            {
                // Structural edits can change the duration under a stationary playhead.
                // Playback evaluates the fractional pose separately on every tick.
                if (frameIndex == FrameOn) UpdateLayerTransforms();
                BindAuthoringCanvas(App.Scene.ActiveCanvas);
            }
            UpdateUI(timelineInput, updateTimelineLayout: updateTimelineLayout && !playbackUpdate);
            if (!playbackUpdate) App.Scene.TriggerLayersUpdate();
            Profiler.EndSample();
        }

        public DeleteFrameOperation RemoveKeyFrame(int trackNum = -1, int frameNum = -1)
        {
            using AnimationPerformanceStats.OperationTimer operationTimer =
                AnimationPerformanceStats.MeasureOperation("delete");
            if (!TryGetEditSpan(trackNum, frameNum, out var index, out var span)) return default;
            AnimationTimelineModel.Snapshot previousTimeline = CreateTimelineSnapshot();
            Frame deletedFrame = span.Frame;

            if (deletedFrame.Canvas != null) App.Scene.HideCanvas(deletedFrame.Canvas);
            ApplySparseTimelineEdit(tracks =>
            {
                AnimationTimelineOperations.RemoveSpan(
                    tracks, index.Track, index.Start, span.Duration,
                    NewEmptyFrameValue, IsSparseFrameFilled);
            });

            SelectTimelineFrame(index.Track, Math.Min(index.Start, Timeline[index.Track].Frames.Count - 1));
            ResetTimeline();
            return CompleteDeleteFrameOperation(index, deletedFrame.AnimatedPath, previousTimeline);
        }

        public (int, int) GetFollowingFrameIndex(int trackNum, int frameNum)
        {
            EnsureSparseTimeline();
            return m_SparseTimeline.TryResolve(
                trackNum, frameNum, out AnimationTimelineModel.Span span)
                ? (trackNum, span.EndFrameExclusive)
                : (trackNum, frameNum);
        }

        private bool FramesShareSpan(int trackNum, int firstFrame, int secondFrame)
        {
            EnsureSparseTimeline();
            return m_SparseTimeline.TryResolve(
                    trackNum, firstFrame, out AnimationTimelineModel.Span firstSpan) &&
                m_SparseTimeline.TryResolve(
                    trackNum, secondFrame, out AnimationTimelineModel.Span secondSpan) &&
                firstSpan.StartFrame == secondSpan.StartFrame;
        }

        public int GetTimelineMaxCanvas()
        {
            EnsureSparseTimeline();
            int maxFrame = 0;
            foreach (AnimationTimelineModel.Track track in m_SparseTimeline.Tracks)
            {
                foreach (AnimationTimelineModel.Span span in track.Spans)
                {
                    if (span.EndFrameExclusive - 1 > maxFrame &&
                        IsSparseFrameFilled(span.Value))
                    {
                        maxFrame = span.EndFrameExclusive - 1;
                    }
                }
            }
            return maxFrame;
        }

        public void CleanTimeline()
        {
            HashSet<CanvasScript> previousCanvases = GetDrawingCanvases(Timeline);
            ApplySparseTimelineEdit(tracks =>
            {
                int contentLength = GetSparseTimelineContentLength(tracks);
                foreach (AnimationTimelineModel.EditableTrack track in tracks)
                {
                    if (track.Frames.Count > contentLength)
                    {
                        track.Frames.RemoveRange(
                            contentLength, track.Frames.Count - contentLength);
                    }
                }
            });
            HashSet<CanvasScript> retainedCanvases = GetDrawingCanvases(Timeline);
            previousCanvases.ExceptWith(retainedCanvases);
            DestroyTimelineCanvases(previousCanvases);
        }

        public void FillTimeline()
        {
            int maxTimeline = GetTimelineLength();
            ApplySparseTimelineEdit(tracks => PadSparseTracks(tracks, maxTimeline));
        }

        // Make sure there aren't too many or too few empty frames
        public void FillandCleanTimeline()
        {
            FillTimeline();
            CleanTimeline();
        }

        internal KeyFrameOperation MoveKeyFrameForHistory(bool moveRight, int track, int frame)
        {
            var previousTimeline = CreateTimelineSnapshot();
            try
            {
                var movedTo = MoveKeyFrame(moveRight, track, frame);
                if (movedTo.Item1 < 0) return null;
                var operation = CompleteKeyFrameOperation(movedTo, null, null, previousTimeline, new List<SymmetryMirror>());
                previousTimeline = null; // The operation now owns the snapshot.
                return operation;
            }
            finally
            {
                if (previousTimeline != null) ReleaseTimelineSnapshot(previousTimeline);
            }
        }

        public (int, int) MoveKeyFrame(bool moveRight, int trackNum = -1, int frameNum = -1)
        {
            if (!TryGetEditSpan(trackNum, frameNum, out var index, out var span) ||
                !CanMoveSpan(moveRight, index.Track, span)) return (-1, -1);
            int movedFrame = index.Start;
            bool moved = false;
            ApplySparseTimelineEdit(tracks =>
            {
                moved = AnimationTimelineOperations.MoveSpan(
                    tracks, index.Track, index.Start, span.Duration, moveRight,
                    NewEmptyFrameValue, IsSparseFrameFilled, out movedFrame);
            });
            if (!moved) return (-1, -1);

            (int, int) movedTo = (index.Track, movedFrame);
            SelectTimelineFrame(movedTo.Item1, movedTo.Item2);
            return movedTo;
        }

        // For loading the scene
        // TODO Hidden by overloads
        public void AddKeyFrame(int trackNum)
        {
            (int, int) index = (trackNum, Timeline[trackNum].Frames.Count - 1);
            (int, int) nextIndex = GetFollowingFrameIndex(index.Item1, index.Item2);

            ApplySparseTimelineEdit(tracks =>
            {
                bool insert = nextIndex.Item2 < tracks[nextIndex.Item1].Frames.Count &&
                    IsSparseFrameFilled(tracks[nextIndex.Item1].Frames[nextIndex.Item2]);
                AnimationTimelineOperations.InsertEmptyKey(
                    tracks, nextIndex.Item1, nextIndex.Item2, insert,
                    NewEmptyFrameValue, alignTracks: false);
            });
        }

        public AddFrameOperation AddKeyFrame(int trackNum = -1, int frameNum = -1)
        {
            using AnimationPerformanceStats.OperationTimer operationTimer =
                AnimationPerformanceStats.MeasureOperation("add");
            (int, int) index = (trackNum == -1 || frameNum == -1) ? GetCanvasLocation(App.Scene.ActiveCanvas) : (trackNum, frameNum);
            (int, int) nextIndex = GetFollowingFrameIndex(index.Item1, index.Item2);

            bool append = nextIndex.Item2 >= Timeline[nextIndex.Item1].Frames.Count;
            bool insert = !append && GetFrameFilled(nextIndex.Item1, nextIndex.Item2);
            var insertingAt = append
                ? (nextIndex.Item1, Timeline[nextIndex.Item1].Frames.Count)
                : nextIndex;
            AnimationTimelineOperations.EmptyKeyInsertion insertion = null;
            ApplySparseTimelineEdit(tracks => insertion = AnimationTimelineOperations.InsertEmptyKey(
                tracks, insertingAt.Item1, insertingAt.Item2, insert, NewEmptyFrameValue, alignTracks: true));

            ResetTimeline();
            SelectTimelineFrame(insertingAt.Item1, insertingAt.Item2);

            return new AddFrameOperation
            {
                Location = insertingAt,
                Insertion = insertion,
            };
        }

        public void ReplayAddFrameOperation(AddFrameOperation operation, (int, int) selection, bool forward)
        {
            if (!operation.Succeeded) return;
            if (operation.Insertion.ChangesTimeline)
                ApplySparseTimelineEdit(tracks => operation.Insertion.Replay(tracks, forward));
            SelectTimelineFrame(selection.Item1, selection.Item2);
            ResetTimeline();
        }

        // TODO this is hidden by overload
        public void ExtendKeyFrame(int trackNum)
        {
            (int, int) index = (trackNum, Timeline[trackNum].Frames.Count - 1);
            ApplySparseTimelineEdit(tracks =>
            {
                AnimationTimelineModel.FrameValue value = tracks[index.Item1].Frames[index.Item2];
                tracks[index.Item1].Frames.Insert(index.Item2 + 1, value);
            });
        }

        internal FrameLengthOperation ResizeHoldAt((int Track, int Frame) location, int delta, bool relative)
        {
            // Scrubbing after Undo does not clear Redo. Apply the edit at its original frame.
            if (GetActiveFrameLocation() != location)
                SelectTimelineFrame(location.Track, location.Frame);
            return ResizeHold(location.Track, location.Frame, delta, relative);
        }

        public FrameLengthOperation ExtendKeyFrame(int trackNum = -1, int frameNum = -1) =>
            ResizeHold(trackNum, frameNum, 1, relative: true);

        public FrameLengthOperation ReduceKeyFrame(int trackNum = -1, int frameNum = -1) =>
            ResizeHold(trackNum, frameNum, -1, relative: true);

        private FrameLengthOperation ResizeHold(int track, int frame, int delta, bool relative)
        {
            using AnimationPerformanceStats.OperationTimer operationTimer =
                AnimationPerformanceStats.MeasureOperation(delta > 0 ? "extend" : "reduce");
            if (!TryGetEditSpan(track, frame, out var index, out var span) ||
                delta == 0 || delta <= -span.Duration ||
                (delta > 0 && !GetFrameFilled(index.Track, index.Start))) return default;

            var previousTimeline = CreateTimelineSnapshot();
            ApplySparseTimelineEdit(tracks =>
            {
                if (delta > 0)
                    AnimationTimelineOperations.ExtendSpan(tracks, index.Track, index.Start,
                        span.Duration, NewEmptyFrameValue, IsSparseFrameFilled, delta);
                else
                    AnimationTimelineOperations.ReduceSpan(tracks, index.Track, index.Start,
                        span.Duration, NewEmptyFrameValue, IsSparseFrameFilled, -delta);
            });

            // Step buttons follow the edit. Absolute duration keeps the playhead
            // in place where possible. Normalization may trim a trailing blank.
            int end = Math.Min(index.Start + span.Duration + delta, GetTimelineLength()) - 1;
            float desired = relative ? m_FrameOn + delta : m_FrameOn;
            m_FrameOn = Mathf.Min(Mathf.Max(desired, index.Start), end);
            FocusFrame(FrameOn);
            ResetTimeline();
            return CompleteFrameLengthOperation(index, previousTimeline);
        }

        internal int PlaybackFrameRate => m_Fps;

        internal KeyFrameOperation ImportPaintTracks(
            IReadOnlyList<ImportPaintAnimationCommand.PaintTrack> source, (int Track, int Frame) previous)
        {
            int firstTrack = Timeline.Count;
            int length = GetTimelineLength();
            var before = CreateTimelineSnapshot();
            var added = new List<AnimationTimelineModel.EditableTrack>();
            var stills = new List<AnimationTimelineModel.SparseFrameList>();
            var canvases = new List<CanvasScript>();
            var strokes = new List<Stroke>();
            var stored = new List<AnimationDrawingId>();
            var memory = SketchMemoryScript.m_Instance;
            bool deferGeometry = ImmPlaybackEnabled;
            BaseCommand paths = null;
            int appliedPaths = 0;
            try
            {
                foreach (var track in source)
                {
                    var spans = new List<AnimationTimelineModel.Span>(track.Holds.Count);
                    int start = 0;
                    bool missingMedia = false;
                    bool createdMedia = false;
                    foreach (var hold in track.Holds)
                    {
                        AnimationTimelineModel.FrameValue value;
                        if (hold.CreateWidget != null && !missingMedia)
                        {
                            var canvas = App.Scene.AddCanvas();
                            canvases.Add(canvas);
                            canvas.gameObject.name = track.Name;
                            var widget = hold.CreateWidget(canvas);
                            if (widget == null)
                            {
                                // Every exposure on a media track uses the same file.
                                // Avoid retrying a missing asset at each key.
                                canvases.RemoveAt(canvases.Count - 1);
                                UnityEngine.Object.Destroy(canvas.gameObject);
                                missingMedia = true;
                                if (!createdMedia) break;
                                value = NewEmptyFrameValue();
                            }
                            else
                            {
                                // Awake can precede parenting. Index the final canvas
                                // for occupancy, playback and sound suspension.
                                NotifyWidgetAdded(widget);
                                value = NewDrawingFrameValue(canvas);
                                // A later cue can finish loading before the timeline is installed.
                                if (start > 0) SetCanvasActive(canvas, false);
                                createdMedia = true;
                            }
                        }
                        else if (hold.Strokes == null || hold.Strokes.Count == 0)
                        {
                            value = NewEmptyFrameValue();
                        }
                        else if (deferGeometry && start > 0)
                        {
                            // Open the first frame for editing. Later holds can play directly
                            // from stroke memory until edited or needed for canvas fallback.
                            var drawing = StoreDrawing(hold.Strokes, TrTransform.identity);
                            stored.Add(drawing.Id);
                            value = new AnimationTimelineModel.FrameValue(drawing.Id);
                        }
                        else
                        {
                            var canvas = App.Scene.AddCanvas();
                            canvases.Add(canvas);
                            canvas.gameObject.name = track.Name;
                            value = NewDrawingFrameValue(canvas);
                            foreach (var stroke in hold.Strokes)
                            {
                                stroke.m_IntendedCanvas = canvas;
                                memory.MemoryListAdd(stroke);
                                strokes.Add(stroke);
                            }
                        }
                        spans.Add(new AnimationTimelineModel.Span(start, hold.Duration, value));
                        start += hold.Duration;
                    }
                    if (start == 0 || (missingMedia && !createdMedia)) continue;
                    length = Math.Max(length, start);
                    if (track.Motion != null)
                    {
                        paths ??= new BaseCommand();
                        new CreateWidgetCommand(track.Motion, AnimationPathCanvas, paths, (firstTrack + added.Count, 0));
                    }
                    int id = m_NextTrackId++;
                    var frames = new AnimationTimelineModel.SparseFrameList(start, spans);
                    if (start == 1 && !track.HasSourceCycle) stills.Add(frames);
                    added.Add(new AnimationTimelineModel.EditableTrack(id, true, false, frames));
                    m_TrackNames[id] = track.Name;
                }

                if (added.Count == 0)
                    throw new System.IO.InvalidDataException("No usable media was found.");

                // Only successfully loaded tracks contribute to the cycle.
                // Static media and paint span the sketch, animated tracks get a blank tail.
                if (length > 1)
                    foreach (var frames in stills)
                        frames.InsertRepeat(1, length - 1, frames[0]);

                // All holds entered sketch memory in source order. Render only
                // those that need a canvas now, using the ordinary Quill renderer.
                if (strokes.Count > 0) memory.RenderStrokesDirectly(strokes);
                foreach (var canvas in canvases) canvas.BatchManager.FlushMeshUpdates();

                ApplySparseTimelineEdit(tracks =>
                {
                    tracks.AddRange(added);
                    PadSparseTracks(tracks, length);
                });
                // Attach only after the destination tracks exist. A partial import
                // must release its path widgets as well as its drawings.
                if (paths != null)
                {
                    foreach (var command in paths.Children)
                    {
                        command.Redo();
                        ++appliedPaths;
                    }
                }
                SelectTimelineFrame(firstTrack, 0);
                ResetTimeline();
                var operation = CompleteKeyFrameOperation((firstTrack, 0), null, null, before, new List<SymmetryMirror>());
                operation.CreatedPaths = paths;
                return operation;
            }
            catch
            {
                while (appliedPaths > 0) paths.Children[--appliedPaths].Undo();
                paths?.Dispose();
                RestoreTimelineSnapshot(before);
                ReleaseTimelineSnapshot(before);
                SelectTimelineFrame(previous.Track, previous.Frame);
                DestroyTimelineCanvases(canvases);
                foreach (var id in stored) ReleaseOrphanedSource(id);
                foreach (var track in added) m_TrackNames.Remove(track.Id);
                ResetTimeline();
                throw;
            }
        }

        internal bool TryGetSquashTracks(CanvasScript source, CanvasScript destination,
            out int sourceTrack, out int destinationTrack)
        {
            sourceTrack = GetCanvasLocation(source).Item1;
            destinationTrack = GetCanvasLocation(destination).Item1;
            if (sourceTrack <= 0 || destinationTrack < 0 || sourceTrack == destinationTrack ||
                Timeline[sourceTrack].Deleted || Timeline[destinationTrack].Deleted)
                return false;
            // One combined drawing cannot preserve two independent path transforms.
            if (m_SparseTimeline.Tracks[sourceTrack].Spans.Any(span => span.Value.PathToken != null) ||
                m_SparseTimeline.Tracks[destinationTrack].Spans.Any(span => span.Value.PathToken != null))
            {
                Debug.LogWarning("[OB_ANIM_REVIEW] Remove layer animation paths before squashing tracks.");
                return false;
            }
            return true;
        }

        public KeyFrameOperation SquashAnimationTrack(CanvasScript source, CanvasScript destination,
            Action beforeCopy = null)
        {
            if (!TryGetSquashTracks(source, destination, out int sourceTrack, out int destinationTrack))
                return default;
            beforeCopy?.Invoke();
            // A shorter track becomes blank at its own end, even midway through a
            // hold on the other track. A third, longer track plays no part in this copy.
            var boundaries = m_SparseTimeline.Tracks[sourceTrack].Spans.Select(span => span.StartFrame)
                .Concat(m_SparseTimeline.Tracks[destinationTrack].Spans.Select(span => span.StartFrame))
                .Append(Timeline[sourceTrack].Frames.Count)
                .Append(Timeline[destinationTrack].Frames.Count)
                .Distinct().OrderBy(frame => frame).ToList();
            var strokes = new Dictionary<CanvasScript, List<Stroke>>();
            CanvasScript ResolveInput(int track, int frame)
            {
                var frames = Timeline[track].Frames;
                if (frame >= frames.Count) return null;
                var canvas = ResolveCopySource(track, frame);
                if (!strokes.ContainsKey(canvas)) strokes.Add(canvas, new List<Stroke>());
                return canvas;
            }

            var inputs = new List<(int Start, int Duration, CanvasScript Bottom, CanvasScript Top)>();
            for (int i = 0; i + 1 < boundaries.Count; i++)
            {
                int frame = boundaries[i];
                var bottom = ResolveInput(destinationTrack, frame);
                var top = ResolveInput(sourceTrack, frame);
                inputs.Add((frame, boundaries[i + 1] - frame, bottom, top));
            }

            // Capture once before copying adds strokes to memory. Sketch order is
            // significant even for strokes with identical timestamps.
            AnimationPerformanceStats.RecordGlobalStrokeScan();
            foreach (var stroke in SketchMemoryScript.m_Instance.GetMemoryList)
            {
                var canvas = stroke.Canvas;
                if (canvas != null && strokes.TryGetValue(canvas, out var drawing)) drawing.Add(stroke);
            }

            var previousTimeline = CreateTimelineSnapshot();
            var createdMirrors = new List<SymmetryMirror>();
            var replacements = new List<(int start, int duration, AnimationTimelineModel.FrameValue value)>();
            foreach (var input in inputs)
            {
                var first = input.Bottom ?? input.Top;
                CanvasScript combined = CopyDrawing(first, strokes[first], createdMirrors, out _);
                if (input.Bottom != null && input.Top != null)
                {
                    CopyDrawing(input.Top, strokes[input.Top], createdMirrors, out _, combined);
                }
                replacements.Add((input.Start, input.Duration, NewDrawingFrameValue(combined)));
            }
            ApplySparseTimelineEdit(tracks =>
            {
                var frames = tracks[destinationTrack].Frames;
                int padding = boundaries[boundaries.Count - 1] - frames.Count;
                if (padding > 0) frames.InsertRepeat(frames.Count, padding, NewEmptyFrameValue());
                foreach (var replacement in replacements)
                    AnimationTimelineOperations.ReplaceRange(tracks, destinationTrack,
                        replacement.start, replacement.duration, replacement.value);
                tracks[sourceTrack].Deleted = true;
            });
            SelectTimelineFrame(destinationTrack, Math.Min(FrameOn, Timeline[destinationTrack].Frames.Count - 1));
            ResetTimeline();
            return CompleteKeyFrameOperation((destinationTrack, FrameOn), null, null, previousTimeline, createdMirrors);
        }

        private CanvasScript CopyDrawing(
            CanvasScript oldCanvas, List<Stroke> oldStrokes, List<SymmetryMirror> createdMirrors,
            out List<Stroke> newStrokes, CanvasScript squashDestination = null)
        {
            var sourcePose = GetCanvasBasePose(oldCanvas);
            CanvasScript newCanvas = squashDestination;
            TrTransform? change = null;
            if (newCanvas == null)
            {
                newCanvas = App.Scene.AddCanvas();
                newCanvas.gameObject.name = oldCanvas.gameObject.name;
                newCanvas.LocalPose = sourcePose;
                newCanvas.gameObject.SetActive(oldCanvas.gameObject.activeSelf);
            }
            else if (newCanvas.LocalPose != sourcePose)
            {
                change = newCanvas.LocalPose.inverse * sourcePose;
            }

            // Copy directly into the combined drawing. Keep rendered vertices and
            // the control points used by IMM, save and later edits in the same space.
            newStrokes = new List<Stroke>(oldStrokes.Count);
            foreach (var stroke in oldStrokes)
            {
                bool batched = stroke.m_Type == Stroke.Type.BatchedBrushStroke;
                var copy = SketchMemoryScript.m_Instance.DuplicateStroke(
                    stroke, newCanvas, batched ? null : change);
                if (batched && change.HasValue) copy.TransformGeometryInPlace(change.Value);
                // Deferred paint is visible in IMM. Only hide copies of strokes
                // that were actually erased or hidden on the source canvas.
                if (!stroke.IsDeferredPaint &&
                    (stroke.m_Type == Stroke.Type.NotCreated || !stroke.IsGeometryEnabled))
                    copy.Uncreate();
                newStrokes.Add(copy);
            }

            Dictionary<int, List<Stroke>> strokeGroups = new Dictionary<int, List<Stroke>>();

            foreach (var stroke in newStrokes)
            {
                if (stroke.Group != SketchGroupTag.None)
                {
                    if (strokeGroups.TryGetValue(stroke.Group.GetHashCode(), out List<Stroke> group))
                    {
                        group.Add(stroke);
                    }
                    else
                    {
                        strokeGroups[stroke.Group.GetHashCode()] = new List<Stroke> { stroke };
                    }
                }

                switch (stroke.m_Type)
                {
                    case Stroke.Type.BrushStroke:
                        BaseBrushScript brushScript = stroke.m_Object.GetComponent<BaseBrushScript>();
                        if (brushScript)
                        {
                            brushScript.HideBrush(false);
                        }
                        break;
                    case Stroke.Type.BatchedBrushStroke:
                        stroke.m_BatchSubset.m_ParentBatch.EnableSubset(stroke.m_BatchSubset);
                        break;
                }

                if (stroke.m_Type != Stroke.Type.NotCreated)
                {
                    TiltMeterScript.m_Instance.AdjustMeter(stroke, up: true);
                }
            }

            var oldGroupToNewGroup = new Dictionary<int, int>();
            foreach (var sg in strokeGroups)
            {
                GroupManager.MoveStrokesToNewGroups(sg.Value, oldGroupToNewGroup);
            }

            var mirrors = new Dictionary<SymmetryMirror, SymmetryMirror>();
            SymmetryMirror CopyMirror(SymmetryMirror sourceMirror)
            {
                if (mirrors.TryGetValue(sourceMirror, out var mirror)) return mirror;
                mirror = new SymmetryMirror(Guid.NewGuid(), sourceMirror.Settings) { Canvas = oldCanvas };
                if (change.HasValue)
                    mirror.Settings = MoveSymmetryGroupsToLayerCommand.ReExpress(mirror, newCanvas);
                mirror.Canvas = newCanvas;
                mirrors.Add(sourceMirror, mirror);
                createdMirrors.Add(mirror);
                return mirror;
            }

            var widgetGroups = new Dictionary<SymmetryWidgetGroup, SymmetryWidgetGroup>();
            foreach (GrabWidget widget in oldCanvas.GetComponentsInChildren<GrabWidget>(true))
            {
                if (widget is CameraPathWidget || !widget.gameObject.activeSelf ||
                    widget.Canvas != oldCanvas)
                {
                    continue;
                }
                TrTransform localTransform = widget.LocalTransform;
                GrabWidget clone = widget.Clone();
                clone.SetCanvas(newCanvas);
                clone.LocalTransform = change.HasValue ? change.Value * localTransform : localTransform;
                if (widget.Group != SketchGroupTag.None)
                {
                    int oldGroup = widget.Group.GetHashCode();
                    if (!oldGroupToNewGroup.TryGetValue(oldGroup, out int newGroup))
                    {
                        newGroup = App.GroupManager.NewUnusedGroup().GetHashCode();
                        oldGroupToNewGroup.Add(oldGroup, newGroup);
                    }
                    clone.Group = new SketchGroupTag((uint)newGroup);
                }
                else
                {
                    clone.Group = SketchGroupTag.None;
                }
                clone.SetPinned(widget.Pinned, fromSave: true);
                var sourceGroup = widget.SymmetryPeerGroup;
                if (sourceGroup?.Mirror == null) continue;
                if (!widgetGroups.TryGetValue(sourceGroup, out var group))
                {
                    group = new SymmetryWidgetGroup(CopyMirror(sourceGroup.Mirror));
                    widgetGroups.Add(sourceGroup, group);
                }
                clone.SetSymmetryGroup(group, widget.SymmetryPointerIndex);
            }

            var groups = new Dictionary<SymmetryStrokeGroup, SymmetryStrokeGroup>();
            for (int i = 0; i < oldStrokes.Count; ++i)
            {
                Stroke copy = newStrokes[i];
                var sourceGroup = oldStrokes[i].SymmetryPeerGroup;
                if (sourceGroup?.Mirror == null) continue;
                if (!groups.TryGetValue(sourceGroup, out var group))
                {
                    group = new SymmetryStrokeGroup(CopyMirror(sourceGroup.Mirror));
                    groups.Add(sourceGroup, group);
                }
                copy.JoinSymmetryGroup(group, oldStrokes[i].SymmetryPointerIndex);
            }
            foreach (var group in groups.Values) group.CaptureInstances();
            return newCanvas;
        }

        private AnimationTimelineModel.Snapshot CreateTimelineSnapshot()
        {
            EnsureSparseTimeline();
            AnimationTimelineModel.Snapshot snapshot = m_SparseTimeline.CreateSnapshot();
            m_DrawingReferences.Retain(snapshot.DrawingIds);
            return snapshot;
        }

        public IDisposable RetainTimelineDrawingsForSave(
            IEnumerable<CanvasScript> additionalCanvases = null)
        {
            EnsureSparseTimeline();
            // The save owns the drawing IDs, not a second copy of the timeline.
            var drawingIds = new HashSet<AnimationDrawingId>(m_SparseTimeline.DrawingIds);
            if (additionalCanvases != null)
            {
                foreach (CanvasScript canvas in additionalCanvases)
                {
                    if (canvas != null && m_Drawings.TryGetDrawingId(
                        canvas, out AnimationDrawingId drawingId))
                    {
                        drawingIds.Add(drawingId);
                    }
                }
            }
            m_DrawingReferences.Retain(drawingIds);
            return new DrawingReferenceLease(() => ReleaseDrawingReferences(drawingIds));
        }

        public void RetainDrawingForEditing(CanvasScript canvas)
        {
            if (canvas == null) return;
            EnsureSparseTimeline();
            if (m_Drawings.TryGetDrawingId(canvas, out AnimationDrawingId drawingId))
            {
                m_DrawingReferences.Retain(drawingId);
            }
        }

        public void ReleaseDrawingForEditing(CanvasScript canvas)
        {
            if (canvas == null ||
                !m_Drawings.TryGetDrawingId(canvas, out AnimationDrawingId drawingId))
            {
                return;
            }
            m_DrawingReferences.Release(drawingId);
            TryDemoteDrawingCanvas(canvas);
            TryDemotePendingDrawing(drawingId);
            if (m_PendingDrawingDestruction.Contains(drawingId)) DestroyTimelineCanvas(canvas);
        }

        private void ReleaseTimelineSnapshot(AnimationTimelineModel.Snapshot snapshot)
        {
            if (snapshot != null) ReleaseDrawingReferences(snapshot.DrawingIds);
        }

        private void ReleaseDrawingReferences(IEnumerable<AnimationDrawingId> drawingIds)
        {
            List<CanvasScript> pending = null;
            foreach (AnimationDrawingId drawingId in drawingIds)
            {
                m_DrawingReferences.Release(drawingId);
                TryDemotePendingDrawing(drawingId);
                ReleaseOrphanedSource(drawingId);
                if (m_PendingDrawingDestruction.Contains(drawingId) &&
                    !m_DrawingReferences.IsRetained(drawingId) &&
                    m_Drawings.TryGetCanvas(drawingId, out var canvas))
                {
                    (pending ??= new List<CanvasScript>()).Add(canvas);
                }
            }
            // A save may be the last owner of many drawings after ClearRedo.
            if (pending != null) DestroyTimelineCanvases(pending);
        }

        private void TryDemotePendingDrawing(AnimationDrawingId drawingId)
        {
            if (!m_PendingDrawingDemotion.Contains(drawingId) ||
                !m_Drawings.TryGetCanvas(drawingId, out CanvasScript canvas))
            {
                return;
            }
            TryDemoteDrawingCanvas(canvas);
        }

        private void TryDemoteDrawingCanvas(CanvasScript canvas)
        {
            if (canvas == null || m_CanvasesBeingDestroyed.Contains(canvas) ||
                !m_Drawings.TryGetDrawingId(
                canvas, out AnimationDrawingId drawingId))
            {
                return;
            }

            EnsureDrawingContentIndex();
            bool hasStrokeOwners = m_CanvasStrokes.TryGetValue(
                canvas, out HashSet<Stroke> strokes) && strokes.Count > 0;
            bool hasWidgetOwners = m_CanvasWidgets.TryGetValue(
                canvas, out HashSet<GrabWidget> widgets) && widgets.Count > 0;
            if (hasStrokeOwners || hasWidgetOwners)
            {
                m_PendingDrawingDemotion.Remove(drawingId);
                return;
            }

            EnsureSparseTimeline();
            var owningTracks = new List<int>();
            for (int trackIndex = 0; trackIndex < m_SparseTimeline.Tracks.Count; trackIndex++)
            {
                AnimationTimelineModel.Track track = m_SparseTimeline.Tracks[trackIndex];
                bool ownsDrawing = false;
                foreach (AnimationTimelineModel.Span span in track.Spans)
                {
                    if (span.Value.DrawingId != drawingId) continue;
                    if (span.Value.PathToken != null)
                    {
                        m_PendingDrawingDemotion.Remove(drawingId);
                        return;
                    }
                    ownsDrawing = true;
                }
                if (ownsDrawing) owningTracks.Add(trackIndex);
            }
            if (owningTracks.Count == 0)
            {
                m_PendingDrawingDemotion.Remove(drawingId);
                return;
            }
            if (owningTracks.Count != 1 || m_DrawingReferences.IsRetained(drawingId))
            {
                m_PendingDrawingDemotion.Add(drawingId);
                return;
            }

            int owningTrack = owningTracks[0];
            int trackId = m_SparseTimeline.Tracks[owningTrack].Id;
            m_EmptyCanvasByTrackId.TryGetValue(trackId, out CanvasScript existingEmptyCanvas);
            bool keepExistingEmptyCanvas = existingEmptyCanvas != null &&
                existingEmptyCanvas != canvas && App.Scene.ActiveCanvas != canvas;

            if (!keepExistingEmptyCanvas)
            {
                m_PendingDrawingDestruction.Remove(drawingId);
                m_ProxyCompatibility.Remove(drawingId);
                if (m_AuthoringDrawingId == drawingId) CommitAuthoringDrawing();
                m_Drawings.Remove(drawingId);
                m_EmptyCanvasByTrackId[trackId] = canvas;
                m_EmptyCanvasTrackIds[canvas] = trackId;
                m_EmptyCanvases.Add(canvas);
            }

            ApplySparseTimelineEdit(tracks =>
            {
                AnimationTimelineOperations.ReplaceDrawingWithEmptySpans(
                    tracks, drawingId, NewEmptyFrameValue);
            });

            m_PendingDrawingDemotion.Remove(drawingId);
            if (keepExistingEmptyCanvas)
            {
                DestroyTimelineCanvas(canvas);
            }
        }

        private void ReleaseOrphanedSource(AnimationDrawingId drawingId)
        {
            // A removed exposure can outlive its timeline entry through undo or a timesliced save.
            if (m_Drawings.TryGet(drawingId, out var drawing) && drawing.UnmaterializedStrokes != null &&
                !m_DrawingReferences.IsRetained(drawingId) && !m_SparseTimeline.TryGetDrawingLocation(drawingId, out _))
            {
                drawing.RemoveUnmaterializedStrokesFromMemory();
                m_Drawings.Remove(drawingId);
            }
        }

        private void TryDestroyPendingEmptyCanvases()
        {
            if (m_PendingEmptyCanvasDestruction.Count == 0) return;
            foreach (CanvasScript canvas in m_PendingEmptyCanvasDestruction.ToList())
            {
                if (canvas == null)
                {
                    m_PendingEmptyCanvasDestruction.Remove(canvas);
                }
                else if (App.Scene == null || App.Scene.ActiveCanvas != canvas)
                {
                    DestroyTimelineCanvas(canvas);
                }
            }

        }

        private HashSet<CanvasScript> GetTimelineCanvases(
            AnimationTimelineModel.Snapshot snapshot)
        {
            return new HashSet<CanvasScript>(snapshot.DrawingIds
                .Select(GetCanvasForDrawing)
                .Where(canvas => canvas != null));
        }

        private HashSet<CanvasScript> GetDrawingCanvases(List<Track> timeline)
        {
            return new HashSet<CanvasScript>(timeline.SelectMany(track => track.Frames.SpanFrames)
                .Select(frame => frame.Canvas)
                .Where(canvas => canvas != null && !m_EmptyCanvases.Contains(canvas)));
        }

        private void RestoreTimelineSnapshot(AnimationTimelineModel.Snapshot snapshot)
        {
            m_SparseTimeline.Restore(snapshot);
            RebuildFrameCoordinateAdapter();
        }

        private DeleteFrameOperation CompleteDeleteFrameOperation(
            (int, int) location, CameraPathWidget removedPath,
            AnimationTimelineModel.Snapshot previousTimeline)
        {
            HashSet<CanvasScript> previousCanvases = GetTimelineCanvases(previousTimeline);
            HashSet<CanvasScript> currentCanvases = GetDrawingCanvases(Timeline);
            if (removedPath != null && TimelineReferencesPath(removedPath)) removedPath = null;
            bool pathWasActive = removedPath != null && removedPath.gameObject.activeSelf;
            if (pathWasActive)
            {
                SetAnimationPathActive(removedPath, false);
            }
            return new DeleteFrameOperation
            {
                Location = location,
                RemovedPath = removedPath,
                PathWasActive = pathWasActive,
                PreviousTimeline = previousTimeline,
                CreatedCanvases = currentCanvases
                    .Where(canvas => !previousCanvases.Contains(canvas)).ToList(),
                DisplacedCanvases = previousCanvases
                    .Where(canvas => !currentCanvases.Contains(canvas)).ToList(),
            };
        }

        public void UndoDeleteFrameOperation(DeleteFrameOperation operation)
        {
            if (!operation.Succeeded) return;
            InvalidateTimelineProjection();

            RestoreTimelineSnapshot(operation.PreviousTimeline);
            if (operation.PathWasActive && operation.RemovedPath != null)
            {
                SetAnimationPathActive(operation.RemovedPath, true);
            }
            ReleaseTimelineSnapshot(operation.PreviousTimeline);
            SelectTimelineFrame(operation.Location.Item1, operation.Location.Item2);

            DestroyTimelineCanvases(operation.CreatedCanvases);
            ResetTimeline();
        }

        public void DiscardDeleteFrameOperationUndoState(DeleteFrameOperation operation)
        {
            if (!operation.Succeeded) return;
            ReleaseTimelineSnapshot(operation.PreviousTimeline);

            if (operation.RemovedPath != null && !TimelineReferencesPath(operation.RemovedPath))
            {
                WidgetManager.m_Instance.UnregisterGrabWidget(operation.RemovedPath.gameObject);
                Destroy(operation.RemovedPath.gameObject);
            }

            HashSet<CanvasScript> currentCanvases = GetDrawingCanvases(Timeline);
            DestroyTimelineCanvases(operation.DisplacedCanvases.Where(
                canvas => !currentCanvases.Contains(canvas)));
        }

        private FrameLengthOperation CompleteFrameLengthOperation(
            (int, int) location, AnimationTimelineModel.Snapshot previousTimeline)
        {
            HashSet<CanvasScript> previousCanvases = GetTimelineCanvases(previousTimeline);
            HashSet<CanvasScript> currentCanvases = GetDrawingCanvases(Timeline);
            return new FrameLengthOperation
            {
                Location = location,
                PreviousTimeline = previousTimeline,
                CreatedCanvases = currentCanvases
                    .Where(canvas => !previousCanvases.Contains(canvas)).ToList(),
                DisplacedCanvases = previousCanvases
                    .Where(canvas => !currentCanvases.Contains(canvas)).ToList(),
            };
        }

        public void UndoFrameLengthOperation(FrameLengthOperation operation, (int, int) selection)
        {
            if (!operation.Succeeded) return;
            InvalidateTimelineProjection();

            RestoreTimelineSnapshot(operation.PreviousTimeline);
            ReleaseTimelineSnapshot(operation.PreviousTimeline);
            SelectTimelineFrame(selection.Item1, selection.Item2);

            DestroyTimelineCanvases(operation.CreatedCanvases);
            ResetTimeline();
        }

        public void DiscardFrameLengthOperationUndoState(FrameLengthOperation operation)
        {
            if (!operation.Succeeded) return;
            ReleaseTimelineSnapshot(operation.PreviousTimeline);

            HashSet<CanvasScript> currentCanvases = GetDrawingCanvases(Timeline);
            DestroyTimelineCanvases(operation.DisplacedCanvases.Where(
                canvas => !currentCanvases.Contains(canvas)));
        }

        private KeyFrameOperation CompleteKeyFrameOperation(
            (int, int) location, CanvasScript createdCanvas, List<Stroke> createdStrokes,
            AnimationTimelineModel.Snapshot previousTimeline, List<SymmetryMirror> createdMirrors)
        {
            // A drawing can acquire a canvas after the command runs, for example
            // when an imported frame is first edited. Keep its identity until disposal.
            EnsureSparseTimeline();
            var created = m_SparseTimeline.DrawingIds.Except(previousTimeline.DrawingIds).ToList();
            var displaced = previousTimeline.DrawingIds
                .Where(id => !m_SparseTimeline.TryGetDrawingLocation(id, out _)).ToList();

            foreach (var mirror in createdMirrors) SymmetryMirrors.Register(mirror);
            return new KeyFrameOperation
            {
                Location = location,
                CreatedCanvas = createdCanvas,
                CreatedStrokes = createdStrokes,
                CreatedMirrors = createdMirrors,
                InactiveTimeline = previousTimeline,
                CreatedDrawings = created,
                DisplacedDrawings = displaced,
            };
        }

        public void RestoreKeyFrameOperation(KeyFrameOperation operation, (int, int) selection)
        {
            if (operation?.Succeeded != true) return;
            // The widget command owns the copy. Detach it before saving the inactive
            // timeline, then reattach only after its drawing has returned on Redo.
            if (operation.Applied) operation.CreatedPaths?.Undo();
            // Keep the departing drawings alive before removing their timeline references.
            // Only the inactive timeline needs a lease between Undo and Redo.
            var restoring = operation.InactiveTimeline;
            operation.InactiveTimeline = CreateTimelineSnapshot();
            RestoreTimelineSnapshot(restoring);
            operation.Applied = !operation.Applied;
            if (operation.Applied) operation.CreatedPaths?.Redo();
            foreach (var mirror in operation.CreatedMirrors)
            {
                if (operation.Applied) SymmetryMirrors.Register(mirror);
                else SymmetryMirrors.Unregister(mirror);
            }
            ReleaseTimelineSnapshot(restoring);
            SelectTimelineFrame(selection.Item1, selection.Item2);
            ApplyFullFrameVisibility(FrameOn);
            ResetTimeline();
        }

        private bool TimelineReferencesPath(CameraPathWidget path) => Timeline
            .SelectMany(track => track.Frames.SpanFrames).Any(frame => frame.AnimatedPath == path);

        public void DiscardKeyFrameOperationUndoState(KeyFrameOperation operation, bool applied)
        {
            if (operation?.Succeeded != true) return;
            ReleaseTimelineSnapshot(operation.InactiveTimeline);
            operation.InactiveTimeline = null;

            EnsureSparseTimeline();
            if (!applied) operation.CreatedPaths?.Dispose();
            operation.CreatedPaths = null;
            var removed = applied ? operation.DisplacedDrawings : operation.CreatedDrawings;
            DestroyTimelineCanvases(removed.Where(id => !m_SparseTimeline.TryGetDrawingLocation(id, out _))
                .Select(GetCanvasForDrawing));
        }

        public KeyFrameOperation SplitKeyFrame(int trackNum = -1, int frameNum = -1, int? splitFrame = null) =>
            CopyKeyFrame(trackNum, frameNum, splitFrame ?? FrameOn);

        public KeyFrameOperation DuplicateKeyFrame(int trackNum = -1, int frameNum = -1) =>
            CopyKeyFrame(trackNum, frameNum, null);

        private KeyFrameOperation CopyKeyFrame(int track, int frame, int? splitFrame)
        {
            using AnimationPerformanceStats.OperationTimer operationTimer =
                AnimationPerformanceStats.MeasureOperation(splitFrame.HasValue ? "split" : "duplicate");
            if (!TryGetEditSpan(track, frame, out var index, out var span) ||
                (splitFrame.HasValue && !CanSplitSpan(span, splitFrame.Value)))
                return new KeyFrameOperation { Location = (-1, -1) };

            track = index.Track;
            int destination = splitFrame ?? span.EndFrameExclusive;
            CanvasScript oldCanvas = ResolveCopySource(track, index.Start);
            var oldStrokes = GetOrderedDrawingStrokes(oldCanvas, memoryOnly: true).ToList();

            AnimationTimelineModel.Snapshot previousTimeline = CreateTimelineSnapshot();
            var createdMirrors = new List<SymmetryMirror>();
            CanvasScript newCanvas = CopyDrawing(
                oldCanvas, oldStrokes, createdMirrors, out List<Stroke> newStrokes);
            AnimationTimelineModel.FrameValue newDrawing = NewDrawingFrameValue(newCanvas);

            ApplySparseTimelineEdit(tracks =>
            {
                if (splitFrame.HasValue)
                    AnimationTimelineOperations.ReplaceRange(
                        tracks, track, destination, span.EndFrameExclusive - destination, newDrawing);
                else
                    AnimationTimelineOperations.DuplicateRange(
                        tracks, track, destination, span.Duration, newDrawing, NewEmptyFrameValue, IsSparseFrameFilled);
            });

            var operation = CompleteKeyFrameOperation(
                (track, destination), newCanvas, newStrokes, previousTimeline, createdMirrors);
            // Duplicate repeats the entire hold. Split must not replay the full
            // motion from the beginning on the second half of a drawing.
            if (!splitFrame.HasValue && span.Frame.AnimatedPath != null)
            {
                operation.CreatedPaths = CopyMotionPath(span.Frame.AnimatedPath, operation.Location);
                operation.CreatedPaths.Redo();
            }
            SelectTimelineFrame(track, destination);
            ResetTimeline();
            return operation;
        }

        public void TimelineSlideDown(bool down)
        {
            if (m_Scrolling == down) return;
            if (down) LeaveImmPaintFrame();
            if (down && !m_Playing && m_ImmHasWidgetCandidates) m_ImmDrawingDirty = true;
            m_Scrolling = down;
            if (!down && !m_Playing)
            {
                HideImmTrack();
                RestoreVisibleDrawingCanvases();
                GetComponent<TiltBrush.Layers.AnimationLayerUI_Manager>().ResetUI();
            }
        }

        internal float CapturePlayhead => m_FrameOn;

        internal void SetCameraCaptureFrame(float frame)
        {
            int length = GetTimelineLength();
            if (length == 0) return;
            if (frame >= length) frame = length - 1;
            if (m_FrameOn == frame && m_PreviousShowingFrame == (int)frame) return;
            // Holds share one drawing, but motion paths can change between frames.
            m_FrameOn = frame;
            if (m_PreviousShowingFrame != FrameOn) FocusFrame(FrameOn, timelineInput: true);
            UpdateLayerTransforms();
        }

        public void TimelineSlide(float Value)
        {
            gameObject.GetComponent<TiltBrush.Layers.AnimationLayerUI_Manager>().OnDisable();
            m_FrameOn = ((float)(Value + m_TimelineOffset) / m_SliderFrameSize);

            int timelineLength = GetTimelineLength();
            m_FrameOn = Mathf.Clamp(m_FrameOn, 0, Mathf.Max(0, timelineLength - 1));

            FocusFrame(FrameOn, true);

            // Scrolling the timeline
            if (Value < 0.1f)
            {
                m_TimelineOffset -= 0.05f;
            }
            if (Value > 0.9f)
            {
                m_TimelineOffset += 0.05f;
            }

            float max = m_SliderFrameSize * (float)timelineLength - 1;
            m_TimelineOffset = Math.Clamp(m_TimelineOffset, 0, max < 0 ? 0 : max);
            UpdateNodes();
            UpdateTimelineSlider();
            gameObject.GetComponent<TiltBrush.Layers.AnimationLayerUI_Manager>().OnEnable();
        }

        public void StartAnimation()
        {
            if (Timeline == null || GetTimelineLength() == 0) return;
            LeaveImmPaintFrame();
            m_PlaybackStartSeconds = Time.unscaledTimeAsDouble;
            m_PlaybackLoop = -1;
            CommitAuthoringDrawing();
            ApplyFullFrameVisibility(FrameOn, includeEmptyCanvases: false);
            if (!m_Scrolling && m_ImmHasWidgetCandidates) m_ImmDrawingDirty = true;
            m_Playing = true;
            PlaybackChanged?.Invoke(true);
        }

        // A candidate layer can still be preparing, or fail to present. Only
        // bypass Unity geometry for a frame that IMM actually took over.
        private void RestoreVisibleDrawingCanvases(bool refreshFocus = true)
        {
            if ((!m_Drawings.MayHaveUnmaterializedDrawings && m_DeferredCanvases.Count == 0) ||
                Timeline == null || GetTimelineLength() == 0)
                return;
            bool attached = false;
            int frame = FrameOn;
            try
            {
                for (int i = 0; i < Timeline.Count; i++)
                {
                    var track = Timeline[i];
                    if (!track.Visible || track.Deleted || frame >= track.Frames.Count) continue;
                    var target = track.Frames[frame];
                    if (target.Deleted || target.DrawingId.IsEmpty ||
                        (target.Canvas != null && !m_DeferredCanvases.Contains(target.Canvas))) continue;
                    // While the native clock advances, avoid opening a canvas
                    // between the timeline update and the next presentation.
                    if (m_ImmPresentedFrame >= 0 && m_ImmSnapshots.TryGetValue(track.Id, out var snapshot) &&
                        frame < snapshot.Frames.Length && snapshot.Frames[frame] == target.DrawingId.Value) continue;
                    bool active = !GetChanging() && GetCanvasLocation(App.Scene.ActiveCanvas).Item1 == i;
                    if (target.Canvas != null)
                    {
                        RestoreDeferredCanvas(target.Canvas, track.Id, active ? frame : -1);
                        continue;
                    }
                    if (!m_Drawings.TryGet(target.DrawingId, out var drawing) || !drawing.HasUnmaterializedContent)
                        continue;
                    AttachStoredDrawing(drawing, track.Id, visible: true, editFrame: active ? frame : -1);
                    attached = true;
                }
            }
            finally
            {
                // Publish every successful attachment together, even if a later
                // brush cannot recreate its geometry.
                if (attached) RebuildFrameCoordinateAdapter(bindingNativePaint: m_ImmPaintEdit != null);
            }
            if (attached && refreshFocus) FocusFrame(frame);
        }

        public void StopAnimation()
        {
            m_Playing = false;
            PlaybackChanged?.Invoke(false);
            HideImmTrack();
            RestoreCanvasPlaybackRendering();
            if (!m_Scrolling) RestoreVisibleDrawingCanvases();
            // Differential and proxy playback skip empty canvases. Restore the
            // editable placeholders once, even when no drawing changed at stop.
            if (m_EmptyCanvases.Count > 0 && Timeline != null && GetTimelineLength() > 0)
            {
                var visible = GetVisibleCanvasesAtFrame(FrameOn, includeEmptyCanvases: true);
                foreach (var canvas in m_EmptyCanvases)
                    SetCanvasActive(canvas, visible.Contains(canvas));
            }
            BindAuthoringCanvas(App.Scene?.ActiveCanvas);
            App.Scene.TriggerLayersUpdate();
        }

        public bool GetChanging()
        {
            return m_Playing || m_Scrolling;
        }

        public void ToggleAnimation()
        {
            if (m_Playing) { StopAnimation(); }
            else StartAnimation();
        }

        public int GetFrameLength(int trackOn, int frameOn)
        {
            EnsureSparseTimeline();
            return m_SparseTimeline.TryResolve(trackOn, frameOn, out AnimationTimelineModel.Span span)
                ? span.Duration
                : 0;
        }

        public float GetSmoothAnimationTime(Track trackOn)
        {
            EnsureSparseTimeline();
            int trackIndex = Timeline.FindIndex(track => track.Id == trackOn.Id);
            if (trackIndex < 0) return 0;
            var frames = Timeline[trackIndex].Frames;
            int index = FrameOn;
            return (uint)index < (uint)frames.Count ? GetSmoothAnimationTime(frames.Resolve(index)) : 0;
        }

        private float GetSmoothAnimationTime(FrameProjection.ProjectedSpan span) =>
            (m_FrameOn - span.StartFrame) / span.Duration;

        private readonly Dictionary<CanvasScript, (TrTransform basePose, TrTransform appliedPose)>
            m_AnimatedCanvasPoses = new();

        public TrTransform GetCanvasBasePose(CanvasScript canvas)
        {
            var current = canvas.LocalPose;
            return m_AnimatedCanvasPoses.TryGetValue(canvas, out var pose) && current == pose.appliedPose
                ? pose.basePose : current;
        }

        private void RestoreCanvasBasePose(CanvasScript canvas)
        {
            // Preserve a manual change made since the last path evaluation.
            if (m_AnimatedCanvasPoses.Remove(canvas, out var oldPose) &&
                canvas.LocalPose == oldPose.appliedPose)
                canvas.LocalPose = oldPose.basePose;
        }

        private void UpdateLayerTransform(FrameProjection.ProjectedSpan span)
        {
            var canvas = span.Frame.Canvas;
            if (canvas == null) return;
            var widget = span.Frame.AnimatedPath;
            // A path under construction (or after Undo) needs two knots before
            // there is a segment to sample. Keep the drawing at its authored pose.
            if (widget == null || widget.Path.NumPositionKnots < 2)
            {
                RestoreCanvasBasePose(canvas);
                return;
            }

            var path = widget.Path;
            float progress = CameraPath.MotionProgress(m_FrameOn - span.StartFrame, span.Duration,
                path.MotionTimes, path.MotionEasing);
            var time = new PathT(progress * (path.NumPositionKnots - 1));
            var start = new PathT(0);
            var pathTransform = widget.transform;
            var position = pathTransform.position;
            var rotation = pathTransform.rotation;
            var worldToScene = App.Scene.Pose.inverse;
            var first = worldToScene * TrTransform.TR(path.GetPosition(start), path.GetRotation(start));
            var now = worldToScene * TrTransform.TR(path.GetPosition(time), path.GetRotation(time));
            var basePose = GetCanvasBasePose(canvas);
            canvas.LocalPose = (now * first.inverse) * basePose;
            // The Transform setter can normalize the quaternion. Compare against
            // the pose Unity stored so the next tick never compounds that motion.
            m_AnimatedCanvasPoses[canvas] = (basePose, canvas.LocalPose);
            pathTransform.SetPositionAndRotation(position, rotation);
        }

        private readonly HashSet<CameraPath> m_EditedPaths = new();

        internal void NotifyAnimationPathChanged(CameraPath path)
        {
            if (isActiveAndEnabled) m_EditedPaths.Add(path);
        }

        public void UpdateLayerTransforms() => EvaluateLayerTransforms(editedOnly: false);

        private void EvaluateLayerTransforms(bool editedOnly)
        {
            if (Timeline == null || GetTimelineLength() == 0)
            {
                m_EditedPaths.Clear();
                return;
            }
            int frameIndex = FrameOn;
            Profiler.BeginSample("OB_ANIM_SCALE.AnimationTransforms");
            try
            {
                for (int t = 0; t < Timeline.Count; t++)
                {
                    var frames = Timeline[t].Frames;
                    if (frameIndex >= frames.Count) continue;
                    // Resolve the drawing, path and fractional hold time together. This also
                    // runs between frame changes when IMM is driving the playback clock.
                    var span = frames.Resolve(frameIndex);
                    if (editedOnly && (span.Frame.AnimatedPath == null ||
                        !m_EditedPaths.Contains(span.Frame.AnimatedPath.Path))) continue;
                    UpdateLayerTransform(span);
                }
            }
            finally
            {
                m_EditedPaths.Clear();
                Profiler.EndSample();
            }
        }

        void Update()
        {
            Profiler.BeginSample("OB_ANIM_SCALE.AnimationUpdate");
            TryDestroyPendingEmptyCanvases();
            m_PerformanceStats ??= new AnimationPerformanceStats(this);
            m_PerformanceStats.Enabled = m_LogPerformanceStats;
            m_PerformanceStats.RecordUpdate();
            EnsureMemorySubscriptions();
            if (m_LastCanvas != App.Scene.ActiveCanvas)
            {
                m_PreviousCanvasBatches = 0;
            }
            m_LastCanvas = App.Scene.ActiveCanvas;

            int currentBatchPools = App.Scene.ActiveCanvas.BatchManager.GetNumBatchPools();

            if (m_TrackScrollOffset != m_previousTrackScrollOffset)
            {
                m_previousTrackScrollOffset = m_TrackScrollOffset;
                RefreshTimelineScroll();
            }

            if (currentBatchPools != 0 && m_PreviousCanvasBatches != currentBatchPools)
            {
                RefreshTimelineOccupancy();
                m_PreviousCanvasBatches = currentBatchPools;
            }

            if (m_Playing && !(ImmPlaybackEnabled && m_ImmPlayer != null && m_ImmPlayer.TryGetPlaybackFrame(out _)))
            {
                int length = GetTimelineLength();
                if (length > 0)
                {
                    // Reduce to one loop before converting to float, so long sessions
                    // retain sub-frame precision for path motion.
                    double elapsed = Time.unscaledTimeAsDouble - m_PlaybackStartSeconds;
                    double frames = Math.Max(0d, elapsed) * m_Fps;
                    AdvancePlayback((float)(frames % length), loop: (long)(frames / length));
                }
            }

            m_PerformanceStats.UpdateAndMaybeLog();
            Profiler.EndSample();
        }

        // Sample on frame changes and loop boundaries. IMM owns its projected voices, while
        // fallback canvases must start the same cues on each pass through a hold.
        private void TriggerCanvasCues(int previousFrame, HashSet<CanvasScript> restored = null)
        {
            if (m_CanvasWidgets.Count == 0) return;
            int frame = FrameOn;
            foreach (var track in m_SparseTimeline.Tracks)
            {
                if (track.Deleted || !track.Visible || !track.TryResolve(frame, out var span) ||
                    span.StartFrame <= previousFrame || span.Value.Deleted || span.Value.DrawingId.IsEmpty) continue;
                var canvas = GetCanvasForDrawing(span.Value.DrawingId);
                if (canvas == null || IsPresentedByImm(canvas) ||
                    (restored != null && !restored.Contains(canvas)) ||
                    !m_CanvasWidgets.TryGetValue(canvas, out var widgets)) continue;
                foreach (var widget in widgets)
                    if (widget is SoundClipWidget sound && sound != null &&
                        sound.IsAnimationCue && sound.isActiveAndEnabled)
                        sound.SoundClipController?.TriggerAnimationCue((m_FrameOn - span.StartFrame) / m_Fps);
            }
        }

        private void AdvancePlayback(float frame, bool nativePlayback = false, long loop = 0)
        {
            // The same integer frame can be sampled on successive passes, e.g.
            // a one-frame loop or after a stall. IMM supplies loop-local time
            // and resets the host clock, so detect its wrap before truncating.
            bool newPass = m_PlaybackLoop < 0 || (nativePlayback ? frame < m_FrameOn : loop != m_PlaybackLoop);
            int previousFrame = newPass ? -1 : m_PreviousShowingFrame;
            m_PlaybackLoop = loop;
            m_FrameOn = frame;
            if (nativePlayback)
            {
                UpdateLayerTransforms();
                PresentImmFrame(nativePlayback: true);
            }
            if (AnimationSetDiff.ShouldApplyFrame(m_PreviousShowingFrame, FrameOn))
                FocusFrame(FrameOn, forceFullVisibilityRefresh: false, playbackUpdate: true);
            if (previousFrame != FrameOn) TriggerCanvasCues(FrameOn < previousFrame ? -1 : previousFrame);
            if (!nativePlayback) UpdateLayerTransforms();
            m_PlaybackProxies?.SynchronizeVisibleTransforms();
        }
    }
} // namespace TiltBrush.FrameAnimation
