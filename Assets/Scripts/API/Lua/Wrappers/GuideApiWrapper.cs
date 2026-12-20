using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A guide widget")]
    [MoonSharpUserData]
    public class GuideApiWrapper
    {
        public StencilWidget _StencilWidget;

        public GuideApiWrapper(StencilWidget widget)
        {
            _StencilWidget = widget;
        }

        [LuaDocsDescription("The index of the active widget")]
        [LuaSafe]
        public int index => WidgetManager.m_Instance.GetActiveWidgetIndex(_StencilWidget);

        [LuaDocsDescription("Returns a string representation of the Guide")]
        [LuaDocsReturnValue("A string representation of the Guide")]
        [LuaSafe]
        public override string ToString()
        {
            return $"Guide({_StencilWidget})";
        }

        [LuaDocsDescription("The layer the guide is on")]
        [LuaSafe]
        public LayerApiWrapper layer
        {
            get => _StencilWidget != null ? new LayerApiWrapper(_StencilWidget.Canvas) : null;
            [LuaSafe]
            set => _StencilWidget.SetCanvas(value._CanvasScript);
        }

        [LuaDocsDescription("The group this guide is part of")]
        [LuaSafe]
        public GroupApiWrapper group
        {
            get => _StencilWidget != null ? new GroupApiWrapper(_StencilWidget.Group, layer._CanvasScript) : null;
            [LuaSafe]
            set => _StencilWidget.Group = value._Group;
        }

        [LuaDocsDescription("The transform of the Guide Widget")]
        [LuaSafe]
        public TrTransform transform
        {
            get => App.Scene.MainCanvas.AsCanvas[_StencilWidget.transform];
            [LuaSafe]
            set
            {
                value = App.Scene.Pose * value;
                App.Scene.ActiveCanvas.AsCanvas[_StencilWidget.transform] = value;
            }
        }

        [LuaDocsDescription("The dimensions of the Guide Widget")]
        [LuaSafe]
        public Vector3 dimensions
        {
            get => _StencilWidget.CustomDimension;
            [LuaSafe]
            set
            {
                _StencilWidget.CustomDimension = value;
            }
        }

        [LuaDocsDescription("The type of the Guide Widget")]
        [LuaSafe]
        public string guideType
        {
            get => _StencilWidget.Type.ToString();
        }

        [LuaDocsDescription("The 3D position of the Guide Widget")]
        [LuaSafe]
        public Vector3 position
        {
            get => transform.translation;
            [LuaSafe]
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription("The 3D orientation of the Guide Widget")]
        [LuaSafe]
        public Quaternion rotation
        {
            get => transform.rotation;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the Guide Widget")]
        [LuaSafe]
        public float scale
        {
            get => transform.scale;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription("Creates a new cube guide with a default size using the transform for position and orientation")]
        [LuaDocsExample("myGuide = Guide:NewCube(Transform:New(0, 5, 2))")]
        [LuaDocsParameter("transform", "The transform of the Guide Widget")]
        [LuaDocsReturnValue("A new cube guide")]
        [LuaSafe]
        public static GuideApiWrapper NewCube(TrTransform transform) => _Add(StencilType.Cube, transform);

        [LuaDocsDescription("Creates a new sphere guide with a default size using the transform for position and orientation")]
        [LuaDocsExample("myGuide = Guide:NewSphere(Transform:New(0, 5, 2))")]
        [LuaDocsParameter("transform", "The transform of the Guide Widget")]
        [LuaDocsReturnValue("A new sphere guide")]
        [LuaSafe]
        public static GuideApiWrapper NewSphere(TrTransform transform) => _Add(StencilType.Sphere, transform);

        [LuaDocsDescription("Creates a new capsule guide with a default size using the transform for position and orientation")]
        [LuaDocsExample("myGuide = Guide:NewCapsule(Transform:New(0, 5, 2))")]
        [LuaDocsParameter("transform", "The transform of the Guide Widget")]
        [LuaDocsReturnValue("A new capsule guide")]
        [LuaSafe]
        public static GuideApiWrapper NewCapsule(TrTransform transform) => _Add(StencilType.Capsule, transform);

        [LuaDocsDescription("Creates a new plane guide with a default size using the transform for position and orientation")]
        [LuaDocsExample("myGuide = Guide:NewPlane(Transform:New(0, 5, 2))")]
        [LuaDocsParameter("transform", "The transform of the Guide Widget")]
        [LuaDocsReturnValue("A new plane guide")]
        [LuaSafe]
        public static GuideApiWrapper NewPlane(TrTransform transform) => _Add(StencilType.Plane, transform);

        [LuaDocsDescription("Creates a new ellipsoid guide with a default size using the transform for position and orientation")]
        [LuaDocsExample("myGuide = Guide:NewEllipsoid(Transform:New(0, 5, 2))")]
        [LuaDocsParameter("transform", "The transform of the Guide Widget")]
        [LuaDocsReturnValue("A new ellipsoid guide")]
        [LuaSafe]
        public static GuideApiWrapper NewEllipsoid(TrTransform transform) => _Add(StencilType.Ellipsoid, transform);

        [LuaDocsDescription(@"Creates a new custom guide from a 3d model. Note that custom guides have to be convex so your model will be ""wrapped"" as a convex hull")]
        [LuaDocsExample("myGuide = Guide:NewCustom(Transform:New(0, 5, 2), myModel)")]
        [LuaDocsParameter("transform", "The transform of the Guide Widget")]
        [LuaDocsParameter("model", "The Model to use for the custom guide")]
        [LuaDocsReturnValue("A new custom guide based on the convex hull of the model")]
        [LuaSafe]
        public static GuideApiWrapper NewCustom(TrTransform transform, ModelApiWrapper model)
        {
            var guide = _Add(StencilType.Custom, transform);
            var customGuide = guide._StencilWidget as CustomStencil;
            if (customGuide == null) return null;
            customGuide.SetCustomStencil(model._ModelWidget.Model.GetMeshes().First().mesh);
            customGuide.SetColliderScale(model._ModelWidget.InitSize_CS);
            return guide;
        }

        [LuaDocsDescription("Adds the guide to the current selection")]
        [LuaDocsExample("myGuide:Select()")]
        [LuaSafe]
        public void Select() => ApiMethods.SelectWidget(_StencilWidget);

        [LuaDocsDescription("Removes the guide from the current selection")]
        [LuaDocsExample("myGuide:Deselect()")]
        [LuaSafe]
        public void Deselect() => ApiMethods.DeselectWidget(_StencilWidget);

        [LuaDocsDescription("Deletes the guide")]
        [LuaDocsExample("myGuide:Delete()")]
        [LuaSafe]
        public void Delete() => ApiMethods.DeleteWidget(_StencilWidget);

        [LuaDocsDescription("Scales the guide (scale can be non-uniform as some guide types can be stretched)")]
        [LuaDocsExample("myGuide:Scale(Vector3:New(2, 0, 0))")]
        [LuaDocsParameter("scale", "The scale vector for scaling the Guide Widget")]
        [LuaSafe]
        public void Scale(Vector3 scale) => SketchMemoryScript.m_Instance.PerformAndRecordCommand(
            new MoveWidgetCommand(_StencilWidget, _StencilWidget.LocalTransform, scale));

        [LuaDocsDescription("")]
        [LuaDocsExample("myGuide:ClosestPoint(Vector3:New(2, 3, 4))")]
        [LuaDocsParameter("point", "")]
        [LuaSafe]
        public TransformApiWrapper ClosestPoint(Vector3 point)
        {
            _StencilWidget.FindClosestPointOnSurface(point, out Vector3 closestPoint, out Vector3 normal);
            Quaternion rotation = Quaternion.LookRotation(Vector3.up, normal);
            return new TransformApiWrapper(closestPoint, rotation);
        }

        [LuaDocsDescription("Sample the guide surface from a direction in guide space. Returns an active-layer point.")]
        [LuaSafe]
        public Vector3 SurfacePoint(Vector3 direction)
        {
            var guide = _StencilWidget.transform;
            var outside = guide.position + guide.rotation * direction.normalized * guide.lossyScale.magnitude;
            _StencilWidget.FindClosestPointOnSurface(outside, out var point, out _);
            return App.Scene.ActiveCanvas.Pose.inverse * point;
        }

        private static GuideApiWrapper _Add(StencilType type, TrTransform tr)
        {
            var cmd = new CreateWidgetCommand(WidgetManager.m_Instance.GetStencilPrefab(type), tr, forceTransform: true);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
            var widget = cmd.Widget as StencilWidget;
            return new GuideApiWrapper(widget);
        }
    }
}
