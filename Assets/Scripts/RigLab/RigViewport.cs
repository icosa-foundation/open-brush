// SPDX-License-Identifier: Apache-2.0
using System;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
namespace TiltBrush
{
    public sealed partial class RigLab
    {
        enum Drag
        {
            None, X, Y, Z, Strength, Spring, Sphere, Ring, Orbit, Pan, Scroll, Falloff
        }
        Drag drag;
        Vector2 last, dragStart;
        Vector3 dragAngles;
        int dragAxis;
        float azimuth, elevation;
        Rect control;
        bool showBones = true;
        bool DesktopBonesVisible => skinMenu ? BonesVisible : showBones;
        static readonly Color[] Axis = { Color.white, Hex(0xc8c8c8), Hex(0x969696) };
        Vector2 Pointer
        {
            get
            {
                var p = Mouse.current == null ? Vector2.zero : Mouse.current.position.ReadValue();
                return new Vector2(p.x, Screen.height - p.y) / Scale;
            }
        }
        ModelWidget draggedWidget;
        TrTransform dragStartTransform;

        static MoveWidgetCommand FinishMove(ModelWidget widget, TrTransform before, MoveWidgetCommand parent = null)
        {
            if (!widget || widget.LocalTransform == before) return parent;
            var after = widget.LocalTransform;
            // MoveWidgetCommand reads its starting transform from the widget.
            widget.LocalTransform = before;
            var command = new MoveWidgetCommand(widget, after, widget.CustomDimension, final: true, parent: parent);
            return parent ?? command;
        }

        static void RecordMove(MoveWidgetCommand command)
        {
            if (command != null) SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
        }

        void EndDrag()
        {
            RecordMove(FinishMove(draggedWidget, dragStartTransform));
            draggedWidget = null;
            bool wasDragging = drag != Drag.None;
            drag = Drag.None;
            if (wasDragging) CheckPoseEdits();
        }
        void BeginDrag(Drag action, Rect area)
        {
            if (action != Drag.Orbit && action != Drag.Pan && action != Drag.Scroll && action != Drag.Falloff)
                PauseForEdit();
            if (action == Drag.Orbit || action == Drag.Pan)
            {
                draggedWidget = rig.widget;
                dragStartTransform = draggedWidget.LocalTransform;
            }
            drag = action;
            control = area;
            dragStart = last = Pointer;
            dragAngles = rig.Current.offset;
            if (drag == Drag.Sphere)
            {
                var local = Eye.transform.InverseTransformDirection(rig.Direction);
                azimuth = Mathf.Atan2(local.x, -local.z);
                elevation = Mathf.Asin(Mathf.Clamp(local.y, -1, 1));
            }
        }
        void HandleInput()
        {
            if (importFiles != null)
            {
                if (Keyboard.current?.escapeKey.wasPressedThisFrame == true) importFiles = null;
                return;
            }
            var k = Keyboard.current;
            if (k != null)
            {
                if (k.escapeKey.wasPressedThisFrame)
                {
                    Toggle();
                    return;
                }
                if (k.ctrlKey.isPressed && k.zKey.wasPressedThisFrame)
                    StepHistory(k.shiftKey.isPressed);
                if (k.ctrlKey.isPressed && k.yKey.wasPressedThisFrame)
                    StepHistory(true);
                if (rig != null)
                {
                    if (k.fKey.wasPressedThisFrame)
                        FaceView();
                    if (k.bKey.wasPressedThisFrame)
                    {
                        if (skinMenu) SetBonesVisible(!BonesVisible);
                        else showBones = !showBones;
                    }
                }
            }
            var mouse = Mouse.current;
            if (rig == null || !rig.Live || mouse == null || busy)
                return;
            Vector2 p = Pointer;
            var cam = Eye;
            var w = rig.widget;
            bool over = Window.Contains(p);
            float wheel = mouse.scroll.ReadValue().y;
            if (wheel != 0)
            {
                if (over)
                    Scroll(wheel > 0 ? -2 : 2);
                else
                {
                    var before = w.LocalTransform;
                    var pivot = Pivot;
                    float size = w.GetSignedWidgetSize();
                    w.SetSignedWidgetSize(size * (wheel > 0 ? 1.1f : 1 / 1.1f));
                    CenterAt(pivot);
                    if (!draggedWidget) RecordMove(FinishMove(w, before));
                }
            }
            if (!over && drag == Drag.None)
            {
                if (mouse.rightButton.wasPressedThisFrame)
                    BeginDrag(Drag.Orbit, default);
                else if (mouse.middleButton.wasPressedThisFrame)
                    BeginDrag(Drag.Pan, default);
                else if (mouse.leftButton.wasPressedThisFrame && PickingStroke)
                    PickStroke(Eye.ScreenPointToRay(mouse.position.ReadValue()));
                else if (mouse.leftButton.wasPressedThisFrame && DesktopBonesVisible && !bookOpen)
                    PickBone(p);
            }
            if (drag == Drag.None)
                return;
            if (!(drag == Drag.Orbit ? mouse.rightButton : drag == Drag.Pan ? mouse.middleButton : mouse.leftButton).isPressed)
            {
                EndDrag();
                return;
            }
            var delta = p - last;
            var total = p - dragStart;
            float f = Mathf.Clamp01((p.x - control.x) / Mathf.Max(control.width, 1));
            switch (drag)
            {
                case Drag.X:
                case Drag.Y:
                case Drag.Z:
                    rig.Current.offset[(int)drag - 1] = Mathf.Round((f - .5f) * 360);
                    break;
                case Drag.Falloff:
                    BoneFalloff = f;
                    break;
                case Drag.Strength:
                    rig.Wind = f;
                    break;
                case Drag.Spring:
                    rig.Stiffness = f;
                    break;
                case Drag.Scroll:
                    SetScroll((p.y - control.y) / control.height);
                    break;
                case Drag.Sphere:
                    float a = azimuth + total.x * .025f;
                    float e = Mathf.Clamp(elevation - total.y * .025f, -1.568f, 1.568f);
                    rig.Direction = cam.transform.TransformDirection(new Vector3(Mathf.Sin(a) * Mathf.Cos(e), Mathf.Sin(e), -Mathf.Cos(a) * Mathf.Cos(e)));
                    break;
                case Drag.Ring:
                    Vector2 center = ProjectPoint(rig.Current.bone.position);
                    float sign = Vector3.Dot(AxisDir(dragAxis), cam.transform.forward) > 0 ? -1 : 1;
                    float change = Mathf.Abs(Vector3.Dot(AxisDir(dragAxis), cam.transform.forward)) < .18f
                        ? (total.x - total.y) * .7f : Vector2.SignedAngle(dragStart - center, p - center) * sign;
                    if (k != null && k.shiftKey.isPressed)
                        change = Mathf.Round(change / 5) * 5;
                    var q = Quaternion.Euler(dragAngles) * Quaternion.AngleAxis(change, Vector3.right * (dragAxis == 0 ? 1 : 0) + Vector3.up * (dragAxis == 1 ? 1 : 0) + Vector3.forward * (dragAxis == 2 ? 1 : 0));
                    var angles = q.eulerAngles;
                    for (int i = 0; i < 3; i++)
                        angles[i] = Mathf.DeltaAngle(0, angles[i]);
                    rig.Current.offset = angles;
                    break;
                case Drag.Orbit:
                    Vector3 pivot = Pivot;
                    w.transform.rotation = Quaternion.AngleAxis(-delta.x * .55f, cam.transform.up) * Quaternion.AngleAxis(-delta.y * .55f, cam.transform.right) * w.transform.rotation;
                    CenterAt(pivot);
                    break;
                case Drag.Pan:
                    float units = 2 * cam.WorldToScreenPoint(Pivot).z * Mathf.Tan(cam.fieldOfView * Mathf.Deg2Rad * .5f) * Scale / Screen.height;
                    w.transform.position += (cam.transform.right * delta.x - cam.transform.up * delta.y) * units;
                    break;
            }
            last = p;
        }
        Vector2 ProjectPoint(Vector3 p)
        {
            var s = Eye.WorldToScreenPoint(p);
            return s.z < Eye.nearClipPlane ? new Vector2(-10000, -10000) : new Vector2(s.x, Screen.height - s.y) / Scale;
        }
        Vector3 AxisDir(int n)
        {
            var j = rig.Current;
            return j.ParentFrame * j.Pose * (n == 0 ? Vector3.right : n == 1 ? Vector3.up : Vector3.forward);
        }
        void PickBone(Vector2 p)
        {
            float min = 11;
            int id = -1;
            for (int i = 0; i < rig.joints.Count; i++)
            {
                var j = rig.joints[i];
                float d = Vector2.Distance(p, ProjectPoint(j.bone.position));
                if (d < min)
                {
                    min = d;
                    id = i;
                }
            }
            if (id >= 0)
            {
                SelectJoint(id);
                return;
            }
            int axis = Rings(p, false);
            if (axis >= 0)
            {
                dragAxis = axis;
                BeginDrag(Drag.Ring, default);
                return;
            }
            min = 6;
            for (int i = 0; i < rig.joints.Count; i++)
            {
                var j = rig.joints[i];
                if (j.parent < 0 || j.skirt != rig.joints[j.parent].skirt)
                    continue;
                float d = Segment(p, ProjectPoint(j.bone.position), ProjectPoint(rig.joints[j.parent].bone.position));
                if (d < min)
                {
                    min = d;
                    id = j.parent;
                }
            }
            if (id >= 0)
                SelectJoint(id);
        }
        int Rings(Vector2 p, bool draw)
        {
            var origin = rig.Current.bone.position;
            var center = ProjectPoint(origin);
            if (center.x < -100)
                return -1;
            var eye = Eye;
            float units = 2 * eye.WorldToScreenPoint(origin).z * Mathf.Tan(eye.fieldOfView * Mathf.Deg2Rad * .5f) * Scale / Screen.height;
            float min = 7;
            int hovered = -1;
            for (int i = 0; i < 3; i++)
            {
                var u = AxisDir((i + 1) % 3);
                var v = AxisDir((i + 2) % 3);
                float radius = (46 + i * 5) * units;
                var a = ProjectPoint(origin + radius * u);
                for (int n = 1; n <= 48; n++)
                {
                    float rad = n * Mathf.PI / 24;
                    var d = Mathf.Cos(rad) * u + Mathf.Sin(rad) * v;
                    var b = ProjectPoint(origin + radius * d);
                    float dist = Segment(p, a, b);
                    if (dist < min)
                    {
                        min = dist;
                        hovered = i;
                    }
                    if (draw)
                    {
                        var c = Axis[i];
                        c.a = Vector3.Dot(d, eye.transform.forward) > .04f ? .48f : 1;
                        Line(a, b, drag == Drag.Ring && dragAxis == i ? 3 : 2, c);
                    }
                    a = b;
                }
            }
            return hovered;
        }
        void DrawBones()
        {
            if (Event.current.type != EventType.Repaint || !DesktopBonesVisible || !rig.Live)
                return;
            foreach (var j in rig.joints)
            {
                if (!j.bone)
                    continue;
                var p = ProjectPoint(j.bone.position);
                if (p.x < 0 || p.x > Screen.width / Scale || p.y < 0 || p.y > Screen.height / Scale)
                    continue;
                bool sel = j == rig.Current;
                var c = sel ? Light : j.dynamic ? Muted : Hex(0xededed);
                if (j.parent >= 0 && j.skirt == rig.joints[j.parent].skirt)
                {
                    var a = ProjectPoint(rig.joints[j.parent].bone.position);
                    if (a.x > -5000)
                    {
                        Line(a, p, 3.6f, new Color(0, 0, 0, .9f));
                        Line(a, p, 1.6f, c);
                    }
                }
                Disc(p, 3.9f, Dark);
                Disc(p, 2.6f, c);
            }
            Rings(Pointer, true);
            var focus = ProjectPoint(rig.Current.bone.position);
            Disc(focus, 10, Dark);
            Disc(focus, 8, Light);
            Disc(focus, 6, Dark);
            Disc(focus, 3, Light);
        }
    }
}
