// SPDX-License-Identifier: Apache-2.0
#if UNITY_STANDALONE_WIN
using System;
using System.Linq;
using UnityEngine;
using UnityEngine.Localization.Settings;

namespace TiltBrush
{
    internal static class RigText
    {
        static readonly string[] Arguments = System.Environment.GetCommandLineArgs();
        static readonly bool? Override = Arguments.Contains("--rig-zh") ? true :
            Arguments.Contains("--rig-en") ? false : (bool?)null;
        static int frame = -1;
        static bool chinese;
        public static bool Chinese
        {
            get
            {
                if (Override.HasValue)
                    return Override.Value;
                if (frame == Time.frameCount)
                    return chinese;
                frame = Time.frameCount;
                var locale = LocalizationSettings.SelectedLocale;
                chinese = locale != null
                    ? locale.Identifier.Code.StartsWith("zh", StringComparison.OrdinalIgnoreCase)
                    : Application.systemLanguage == SystemLanguage.ChineseSimplified;
                return chinese;
            }
        }

        public static string Pick(string english, string simplifiedChinese) =>
            Chinese ? simplifiedChinese : english;
    }
}
#endif
