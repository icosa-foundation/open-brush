using UnityEngine;
using static TiltBrush.TransformHandles;
using Controller = TiltBrush.InputManager.ControllerName;

namespace TiltBrush
{
    // Owns the transient pivot for a single focus. Changing focus or changing the
    // selection resets it. No edits to model origins, layer poses or saved geometry.
    internal sealed class WidgetTransformHandles
    {
        private readonly TransformHandles m_Drag = new TransformHandles();
        private TransformHandleDisplay m_Display;
        private GrabWidget m_Target;
        private Vector3? m_LocalPivot;
        private Handle m_Brush;
        private Handle m_Wand;
        private TrTransform m_Start;
        private Quaternion m_HandleFrame;
        private float m_InitialExtent;
        private Vector3 m_StartExtents;
        private Vector3 m_PivotToCenter;
        private Vector3 m_RingNormal;
        private float m_StartSize;

        private static Vector3 RingNormal(GrabWidget widget, Vector3 pivot)
        {
            if (!widget.AllowTwoHandGrab || widget.GetSignedWidgetSize() == 0 ||
                widget is ModelWidget model && model.HasVoxRegionSelection ||
                widget is SelectionWidget selection && selection.HasVoxRegionSelection)
            {
                return Vector3.zero;
            }
            Vector2 range = widget.GetWidgetSizeRange();
            if (range.y <= range.x) { return Vector3.zero; }
            return ViewNormal(pivot);
        }
        private GrabWidget.Axis m_ResizeAxis;
        private Controller m_Controller;
        private bool m_Subscribed;

        public bool EditingPivot { get; private set; }
        public bool TriggerReserved { get; private set; }

        public void ReserveTrigger()
        {
            if (!InputManager.Brush.IsTrackedObjectValid || !Eligible(m_Target) ||
                (InputManager.Wand.IsTrackedObjectValid && InputManager.Wand.GetControllerGrip())) { return; }
            var point = Point(Controller.Brush);
            var orientation = m_Target.HandleOrientation_GS;
            var hit = PickHandle(point, Pivot, orientation, ScaleMask(), m_RingNormal);
            if (hit == Handle.None) { return; }
            if (!InputManager.Brush.GetControllerGrip())
            {
                if (hit > Handle.PlaneXY) { return; }
                EditingPivot = true;
                m_Drag.Begin(hit, point, Pivot, orientation);
            }
            TriggerReserved = true;
            SketchSurfacePanel.m_Instance.ActiveTool.EatInput();
        }

        public bool Constrained => !EditingPivot && m_Drag.Active > Handle.Center;

        private static Vector3 Point(Controller hand) =>
            InputManager.m_Instance.GetControllerAttachPointPosition(hand);

        private Vector3 Pivot => m_LocalPivot.HasValue
            ? m_Target.GrabTransform_GS.TransformPoint(m_LocalPivot.Value) : m_Target.HandleCenter;

        private void ResetSelectionPivot()
        {
            if (m_Target is SelectionWidget && m_Drag.Active == Handle.None) { m_LocalPivot = null; }
        }

        public void Dispose()
        {
            if (m_Subscribed && App.Instance != null && App.Switchboard != null)
            {
                App.Switchboard.SelectionChanged -= ResetSelectionPivot;
            }
            m_Display?.Dispose();
        }

        public void Clear(bool keepFocus = false)
        {
            if (EditingPivot) { End(); }
            TriggerReserved = false;
            m_Brush = m_Wand = Handle.None;
            if (!keepFocus)
            {
                m_Target = null;
                m_LocalPivot = null;
            }
        }

        private static bool Eligible(GrabWidget widget) =>
            widget != null && widget.isActiveAndEnabled && !widget.Pinned &&
            // Panel and camera-path grips act on UI or an individual knot, not a scene pose.
            !(widget is PanelWidget || widget is CameraPathWidget || widget is CameraPathPreviewWidget) &&
            SketchControlsScript.m_Instance.CanGrabOnCurrentLayer(widget);

        private int ScaleMask()
        {
            if (m_Target.Group != SketchGroupTag.None) { return 0; }
            int mask = 0;
            for (int i = 0; i < 3; ++i)
            {
                if (m_Target.HandleScaleAxis(i, out float extent) != GrabWidget.Axis.Invalid && extent > 0)
                {
                    mask |= 1 << i;
                }
            }
            return mask;
        }

        // Keep a hovered widget in focus while crossing empty space to reach its handles.
        public void UpdateFocus(GrabWidget brush, GrabWidget wand, bool allowBrush, bool allowWand)
        {
            var selection = SelectionManager.m_Instance.TransformWidget;
            var next = selection != null ? selection : Eligible(brush) ? brush : Eligible(wand) ? wand : m_Target;
            if (EditingPivot || TriggerReserved) { next = m_Target; }
            if (!Eligible(next) || (next is SelectionWidget && next != selection))
            {
                Clear();
                return;
            }
            if (next != m_Target)
            {
                m_Target = next;
                m_LocalPivot = null;
            }
            if (!m_Subscribed)
            {
                App.Switchboard.SelectionChanged += ResetSelectionPivot;
                m_Subscribed = true;
            }

            int mask = ScaleMask();
            Quaternion orientation = next.HandleOrientation_GS;
            Vector3 pivot = Pivot;
            m_RingNormal = RingNormal(next, pivot);
            allowBrush &= InputManager.Brush.IsTrackedObjectValid;
            allowWand &= InputManager.Wand.IsTrackedObjectValid;
            m_Brush = allowBrush ? PickHandle(Point(Controller.Brush), pivot, orientation, mask, m_RingNormal) : Handle.None;
            m_Wand = allowWand ? PickHandle(Point(Controller.Wand), pivot, orientation, mask, m_RingNormal) : Handle.None;

            var input = InputManager.m_Instance;
            if (EditingPivot && (!allowBrush || !input.GetCommand(InputManager.SketchCommands.Activate))) { End(); }
            if (!input.GetCommand(InputManager.SketchCommands.Activate)) { TriggerReserved = false; }
            if (EditingPivot)
            {
                // The brush trigger is already holding the pivot. Only the wand
                // requests a temporary snap in addition to the configured grid.
                var start = TrTransform.TR(m_Drag.Pivot, orientation);
                var delta = m_Drag.ConstrainedDelta(Point(Controller.Brush), next, start,
                    InputManager.Wand.IsTrackedObjectValid && InputManager.Wand.IsTrigger(), usePivot: true);
                pivot = m_Drag.Pivot + delta.translation;
                m_LocalPivot = next.GrabTransform_GS.InverseTransformPoint(pivot);
            }
            m_Display ??= new TransformHandleDisplay();
            m_Display.Draw(pivot, orientation, mask, EditingPivot ? m_Drag.Active : m_Brush,
                EditingPivot ? Handle.None : m_Wand, m_RingNormal, translationOnly: EditingPivot);
        }

        public GrabWidget Hit(Controller hand) =>
            (hand == Controller.Brush ? m_Brush : m_Wand) != Handle.None ? m_Target : null;

        public void Begin(Controller hand, GrabWidget grabbed, TrTransform start)
        {
            Handle hit = hand == Controller.Brush ? m_Brush : m_Wand;
            if (hit <= Handle.Center || m_Target == null ||
                (grabbed != m_Target && !(grabbed is SelectionWidget))) { return; }

            // An ordinary group grab promotes the hovered member to a temporary selection.
            m_Controller = hand;
            m_Start = start;
            var orientation = m_Target.HandleOrientation_GS;
            m_HandleFrame = Quaternion.Inverse(start.rotation) * orientation;
            m_Drag.Begin(hit, Point(hand), Pivot, orientation);
            m_Drag.SetSnapReference(App.Scene.Pose.rotation);
            grabbed.ConstrainedHandleActive = true;
            if (hit == Handle.Uniform)
            {
                m_StartSize = grabbed.GetSignedWidgetSize();
            }
            else if (IsAxisScale(hit))
            {
                m_ResizeAxis = grabbed.HandleScaleAxis(Index(hit), out m_InitialExtent);
                if (m_LocalPivot.HasValue)
                {
                    m_PivotToCenter = Quaternion.Inverse(orientation) * (grabbed.HandleCenter - m_Drag.Pivot);
                    m_StartExtents = HandleExtents(grabbed);
                }
                (grabbed as EditableModelWidget)?.SetHandleResizeGesture(m_ResizeAxis);
            }
        }

        private static Vector3 HandleExtents(GrabWidget widget)
        {
            var extents = Vector3.zero;
            for (int i = 0; i < 3; i++)
                if (widget.HandleScaleAxis(i, out float size) != GrabWidget.Axis.Invalid) extents[i] = size;
            return extents;
        }

        private void AnchorResize(GrabWidget widget)
        {
            // Read back the actual dimensions. A radius handle can change multiple
            // axes, and a stencil can clamp the requested size.
            var extents = HandleExtents(widget);
            var offset = m_PivotToCenter;
            for (int i = 0; i < 3; i++)
                if (m_StartExtents[i] > Mathf.Epsilon && extents[i] > Mathf.Epsilon)
                    offset[i] *= extents[i] / m_StartExtents[i];

            var center = m_Drag.Pivot + m_Start.rotation * m_HandleFrame * offset;
            var correction = center - widget.HandleCenter;
            if (correction != Vector3.zero)
            {
                var pose = widget.GetGrabbedTrTransform();
                pose.translation += correction;
                widget.RecordAndSetPosRot(pose);
            }
            // Non-uniform dimensions are stored separately from the widget transform.
            m_LocalPivot = widget.GrabTransform_GS.InverseTransformPoint(m_Drag.Pivot);
        }

        public void Drag(GrabWidget grabbed)
        {
            Vector3 point = Point(m_Controller);
            var active = m_Drag.Active;
            Vector3 pivot = m_Drag.Pivot;
            bool snap = (InputManager.Brush.IsTrackedObjectValid && InputManager.Brush.IsTrigger()) ||
                (InputManager.Wand.IsTrackedObjectValid && InputManager.Wand.IsTrigger());
            if (active == Handle.Uniform)
            {
                // Measure in the original view plane, so moving the head or hand in
                // depth cannot change size. Preserve reflected selections and size limits.
                Vector2 limits = grabbed.GetWidgetSizeRange();
                float ratio = ScaleRatio(m_Drag.UniformRatio(point, m_RingNormal), snap);
                float size = Mathf.Clamp(Mathf.Abs(m_StartSize) * ratio, limits.x, limits.y);
                if (!Mathf.Approximately(size, Mathf.Abs(grabbed.GetSignedWidgetSize())))
                {
                    grabbed.RecordAndSetSize(Mathf.Sign(m_StartSize) * size);
                    var pose = m_Start;
                    float actual = grabbed.GetSignedWidgetSize() / m_StartSize;
                    pose.translation = pivot + (m_Start.translation - pivot) * actual;
                    grabbed.RecordAndSetPosRot(pose);
                }
            }
            else if (IsAxisScale(active))
            {
                var axis = grabbed.HandleScaleAxis(Index(active), out float extent);
                Vector2 limits = grabbed.GetAxisSizeRange();
                if (extent > Mathf.Epsilon && axis == m_ResizeAxis && axis != GrabWidget.Axis.Invalid)
                {
                    float desired = Mathf.Clamp(m_InitialExtent * ScaleRatio(m_Drag.Scale(point), snap), limits.x, limits.y);
                    if (!Mathf.Approximately(extent, desired))
                    {
                        grabbed.RecordAndApplyScaleToAxis(desired / extent, m_ResizeAxis);
                        if (m_LocalPivot.HasValue) AnchorResize(grabbed);
                    }
                }
            }
            else
            {
                var delta = m_Drag.ConstrainedDelta(point, grabbed, m_Start, snap);
                grabbed.RecordAndSetPosRot(delta * m_Start);
                pivot = delta * pivot;
            }
            m_Display.Draw(pivot, grabbed.GrabTransform_GS.rotation * m_HandleFrame, ScaleMask(),
                active, Handle.None, m_RingNormal);
        }

        public void End(GrabWidget grabbed = null)
        {
            if (grabbed != null && Constrained)
            {
                grabbed.ConstrainedHandleActive = false;
                if (IsAxisScale(m_Drag.Active))
                {
                    (grabbed as EditableModelWidget)?.SetHandleResizeGesture(null);
                }
            }
            TriggerReserved = false;
            m_Drag.End();
            EditingPivot = false;
        }
    }
}
