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
    class PopUpWindow_DirectoryChooser : PopUpWindow
    {
        [SerializeField] private DirectoryChooserButton m_RowPrefab;
        [SerializeField] private ScrollBar m_ScrollBar;
        [SerializeField] private int m_VisibleRows;
        [SerializeField] private float m_RowSpacing;

        private ReferencePanel m_Panel;
        private ReferenceDirectoryTree m_Tree;
        private DirectoryChooserButton[] m_Rows;

        public override void Init(GameObject rParent, string sText)
        {
            m_Panel = rParent.GetComponent<ReferencePanel>();
            if (m_CurrentState == State.Uninitialized)
            {
                m_Rows = new DirectoryChooserButton[m_VisibleRows];
                for (int i = 0; i < m_Rows.Length; ++i)
                {
                    var row = Instantiate(m_RowPrefab);
                    row.transform.SetParent(transform, false);
                    row.transform.localPosition = m_BaseButtonOffset + Vector3.down * (i * m_RowSpacing);
                    // BaseButton captures the resting depth when it registers.
                    row.RegisterComponent();
                    row.m_Popup = this;
                    row.m_Panel = m_Panel;
                    m_Rows[i] = row;
                }
                m_ScrollBar.OffsetChanged += RefreshRows;
            }

            base.Init(rParent, sText);
            m_Tree = m_Panel.GetDirectoryTree(revealCurrent: true);
            SetView(m_Tree.CurrentIndex - m_Rows.Length / 2);
        }

        public void ToggleExpanded(string path)
        {
            m_Tree.ToggleExpanded(path);
            m_Tree = m_Panel.GetDirectoryTree(revealCurrent: false);
            // Keep the toggled row under the pointer unless the last screen needs filling.
            SetView(m_ScrollBar.Offset);
        }

        private void SetView(int offset)
        {
            m_ScrollBar.SetRange(m_Tree.Nodes.Count, m_Rows.Length, offset);
            RefreshRows(m_ScrollBar.Offset);
        }

        private void RefreshRows(int offset)
        {
            for (int i = 0; i < m_Rows.Length; ++i)
            {
                var row = m_Rows[i];
                bool visible = offset + i < m_Tree.Nodes.Count;
                row.gameObject.SetActive(visible);
                if (visible)
                {
                    row.SetNode(m_Tree.Nodes[offset + i]);
                }
            }
        }

        public override void UpdateUIComponents(Ray ray, bool inputValid, Collider parentCollider)
        {
            base.UpdateUIComponents(ray, inputValid, parentCollider);
            if (m_CurrentState == State.Standard && !inputValid &&
                BasePanel.DoesRayHitCollider(ray, GetCollider()))
            {
                m_ScrollBar.UpdateStick(InputManager.Brush.GetThumbStickValue().y);
            }
        }
    }
}
