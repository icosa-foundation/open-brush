// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigStrength : BaseSlider
    {
        [SerializeField] private bool m_Stiffness;
        [SerializeField] private TMPro.TextMeshPro m_Caption;

        string Label => RigText.Get(m_Stiffness ? "RIGLAB_STIFFNESS" : "RIGLAB_WIND_STRENGTH");
        float Value => m_Stiffness ? RigLab.Instance.Stiffness : RigLab.Instance.Strength;

        protected override void Awake()
        {
            m_DescriptionText = Label;
            base.Awake();
            Display(RigLab.Instance ? Value : .55f);
        }
        UnityEngine.Localization.Locale lastLocale;
        void Display(float v)
        {
            lastLocale = RigText.Locale;
            base.UpdateValue(v);
            SetSliderPositionToReflectValue();
            m_Caption.text = Label;
            SetDescriptionText(m_Caption.text, $"{Mathf.RoundToInt(v * 100)}%");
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
            {
                if (m_Stiffness) RigLab.Instance.SetStiffness(v);
                else RigLab.Instance.SetPower(v);
            }
            Display(v);
        }
        void LateUpdate()
        {
            if (RigLab.Instance && (lastLocale != RigText.Locale ||
                Mathf.Abs(Value - m_CurrentValue) > .0001f))
                Display(Value);
        }
    }
}
