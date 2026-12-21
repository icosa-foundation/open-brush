// SPDX-License-Identifier: Apache-2.0
using System;
using System.Linq;
using System.Reflection;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    public sealed class RigStrength : BaseSlider
    {
        protected override void Awake()
        {
            m_DescriptionText = RigText.Get("RIGLAB_WIND_STRENGTH");
            base.Awake();
            Display(.55f);
        }
        UnityEngine.Localization.Locale lastLocale;
        void Display(float v)
        {
            lastLocale = RigText.Locale;
            base.UpdateValue(v);
            SetSliderPositionToReflectValue();
            SetDescriptionText(RigText.Get("RIGLAB_WIND_STRENGTH"), Mathf.RoundToInt(v * 100) + "%");
        }
        public override void ButtonPressed(RaycastHit hit)
        {
            RigLab.Instance.BeginControlEdit(this);
            base.ButtonPressed(hit);
        }

        public override void ButtonReleased()
        {
            base.ButtonReleased();
            if (RigLab.Instance) RigLab.Instance.EndControlEdit(this);
        }

        protected override void OnDisable()
        {
            ButtonReleased();
            base.OnDisable();
        }

        public override void ResetState()
        {
            ButtonReleased();
            base.ResetState();
        }

        public override void UpdateValue(float v)
        {
            if (RigLab.Instance)
                RigLab.Instance.SetPower(v);
            Display(v);
        }
        void LateUpdate()
        {
            if (RigLab.Instance && (lastLocale != RigText.Locale ||
                Mathf.Abs(RigLab.Instance.Strength - m_CurrentValue) > .0001f))
                Display(RigLab.Instance.Strength);
        }
    }
}
