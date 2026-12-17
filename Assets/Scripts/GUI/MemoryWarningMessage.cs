// Copyright 2020 The Tilt Brush Authors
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
using UnityEngine.Localization.PropertyVariants;
using UnityEngine.Localization.PropertyVariants.TrackedProperties;
using UnityEngine.Localization.Settings;

namespace TiltBrush
{

    public class MemoryWarningMessage : UIComponent
    {
        [SerializeField] private GameObject m_ExceededMessage;
        [SerializeField] private GameObject m_WarningMessage;
        private string m_MessageKey;

        override protected void Awake()
        {
            base.Awake();
            App.Switchboard.MemoryExceededChanged += OnMemoryStateChanged;
            App.Switchboard.MemoryWarningAcceptedChanged += OnMemoryStateChanged;
            OnMemoryStateChanged();
        }

        override protected void OnDestroy()
        {
            base.OnDestroy();
            App.Switchboard.MemoryExceededChanged -= OnMemoryStateChanged;
            App.Switchboard.MemoryWarningAcceptedChanged -= OnMemoryStateChanged;
        }

        void OnMemoryStateChanged()
        {
            var ram = App.Instance?.RamWarnings;
            if (ram != null)
            {
                bool duplicate = App.Instance.PendingDuplicate != null;
                if (!duplicate && !ram.Active && SketchMemoryScript.m_Instance?.MemoryExceeded != true)
                {
                    return;
                }
                var message = duplicate ? m_WarningMessage : m_ExceededMessage;
                string key = duplicate ? "RAM_DUPLICATE" :
                    ram.Severity == MemorySeverity.Critical ? "RAM_CRITICAL" :
                    ram.Active ? "RAM_WARNING" : "RAM_GEOMETRY";
                if (m_MessageKey != key)
                {
                    m_MessageKey = key;
                    SetMessage(message, "Warning", $"{key}_TITLE");
                    SetMessage(message, "Text", $"{key}_BODY");
                }
                m_ExceededMessage.SetActive(!duplicate);
                m_WarningMessage.SetActive(duplicate);
                return;
            }
            bool memExceeded = (SketchMemoryScript.m_Instance != null) ?
                SketchMemoryScript.m_Instance.MemoryExceeded : false;
            m_ExceededMessage.SetActive(memExceeded);
            m_WarningMessage.SetActive(!memExceeded);
        }

        // Reuse the prefab's tracked text and locale-change handling.
        static void SetMessage(GameObject message, string child, string key)
        {
            var localizer = message.transform.Find(child).GetComponent<GameObjectLocalizer>();
            foreach (var target in localizer.TrackedObjects)
            {
                foreach (var property in target.TrackedProperties)
                {
                    if (property is LocalizedStringProperty text)
                    {
                        text.LocalizedString.SetReference("Strings", key);
                    }
                }
            }
            // A hidden localizer only refreshes on enable if the locale itself changed.
            if (LocalizationSettings.SelectedLocale != null)
            {
                localizer.ApplyLocaleVariant(LocalizationSettings.SelectedLocale);
            }
        }
    }

} // namespace TiltBrush
