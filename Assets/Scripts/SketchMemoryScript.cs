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

using UnityEngine;
using System;
using System.Collections.Generic;
using System.Linq;
using TiltBrush;
using System.Collections;
using System.Threading.Tasks;

namespace TiltBrush
{

    // Rough equivalent of C# 4.0 HasFlag (actually more efficient since types must match).
    public static class EnumExtensions
    {
        public static bool HasFlag<T>(this T flags, T flag) where T : struct, IConvertible
        {
            var iFlags = Convert.ToUInt64(flags);
            var iFlag = Convert.ToUInt64(flag);
            return ((iFlags & iFlag) == iFlag);
        }
    }

    public class SketchMemoryScript : MonoBehaviour
    {
        public static SketchMemoryScript m_Instance;

        public event Action OperationStackChanged;
        public event Action NetworkOperationStackChanged;
        public Action<BaseCommand> CommandPerformed;
        public Action<BaseCommand> CommandUndo;
        public Action<BaseCommand> CommandRedo;

        public GameObject m_UndoBatchMeshPrefab;
        public GameObject m_UndoBatchMesh;
        public bool m_SanityCheckStrokes = false;

        private int m_LastCheckedVertCount;
        private int m_MemoryWarningVertCount;

        [Flags]
        public enum StrokeFlags
        {
            None = 0,
            Deprecated1 = 1 << 0,
            /// This stroke continues a group that is considered a single entity with respect to undo and
            /// redo. To support timestamp ordering, only strokes having identical timestamps on the initial
            /// control point may be grouped (e.g. mirrored strokes). Currently, these strokes must also be
            /// added to SketchMemoryScript at the same time.
            ///
            /// This is distinct from Stroke.Group, which is a collection of strokes (of possibly differing
            /// timestamps) that are selected together.
            IsGroupContinue = 1 << 1,
        }

        // NOTE: making this generic is way more trouble than it's worth
        public static void SetFlag(ref SketchMemoryScript.StrokeFlags flags,
                                   SketchMemoryScript.StrokeFlags flag, bool flagValue)
        {
            if (flagValue)
            {
                flags |= flag;
            }
            else
            {
                flags &= ~flag;
            }
        }

        // stack of sketch operations this session
        private Stack<BaseCommand> m_OperationStack;
        // stack of undone operations available for redo
        private Stack<BaseCommand> m_RedoStack;
        // stack of network sketch operations
        private Stack<BaseCommand> m_NetworkStack = new Stack<BaseCommand>();

        // Memory list by timestamp of initial control point.  The nodes of this list are
        // embedded in MemoryObject.  Notable properties:
        //    * only MemoryObjects to be serialized (i.e. strokes) are kept in the list
        //    * objects remain in this list despite being in "undone" state (i.e. on redo stack)
        //    * edit-ordering is preserved among strokes having the same timestamp-- implying that
        //      by-time order matches edit order for sketches with no timestamps, and moreover that
        //      stroke grouping is preserved
        //
        // Why we can get away with linked list performance for sequence time ordering:
        //    * load case:  sort once at init to populate sequence-time list.  Since we save in
        //      timestamp order, this should be O(N).
        //    * playback case:  simply walk sequence-time list for normal case.  For timeline scrub,
        //      hopefully skip interval is small (say 10 seconds) so the number of items to traverse
        //      is reasonable.
        //    * edit case:  update current position in sequence-time list every frame (same as playback)
        //      so we're always ready to insert new strokes
        private LinkedList<Stroke> m_MemoryList = new LinkedList<Stroke>();

        public struct MemoryListCursor
        {
            internal LinkedListNode<Stroke> Next;
            internal bool IsInitialized;
        }
        // Used as a starting point for any search by time.  Either null or a node contained in
        // m_MemoryList.
        // TODO: Have Update() advance this position to match current sketch time so that we
        // amortize list traversal in timeline edit mode.
        private LinkedListNode<Stroke> m_CurrentNodeByTime;
        private readonly List<StrokeTimeSessionMetadata> m_StrokeTimeSessions =
            new List<StrokeTimeSessionMetadata>();
        private StrokeTimeSessionMetadata m_CurrentStrokeTimeSession;
        private StrokeTimeSessionMetadata m_PendingStrokeTimeSession;

        //for loading .sketches
        public enum PlaybackMode
        {
            Distance,
            Timestamps,
            RealTime,
        }
        private IScenePlayback m_ScenePlayback;

        /// discern between initial and edit-time playback in timeline edit mode
        private bool m_IsInitialPlay;

        /// When set, the playback timeline is kept alive after the initial play finishes,
        /// instead of being torn down. This is what makes seeking work: App.CurrentSketchTime
        /// is only acted upon by IScenePlayback.Update(), so with no playback object a seek
        /// silently does nothing. Keeping it alive lets Update() apply seeks incrementally -
        /// stepping forward renders only the strokes that started since the last frame.
        /// Off by default, so ordinary playback is unchanged.
        private bool m_ScrubbingEnabled;
        public bool m_KeepPlaybackAliveForScrubbing
        {
            get => m_ScrubbingEnabled;
            set
            {
                if (m_ScrubbingEnabled == value) { return; }
                m_ScrubbingEnabled = value;
                if (value)
                {
                    OperationStackChanged += SynchronizeScrubVisibility;
                    NetworkOperationStackChanged += SynchronizeScrubVisibility;
                }
                else
                {
                    OperationStackChanged -= SynchronizeScrubVisibility;
                    NetworkOperationStackChanged -= SynchronizeScrubVisibility;
                    // A scrub timeline may already have reached the end and then rewound.
                    // Let ordinary playback retire it when it next finishes.
                    if (m_ScenePlayback is ScenePlaybackByTimeLayered.ScrubPlayback) { m_IsInitialPlay = true; }
                }
            }
        }

        private void SynchronizeScrubVisibility()
        {
            (m_ScenePlayback as ScenePlaybackByTimeLayered.ScrubPlayback)?.SynchronizeVisibility();
        }

        internal bool TryHideUndrawnScrubStroke(Stroke stroke)
        {
            if (!m_ScrubbingEnabled ||
                !(m_ScenePlayback is ScenePlaybackByTimeLayered.ScrubPlayback playback)) { return false; }
            playback.HideUndrawnStroke(stroke);
            return true;
        }
        private PlaybackMode m_PlaybackMode;
        public PlaybackMode CurrentPlaybackMode => m_PlaybackMode;
        private float m_DistancePerSecond; // in units. for PlaybackMode.Distance

        // operation stack size as of last load (always 0) or save
        private int m_LastOperationStackCount;
        private long m_UnrecordedChangesRevision;
        private long m_LastSavedUnrecordedChangesRevision;
        public long UnrecordedChangesRevision => m_UnrecordedChangesRevision;
        private bool m_HasVisibleObjects;
        private bool m_MemoryExceeded;
        private bool m_MemoryWarningAccepted;

        // Strokes that should be deleted; processed and cleared each frame.
        private HashSet<Stroke> m_DeleteStrokes = new HashSet<Stroke>(new ReferenceComparer<Stroke>());
        // Non-null if there are strokes that should be repainted this frame.
        // TODO: give this the same treatment as m_DeleteStrokes?
        private BaseCommand m_RepaintStrokeParent;
        /// Linked groups already repainted in the batch m_RepaintStrokeParent is collecting. The
        /// first copy a sweep reaches drives its group; the others are derived from it.
        private HashSet<SymmetryStrokeGroup> m_RepaintGroupBatch = new HashSet<SymmetryStrokeGroup>();

        private TrTransform m_xfSketchInitial_RS;

        private Coroutine m_RepaintCoroutine;
        private float m_RepaintProgress;

        public float RepaintProgress
        {
            get { return m_RepaintCoroutine == null ? 1f : m_RepaintProgress; }
        }

        public TrTransform InitialSketchTransform
        {
            get { return m_xfSketchInitial_RS; }
            set { m_xfSketchInitial_RS = value; }
        }

        public bool IsPlayingBack { get { return m_ScenePlayback != null; } }

        public float PlaybackMetersPerSecond
        {
            get
            {
                return m_DistancePerSecond * App.UNITS_TO_METERS;
            }
        }

        public float GetDrawnPercent()
        {
            return (float)m_ScenePlayback.MemoryObjectsDrawn / (m_MemoryList.Count - 1);
        }

        // Note this value is cached and only updated once per frame.
        public bool HasVisibleObjects() { return m_HasVisibleObjects; }

        public bool MemoryExceeded
        {
            get { return m_MemoryExceeded; }
        }
        public bool MemoryWarningAccepted
        {
            get { return m_MemoryWarningAccepted; }
            set
            {
                m_MemoryWarningAccepted = value;
                App.Switchboard.TriggerMemoryWarningAcceptedChanged();
            }
        }
        public float MemoryExceededRatio
        {
            get { return (float)m_LastCheckedVertCount / (float)m_MemoryWarningVertCount; }
        }

        public int StrokeCount
        {
            get { return m_MemoryList.Count; }
        }

        public LinkedList<Stroke> GetMemoryList
        {
            get { return m_MemoryList; }
        }

        /// Returns one stroke at a time without allocating a snapshot of the memory list. The
        /// cursor keeps its position across unrelated insertions and removals. If its saved next
        /// node is removed, it safely starts a new pass; strokes inserted before a valid cursor
        /// are intentionally deferred until the next pass so continuous additions cannot starve
        /// later strokes.
        public bool TryGetNextStroke(ref MemoryListCursor cursor, out Stroke stroke)
        {
            if (!cursor.IsInitialized ||
                (cursor.Next != null && cursor.Next.List != m_MemoryList))
            {
                cursor.Next = m_MemoryList.First;
                cursor.IsInitialized = true;
            }

            if (cursor.Next == null)
            {
                stroke = null;
                return false;
            }

            LinkedListNode<Stroke> current = cursor.Next;
            cursor.Next = current.Next;
            stroke = current.Value;
            return true;
        }

        public IEnumerable<BaseCommand> GetAllOperations()
        {
            var allCommands = m_OperationStack.Concat(m_NetworkStack);

            return allCommands.OrderBy(command => command.NetworkTimestamp);
        }

        public void AddCommandToNetworkStack(BaseCommand command)
        {
            m_NetworkStack.Push(command);
        }

        public Stroke GetStrokeAtIndex(int index)
        {
            // Supports Python-style negative indexing
            try
            {
                if (index < 0)
                {
                    return m_Instance.m_MemoryList.ElementAt(m_Instance.m_MemoryList.Count - Mathf.Abs(index));
                }
                if (index >= 0)
                {
                    return m_Instance.m_MemoryList.ElementAt(index);
                }
            }
            catch (IndexOutOfRangeException)
            {
            }
            return null;
        }

        public Stroke MostRecentStroke
        {
            get
            {
                return m_CurrentNodeByTime.Value;
            }
        }

        public LinkedListNode<Stroke> FirstNodeByTime
        {
            get
            {
                return m_MemoryList.First;
            }
        }

        public LinkedListNode<Stroke> CurrentNodeByTime
        {
            get
            {
                return m_CurrentNodeByTime;
            }
        }

        public void SetLastOperationStackCount(long? savedUnrecordedRevision = null)
        {
            m_LastOperationStackCount = m_OperationStack.Count;
            m_LastSavedUnrecordedChangesRevision = Math.Max(
                m_LastSavedUnrecordedChangesRevision,
                savedUnrecordedRevision ?? m_UnrecordedChangesRevision);
        }

        // Scripted document mutations can be persistent without an undo command.
        public void MarkUnrecordedChange()
        {
            ++m_UnrecordedChangesRevision;
        }

        public bool WillVertCountPutUsOverTheMemoryLimit(int numVerts)
        {
            if (!m_MemoryExceeded && !m_MemoryWarningAccepted)
            {
                int vertCount = numVerts +
                    App.Scene.AllCanvases.Sum(canvas => canvas.BatchManager.CountAllBatchVertices()) +
                    WidgetManager.m_Instance.WidgetsVertCount;
                return vertCount > m_MemoryWarningVertCount;
            }
            return false;
        }

        void CheckSketchForOverMemoryLimit()
        {
            if (!m_MemoryExceeded)
            {
                // Only do the memory check in the AppState.Standard.  The AppState.MemoryWarning exits to
                // AppState.Standard, so interrupting any other state would have bad consequences.
                if (App.CurrentState == App.AppState.Standard)
                {
                    m_LastCheckedVertCount =
                        App.Scene.AllCanvases.Sum(canvas => canvas.BatchManager.CountAllBatchVertices()) +
                        WidgetManager.m_Instance.WidgetsVertCount;
                    if (m_LastCheckedVertCount > m_MemoryWarningVertCount)
                    {
                        if (!m_MemoryWarningAccepted)
                        {
                            App.Instance.SetDesiredState(App.AppState.MemoryExceeded);
                        }
                        m_MemoryExceeded = true;
                        App.Switchboard.TriggerMemoryExceededChanged();
                    }
                }
            }
        }

        // True if strokes have been modified since last load or save (approximately)
        public bool IsMemoryDirty()
        {
            if (m_UnrecordedChangesRevision != m_LastSavedUnrecordedChangesRevision) return true;
            if (m_OperationStack.Count != m_LastOperationStackCount)
            {
                IEnumerable<BaseCommand> newCommands = null;
                if (m_OperationStack.Count > m_LastOperationStackCount)
                {
                    newCommands = m_OperationStack.Take(m_OperationStack.Count - m_LastOperationStackCount);
                }
                else
                {
                    newCommands = m_RedoStack.Take(m_LastOperationStackCount - m_OperationStack.Count);
                }
                return newCommands.Any(e => e.NeedsSave);
            }
            return false;
        }


        public bool CanUndo() { return m_OperationStack.Count > 0; }
        public bool CanRedo() { return m_RedoStack.Count > 0; }

        void Awake()
        {
            m_OperationStack = new Stack<BaseCommand>();
            m_LastOperationStackCount = 0;
            m_RedoStack = new Stack<BaseCommand>();
            m_HasVisibleObjects = false;
            m_MemoryExceeded = false;
            m_MemoryWarningAccepted = false;
            m_LastCheckedVertCount = 0;
            m_UndoBatchMesh = GameObject.Instantiate(m_UndoBatchMeshPrefab);
            m_Instance = this;
            m_xfSketchInitial_RS = TrTransform.identity;

            m_MemoryWarningVertCount = App.PlatformConfig.GetMemoryWarningVertCount(
                App.UserConfig.Flags.MemoryWarningVertCount);
        }

        void Update()
        {
            // Brute force, but this should short circuit early.
            m_HasVisibleObjects = m_MemoryList.Any(obj => obj.IsGeometryEnabled);

            // This may be unnecessary to do every frame.  We may, instead, want to do it after
            // specific operations.
            CheckSketchForOverMemoryLimit();

            if (m_DeleteStrokes.Count > 0 || m_RepaintStrokeParent != null)
            {
                ClearRedo();
                if (m_DeleteStrokes.Count > 0)
                {
                    var parent = new BaseCommand();
                    // TODO: should this be done in deterministic order?
                    foreach (Stroke stroke in m_DeleteStrokes)
                    {
                        new DeleteStrokeCommand(stroke, parent);

                        switch (stroke.m_Type)
                        {
                            case Stroke.Type.BrushStroke:
                                InitUndoObject(stroke.m_Object.GetComponent<BaseBrushScript>());
                                break;
                            case Stroke.Type.BatchedBrushStroke:
                                InitUndoObject(stroke.m_BatchSubset);
                                break;
                            case Stroke.Type.NotCreated:
                                Debug.LogError("Unexpected: MemorizeDeleteSelection NotCreated stroke");
                                break;
                        }
                    }

                    PerformAndRecordCommand(parent);
                    m_DeleteStrokes.Clear();
                }
                if (m_RepaintStrokeParent != null)
                {
                    PerformAndRecordCommand(m_RepaintStrokeParent);
                    m_RepaintStrokeParent = null;
                    m_RepaintGroupBatch.Clear();
                }
                OperationStackChanged?.Invoke();
            }
        }

        /// Duplicates a stroke. Duplicated strokes have a timestamp that corresponds to the current time.
        public Stroke DuplicateStroke(Stroke srcStroke, CanvasScript canvas, TrTransform? transform, bool absoluteScale = false)
        {
            Stroke duplicate = new Stroke(srcStroke);
            duplicate.m_MultiplayerContributorId = Guid.Empty;
            duplicate.m_MultiplayerContributorNickname = null;
            duplicate.m_PreviousCanvas = srcStroke.m_PreviousCanvas;
            if (srcStroke.m_Type == Stroke.Type.BatchedBrushStroke)
            {
                if (transform != null)
                {
                    // If this fires, consider adding transform support to CreateGeometryByCopying
                    Debug.LogWarning("Unexpected: Taking slow DuplicateStroke path");
                    duplicate.Recreate(transform, canvas, absoluteScale);
                }
                else
                {
                    duplicate.CopyGeometry(canvas, srcStroke);
                }
            }
            else
            {
                duplicate.Recreate(transform, canvas, absoluteScale);
            }
            UpdateTimestampsToCurrentSketchTime(duplicate);
            RecordStrokeInCurrentTimeSession(duplicate);
            MemoryListAdd(duplicate);
            return duplicate;
        }

        /// Returns true if the command was recorded (either on its own or merged into an existing
        /// command), false if it was discarded without being executed.
        public bool PerformAndRecordCommand(BaseCommand command, bool discardIfNotMerged = false, bool invoke = true)
        {
            if (!command.IsAvailable) return false;
            SketchSurfacePanel.m_Instance.m_LastCommand = command;
            bool discardCommand = discardIfNotMerged;
            BaseCommand delta = command;
            ClearRedo();
            while (m_OperationStack.Any())  // Are there any commands on the undo stack?
            {
                BaseCommand top = m_OperationStack.Pop();
                if (!top.Merge(command))  // Have we hit a command we can't merge?
                {
                    m_OperationStack.Push(top);
                    break;
                }
                discardCommand = false;  // We're still merging
                command = top;
            }
            if (discardCommand) // Nothing merged and the caller asked us to discard in that case
            {
                command.Dispose();
                return false;
            }
            // Either something merged, or the caller wants this recorded regardless
            delta.Redo();
            m_OperationStack.Push(command);
            OperationStackChanged?.Invoke();

            if (invoke)
            {
                CommandPerformed?.Invoke(command);
            }
            return true;
        }

        /// Executes and records a network-synchronized command.
        /// Note: This method does not include merge logic or parent-child relationship checks,
        /// as these are already handled by the PhotonRPC system.
        public void PerformAndRecordNetworkCommand(BaseCommand command, bool discard = false)
        {
            BaseCommand delta = command;
            delta.Redo();
            if (!discard) m_NetworkStack.Push(command);
            NetworkOperationStackChanged?.Invoke();
        }

        // TODO: deprecate in favor of PerformAndRecordCommand
        // Used by BrushStrokeCommand and ModifyLightCommmand while in Disco mode
        // IMPORTANT: Bypasses the check for Command.IsAvailable (currently used for multiplayer view-only mode)
        public void RecordCommand(BaseCommand command)
        {
            ClearRedo();
            while (m_OperationStack.Any())
            {
                BaseCommand top = m_OperationStack.Pop();
                if (!top.Merge(command))
                {
                    m_OperationStack.Push(top);
                    break;
                }
                command = top;
            }
            m_OperationStack.Push(command);
            OperationStackChanged?.Invoke();
            CommandPerformed?.Invoke(command);
        }

        /// Returns approximate latest timestamp from the stroke list (including deleted strokes).
        /// If there are no strokes, raise System.InvalidOperationException
        public double GetApproximateLatestTimestamp()
        {
            if (m_MemoryList.Count > 0)
            {
                var obj = m_MemoryList.Last.Value;
                return obj.TailTimestampMs / 1000f;
            }
            throw new InvalidOperationException();
        }

        /// Returns the earliest timestamp from the stroke list (including deleted strokes).
        /// If there are no strokes, raise System.InvalidOperationException
        public double GetEarliestTimestamp()
        {
            if (m_MemoryList.Count > 0)
            {
                var obj = m_MemoryList.First.Value;
                return obj.HeadTimestampMs / 1000f;
            }
            throw new InvalidOperationException();
        }

        private static bool StrokeTimeLT(Stroke a, Stroke b)
        {
            return (a.HeadTimestampMs < b.HeadTimestampMs);
        }

        private static bool StrokeTimeLTE(Stroke a, Stroke b)
        {
            return !StrokeTimeLT(b, a);
        }

        // The memory list by time is updated-- control points are expected to be initialized
        // and immutable. This includes the timestamps on the control points.
        public void MemoryListAdd(Stroke stroke)
        {
            Debug.Assert(stroke.m_Type == Stroke.Type.NotCreated ||
                stroke.m_Type == Stroke.Type.BrushStroke ||
                stroke.m_Type == Stroke.Type.BatchedBrushStroke);
            if (stroke.m_ControlPoints.Length == 0)
            {
                Debug.LogWarning("Unexpected zero-length stroke");
                return;
            }

            // add to sequence-time list
            // We add to furthest position possible in the list (i.e. following all strokes
            // with lead control point timestamp LTE the new one).  This ensures that grouped
            // strokes are not divided, given that such strokes must have identical timestamps.
            // NOTE: O(1) given expected timestamp order of strokes in the .tilt file.
            var node = stroke.m_NodeByTime;
            if (m_MemoryList.Count == 0 || StrokeTimeLT(stroke, m_MemoryList.First.Value))
            {
                m_MemoryList.AddFirst(node);
            }
            else
            {
                // find insert position-- most efficient for "not too far ahead of current position" case
                var addAfter = m_CurrentNodeByTime;
                if (addAfter == null || StrokeTimeLT(stroke, addAfter.Value))
                {
                    addAfter = m_MemoryList.First;
                }
                while (addAfter.Next != null && StrokeTimeLTE(addAfter.Next.Value, stroke))
                {
                    addAfter = addAfter.Next;
                }
                m_MemoryList.AddAfter(addAfter, node);
            }
            m_CurrentNodeByTime = node;

            // add to scene playback
            if (m_ScenePlayback != null)
            {
                m_ScenePlayback.AddStroke(stroke);
            }
        }

        public void SetStrokeTimeSessions(StrokeTimeSessionMetadata[] sessions)
        {
            m_StrokeTimeSessions.Clear();
            m_CurrentStrokeTimeSession = null;
            m_PendingStrokeTimeSession = null;

            if (sessions == null)
            {
                return;
            }

            foreach (var session in sessions)
            {
                if (session == null)
                {
                    continue;
                }

                m_StrokeTimeSessions.Add(new StrokeTimeSessionMetadata
                {
                    StartUtcMs = session.StartUtcMs,
                    StartSketchTimeMs = session.StartSketchTimeMs,
                    EndSketchTimeMs = session.EndSketchTimeMs,
                });
            }
        }

        public StrokeTimeSessionMetadata[] GetStrokeTimeSessionsForSaving()
        {
            if (m_StrokeTimeSessions.Count == 0)
            {
                return null;
            }

            return m_StrokeTimeSessions.Select(session => new StrokeTimeSessionMetadata
            {
                StartUtcMs = session.StartUtcMs,
                StartSketchTimeMs = session.StartSketchTimeMs,
                EndSketchTimeMs = session.EndSketchTimeMs,
            }).ToArray();
        }

        internal StrokeTimeSessionMetadata[] AddAdditiveStrokeTimeSessions(
            StrokeTimeSessionMetadata[] sessions, uint timestampOffset)
        {
            if (sessions == null || sessions.Length == 0)
            {
                return Array.Empty<StrokeTimeSessionMetadata>();
            }

            var shiftedSessions = new List<StrokeTimeSessionMetadata>();
            foreach (var session in sessions)
            {
                if (session == null || session.EndSketchTimeMs < session.StartSketchTimeMs)
                {
                    Debug.LogWarning(
                        "[AdditiveStrokeClock] Ignoring invalid imported stroke time session.");
                    continue;
                }

                try
                {
                    var shiftedSession = new StrokeTimeSessionMetadata
                    {
                        StartUtcMs = session.StartUtcMs,
                        StartSketchTimeMs = checked(
                            session.StartSketchTimeMs + timestampOffset),
                        EndSketchTimeMs = checked(
                            session.EndSketchTimeMs + timestampOffset),
                    };
                    shiftedSessions.Add(shiftedSession);
                }
                catch (OverflowException)
                {
                    Debug.LogWarning("[AdditiveStrokeClock] Ignoring imported stroke time session whose shifted timestamps overflow uint.");
                }
            }

            RestoreStrokeTimeSessions(shiftedSessions);
            return shiftedSessions.ToArray();
        }

        internal void RestoreStrokeTimeSessions(
            IEnumerable<StrokeTimeSessionMetadata> sessions)
        {
            if (sessions == null)
            {
                return;
            }

            foreach (var session in sessions)
            {
                if (session != null && !m_StrokeTimeSessions.Any(existing =>
                        existing.StartUtcMs == session.StartUtcMs &&
                        existing.StartSketchTimeMs == session.StartSketchTimeMs &&
                        existing.EndSketchTimeMs == session.EndSketchTimeMs))
                {
                    m_StrokeTimeSessions.Add(session);
                }
            }
        }

        internal void RestoreTargetedStrokeTimeSession(
            StrokeTimeSessionMetadata session, Stroke stroke)
        {
            if (session == null || stroke == null || stroke.m_ControlPoints == null ||
                stroke.m_ControlPoints.Length == 0)
            {
                return;
            }

            StrokeTimeSessionMetadata existing = m_StrokeTimeSessions.FirstOrDefault(candidate =>
                candidate.StartUtcMs == session.StartUtcMs &&
                candidate.StartSketchTimeMs == session.StartSketchTimeMs);
            if (existing != null)
            {
                existing.EndSketchTimeMs = Math.Max(
                    existing.EndSketchTimeMs, stroke.TailTimestampMs);
                return;
            }

            m_StrokeTimeSessions.Add(new StrokeTimeSessionMetadata
            {
                StartUtcMs = session.StartUtcMs,
                StartSketchTimeMs = session.StartSketchTimeMs,
                EndSketchTimeMs = stroke.TailTimestampMs,
            });
        }

        internal void RemoveStrokeTimeSessions(
            IEnumerable<StrokeTimeSessionMetadata> sessions)
        {
            if (sessions == null)
            {
                return;
            }

            foreach (var session in sessions)
            {
                if (session != null)
                {
                    m_StrokeTimeSessions.Remove(session);
                }
            }
        }

        public bool TryGetStrokeTimeSession(
            Stroke stroke, out StrokeTimeSessionMetadata session)
        {
            session = null;
            if (stroke == null || stroke.m_ControlPoints == null ||
                stroke.m_ControlPoints.Length == 0)
            {
                return false;
            }

            for (int i = m_StrokeTimeSessions.Count - 1; i >= 0; --i)
            {
                var candidate = m_StrokeTimeSessions[i];
                if (candidate.StartSketchTimeMs <= stroke.HeadTimestampMs &&
                    candidate.EndSketchTimeMs >= stroke.TailTimestampMs)
                {
                    session = CopyStrokeTimeSession(candidate);
                    return true;
                }
            }

            return false;
        }

        public bool TryGetActiveStrokeTimeSession(out StrokeTimeSessionMetadata session)
        {
            var activeSession = m_CurrentStrokeTimeSession ?? m_PendingStrokeTimeSession;
            session = CopyStrokeTimeSession(activeSession);
            return session != null;
        }

        internal static bool TryConvertStrokeTimestampToSession(
            uint sourceTimestampMs,
            long sourceStartUtcMs,
            uint sourceStartSketchTimeMs,
            long targetStartUtcMs,
            uint targetStartSketchTimeMs,
            out uint targetTimestampMs)
        {
            long convertedTimestampMs;
            try
            {
                checked
                {
                    long pointUtcMs = sourceStartUtcMs +
                        ((long)sourceTimestampMs - sourceStartSketchTimeMs);
                    convertedTimestampMs = targetStartSketchTimeMs +
                        (pointUtcMs - targetStartUtcMs);
                }
            }
            catch (OverflowException)
            {
                targetTimestampMs = 0;
                return false;
            }

            if (convertedTimestampMs < uint.MinValue ||
                convertedTimestampMs > uint.MaxValue)
            {
                targetTimestampMs = 0;
                return false;
            }

            targetTimestampMs = (uint)convertedTimestampMs;
            return true;
        }

        private static StrokeTimeSessionMetadata CopyStrokeTimeSession(
            StrokeTimeSessionMetadata session)
        {
            if (session == null)
            {
                return null;
            }

            return new StrokeTimeSessionMetadata
            {
                StartUtcMs = session.StartUtcMs,
                StartSketchTimeMs = session.StartSketchTimeMs,
                EndSketchTimeMs = session.EndSketchTimeMs,
            };
        }

        public void BeginPendingStrokeTimeSession()
        {
            if (m_CurrentStrokeTimeSession != null)
            {
                return;
            }

            uint currentSketchTimeMs = (uint)(App.Instance.CurrentSketchTime * 1000);
            m_PendingStrokeTimeSession = new StrokeTimeSessionMetadata
            {
                StartUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
                StartSketchTimeMs = currentSketchTimeMs,
                EndSketchTimeMs = currentSketchTimeMs,
            };
        }

        internal void EndCurrentStrokeTimeSession()
        {
            m_CurrentStrokeTimeSession = null;
            m_PendingStrokeTimeSession = null;
        }

        public void RecordStrokeInCurrentTimeSession(Stroke stroke)
        {
            if (stroke == null || stroke.m_ControlPoints == null ||
                stroke.m_ControlPoints.Length == 0)
            {
                return;
            }

            if (m_CurrentStrokeTimeSession == null)
            {
                if (m_PendingStrokeTimeSession != null)
                {
                    long elapsedToFirstPointMs =
                        (long)stroke.HeadTimestampMs -
                        m_PendingStrokeTimeSession.StartSketchTimeMs;
                    m_CurrentStrokeTimeSession = new StrokeTimeSessionMetadata
                    {
                        StartUtcMs = m_PendingStrokeTimeSession.StartUtcMs +
                            elapsedToFirstPointMs,
                        StartSketchTimeMs = stroke.HeadTimestampMs,
                        EndSketchTimeMs = stroke.TailTimestampMs,
                    };
                }
                else
                {
                    long currentSketchTimeMs = (long)(App.Instance.CurrentSketchTime * 1000);
                    long elapsedSinceStrokeStartMs =
                        currentSketchTimeMs - stroke.HeadTimestampMs;
                    m_CurrentStrokeTimeSession = new StrokeTimeSessionMetadata
                    {
                        StartUtcMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() -
                            elapsedSinceStrokeStartMs,
                        StartSketchTimeMs = stroke.HeadTimestampMs,
                        EndSketchTimeMs = stroke.TailTimestampMs,
                    };
                }

                m_PendingStrokeTimeSession = null;
                m_StrokeTimeSessions.Add(m_CurrentStrokeTimeSession);
                return;
            }

            if (stroke.HeadTimestampMs < m_CurrentStrokeTimeSession.StartSketchTimeMs)
            {
                uint adjustmentMs =
                    m_CurrentStrokeTimeSession.StartSketchTimeMs - stroke.HeadTimestampMs;
                m_CurrentStrokeTimeSession.StartUtcMs -= adjustmentMs;
                m_CurrentStrokeTimeSession.StartSketchTimeMs = stroke.HeadTimestampMs;
            }

            m_CurrentStrokeTimeSession.EndSketchTimeMs = Math.Max(
                m_CurrentStrokeTimeSession.EndSketchTimeMs, stroke.TailTimestampMs);
        }

        public void MemorizeBatchedBrushStroke(
            BatchSubset subset, Color rColor, Guid brushGuid,
            float fBrushSize, float brushScale,
            List<PointerManager.ControlPoint> rControlPoints, StrokeFlags strokeFlags,
            StencilWidget stencil, float lineLength, int seed,
            bool isFinalStroke,
            List<Color32?> controlPointColors = null,
            ColorOverrideMode colorMode = ColorOverrideMode.None)
        {
            // NOTE: PointerScript calls ClearRedo() in batch case

            Stroke rNewStroke = new Stroke();
            rNewStroke.m_Type = Stroke.Type.BatchedBrushStroke;
            rNewStroke.m_BatchSubset = subset;
            rNewStroke.m_ControlPoints = rControlPoints.ToArray();
            rNewStroke.m_ControlPointsToDrop = new bool[rNewStroke.m_ControlPoints.Length];
            rNewStroke.m_Color = rColor;
            rNewStroke.m_BrushGuid = brushGuid;
            rNewStroke.m_BrushSize = fBrushSize;
            rNewStroke.m_BrushScale = brushScale;
            rNewStroke.m_Flags = strokeFlags;
            rNewStroke.m_Seed = seed;
            rNewStroke.m_OverrideColors = controlPointColors;
            rNewStroke.m_ColorOverrideMode = colorMode;
            subset.m_Stroke = rNewStroke;
            RecordStrokeInCurrentTimeSession(rNewStroke);

            PerformAndRecordCommand(
                new BrushStrokeCommand(
                    rNewStroke,
                    stencil,
                    lineLength,
                    ApiManager.Instance.ActiveUndo
                ),
                invoke: isFinalStroke
            );

            if (m_SanityCheckStrokes)
            {
                SanityCheckGeometryGeneration(rNewStroke);
                //SanityCheckVersusReplacementBrush(rNewObject);
            }
            MemoryListAdd(rNewStroke);

            TiltMeterScript.m_Instance.AdjustMeter(rNewStroke, up: true);
        }

        public void MemorizeBrushStroke(
            BaseBrushScript brushScript, Color rColor, Guid brushGuid,
            float fBrushSize, float brushScale,
            List<PointerManager.ControlPoint> rControlPoints,
            StrokeFlags strokeFlags,
            StencilWidget stencil, float lineLength,
            List<Color32?> controlPointColors = null,
            ColorOverrideMode colorMode = ColorOverrideMode.None)
        {
            ClearRedo();

            Stroke rNewStroke = new Stroke();
            rNewStroke.m_Type = Stroke.Type.BrushStroke;
            rNewStroke.m_Object = brushScript.gameObject;
            rNewStroke.m_ControlPoints = rControlPoints.ToArray();
            rNewStroke.m_ControlPointsToDrop = new bool[rNewStroke.m_ControlPoints.Length];
            rNewStroke.m_Color = rColor;
            rNewStroke.m_BrushGuid = brushGuid;
            rNewStroke.m_BrushSize = fBrushSize;
            rNewStroke.m_BrushScale = brushScale;
            rNewStroke.m_Flags = strokeFlags;
            rNewStroke.m_OverrideColors = controlPointColors;
            rNewStroke.m_ColorOverrideMode = colorMode;
            brushScript.Stroke = rNewStroke;
            RecordStrokeInCurrentTimeSession(rNewStroke);

            SketchMemoryScript.m_Instance.RecordCommand(
                new BrushStrokeCommand(rNewStroke, stencil, lineLength, ApiManager.Instance.ActiveUndo));

            MemoryListAdd(rNewStroke);

            TiltMeterScript.m_Instance.AdjustMeter(rNewStroke, up: true);
        }

        /// Queues a stroke for deletion later in the frame. Because deletion is deferred,
        /// the stroke will _not_ look deleted when this function returns.
        ///
        /// It's an error to pass an already deleted stroke. Calling this
        /// multiple times on the same stroke is otherwise allowed.
        public void MemorizeDeleteSelection(Stroke strokeObj)
        {
            // Note for edit-during-playback:  erase selection only works on fully rendered
            // strokes so a guard against deletion of in-progress strokes isn't needed here.

            // It's only possible to detect double-delete if the stroke is batched, but
            // thankfully that's the common case.
            Debug.Assert(
                strokeObj.m_BatchSubset == null || strokeObj.m_BatchSubset.m_Active,
                "Deleting deleted stroke");

            if (!m_DeleteStrokes.Add(strokeObj))
            {
                // The API says this is ok; but it (currently) should never happen either.
                Debug.LogWarningFormat(
                    "Unexpected: enqueuing same stroke twice @ {0}",
                    Time.frameCount);
            }

            // When peer editing is on, the strokes the symmetry drew alongside this one go too.
            // Unlike the stroke itself, a peer may legitimately already be queued or erased - the
            // eraser often sweeps through several strokes of the same group.
            foreach (var peer in SymmetryPeerEditing.PeersOf(strokeObj))
            {
                if (peer.IsGeometryEnabled)
                {
                    m_DeleteStrokes.Add(peer);
                }
            }
        }

        public void MemorizeDeleteSelection(GameObject rObject)
        {
            var brush = rObject.GetComponent<BaseBrushScript>();
            if (brush)
            {
                MemorizeDeleteSelection(brush.Stroke);
            }
        }

        public void RepaintSelected(bool rebrush, bool recolor, bool resize, bool jitter)
        {
            float desiredSize = (1 / Coords.CanvasPose.scale) * PointerManager.m_Instance.MainPointer.BrushSizeAbsolute;
            Guid desiredGuid = PointerManager.m_Instance
                .GetPointer(InputManager.ControllerName.Brush).CurrentBrush.m_Guid;
            Color desiredColor = PointerManager.m_Instance.PointerColor;

            var strokes = SelectionManager.m_Instance.SelectedStrokes.ToList();
            var newColors = new List<Color>();
            var newGuids = new List<Guid>();
            var newSizes = new List<float>();

            foreach (var stroke in strokes)
            {
                GetRepaintParams(
                    stroke,
                    desiredGuid, desiredColor, desiredSize,
                    rebrush, recolor, resize, jitter,
                    out Color newColor, out Guid newGuid, out float newSize
                );
                newColors.Add(newColor);
                newGuids.Add(newGuid);
                newSizes.Add(newSize);
            }

            // A selected copy carries its linked group: the other copies are derived from it once
            // it is repainted. Nothing runs before the command is recorded, so the group's
            // instance data is still recorded from before the repaint.
            var repaint = new RepaintStrokeCommand(strokes, newColors, newGuids, newSizes);
            var groups = new HashSet<SymmetryStrokeGroup>();
            foreach (var stroke in strokes)
            {
                if (SymmetryPeerEditing.IsLinked(stroke) && groups.Add(stroke.SymmetryPeerGroup))
                {
                    RederiveSymmetryGroupCommand.Appearance(stroke, repaint);
                }
            }
            PerformAndRecordCommand(repaint);
        }



        public void GetRepaintParams(
            Stroke stroke,
            Guid desiredGuid, Color desiredColor, float desiredSize,
            bool rebrush, bool recolor, bool resize, bool jitter,
            out Color resultingColor, out Guid resultingGuid, out float resultingSize
        )
        {
            resultingGuid = rebrush ? desiredGuid : stroke.m_BrushGuid;
            resultingColor = recolor ? desiredColor : stroke.m_Color;
            resultingSize = resize ? desiredSize : stroke.m_BrushSize;

            // Is Jitter enabled?
            if (jitter)
            {
                float colorLuminanceMin = BrushCatalog.m_Instance.GetBrush(resultingGuid).m_ColorLuminanceMin;
                if (recolor) resultingColor = PointerManager.m_Instance.GenerateJitteredColor(colorLuminanceMin);
                if (resize)
                {
                    BrushDescriptor desc = BrushCatalog.m_Instance.GetBrush(resultingGuid);
                    resultingSize = PointerManager.m_Instance.GenerateJitteredSize(desc, resultingSize);
                }
            }
        }


        public bool MemorizeStrokeRepaint(Stroke stroke, bool recolor, bool rebrush, bool resize, bool jitter = false, bool force = false)
        {

            float desiredSize = (1 / Coords.CanvasPose.scale) * PointerManager.m_Instance.MainPointer.BrushSizeAbsolute;
            Guid desiredGuid = PointerManager.m_Instance
                .GetPointer(InputManager.ControllerName.Brush).CurrentBrush.m_Guid;
            Color desiredColor = PointerManager.m_Instance.PointerColor;

            // Don't run unless there's something to change
            if (
                force ||
                ((recolor && stroke.m_Color != desiredColor) ||
                (rebrush && stroke.m_BrushGuid != desiredGuid) ||
                (resize && stroke.m_BrushSize != desiredSize) ||
                (jitter && PointerManager.m_Instance.JitterEnabled))
            )
            {
                if (m_RepaintStrokeParent == null)
                {
                    m_RepaintStrokeParent = new BaseCommand();
                    m_RepaintGroupBatch.Clear();
                }
                var group = SymmetryPeerEditing.IsLinked(stroke) ? stroke.SymmetryPeerGroup : null;
                if (group != null && !m_RepaintGroupBatch.Add(group))
                {
                    // Another copy of this group is being repainted; this one follows it.
                    return true;
                }

                GetRepaintParams(
                    stroke,
                    desiredGuid, desiredColor, desiredSize,
                    rebrush, recolor, resize, jitter && PointerManager.m_Instance.JitterEnabled,
                    out Color newColor, out Guid newGuid, out float newSize
                );

                var positionJitter = PointerManager.m_Instance.positionJitter;
                if (positionJitter > 0)
                {
                    // Jitter positions
                    var newControlPoints = new PointerManager.ControlPoint[stroke.m_ControlPoints.Length];
                    for (var i = 0; i < stroke.m_ControlPoints.Length; i++)
                    {
                        PointerManager.ControlPoint cp = stroke.m_ControlPoints[i];
                        cp.m_Pos = PointerManager.m_Instance.GenerateJitteredPosition(cp.m_Pos, positionJitter);
                        newControlPoints[i] = cp;
                    }
                    new ModifyStrokePointsCommand(stroke, newControlPoints, m_RepaintStrokeParent);
                }

                new RepaintStrokeCommand(stroke, newColor, newGuid, newSize, m_RepaintStrokeParent);

                // The rest of the group is derived from the repainted copy, after it. Nothing in
                // the batch runs until the end of the frame, so the group's instance data is
                // still recorded from before the repaint.
                if (group != null)
                {
                    if (positionJitter > 0)
                    {
                        new RederiveSymmetryGroupCommand(stroke, m_RepaintStrokeParent);
                    }
                    else
                    {
                        RederiveSymmetryGroupCommand.Appearance(stroke, m_RepaintStrokeParent);
                    }
                }
                return true;
            }
            return false;
        }

        public bool MemorizeStrokeRepaint(GameObject rObject, bool recolor, bool rebrush, bool resize, bool jitter = false)
        {
            var brush = rObject.GetComponent<BaseBrushScript>();
            if (brush)
            {
                MemorizeStrokeRepaint(brush.Stroke, recolor, rebrush, resize, jitter);
                return true;
            }
            return false;
        }

        /// Removes stroke from our list only.
        /// It's the caller's responsibility to destroy if (if desired).
        public void RemoveMemoryObject(Stroke stroke)
        {
            var nodeByTime = stroke.m_NodeByTime;
            if (nodeByTime.List != null)
            { // implies stroke object
                if (m_CurrentNodeByTime == nodeByTime)
                {
                    m_CurrentNodeByTime = nodeByTime.Previous;
                }
                m_MemoryList.Remove(nodeByTime); // O(1)
                if (m_ScenePlayback != null)
                {
                    m_ScenePlayback.RemoveStroke(stroke);
                }
            }
        }

        // This function is a patch fix for bad data making its way in to save files.  Bad strokes
        // can't be detected until the geometry generation has run over the control points, so we
        // need to parse the memory list after load.  PointerScript.DetachLine() has an early discard
        // for strokes with bad data, so the empty geometry won't be added to the scene, but we'll
        // still have the entry in the memory list.  This function clears those out.
        public void SanitizeMemoryList()
        {
            LinkedListNode<Stroke> node = m_MemoryList.First;
            while (node != null)
            {
                LinkedListNode<Stroke> nextNode = node.Next;
                if (node.Value.m_Type == Stroke.Type.BatchedBrushStroke &&
                    node.Value.m_BatchSubset.m_VertLength == 0)
                {
                    m_MemoryList.Remove(node);
                }
                node = nextNode;
            }
        }

        public List<Stroke> GetAllUnselectedActiveStrokes(CanvasScript layer)
        {
            return m_MemoryList.Where(
                s => s.IsGeometryEnabled && s.Canvas == layer &&
                    (s.m_Type != Stroke.Type.BatchedBrushStroke ||
                    s.m_BatchSubset.m_VertLength > 0)).ToList();
        }

        public List<Stroke> GetAllActiveStrokes()
        {
            return m_MemoryList.Where(
                s => s.IsGeometryEnabled &&
                    (s.m_Type != Stroke.Type.BatchedBrushStroke ||
                    s.m_BatchSubset.m_VertLength > 0)).ToList();
        }

        public List<Stroke> GetAllActiveStrokes(CanvasScript layer)
        {
            return m_MemoryList.Where(
                s => s.IsGeometryEnabled && s.Canvas == layer &&
                    (s.m_Type != Stroke.Type.BatchedBrushStroke ||
                    s.m_BatchSubset.m_VertLength > 0)).ToList();
        }

        public List<Stroke> GetAllUnselectedActiveStrokes()
        {
            return GetAllUnselectedActiveStrokes(App.Scene.ActiveCanvas);
        }

        public void ClearRedo()
        {
            foreach (var command in m_RedoStack)
            {
                command.Dispose();
            }
            m_RedoStack.Clear();
        }

        public void ClearNetworkStack()
        {
            foreach (var command in m_NetworkStack)
            {
                command.Dispose();
            }
            m_NetworkStack.Clear();
            NetworkOperationStackChanged?.Invoke();
        }

        public void ClearMemory()
        {
            if (m_ScenePlayback != null)
            {
                // Ensure scene playback completes so that geometry is in state expected by rest of system.
                // TODO: Lift this restriction.  Artifact observed is a ghost stroke from previously deleted
                // scene appearing briefly.
                App.Instance.CurrentSketchTime = float.MaxValue;
                m_ScenePlayback.Update();
                m_ScenePlayback = null;
            }
            SelectionManager.m_Instance.ForgetStrokesInSelectionCanvas();
            ClearRedo();
            foreach (var item in m_MemoryList)
            {
                //skip batched strokes here because they'll all get dumped in ResetPools()
                if (item.m_Type != Stroke.Type.BatchedBrushStroke)
                {
                    item.DestroyStroke();
                }
            }
            m_OperationStack.Clear();
            OperationStackChanged?.Invoke();
            m_NetworkStack.Clear();
            NetworkOperationStackChanged?.Invoke();
            m_LastOperationStackCount = 0;
            ++m_UnrecordedChangesRevision;
            m_LastSavedUnrecordedChangesRevision = m_UnrecordedChangesRevision;
            m_MemoryList.Clear();
            m_StrokeTimeSessions.Clear();
            m_CurrentStrokeTimeSession = null;
            m_PendingStrokeTimeSession = null;
            SymmetryPeerPreview.Forget();
            SymmetryMirrors.Clear();
            App.GroupManager.ResetGroups();
            SelectionManager.m_Instance.OnFinishReset();
            m_CurrentNodeByTime = null;
            foreach (var canvas in App.Scene.AllCanvases)
            {
                canvas.BatchManager.ResetPools();
            }
            TiltMeterScript.m_Instance.ResetMeter();
            App.Instance.CurrentSketchTime = 0;
            App.Instance.AutosaveRestoreFileExists = false;
            m_HasVisibleObjects = false;
            m_MemoryExceeded = false;
            m_LastCheckedVertCount = 0;
            MemoryWarningAccepted = false;
            App.Switchboard.TriggerMemoryExceededChanged();
            SaveLoadScript.m_Instance.MarkAsAutosaveDone();
            SaveLoadScript.m_Instance.NewAutosaveFile();
            m_xfSketchInitial_RS = TrTransform.identity;
            Resources.UnloadUnusedAssets();
        }

        // Repaint in doesn't relate to the repaint command
        public IEnumerator<float> RepaintCoroutine()
        {
            int numStrokes = m_MemoryList.Count;
            int strokesRepainted = 0;
            int remainingStrokesPerSlice = 0;
            int totalPrevVerts = 0;
            int totalVerts = 0;

            // First, gather a bunch of info about our strokes.
            bool[] batchEnabled = new bool[m_MemoryList.Count];
            int batchEnabledIndex = 0;
            for (var node = m_MemoryList.First; node != null; node = node.Next)
            {
                // TODO: Should we skip this stroke if it's particles?
                var stroke = node.Value;
                if (stroke.m_Type == Stroke.Type.BatchedBrushStroke)
                {
                    totalPrevVerts += stroke.m_BatchSubset.m_VertLength;
                    batchEnabled[batchEnabledIndex] = stroke.IsGeometryEnabled;
                }
                Array.Clear(stroke.m_ControlPointsToDrop, 0, stroke.m_ControlPointsToDrop.Length);
                stroke.Uncreate();
                ++batchEnabledIndex;
            }

            // Clear pools.
            foreach (var canvas in App.Scene.AllCanvases)
            {
                canvas.BatchManager.ResetPools();
            }

            // Recreate strokes.
            batchEnabledIndex = 0;
            for (var node = m_MemoryList.First; node != null; node = node.Next)
            {
                // TODO: Should we skip this stroke if it's particles?
                var stroke = node.Value;
                stroke.Recreate();
                if (stroke.m_Type == Stroke.Type.BatchedBrushStroke)
                {
                    totalVerts += stroke.m_BatchSubset.m_VertLength;
                    if (!batchEnabled[batchEnabledIndex])
                    {
                        stroke.m_BatchSubset.m_ParentBatch.DisableSubset(stroke.m_BatchSubset);
                    }
                }
                strokesRepainted++;
                remainingStrokesPerSlice--;
                if (remainingStrokesPerSlice < 0)
                {
                    m_RepaintProgress = Mathf.Clamp01(strokesRepainted / (float)numStrokes);
                    yield return m_RepaintProgress;
                    remainingStrokesPerSlice = numStrokes / 100;
                }

                ++batchEnabledIndex;
            }

            // Report change to user.
            if (totalPrevVerts < totalVerts)
            {
                float vertChange = (float)totalVerts / (float)totalPrevVerts;
                float increasePercent = (vertChange - 1.0f) * 100.0f;
                int increaseReadable = (int)Mathf.Max(1.0f, Mathf.Floor(increasePercent));
                string report = "Sketch is " + increaseReadable.ToString() + "% larger.";
                OutputWindowScript.m_Instance.CreateInfoCardAtController(
                    InputManager.ControllerName.Wand,
                    report);
            }
            else if (totalPrevVerts > totalVerts)
            {
                float vertChange = (float)totalVerts / (float)totalPrevVerts;
                float decreasePercent = 100.0f - (vertChange * 100.0f);
                int decreaseReadable = (int)Mathf.Max(1.0f, Mathf.Floor(decreasePercent));
                string report = "Sketch is " + decreaseReadable.ToString() + "% smaller.";
                OutputWindowScript.m_Instance.CreateInfoCardAtController(
                    InputManager.ControllerName.Wand,
                    report);
            }
            else
            {
                OutputWindowScript.m_Instance.CreateInfoCardAtController(
                    InputManager.ControllerName.Wand,
                    "No change in sketch size.");
            }
            ControllerConsoleScript.m_Instance.AddNewLine("Sketch rebuilt! Vertex count: " +
                totalPrevVerts.ToString() + " -> " + totalVerts.ToString());

            m_RepaintCoroutine = null;
        }

        public void StepBack(bool invoke = true)
        {
            var comm = m_OperationStack.Pop();
            comm.Undo();
            m_RedoStack.Push(comm);
            OperationStackChanged?.Invoke();

            if (invoke)
            {
                CommandUndo?.Invoke(comm);
            }
        }

        public void StepForward(bool invoke = true)
        {
            var comm = m_RedoStack.Pop();
            comm.Redo();
            m_OperationStack.Push(comm);
            OperationStackChanged?.Invoke();

            if (invoke)
            {
                CommandRedo?.Invoke(comm);
            }
        }

        public static IEnumerable<Stroke> AllStrokes()
        {
            return m_Instance.m_MemoryList;
        }

        public static int AllStrokesCount()
        {
            return m_Instance.m_MemoryList.Count();
        }

        public List<Stroke> GetStrokesWithoutCommand()
        {
            return m_MemoryList
                .Where(stroke => stroke.Command == null)
                .OrderBy(s => s.HeadTimestampMs)
                .ToList();
        }

        public static void InitUndoObject(BaseBrushScript rBrushScript)
        {
            rBrushScript.CloneAsUndoObject();
        }

        public static void InitUndoObject(BatchSubset subset)
        {
            // TODO: Finish moving control of prefab into BatchManager
            subset.Canvas.BatchManager.CloneAsUndoObject(
                subset, m_Instance.m_UndoBatchMesh);
        }

        /// Restore stroke to its unrendered state, deleting underlying geometry.
        /// This is used by rewind functionality of ScenePlayback.
        /// TODO: Rather than destroying geometry for rewind, we should employ the hiding
        /// mechanism of the stroke erase / undo operations.
        public void UnrenderStrokeMemoryObject(Stroke stroke)
        {
            TiltMeterScript.m_Instance.AdjustMeter(stroke, up: false);
            stroke.Uncreate();
        }

        public void SetPlaybackMode(PlaybackMode mode, float distancePerSecond)
        {
            m_PlaybackMode = m_KeepPlaybackAliveForScrubbing && mode == PlaybackMode.Distance
                ? PlaybackMode.Timestamps : mode;
            m_DistancePerSecond = distancePerSecond;
        }

        public void SpeedUpMemoryDrawingSpeed()
        {
            m_DistancePerSecond *= 1.25f;
        }

        public void QuickLoadDrawingMemory()
        {
            if (m_ScenePlayback != null)
            {
                m_ScenePlayback.QuickLoadRemaining();
            }
        }

        /// timeline edit mode: if forEdit is true, play audio countdown and keep user pointers enabled
        private ScenePlaybackByTimeLayered CreateTimePlayback(IEnumerable<Stroke> strokes,
            IStrokePlaybackTimeline timeline = null)
        {
            if (PostProductionSettings.IsSessionActive)
            {
                timeline = PostProductionLayerTimeline.Wrap(timeline ?? new SketchTimeStrokePlaybackTimeline());
                if (m_ScrubbingEnabled)
                {
                    return new ScenePlaybackByTimeLayered.ScrubPlayback(strokes, timeline);
                }
            }
            return new ScenePlaybackByTimeLayered(strokes, timeline);
        }

        public void BeginDrawingFromMemory(bool bDrawFromStart, bool forEdit = false, bool playAudio = true)
        {
            BeginDrawingFromMemory(m_MemoryList, bDrawFromStart, forEdit, playAudio);
        }

        /// <summary>
        /// Overload that allows specifying exactly which strokes to render during playback.
        /// Use this for additive loading to avoid re-rendering existing strokes.
        /// </summary>
        public void BeginDrawingFromMemory(IEnumerable<Stroke> strokesToRender, bool bDrawFromStart, bool forEdit = false, bool playAudio = true)
        {
            if (bDrawFromStart)
            {
                switch (m_PlaybackMode)
                {
                    case PlaybackMode.Distance:
                    default:
                        m_ScenePlayback = new ScenePlaybackByStrokeDistance(strokesToRender);
                        if (playAudio) PointerManager.m_Instance.SetPointersAudioForPlayback();
                        break;
                    case PlaybackMode.Timestamps:
                        App.Instance.CurrentSketchTime = m_MemoryList.Count == 0 ? 0 : GetEarliestTimestamp();
                        m_ScenePlayback = CreateTimePlayback(strokesToRender);
                        break;
                    case PlaybackMode.RealTime:
                        if (RealTimeStrokePlaybackTimeline.TryCreate(
                            strokesToRender, out var realTimeTimeline))
                        {
                            var strokesInWallClockOrder = strokesToRender
                                .OrderBy(realTimeTimeline.GetHeadTimeMs)
                                .ToArray();
                            App.Instance.CurrentSketchTime = 0;
                            m_ScenePlayback = CreateTimePlayback(strokesInWallClockOrder, realTimeTimeline);
                        }
                        else
                        {
                            Debug.LogWarning("[RealTimePlayback] Sketch does not contain complete wall-clock metadata; using ordinary timestamp playback.");
                            App.Instance.CurrentSketchTime = m_MemoryList.Count == 0 ? 0 : GetEarliestTimestamp();
                            m_ScenePlayback = CreateTimePlayback(strokesToRender);
                        }
                        break;
                }
                m_IsInitialPlay = true;
            }

            if (!forEdit)
            {
                PointerManager.m_Instance.SetInPlaybackMode(true);
                PointerManager.m_Instance.RequestPointerRendering(false);
            }
        }

        /// returns true if there is more to draw
        public bool ContinueDrawingFromMemory()
        {
            if (m_ScenePlayback != null && !m_ScenePlayback.Update())
            {
                if (m_IsInitialPlay)
                {
                    m_IsInitialPlay = false;
                    if (m_ScenePlayback.MaxPointerUnderrun > 0)
                    {
                        Debug.LogFormat("Parallel pointer underrun during playback: deficient {0} pointers",
                            m_ScenePlayback.MaxPointerUnderrun);
                    }
                    // we're done-- however in timeline edit mode we keep playback alive to allow scrubbing
                    PointerManager.m_Instance.SetInPlaybackMode(false);
                    PointerManager.m_Instance.RequestPointerRendering(true);
                    if (!m_KeepPlaybackAliveForScrubbing)
                    {
                        m_ScenePlayback = null;
                    }
                }
                return false;
            }
            return true;
        }

        // Normal snapshots serialize enabled geometry. Finish scrubbing first so later strokes
        // are not silently omitted, leaving the playhead paused at the end after saving.
        public IEnumerator FinishScrubPlaybackForSave()
        {
            if (!m_KeepPlaybackAliveForScrubbing ||
                !(m_ScenePlayback is ScenePlaybackByTimeLayered playback))
            {
                yield break;
            }

            // One millisecond beyond the final point avoids truncating a fractional-second
            // clock conversion, and also renders zero-timestamp strokes (playback skips 0).
            double endTimeSeconds = (playback.GetEndTimeMs(m_MemoryList) + 1.0) / 1000.0;
            PostProductionPreviewController.HoldAt(endTimeSeconds);
            while (playback.Update())
            {
                yield return null;
            }
            // Do not use QuickLoadRemaining: its latched flag prevents subsequent scrubbing.
            PostProductionPreviewController.HoldAt(endTimeSeconds);
        }

        private void SortMemoryList()
        {
            var sorted = m_MemoryList.OrderBy(obj => obj.HeadTimestampMs).ToArray();
            m_MemoryList.Clear();
            foreach (var obj in sorted)
            {
                m_MemoryList.AddLast(obj.m_NodeByTime);
            }
        }

        // Rebuilds the scrub/playback timeline in place, keeping the current sketch time - used
        // when post-production per-layer time offsets change (the timeline captures them on
        // construction). Restart releases in-flight pointers, including strokes whose
        // offset puts their end at or before zero.
        // Starts fresh in the current mode, so a real-time timeline stays real-time.
        public void RebuildPlaybackKeepingTime()
        {
            if (m_ScenePlayback == null) { return; }
            var savedSketchTime = App.Instance.CurrentSketchTime;
            RestartScrubPlayback();
            App.Instance.CurrentSketchTime = savedSketchTime;
            m_ScenePlayback.Update();
        }

        // Starts a fresh scrub timeline from undrawn strokes. Unlike RebuildPlaybackKeepingTime
        // this doesn't rewind through the old timeline, so it also works on a discarded one or
        // one left finished by a quick load (which pins it to the end for good).
        public void RestartScrubPlayback()
        {
            // Distance playback cannot seek. Release an in-flight stroke before replacing it.
            if (m_ScenePlayback is ScenePlaybackByStrokeDistance distancePlayback)
            {
                distancePlayback.ClearPlayback();
            }
            else if (m_ScenePlayback is ScenePlaybackByTimeLayered timePlayback)
            {
                timePlayback.ReleasePlaybackPointers();
            }
            if (m_PlaybackMode == PlaybackMode.Distance)
            {
                m_PlaybackMode = PlaybackMode.Timestamps;
            }
            foreach (var stroke in m_MemoryList)
            {
                // An erased or undone stroke still owns disabled geometry. A future stroke
                // has no geometry at all. Only currently drawn strokes need tearing down.
                if (stroke.IsGeometryEnabled) { UnrenderStrokeMemoryObject(stroke); }
            }
            BeginDrawingFromMemory(bDrawFromStart: true, forEdit: true, playAudio: false);
        }

        // Redraw scene instantly and optionally re-sort by timestamp-- will drop frames and thrash mem.
        // For use by internal tools which mutate MemoryObjects.
        public void Redraw(bool doSort)
        {
            ClearRedo();
            if (m_ScenePlayback == null)
            {
                foreach (var obj in m_MemoryList)
                {
                    SketchMemoryScript.m_Instance.UnrenderStrokeMemoryObject(obj);
                }
                if (doSort) { SortMemoryList(); }
                m_ScenePlayback = new ScenePlaybackByStrokeDistance(m_MemoryList);
                m_ScenePlayback.QuickLoadRemaining();
                m_ScenePlayback.Update();
                m_ScenePlayback = null;
            }
            else
            { // timeline edit mode
                var savedSketchTime = App.Instance.CurrentSketchTime;
                App.Instance.CurrentSketchTime = 0;
                m_ScenePlayback.Update();
                if (doSort) { SortMemoryList(); }
                m_ScenePlayback = CreateTimePlayback(m_MemoryList);
                App.Instance.CurrentSketchTime = savedSketchTime;
                m_ScenePlayback.Update();
            }
        }

        //
        // Sanity-checking geometry generation
        //

        // Return a non-null error message if the mesh data is not identical
        private static string Compare(
            Vector3[] oldVerts, int iOldVert0, int iOldVert1,
            int[] oldTris, int iOldTri0, int iOldTri1,
            Vector2[] oldUv0s,
            BaseBrushScript newBrush)
        {

            Vector3[] newVerts;
            int nNewVerts;
            Vector2[] newUv0s;
            int[] newTris;
            int nNewTris;
            newBrush.DebugGetGeometry(out newVerts, out nNewVerts, out newUv0s, out newTris, out nNewTris);

            if (nNewVerts != iOldVert1 - iOldVert0)
            {
                return "vert count mismatch";
            }

            for (int i = 0; i < nNewVerts; ++i)
            {
                Vector3 vo = oldVerts[iOldVert0 + i];
                Vector3 vn = newVerts[i];
                if (vo != vn)
                {
                    return string.Format("vert mismatch @ {0}/{1}", i, nNewVerts);
                }
            }

            // Before enabling, we need a way of skipping this for brushes that
            // legitimately want randomized UVs. There is also a known nondeterminism
            // for QuadStripBrushStretchUV, though.
#if false
    if (oldUv0s != null) {
      if (newUv0s == null) {
        return "uv0 mismatch (loaded mesh has no UVs)";
      }
      for (int i = 0; i < nNewVerts; ++i) {
        Vector2 uvo = oldUv0s[iOldVert0 + i];
        Vector2 uvn = newUv0s[i];
        if (uvo != uvn) {
          return string.Format("uv mismatch @ {0}/{1}", i, nNewVerts);
        }
      }
    }
#endif

            if (nNewTris != iOldTri1 - iOldTri0)
            {
                return "tri count mismatch";
            }

            // Try to account for vert numbering
            {
                int triOffset = newTris[0] - oldTris[iOldTri0];
                for (int i = 0; i < nNewTris; ++i)
                {
                    int to = oldTris[iOldTri0 + i];
                    int tn = newTris[i];
                    if (to + triOffset != tn)
                    {
                        return string.Format("tri mismatch @ {0}/{1}", i, nNewTris);
                    }
                }
            }
            return null;
        }

        private static void SanityCheckVersusReplacementBrush(Stroke oldStroke)
        {
            BrushDescriptor desc = BrushCatalog.m_Instance.GetBrush(oldStroke.m_BrushGuid);
            BrushDescriptor replacementDesc = desc.m_Supersedes;
            if (replacementDesc == null)
            {
                return;
            }

            // Make a copy, since Begin/EndLineFromMemory mutate little bits of MemoryBrushStroke
            Stroke newStroke = new Stroke
            {
                m_BrushGuid = replacementDesc.m_Guid,
                m_IntendedCanvas = oldStroke.Canvas,
                m_ControlPoints = oldStroke.m_ControlPoints,
                m_BrushScale = oldStroke.m_BrushScale,
                m_BrushSize = oldStroke.m_BrushSize,
                m_Color = oldStroke.m_Color,
                m_Seed = oldStroke.m_Seed
            };
            Array.Copy(oldStroke.m_ControlPointsToDrop, newStroke.m_ControlPointsToDrop,
                oldStroke.m_ControlPointsToDrop.Length);

            newStroke.Recreate(TrTransform.T(new Vector3(0.5f, 0, 0)));
        }

        private static string Compare(Mesh oldMesh, BaseBrushScript newBrush)
        {
            Vector3[] verts = oldMesh.vertices;
            int[] tris = oldMesh.triangles;
            // There is no way of querying Unity what the format of uv0 is, so don't check it
            return Compare(verts, 0, verts.Length, tris, 0, tris.Length, null, newBrush);
        }

        // Generate geometry from stroke as if it were being played back.
        // If played-back geometry is different, complain and make the new stroke visible.
        // TODO: do more kinds of brushes
        private static void SanityCheckGeometryGeneration(Stroke oldStroke)
        {
            if (oldStroke.m_Type == Stroke.Type.BrushStroke)
            {
                if (oldStroke.m_Object.GetComponent<MeshFilter>() == null)
                {
                    // Stroke can't be checked
                    return;
                }
            }

            {
                BrushDescriptor desc = BrushCatalog.m_Instance.GetBrush(oldStroke.m_BrushGuid);
                if (desc == null || desc.m_Nondeterministic)
                {
                    // Stroke doesn't want to be checked
                    return;
                }
            }

            // Re-create geometry. PointerManager's pointer management is a complete mess.
            // "5" is the most-likely to be unused.
            var pointer = PointerManager.m_Instance.GetTransientPointer(5);

            // Make a copy, since Begin/EndLineFromMemory mutate little bits of MemoryBrushStroke
            Stroke newStroke = new Stroke();
            newStroke.m_BrushGuid = oldStroke.m_BrushGuid;
            newStroke.m_ControlPoints = oldStroke.m_ControlPoints;
            newStroke.m_BrushScale = oldStroke.m_BrushScale;
            newStroke.m_BrushSize = oldStroke.m_BrushSize;
            newStroke.m_Color = oldStroke.m_Color;
            newStroke.m_Seed = oldStroke.m_Seed;

            // Now swap r and b
            newStroke.m_Color.r = oldStroke.m_Color.b;
            newStroke.m_Color.b = oldStroke.m_Color.r;

            Array.Copy(oldStroke.m_ControlPointsToDrop, newStroke.m_ControlPointsToDrop,
                oldStroke.m_ControlPointsToDrop.Length);

            newStroke.m_Object = pointer.BeginLineFromMemory(newStroke, oldStroke.Canvas);
            pointer.UpdateLineFromStroke(newStroke);

            // Compare geometry
            string err;
            var newBrush = pointer.CurrentBrushScript;
            if (oldStroke.m_Type == Stroke.Type.BrushStroke)
            {
                Mesh oldMesh = oldStroke.m_Object.GetComponent<MeshFilter>().sharedMesh;
                err = Compare(oldMesh, newBrush);
            }
            else
            {
                BatchSubset oldMesh = oldStroke.m_BatchSubset;
                GeometryPool allGeom = oldMesh.m_ParentBatch.Geometry;

                Vector3[] verts = allGeom.m_Vertices.GetBackingArray();
                int[] tris = allGeom.m_Tris.GetBackingArray();

                // To avoid super complications, only check in the common case of
                // uv0 == Vector2[]
                Vector2[] uv0;
                if (allGeom.Layout.texcoord0.size == 2)
                {
                    uv0 = allGeom.m_Texcoord0.v2.GetBackingArray();
                }
                else
                {
                    uv0 = null;
                }

                err = Compare(
                    verts, oldMesh.m_StartVertIndex, oldMesh.m_StartVertIndex + oldMesh.m_VertLength,
                    tris, oldMesh.m_iTriIndex, oldMesh.m_iTriIndex + oldMesh.m_nTriIndex,
                    uv0, newBrush);
            }

            if (err != null)
            {
                // Use assert so it shows up in ExceptionRenderScript
                UnityEngine.Debug.Assert(false, string.Format("Sanity check stroke: {0}", err));
                newBrush.ApplyChangesToVisuals();

                // Turn off batching for this stroke because our batching system currently
                // can't handle strokes that aren't on the undo stack, in sketch memory, etc
                bool prevValue = App.Config.m_UseBatchedBrushes;
                App.Config.m_UseBatchedBrushes = false;
                pointer.EndLineFromMemory(newStroke, discard: false);
                App.Config.m_UseBatchedBrushes = prevValue;
            }
            else
            {
                pointer.EndLineFromMemory(newStroke, discard: true);
            }
        }

        // Modify a stroke in a way that tries to satisfy:
        // - No control points should be before CurrentSketchTime.
        //   (because they might overlap with previous points)
        // - Few control points should be after CurrentSketchTime
        //   (because they might overlap with to-be-drawn strokes)
        private static void UpdateTimestampsToCurrentSketchTime(Stroke stroke)
        {
            uint nowMs = (uint)(App.Instance.CurrentSketchTime * 1000);
            uint offsetMs = 0;
            uint nCp = (uint)stroke.m_ControlPoints.Length;
            for (uint iCp = 0; iCp < nCp; ++iCp)
            {
                stroke.m_ControlPoints[iCp].m_TimestampMs = nowMs + offsetMs++;
            }
        }

        // Negative numbers count backwards from most recent stroke.
        // -1 is most recent, -2 is next etc
        public static LinkedListNode<Stroke> GetNodeAtIndex(int index)
        {
            LinkedListNode<Stroke> node;
            if (index < 0)
            {
                index = m_Instance.StrokeCount - index;
                node = m_Instance.m_MemoryList.ElementAt(index).m_NodeByTime;
            }
            else
            {
                node = m_Instance.m_MemoryList.ElementAt(index).m_NodeByTime;
            }
            return node;
        }

        public static List<Stroke> GetStrokesBetween(int start, int end)
        {
            if (m_Instance.StrokeCount == 0) return new List<Stroke>();

            int index0, index1;
            int lastStrokeIndex = m_Instance.StrokeCount - 1;
            if (start < 0)
            {
                // Counting backwards so subtract from last index
                start += lastStrokeIndex;
            }
            if (end < 0)
            {
                // Counting backwards so subtract from last index
                end += lastStrokeIndex;
            }

            if (start <= end)
            {
                index0 = start;
                index1 = end;
            }
            else
            {
                index0 = end;
                index1 = start;
            }

            // Clamp
            index0 = Mathf.Min(index0, lastStrokeIndex);
            index1 = Mathf.Min(index1, lastStrokeIndex);
            index0 = Mathf.Max(index0, 0);
            index1 = Mathf.Max(index1, 0);

            var result = new List<Stroke>();
            int i = index0;
            var node = GetNodeAtIndex(index0);

            while (i <= index1)
            {
                result.Add(node.Value);
                i++;
                if (i > index1) break;
                node = node.Next;
                if (node == null)
                {
                    Debug.LogError($"Aborting early due to no next stroke in linked list");
                    break;
                }
            }

            return result;
        }

        public bool IsStrokeInMemory(Guid strokeGuid)
        {
            return m_MemoryList.Any(stroke => stroke.m_Guid == strokeGuid);
        }

        public bool IsCommandInStack(Guid commandGuid)
        {
            return FindCommandInStack(m_OperationStack, commandGuid) != null ||
                   FindCommandInStack(m_RedoStack, commandGuid) != null ||
                   FindCommandInStack(m_NetworkStack, commandGuid) != null;
        }

        public bool IsCommandInOperationStack(Guid commandGuid)
        {
            return FindCommandInStack(m_OperationStack, commandGuid) != null;
        }

        public bool IsCommandInRedoStack(Guid commandGuid)
        {
            return FindCommandInStack(m_RedoStack, commandGuid) != null;
        }

        public bool IsCommandInNetworkStack(Guid commandGuid)
        {
            return FindCommandInStack(m_NetworkStack, commandGuid) != null;
        }

        public BaseCommand FindNetworkCommand(Guid commandGuid)
        {
            return FindCommandInStack(m_NetworkStack, commandGuid);
        }

        private static BaseCommand FindCommandInStack(
            IEnumerable<BaseCommand> stack, Guid commandGuid)
        {
            foreach (BaseCommand command in stack)
            {
                BaseCommand match = FindCommandInTree(command, commandGuid);
                if (match != null) return match;
            }
            return null;
        }

        private static BaseCommand FindCommandInTree(
            BaseCommand command, Guid commandGuid)
        {
            if (command.Guid == commandGuid) return command;
            foreach (BaseCommand child in command.Children)
            {
                BaseCommand match = FindCommandInTree(child, commandGuid);
                if (match != null) return match;
            }
            return null;
        }

        public void SetTimeOffsetToAllStacks(int m_NetworkOffsetTimestamp)
        {
            SetTimeOffset(m_RedoStack, m_NetworkOffsetTimestamp);
            SetTimeOffset(m_OperationStack, m_NetworkOffsetTimestamp);
            SetTimeOffset(m_NetworkStack, m_NetworkOffsetTimestamp);
        }

        public void SetTimeOffset(Stack<BaseCommand> stack, int m_NetworkOffsetTimestamp)
        {
            foreach (BaseCommand c in stack)
            {
                if (c.NetworkTimestamp == null)
                    c.NetworkTimestamp = c.Timestamp - m_NetworkOffsetTimestamp;
            }
        }

        /// <summary>
        /// Directly renders a list of strokes without using the playback system.
        /// This is much more efficient for additive loading since it only renders the new strokes
        /// and doesn't destroy/recreate existing ones.
        /// </summary>
        public void RenderStrokesDirectly(List<Stroke> strokes)
        {
            if (strokes == null || strokes.Count == 0)
            {
                return;
            }

            var pointer = PointerManager.m_Instance.GetPointer(InputManager.ControllerName.Brush);
            var simplifier = QualityControls.m_Instance.StrokeSimplifier;

            foreach (var stroke in strokes)
            {
                // Skip strokes that are already rendered or belong to inactive subsets
                if (stroke.m_Type != Stroke.Type.NotCreated)
                {
                    continue;
                }
                if (stroke.m_BatchSubset != null && !stroke.m_BatchSubset.m_Active)
                {
                    continue;
                }

                var canvas = stroke.m_IntendedCanvas ?? App.ActiveCanvas;

                // Begin the stroke
                stroke.m_Object = pointer.BeginLineFromMemory(stroke, canvas);
                if (stroke.m_Object == null)
                {
                    continue; // Brush not found
                }
                stroke.m_Type = Stroke.Type.BrushStroke;

                // Calculate simplification if needed
                if (simplifier.Level > 0.0f)
                {
                    simplifier.CalculatePointsToDrop(stroke, pointer.CurrentBrushScript);
                }

                // Add all control points
                for (int i = 0; i < stroke.m_ControlPoints.Length; i++)
                {
                    if (!stroke.m_ControlPointsToDrop[i])
                    {
                        Color32 color = stroke.GetColor(i);
                        pointer.UpdateLineFromControlPoint(stroke.m_ControlPoints[i], color);
                    }
                }

                // Finalize the stroke
                pointer.UpdateLineVisuals();
                pointer.EndLineFromMemory(stroke);
            }
        }
    }
} // namespace TiltBrush
