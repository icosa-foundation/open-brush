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

namespace TiltBrush.FrameAnimation
{
    public class SplitFrameCommand : BaseCommand
    {
        private (int, int) m_TimelineLocation;
        private AnimationUI_Manager.KeyFrameOperation m_Operation;
        private BaseCommand m_DeselectCommand;
        AnimationUI_Manager m_Manager;
        bool m_IsApplied;
        bool m_ExpandTimeline;
        bool m_JustMoved = true;
        readonly int m_SplitFrame;
        AnimationUI_Manager.DeletedFrame m_DeletedFrame;

        public SplitFrameCommand()
        {
            m_Manager = App.Scene.animationUI_manager;
            m_TimelineLocation = m_Manager.GetCanvasLocation(App.Scene.ActiveCanvas);
            m_SplitFrame = m_Manager.FrameOn;
            if (SelectionManager.m_Instance.HasSelection)
            {
                m_DeselectCommand = SelectionManager.m_Instance.CreateEndSelectionCommand();
            }
        }

        public override bool NeedsSave => true;
        public override bool IsAvailable =>
            m_Manager.CanSplitKeyFrame(m_TimelineLocation.Item1, m_TimelineLocation.Item2, m_SplitFrame);

        protected override void OnRedo()
        {
            // Settle selected content onto its authored canvases before copying the drawing.
            m_DeselectCommand?.Redo();
            if (m_Operation?.Succeeded == true)
                m_Manager.RestoreKeyFrameOperation(m_Operation, m_Operation.Location);
            else
                m_Operation = m_Manager.SplitKeyFrame(m_TimelineLocation.Item1, m_TimelineLocation.Item2, m_SplitFrame);
            m_IsApplied = m_Operation.Succeeded;
        }

        protected override void OnDispose()
        {
            m_DeselectCommand?.Dispose();
            m_Manager.DiscardKeyFrameOperationUndoState(m_Operation, m_IsApplied);
        }

        protected override void OnUndo()
        {
            m_Manager.RestoreKeyFrameOperation(m_Operation, m_TimelineLocation);
            m_IsApplied = false;
            // Restore the selection only after the original drawing is current again.
            m_DeselectCommand?.Undo();
        }
    }
} // namespace TiltBrush.FrameAnimation
