using System;
using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A camera path and its position, speed or FOV knots")]
    [MoonSharpUserData]
    public class CameraPathApiWrapper
    {

        public CameraPathWidget _CameraPathWidget;

        public CameraPathApiWrapper()
        {
            var widget = WidgetManager.m_Instance.CreatePathWidget();
            WidgetManager.m_Instance.SetCurrentCameraPath(widget);
            _CameraPathWidget = widget;
        }

        public CameraPathApiWrapper(CameraPathWidget cameraPathWidget)
        {
            _CameraPathWidget = cameraPathWidget;
        }

        [LuaDocsDescription("True when this path animates a drawing")]
        public bool isAnimationPath => _CameraPathWidget != null && _CameraPathWidget.Path.belongsToAnimation;

        [LuaDocsDescription("Increasing integer times starting at zero. Animation.path.motionTimes = {0, 1, 4} reaches halfway after a quarter of the hold. Use {} to reset.")]
        public int[] motionTimes
        {
            get => isAnimationPath ? _CameraPathWidget.Path.MotionTimes?.ToArray() ?? Array.Empty<int>() : null;
            set
            {
                var path = RequireAnimationPath();
                int segments = path.MotionEasing?.Length ?? 0;
                if (value == null || value.Length == 1 || (value.Length > 0 && value[0] != 0))
                    throw new ScriptRuntimeException("Use increasing times starting at 0, or {} to reset.");
                for (int i = 1; i < value.Length; ++i)
                    if (value[i] <= value[i - 1])
                        throw new ScriptRuntimeException("Motion times must increase.");
                if (segments > 0 && value.Length != 0 && value.Length != segments + 1)
                    throw new ScriptRuntimeException($"This path has easing curves. Supply {segments + 1} times.");
                var times = value.Length == 0 && segments > 0
                    ? Enumerable.Range(0, segments + 1).ToArray()
                    : value.ToArray();
                SetTiming(path, times, path.MotionEasing);
            }
        }

        [LuaDocsDescription("One curve per motion time interval. Use Smoothstep, Linear, EaseIn, EaseOut or Hold. With no motion times, intervals are evenly spaced. Use {} to reset easing. Curved paths retain their tangents.")]
        public string[] motionEasing
        {
            get => isAnimationPath
                ? _CameraPathWidget.Path.MotionEasing?.Select(curve => curve.ToString()).ToArray()
                    ?? Array.Empty<string>()
                : null;
            set
            {
                var path = RequireAnimationPath();
                if (value == null) throw new ScriptRuntimeException("Use a list of curves or {} to reset.");
                var times = path.MotionTimes;
                if (times != null && value.Length > 0 && value.Length != times.Length - 1)
                    throw new ScriptRuntimeException($"Supply {times.Length - 1} curves or reset with {{}}.");

                MotionEase[] easing = null;
                for (int i = 0; i < value.Length; ++i)
                {
                    var curve = value[i]?.ToLowerInvariant() switch
                    {
                        "smoothstep" => MotionEase.Smoothstep,
                        "linear" => MotionEase.Linear,
                        "easein" => MotionEase.EaseIn,
                        "easeout" => MotionEase.EaseOut,
                        "hold" => MotionEase.Hold,
                        _ => throw new ScriptRuntimeException($"Unknown motion curve at index {i + 1}.")
                    };
                    if (curve == MotionEase.Smoothstep) continue;
                    easing ??= new MotionEase[value.Length];
                    easing[i] = curve;
                }
                if (times == null && easing != null) times = Enumerable.Range(0, easing.Length + 1).ToArray();
                SetTiming(path, times, easing);
            }
        }

        private CameraPath RequireAnimationPath()
        {
            var manager = ApiMethods.CurrentAnimationTimeline;
            if (!isAnimationPath || manager == null ||
                manager.GetAnimationPathLocation(_CameraPathWidget.Path).Item1 < 0)
                throw new ScriptRuntimeException("Select a drawing with an attached motion path.");
            return _CameraPathWidget.Path;
        }

        private static void SetTiming(CameraPath path, int[] times, MotionEase[] easing)
        {
            times = CameraPath.ValidateMotionTimes(times, easing);
            if ((times ?? Array.Empty<int>()).SequenceEqual(path.MotionTimes ?? Array.Empty<int>()) &&
                (easing ?? Array.Empty<MotionEase>()).SequenceEqual(path.MotionEasing ?? Array.Empty<MotionEase>()))
                return;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new SetMotionTimingCommand(path, times, easing));
        }

        [LuaDocsDescription("Index in Sketch.cameraPaths, or -1 for an animation path")]
        public int index
        {
            get
            {
                var val = WidgetManager.m_Instance.GetActiveWidgetIndex(_CameraPathWidget);
                return val;
            }
        }

        public override string ToString()
        {
            return $"CameraPath({_CameraPathWidget})";
        }

        [LuaDocsDescription("The layer the camera path is on")]
        public LayerApiWrapper layer
        {
            get => _CameraPathWidget != null ? new LayerApiWrapper(_CameraPathWidget.Canvas) : null;
            set => ApiMethods.MoveWidgetWithoutHistory(_CameraPathWidget, value._CanvasScript);
        }

        [LuaDocsDescription("The group this camera path is part of")]
        public GroupApiWrapper group
        {
            get => _CameraPathWidget != null ? new GroupApiWrapper(_CameraPathWidget.Group, layer._CanvasScript) : null;
            set => ApiMethods.SetWidgetGroup(_CameraPathWidget, value._Group);
        }

        [LuaDocsDescription("Gets or sets whether this Camera Path is active")]
        public bool active
        {
            get => WidgetManager.m_Instance.GetCurrentCameraPath()?.WidgetScript == _CameraPathWidget;
            set
            {
                if (value)
                {
                    WidgetManager.m_Instance.SetCurrentCameraPath(_CameraPathWidget);
                }
                else if (active)
                {
                    WidgetManager.m_Instance.SetCurrentCameraPath(null);
                }
            }
        }

        [LuaDocsDescription("The transform of the camera path")]
        public TrTransform transform
        {
            get => App.Scene.MainCanvas.AsCanvas[_CameraPathWidget.transform];
            set
            {
                if (!value.IsFinite() || value.scale <= 0f)
                    throw new ScriptRuntimeException("A camera path needs a finite transform with positive scale.");
                if (value == transform) return;
                var widget = _CameraPathWidget;
                var local = TrTransform.FromTransform(widget.transform.parent).inverse * App.Scene.MainCanvas.Pose * value;
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new TransformCameraPathCommand(widget, local));
            }
        }

        [LuaDocsDescription("The 3D position of the Camera Path (usually but not always its first position knot)")]
        public Vector3 position
        {
            get => transform.translation;
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription("The 3D orientation of the Brush Camera Path")]
        public Quaternion rotation
        {
            get => transform.rotation;
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the camera path")]
        public float scale
        {
            get => transform.scale;
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription("All knots on this camera path")]
        public CameraPathKnotListApiWrapper knots => new(_CameraPathWidget.Path.AllKnots, _CameraPathWidget);

        [LuaDocsDescription("The position knots on this camera path")]
        public CameraPathKnotListApiWrapper positionKnots => new(_CameraPathWidget.Path.PositionKnots, _CameraPathWidget);

        [LuaDocsDescription("The rotation knots on this camera path")]
        public CameraPathKnotListApiWrapper rotationKnots => new(_CameraPathWidget.Path.RotationKnots, _CameraPathWidget);

        [LuaDocsDescription("The speed knots on this camera path")]
        public CameraPathKnotListApiWrapper speedKnots => new(_CameraPathWidget.Path.SpeedKnots, _CameraPathWidget);

        [LuaDocsDescription("The field-of-view knots on this camera path")]
        public CameraPathKnotListApiWrapper fovKnots => new(_CameraPathWidget.Path.FovKnots, _CameraPathWidget);

        [LuaDocsDescription("The sampled axis-aligned bounds that contain this camera path")]
        public BoundsApiWrapper bounds => GetBounds();

        [LuaDocsDescription("Renders the currently active path")]
        [LuaDocsExample("CameraPath:RenderActivePath()")]
        public static void RenderActivePath() => ApiMethods.RenderCameraPath();

        [LuaDocsDescription("Shows all camera paths")]
        [LuaDocsExample("CameraPath:ShowAll()")]
        public static void ShowAll() => WidgetManager.m_Instance.CameraPathsVisible = true;

        [LuaDocsDescription("Hides all camera paths")]
        [LuaDocsExample("CameraPath:HideAll()")]
        public static void HideAll() => WidgetManager.m_Instance.CameraPathsVisible = false;

        [LuaDocsDescription("Turns previews on or off for the active path")]
        [LuaDocsParameter("active", "On is true, off is false")]
        [LuaDocsExample("CameraPath:PreviewActivePath(true)")]
        public static void PreviewActivePath(bool active) => WidgetManager.m_Instance.FollowingPath = active;

        [LuaDocsDescription("Deletes a camera path")]
        [LuaDocsExample("mycameraPath:Delete()")]
        public void Delete()
        {
            WidgetManager.m_Instance.DeleteCameraPath(_CameraPathWidget);
        }

        [LuaDocsDescription("Creates a new empty camera path")]
        [LuaDocsExample("CameraPath:New()")]
        [LuaDocsReturnValue("The new CameraPath")]
        public static CameraPathApiWrapper New() => new CameraPathApiWrapper();

        private static CameraPathWidget CreateFromKnots(CameraPathMetadata metadata, CanvasScript canvas)
        {
            var command = new CreateWidgetCommand(metadata, canvas);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
            return (CameraPathWidget)command.Widget;
        }

        [LuaDocsDescription("Creates a camera path from a Path")]
        [LuaDocsParameter("path", "The Path to convert")]
        [LuaDocsParameter("looped", "Whether the resulting CameraPath should loop")]
        [LuaDocsExample("myCameraPath = CameraPath:FromPath(myPath, false)")]
        [LuaDocsReturnValue("A new CameraPath")]
        public static CameraPathApiWrapper FromPath(PathApiWrapper path, bool looped) =>
            BuildFromPath(path, looped, includeRotations: false);

        [LuaDocsDescription("Creates a camera path from a Path and adds rotation knots from each point's rotation")]
        [LuaDocsParameter("path", "The Path to convert")]
        [LuaDocsParameter("looped", "Whether the resulting CameraPath should loop")]
        [LuaDocsExample("myCameraPath = CameraPath:FromPathWithRotations(myPath, false)")]
        [LuaDocsReturnValue("A new CameraPath")]
        public static CameraPathApiWrapper FromPathWithRotations(PathApiWrapper path, bool looped) =>
            BuildFromPath(path, looped, includeRotations: true);

        private static CameraPathApiWrapper BuildFromPath(PathApiWrapper path, bool looped, bool includeRotations)
        {
            // Build the whole path before recording the widget. The closing position
            // and the rotation knots then share the same Undo as the source points.
            var canvas = App.Scene.ActiveCanvas;
            var pose = canvas.Pose;
            var points = path.AsSingleTrList();
            bool close = looped && points.Count >= 2;
            var positions = new CameraPathPositionKnotMetadata[points.Count + (close ? 1 : 0)];
            var rotations = includeRotations && points.Count >= 2
                ? new CameraPathRotationKnotMetadata[points.Count]
                : Array.Empty<CameraPathRotationKnotMetadata>();
            for (int i = 0; i < points.Count; ++i)
            {
                var world = pose * points[i];
                positions[i] = new CameraPathPositionKnotMetadata { Xf = world, TangentMagnitude = points[i].scale };
                if (i < rotations.Length)
                {
                    var time = new PathT(i);
                    time.Clamp(positions.Length);
                    rotations[i] = new CameraPathRotationKnotMetadata { Xf = world, PathTValue = time.T };
                }
            }
            if (close) positions[^1] = positions[0];
            var widget = CreateFromKnots(new CameraPathMetadata
            {
                PathKnots = positions,
                RotationKnots = rotations,
                FovKnots = Array.Empty<CameraPathFovKnotMetadata>(),
                SpeedKnots = Array.Empty<CameraPathSpeedKnotMetadata>()
            }, canvas);
            WidgetManager.m_Instance.SetCurrentCameraPath(widget);
            return new CameraPathApiWrapper(widget);
        }

        [LuaDocsDescription("Converts the camera path to a path by sampling it at regular time intervals")]
        [LuaDocsParameter("step", "The time step is use for each sample")]
        [LuaDocsExample("myPath = myCameraPath:AsPath(0.5)")]
        [LuaDocsReturnValue("The new Path")]
        public PathApiWrapper AsPath(float step)
        {
            return new PathApiWrapper(
                _CameraPathWidget.Path.AsTrList(step)
            );
        }

        [LuaDocsDescription("Calculates sampled bounds that contain this camera path")]
        [LuaDocsExample("bounds = myCameraPath:GetBounds(0.1)")]
        [LuaDocsParameter("step", "The time step to use for each sample")]
        [LuaDocsReturnValue("The calculated bounds")]
        public BoundsApiWrapper GetBounds(float step = 0.1f) => AsPath(step).bounds;

        [LuaDocsDescription("Copies the knots into a separate camera path without replacing an animation")]
        [LuaDocsExample("mynewPath = myOldPath:Duplicate()")]
        [LuaDocsReturnValue("An independent camera path")]
        public CameraPathApiWrapper Duplicate()
        {
            var canvas = App.Scene.MainCanvas;
            var copy = CreateFromKnots(_CameraPathWidget.CopyForCanvas(canvas), canvas);
            return new CameraPathApiWrapper(copy);
        }

        [LuaDocsDescription("Inserts a new position knot. (Position must be close to the existing path)")]
        [LuaDocsExample("myCameraPath:InsertPosition(pos, rot, 0.5")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsParameter("smoothing", "Controls the spline curvature for this knot")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]

        public int InsertPosition(Vector3 position, Quaternion rotation, float smoothing)
        {
            var world = _CameraPathWidget.Canvas.Pose.MultiplyPoint(position);
            if (_CameraPathWidget.Path.ProjectPositionOnToPath(world, out PathT pathT, out _))
                return InsertPositionKnot(pathT, world, rotation, smoothing);
            return -1;
        }

        [LuaDocsDescription("Inserts a new position knot into the path at the specified time")]
        [LuaDocsExample("myCameraPath:InsertPositionAtTime(1.5, rot, 0.5")]
        [LuaDocsParameter("t", "The time along the path to insert the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsParameter("smoothing", "Controls the spline curvature for this knot")]
        [LuaDocsReturnValue("The index of the new knot")]
        public int InsertPositionAtTime(float t, Quaternion rotation, float smoothing)
        {
            if (!TryGetPathTime(t, out var pathT)) return -1;
            return InsertPositionKnot(pathT, _CameraPathWidget.Path.GetPosition(pathT), rotation, smoothing);
        }

        private bool TryGetPathTime(float t, out PathT pathT)
        {
            pathT = new PathT(t);
            if (!float.IsFinite(t) || _CameraPathWidget.Path.NumPositionKnots < 2) return false;
            pathT.Clamp(_CameraPathWidget.Path.NumPositionKnots);
            return true;
        }

        private int InsertPositionKnot(PathT pathT, Vector3 world, Quaternion rotation, float smoothing)
        {
            if (!float.IsFinite(smoothing) || smoothing < 0f)
                throw new ScriptRuntimeException("Expected a finite non-negative tangent magnitude.");
            var path = _CameraPathWidget.Path;
            // The point lies between knots i and i+1. The command takes the
            // insertion index, while other knot types take a fractional time.
            int index = pathT.Floor() + 1;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new CreatePathKnotCommand(
                _CameraPathWidget, CameraPathKnot.Type.Position, new PathT(index), TrTransform.T(world)));
            var forward = _CameraPathWidget.Canvas.Pose.rotation * rotation * Vector3.forward;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ModifyPositionKnotCommand(
                path, path.LastPlacedKnotInfo, smoothing, forward, mergesWithCreateCommand: true, final: true));
            return index;
        }

        [LuaDocsDescription("Inserts a rotation knot at the specified position close to the existing path")]
        [LuaDocsExample("myCameraPath:InsertRotation(pos, rot")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]
        public int InsertRotation(Vector3 position, Quaternion rotation)
        {
            position = _CameraPathWidget.Canvas.Pose.MultiplyPoint(position);
            if (_CameraPathWidget.Path.ProjectPositionOnToPath(position, out PathT pathT, out Vector3 error))
                return InsertRotationAtTime(pathT.T, rotation);
            return -1;
        }

        [LuaDocsDescription("Inserts a rotation knot at the specified time")]
        [LuaDocsExample("myCameraPath:InsertRotationAtTime(1.5, rot")]
        [LuaDocsParameter("t", "The time along the path to insert the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsReturnValue("The index of the new knot")]

        public int InsertRotationAtTime(float t, Quaternion rotation)
        {
            if (!TryGetPathTime(t, out var pathT)) return -1;
            var path = _CameraPathWidget.Path;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new CreatePathKnotCommand(
                _CameraPathWidget, CameraPathKnot.Type.Rotation, pathT,
                TrTransform.TR(Vector3.zero, _CameraPathWidget.Canvas.Pose.rotation * rotation)));
            var knot = (CameraPathRotationKnot)path.LastPlacedKnotInfo.knot;
            return path.AllKnots.IndexOf(knot);
        }

        [LuaDocsDescription("Inserts a field of view knot at the specified position close to the existing path")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("fov", "The field of view of the new knot")]
        [LuaDocsExample("myCameraPath:InsertFov(pos, 45")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]
        public int InsertFov(Vector3 position, float fov)
        {
            position = _CameraPathWidget.Canvas.Pose.MultiplyPoint(position);
            if (_CameraPathWidget.Path.ProjectPositionOnToPath(position, out PathT pathT, out Vector3 error))
                return InsertFovAtTime(pathT.T, fov);
            return -1;
        }

        [LuaDocsDescription("Inserts a fov knot at the specified time")]
        [LuaDocsParameter("t", "The time along the path to insert the new knot")]
        [LuaDocsParameter("fov", "The field of view of the new knot")]
        [LuaDocsExample("myCameraPath:InsertFovAtTime(2.5, 45")]
        [LuaDocsReturnValue("The index of the new knot")]

        public int InsertFovAtTime(float t, float fov)
        {
            if (!TryGetPathTime(t, out var pathT)) return -1;
            if (!float.IsFinite(fov)) throw new ScriptRuntimeException("Expected a finite camera setting.");
            var path = _CameraPathWidget.Path;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new CreatePathKnotCommand(
                _CameraPathWidget, CameraPathKnot.Type.Fov, pathT, TrTransform.identity));
            var knot = (CameraPathFovKnot)path.LastPlacedKnotInfo.knot;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ModifyFovKnotCommand(
                knot, knot.ToFovValue(fov), mergesWithCreateCommand: true, final: true,
                showCameraPaths: !path.belongsToAnimation));
            return path.AllKnots.IndexOf(knot);
        }

        [LuaDocsDescription("Inserts a speed knot at the specified position close to the existing path")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("speed", "The speed of the new knot")]
        [LuaDocsExample("myCameraPath:InsertSpeed(position, 1.5")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]

        public int InsertSpeed(Vector3 position, float speed)
        {
            position = _CameraPathWidget.Canvas.Pose.MultiplyPoint(position);
            if (_CameraPathWidget.Path.ProjectPositionOnToPath(position, out PathT pathT, out Vector3 error))
                return InsertSpeedAtTime(pathT.T, speed);
            return -1;
        }

        [LuaDocsDescription("Inserts a speed knot at the specified time")]
        [LuaDocsParameter("t", "The time along the path to insert the new knot")]
        [LuaDocsParameter("speed", "The speed of the new knot")]
        [LuaDocsExample("myCameraPath:InsertSpeedAtTime(2.5, 2")]
        [LuaDocsReturnValue("The index of the new knot")]

        public int InsertSpeedAtTime(float t, float speed)
        {
            if (!TryGetPathTime(t, out var pathT)) return -1;
            if (!float.IsFinite(speed)) throw new ScriptRuntimeException("Expected a finite camera setting.");
            var path = _CameraPathWidget.Path;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new CreatePathKnotCommand(
                _CameraPathWidget, CameraPathKnot.Type.Speed, pathT, TrTransform.identity));
            var knot = (CameraPathSpeedKnot)path.LastPlacedKnotInfo.knot;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ModifySpeedKnotCommand(
                knot, knot.ToSpeedValue(speed), mergesWithCreateCommand: true, final: true,
                showCameraPaths: !path.belongsToAnimation));
            return path.AllKnots.IndexOf(knot);
        }

        [LuaDocsDescription("Extends the camera path")]
        [LuaDocsExample("myCameraPath:Extend(pos, rot, 1.2, true")]
        [LuaDocsParameter("position", "The position to extend the camera path to")]
        [LuaDocsParameter("rotation", "The rotation of the camera path at the extended position")]
        [LuaDocsParameter("smoothing", "The smoothing factor applied to the new point")]
        [LuaDocsParameter("atStart", "Determines whether the extension is done at the start or end of the camera path. True=start, false=end")]
        public void Extend(Vector3 position, Quaternion rotation, float smoothing, bool atStart = false)
        {
            var extendType = atStart ? CameraPathTool.ExtendPathType.ExtendAtHead : CameraPathTool.ExtendPathType.ExtendAtTail;
            _CameraPathWidget.ExtendPath(_CameraPathWidget.Canvas.Pose.MultiplyPoint(position), extendType);
            var knotDesc = _CameraPathWidget.Path.LastPlacedKnotInfo;
            var rot = rotation * Vector3.forward;
            rot = _CameraPathWidget.Canvas.Pose.rotation * rot; // convert to canvas space
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                new ModifyPositionKnotCommand(_CameraPathWidget.Path, knotDesc, smoothing, rot,
                    mergesWithCreateCommand: true, final: true)
            );
        }

        private static void _Extend(CameraPathWidget pathWidget, Vector3 position, Vector3 tangent, float smoothing, bool atStart = false)
        {
            var extendType = atStart ? CameraPathTool.ExtendPathType.ExtendAtHead : CameraPathTool.ExtendPathType.ExtendAtTail;
            pathWidget.ExtendPath(pathWidget.Canvas.Pose.MultiplyPoint(position), extendType);
            var knotDesc = pathWidget.Path.LastPlacedKnotInfo;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                new ModifyPositionKnotCommand(
                    pathWidget.Path, knotDesc, smoothing, tangent,
                    mergesWithCreateCommand: true
                )
            );
        }

        [LuaDocsDescription("Loops the camera path")]
        [LuaDocsExample("myCameraPath:Loop")]
        public void Loop()
        {
            _CameraPathWidget.ExtendPath(Vector3.zero, CameraPathTool.ExtendPathType.Loop); // position is ignored
        }

        [LuaDocsDescription("Records the active camera path")]
        [LuaDocsExample("CameraPath:")]
        public static void RecordActivePath()
        {
            // Turn off MultiCam if we're going to record the camera path.
            if (SketchSurfacePanel.m_Instance.GetCurrentToolType() == BaseTool.ToolType.MultiCamTool)
            {
                SketchSurfacePanel.m_Instance.EnableDefaultTool();
            }
            SketchControlsScript.m_Instance.CameraPathCaptureRig.RecordPath();
        }

        [LuaDocsDescription("Samples the camera path at the specified time")]
        [LuaDocsExample("myTransform = myCameraPath:Sample(2.5, true, false)")]
        [LuaDocsParameter("time", "The time at which to sample the camera path")]
        [LuaDocsParameter("loop", "Determines whether the camera path should loop")]
        [LuaDocsParameter("pingpong", "Determines whether the camera path should pingpong (reverse direction every loop)")]
        [LuaDocsReturnValue("The sampled transform of the camera at the specified time")]
        public TrTransform Sample(float time, bool loop = true, bool pingpong = false)
        {
            return SampleFull(time, loop, pingpong).transform;
        }

        private PathT GetLoopedPathT(float time, bool loop, bool pingpong)
        {
            var cameraPath = _CameraPathWidget.Path;
            if (cameraPath == null) return new PathT(0);
            var t = new PathT(time);
            var maxT = new PathT(float.MaxValue);
            maxT.Clamp(cameraPath.NumPositionKnots);
            if (maxT.T > 0 && t > maxT && loop)
            {
                if (pingpong)
                {
                    int numLoops = Mathf.FloorToInt(t.T / maxT.T);
                    if (numLoops % 2 == 0)
                    {
                        t = new PathT(t.T % maxT.T);
                    }
                    else
                    {
                        t = new PathT(maxT.T - (t.T % maxT.T));
                    }
                }
                else
                {
                    t = new PathT(t.T % maxT.T);
                }
            }
            else
            {
                t.Clamp(cameraPath.NumPositionKnots);
            }
            return t;
        }

        [LuaDocsDescription("Samples the camera path and returns transform, speed, FOV, and path ratio")]
        [LuaDocsExample("sample = myCameraPath:SampleFull(2.5, true, false)")]
        [LuaDocsParameter("time", "The time at which to sample the camera path")]
        [LuaDocsParameter("loop", "Determines whether the camera path should loop")]
        [LuaDocsParameter("pingpong", "Determines whether the camera path should pingpong (reverse direction every loop)")]
        [LuaDocsReturnValue("The sampled camera path data")]
        public CameraPathSampleApiWrapper SampleFull(float time, bool loop = true, bool pingpong = false)
        {
            var cameraPath = _CameraPathWidget.Path;
            if (cameraPath == null || cameraPath.NumPositionKnots < 2)
            {
                return new CameraPathSampleApiWrapper(time, TrTransform.identity, 0, 0, 0);
            }
            var t = GetLoopedPathT(time, loop, pingpong);
            var origin = cameraPath.GetPosition(new PathT(0));
            var tr = _CameraPathWidget.Canvas.Pose.inverse * TrTransform.TR(
                cameraPath.GetPosition(t) - origin,
                cameraPath.GetRotation(t)
            );
            var maxT = new PathT(float.MaxValue);
            maxT.Clamp(cameraPath.NumPositionKnots);
            var pathRatio = maxT.T <= 0 ? 0 : t.T / maxT.T;
            return new CameraPathSampleApiWrapper(time, tr, cameraPath.GetSpeed(t), cameraPath.GetFov(t), pathRatio);
        }

        [LuaDocsDescription("Draws this camera path as brush strokes using current brush settings")]
        [LuaDocsExample("strokes = myCameraPath:Draw(0.1)")]
        [LuaDocsParameter("step", "The time step to use for each sample")]
        [LuaDocsReturnValue("The strokes that were created")]
        public StrokeListApiWrapper Draw(float step)
        {
            return AsPath(step).Draw();
        }

        [LuaDocsDescription("Draws this camera path as brush strokes with explicit brush settings")]
        [LuaDocsExample(@"strokes = myCameraPath:DrawWithBrush(0.1, ""Ink"", 0.05, Color.red, 0.1)")]
        [LuaDocsParameter("step", "The time step to use for each sample")]
        [LuaDocsParameter("brushType", "The brush name or guid to use")]
        [LuaDocsParameter("brushSize", "The brush size to use")]
        [LuaDocsParameter("color", "The brush color to use")]
        [LuaDocsParameter("smoothing", "The amount of smoothing to apply")]
        [LuaDocsReturnValue("The strokes that were created")]
        public StrokeListApiWrapper DrawWithBrush(
            float step, string brushType, float brushSize, ColorApiWrapper color, float smoothing = 0)
        {
            return AsPath(step).DrawWithBrush(brushType, brushSize, color, smoothing, layer);
        }

        [LuaDocsDescription("Simplifies the camera path")]
        [LuaDocsExample("newPath = oldPath:Simplify(1.2, 1)")]
        [LuaDocsParameter("tolerance", "The tolerance used for simplification")]
        [LuaDocsParameter("smoothing", "The smoothing factor used for simplification")]
        [LuaDocsReturnValue("A new simplified Camera Path")]
        public CameraPathApiWrapper Simplify(float tolerance, float smoothing)
        {
            List<Vector3> inputPoints = _CameraPathWidget.Path.PositionKnots.Select(knot => knot.transform.position).ToList();
            List<Quaternion> inputRots = _CameraPathWidget.Path.PositionKnots.Select(knot => knot.transform.rotation).ToList();
            var newPoints = new List<TrTransform>();

            if (inputPoints.Count < 2)
            {
                Debug.LogError("Not enough input points to create a curve.");
                return null;
            }

            float angleToleranceRad = Mathf.Deg2Rad * tolerance;

            Vector3 prevDirection = (inputPoints[1] - inputPoints[0]).normalized;
            newPoints.Add(TrTransform.TRS(inputPoints[0], inputRots[0], smoothing));

            int lastSplinePointIndex = 0;

            for (int i = 2; i < inputPoints.Count; i++)
            {
                Vector3 currentDirection = (inputPoints[i] - inputPoints[i - 1]).normalized;
                float angleBetween = Vector3.Angle(prevDirection, currentDirection) * Mathf.Deg2Rad;

                if (angleBetween > angleToleranceRad)
                {
                    // Vector3 tangent = (inputPoints[i - 1] - inputPoints[lastSplinePointIndex]).normalized;
                    float segmentLength = (inputPoints[lastSplinePointIndex] - inputPoints[i - 1]).magnitude;
                    newPoints.Add(TrTransform.TRS(inputPoints[i - 1], inputRots[i], segmentLength * smoothing));

                    prevDirection = currentDirection;
                    lastSplinePointIndex = i - 1;
                }
            }

            float lastSegmentLength = (inputPoints[lastSplinePointIndex] - inputPoints[inputPoints.Count - 1]).magnitude;
            newPoints.Add(TrTransform.TRS(inputPoints[inputPoints.Count - 1], inputRots[inputRots.Count - 1], lastSegmentLength * smoothing));
            return FromPath(new PathApiWrapper(newPoints), _CameraPathWidget.Path.PathLoops);
        }
    }
}
