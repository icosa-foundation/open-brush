// SPDX-License-Identifier: Apache-2.0
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace TiltBrush
{
    public sealed class RigSkinControls : MonoBehaviour
    {
        [SerializeField] private TextMeshPro m_Method;
        [SerializeField] private TextActionButton m_RestPose;
        [SerializeField] private TextActionButton m_Bind;
        [SerializeField] private TextActionButton m_PickBone;
        [SerializeField] private TextMeshPro m_Target;
        [SerializeField] private TextActionButton m_PickStroke;
        [SerializeField] private TextActionButton m_Unbind;
        [SerializeField] private TextMeshPro m_UnbindCaption;
        [SerializeField] private ActionToggleButton m_ShowCharacter;
        [SerializeField] private ActionToggleButton m_ShowBones;
        [SerializeField] private LocalizedString m_SurfaceLabel;
        [SerializeField] private LocalizedString m_RigidLabel;
        [SerializeField] private LocalizedString m_BonesLabel;
        [SerializeField] private AdvancedSlider m_Falloff;
        [SerializeField] private LocalizedString m_PickHint;
        [SerializeField] private LocalizedString m_TargetLabel;
        [SerializeField] private LocalizedString m_UnbindLabel;

        private RigLab m_Lab;

        // Let the child buttons initialize their labels and toggle states before the first refresh.
        private void Start() => Connect();

        private void OnEnable()
        {
            if (didStart) Connect();
        }

        private void Connect()
        {
            m_Lab = RigLab.Instance;
            if (!m_Lab) return;
            m_Lab.SkinChanged += Refresh;
            LocalizationSettings.SelectedLocaleChanged += OnLocaleChanged;
            Refresh();
        }

        private void OnDisable()
        {
            if (m_Lab)
            {
                m_Lab.SkinChanged -= Refresh;
                m_Lab.EndBonePick();
            }
            LocalizationSettings.SelectedLocaleChanged -= OnLocaleChanged;
        }

        private void OnLocaleChanged(Locale locale) => Refresh();

        private void Refresh()
        {
            bool rigid = m_Lab.RigidBinding;
            bool bones = m_Lab.BoneBinding;
            m_Method.text = (rigid ? m_RigidLabel : bones ? m_BonesLabel : m_SurfaceLabel).GetLocalizedString();
            m_Falloff.gameObject.SetActive(bones);
            if (bones) m_Falloff.SetInitialValueAndUpdate(m_Lab.BoneFalloff * 100);
            m_RestPose.gameObject.SetActive(!rigid);
            m_PickBone.gameObject.SetActive(rigid);
            if (rigid) m_PickBone.SetButtonSelected(m_Lab.PickingBone);
            m_Target.gameObject.SetActive(rigid);
            if (rigid)
                m_Target.text = m_Lab.PickingBone ? m_PickHint.GetLocalizedString() :
                    $"{m_TargetLabel.GetLocalizedString()}  {m_Lab.TargetBone}";
            m_Bind.SetButtonAvailable(!m_Lab.PickingBone);
            int count = m_Lab.BoundStrokeCount;
            m_UnbindCaption.text = $"{m_UnbindLabel.GetLocalizedString()} ({count})";
            m_Unbind.SetButtonAvailable(count > 0);
            m_PickStroke.SetButtonAvailable(count > 0);
            m_PickStroke.SetButtonSelected(m_Lab.PickingStroke);
            m_ShowCharacter.SetButtonAvailable(m_Lab.HasSkinSurface);
            m_ShowCharacter.ToggleState = m_Lab.HasSkinSurface && m_Lab.CharacterVisible;
            m_ShowBones.ToggleState = m_Lab.BonesVisible;
        }

        public void SetFalloff(Vector3 value) => m_Lab.BoneFalloff = value.z * .01f;
        public void ChangeBindingMethod(int direction) => m_Lab.ChangeBindingMethod(direction);
        public void ToggleBonePick() => m_Lab.ToggleBonePick();
        public void RestPose() => m_Lab.UseRestPose();
        public void BindSelectedStrokes() => m_Lab.BindSelectedStrokes();
        public void ToggleStrokePick() => m_Lab.ToggleStrokePick();
        public void UnbindAll() => m_Lab.UnbindStrokes();
        public void HandleBoneVisibility() => m_Lab.SetBonesVisible(m_ShowBones.ToggleState);
        public void HandleCharacterVisibility() => m_Lab.SetCharacterVisible(m_ShowCharacter.ToggleState);
    }
}
