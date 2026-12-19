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
using System.Linq;
using System.Collections.Generic;
using UnityEngine;
using OpenBrush.Multiplayer;

namespace TiltBrush
{
    /// Commands on the undo stack of SketchMemoryScript
    ///
    /// Subclasses should override the virtual methods to
    /// implement their custom behavior, and must either call
    /// the base class or be sure to recurse into children.
    public class BaseCommand : IDisposable
    {
        private Guid m_Guid;
        private BaseCommand m_Parent;
        protected List<BaseCommand> m_Children;
        private List<FrameAnimation.AnimationUI_Manager.DrawingAttachment> m_DrawingAttachments;
        private FrameAnimation.AnimationUI_Manager.EmptyExposure m_EmptyDestination;

        protected void CaptureDrawingDestination(CanvasScript canvas)
        {
            m_EmptyDestination = App.Scene?.animationUI_manager?.CaptureEmptyExposure(canvas);
        }

        protected CanvasScript ResolveDrawingDestination(CanvasScript canvas) =>
            m_EmptyDestination == null ? canvas : App.Scene.animationUI_manager.ResolveEditCanvas(m_EmptyDestination);

        internal void AttachDrawingForEdit(CanvasScript canvas)
        {
            var attachment = App.Scene?.animationUI_manager?.AttachEmptyExposure(canvas, m_EmptyDestination);
            m_EmptyDestination = null;
            if (attachment != null) (m_DrawingAttachments ??= new()).Add(attachment);
        }
        public bool HasChildren => m_Children.Count > 0;
        private int m_Timestamp;
        private int? m_NetworkTimestamp;

        public void SetParent(BaseCommand parent)
        {
            m_Parent = parent;
        }
        public int Timestamp
        {
            get { return m_Timestamp; }
            set { m_Timestamp = value; }
        }

        public int? NetworkTimestamp
        {
            get { return m_NetworkTimestamp; }
            set { m_NetworkTimestamp = value; }
        }

        public int ChildrenCount
        {
            get { return m_Children.Count; }
        }

        public Guid Guid
        {
            get { return m_Guid; }
        }

        public List<BaseCommand> Children
        {
            get { return m_Children.ToList(); }
        }

        public Guid ParentGuid
        {
            get { return m_Parent != null ? m_Parent.Guid : Guid.Empty; }
        }

        protected static Vector3 GetPositionForCommand(Stroke stroke)
        {
            var points = stroke.m_ControlPoints;
            Debug.Assert(points != null && points.Length > 0);
            return (points[0].m_Pos + points[points.Length - 1].m_Pos) * .5f;
        }

        protected static Vector3 GetPositionForCommand(Stroke[] strokes)
        {
            Debug.Assert(strokes != null);
            if (strokes.Length == 0) { return Vector3.zero; }
            return GetPositionForCommand(strokes[0]);
        }

        /// Create this command as a child of the passed command.
        /// Commands with parents should not be placed on the undo
        /// stack; only the root parent should be.
        /// The constructor should not mutate sketch state.
        public BaseCommand(BaseCommand parent = null)
        {
            m_Guid = Guid.NewGuid();
            m_Children = new List<BaseCommand>();
            if (parent != null)
            {
                parent.m_Children.Add(this);
                m_Parent = parent;
            }

            m_Timestamp = (int)(App.Instance.CurrentSketchTime * 1000); // convert to milliseconds
            m_NetworkTimestamp = MultiplayerManager.m_Instance?.GetNetworkedTimestampMilliseconds();
        }

        // constructor that takes an existing Guid and Timestamp used in multiplayer to mantain consistences of commands across peers
        public BaseCommand(Guid existingGuid, int timestamp, BaseCommand parent = null)
        {
            m_Guid = existingGuid;
            m_Children = new List<BaseCommand>();
            if (parent != null)
            {
                parent.m_Children.Add(this);
                m_Parent = parent;
            }
            m_Timestamp = timestamp;
            m_NetworkTimestamp = timestamp;
        }

        /// True if this command changes the sketch in a saveable
        /// manner. This command matters if any of its children do.
        virtual public bool NeedsSave
        {
            get
            {
                return m_Children.Count > 0 && m_Children.Any(c => c.NeedsSave);
            }
        }

        /// True if this command does not change any state. This should occur
        /// only due to merging of commands. This getter is properly overridden
        /// only for SwitchEnvironmentCommand and PropVisibleCommand as they are
        /// the only commands whose merge functions can put them in no-op states.
        virtual protected bool IsNoop { get { return false; } }

        public virtual bool IsAvailable => true;

        /// Undo this entire command tree.
        /// Parent is always undone after all children.
        /// Children are undone in reverse order.
        public void Undo()
        {
            int remaining = m_Children.Count;
            try
            {
                while (remaining > 0)
                {
                    m_Children[remaining - 1].Undo();
                    --remaining;
                }
                UndoSelf();
            }
            catch (FrameAnimation.DrawingBindingException)
            {
                // The history cursor stays on this group. Restore any siblings already undone.
                for (int i = remaining; i < m_Children.Count; ++i) m_Children[i].Redo();
                throw;
            }
        }

        private void UndoSelf()
        {
            if (m_DrawingAttachments != null)
                foreach (var attachment in m_DrawingAttachments) attachment.ValidateChange(false);
            OnUndo();
            if (m_DrawingAttachments != null)
                for (int i = m_DrawingAttachments.Count - 1; i >= 0; --i)
                    m_DrawingAttachments[i].SetAttached(false);
        }

        virtual protected void OnUndo() { }

        /// Redo this entire command tree.
        /// Parent is always redone before all children.
        /// Children are redone in order.
        public void Redo()
        {
            if (m_DrawingAttachments != null)
            {
                foreach (var attachment in m_DrawingAttachments) attachment.ValidateChange(true);
                foreach (var attachment in m_DrawingAttachments) attachment.SetAttached(true);
            }
            OnRedo();
            int applied = 0;
            try
            {
                for (; applied < m_Children.Count; ++applied) m_Children[applied].Redo();
            }
            catch (FrameAnimation.DrawingBindingException)
            {
                while (applied > 0) m_Children[--applied].Undo();
                UndoSelf();
                throw;
            }
        }

        virtual protected void OnRedo() { }

        /// API is only for undo/redo stack.
        /// Override to define how a command can merge with another.
        /// Returns true upon successful merge, otherwise false.
        /// This command is redone before other and undone after other.
        ///
        /// The base implementation discards no-op commands and should
        /// and should always be called by subclasses.
        public virtual bool Merge(BaseCommand other)
        {
            return other.IsNoop;
        }

        public virtual string Serialize()
        {
            return string.Empty;
        }

        /// Dispose of this entire command tree if there are any
        /// controlled resources.
        /// Parent is always destroyed after all children.
        /// Children are destroyed in reverse order.
        public void Dispose()
        {
            foreach (BaseCommand comm in m_Children.AsEnumerable().Reverse())
            {
                comm.Dispose();
            }
            OnDispose();
            ReleaseDrawingAttachments();
        }

        internal void ForgetDrawingHistory()
        {
            foreach (var child in m_Children) child.ForgetDrawingHistory();
            ReleaseDrawingAttachments();
        }

        private void ReleaseDrawingAttachments()
        {
            if (m_DrawingAttachments == null) return;
            foreach (var attachment in m_DrawingAttachments) attachment.Dispose();
            m_DrawingAttachments = null;
        }

        virtual protected void OnDispose() { }
    }
} // namespace TiltBrush
