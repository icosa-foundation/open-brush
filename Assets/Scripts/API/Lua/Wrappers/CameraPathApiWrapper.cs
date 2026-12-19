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

        [LuaDocsDescription("Returns the index of this Camera Path in Sketch.cameraPaths")]
        [LuaSafe]
        public int index
        {
            get
            {
                var val = WidgetManager.m_Instance.GetActiveWidgetIndex(_CameraPathWidget);
                return val;
            }
        }

        [LuaSafe]
        public override string ToString()
        {
            return $"CameraPath({_CameraPathWidget})";
        }

        [LuaDocsDescription("The layer the camera path is on")]
        [LuaSafe]
        public LayerApiWrapper layer
        {
            get => _CameraPathWidget != null ? new LayerApiWrapper(_CameraPathWidget.Canvas) : null;
            [LuaSafe]
            set => _CameraPathWidget.SetCanvas(value._CanvasScript);
        }

        [LuaDocsDescription("The group this camera path is part of")]
        [LuaSafe]
        public GroupApiWrapper group
        {
            get => _CameraPathWidget != null ? new GroupApiWrapper(_CameraPathWidget.Group, layer._CanvasScript) : null;
            [LuaSafe]
            set => _CameraPathWidget.Group = value._Group;
        }

        [LuaDocsDescription("Gets or sets whether this Camera Path is active")]
        [LuaSafe]
        public bool active
        {
            get => WidgetManager.m_Instance.GetCurrentCameraPath().WidgetScript == _CameraPathWidget;
            [LuaSafe]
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
        [LuaSafe]
        public TrTransform transform
        {
            get => App.Scene.MainCanvas.AsCanvas[_CameraPathWidget.transform];
            [LuaSafe]
            set
            {
                value = _CameraPathWidget.Canvas.Pose * value;
                App.Scene.ActiveCanvas.AsCanvas[_CameraPathWidget.transform] = value;

                // After trying various ways to get the path to update after transforming
                // I gave up and recreated it from scratch.
                CameraPathMetadata metadata = _CameraPathWidget.AsSerializable();
                WidgetManager.m_Instance.DeleteCameraPath(_CameraPathWidget);
                _CameraPathWidget = CameraPathWidget.CreateFromSaveData(metadata);
                _CameraPathWidget.Path.RefreshEntirePath();
            }
        }

        [LuaDocsDescription("The 3D position of the Camera Path (usually but not always its first position knot)")]
        [LuaSafe]
        public Vector3 position
        {
            get => transform.translation;
            [LuaSafe]
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription("The 3D orientation of the Brush Camera Path")]
        [LuaSafe]
        public Quaternion rotation
        {
            get => transform.rotation;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the camera path")]
        [LuaSafe]
        public float scale
        {
            get => transform.scale;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription("All knots on this camera path")]
        [LuaSafe]
        public CameraPathKnotListApiWrapper knots => new(_CameraPathWidget.Path.AllKnots, _CameraPathWidget);

        [LuaDocsDescription("The position knots on this camera path")]
        [LuaSafe]
        public CameraPathKnotListApiWrapper positionKnots => new(_CameraPathWidget.Path.PositionKnots, _CameraPathWidget);

        [LuaDocsDescription("The rotation knots on this camera path")]
        [LuaSafe]
        public CameraPathKnotListApiWrapper rotationKnots => new(_CameraPathWidget.Path.RotationKnots, _CameraPathWidget);

        [LuaDocsDescription("The speed knots on this camera path")]
        [LuaSafe]
        public CameraPathKnotListApiWrapper speedKnots => new(_CameraPathWidget.Path.SpeedKnots, _CameraPathWidget);

        [LuaDocsDescription("The field-of-view knots on this camera path")]
        [LuaSafe]
        public CameraPathKnotListApiWrapper fovKnots => new(_CameraPathWidget.Path.FovKnots, _CameraPathWidget);

        [LuaDocsDescription("The sampled axis-aligned bounds that contain this camera path")]
        [LuaSafe]
        public BoundsApiWrapper bounds => GetBounds();

        [LuaDocsDescription("Renders the currently active path")]
        [LuaDocsExample("CameraPath:RenderActivePath()")]
        public static void RenderActivePath() => ApiMethods.RenderCameraPath();

        [LuaDocsDescription("Shows all camera paths")]
        [LuaDocsExample("CameraPath:ShowAll()")]
        [LuaSafe]
        public static void ShowAll() => WidgetManager.m_Instance.CameraPathsVisible = true;

        [LuaDocsDescription("Hides all camera paths")]
        [LuaDocsExample("CameraPath:HideAll()")]
        [LuaSafe]
        public static void HideAll() => WidgetManager.m_Instance.CameraPathsVisible = false;

        [LuaDocsDescription("Turns previews on or off for the active path")]
        [LuaDocsParameter("active", "On is true, off is false")]
        [LuaDocsExample("CameraPath:PreviewActivePath(true)")]
        [LuaSafe]
        public static void PreviewActivePath(bool active) => WidgetManager.m_Instance.FollowingPath = active;

        [LuaDocsDescription("Deletes a camera path")]
        [LuaDocsExample("mycameraPath:Delete()")]
        [LuaSafe]
        public void Delete()
        {
            WidgetManager.m_Instance.DeleteCameraPath(_CameraPathWidget);
        }

        [LuaDocsDescription("Creates a new empty camera path")]
        [LuaDocsExample("CameraPath:New()")]
        [LuaDocsReturnValue("The new CameraPath")]
        [LuaSafe]
        public static CameraPathApiWrapper New()
        {
            var wrapper = new CameraPathApiWrapper();
            wrapper._CameraPathWidget = CameraPathWidget.CreateEmpty();
            return wrapper;
        }

        [LuaDocsDescription("Creates a camera path from a Path")]
        [LuaDocsParameter("path", "The Path to convert")]
        [LuaDocsParameter("looped", "Whether the resulting CameraPath should loop")]
        [LuaDocsExample("myCameraPath = Camera:FromPath(myPath, false)")]
        [LuaDocsReturnValue("A new CameraPath")]
        [LuaSafe]
        public static CameraPathApiWrapper FromPath(PathApiWrapper path, bool looped)
        {
            CameraPathMetadata metadata = new CameraPathMetadata();
            metadata.PathKnots = path.AsSingleTrList().Select(t => new CameraPathPositionKnotMetadata
            {
                Xf = App.Scene.ActiveCanvas.Pose * t, // convert to canvas space,
                TangentMagnitude = t.scale
            }).ToArray();
            metadata.RotationKnots = Array.Empty<CameraPathRotationKnotMetadata>();
            metadata.FovKnots = Array.Empty<CameraPathFovKnotMetadata>();
            metadata.SpeedKnots = Array.Empty<CameraPathSpeedKnotMetadata>();
            var widget = CameraPathWidget.CreateFromSaveData(metadata);
            widget.SetCanvas(App.Scene.ActiveCanvas);
            if (looped) widget.ExtendPath(Vector3.zero, CameraPathTool.ExtendPathType.Loop);
            widget.Path.RefreshEntirePath();
            WidgetManager.m_Instance.SetCurrentCameraPath(widget);
            return new CameraPathApiWrapper(widget);
        }

        [LuaDocsDescription("Creates a camera path from a Path and adds rotation knots from each point's rotation")]
        [LuaDocsParameter("path", "The Path to convert")]
        [LuaDocsParameter("looped", "Whether the resulting CameraPath should loop")]
        [LuaDocsExample("myCameraPath = CameraPath:FromPathWithRotations(myPath, false)")]
        [LuaDocsReturnValue("A new CameraPath")]
        [LuaSafe]
        public static CameraPathApiWrapper FromPathWithRotations(PathApiWrapper path, bool looped)
        {
            var wrapper = FromPath(path, looped);
            var pathTransforms = path.AsSingleTrList();
            for (var i = 0; i < pathTransforms.Count; i++)
            {
                wrapper.InsertRotationAtTime(i,
                    wrapper._CameraPathWidget.Canvas.Pose.rotation * pathTransforms[i].rotation);
            }
            return wrapper;
        }

        [LuaDocsDescription("Converts the camera path to a path by sampling it at regular time intervals")]
        [LuaDocsParameter("step", "The time step is use for each sample")]
        [LuaDocsExample("myPath = myCameraPath:AsPath(0.5)")]
        [LuaDocsReturnValue("The new Path")]
        [LuaSafe]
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
        [LuaSafe]
        public BoundsApiWrapper GetBounds(float step = 0.1f) => AsPath(step).bounds;

        [LuaDocsDescription("Duplicates the camera path")]
        [LuaDocsExample("mynewPath = myOldPath:Duplicate()")]
        [LuaDocsReturnValue("The copy of the specied CameraPath")]
        [LuaSafe]
        public CameraPathApiWrapper Duplicate()
        {
            CameraPathMetadata metadata = _CameraPathWidget.AsSerializable();
            var widget = CameraPathWidget.CreateFromSaveData(metadata);
            widget.Path.RefreshEntirePath();
            return new CameraPathApiWrapper(widget);
        }

        [LuaDocsDescription("Inserts a new position knot. (Position must be close to the existing path)")]
        [LuaDocsExample("myCameraPath:InsertPosition(pos, rot, 0.5")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsParameter("smoothing", "Controls the spline curvature for this knot")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]

        [LuaSafe]
        public int InsertPosition(Vector3 position, Quaternion rotation, float smoothing)
        {
            if (_CameraPathWidget.Path.ProjectPositionOnToPath(position, out PathT pathT, out Vector3 error))
            {
                return _insertPosition(_CameraPathWidget, pathT, position, rotation, smoothing);
            }
            return -1;
        }

        [LuaDocsDescription("Inserts a new position knot into the path at the specified time")]
        [LuaDocsExample("myCameraPath:InsertPositionAtTime(1.5, rot, 0.5")]
        [LuaDocsParameter("t", "The time along the path to insert the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsParameter("smoothing", "Controls the spline curvature for this knot")]
        [LuaDocsReturnValue("The index of the new knot")]
        [LuaSafe]
        public int InsertPositionAtTime(float t, Quaternion rotation, float smoothing)
        {
            var pathWidget = WidgetManager.m_Instance.GetNthActiveCameraPath(index);
            PathT pathT = new PathT(t);
            var position = _CameraPathWidget.Path.GetPosition(pathT);
            return _insertPosition(_CameraPathWidget, pathT, position, rotation, smoothing);
        }

        private static int _insertPosition(CameraPathWidget pathWidget, PathT pathT, Vector3 position, Quaternion rotation, float smoothing)
        {
            position = pathWidget.Canvas.Pose.MultiplyPoint(position);
            rotation = pathWidget.Canvas.Pose.rotation * rotation;
            CameraPathPositionKnot knot = pathWidget.Path.CreatePositionKnot(position);
            int knotIndex = pathT.Floor();
            if (pathWidget.Path.IsPositionNearHead(knot.transform.position) &&
                knotIndex == pathWidget.Path.NumPositionKnots)
            {
                CameraPathPositionKnot cppkCreated = knot;
                CameraPathPositionKnot cppkHead = pathWidget.Path.PositionKnots[0];
                cppkCreated.transform.rotation = cppkHead.transform.rotation;
                cppkCreated.TangentMagnitude = 1;
            }
            pathWidget.Path.InsertPositionKnot(knot, knotIndex);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                new ModifyPositionKnotCommand(
                    pathWidget.Path, pathWidget.Path.LastPlacedKnotInfo, smoothing, rotation * Vector3.forward,
                    mergesWithCreateCommand: true));
            return knotIndex;
        }

        [LuaDocsDescription("Inserts a rotation knot at the specified position close to the existing path")]
        [LuaDocsExample("myCameraPath:InsertRotation(pos, rot")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]
        [LuaSafe]
        public int InsertRotation(Vector3 position, Quaternion rotation)
        {
            position = _CameraPathWidget.Canvas.Pose.MultiplyPoint(position);
            rotation = _CameraPathWidget.Canvas.Pose.rotation * rotation;
            if (_CameraPathWidget.Path.ProjectPositionOnToPath(position, out PathT pathT, out Vector3 error))
                return InsertRotationAtTime(pathT.T, rotation);
            return -1;
        }

        [LuaDocsDescription("Inserts a rotation knot at the specified time")]
        [LuaDocsExample("myCameraPath:InsertRotationAtTime(1.5, rot")]
        [LuaDocsParameter("t", "The time along the path to insert the new knot")]
        [LuaDocsParameter("rotation", "The rotation of the new knot")]
        [LuaDocsReturnValue("The index of the new knot")]

        [LuaSafe]
        public int InsertRotationAtTime(float t, Quaternion rotation)
        {
            PathT pathT = new PathT(t);
            var knot = _CameraPathWidget.Path.CreateRotationKnot(pathT, rotation);
            _CameraPathWidget.Path.AddRotationKnot(knot, pathT);
            return _CameraPathWidget.Path.AllKnots.IndexOf(knot);
        }

        [LuaDocsDescription("Inserts a field of view knot at the specified position close to the existing path")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("fov", "The field of view of the new knot")]
        [LuaDocsExample("myCameraPath:InsertFov(pos, 45")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]
        [LuaSafe]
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

        [LuaSafe]
        public int InsertFovAtTime(float t, float fov)
        {
            PathT pathT = new PathT(t);
            var knot = _CameraPathWidget.Path.CreateFovKnot(pathT);
            knot.FovValue = fov;
            return _CameraPathWidget.Path.AllKnots.IndexOf(knot);
        }

        [LuaDocsDescription("Inserts a speed knot at the specified position close to the existing path")]
        [LuaDocsParameter("position", "The position of the new knot")]
        [LuaDocsParameter("speed", "The speed of the new knot")]
        [LuaDocsExample("myCameraPath:InsertSpeed(position, 1.5")]
        [LuaDocsReturnValue("The index of the new knot, or -1 if the position is too far from the path")]

        [LuaSafe]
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

        [LuaSafe]
        public int InsertSpeedAtTime(float t, float speed)
        {
            PathT pathT = new PathT(t);
            var knot = _CameraPathWidget.Path.CreateSpeedKnot(pathT);
            knot.SpeedValue = speed;
            return _CameraPathWidget.Path.AllKnots.IndexOf(knot);
        }

        [LuaDocsDescription("Extends the camera path")]
        [LuaDocsExample("myCameraPath:Extend(pos, rot, 1.2, true")]
        [LuaDocsParameter("position", "The position to extend the camera path to")]
        [LuaDocsParameter("rotation", "The rotation of the camera path at the extended position")]
        [LuaDocsParameter("smoothing", "The smoothing factor applied to the new point")]
        [LuaDocsParameter("atStart", "Determines whether the extension is done at the start or end of the camera path. True=start, false=end")]
        [LuaSafe]
        public void Extend(Vector3 position, Quaternion rotation, float smoothing, bool atStart = false)
        {
            var extendType = atStart ? CameraPathTool.ExtendPathType.ExtendAtHead : CameraPathTool.ExtendPathType.ExtendAtTail;
            _CameraPathWidget.ExtendPath(_CameraPathWidget.Canvas.Pose.MultiplyPoint(position), extendType);
            var knotDesc = _CameraPathWidget.Path.LastPlacedKnotInfo;
            var rot = rotation * Vector3.forward;
            rot = _CameraPathWidget.Canvas.Pose.rotation * rot; // convert to canvas space
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                new ModifyPositionKnotCommand(_CameraPathWidget.Path, knotDesc, smoothing, rot, final: true)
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
        [LuaSafe]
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
        [LuaSafe]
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
        [LuaSafe]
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
        [LuaSafe]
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
        [LuaSafe]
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
        [LuaSafe]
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
