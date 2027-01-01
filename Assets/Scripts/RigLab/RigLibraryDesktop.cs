// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;

namespace TiltBrush
{

    public sealed partial class RigLab
    {
        void DrawBook(Rect window)
        {
            Rect R(float x, float y, float w, float h) => new Rect(window.x + x, window.y + y, w, h);
            void B(int id, float x, float y, float w, string name, bool selected = false) => ActionButton(id, R(x, y, w, 33), name, selected);
            for (int i = 0; i < 9; i++)
            {
                int group = new[] { 3, 1, 2, 4, 5, 6, 0, 7, 8 }[i];
                float x = 18 + (i % 5) * 73;
                if (Button(R(x, 151 + 37 * (i / 5), 68, 32), RigText.Get(groups[group]), category == group, false, 12))
                {
                    if (group >= 7) OpenBook();
                    ListGroup(group);
                }
            }
            B(11, 310, 188, 68, RigText.Get("RIGLAB_FILE"));
            for (int i = 0; i < PageSize; i++)
            {
                var e = Card(i); if (e == null) break;
                var r = R(18 + i % 3 * 122, 232 + i / 3 * 135, 115, 128);
                bool active = rig.motionId == e.id;
                var thumb = Thumb(e);
                Box(r, active ? Light : r.Contains(Event.current.mousePosition) ? Raised : Deep, 8);
                Box(new Rect(r.x + 2, r.y + 2, r.width - 4, 97), Surface, 6);
                if (thumb) GUI.DrawTexture(new Rect(r.x + 10, r.y + 4, 94, 94), thumb, ScaleMode.ScaleToFit);
                if (stars.Contains(e.id)) Label(new Rect(r.x + 6, r.y + 5, 22, 21), "★", 16, Light);
                if (e.group == 6 || e.cache?.Length > 0) Label(new Rect(r.x + 91, r.y + 5, 22, 21), "▶", 13, Light);
                var name = e.Name;
                if (name.Length > 15) name = name.Substring(0, 13) + "…";
                Label(new Rect(r.x + 4, r.y + 99, r.width - 8, 28), name, 13, active ? Dark : Light, active, TextAnchor.MiddleCenter);
                if (GUI.Button(r, GUIContent.none, GUIStyle.none)) BookAction(i);
            }
            if (entries.Count == 0)
            {
                Label(R(20, 289, 356, 40), category == 0 ? RigText.Get("RIGLAB_CHOOSE_A_POSE_AND_TAP_THE_STAR") : category == 7 ? RigText.Get("RIGLAB_SAVE_A_POSE_OR_A_FRAME_HERE") : RigText.Get("RIGLAB_ADD_A_BVH_VRMA_VPD_OR_GLB"), 15, Light, false, TextAnchor.MiddleCenter);
                B(11, 120, 345, 156, RigText.Get("RIGLAB_IMPORT_MOTION"));
            }
            B(8, 18, 506, 45, "‹"); B(9, 159, 506, 45, "›");
            Label(R(65, 506, 90, 33), (page + 1) + " / " + Pages, 15, Light, true, TextAnchor.MiddleCenter);
            B(15, 212, 506, 59, Starred ? "★" : "☆", Starred); B(16, 279, 506, 99, RigText.Get("RIGLAB_SAVE_FRAME"));
            B(17, 18, 551, 82, PartName, true); B(18, 108, 551, 82, RigText.Get("RIGLAB_MIRROR_BUTTON"), rig.mirror);
            B(19, 198, 551, 86, RigText.Get("RIGLAB_GROUND"), rig.ground);
            if (Button(R(292, 551, 86, 33), RigText.Get("RIGLAB_UNDO"))) StepHistory(false);
            Label(R(18, 592, 218, 32), CurrentTitle, 14, Light, true);
            Label(R(236, 592, 142, 32), $"{rig.cursor:0.00} / {rig.Duration:0.00} s", 13, Muted, false, TextAnchor.MiddleRight);
            var rail = R(22, 625, 352, 26);
            Box(new Rect(rail.x, rail.y + 11, 352, 4), Raised, 2);
            Box(new Rect(rail.x, rail.y + 11, 352 * Progress, 4), Light, 2);
            Disc(new Vector2(rail.x + 352 * Progress, rail.y + 13), 7, Light);
            var ev = Event.current;
            int cid = GUIUtility.GetControlID(179820, FocusType.Passive);
            if (ev.type == EventType.MouseDown && ev.button == 0 && rail.Contains(ev.mousePosition))
            {
                BeginControlEdit(this);
                GUIUtility.hotControl = cid;
            }
            if (GUIUtility.hotControl == cid && (ev.type == EventType.MouseDrag || ev.type == EventType.MouseDown || ev.type == EventType.MouseUp))
            {
                Seek((ev.mousePosition.x - rail.x) / 352);
                if (ev.type == EventType.MouseUp)
                {
                    GUIUtility.hotControl = 0;
                    EndControlEdit(this);
                }
                ev.Use();
            }
            B(25, 18, 660, 52, "-1"); B(20, 77, 660, 105, rig.Running ? RigText.Get("RIGLAB_PAUSE") : RigText.Get("RIGLAB_PLAY"), rig.Running);
            B(26, 189, 660, 52, "+1"); B(21, 248, 660, 130, RigText.Get("RIGLAB_LOOP"), rig.loop);
            B(24, 18, 706, 116, RigText.Get("RIGLAB_CLIP")); B(22, 140, 706, 116, RigText.Get("RIGLAB_RESET"));
            if (Button(R(262, 706, 116, 33), RigText.Get("RIGLAB_BONES"), false, false))
            {
                showBones = true; bookOpen = false;
            }
            Label(R(18, 753, 360, 26), RigText.Get("RIGLAB_SET_BODY_REGION_BEFORE_SELECTING_A_POSE"), 13, Light);
            Label(R(18, 780, 360, 24), RigText.Get("RIGLAB_SCRUB_TO_PAUSE_SKETCHES_REMEMBER_THIS_FRAME"), 12, Muted);
        }
        void ActionButton(int id, Rect r, string name, bool active) { if (Button(r, name, active)) BookAction(id); }
    }
}
