// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
namespace TiltBrush
{
    public sealed partial class RigLab
    {
        const float PanelWidth = 396, PanelHeight = 818;
        float Scale => Mathf.Clamp(Mathf.Min(Screen.height / 850f, Screen.width / 1000f), .38f, 1.85f);
        Rect Window => new Rect(Screen.width / Scale - PanelWidth - 16, 16, PanelWidth, rig == null ? 238 : PanelHeight);
        Rect Launcher => new Rect(Screen.width / Scale - 236, 18, 146, 38);
        static Color Hex(uint rgb) => new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        static readonly Color Dark = Hex(0x080808), Surface = Hex(0x161616), Raised = Hex(0x333333),
            Light = Color.white, Muted = Hex(0xbdbdbd), Deep = Hex(0x222222);
        readonly List<int> visible = new List<int>();
        int first, dynCount;
        bool onlyDynamic;
        const int Rows = 5;
        Texture2D orb;
        GUIStyle textStyle;
        Font font;
        static void Box(Rect r, Color color, float radius = 0)
        {
            if (Event.current.type == EventType.Repaint)
                GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0, color, 0, radius);
        }
        static void Disc(Vector2 p, float radius, Color c) =>
            Box(new Rect(p.x - radius, p.y - radius, 2 * radius, 2 * radius), c, radius);
        static void Line(Vector2 a, Vector2 b, float width, Color c)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            Vector2 d = b - a;
            var save = GUI.matrix;
            GUI.matrix = save * Matrix4x4.TRS(a, Quaternion.Euler(0, 0, Mathf.Atan2(d.y, d.x) * Mathf.Rad2Deg), Vector3.one);
            Box(new Rect(-width * .13f, -width * .5f, d.magnitude + width * .26f, width), c);
            GUI.matrix = save;
        }
        void Label(Rect rect, string text, int size, Color c, bool bold = false, TextAnchor align = TextAnchor.MiddleLeft)
        {
            if (Event.current.type != EventType.Repaint)
                return;
            if (textStyle == null)
            {
                font = Font.CreateDynamicFontFromOSFont(new[] { "Microsoft YaHei UI", "Microsoft YaHei", "SimHei", "Arial" }, 16);
                textStyle = new GUIStyle { font = font, clipping = TextClipping.Clip, wordWrap = false };
            }
            textStyle.alignment = align;
            textStyle.normal.textColor = c;
            textStyle.fontSize = size;
            textStyle.fontStyle = bold ? FontStyle.Bold : FontStyle.Normal;
            GUI.Label(rect, text, textStyle);
        }
        bool Button(Rect r, string title, bool active = false, bool primary = false, int size = 14)
        {
            bool hover = r.Contains(Event.current.mousePosition);
            bool pressed = hover && UnityEngine.InputSystem.Mouse.current != null && UnityEngine.InputSystem.Mouse.current.leftButton.isPressed;
            bool invert = active || primary || pressed;
            var bg = invert ? (pressed ? Muted : Light) : (hover ? Raised : Deep);
            Box(r, bg, 6);
            Label(r, title, size, invert ? Dark : Light, primary || active, TextAnchor.MiddleCenter);
            return GUI.Button(r, GUIContent.none, GUIStyle.none);
        }
        bool skinMenu;

        void OnRigChanged()
        {
            NotifySkinChanged();
            first = 0;
            onlyDynamic = false;
            RefreshList();
        }
        void RefreshList()
        {
            visible.Clear();
            if (rig == null)
                return;
            dynCount = 0;
            for (int i = 0; i < rig.joints.Count; i++)
            {
                if (rig.joints[i].dynamic)
                    dynCount++;
                if (!onlyDynamic || rig.joints[i].dynamic)
                    visible.Add(i);
            }
            Scroll(0);
            Reveal();
        }
        void Reveal()
        {
            int which = visible.IndexOf(rig.Selected);
            if (which >= 0 && (which < first || which >= first + Rows))
                first = Mathf.Clamp(which - 1, 0, Mathf.Max(0, visible.Count - Rows));
        }
        void SelectJoint(int i)
        {
            rig.Selected = i;
            NotifySkinChanged();
            if (onlyDynamic && !rig.Current.dynamic)
            {
                onlyDynamic = false;
                RefreshList();
            }
            Reveal();
        }
        void Scroll(int n) => first = Mathf.Clamp(first + n, 0, Mathf.Max(0, visible.Count - Rows));
        void SetScroll(float v) => first = Mathf.RoundToInt(Mathf.Clamp01(v) * Mathf.Max(0, visible.Count - Rows));
        void Down(Rect rect, Drag action)
        {
            var e = Event.current;
            if (e.type == EventType.MouseDown && e.button == 0 && rect.Contains(e.mousePosition))
            {
                BeginDrag(action, rect);
                e.Use();
            }
        }
        void Track(Rect r, Drag action, float value, Color accent, bool center = false)
        {
            var p = r.y + r.height * .5f;
            Box(new Rect(r.x, p - 2, r.width, 4), Hex(0x555555), 2);
            float bar = r.x + (center ? .5f : 0) * r.width, x = r.x + Mathf.Clamp01(value) * r.width;
            Box(new Rect(Mathf.Min(bar, x), p - 2, Mathf.Abs(x - bar), 4), accent, 2);
            if (center)
                Box(new Rect(bar - 1, p - 5, 2, 10), Muted);
            Disc(new Vector2(x, p), 6.5f, accent);
            Down(r, action);
        }
        void Globe(Rect r)
        {
            if (!orb)
            {
                orb = new Texture2D(256, 256, TextureFormat.RGBA32, false);
                orb.wrapMode = TextureWrapMode.Clamp;
                for (int y = 0; y < 256; y++)
                    for (int x = 0; x < 256; x++)
                    {
                        float u = (x - 127.5f) / 126, v = (y - 127.5f) / 126;
                        float m = u * u + v * v;
                        float z = Mathf.Sqrt(Mathf.Max(0, 1 - m));
                        var normal = new Vector3(u, v, z);
                        float shine = Mathf.Clamp01(Vector3.Dot(normal, new Vector3(-.48f, .62f, .63f)));
                        var c = Color.Lerp(Hex(0x101010), Hex(0x616161), shine * .9f);
                        float lon = Mathf.Atan2(u, z);
                        if (Mathf.Abs(Mathf.Sin(lon * 6)) < .039f || Mathf.Abs(Mathf.Sin(Mathf.Asin(Mathf.Clamp(v, -1, 1)) * 6)) < .04f)
                            c = Color.Lerp(c, Light, .32f);
                        if (m > .969f)
                            c = Color.Lerp(c, Light, .6f);
                        c.a = Mathf.Clamp01((1 - m) * 75);
                        orb.SetPixel(x, y, c);
                    }
                orb.Apply();
            }
            GUI.DrawTexture(r, orb);
            var local = Eye.transform.InverseTransformDirection(rig.Direction);
            Vector2 end = r.center + new Vector2(local.x, -local.y) * r.width * .465f;
            var dir = (end - r.center).normalized;
            var side = new Vector2(dir.y, -dir.x);
            var ink = local.z <= 0 ? Light : Muted;
            if (local.z <= 0)
                Line(r.center, end, 3, ink);
            else
                for (int k = 0; k < 5; k++)
                    Line(Vector2.Lerp(r.center, end, k * .2f), Vector2.Lerp(r.center, end, k * .2f + .115f), 2, ink);
            Disc(r.center, 3, Light);
            if ((end - r.center).magnitude > 12)
            {
                Line(end, end - dir * 10 + side * 6, 3, ink);
                Line(end, end - dir * 10 - side * 6, 3, ink);
            }
            Disc(end, 4, ink);
            Down(r, Drag.Sphere);
        }
        void DrawLab()
        {
            var original = GUI.matrix;
            var depth = GUI.depth;
            GUI.depth = -900;
            GUI.matrix = Matrix4x4.Scale(new Vector3(Scale, Scale, 1));
            try
            {
                if (!open)
                {
                    var launch = Launcher;
                    if (Button(launch, RigText.Get("RIGLAB_RIG_F8"), true))
                        Toggle();
                    GUI.color = Dark;
                    GUI.DrawTexture(new Rect(launch.x + 12, launch.y + 6, 26, 26), Icon);
                    GUI.color = Color.white;
                    return;
                }
                if (rig != null && !bookOpen)
                    DrawBones();
                var window = Window;
                Rect R(float x, float y, float w, float h) => new Rect(window.x + x, window.y + y, w, h);
                Box(R(-2, -2, 400, window.height + 4), new Color(1, 1, 1, .65f), 16);
                Box(window, Dark, 14);
                Box(R(17, 16, 34, 34), Deep, 9);
                GUI.DrawTexture(R(20, 19, 28, 28), Icon);
                Label(R(61, 11, 155, 42), RigText.Get("RIGLAB_DESKTOP_TITLE"), 20, Light, true);
                if (importFiles != null)
                {
                    DrawImportFiles(window);
                    return;
                }
                if (Button(R(188, 16, 127, 32), RigText.Get("RIGLAB_POSE_LIBRARY"), bookOpen)) { CancelStrokePick(); skinMenu = false; bookOpen = !bookOpen; if (bookOpen) OpenBook(); }
                if (Button(R(325, 16, 53, 32), "F8  ×"))
                {
                    Toggle();
                    return;
                }
                if (Button(R(18, 63, 132, 36), RigText.Get("RIGLAB_IMPORT_MODEL"), false, true))
                    PickFile();
                if (Button(R(158, 63, 106, 36), RigText.Get("RIGLAB_AVATAR")))
                    StartLoad(Demo(true));
                if (Button(R(272, 63, 106, 36), RigText.Get("RIGLAB_FOX")))
                    StartLoad(Demo(false));
                if (rig == null)
                {
                    Label(R(20, 111, 355, 34), RigText.Get("RIGLAB_IMPORT_MODEL"), 16, Light, true);
                    Label(R(20, 145, 358, 26), RigText.Get("RIGLAB_OR_ADD_A_GLTF_FROM_THE_LIBRARY_AND_PRESS_F8"), 14, Muted);
                    if (Button(R(18, 184, 360, 34), RigText.Get("RIGLAB_FIND_RIGS_IN_THE_SCENE")))
                    {
                        Cycle(1);
                        if (rig == null)
                            Notice(RigText.Get("RIGLAB_NO_SKINNED_MODELS_IN_THE_SCENE"));
                    }
                }
                else if (rig.Live)
                {
                    if (Button(R(18, 111, 30, 30), "‹", false, false, 21))
                        Cycle(-1);
                    if (Button(R(348, 111, 30, 30), "›", false, false, 21))
                        Cycle(1);
                    if (rig == null)
                        return;
                    Label(R(55, 110, 194, 32), Path.GetFileNameWithoutExtension(rig.file), 16, Light, true, TextAnchor.MiddleCenter);
                    if (Button(R(254, 111, 88, 30), RigText.Get("RIGLAB_SKIN"), skinMenu))
                    {
                        bookOpen = false;
                        skinMenu = !skinMenu;
                        if (!skinMenu) CancelStrokePick();
                    }
                    if (skinMenu)
                    {
                        if (Button(R(18, 166, 44, 36), "‹")) ChangeBindingMethod(-1);
                        Label(R(64, 166, 268, 36), RigText.Get(RigidBinding ? "RIGLAB_SKIN_RIGID" : BoneBinding ? "RIGLAB_BONES" : "RIGLAB_SKIN_SURFACE"), 16, Light, true, TextAnchor.MiddleCenter);
                        if (Button(R(334, 166, 44, 36), "›")) ChangeBindingMethod(1);
                        if (RigidBinding)
                            Label(R(18, 212, 360, 36), $"{RigText.Get("RIGLAB_SKIN_TARGET")}  {rig.Current.label}", 15, Light, true, TextAnchor.MiddleCenter);
                        else if (Button(R(18, 212, 360, 36), RigText.Get("RIGLAB_SKIN_REST")))
                            UseRestPose();
                        if (Button(R(18, 258, 360, 36), RigText.Get("RIGLAB_SKIN_BIND")))
                            BindSelectedStrokes();
                        if (Button(R(18, 304, 174, 36), RigText.Get("RIGLAB_SKIN_PICK"), PickingStroke))
                            ToggleStrokePick();
                        if (Button(R(204, 304, 174, 36), $"{RigText.Get("RIGLAB_SKIN_UNBIND")} ({rig.strokeSkin?.Count ?? 0})"))
                            UnbindStrokes();
                        if (HasSkinSurface && Button(R(18, 350, 174, 36), RigText.Get("RIGLAB_SKIN_SHOW"), CharacterVisible))
                            SetCharacterVisible(!CharacterVisible);
                        if (Button(R(204, 350, 174, 36), RigText.Get("RIGLAB_SHOW_BONES"), BonesVisible))
                            SetBonesVisible(!BonesVisible);
                        if (PickingStroke)
                            Label(R(18, 395, 360, 50), RigText.Get("RIGLAB_SKIN_PICK_HINT"), 14, Light);
                        else if (BoneBinding)
                        {
                            Label(R(18, 396, 145, 32), $"{RigText.Get("RIGLAB_SKIN_FALLOFF")} {BoneFalloff:P0}", 14, Light);
                            Track(R(170, 396, 208, 32), Drag.Falloff, BoneFalloff, Light);
                        }
                        else Label(R(18, 395, 360, 50), RigText.Get("RIGLAB_SKIN_SELECT"), 14, Muted);
                        if (Time.unscaledTime < noticeUntil) Label(R(18, 450, 360, 100), status, 14, Light);
                        return;
                    }
                    if (bookOpen)
                    {
                        DrawBook(window);
                        if (busy || Time.unscaledTime < noticeUntil)
                        {
                            var toastBook = new Rect(18, 18, Mathf.Min(480, window.x - 36), 40);
                            Box(toastBook, Dark, 9);
                            Label(new Rect(toastBook.x + 14, toastBook.y, toastBook.width - 28, 40), status, 14, Light);
                        }
                        return;
                    }
                    Box(R(18, 152, 360, 1), Raised);
                    Label(R(19, 160, 132, 30), RigText.Get("RIGLAB_BONE_COUNT_PREFIX") + rig.joints.Count, 15, Light, true);
                    if (Button(R(151, 160, 116, 29), onlyDynamic ? RigText.Get("RIGLAB_ALL_BONES") : RigText.Get("RIGLAB_DYNAMIC") + dynCount, onlyDynamic))
                    {
                        onlyDynamic = !onlyDynamic;
                        first = 0;
                        RefreshList();
                    }
                    if (Button(R(275, 160, 103, 29), showBones ? RigText.Get("RIGLAB_HIDE_RIG") : RigText.Get("RIGLAB_SHOW_RIG"), showBones))
                        showBones = !showBones;
                    Box(R(18, 197, 360, 136), Surface, 8);
                    for (int n = 0; n < Rows && n + first < visible.Count; n++)
                    {
                        int id = visible[n + first];
                        var j = rig.joints[id];
                        bool sel = rig.Selected == id;
                        var line = R(22, 200 + n * 26, 339, 26);
                        float dx = Mathf.Min(9, j.depth) * 9;
                        if (sel || line.Contains(Event.current.mousePosition))
                            Box(line, sel ? Light : Raised, 4);
                        var joint = new Vector2(line.x + 11 + dx, line.center.y);
                        if (dx > 0)
                            Line(joint - Vector2.right * 7, joint, 1, Muted);
                        Disc(joint, 3, sel ? Dark : j.dynamic ? Light : Muted);
                        Label(R(43 + dx, 200 + n * 26, 266 - dx, 26), j.label, 14, sel ? Dark : Light, sel);
                        if (j.dynamic)
                            Label(R(307, 200 + n * 26, 47, 26), RigText.Get("RIGLAB_DYN"), 12, sel ? Dark : Light, false, TextAnchor.MiddleRight);
                        if (GUI.Button(line, GUIContent.none, GUIStyle.none))
                            SelectJoint(id);
                    }
                    if (visible.Count == 0)
                        Label(R(34, 232, 334, 60), RigText.Get("RIGLAB_SELECT_A_JOINT_TO_MARK_A_DYNAMIC_CHAIN"), 14, Muted);
                    if (visible.Count > Rows)
                    {
                        float pos = first / (float)(visible.Count - Rows);
                        Box(R(367, 202, 4, 125), Raised, 2);
                        Box(R(367, 202 + pos * 99, 4, 26), Light, 2);
                        Down(R(357, 211, 21, 105), Drag.Scroll);
                    }
                    Label(R(20, 339, 225, 32), rig.Current.label, 15, Light, true);
                    if (Button(R(240, 342, 138, 29), rig.Current.dynamic ? RigText.Get("RIGLAB_CLEAR_CHAIN") : RigText.Get("RIGLAB_MAKE_DYNAMIC"), rig.Current.dynamic))
                    {
                        PauseForEdit();
                        rig.SetDynamicChains(i => i == rig.Selected, !rig.Current.dynamic);
                        RefreshList();
                    }
                    for (int i = 0; i < 3; i++)
                    {
                        float v = rig.Current.offset[i];
                        float y = 377 + 28 * i;
                        Label(R(22, y, 24, 27), "XYZ"[i].ToString(), 15, Axis[i], true);
                        Track(R(52, y, 256, 27), Drag.X + i, .5f + v / 360, Axis[i], true);
                        Label(R(319, y, 55, 27), v.ToString("0") + "°", 14, Light, false, TextAnchor.MiddleRight);
                    }
                    if (Button(R(18, 469, 72, 31), RigText.Get("RIGLAB_UNDO")))
                        StepHistory(false);
                    if (Button(R(97, 469, 72, 31), RigText.Get("RIGLAB_REDO")))
                        StepHistory(true);
                    if (Button(R(176, 469, 96, 31), RigText.Get("RIGLAB_RESET_JOINT")))
                    {
                        PauseForEdit();
                        rig.Current.offset = Vector3.zero;
                        rig.ResetMotion();
                    }
                    if (Button(R(279, 469, 99, 31), RigText.Get("RIGLAB_RESET_ALL")))
                    {
                        PauseForEdit();
                        rig.ResetAll();
                    }
                    Box(R(18, 514, 360, 1), Raised);
                    Label(R(18, 523, 102, 34), RigText.Get("RIGLAB_DYNAMICS"), 16, Light, true);
                    if (Button(R(126, 524, 96, 31), rig.WindOn ? RigText.Get("RIGLAB_WIND_ON") : RigText.Get("RIGLAB_WIND_OFF"), rig.WindOn))
                    {
                        PauseForEdit();
                        rig.WindOn = !rig.WindOn;
                        rig.ResetMotion();
                    }
                    if (Button(R(230, 524, 148, 31), rig.Collision ? RigText.Get("RIGLAB_COLLISION_ON") : RigText.Get("RIGLAB_COLLISION_OFF"), rig.Collision))
                    {
                        PauseForEdit();
                        rig.Collision = !rig.Collision;
                        rig.ResetMotion();
                    }
                    Globe(R(22, 569, 114, 114));
                    Label(R(148, 565, 100, 26), RigText.Get("RIGLAB_STRENGTH"), 14, Light);
                    Label(R(304, 565, 71, 26), Mathf.RoundToInt(rig.Wind * 100) + "%", 14, Light, true, TextAnchor.MiddleRight);
                    Track(R(152, 592, 218, 23), Drag.Strength, rig.Wind, Light);
                    Label(R(148, 623, 107, 26), RigText.Get("RIGLAB_STIFFNESS"), 14, Light);
                    Label(R(304, 623, 71, 26), Mathf.RoundToInt(rig.Stiffness * 100) + "%", 14, Muted, false, TextAnchor.MiddleRight);
                    Track(R(152, 649, 218, 23), Drag.Spring, rig.Stiffness, Muted);
                    Label(R(18, 687, 123, 28), RigText.Get("RIGLAB_DRAG_TO_AIM"), 13, Muted, false, TextAnchor.MiddleCenter);
                    if (Button(R(149, 684, 70, 30), RigText.Get("RIGLAB_FLIP")))
                    {
                        ReverseWind();
                    }
                    if (Button(R(227, 684, 151, 30), RigText.Get("RIGLAB_AUTO_DETECT")))
                    {
                        AutoDetectChains();
                        RefreshList();
                    }
                    Box(R(18, 728, 360, 1), Raised);
                    if (Button(R(18, 742, 84, 32), RigText.Get("RIGLAB_FRAME_F")))
                        FaceView();
                    if (Button(R(110, 742, 84, 32), RigText.Get("RIGLAB_SAVE_POSE")))
                        Preset(true);
                    if (Button(R(202, 742, 84, 32), RigText.Get("RIGLAB_LOAD_POSE")))
                        Preset(false);
                    if (Button(R(294, 742, 84, 32), rig.Running ? RigText.Get("RIGLAB_PAUSE") : rig.Duration > 0 ? RigText.Get("RIGLAB_PLAY_ANIMATION") : RigText.Get("RIGLAB_NO_CLIP"), rig.Running))
                    {
                        rig.Playback.ToggleRigPlayback();
                    }
                    Label(R(18, 778, 362, 28), (rig.Running ? RigText.Get("RIGLAB_PAUSE_THE_ANIMATION_TO_EDIT") : (rig.HasMetadata ? RigText.Get("RIGLAB_VRM_SPRINGS") : RigText.Get("RIGLAB_AUTO_DETECTED")) + RigText.Get("RIGLAB_COLLIDERS") + rig.ColliderCount + "   /   " + (Eye.transform.InverseTransformDirection(rig.Direction).z > 0 ? RigText.Get("RIGLAB_WIND_IN") : RigText.Get("RIGLAB_WIND_OUT"))), 12, Muted, false, TextAnchor.MiddleCenter);
                    var help = new Rect((window.x - 482) / 2, Screen.height / Scale - 57, 482, 37);
                    if (help.x > 0)
                    {
                        Box(help, Dark, 10);
                        Label(help, RigText.Get("RIGLAB_DRAG_RING_RIGHT_ORBIT_MIDDLE_PAN_WHEEL_ZOOM"), 14, Light, false, TextAnchor.MiddleCenter);
                    }
                }
                if (busy || Time.unscaledTime < noticeUntil)
                {
                    var toast = new Rect(18, 18, Mathf.Min(430, window.x - 36), 40);
                    Box(toast, Dark, 9);
                    Label(new Rect(toast.x + 14, toast.y, toast.width - 28, 40), status, 14, Light);
                }
            }
            finally { GUI.matrix = original; GUI.depth = depth; }
        }
    }
}
