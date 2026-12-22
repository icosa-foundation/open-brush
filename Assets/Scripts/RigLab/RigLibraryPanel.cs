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

        internal bool RigidBinding => rig?.strokeSkin?.NextMethod == RigStrokeSkin.Method.Rigid;
        string BindingLabel => RigText.Get(RigidBinding ? "RIGLAB_SKIN_RIGID" : "RIGLAB_SKIN_SURFACE");
        string TargetLabel => $"{RigText.Get("RIGLAB_SKIN_TARGET")}  {rig?.Current.label}";

        void SkinAction(Control control)
        {
            if (rig == null || !rig.Live) return;
            try
            {
                CheckPoseEdits();
                switch (control)
                {
                    case Control.PreviousBinding:
                    case Control.BindingMethod:
                    case Control.NextBinding:
                        rig.StrokeSkin.NextMethod = RigidBinding ? RigStrokeSkin.Method.Surface : RigStrokeSkin.Method.Rigid;
                        revision++;
                        break;
                    case Control.RestPose:
                        if (RigidBinding) return;
                        rig.StrokeSkin.RestPose();
                        CheckPoseEdits();
                        break;
                    case Control.BindStrokes: rig.StrokeSkin.BindSelection(); break;
                    case Control.UnbindStrokes: rig.StrokeSkin.UnbindAll(); break;
                    case Control.ShowCharacter: rig.StrokeSkin.ToggleModel(); break;
                }
            }
            catch (System.Exception e)
            {
                BookNotice(e.Message);
                Debug.LogWarning($"[RigStrokeSkin] {e}");
            }
        }

        internal void PanelAction(Control control)
        {
            if ((int)control >= (int)Control.RestPose)
            {
                SkinAction(control);
                return;
            }
            switch (control)
            {
                case Control.Poses:
                    motionsTab = false;
                    ListGroup(lastPoseCategory);
                    break;
                case Control.Motions:
                    motionsTab = true;
                    ListGroup(6);
                    break;
                case Control.PreviousCategory:
                case Control.NextCategory:
                    var choices = motionsTab ? MotionGroups : PoseGroups;
                    int current = System.Array.IndexOf(choices, category);
                    int step = control == Control.PreviousCategory ? -1 : 1;
                    ListGroup(choices[(current + step + choices.Length) % choices.Length]);
                    break;
                case Control.Category:
                    ListGroup(0);
                    break;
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
                "RIGLAB_PREVIOUS_CATEGORY",
                "RIGLAB_NEXT_CATEGORY",
                "RIGLAB_PREVIOUS_PAGE",
                "RIGLAB_NEXT_PAGE",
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
            if (id >= (int)Control.Category)
            {
                chosen = control == Control.Poses && !motionsTab || control == Control.Motions && motionsTab;
                if (id >= (int)Control.Full && id <= (int)Control.Hands)
                    chosen = rig?.part == id - (int)Control.Full;
                if (control == Control.ShowCharacter) chosen = rig?.strokeSkin?.Hidden != true;
                caption = control switch
                {
                    Control.Category => $"{GroupName}   {page + 1}/{Pages}",
                    Control.Poses => RigText.Get("RIGLAB_POSES"),
                    Control.Motions => RigText.Get("RIGLAB_MOTIONS"),
                    Control.Dynamics => RigText.Get("RIGLAB_DYNAMICS"),
                    Control.Settings => RigText.Get("ADMIN_PANEL_SETTINGS_BUTTON_DESCRIPTION"),
                    Control.SkinTab => RigText.Get("RIGLAB_SKIN"),
                    Control.PreviousBinding => "‹",
                    Control.NextBinding => "›",
                    Control.BindingMethod => BindingLabel,
                    Control.RestPose => RigidBinding ? TargetLabel : RigText.Get("RIGLAB_SKIN_REST"),
                    Control.BindStrokes => RigText.Get("RIGLAB_SKIN_BIND"),
                    Control.UnbindStrokes => $"{RigText.Get("RIGLAB_SKIN_UNBIND")} ({rig?.strokeSkin?.Count ?? 0})",
                    Control.ShowCharacter => RigText.Get("RIGLAB_SKIN_SHOW"),
                    Control.AudioTab => RigText.Get("RIGLAB_AUDIO"),
                    Control.PosesTab => RigText.Get("RIGLAB_POSES"),
                    Control.BonesTab => RigText.Get("RIGLAB_BONES"),
                    Control.Close => RigText.Get("CAMERA_PANEL_CLOSE_BUTTON_DESCRIPTION"),
                    _ => RigText.Get(parts[id - (int)Control.Full])
                };
                tip = control == Control.Category ? RigText.Get("RIGLAB_FAVORITES_TOOLTIP") : caption;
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
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
            return text;
        }
        internal bool Rolling => rig?.Running == true;
    }
}
