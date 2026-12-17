using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A position, rotation, speed, or field-of-view knot on a camera path")]
    [MoonSharpUserData]
    public class CameraPathKnotApiWrapper
    {
        [MoonSharpHidden] public CameraPathKnot _Knot;
        [MoonSharpHidden] public CameraPathWidget _CameraPathWidget;

        public CameraPathKnotApiWrapper(CameraPathKnot knot, CameraPathWidget cameraPathWidget)
        {
            _Knot = knot;
            _CameraPathWidget = cameraPathWidget;
        }

        private CameraPath Path => _CameraPathWidget.Path;

        private KnotDescriptor PositionDescriptor(CameraPathPositionKnot knot)
        {
            int index = Path.PositionKnots.IndexOf(knot);
            if (index < 0) throw new ScriptRuntimeException("This position knot is no longer on the path.");
            return new KnotDescriptor { knot = knot, positionKnotIndex = index };
        }

        private void MoveAlongPath(PathT target, Quaternion rotation)
        {
            if (Path.NumPositionKnots < 2) return;
            target.Clamp(Path.NumPositionKnots);
            if (_Knot.PathT.Equals(target) && _Knot.transform.rotation == rotation) return;
            var desc = new KnotDescriptor { knot = _Knot, pathT = target };
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                new MoveConstrainedKnotCommand(Path, desc, rotation, final: true));
        }

        private void RefreshPath()
        {
            _Knot.RefreshVisuals();
            if (_Knot.KnotType == CameraPathKnot.Type.Rotation)
            {
                Path.RefreshRotationKnotPolarities();
            }
            Path.RefreshEntirePath();
        }

        [LuaDocsDescription("The knot type: Position, Rotation, Speed, Fov, or Invalid")]
        public string type => _Knot.KnotType.ToString();

        [LuaDocsDescription("The knot's transform")]
        public TrTransform transform
        {
            get => _CameraPathWidget.Canvas.Pose.inverse * TrTransform.FromTransform(_Knot.transform);
            set
            {
                var tr = _CameraPathWidget.Canvas.Pose * value;
                if (Path.belongsToAnimation)
                {
                    if (_Knot.transform.position == tr.translation && _Knot.transform.rotation == tr.rotation) return;
                    if (_Knot is CameraPathPositionKnot knot)
                    {
                        SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                            new MovePositionKnotCommand(Path, PositionDescriptor(knot), tr, final: true));
                    }
                    else
                    {
                        var target = _Knot.PathT;
                        if (_Knot.transform.position != tr.translation &&
                            !Path.ProjectPositionOnToPath(tr.translation, out target, out _))
                            throw new ScriptRuntimeException("A constrained knot must stay on its path.");
                        MoveAlongPath(target, tr.rotation);
                    }
                    return;
                }
                _Knot.transform.position = tr.translation;
                _Knot.transform.rotation = tr.rotation;
                RefreshPath();
            }
        }

        [LuaDocsDescription("The knot's position")]
        public Vector3 position
        {
            get => transform.translation;
            set => transform = TrTransform.TR(value, transform.rotation);
        }

        [LuaDocsDescription("The knot's rotation")]
        public Quaternion rotation
        {
            get => transform.rotation;
            set => transform = TrTransform.TR(transform.translation, value);
        }

        [LuaDocsDescription("The knot's time along the camera path")]
        public float pathT
        {
            get => _Knot is CameraPathPositionKnot positionKnot
                ? Path.PositionKnots.IndexOf(positionKnot)
                : _Knot.PathT.T;
            set
            {
                if (_Knot.KnotType == CameraPathKnot.Type.Position) return;
                if (!float.IsFinite(value)) throw new ScriptRuntimeException("Expected a finite path position.");
                if (Path.belongsToAnimation)
                {
                    MoveAlongPath(new PathT(value), _Knot.transform.rotation);
                    return;
                }
                _Knot.PathT = new PathT(value);
                Path.SortKnotList(_Knot.KnotType);
                _Knot.SetPosition(Path.GetPosition(_Knot.PathT));
                RefreshPath();
            }
        }

        [LuaDocsDescription("Position-knot tangent magnitude. Returns 0 for non-position knots")]
        public float tangent
        {
            get => _Knot is CameraPathPositionKnot knot ? knot.TangentMagnitude : 0;
            set
            {
                if (_Knot is CameraPathPositionKnot knot)
                {
                    if (Path.belongsToAnimation)
                    {
                        if (!float.IsFinite(value) || value < 0f)
                            throw new ScriptRuntimeException("Expected a finite non-negative tangent magnitude.");
                        if (value == knot.TangentMagnitude) return;
                        SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                            new ModifyPositionKnotCommand(Path, PositionDescriptor(knot), value,
                                knot.transform.forward, final: true));
                        return;
                    }
                    knot.TangentMagnitude = value;
                    RefreshPath();
                }
            }
        }

        [LuaDocsDescription("Speed-knot camera speed. Returns the sampled path speed for non-speed knots")]
        public float speed
        {
            get => _Knot is CameraPathSpeedKnot knot ? knot.CameraSpeed : Path.GetSpeed(_Knot.PathT);
            set
            {
                if (_Knot is CameraPathSpeedKnot knot)
                {
                    if (!float.IsFinite(value)) throw new ScriptRuntimeException("Expected a finite camera setting.");
                    float target = knot.ToSpeedValue(value);
                    if (target == knot.SpeedValue) return;
                    SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                        new ModifySpeedKnotCommand(knot, target, final: true, showCameraPaths: false));
                }
            }
        }

        [LuaDocsDescription("FOV-knot camera field of view. Returns the sampled path FOV for non-FOV knots")]
        public float fov
        {
            get => _Knot is CameraPathFovKnot knot ? knot.CameraFov : Path.GetFov(_Knot.PathT);
            set
            {
                if (_Knot is CameraPathFovKnot knot)
                {
                    if (!float.IsFinite(value)) throw new ScriptRuntimeException("Expected a finite camera setting.");
                    float target = knot.ToFovValue(value);
                    if (target == knot.FovValue) return;
                    SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                        new ModifyFovKnotCommand(knot, target, final: true, showCameraPaths: false));
                }
            }
        }
    }
}
