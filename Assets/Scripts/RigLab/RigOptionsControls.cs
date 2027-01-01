// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigOptionsControls : MonoBehaviour
    {
        [SerializeField] private TextActionButton[] m_Regions;
        [SerializeField] private TextActionButton m_Mirror;
        [SerializeField] private TextActionButton m_Ground;
        [SerializeField] private TextActionButton m_Import;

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
            m_Import.gameObject.SetActive(RigLab.HasNativePicker);
            m_Lab.BoneSettingsChanged += Refresh;
            Refresh();
        }

        private void OnDisable()
        {
            if (m_Lab) m_Lab.BoneSettingsChanged -= Refresh;
        }

        private void Refresh()
        {
            for (int i = 0; i < m_Regions.Length; ++i)
                m_Regions[i].SetButtonSelected(i == m_Lab.BodyRegion);
            m_Mirror.SetButtonAvailable(m_Lab.CanRetarget);
            m_Ground.SetButtonAvailable(m_Lab.CanRetarget);
            m_Mirror.SetButtonSelected(m_Lab.MirrorEnabled);
            m_Ground.SetButtonSelected(m_Lab.GroundEnabled);
        }

        public void SelectRegion(int region)
        {
            GetComponentInParent<PopUpWindow>().RequestClose();
            m_Lab.SelectRegion(region);
        }

        public void MirrorPose() => m_Lab.RunLibraryAction(m_Lab.MirrorPose);
        public void ToggleGround() => m_Lab.RunLibraryAction(m_Lab.ToggleGround);

        public void RefreshImports()
        {
            GetComponentInParent<PopUpWindow>().RequestClose();
            m_Lab.RunLibraryAction(m_Lab.RefreshImports);
        }

        public void ImportMotion()
        {
            GetComponentInParent<PopUpWindow>().RequestClose();
            m_Lab.RunLibraryAction(m_Lab.ImportMotion);
        }
    }
}
