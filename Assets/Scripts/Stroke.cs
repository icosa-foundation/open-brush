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
using Object = UnityEngine.Object;

namespace TiltBrush
{
    [System.Serializable]
    public class Stroke : StrokeData
    {
        public enum Type
        {
            /// Brush stroke has not been realized into geometry (or whatever else it turns into)
            /// so we don't yet know whether it is batched or unbatched
            NotCreated,
            /// Brush stroke geometry exists in the form of a GameObject
            BrushStroke,
            /// Brush stroke geoemtry exists in the form of a BatchSubset
            BatchedBrushStroke,
        }

        // Instance API

        /// How the geometry is contained (if there is any)
        public Type m_Type = Type.NotCreated;

        // A native edit canvas can own live paint without a Unity brush object.
        // NotCreated alone also describes deleted strokes and playback placeholders.
        [NonSerialized] internal bool IsDeferredPaint;

        internal void MaterializePaint()
        {
            if (!IsDeferredPaint) return;
            Recreate();
            IsDeferredPaint = false;
            if (IsGeometryEnabled) TiltMeterScript.m_Instance.AdjustMeter(this, up: true);
        }

        /// Valid only when type == NotCreated. May be null.
        public CanvasScript m_IntendedCanvas;
        /// Selected strokes need to remember which canvas they came from
        public CanvasScript m_PreviousCanvas;
        /// Valid only when type == BrushStroke. Never null; will always have a BaseBrushScript.
        public GameObject m_Object;
        /// Valid only when type == BatchedBrushStroke.
        [NonSerialized] public BatchSubset m_BatchSubset;

        /// used by SketchMemoryScript.m_Instance.m_MemoryList (ordered by time)
        [NonSerialized] public LinkedListNode<Stroke> m_NodeByTime;
        // Tie-breaker for equal head timestamps in sketch memory. A layer move
        // changes the canvas index but leaves this order intact.
        [NonSerialized] internal long m_MemoryOrder = long.MaxValue;
        /// used by one of the lists in ScenePlayback (ordered by time)
        [NonSerialized] public LinkedListNode<Stroke> m_PlaybackNode;

        /// A copy of the StrokeData part of the stroke.
        /// Used for the saving thread to serialize the sketch.
        private StrokeData m_CopyForSaveThread;

        // Lua may hold several references to a stroke across edits and Undo.
        // Control points can change in place, so array identity alone is insufficient.
        [field: NonSerialized] internal uint DataRevision { get; private set; }

        /// The group this stroke is a part of. Cannot be null (as it is a struct).
        public new SketchGroupTag Group
        {
            get => m_Group;
            set
            {
                SketchWriter.PendingStrokeCopies.BeforeEdit(this);
                var oldGroup = m_Group;
                m_Group = value;
                InvalidateCopy();

                SelectionManager.m_Instance.OnStrokeRemovedFromGroup(this, oldGroup);
                SelectionManager.m_Instance.OnStrokeAddedToGroup(this);
            }
        }

        /// Which control points on the stroke should be dropped due to simplification
        public bool[] m_ControlPointsToDrop;

        /// The symmetry group this stroke belongs to, or null if it wasn't drawn with symmetry.
        public SymmetryStrokeGroup SymmetryPeerGroup => m_SymmetryGroup;

        /// Which of the symmetry's pointers drew this stroke; 0 is the pointer the user controls,
        /// -1 if unknown.
        public int SymmetryPointerIndex => m_SymmetryPointerIndex;

        /// The symmetry settings that were in place when this stroke was created;
        /// null if it wasn't drawn with symmetry.
        public SymmetrySettingsSnapshot SymmetrySettings => m_SymmetryGroup?.Mirror?.Settings;

        /// The other strokes that were created alongside this one by a symmetry mode.
        /// Empty if the stroke wasn't drawn with symmetry.
        public IEnumerable<Stroke> SymmetryPeers =>
            m_SymmetryGroup?.PeersOf(this) ?? Enumerable.Empty<Stroke>();

        public bool HasSymmetryPeers => m_SymmetryGroup != null && m_SymmetryGroup.Count > 1;

        /// Makes this stroke a member of the passed symmetry group.
        public void JoinSymmetryGroup(SymmetryStrokeGroup group, int pointerIndex)
        {
            if (group == null || ReferenceEquals(m_SymmetryGroup, group)) { return; }
            var canvas = Canvas == App.Scene.SelectionCanvas && m_PreviousCanvas != null
                ? m_PreviousCanvas : Canvas;
            if (group.Mirror == null ||
                (group.Mirror.Canvas != null && group.Mirror.Canvas != canvas)) { return; }
            SetSymmetryGroup(group, pointerIndex);
        }

        /// Puts this stroke in a group without checking that it is in the group's canvas: for
        /// undo restoring a membership while strokes are still on their way back.
        internal void SetSymmetryGroup(SymmetryStrokeGroup group, int pointerIndex)
        {
            if (ReferenceEquals(m_SymmetryGroup, group)) { return; }
            if (m_SymmetryGroup != null)
            {
                LeaveSymmetryGroup();
            }
            SketchWriter.PendingStrokeCopies.BeforeEdit(this);
            m_SymmetryGroup = group;
            m_SymmetryPointerIndex = pointerIndex;
            group?.Add(this);
            InvalidateCopy();
        }

        /// Removes this stroke from its symmetry group, along with its record of the symmetry
        /// settings, which the group owns.
        public void LeaveSymmetryGroup()
        {
            if (m_SymmetryGroup == null) { return; }
            SketchWriter.PendingStrokeCopies.BeforeEdit(this);
            var group = m_SymmetryGroup;
            m_SymmetryGroup = null;
            m_SymmetryPointerIndex = -1;
            group.Remove(this);
            InvalidateCopy();
        }

        /// The canvas this stroke is a part of.
        public CanvasScript Canvas
        {
            get
            {
                if (m_Type == Type.NotCreated)
                {
                    return m_IntendedCanvas;
                }
                else if (m_Type == Type.BatchedBrushStroke)
                {
                    return m_BatchSubset.Canvas;
                }
                else if (m_Type == Type.BrushStroke)
                {
                    // Null checking is needed because sketches that fail to load
                    // can create invalid strokes that with no script.
                    return m_Object?.GetComponent<BaseBrushScript>()?.Canvas;
                }
                else
                {
                    throw new InvalidOperationException();
                }
            }
        }

        /// True if stroke's geometry exists and is active.  E.g. prior to playback, strokes
        /// will not have a geometry representation in the scene.  Strokes which are erased
        /// but available for redo will have inactive geometry.
        public bool IsGeometryEnabled
        {
            get
            {
                return this.m_Object != null && this.m_Object.activeSelf ||
                    m_Type == Type.BatchedBrushStroke &&
                    m_BatchSubset.m_Active;
            }
        }

        /// True if this stroke should be displayed on playback (i.e. not an erased or undone stroke).
        /// TODO: the setter is never used -- is that a bug, or should we remove the field?
        public bool IsVisibleForPlayback { get; /*set;*/ } = true;

        public uint HeadTimestampMs
        {
            get { return this.m_ControlPoints[0].m_TimestampMs; }
        }

        public uint TailTimestampMs
        {
            get { return this.m_ControlPoints.Last().m_TimestampMs; }
        }

        public float SizeInLocalSpace
        {
            get
            {
                return m_BrushScale * m_BrushSize;
            }
        }

        public float SizeInRoomSpace
        {
            get
            {
                // Deferred paint has a canvas pose but no Unity batch or brush object.
                var localToRoom = Coords.AsRoom[IsDeferredPaint ? Canvas.transform : StrokeTransform];
                return localToRoom.scale * SizeInLocalSpace;
            }
        }

        // Selection and timeline edits operate in the owning canvas, even when
        // the renderer is hidden or the brush isn't part of a batch.
        internal Bounds CanvasBounds
        {
            get
            {
                if (m_BatchSubset != null) return m_BatchSubset.m_Bounds;
                var renderer = m_Object != null ? m_Object.GetComponent<Renderer>() : null;
                if (renderer != null)
                {
                    var toCanvas = Canvas.transform.worldToLocalMatrix * renderer.localToWorldMatrix;
                    var local = renderer.localBounds;
                    var min = local.min;
                    var max = local.max;
                    var bounds = new Bounds(toCanvas.MultiplyPoint3x4(min), Vector3.zero);
                    for (int i = 1; i < 8; ++i)
                    {
                        var corner = new Vector3((i & 1) == 0 ? min.x : max.x,
                            (i & 2) == 0 ? min.y : max.y, (i & 4) == 0 ? min.z : max.z);
                        bounds.Encapsulate(toCanvas.MultiplyPoint3x4(corner));
                    }
                    return bounds;
                }

                // Brushes that only spawn child objects still have a path.
                if (m_ControlPoints == null || m_ControlPoints.Length == 0) return default;
                var path = new Bounds(m_ControlPoints[0].m_Pos, Vector3.zero);
                foreach (var point in m_ControlPoints) path.Encapsulate(point.m_Pos);
                return path;
            }
        }

        /// Could be a batch or an individual object
        public Transform StrokeTransform
        {
            get
            {
                if (m_Object != null)
                {
                    return m_Object.transform;
                }
                else
                {
                    return m_BatchSubset.m_ParentBatch.transform;
                }
            }
        }

        public Stroke()
        {
            m_NodeByTime = new LinkedListNode<Stroke>(this);
            m_PlaybackNode = new LinkedListNode<Stroke>(this);
            m_Guid = Guid.NewGuid();
        }

        /// Clones the passed stroke into a new NotCreated stroke.
        ///
        /// Group affiliation is copied, implying that the resulting stroke:
        /// - must be put into the same sketch as 'existing'
        /// - is selectable, meaning the caller is responsible for getting it out of NotCreated
        /// The caller is responsible for setting result.Group = SketchGroupTag.None if
        /// those things aren't both true.
        ///
        /// TODO: semantics are cleaner & safer if group affiliation is not copied;
        /// caller can do it explicitly if desired.
        public Stroke(Stroke existing) : base(existing)
        {
            m_ControlPointsToDrop = new bool[existing.m_ControlPointsToDrop.Length];
            Array.Copy(existing.m_ControlPointsToDrop, m_ControlPointsToDrop,
                existing.m_ControlPointsToDrop.Length);

            // Alas, we can't chain constructor to this() because we chain to base(existing).
            // And we can't use field initializers for the linked list creation.
            m_NodeByTime = new LinkedListNode<Stroke>(this);
            m_PlaybackNode = new LinkedListNode<Stroke>(this);

            if (existing.m_Guid != null)
                m_Guid = Guid.NewGuid();

            // A copy is not a peer of the strokes the original was drawn with, and the record of
            // the symmetry settings belongs to that group, so the copy has neither.
            m_SymmetryGroup = null;
            m_SymmetryPointerIndex = -1;
        }

        /// Makes a copy of stroke, if one has not already been made.
        /// Should only be called by the 'ThreadedSave' method of SaveLoadScript
        public StrokeData GetCopyForSaveThread()
        {
            if (m_CopyForSaveThread == null)
            {
                m_CopyForSaveThread = new StrokeData(this);
            }
            return m_CopyForSaveThread;
        }

        public void InvalidateCopy()
        {
            m_CopyForSaveThread = null;
            unchecked { DataRevision++; }
        }

        /// Releases all resources owned by the stroke; consider the stroke unusable after this.
        ///
        /// It is important that this be called before trying to drop a Stroke
        /// into the garbage. Not doing so causes memory leaks:
        /// - Batch <-> BatchSubset link won't get torn down
        /// - BatchSubset <-> Stroke link won't get torn down
        /// - Batch will never become empty, and never get deallocated
        /// - Stroke will never become garbage because of the Batch -> Subset -> Stroke link
        public void DestroyStroke()
        {
            LeaveSymmetryGroup();
            Uncreate();
            // The object is still in a valid state; we should probably purposely vandalize it,
            // but some code might still erroneously use Destroy() when they mean Uncreate()
            // TODO: Find and fix those places
            //   m_Type = StrokeType.Destroyed;
            //   m_ControlPoints = null;
            //   m_CopyForSaveThread = null;
        }

        /// Sets type to NotCreated, releasing render resources if applicable.
        /// This means the subset will be destroyed!
        public void Uncreate()
        {
            // Save off before we lose the object/batch that tells us what canvas we're in
            m_IntendedCanvas = Canvas;

            if (m_Object != null)
            {
                Object.Destroy(m_Object);
                m_Object = null;
            }

            // TODO: instead of destroying, reuse the previous batch space if possible
            // (but be careful because the brush may have changed). Excessive use of Recreate()
            // will swiss-cheese our batches.
            if (m_BatchSubset != null)
            {
                // Invalidates subset; tears down Batch <-> Subset link
                m_BatchSubset.m_ParentBatch.RemoveSubset(m_BatchSubset);
                // Tear down Subset <-> Stroke link. Removing the Subset <-- Stroke link is
                // more for cleanliness than correctness; the Subset should get GC'd soon.
                // Maybe one of these references should be weak?
                m_BatchSubset.m_Stroke = null;
                m_BatchSubset = null;
            }

            m_Type = Type.NotCreated;
        }

        /// Like Recreate except the translation are interpreted as a destination point relative to the canvas
        /// (instead of how much to translate by). Rotation and scale are relative and applied after the translation.

        public void RecreateAt(TrTransform xf_CS)
        {
            TrTransform leftTransform = TrTransform.InvMul(TrTransform.T(CanvasBounds.center), xf_CS);
            Recreate(leftTransform);
        }

        /// Ensure there is geometry for this stroke, creating if necessary.
        /// Optionally also calls SetParent() or LeftTransformControlPoints() before creation.
        ///
        /// Assumes that any existing geometry is up-to-date with the data in the stroke;
        /// this assumption may be used for optimizations. Caller may therefore wish to
        /// call Uncreate() before calling Recreate().
        ///
        /// TODO: name is misleading because geo may be reused instead of recreated
        ///
        /// TODO: Consider moving the code from the "m_Type == StrokeType.BrushStroke"
        /// case of SetParentKeepWorldPosition() into here.
        public void Recreate(TrTransform? leftTransform = null, CanvasScript canvas = null, bool absoluteScale = false)
        {
            // TODO: Try a fast-path that uses VertexLayout+GeometryPool to modify geo directly
            if (leftTransform != null || m_Type == Type.NotCreated)
            {
                // Uncreate first, or SetParent() will do a lot of needless work
                Uncreate();
                if (canvas != null)
                {
                    SetParent(canvas);
                }
                if (leftTransform != null)
                {
                    LeftTransformControlPoints(leftTransform.Value, absoluteScale);
                }

                // PointerManager's pointer management is a complete mess.
                // "5" is the most-likely to be unused. It's terrible that this
                // needs to go through a pointer.
                var pointer = PointerManager.m_Instance.GetTransientPointer(5);
                pointer.RecreateLineFromMemory(this);
            }
            else if (canvas != null)
            {
                SetParent(canvas);
            }
            else
            {
                // It's already created, not being moved, not being reparented -- the only
                // reason the caller might have done this is they expected the geo to be destroyed
                // and recreated. They're not going to get that, so treat this as a logic error.
                // I expect this case will go away when the name/params get fixed to something
                // more reasonable
                throw new InvalidOperationException("Nothing to do");
            }
        }

        /// Similar to Recreate() but takes a fast path by copying geometry from another
        /// stroke, if possible.
        /// This only makes sense if the stroke has no geometry, so it's an error otherwise.
        public void CopyGeometry(CanvasScript targetCanvas, Stroke baseStroke)
        {
            if (m_Type != Type.NotCreated)
            {
                throw new InvalidOperationException("stroke must be NotCreated");
            }
            if (baseStroke.m_Type != Type.BatchedBrushStroke)
            {
                throw new InvalidOperationException("baseStroke must have batched geometry");
            }
            // Copy buffers directly.  Only works with batched brush stroke.
            m_BatchSubset = targetCanvas.BatchManager.CreateSubset(baseStroke.m_BatchSubset);
            m_BatchSubset.m_Stroke = this;
            m_Object = null;
            m_IntendedCanvas = null;
            m_Type = Type.BatchedBrushStroke;
        }

        // TODO: Possibly could optimize this in C++ for 11.5% of time in selection.
        private void LeftTransformControlPoints(TrTransform leftTransform, bool absoluteScale = false)
        {
            SketchWriter.PendingStrokeCopies.BeforeEdit(this);
            for (int i = 0; i < m_ControlPoints.Length; i++)
            {
                var point = m_ControlPoints[i];
                var xfOld = TrTransform.TR(point.m_Pos, point.m_Orient);
                var xfNew = leftTransform * xfOld;
                point.m_Pos = xfNew.translation;
                point.m_Orient = xfNew.rotation;
                m_ControlPoints[i] = point;
            }

            m_BrushScale *= absoluteScale
                ? Mathf.Abs(leftTransform.scale)
                : leftTransform.scale;
            InvalidateCopy();
        }

        private void LeftTransformControlPoints(Matrix4x4 leftTransform)
        {
            SketchWriter.PendingStrokeCopies.BeforeEdit(this);
            for (int i = 0; i < m_ControlPoints.Length; i++)
            {
                var point = m_ControlPoints[i];
                point.m_Pos = leftTransform.MultiplyPoint3x4(point.m_Pos);
                point.m_Orient = leftTransform.rotation * point.m_Orient;
                m_ControlPoints[i] = point;
            }

            m_BrushScale *= Mathf.Abs(leftTransform.lossyScale.x);
            InvalidateCopy();
        }

        /// Moves this stroke's geometry where it lies, keeping its control points in step.
        ///
        /// Cheap enough to do every frame: it transforms the vertices this stroke already owns
        /// inside its batch, rather than regenerating the geometry or copying it to another
        /// canvas. Only works for batched strokes; returns false for anything else, and for a
        /// stroke with no geometry yet.
        ///
        /// Pass updateControlPoints: false to move only what is drawn. Be careful with this:
        /// anything that rebuilds the stroke regenerates its geometry from its control points, so
        /// a stroke moved this way jumps back the moment another tool touches it. Only use it
        /// where nothing else can reach the stroke in the meantime.
        internal bool CanTransformGeometryInPlace =>
            m_Type == Type.BatchedBrushStroke && m_BatchSubset != null &&
            m_BatchSubset.m_ParentBatch != null;

        public bool TransformGeometryInPlace(TrTransform leftTransform, bool updateControlPoints = true)
        {
            if (!CanTransformGeometryInPlace) { return false; }
            m_BatchSubset.m_ParentBatch.TransformSubset(m_BatchSubset, leftTransform);
            if (updateControlPoints)
            {
                LeftTransformControlPoints(leftTransform);
            }
            return true;
        }

        /// Endpoint restoration for mirror undo and failed live moves. Does not require a batch
        /// and preserves erased/uncreated state. The caller supplies points in the current canvas.
        internal void RestoreMirrorControlPoints(PointerManager.ControlPoint[] points, float brushScale,
            TrTransform? geometryStep = null)
        {
            if (geometryStep.HasValue && geometryStep.Value.IsFinite() && geometryStep.Value.scale > 0 &&
                TransformGeometryInPlace(geometryStep.Value, updateControlPoints: false))
            {
                SketchWriter.PendingStrokeCopies.BeforeEdit(this);
                // Move the mesh cheaply, but restore the recorded data exactly rather than
                // accumulating inverse-transform rounding in the stroke's control points.
                m_ControlPoints = (PointerManager.ControlPoint[])points.Clone();
                m_BrushScale = brushScale;
                InvalidateCopy();
                return;
            }
            RebuildPreservingVisibility(() =>
            {
                m_ControlPoints = (PointerManager.ControlPoint[])points.Clone();
                m_BrushScale = brushScale;
            });
        }

        /// Replaces everything that shapes and colours a stroke's geometry, for a symmetry copy
        /// being derived from another member of its group. Like RestoreMirrorControlPoints, it
        /// preserves erased state.
        internal void ReplaceDerivedData(PointerManager.ControlPoint[] points, bool[] drops,
            float brushScale, List<Color32?> overrideColors, ColorOverrideMode overrideMode,
            Color color, Guid brushGuid, float brushSize)
        {
            RebuildPreservingVisibility(() =>
            {
                m_Color = color;
                m_BrushGuid = brushGuid;
                m_BrushSize = brushSize;
                m_ControlPoints = (PointerManager.ControlPoint[])points.Clone();
                m_ControlPointsToDrop = (bool[])drops.Clone();
                m_BrushScale = brushScale;
                m_OverrideColors = overrideColors?.ToList();
                m_ColorOverrideMode = overrideMode;
            });
        }

        internal void RebuildPreservingVisibility(Action replaceData)
        {
            SketchWriter.PendingStrokeCopies.BeforeEdit(this);
            bool hadGeometry = m_Type != Type.NotCreated;
            bool wasEnabled = hadGeometry && IsGeometryEnabled;
            if (hadGeometry) { Uncreate(); }
            replaceData();
            InvalidateCopy();
            if (hadGeometry)
            {
                Recreate();
                // This is geometry replacement, not another eraser operation. Hide() would
                // subtract from the tilt meter a second time for an already-erased stroke.
                if (!wasEnabled && m_Type == Type.BatchedBrushStroke)
                {
                    m_BatchSubset.m_ParentBatch.DisableSubset(m_BatchSubset);
                }
                else if (!wasEnabled && m_Type == Type.BrushStroke)
                {
                    m_Object.GetComponent<BaseBrushScript>().HideBrush(true);
                }
            }
        }

        /// Set the parent canvas of this stroke, preserving the _canvas_-relative position.
        /// There will be a pop if the previous and current canvases have different
        /// transforms.
        ///
        /// Directly analagous to Transform.SetParent, except strokes may not
        /// be parented to an arbitrary Transform, only to CanvasScript.
        public void SetParent(CanvasScript canvas)
        {
            CanvasScript prevCanvas = Canvas;
            if (prevCanvas == canvas)
            {
                return;
            }

            switch (m_Type)
            {
                case Type.BatchedBrushStroke:
                    {
                        // Shortcut: move geometry to new BatchManager rather than recreating from scratch
                        BatchSubset newSubset = canvas.BatchManager.CreateSubset(m_BatchSubset);
                        m_BatchSubset.m_ParentBatch.RemoveSubset(m_BatchSubset);
                        m_BatchSubset = newSubset;
                        m_BatchSubset.m_Stroke = this;
                        break;
                    }
                case Type.BrushStroke:
                    {
                        m_Object.transform.SetParent(canvas.transform, false);
                        break;
                    }
                case Type.NotCreated:
                    {
                        m_IntendedCanvas = canvas;
                        break;
                    }
            }
            App.Scene?.animationUI_manager?.NotifyStrokeCanvasChanged(
                this, prevCanvas, canvas);
        }

        /// Set the parent canvas of this stroke, preserving the scene-relative position.
        ///
        /// Slower than the other SetParent(), since the stroke might be recreated from scratch or
        /// transformed.  There will *not* be a pop if the brush's geometry generation is not
        /// transform-invariant.  So production brushes need to be checked to be transform-invariant
        /// some other way.
        ///
        /// Directly analagous to Transform.SetParent, except strokes may not
        /// be parented to an arbitrary Transform, only to CanvasScript.
        public void SetParentKeepWorldPosition(CanvasScript canvas, TrTransform? leftTransform = null)
        {
            CanvasScript prevCanvas = Canvas;
            if (prevCanvas == canvas)
            {
                return;
            }

            // Invariant is:
            //   newCanvas.Pose * newCP = prevCanvas.Pose * prevCP
            // Solve for newCp:
            //   newCP = (newCanvas.Pose.inverse * prevCanvas.Pose) * prevCP
            // The active track may be neither endpoint, especially when a
            // selection spans layers with different poses. Apply the same
            // relative transform to the mesh and its editable control points.
            if (!leftTransform.HasValue)
            {
                var from = prevCanvas.Pose;
                var to = canvas.Pose;
                leftTransform = from == to ? TrTransform.identity : to.inverse * from;
            }
            if (leftTransform.Value == TrTransform.identity)
            {
                SetParent(canvas);
                return;
            }
            if (m_Type == Type.NotCreated)
            {
                LeftTransformControlPoints(leftTransform.Value);
                SetParent(canvas);
                return;
            }

            if (m_Type == Type.BrushStroke)
            {
                Object.Destroy(m_Object);
                m_Object = null;

                m_Type = Type.NotCreated;
                m_IntendedCanvas = canvas;

                LeftTransformControlPoints(leftTransform.Value);
                // PointerManager's pointer management is a complete mess.
                // "5" is the most-likely to be unused. It's terrible that this
                // needs to go through a pointer.
                var pointer = PointerManager.m_Instance.GetTransientPointer(5);
                pointer.RecreateLineFromMemory(this);
            }
            else
            {
                Debug.Assert(m_Type == Type.BatchedBrushStroke);

                // Shortcut: modify existing geometry to new BatchManager rather than recreating from
                // scratch.
                BatchSubset newSubset = canvas.BatchManager.CreateSubset(m_BatchSubset, leftTransform);
                m_BatchSubset.m_ParentBatch.RemoveSubset(m_BatchSubset);
                m_BatchSubset = newSubset;
                m_BatchSubset.m_Stroke = this;
                LeftTransformControlPoints(leftTransform.Value);
            }
            App.Scene?.animationUI_manager?.NotifyStrokeCanvasChanged(this, prevCanvas, canvas);
        }

        public void Hide(bool hide)
        {
            switch (m_Type)
            {
                case Type.BrushStroke:
                    BaseBrushScript rBrushScript =
                        m_Object.GetComponent<BaseBrushScript>();
                    if (rBrushScript)
                    {
                        rBrushScript.HideBrush(hide);
                    }
                    break;
                case Type.BatchedBrushStroke:
                    var batch = m_BatchSubset.m_ParentBatch;
                    if (hide)
                    {
                        batch.DisableSubset(m_BatchSubset);
                    }
                    else
                    {
                        batch.EnableSubset(m_BatchSubset);
                    }
                    break;
                case Type.NotCreated:
                    Debug.LogError("Unexpected: NotCreated stroke");
                    break;
            }

            TiltMeterScript.m_Instance.AdjustMeter(this, up: !hide);
        }

        internal Batch RequireBrushBatch()
        {
            if (m_Type != Type.BatchedBrushStroke || m_BatchSubset?.m_ParentBatch == null)
            {
                throw new StrokeShaderModifierException("This stroke has no editable brush batch.");
            }
            return m_BatchSubset.m_ParentBatch;
        }

        private Batch RequireShaderBatch()
        {
            var batch = RequireBrushBatch();
            if (!Canvas.BatchManager.OneStrokePerBatch)
            {
                throw new StrokeShaderModifierException($"Please set OneStrokePerBatch=true for this stroke's layer");
            }
            return batch;
        }

        public void SetShaderClipping(float clipStart, float clipEnd)
        {
            var batch = RequireShaderBatch();
            var material = batch.InstantiatedMaterial;
            if (!material.HasFloat("_ClipStart") || !material.HasFloat("_ClipEnd"))
            {
                throw new StrokeShaderModifierException($"Brush material {material.name} does not support shader clipping");
            }
            float startIndex = clipStart * batch.Geometry.NumVerts;
            float endIndex = clipEnd * batch.Geometry.NumVerts;
            batch.InstantiatedMaterial.EnableKeyword("SHADER_SCRIPTING_ON");
            batch.InstantiatedMaterial.SetFloat("_ClipStart", startIndex);
            batch.InstantiatedMaterial.SetFloat("_ClipEnd", endIndex);
        }

        public void SetShaderFloat(string parameter, float value)
        {
            var batch = RequireShaderBatch();
            var material = batch.InstantiatedMaterial;
            if (!material.HasFloat(parameter))
            {
                throw new StrokeShaderModifierException($"Brush material {material.name} does not have a float parameter named {parameter}");
            }
            if (ApiManager.ParameterRequiresScriptingKeyword(parameter))
            {
                material.EnableKeyword("SHADER_SCRIPTING_ON");
            }
            material.SetFloat(parameter, value);
        }

        public void SetShaderColor(string parameter, ColorApiWrapper color)
        {
            var batch = RequireShaderBatch();
            var material = batch.InstantiatedMaterial;
            if (!material.HasColor(parameter))
            {
                throw new StrokeShaderModifierException($"Brush material {material.name} does not have a Color parameter named {parameter}");
            }
            batch.InstantiatedMaterial.SetColor(parameter, color._Color);
        }

        public void SetShaderTexture(string parameter, Texture2D image)
        {
            var batch = RequireShaderBatch();
            var material = batch.InstantiatedMaterial;
            if (!material.HasTexture(parameter))
            {
                throw new StrokeShaderModifierException($"Brush material {material.name} does not have a Texture parameter named {parameter}");
            }
            batch.InstantiatedMaterial.SetTexture(parameter, image);
        }

        public void SetShaderVector(string parameter, float x, float y = 0, float z = 0, float w = 0)
        {
            var batch = RequireShaderBatch();
            var material = batch.InstantiatedMaterial;
            if (!material.HasVector(parameter))
            {
                throw new StrokeShaderModifierException($"Brush material {material.name} does not have a vector parameter named {parameter}");
            }
            if (ApiManager.ParameterRequiresScriptingKeyword(parameter))
            {
                material.EnableKeyword("SHADER_SCRIPTING_ON");
            }
            material.SetVector(parameter, new Vector4(x, y, z, w));
        }
    }

    public class StrokeShaderModifierException : NotSupportedException
    {
        public StrokeShaderModifierException(string s) : base(s) { }
    }
} // namespace TiltBrush
