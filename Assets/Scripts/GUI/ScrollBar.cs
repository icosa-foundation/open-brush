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
    // Vertical, discrete scrolling. One unit can represent a list item or a grid row.
    [RequireComponent(typeof(BoxCollider))]
    public class ScrollBar : UIComponent
    {
        [SerializeField] private Transform m_Thumb;
        [SerializeField] private float m_MinThumbHeight = 0.18f;
        [SerializeField] private BaseButton m_Up;
        [SerializeField] private BaseButton m_Down;

        private int m_MaxOffset;
        private int m_VisibleCount;
        private float m_Travel;
        private bool m_Dragging;
        private float m_GrabOffset;
        private int m_StickDirection;
        private int m_LastStickFrame;
        private float m_NextStickRepeat;

        public int Offset { get; private set; }
        public event System.Action<int> OffsetChanged;

        // The owner supplies the initial position when binding or replacing content.
        // Only subsequent changes raise OffsetChanged.
        public void SetRange(int count, int visibleCount, int offset)
        {
            m_VisibleCount = Mathf.Max(1, visibleCount);
            m_MaxOffset = Mathf.Max(0, count - m_VisibleCount);
            Offset = Mathf.Clamp(offset, 0, m_MaxOffset);
            float height = ((BoxCollider)m_Collider).size.y;
            float fraction = (float)m_VisibleCount / Mathf.Max(count, m_VisibleCount);
            var scale = m_Thumb.localScale;
            scale.y = Mathf.Min(height, Mathf.Max(m_MinThumbHeight, fraction * height));
            m_Thumb.localScale = scale;
            m_Travel = height - scale.y;
            m_Thumb.gameObject.SetActive(m_MaxOffset > 0);
            m_Dragging = false;
            UpdateControls();
        }

        private void UpdateControls()
        {
            var pos = m_Thumb.localPosition;
            pos.y = m_Travel * (0.5f - (float)Offset / Mathf.Max(1, m_MaxOffset));
            m_Thumb.localPosition = pos;
            m_Up.SetButtonAvailable(Offset > 0);
            m_Down.SetButtonAvailable(Offset < m_MaxOffset);
        }

        public void ScrollBy(int steps)
        {
            int next = Mathf.Clamp(Offset + steps, 0, m_MaxOffset);
            if (Offset == next) { return; }
            Offset = next;
            UpdateControls();
            OffsetChanged?.Invoke(Offset);
        }

        public override void ButtonPressed(RaycastHit hit)
        {
            m_GrabOffset = transform.InverseTransformPoint(hit.point).y - m_Thumb.localPosition.y;
            m_Dragging = m_Travel > 0 && Mathf.Abs(m_GrabOffset) <= m_Thumb.localScale.y * 0.5f;
            if (!m_Dragging)
            {
                // Retain one row for context when jumping a screen.
                ScrollBy((m_GrabOffset > 0 ? -1 : 1) * Mathf.Max(1, m_VisibleCount - 1));
            }
        }

        public override void ButtonHeld(RaycastHit hit)
        {
            if (!m_Dragging) { return; }
            float y = transform.InverseTransformPoint(hit.point).y - m_GrabOffset;
            float fraction = Mathf.Clamp01(0.5f - y / m_Travel);
            ScrollBy(Mathf.RoundToInt(fraction * m_MaxOffset) - Offset);
        }

        // The owning view routes input here only while pointed at.
        public void UpdateStick(float y)
        {
            int direction = y > 0.5f ? -1 : y < -0.5f ? 1 : 0;
            bool first = direction != m_StickDirection || Time.frameCount > m_LastStickFrame + 1;
            m_LastStickFrame = Time.frameCount;
            m_StickDirection = direction;
            if (direction != 0 && (first || Time.unscaledTime >= m_NextStickRepeat))
            {
                ScrollBy(direction);
                m_NextStickRepeat = Time.unscaledTime + (first ? 0.35f : 0.1f);
            }
        }
    }
}
