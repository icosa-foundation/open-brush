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
    public class MoveFrameCommand : BaseCommand
    {
        private readonly (int track, int frame) m_TimelineLocation;
        private readonly int m_FrameOnStart;
        private readonly AnimationUI_Manager m_Manager;
        private readonly bool m_MoveRight;
        private AnimationUI_Manager.KeyFrameOperation m_Operation;

        public MoveFrameCommand(bool movingRight)
        {
            m_Manager = App.Scene.animationUI_manager;
            m_TimelineLocation = m_Manager.GetCanvasLocation(App.Scene.ActiveCanvas);
            m_FrameOnStart = m_Manager.FrameOn;
            m_MoveRight = movingRight;
        }

        public override bool NeedsSave => true;
        public override bool IsAvailable =>
            m_Manager.CanMoveKeyFrame(m_MoveRight, m_TimelineLocation.Item1, m_TimelineLocation.Item2);

        protected override void OnRedo()
        {
            if (m_Operation == null)
                m_Operation = m_Manager.MoveKeyFrameForHistory(m_MoveRight, m_TimelineLocation.track, m_TimelineLocation.frame);
            else
                m_Manager.RestoreKeyFrameOperation(m_Operation, m_Operation.Location);
        }

        protected override void OnUndo()
        {
            m_Manager.RestoreKeyFrameOperation(m_Operation, (m_TimelineLocation.track, m_FrameOnStart));
        }

        protected override void OnDispose()
        {
            if (m_Operation != null)
                m_Manager.DiscardKeyFrameOperationUndoState(m_Operation, m_Operation.Applied);
        }
    }
} // namespace TiltBrush.FrameAnimation
