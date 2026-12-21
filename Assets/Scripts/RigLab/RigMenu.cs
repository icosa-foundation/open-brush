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
        void OnRigChanged()
        {
            revision++;
            EndDrag();
            undo.Clear();
            redo.Clear();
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
                    if (Button(launch, RigText.Pick("        Rig   ·   F8", "        骨骼   ·   F8"), true))
                        Toggle();
                    GUI.color = Dark;
                    GUI.DrawTexture(new Rect(launch.x + 12, launch.y + 6, 26, 26), MakeIcon());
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
                GUI.DrawTexture(R(20, 19, 28, 28), MakeIcon());
                Label(R(61, 11, 155, 42), RigText.Pick("Rig Lab", "骨骼工作室"), 20, Light, true);
#if !(UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
                if (importFiles != null)
                {
                    DrawImportFiles(window);
                    return;
                }
#endif
                if(Button(R(188,16,127,32),RigText.Pick("Pose library","姿势库"),bookOpen)) { bookOpen=!bookOpen; if(bookOpen)OpenBook(); }
                if (Button(R(325, 16, 53, 32), "F8  ×"))
                {
                    Toggle();
                    return;
                }
                if (Button(R(18, 63, 132, 36), RigText.Pick("+ Import", "＋ 导入模型"), false, true))
                    PickFile();
                if (Button(R(158, 63, 106, 36), RigText.Pick("Avatar", "人形示例")))
                    StartLoad(Demo(true));
                if (Button(R(272, 63, 106, 36), RigText.Pick("Fox", "狐狸示例")))
                    StartLoad(Demo(false));
                if (rig == null)
                {
                    Label(R(20, 111, 355, 34), RigText.Pick("Open a skinned GLB or VRM", "打开带蒙皮的 GLB 或 VRM"), 16, Light, true);
                    Label(R(20, 145, 358, 26), RigText.Pick("Or add a glTF from the library and press F8.", "也可从素材库导入 glTF，再按 F8 选择模型。"), 14, Muted);
                    if (Button(R(18, 184, 360, 34), RigText.Pick("Find rigs in the scene", "查找场景中的骨骼模型")))
                    {
                        Cycle(1);
                        if (rig == null)
                            Notice(RigText.Pick("No skinned models in the scene", "场景里还没有带蒙皮的模型"));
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
                    Label(R(55, 110, 284, 32), Path.GetFileNameWithoutExtension(rig.file), 16, Light, true, TextAnchor.MiddleCenter);
                    if(bookOpen) {
                        DrawBook(window);
                        if(busy||Time.unscaledTime<noticeUntil){
                            var toastBook=new Rect(18,18,Mathf.Min(480,window.x-36),40);
                            Box(toastBook,Dark,9);
                            Label(new Rect(toastBook.x+14,toastBook.y,toastBook.width-28,40),status,14,Light);
                        }
                        return;
                    }
                    Box(R(18, 152, 360, 1), Raised);
                    Label(R(19, 160, 132, 30), RigText.Pick("Bones  /  ", "骨架  /  ") + rig.joints.Count, 15, Light, true);
                    if (Button(R(151, 160, 116, 29), onlyDynamic ? RigText.Pick("All bones", "全部骨骼") : RigText.Pick("Dynamic  ", "动态骨  ") + dynCount, onlyDynamic))
                    {
                        onlyDynamic = !onlyDynamic;
                        first = 0;
                        RefreshList();
                    }
                    if (Button(R(275, 160, 103, 29), showBones ? RigText.Pick("Hide rig", "隐藏骨架") : RigText.Pick("Show rig", "显示骨架"), showBones))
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
                            Label(R(307, 200 + n * 26, 47, 26), RigText.Pick("Dyn", "动态"), 12, sel ? Dark : Light, false, TextAnchor.MiddleRight);
                        if (GUI.Button(line, GUIContent.none, GUIStyle.none))
                            SelectJoint(id);
                    }
                    if (visible.Count == 0)
                        Label(R(34, 232, 334, 60), RigText.Pick("Select a joint to mark a dynamic chain.", "未检测到动态骨，可选中关节后手动指定。"), 14, Muted);
                    if (visible.Count > Rows)
                    {
                        float pos = first / (float)(visible.Count - Rows);
                        Box(R(367, 202, 4, 125), Raised, 2);
                        Box(R(367, 202 + pos * 99, 4, 26), Light, 2);
                        Down(R(357, 211, 21, 105), Drag.Scroll);
                    }
                    Label(R(20, 339, 225, 32), rig.Current.label, 15, Light, true);
                    if (Button(R(240, 342, 138, 29), rig.Current.dynamic ? RigText.Pick("Clear chain", "取消这条动态链") : RigText.Pick("Make dynamic", "设为动态链"), rig.Current.dynamic))
                    {
                        Remember();
                        rig.Chain(rig.Selected, !rig.Current.dynamic);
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
                    if (Button(R(18, 469, 72, 31), RigText.Pick("Undo", "撤销")))
                        Restore(false);
                    if (Button(R(97, 469, 72, 31), RigText.Pick("Redo", "重做")))
                        Restore(true);
                    if (Button(R(176, 469, 96, 31), RigText.Pick("Reset joint", "复位关节")))
                    {
                        Remember();
                        rig.Current.offset = Vector3.zero;
                        rig.ResetMotion();
                    }
                    if (Button(R(279, 469, 99, 31), RigText.Pick("Reset all", "复位全身")))
                    {
                        Remember();
                        rig.ResetAll();
                    }
                    Box(R(18, 514, 360, 1), Raised);
                    Label(R(18, 523, 102, 34), RigText.Pick("Dynamics", "动态骨骼"), 16, Light, true);
                    if (Button(R(126, 524, 96, 31), rig.WindOn ? RigText.Pick("Wind on", "风力  开") : RigText.Pick("Wind off", "风力  关"), rig.WindOn))
                    {
                        Remember();
                        rig.WindOn = !rig.WindOn;
                        rig.ResetMotion();
                    }
                    if (Button(R(230, 524, 148, 31), rig.Collision ? RigText.Pick("Collision on", "碰撞  开 · 防穿模") : RigText.Pick("Collision off", "碰撞  关 · 可穿模"), rig.Collision))
                    {
                        Remember();
                        rig.Collision = !rig.Collision;
                        rig.ResetMotion();
                    }
                    Globe(R(22, 569, 114, 114));
                    Label(R(148, 565, 100, 26), RigText.Pick("Strength", "风力"), 14, Light);
                    Label(R(304, 565, 71, 26), Mathf.RoundToInt(rig.Wind * 100) + "%", 14, Light, true, TextAnchor.MiddleRight);
                    Track(R(152, 592, 218, 23), Drag.Strength, rig.Wind, Light);
                    Label(R(148, 623, 107, 26), RigText.Pick("Stiffness", "回弹强度"), 14, Light);
                    Label(R(304, 623, 71, 26), Mathf.RoundToInt(rig.Stiffness * 100) + "%", 14, Muted, false, TextAnchor.MiddleRight);
                    Track(R(152, 649, 218, 23), Drag.Spring, rig.Stiffness, Muted);
                    Label(R(18, 687, 123, 28), RigText.Pick("Drag to aim", "拖球调风向"), 13, Muted, false, TextAnchor.MiddleCenter);
                    if (Button(R(149, 684, 70, 30), RigText.Pick("Flip", "反向")))
                    {
                        Remember();
                        rig.Direction = -rig.Direction;
                    }
                    if (Button(R(227, 684, 151, 30), RigText.Pick("Auto-detect", "恢复自动识别")))
                    {
                        Remember();
                        foreach (var j in rig.joints)
                            j.dynamic = j.auto;
                        rig.ResetMotion();
                        RefreshList();
                    }
                    Box(R(18, 728, 360, 1), Raised);
                    if (Button(R(18, 742, 84, 32), RigText.Pick("Frame F", "居中  F")))
                        FaceView();
                    if (Button(R(110, 742, 84, 32), RigText.Pick("Save pose", "存姿态")))
                        Preset(true);
                    if (Button(R(202, 742, 84, 32), RigText.Pick("Load pose", "读姿态")))
                        Preset(false);
                    if (Button(R(294, 742, 84, 32), rig.Running ? RigText.Pick("Pause", "暂停") : rig.Duration>0 ? RigText.Pick("Play", "播动画") : RigText.Pick("No clip", "无动画"), rig.Running))
                    {
                        rig.TogglePlayback();
                    }
                    Label(R(18, 778, 362, 28), (rig.Running ? RigText.Pick("Pause the animation to edit", "动画播放中 · 暂停后编辑") : (rig.HasMetadata ? RigText.Pick("VRM springs", "VRM 弹簧骨") : RigText.Pick("Auto-detected", "骨名与层级识别")) + RigText.Pick("   /   Colliders ", "   /   碰撞体 ") + rig.ColliderCount + "   /   " + (Eye.transform.InverseTransformDirection(rig.Direction).z > 0 ? RigText.Pick("Wind in", "风向屏内") : RigText.Pick("Wind out", "风向屏外"))), 12, Muted, false, TextAnchor.MiddleCenter);
                    var help = new Rect((window.x - 482) / 2, Screen.height / Scale - 57, 482, 37);
                    if (help.x > 0)
                    {
                        Box(help, Dark, 10);
                        Label(help, RigText.Pick("Drag ring  ·  Right orbit  ·  Middle pan  ·  Wheel zoom", "点关节  ·  拖色环旋转  ·  右键转模型  ·  中键平移  ·  滚轮缩放"), 14, Light, false, TextAnchor.MiddleCenter);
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
