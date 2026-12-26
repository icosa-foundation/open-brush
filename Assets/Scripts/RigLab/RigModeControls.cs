// SPDX-License-Identifier: Apache-2.0
using TMPro;
using UnityEngine;
using Mode = TiltBrush.ReferencePanelModelTab.Mode;

namespace TiltBrush
{
    public sealed class RigModeControls : MonoBehaviour
    {
        [SerializeField] private TextActionButton m_Poses;
        [SerializeField] private TextActionButton m_Bones;
        [SerializeField] private TextActionButton m_Skin;
        [SerializeField] private TextActionButton m_Audio;

        private Mode m_Selected;
        private bool m_HasPoses;
        private bool m_HasAudio;

        public void ShowPoses() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Poses);
        public void ShowBones() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Bones);
        public void ShowSkin() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Skin);
        public void ShowAudio() => GetComponentInParent<ReferencePanelModelTab>().SetMode(Mode.Audio);

        private void OnDisable() => m_Selected = Mode.None;

        internal void Refresh(Mode selected, bool poses, bool audio)
        {
            if (m_Selected == selected && m_HasPoses == poses && m_HasAudio == audio) return;
            m_Selected = selected;
            m_HasPoses = poses;
            m_HasAudio = audio;

            m_Poses.gameObject.SetActive(poses);
            m_Audio.gameObject.SetActive(audio);
            int count = 2 + (poses ? 1 : 0) + (audio ? 1 : 0);
            float spacing = count == 4 ? .335f : .445f;
            int index = 0;
            if (poses) Place(m_Poses, Mode.Poses);
            Place(m_Bones, Mode.Bones);
            Place(m_Skin, Mode.Skin);
            if (audio) Place(m_Audio, Mode.Audio);

            void Place(TextActionButton button, Mode mode)
            {
                var position = button.transform.localPosition;
                position.x = spacing * (index++ - (count - 1) * .5f);
                button.transform.localPosition = position;

                // Keep the glyphs square when widening the three- and two-tab layouts.
                var caption = button.GetComponentInChildren<TextMeshPro>(true).rectTransform;
                var scale = button.transform.localScale;
                float width = spacing - .025f;
                scale.x = width / button.GetComponent<BoxCollider>().size.x;
                button.transform.localScale = scale;
                var textScale = caption.localScale;
                textScale.x = textScale.y * scale.y / scale.x;
                caption.localScale = textScale;
                caption.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, (width - .025f) / textScale.y / scale.y);
                button.SetButtonSelected(mode == selected);
            }
        }
    }
}
