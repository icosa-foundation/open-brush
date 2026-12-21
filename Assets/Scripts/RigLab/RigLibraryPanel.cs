// SPDX-License-Identifier: Apache-2.0
using UnityEngine.Localization;
using System.IO;
using TMPro;
using UnityEngine;

namespace TiltBrush
{

    public sealed partial class RigLab
    {
        internal void ShowLibrary(Transform source)
        {
            if(!NativePanels){if(!open)Toggle();bookOpen=true;OpenBook();return;}
            var pm=PanelManager.m_Instance;
            if(pm.IsPanelOpen(BasePanel.PanelType.RigLibrary)){pm.DismissNonCorePanel(BasePanel.PanelType.RigLibrary);return;}
            if(rig==null)FindVrRig();
            OpenBook();
            SketchControlsScript.m_Instance.OpenPanelOfType(BasePanel.PanelType.RigLibrary,TrTransform.FromTransform(source));
        }
        static readonly string[] actionKeys =
        {
                "RIGLAB_PREVIOUS_CATEGORY",
                "RIGLAB_NEXT_CATEGORY",
                "RIGLAB_PREVIOUS_PAGE",
                "RIGLAB_NEXT_PAGE",
                "RIGLAB_SWITCH_MODEL",
                "RIGLAB_IMPORT_BVH_VRMA_VPD_GLB",
                "RIGLAB_FAVORITES_TOOLTIP",
                "RIGLAB_SCAN_MEDIA_LIBRARY_RIG_POSES",
                "RIGLAB_MY_POSES",
                "RIGLAB_FAVORITE_SELECTION",
                "RIGLAB_SAVE_CURRENT_FRAME",
                "RIGLAB_APPLY_REGION",
                "RIGLAB_MIRROR",
                "RIGLAB_ALIGN_FEET",
                "RIGLAB_PLAY_PAUSE",
                "RIGLAB_LOOP",
                "RIGLAB_RESET_POSE",
                null, // Slot 23 was the panel-specific undo action.
                "RIGLAB_EMBEDDED_ANIMATION",
                "RIGLAB_PREVIOUS_FRAME",
                "RIGLAB_NEXT_FRAME"
        };
        internal Texture2D Face(int id, out string tip, out string caption, out bool chosen)
        {
            chosen = false;
            caption = "";
            if (id < PageSize)
            {
                var entry = Card(id);
                if (entry == null)
                {
                    tip = RigText.Get("RIGLAB_EMPTY");
                    return Texture2D.blackTexture;
                }
                tip = entry.Name + (stars.Contains(entry.id) ? " ★" : "");
                chosen = entry.id == rig?.motionId;
                return Thumb(entry) ?? Texture2D.blackTexture;
            }
            if (id == 27)
            {
                caption = GroupName;
                tip = $"{caption}  {page + 1} / {Pages}";
                return Texture2D.blackTexture;
            }
            tip = RigText.Get(actionKeys[id - 6]);
            caption = id switch
            {
                6 or 8 => "‹",
                7 or 9 => "›",
                10 => RigText.Get("RIGLAB_MODEL"),
                11 => RigText.Get("RIGLAB_IMPORT"),
                13 => RigText.Get("RIGLAB_REFRESH"),
                15 => "★",
                16 => RigText.Get("RIGLAB_SAVE_FRAME"),
                17 => PartName,
                20 => Rolling ? RigText.Get("RIGLAB_PAUSE") : RigText.Get("RIGLAB_PLAY"),
                24 => RigText.Get("RIGLAB_CLIP"),
                25 => "-1",
                26 => "+1",
                _ => tip
            };
            if (id == 10 && rig != null) tip += $" · {Path.GetFileNameWithoutExtension(rig.file)}";
            if (id == 8 || id == 9) tip += $"  {page + 1} / {Pages}";
            if (id == 17) tip += $" · {PartName}";
            chosen = id == 15 && Starred || id == 18 && rig?.mirror == true ||
                     id == 19 && rig?.ground == true || id == 21 && rig?.loop == true;
            return Texture2D.blackTexture;
        }

        internal static TextMeshPro CreateCaption(Transform button)
        {
            // Cancel the non-uniform scale of the button quad so glyphs retain their aspect.
            float aspect = button.localScale.x / button.localScale.y;
            var label = new GameObject("Label", typeof(RectTransform)) { layer = button.gameObject.layer };
            var rect = (RectTransform)label.transform;
            rect.SetParent(button, false);
            rect.localPosition = new Vector3(0, 0, -.06f);
            rect.localScale = new Vector3(.01f / aspect, .01f, .01f);
            rect.sizeDelta = new Vector2(94 * aspect, 88);
            var text = label.AddComponent<TextMeshPro>();
            text.alignment = TextAlignmentOptions.Center;
            text.enableAutoSizing = true;
            text.fontSizeMin = 60;
            text.fontSizeMax = 380;
            text.richText = false;
            return text;
        }
        internal bool Rolling => rig?.Running == true;
        internal string ClockLabel=>rig==null?"":$"{rig.cursor:0.00} / {rig.Duration:0.00} s";
    }
}
