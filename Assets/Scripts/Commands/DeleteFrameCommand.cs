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
    public class DeleteFrameCommand : BaseCommand
    {
        private readonly (int Track, int Frame) m_TimelineLocation;
        private readonly AnimationUI_Manager m_Manager;
        private readonly BaseCommand m_Deselect;
        private AnimationUI_Manager.DeleteFrameOperation m_Operation;
        private bool m_IsApplied;

        public DeleteFrameCommand()
        {
            m_Manager = App.Scene.animationUI_manager;
            m_TimelineLocation = m_Manager.GetActiveFrameLocation();
            if (AnimationUI_Manager.SelectionReferencesCanvas(App.Scene.ActiveCanvas))
                m_Deselect = SelectionManager.m_Instance.CreateEndSelectionCommand();
        }

        public override bool NeedsSave => true;
        public override bool IsAvailable =>
            m_Manager.CanDeleteKeyFrame(m_TimelineLocation.Item1, m_TimelineLocation.Item2);

        protected override void OnRedo()
        {
            // The detached drawing must own its selected strokes and widgets
            // before removal, or they will outlive it on the selection canvas.
            m_Deselect?.Redo();
            m_Operation = m_Manager.RemoveKeyFrame(m_TimelineLocation.Track, m_TimelineLocation.Frame);
            m_IsApplied = m_Operation.Succeeded;
            if (m_IsApplied) m_Operation.Location = m_TimelineLocation;
            else m_Deselect?.Undo();
        }

        protected override void OnDispose()
        {
            m_Deselect?.Dispose();
            if (m_IsApplied)
            {
                m_Manager.DiscardDeleteFrameOperationUndoState(m_Operation);
            }
        }

        protected override void OnUndo()
        {
            m_Manager.UndoDeleteFrameOperation(m_Operation);
            m_IsApplied = false;
            m_Deselect?.Undo();
        }
    }
} // namespace TiltBrush.FrameAnimation
