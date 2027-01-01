// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigCardButton : BaseButton
    {
        [SerializeField] private int slot;

        protected override void Awake()
        {
            m_ButtonTexture = Texture2D.blackTexture;
            m_DescriptionText = RigText.Get("RIGLAB_POSE_LIBRARY");
            base.Awake();
        }

        protected override void OnButtonPressed()
        {
            var lab = RigLab.Instance;
            lab.RunLibraryAction(() => lab.Choose(lab.Card(slot)));
        }

        internal void Refresh(RigLab lab)
        {
            var entry = lab.Card(slot);
            if (entry == null)
            {
                SetButtonTexture(Texture2D.blackTexture);
                SetDescriptionText(RigText.Get("RIGLAB_EMPTY"));
                SetButtonSelected(false);
                return;
            }

            SetButtonTexture(lab.Thumb(entry) ?? Texture2D.blackTexture);
            SetDescriptionText(lab.CardDescription(entry));
            SetButtonSelected(lab.IsCurrentCard(entry));
        }
    }
}
