using UnityEngine;

namespace TiltBrush
{
    public static partial class ApiMethods
    {
        public static TrTransform GetWidgetTransform(GrabWidget widget) =>
            App.Scene.MainCanvas.Pose.inverse * widget.Canvas.Pose * widget.LocalTransform;

        public static void SetWidgetTransform(GrabWidget widget, TrTransform transform)
        {
            var local = widget.Canvas.Pose.inverse * App.Scene.MainCanvas.Pose * transform;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                new MoveWidgetCommand(widget, local, widget.CustomDimension, true));
        }

        public static void MoveWidgetToLayer(GrabWidget widget, CanvasScript target)
        {
            if (widget.Canvas == target) return;
            var group = widget.SymmetryPeerGroup;
            if (group == null) { MoveWidgetWithoutHistory(widget, target); return; }
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(CreateWidgetGroupMove(group, target));
        }

        private static MoveSymmetryGroupsToLayerCommand CreateWidgetGroupMove(
            SymmetryWidgetGroup group, CanvasScript target)
        {
            SymmetryMirrors.EndSelectionOwnedBy(group.Mirror);
            return new MoveSymmetryGroupsToLayerCommand(System.Array.Empty<SymmetryStrokeGroup>(), target,
                widgetGroups: new[] { group });
        }

        internal static void MoveWidgetWithoutHistory(GrabWidget widget, CanvasScript target)
        {
            if (widget.Canvas == target) return;
            if (widget is CameraPathWidget path && path.Path.belongsToAnimation)
                throw new MoonSharp.Interpreter.ScriptRuntimeException("An animation path belongs to its hold.");
            // Group:Add also uses this path. Keep linked copies on their mirror's
            // drawing, as we do when adding a linked stroke to a group.
            var group = widget.SymmetryPeerGroup;
            if (group != null && group.Mirror.Canvas != target)
            {
                var move = CreateWidgetGroupMove(group, target);
                move.Redo();
                move.ForgetDrawingHistory();
            }
            if (widget.Canvas != target) widget.SetCanvas(target);
            if (widget is not CameraPathWidget)
                App.Scene.animationUI_manager?.CommitUnrecordedDrawingEdit(target);
            SketchMemoryScript.m_Instance.MarkUnrecordedChange();
        }

        internal static void SetWidgetGroup(GrabWidget widget, SketchGroupTag group)
        {
            if (widget.Group == group) return;
            widget.Group = group;
            SketchMemoryScript.m_Instance.MarkUnrecordedChange();
        }
    }
}
