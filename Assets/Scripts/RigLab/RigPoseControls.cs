// SPDX-License-Identifier: Apache-2.0
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace TiltBrush
{
    public sealed class RigPoseControls : MonoBehaviour
    {
        [SerializeField] private TextActionButton m_Poses;
        [SerializeField] private TextActionButton m_Motions;
        [SerializeField] private GameObject m_PoseActions;
        [SerializeField] private GameObject m_MotionActions;
        [SerializeField] private TextMeshPro m_Category;
        [SerializeField] private ActionButton m_PreviousPage;
        [SerializeField] private ActionButton m_NextPage;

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
            m_Lab.LibraryChanged += Refresh;
            LocalizationSettings.SelectedLocaleChanged += OnLocaleChanged;
            Refresh();
        }

        private void OnDisable()
        {
            if (m_Lab) m_Lab.LibraryChanged -= Refresh;
            LocalizationSettings.SelectedLocaleChanged -= OnLocaleChanged;
        }

        private void OnLocaleChanged(Locale locale) => Refresh();

        private void Refresh()
        {
            bool motions = m_Lab.ShowingMotions;
            m_Poses.SetButtonSelected(!motions);
            m_Motions.SetButtonSelected(motions);
            m_PoseActions.SetActive(!motions);
            m_MotionActions.SetActive(motions);
            m_Category.text = $"{m_Lab.GroupName}   {m_Lab.page + 1}/{m_Lab.Pages}";
            m_PreviousPage.SetButtonAvailable(m_Lab.Pages > 1);
            m_NextPage.SetButtonAvailable(m_Lab.Pages > 1);
        }

        public void ShowPoses() => m_Lab.ShowLibraryTab(false);
        public void ShowMotions() => m_Lab.ShowLibraryTab(true);
        public void ShowFavorites() => m_Lab.ListGroup(0);
        public void ChangeCategory(int step) => m_Lab.ChangeCategory(step);
        public void ChangePage(int step) => m_Lab.ChangePage(step);
    }
}
