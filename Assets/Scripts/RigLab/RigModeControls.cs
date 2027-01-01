// SPDX-License-Identifier: Apache-2.0
using UnityEngine;
using Mode = TiltBrush.ReferencePanelModelTab.Mode;

namespace TiltBrush
{
    public sealed class RigModeControls : MonoBehaviour
    {
        [SerializeField] private TextActionButton m_Library;
        [SerializeField] private TextActionButton m_Bones;
        [SerializeField] private TextActionButton m_Skin;
        [SerializeField] private TextActionButton m_Audio;

        private Mode m_Selected;
        private bool m_HasLibrary;
        private bool m_HasAudio;
        private bool m_Rigged;

        public void ShowLibrary() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Library);
        public void ShowBones() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Bones);
        public void ShowSkin() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Skin);
        public void ShowAudio() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Audio);

        private void OnDisable() => m_Selected = Mode.None;

        internal void Refresh(Mode selected, bool library, bool rigged, bool audio)
        {
            if (m_Selected == selected && m_HasLibrary == library && m_HasAudio == audio && m_Rigged == rigged) return;
            m_Selected = selected;
            m_HasLibrary = library;
            m_HasAudio = audio;
            m_Rigged = rigged;
            m_Bones.gameObject.SetActive(rigged);
            m_Skin.gameObject.SetActive(rigged);

            m_Library.gameObject.SetActive(library);
            m_Audio.gameObject.SetActive(audio);
            int count = (rigged ? 2 : 0) + (library ? 1 : 0) + (audio ? 1 : 0);
            float spacing = count == 4 ? .335f : .445f;
            int index = 0;
            if (library) Place(m_Library, Mode.Library);
            if (rigged) Place(m_Bones, Mode.Bones);
            if (rigged) Place(m_Skin, Mode.Skin);
            if (audio) Place(m_Audio, Mode.Audio);

            void Place(TextActionButton button, Mode mode)
            {
                PlaceTab(button, spacing * (index++ - (count - 1) * .5f), spacing - .025f);
                button.SetButtonSelected(mode == selected);
            }
        }

        internal static void PlaceTab(TextActionButton button, float x, float width)
        {
            var p = button.transform.localPosition;
            p.x = x;
            button.transform.localPosition = p;
            button.SetWidth(width);
        }
    }
}
