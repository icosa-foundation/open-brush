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
        [SerializeField] private TextActionButton m_Embedded;
        [SerializeField] private TextActionButton[] m_ClipButtons;
        [SerializeField] private TextMeshPro m_ClipPageLabel;
        [SerializeField] private Transform[] m_CategoryControls;
        [SerializeField] private GameObject m_PoseActions;
        [SerializeField] private GameObject m_MotionActions;
        [SerializeField] private TextMeshPro m_Category;
        [SerializeField] private ActionButton m_PreviousPage;
        [SerializeField] private ActionButton m_NextPage;

        [SerializeField] private ActionButton m_Favorite;
        [SerializeField] private ActionButton m_Settings;
        [SerializeField] private GameObject m_SettingsPopup;

        private RigLab m_Lab;
        private RigCardButton[] m_Cards;

        private ModelPlaybackController m_Playback;
        private bool m_CanRetarget;
        private bool m_ShowEmbedded;
        private int m_ClipPage;
        private int m_ClipCount;
        private AnimationClip m_SelectedClip;
        private bool m_NeedsRefresh;
        private int ClipPages => (m_ClipCount + m_ClipButtons.Length - 1) / m_ClipButtons.Length;

        // The flyout also serves animated models without a retargetable skeleton.
        internal void Bind(ModelPlaybackController playback, bool canRetarget)
        {
            int count = playback != null ? playback.EmbeddedClipCount : 0;
            var selected = playback != null ? playback.ActiveEmbeddedClip : null;
            bool changed = playback != m_Playback || count != m_ClipCount || canRetarget != m_CanRetarget;
            if (!changed && !m_NeedsRefresh && m_SelectedClip == selected) return;
            m_NeedsRefresh = false;
            m_Playback = playback;
            m_ClipCount = count;
            m_CanRetarget = canRetarget;
            m_SelectedClip = selected;
            if (changed)
            {
                LayoutTabs();
                m_ShowEmbedded = count > 0 && (!canRetarget || selected != null);
                if (canRetarget && !m_ShowEmbedded)
                {
                    m_Lab.BrowseLibrary(false);
                    return;
                }
            }
            if (m_ShowEmbedded) FindClipPage();
            Refresh();
        }

        private void OnEnable()
        {
            m_NeedsRefresh = true;
            m_Lab = RigLab.Instance;
            if (m_Lab) m_Lab.LibraryChanged += Refresh;
            LocalizationSettings.SelectedLocaleChanged += OnLocaleChanged;
        }

        private void OnDisable()
        {
            if (m_Lab) m_Lab.LibraryChanged -= Refresh;
            LocalizationSettings.SelectedLocaleChanged -= OnLocaleChanged;
        }

        private void OnLocaleChanged(Locale locale) => Refresh();

        private void LayoutTabs()
        {
            bool hasClips = m_ClipCount > 0;
            m_Poses.gameObject.SetActive(m_CanRetarget);
            m_Motions.gameObject.SetActive(m_CanRetarget);
            m_Settings.gameObject.SetActive(m_CanRetarget);
            m_Embedded.gameObject.SetActive(hasClips);
            if (m_CanRetarget)
            {
                RigModeControls.PlaceTab(m_Poses, hasClips ? -.416f : -.335f, hasClips ? .33f : .49f);
                RigModeControls.PlaceTab(m_Motions, hasClips ? -.068f : .174f, hasClips ? .33f : .49f);
            }
            if (hasClips) RigModeControls.PlaceTab(m_Embedded, m_CanRetarget ? .28f : 0, m_CanRetarget ? .33f : .49f);
        }

        private void Refresh()
        {
            if (m_NeedsRefresh || (!m_CanRetarget && m_ClipCount == 0)) return;
            foreach (var control in m_CategoryControls) control.gameObject.SetActive(!m_ShowEmbedded);
            m_Favorite.gameObject.SetActive(!m_ShowEmbedded);
            m_ClipPageLabel.gameObject.SetActive(m_ShowEmbedded);
            if (m_ClipCount > 0) m_Embedded.SetButtonSelected(m_ShowEmbedded);
            float arrowY = m_ShowEmbedded ? .236f : .11f;
            MoveArrow(m_PreviousPage, arrowY);
            MoveArrow(m_NextPage, arrowY);
            if (m_ShowEmbedded)
            {
                if (m_CanRetarget)
                {
                    m_Poses.SetButtonSelected(false);
                    m_Motions.SetButtonSelected(false);
                }
                m_PoseActions.SetActive(false);
                m_MotionActions.SetActive(false);
                RefreshClips();
                return;
            }

            foreach (var button in m_ClipButtons) button.gameObject.SetActive(false);
            m_Cards ??= GetComponentsInChildren<RigCardButton>(true);
            m_Favorite.SetButtonSelected(m_Lab.Starred);
            bool motions = m_Lab.ShowingMotions;
            m_Poses.SetButtonSelected(!motions);
            m_Motions.SetButtonSelected(motions);
            m_PoseActions.SetActive(!motions);
            m_MotionActions.SetActive(motions);
            foreach (var card in m_Cards)
                if (card.gameObject.activeInHierarchy) card.Refresh(m_Lab);
            m_Category.text = $"{m_Lab.GroupName}   {m_Lab.page + 1}/{m_Lab.Pages}";
            m_PreviousPage.SetButtonAvailable(m_Lab.Pages > 1);
            m_NextPage.SetButtonAvailable(m_Lab.Pages > 1);
        }

        private static void MoveArrow(ActionButton button, float y)
        {
            var position = button.transform.localPosition;
            position.y = y;
            button.transform.localPosition = position;
        }

        private void FindClipPage()
        {
            m_ClipPage = 0;
            if (!m_SelectedClip) return;
            for (int i = 0; i < m_ClipCount; i++)
            {
                if (m_Playback.EmbeddedClipAt(i) != m_SelectedClip) continue;
                m_ClipPage = i / m_ClipButtons.Length;
                break;
            }
        }

        private void RefreshClips()
        {
            m_ClipPageLabel.text = $"{m_ClipPage + 1}/{ClipPages}";
            m_PreviousPage.SetButtonAvailable(ClipPages > 1);
            m_NextPage.SetButtonAvailable(ClipPages > 1);
            for (int slot = 0; slot < m_ClipButtons.Length; slot++)
            {
                var button = m_ClipButtons[slot];
                int index = m_ClipPage * m_ClipButtons.Length + slot;
                button.gameObject.SetActive(index < m_ClipCount);
                if (index >= m_ClipCount) continue;
                var clip = m_Playback.EmbeddedClipAt(index);
                var label = button.GetComponentInChildren<TextMeshPro>();
                label.richText = false;
                label.text = button.m_ButtonLabel = clip.name;
                button.SetDescriptionText(button.m_ButtonLabel);
                button.SetButtonSelected(clip == m_SelectedClip);
            }
        }

        public void SelectClip(int slot)
        {
            int index = m_ClipPage * m_ClipButtons.Length + slot;
            if (!m_ShowEmbedded || !m_Playback || m_Playback.IsRestoring || index >= m_Playback.EmbeddedClipCount) return;
            m_Playback.SelectClip(m_Playback.EmbeddedClipAt(index).name);
            Bind(m_Playback, m_CanRetarget);
        }

        public void ShowEmbedded()
        {
            m_ShowEmbedded = true;
            FindClipPage();
            Refresh();
        }

        public void ShowPoses() => Browse(false);
        public void ShowMotions() => Browse(true);

        private void Browse(bool motions)
        {
            m_ShowEmbedded = false;
            m_Lab.BrowseLibrary(motions);
        }

        public void ToggleFavorite() => m_Lab.RunLibraryAction(m_Lab.ToggleFavorite);

        public void ShowSettings() =>
            GetComponentInParent<BasePanel>().CreatePopUp(m_SettingsPopup, Vector3.zero, false, true,
                sDelayedText: m_Settings.Description);

        public void ShowFavorites() => m_Lab.ListGroup(0);
        public void ChangeCategory(int step) => m_Lab.ChangeCategory(step);
        public void ChangePage(int step)
        {
            if (!m_ShowEmbedded) { m_Lab.ChangePage(step); return; }
            m_ClipPage = (m_ClipPage + step + ClipPages) % ClipPages;
            RefreshClips();
        }
    }
}
