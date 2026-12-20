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
    public class PlayButton : TiltBrush.Layers.ToggleButton
    {
        private AnimationUI_Manager m_Manager;

        private void OnEnable()
        {
            m_Manager = GetComponentInParent<AnimationUI_Manager>();
            if (m_Manager == null) return;
            m_Manager.PlaybackChanged += SetButtonActivation;
            SetButtonActivation(m_Manager.IsPlaying);
        }

        protected override void OnDisable()
        {
            if (m_Manager != null) m_Manager.PlaybackChanged -= SetButtonActivation;
            base.OnDisable();
        }

        protected override void OnButtonPressed()
        {
            // The timeline owns the toggle state, including changes made through the API.
            m_Manager?.ToggleAnimation();
        }
    }
} // namespace TiltBrush.FrameAnimation
