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

using System;
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{

    public class StringItemPickerPopup : PagingPopUpWindow
    {
        [SerializeField] private TextActionButton m_Done;
        private HashSet<int> m_Pending;
        [NonSerialized] public int ActiveItemIndex;
        private IReadOnlyList<string> m_Items;
        private Action<int> m_OnSelected;

        public void OpenFor(OpenListPickerPopupButton opener)
        {
            m_OpenerButton = opener;
            if (opener.SelectedItems != null)
            {
                // Stage the changes here so dismissing the popup cancels them.
                m_Pending = new HashSet<int>(opener.SelectedItems);
                var label = new UnityEngine.Localization.LocalizedString("Strings", "BUTTON_OK").GetLocalizedString();
                m_Done.m_ButtonLabel = label;
                m_Done.gameObject.SetActive(true);
                m_Done.SetDescriptionText(label,
                    new UnityEngine.Localization.LocalizedString("Strings", "TRIGGER_APPLY_HELP").GetLocalizedString());
            }
            Configure(opener.m_Items, opener.ItemIndex, opener.OnItemSelected);
        }

        public void ConfirmSelection()
        {
            if (m_Pending == null) { return; }
            m_OpenerButton.OnItemsSelected(m_Pending);
            RequestClose();
        }

        [NonSerialized] public OpenListPickerPopupButton m_OpenerButton;
        protected override int m_DataCount => m_Items?.Count ?? 0;

        internal void Configure(IReadOnlyList<string> items, int selected, Action<int> onSelected)
        {
            m_Items = items;
            m_OnSelected = onSelected;
            ActiveItemIndex = selected;
            m_RequestedPageIndex = Mathf.Max(0, selected) / m_IconCountNavPage;
            RefreshPage();
        }

        protected override void InitIcon(ImageIcon icon)
        {
            icon.m_Valid = true;
        }

        protected override void RefreshIcon(ImageIcon icon, int iconIndex)
        {
            var itemButton = icon.m_IconScript as StringPickerItemButton;
            string text = m_Items[iconIndex];
            itemButton.SetPreset(null, text, iconIndex, m_OpenerButton?.ItemDescription?.Invoke(iconIndex));
            itemButton.SetButtonSelected(m_Pending?.Contains(iconIndex) ?? (iconIndex == ActiveItemIndex));
            itemButton.m_OnItemSelected = OnItemSelected;
        }

        private void OnItemSelected(int itemIndex)
        {
            var button = m_Icons[itemIndex - m_BaseIndex].m_IconScript;
            if (m_Pending != null)
            {
                bool selected = m_Pending.Add(itemIndex);
                if (!selected) { m_Pending.Remove(itemIndex); }
                button.SetButtonSelected(selected);
                return;
            }
            ActiveItemIndex = itemIndex;
            button.SetButtonSelected(true);
            m_OnSelected(itemIndex);
            RequestClose();
        }

    }
} // namespace TiltBrush
