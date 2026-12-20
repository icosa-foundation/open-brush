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
    // All hold edits share one timeline snapshot and one entry in sketch history.
    public class SetHoldDurationCommand : BaseCommand
    {
        private readonly (int Track, int Frame) m_TimelineLocation;
        private readonly AnimationUI_Manager m_Manager;
        private readonly int m_Delta;
        private readonly bool m_Relative;
        private AnimationUI_Manager.FrameLengthOperation m_Operation;
        private bool m_IsApplied;

        public SetHoldDurationCommand(int frames) : this(frames, relative: false) { }

        protected SetHoldDurationCommand(int frames, bool relative)
        {
            m_Manager = App.Scene.animationUI_manager;
            m_TimelineLocation = m_Manager.GetActiveFrameLocation();
            m_Relative = relative;
            if (m_TimelineLocation.Track < 0 || m_TimelineLocation.Frame < 0) return;

            int previous = m_Manager.GetFrameLength(m_TimelineLocation.Track, m_TimelineLocation.Frame);
            long requested = relative ? (long)previous + frames : frames;
            if (previous == 0 || requested <= 0 || requested == previous) return;

            // The floating-point playhead must be able to address individual frames.
            // Check the worst case, where the very next drawing requires insertion.
            if (requested > previous && m_Manager.GetTimelineLength() + requested - previous > (1 << 24)) return;
            m_Delta = (int)(requested - previous);
        }

        public override bool NeedsSave => true;
        public override bool IsAvailable => m_Delta != 0 && ((m_Relative && m_Delta < 0) ||
            m_Manager.GetFrameFilled(m_TimelineLocation.Track, m_TimelineLocation.Frame));

        protected override void OnRedo()
        {
            m_Operation = m_Manager.ResizeHoldAt(m_TimelineLocation, m_Delta, m_Relative);
            m_IsApplied = m_Operation.Succeeded;
        }

        protected override void OnDispose()
        {
            if (m_IsApplied)
            {
                m_Manager.DiscardFrameLengthOperationUndoState(m_Operation);
            }
        }

        protected override void OnUndo()
        {
            m_Manager.UndoFrameLengthOperation(m_Operation, m_TimelineLocation);
            m_IsApplied = false;
        }
    }
} // namespace TiltBrush.FrameAnimation
