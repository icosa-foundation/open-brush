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
    public class AddFrameCommand : BaseCommand
    {
        private readonly (int, int) m_TimelineLocation;
        private AnimationUI_Manager.AddFrameOperation m_Operation;
        private readonly AnimationUI_Manager m_Manager;

        public AddFrameCommand()
        {
            m_Manager = App.Scene.animationUI_manager;
            m_TimelineLocation = m_Manager.GetCanvasLocation(App.Scene.ActiveCanvas);
            var (track, _) = m_TimelineLocation;
            if (track >= 0 && m_Manager.GetTimelineCanvas(track, m_Manager.FrameOn) == App.Scene.ActiveCanvas)
                m_TimelineLocation = (track, m_Manager.FrameOn);
        }

        public override bool NeedsSave => m_Operation.Insertion?.ChangesTimeline ?? true;
        public override bool IsAvailable =>
            m_Manager.CanAddKeyFrame(m_TimelineLocation.Item1, m_TimelineLocation.Item2);

        protected override void OnRedo()
        {
            if (m_Operation.Succeeded)
                m_Manager.ReplayAddFrameOperation(m_Operation, m_Operation.Location, forward: true);
            else
                m_Operation = m_Manager.AddKeyFrame(m_TimelineLocation.Item1, m_TimelineLocation.Item2);
        }

        protected override void OnUndo()
        {
            m_Manager.ReplayAddFrameOperation(m_Operation, m_TimelineLocation, forward: false);
        }
    }
} // namespace TiltBrush.FrameAnimation
