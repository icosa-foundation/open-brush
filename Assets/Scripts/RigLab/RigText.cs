// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace TiltBrush
{
    internal static class RigText
    {
        // IMGUI and panel refreshes request the same labels repeatedly.
        static readonly Dictionary<string, string> labels = new();
        static Locale cachedLocale;
        public static Locale Locale => LocalizationSettings.SelectedLocale;

        public static string Get(string key)
        {
            var locale = Locale;
            if (cachedLocale != locale)
            {
                labels.Clear();
                cachedLocale = locale;
            }
            if (!labels.TryGetValue(key, out var label))
            {
                label = LocalizationSettings.StringDatabase.GetLocalizedString("Strings", key);
                labels[key] = label;
            }
            return label;
        }
    }
}
