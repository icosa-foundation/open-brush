// SPDX-License-Identifier: Apache-2.0
using UnityEngine.Localization;
using System.IO;
using TMPro;
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigOpenBook:BaseButton
    {
        public bool dynamics;
        TextMeshPro caption;
        Locale locale;
        protected override void Awake()
        {
            m_AtlasTexture = false;
            m_ButtonTexture = Texture2D.blackTexture;
            caption = RigLab.CreateCaption(transform);
            RefreshLabel();
            base.Awake();
        }
        void RefreshLabel()
        {
            locale = RigText.Locale;
            caption.text = RigText.Get(dynamics ? "RIGLAB_DYNAMICS" : "RIGLAB_POSES");
            m_DescriptionText = RigText.Get(dynamics ? "RIGLAB_DYNAMICS" : "RIGLAB_POSE_LIBRARY_TOOLTIP");
        }
        void LateUpdate()
        {
            if (locale == RigText.Locale) return;
            RefreshLabel();
            SetDescriptionText(m_DescriptionText);
        }
        protected override void OnButtonPressed()
        {
            if (dynamics) RigLab.Instance.TogglePanel(BasePanel.PanelType.RigDynamics, transform);
            else RigLab.Instance.ShowLibrary(transform);
        }
    }
}
