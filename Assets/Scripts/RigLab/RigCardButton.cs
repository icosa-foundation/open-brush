// SPDX-License-Identifier: Apache-2.0
using TMPro;
using UnityEngine;
using UnityEngine.Localization;

namespace TiltBrush
{
    public sealed class RigCardButton : BaseButton
    {
        // The first six slots are cards. Actions through NextFrame share the desktop library IDs.
        public enum Control
        {
            Card1, Card2, Card3, Card4, Card5, Card6,
            PreviousCategory, NextCategory, PreviousPage, NextPage, NextModel,
            Import, Refresh = 13, Favorite = 15, Save, Region, Mirror, Ground,
            Play, Loop, Reset, Clip = 24, PreviousFrame, NextFrame,
            Category, Poses, Motions, Dynamics, Settings,
            Full = 34, Upper, Lower, Hands, Close, AudioTab, PosesTab, BonesTab,
            SkinTab, RestPose, BindStrokes, UnbindStrokes, ShowCharacter,
            PreviousBinding, BindingMethod, NextBinding
        }

        public Control slot;
        public GameObject popup;
        public GameObject tabContent;
        public Texture2D alternateIcon;
        ReferencePanelModelTab modelTab;
        internal ReferencePanelModelTab.Mode Mode => slot switch
        {
            Control.PosesTab => ReferencePanelModelTab.Mode.Poses,
            Control.BonesTab => ReferencePanelModelTab.Mode.Bones,
            Control.SkinTab => ReferencePanelModelTab.Mode.Skin,
            Control.AudioTab => ReferencePanelModelTab.Mode.Audio,
            _ => ReferencePanelModelTab.Mode.None
        };
        int revision = -1;
        bool rolling, lastSelected;
        Locale locale;
        TextMeshPro caption;
        Texture2D icon;

        protected override void Awake()
        {
            m_AtlasTexture = false;
            icon = m_ButtonTexture;
            if (!icon) m_ButtonTexture = Texture2D.blackTexture;
            m_DescriptionText = RigText.Get("RIGLAB_POSE_LIBRARY");
            base.Awake();
            if (Mode != ReferencePanelModelTab.Mode.None) modelTab = GetComponentInParent<ReferencePanelModelTab>();
            if (slot == Control.Import && !RigLab.HasNativePicker) gameObject.SetActive(false);
        }

        protected override void OnButtonPressed()
        {
            var lab = RigLab.Instance;
            if (modelTab)
            {
                modelTab.SetMode(Mode);
                return;
            }
            if (popup)
            {
                var title = slot == Control.Dynamics ? "RIGLAB_DYNAMICS" : "ADMIN_PANEL_SETTINGS_BUTTON_DESCRIPTION";
                GetComponentInParent<BasePanel>().CreatePopUp(popup, Vector3.zero, false, true,
                    sDelayedText: RigText.Get(title));
                return;
            }

            var window = GetComponentInParent<PopUpWindow>();
            if (window && slot != Control.Mirror && slot != Control.Ground) window.RequestClose();
            if (slot != Control.Close) lab.PanelAction(slot);
        }

        void LateUpdate()
        {
            var lab = RigLab.Instance;
            if (modelTab && lastSelected != (modelTab.CurrentMode == Mode)) revision = -1;
            if (!lab || (revision == lab.revision && locale == RigText.Locale && rolling == lab.Rolling)) return;
            revision = lab.revision;
            locale = RigText.Locale;
            rolling = lab.Rolling;
            var texture = lab.Face(slot, out var label, out var text, out var selected);
            if (modelTab) selected = modelTab.CurrentMode == Mode;
            if (slot == Control.Save || slot == Control.Mirror || slot == Control.Ground ||
                slot == Control.Region)
                SetButtonAvailable(lab.CanRetarget);
            if (slot == Control.RestPose) SetButtonAvailable(!lab.RigidBinding);
            if (tabContent) tabContent.SetActive(selected);
            if (icon) texture = rolling && alternateIcon ? alternateIcon : icon;
            else if ((int)slot >= RigLab.PageSize)
            {
                if (!caption) caption = RigLab.CreateCaption(transform);
                texture = Texture2D.grayTexture;
                caption.text = slot == Control.Close ? "×" : text;
                // PanelButton shifts the selected quad forward by 0.2 in local space.
                caption.transform.localPosition = Vector3.back * (selected ? .26f : .06f);
            }
            SetButtonTexture(texture);
            SetDescriptionText(label);
            lastSelected = selected;
            SetButtonSelected(selected);
        }
    }
}
