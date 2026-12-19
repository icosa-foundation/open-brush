using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A 3D model widget")]
    [MoonSharpUserData]
    public class ModelApiWrapper
    {

        public ModelWidget _ModelWidget;

        public ModelApiWrapper(ModelWidget widget)
        {
            _ModelWidget = widget;
        }

        [LuaDocsDescription(@"The index of the active Model Widget")]
        [LuaSafe]
        public int index => WidgetManager.m_Instance.GetActiveWidgetIndex(_ModelWidget);

        [LuaSafe]
        public override string ToString()
        {
            return $"Model({_ModelWidget})";
        }

        [LuaDocsDescription("The layer the model is on")]
        [LuaSafe]
        public LayerApiWrapper layer
        {
            get => _ModelWidget != null ? new LayerApiWrapper(_ModelWidget.Canvas) : null;
            [LuaSafe]
            set => ApiMethods.MoveWidgetToLayer(_ModelWidget, value._CanvasScript);
        }

        [LuaDocsDescription("The group this model is part of")]
        [LuaSafe]
        public GroupApiWrapper group
        {
            get => _ModelWidget != null ? new GroupApiWrapper(_ModelWidget.Group, layer._CanvasScript) : null;
            [LuaSafe]
            set => _ModelWidget.Group = value._Group;
        }

        [LuaDocsDescription(@"The transformation of the Model Widget")]
        [LuaSafe]
        public TrTransform transform
        {
            get => ApiMethods.GetWidgetTransform(_ModelWidget);
            [LuaSafe]
            set
            {
                ApiMethods.SetWidgetTransform(_ModelWidget, value);
            }
        }

        [LuaDocsDescription(@"The 3D position of the Model Widget")]
        [LuaSafe]
        public Vector3 position
        {
            get => transform.translation;
            [LuaSafe]
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription(@"The 3D orientation of the Model Widget")]
        [LuaSafe]
        public Quaternion rotation
        {
            get => transform.rotation;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription(@"The scale of the Model Widget")]
        [LuaSafe]
        public float scale
        {
            get => transform.scale;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription(@"Imports a new model from the MediaLibrary/Models folder")]
        [LuaDocsExample(@"Model:Import(""Andy.obj"")")]
        [LuaDocsParameter(@"filename", "The filename of the model to be imported")]
        [LuaDocsReturnValue(@"Returns the Model instance")]
        public static ModelApiWrapper Import(string filename) => new(ApiMethods.ImportModel(filename));

        [LuaDocsDescription(@"Adds this model to the current selection")]
        [LuaDocsExample(@"myModel:Select()")]
        [LuaSafe]
        public void Select() => ApiMethods.SelectWidget(_ModelWidget);

        [LuaDocsDescription("Removes the model from the current selection")]
        [LuaDocsExample("myModel:Deselect()")]
        [LuaSafe]
        public void Deselect() => ApiMethods.DeselectWidget(_ModelWidget);

        [LuaDocsDescription(@"Deletes this model")]
        [LuaDocsExample(@"myModel:Delete()")]
        [LuaSafe]
        public void Delete() => ApiMethods.DeleteWidget(_ModelWidget);
    }
}
