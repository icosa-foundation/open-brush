// SPDX-License-Identifier: Apache-2.0
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace TiltBrush
{
    public sealed class RigBoneControls : MonoBehaviour
    {
        [SerializeField] private ActionToggleButton m_PoseTool;
        [SerializeField] private TextActionButton m_Dynamics;
        [SerializeField] private GameObject m_DynamicsPopup;
        [SerializeField] private TextActionButton m_Region;
        [SerializeField] private TextMeshPro m_RegionLabel;
        [SerializeField] private TextActionButton m_Mirror;
        [SerializeField] private TextActionButton m_Ground;

        [SerializeField] private TextMeshPro m_SelectionLabel;
        [SerializeField] private TextActionButton m_ResetSelected;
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
            m_Lab.BoneSelectionChanged += RefreshSelection;
            LocalizationSettings.SelectedLocaleChanged += OnLocaleChanged;
            Refresh();
        }

        private void OnDisable()
        {
            if (m_Lab)
            {
                m_Lab.BoneSettingsChanged -= Refresh;
                m_Lab.BoneSelectionChanged -= RefreshSelection;
            }
            LocalizationSettings.SelectedLocaleChanged -= OnLocaleChanged;
        }

        private void OnLocaleChanged(Locale locale) => Refresh();

        private void Refresh()
        {
            RefreshSelection();
            m_PoseTool.ToggleState = m_Lab.PoseToolEnabled;
            bool human = m_Lab.CanRetarget;
            m_Region.SetButtonAvailable(human);
            m_Mirror.SetButtonAvailable(human);
            m_Ground.SetButtonAvailable(human);
            m_RegionLabel.text = m_Lab.PartName;
            m_Mirror.SetButtonSelected(human && m_Lab.MirrorEnabled);
            m_Ground.SetButtonSelected(human && m_Lab.GroundEnabled);
        }

        private void RefreshSelection()
        {
            int count = m_Lab.SelectedBoneCount;
            m_ResetSelected.SetButtonAvailable(count > 0);
            m_SelectionLabel.text = count switch
            {
                0 => m_NoSelection.GetLocalizedString(),
                1 => m_Lab.SelectedBoneName,
                _ => m_SelectionCount.GetLocalizedString(count)
            };
        }

        public void ResetSelectedBones() => m_Lab.ResetSelectedBones();

        public void SetPoseTool()
        {
            m_Lab.SetPoseTool(m_PoseTool.ToggleState);
            m_PoseTool.ToggleState = m_Lab.PoseToolEnabled;
        }

        public void ShowDynamics() =>
            GetComponentInParent<BasePanel>().CreatePopUp(m_DynamicsPopup, Vector3.zero, false, true,
                sDelayedText: m_Dynamics.Description);

        public void CycleRegion() => m_Lab.CycleRegion();
        public void MirrorPose()
        {
            if (m_Lab.CanRetarget) m_Lab.MirrorPose();
        }

        public void ToggleGround()
        {
            if (m_Lab.CanRetarget) m_Lab.ToggleGround();
        }

        public void ResetPose() => m_Lab.ResetPose();
    }
}
