// SPDX-License-Identifier: Apache-2.0
using System.IO;
using TMPro;
using UnityEngine;

using Control = TiltBrush.RigCardButton.Control;

namespace TiltBrush
{

    public sealed partial class RigLab
    {
        bool motionsTab;
        int lastPoseCategory = 3;
        static readonly int[] PoseGroups = { 1, 2, 3, 4, 5, 7, 8, 0 };
        static readonly int[] MotionGroups = { 6, 8, 0 };

        internal event System.Action LibraryChanged;
        internal bool ShowingMotions => motionsTab;

        internal void ShowLibraryTab(bool motions)
        {
            motionsTab = motions;
            ListGroup(motions ? 6 : lastPoseCategory);
        }

        internal void ChangeCategory(int step)
        {
            var choices = motionsTab ? MotionGroups : PoseGroups;
            int current = System.Array.IndexOf(choices, category);
            ListGroup(choices[(current + step + choices.Length) % choices.Length]);
        }

        internal void ChangePage(int step) => SetLibraryPage((page + step + Pages) % Pages);

        void SetLibraryPage(int index)
        {
            page = index;
            revision++;
            LibraryChanged?.Invoke();
        }

        internal void PanelAction(Control control)
        {
            switch (control)
            {
                case Control.Full:
                case Control.Upper:
                case Control.Lower:
                case Control.Hands:
                    if (rig != null) rig.part = (int)control - (int)Control.Full;
                    else BookNotice(RigText.Get("RIGLAB_NO_RIG"));
                    revision++;
                    break;
                default:
                    BookAction((int)control);
                    break;
            }
        }

        static readonly string[] actionKeys =
        {
                "RIGLAB_SWITCH_MODEL",
                "RIGLAB_IMPORT_BVH_VRMA_VPD_GLB",
                null, // Desktop-only category shortcut.
                "RIGLAB_SCAN_MEDIA_LIBRARY_RIG_POSES",
                null, // Desktop-only category shortcut.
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
        internal Texture2D Face(Control control, out string tip, out string caption, out bool chosen)
        {
            int id = (int)control;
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
            if (id >= (int)Control.Dynamics)
            {
                if (id >= (int)Control.Full && id <= (int)Control.Hands)
                    chosen = rig?.part == id - (int)Control.Full;
                caption = control switch
                {
                    Control.Dynamics => RigText.Get("RIGLAB_DYNAMICS"),
                    Control.Settings => RigText.Get("ADMIN_PANEL_SETTINGS_BUTTON_DESCRIPTION"),
                    Control.Close => RigText.Get("CAMERA_PANEL_CLOSE_BUTTON_DESCRIPTION"),
                    _ => RigText.Get(parts[id - (int)Control.Full])
                };
                tip = caption;
                return Texture2D.blackTexture;
            }
            tip = RigText.Get(actionKeys[id - 10]);
            caption = id switch
            {
                10 => RigText.Get("RIGLAB_MODEL"),
                11 => RigText.Get("RIGLAB_IMPORT"),
                13 => RigText.Get("RIGLAB_REFRESH"),
                16 => RigText.Get("RIGLAB_SAVE_FRAME"),
                17 => PartName,
                20 => Rolling ? RigText.Get("RIGLAB_PAUSE") : RigText.Get("RIGLAB_PLAY"),
                24 => RigText.Get("RIGLAB_CLIP"),
                25 => "-1",
                26 => "+1",
                _ => tip
            };
            if (id == 10 && rig != null) tip += $" · {Path.GetFileNameWithoutExtension(rig.file)}";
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
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }
        internal bool Rolling => rig?.Running == true;
    }
}
