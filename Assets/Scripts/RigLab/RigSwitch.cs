// SPDX-License-Identifier: Apache-2.0
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    public sealed class RigSwitch : BaseButton
    {
        public int kind;
        int state = -1;
        UnityEngine.Localization.Locale lastLocale;
        protected override void Awake()
        {
            m_AtlasTexture = false;
            m_DescriptionText = kind == 0 ? RigText.Get("RIGLAB_CONTROLLER_POSING") : kind == 1 ? RigText.Get("RIGLAB_WIND_SIMULATION") : RigText.Get("RIGLAB_BODY_COLLISION");
            m_ToggleButton = true;
            base.Awake();
        }
        protected override void OnButtonPressed()
        {
            RigLab.Instance.Change(kind);
            Sync();
        }
        void LateUpdate()
        {
            Sync();
        }
        void Sync()
        {
            var lab = RigLab.Instance;
            if (!lab)
                return;
            int now = lab.IsOn(kind) ? 1 : 0;
            if (state == now && lastLocale == RigText.Locale)
                return;
            lastLocale = RigText.Locale;
            state = now;
            m_ToggleActive = now == 1;
            SetButtonSelected(m_ToggleActive);
            SetDescriptionText((kind == 0 ? RigText.Get("RIGLAB_BONE_POSING") : kind == 1 ? RigText.Get("RIGLAB_WIND_SIMULATION") : RigText.Get("RIGLAB_BODY_COLLISION")) + (now == 1 ? RigText.Get("RIGLAB_ON") : RigText.Get("RIGLAB_OFF")),
                kind == 0 ? RigText.Get("RIGLAB_TRIGGER_TO_SELECT_GRIP_TO_ROTATE") : kind == 1 ? RigText.Get("RIGLAB_DRAG_THE_GLOBE_TO_AIM") : RigText.Get("RIGLAB_TURN_OFF_TO_ALLOW_CLIPPING"));
        }
    }
}
