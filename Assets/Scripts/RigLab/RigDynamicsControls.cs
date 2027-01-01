// SPDX-License-Identifier: Apache-2.0
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace TiltBrush
{
    public sealed class RigDynamicsControls : MonoBehaviour
    {
        [SerializeField] private ActionToggleButton m_Wind;
        [SerializeField] private ActionToggleButton m_Collision;

        [SerializeField] private TextActionButton m_MakeDynamic;
        [SerializeField] private TextActionButton m_ClearChain;
        [SerializeField] private TextMeshPro m_SelectionLabel;
        [SerializeField] private LocalizedString m_NoSelection;
        [SerializeField] private LocalizedString m_SelectionCount;

        private RigLab m_Lab;

        private void Start() => Connect();

        private void OnEnable()
        {
            if (didStart) Connect();
        }

        private void Connect()
        {
            m_Lab = RigLab.Instance;
            if (!m_Lab) return;
            m_Lab.BoneSettingsChanged += Refresh;
            m_Lab.BoneSelectionChanged += Refresh;
            LocalizationSettings.SelectedLocaleChanged += OnLocaleChanged;
            Refresh();
        }

        private void OnDisable()
        {
            if (m_Lab)
            {
                m_Lab.BoneSettingsChanged -= Refresh;
                m_Lab.BoneSelectionChanged -= Refresh;
            }
            LocalizationSettings.SelectedLocaleChanged -= OnLocaleChanged;
        }

        private void OnLocaleChanged(Locale locale) => Refresh();

        private void Refresh()
        {
            bool selected = m_Lab.SelectedBoneCount > 0;
            m_MakeDynamic.SetButtonAvailable(selected);
            m_ClearChain.SetButtonAvailable(selected);
            m_SelectionLabel.text = m_Lab.BoneSelectionText(m_NoSelection, m_SelectionCount);
            m_Wind.ToggleState = m_Lab.WindEnabled;
            m_Collision.ToggleState = m_Lab.CollisionEnabled;
        }

        public void MakeDynamic() => m_Lab.SetSelectedChains(true);
        public void ClearChain() => m_Lab.SetSelectedChains(false);
        public void AutoDetect() => m_Lab.AutoDetectChains();
        public void ReverseWind() => m_Lab.ReverseWind();
        public void SetWindEnabled() => m_Lab.SetWindEnabled(m_Wind.ToggleState);
        public void SetCollisionEnabled() => m_Lab.SetCollisionEnabled(m_Collision.ToggleState);
    }
}
