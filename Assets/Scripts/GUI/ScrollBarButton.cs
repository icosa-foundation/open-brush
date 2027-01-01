// Copyright 2024 The Open Brush Authors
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

namespace TiltBrush
{
    public class ScrollBarButton : BaseButton
    {
        [SerializeField] private ScrollBar m_ScrollBar;
        [SerializeField] private int m_Step;
        private float m_NextRepeat;

        public override void ButtonPressed(RaycastHit hit)
        {
            base.ButtonPressed(hit);
            if (!IsPressed()) { return; }
            m_ScrollBar.ScrollBy(m_Step);
            m_NextRepeat = Time.unscaledTime + 0.4f;
        }

        public override void ButtonHeld(RaycastHit hit)
        {
            if (IsPressed() && Time.unscaledTime >= m_NextRepeat)
            {
                m_ScrollBar.ScrollBy(m_Step);
                m_NextRepeat = Time.unscaledTime + 0.1f;
            }
        }
    }
}
