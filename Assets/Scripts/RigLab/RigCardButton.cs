// SPDX-License-Identifier: Apache-2.0
using UnityEngine.Localization;
using System.IO;
using TMPro;
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigCardButton:BaseButton
    {
        public int slot;
        int revision=-1; bool rolling;
        Locale locale;
        TextMeshPro caption;
        protected override void Awake(){
            m_AtlasTexture=false;m_ButtonTexture=Texture2D.blackTexture;m_DescriptionText=RigText.Get("RIGLAB_POSE_LIBRARY");base.Awake();
            if (slot == 11 && !RigLab.HasNativePicker) gameObject.SetActive(false);
        }
        protected override void OnButtonPressed(){RigLab.Instance.BookAction(slot==27?12:slot);}
        void LateUpdate(){
            var lab=RigLab.Instance;
            if(!lab||revision==lab.revision&&locale==RigText.Locale&&rolling==lab.Rolling)return;
            revision=lab.revision;locale=RigText.Locale;rolling=lab.Rolling;
            var tex=lab.Face(slot,out var label,out var text,out var selected);
            if (slot >= RigLab.PageSize)
            {
                if (!caption) caption = RigLab.CreateCaption(transform);
                caption.text = text;
            }
            SetButtonTexture(tex);SetDescriptionText(label);SetButtonSelected(selected);
        }
    }
}
