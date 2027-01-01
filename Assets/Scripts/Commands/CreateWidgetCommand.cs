// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using UnityEngine;

namespace TiltBrush
{
    public class CreateWidgetCommand : BaseCommand
    {
        private GrabWidget m_Widget;
        private float m_SpawnAggression = 0.8f;
        private int m_TiltMeterCost;
        private bool m_TiltMeterCostUndone;
        private GrabWidget m_Prefab;
        private CameraPathMetadata m_PathData;
        // The position the model spawns from
        private TrTransform m_SpawnXf;
        // Location where the model is grabbable by the brush controller
        private TrTransform m_EndXf;
        private Quaternion? m_DesiredEndForward;
        private bool m_ForceTransform;
        private float m_SnapGridSize;
        private float m_SnapAngle;
        private CanvasScript m_Canvas;
        private VoxelTool m_VoxelTool;
        private ModelWidget m_PreviousVoxelTarget;
        private bool m_PreviousCreatingNewModel;

        // Creates a new widget by instantiating the prefab and setting its transform.
        // spawnXf is in world space.
        public CreateWidgetCommand(
            GrabWidget widgetPrefab,
            TrTransform spawnXf,
            Quaternion? desiredEndForward = null,
            bool forceTransform = false,
            float snapGrid = 0,
            float snapAngle = 0,
            BaseCommand parent = null)
            : base(parent)
        {
            Transform controller = InputManager.m_Instance.GetController(
                InputManager.ControllerName.Brush).transform;
            m_Canvas = App.ActiveCanvas;
            m_SpawnXf = spawnXf;
            m_EndXf = forceTransform ? m_SpawnXf : TrTransform.TRS(
                Vector3.Lerp(m_SpawnXf.translation, controller.position, m_SpawnAggression),
                controller.rotation,
                m_SpawnXf.scale);
            m_Prefab = widgetPrefab;
            if (widgetPrefab is not CameraPathWidget) CaptureDrawingDestination(m_Canvas);
            m_DesiredEndForward = desiredEndForward;
            m_ForceTransform = forceTransform;
            m_SnapGridSize = snapGrid;
            m_SnapAngle = snapAngle;
        }

        internal CreateWidgetCommand(BaseCommand parent, (int, int) animationPathLocation)
            : this(WidgetManager.m_Instance.CameraPathWidgetPrefab, TrTransform.identity, parent: parent)
        {
            m_AnimationPathLocation = animationPathLocation;
        }

        // Scripted paths already have world-space knots. Reuse the normal widget
        // history without running a controller-relative spawn animation.
        internal CreateWidgetCommand(CameraPathMetadata pathData, CanvasScript canvas,
            BaseCommand parent = null, (int, int)? animationPathLocation = null) : base(parent)
        {
            // The snapshot describes the source path. Only attach the new widget
            // at the explicit destination, never at the serialized source hold.
            pathData.belongsAnimation = false;
            pathData.timelineLoc = default;
            m_AnimationPathLocation = animationPathLocation;
            m_PathData = pathData;
            m_Canvas = canvas;
        }

        public GrabWidget Widget { get { return m_Widget; } }

        public override bool NeedsSave { get { return true; } }

        // Model buttons assign and show their model after the initial command execution.
        // Record targeting here once that initialization is complete.
        internal void ActivateVoxelTarget()
        {
            if (!(m_Widget is ModelWidget widget) || !widget.IsExternalVox) return;
            var tool = SketchSurfacePanel.m_Instance?.GetToolOfType(BaseTool.ToolType.VoxelTool) as VoxelTool;
            if (tool == null) return;
            m_VoxelTool = tool;
            m_PreviousVoxelTarget = tool.CurrentTargetWidget;
            m_PreviousCreatingNewModel = tool.CreatingNewModel;
            tool.SetTargetWidget(widget);
        }

        private (int, int)? m_AnimationPathLocation;

        protected override void OnUndo()
        {
            if (m_VoxelTool != null)
                m_VoxelTool.RestoreTargetWidget(m_PreviousVoxelTarget, m_PreviousCreatingNewModel);
            if (m_Widget is CameraPathWidget path && path.Path.belongsToAnimation)
            {
                m_AnimationPathLocation = App.Scene.animationUI_manager.GetAnimationPathLocation(path.Path);
                App.Scene.animationUI_manager.DetachAnimationPath(path);
            }
            m_Widget.Hide();
            WidgetManager.m_Instance.RefreshPinAndUnpinLists();
            TiltMeterScript.m_Instance.AdjustMeterWithWidget(m_TiltMeterCost, up: false);
            m_TiltMeterCostUndone = true;

            if (m_Widget is CameraPathWidget)
            {
                WidgetManager.m_Instance.ValidateCurrentCameraPath();
                App.Switchboard.TriggerCameraPathDeleted();
            }
        }

        protected override void OnRedo()
        {
            if (m_Widget != null)
            {
                // If we're re-doing this command and the widget exists, it's because we had previously
                // undone a creation.  The widget will be hidden at this point, so we want to restore it,
                // much in the opposite way HideWidgetCommand works.
                // TODO: This function name is used more generally and should be renamed.
                m_Widget.gameObject.SetActive(true);
                m_Widget.RestoreFromToss();
                if (m_VoxelTool != null)
                    m_VoxelTool.RestoreTargetWidget(m_Widget as ModelWidget, creatingNewModel: false);
            }
            else if (m_PathData != null)
            {
                var created = CameraPathWidget.CreateFromSaveData(m_PathData, m_Canvas);
                m_PathData = null;
                created.Path.RefreshAfterTransform();
                if (!m_AnimationPathLocation.HasValue && WidgetManager.m_Instance.CameraPathsVisible)
                    created.Path.SetKnotsActive(true);
                m_Widget = created;
                m_TiltMeterCost = created.GetTiltMeterCost();
            }
            else
            {
                m_Canvas = ResolveDrawingDestination(m_Canvas);
                m_Widget = Object.Instantiate(m_Prefab);
                m_Widget.transform.position = m_SpawnXf.translation;

                switch (m_Widget)
                {
                    // Widget type specific initialization.
                    case StencilWidget:
                    case PortalSphereWidget:
                    case PortalBoxWidget:
                    case GaussianCaptureBoxWidget:
                    case GaussianCaptureEllipsoidWidget:
                    case GaussianCaptureSphereWidget:
                    case LightWidget:
                    case ImageWidget:
                    case TextWidget:
                    case VideoWidget:
                    case SoundClipWidget:
                        m_Widget.transform.parent = m_Canvas.transform;
                        m_Widget.Show(true);
                        break;
                    case ModelWidget:
                        m_Widget.transform.SetParent(m_Canvas.transform, false);
                        // ModelWidget.Show(true) is not called here because the model must be assigned
                        // before it can be turned on.
                        break;
                    case CameraPathWidget:
                        m_Widget.transform.parent = m_Canvas.transform;
                        m_Widget.transform.localPosition = Vector3.zero;
                        m_Widget.transform.localRotation = Quaternion.identity;
                        m_Widget.Show(true);
                        App.Switchboard.TriggerCameraPathCreated();
                        WidgetManager.m_Instance.CameraPathsVisible = true;
                        break;
                }

                m_Widget.InitIntroAnim(m_SpawnXf, m_EndXf, false, m_DesiredEndForward, m_ForceTransform, m_SnapGridSize, m_SnapAngle);
                m_TiltMeterCost = m_Widget.GetTiltMeterCost();
            }

            if (m_Widget is CameraPathWidget path && m_AnimationPathLocation.HasValue &&
                m_AnimationPathLocation.Value.Item1 >= 0)
            {
                var location = m_AnimationPathLocation.Value;
                App.Scene.animationUI_manager.AttachAnimationPath(path, location.Item1, location.Item2);
            }
            if (m_Widget is not CameraPathWidget && m_Widget.transform.parent != null)
                AttachDrawingForEdit(m_Widget.Canvas);
            App.Scene?.animationUI_manager?.NotifyWidgetAdded(m_Widget);
            WidgetManager.m_Instance.RefreshPinAndUnpinLists();
            TiltMeterScript.m_Instance.AdjustMeterWithWidget(m_TiltMeterCost, up: true);
            m_TiltMeterCostUndone = false;
        }

        // Only destroy game objects in create command otherwise it is possible to still
        // access the widgets via other commands still on the stack.
        protected override void OnDispose()
        {
            if (m_Widget != null)
            {
                WidgetManager.m_Instance.UnregisterGrabWidget(m_Widget.gameObject);
                Object.Destroy(m_Widget.gameObject);
            }
        }

        public void SetWidgetCost(int iCost)
        {
            // Remove old cost and add new if we're not sitting undone.
            if (!m_TiltMeterCostUndone)
            {
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(m_TiltMeterCost, up: false);
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(iCost, up: true);
            }
            m_TiltMeterCost = iCost;
        }
    }
} // namespace TiltBrush
