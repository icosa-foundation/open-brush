using System.Collections;
using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A layer in the current sketch")]
    [MoonSharpUserData]
    public class LayerApiWrapper
    {
        public CanvasScript _CanvasScript;

        public LayerApiWrapper()
        {
            ApiMethods.AddLayer();
            _CanvasScript = App.Scene.ActiveCanvas;
        }

        public LayerApiWrapper(CanvasScript canvasScript)
        {
            _CanvasScript = canvasScript;
        }

        [LuaDocsDescription("All the strokes on this layer")]
        [LuaSafe]
        public StrokeListApiWrapper strokes
        {
            get
            {
                var batches = _CanvasScript.BatchManager.AllBatches();
                var subsets = batches.SelectMany(x => x.m_Groups);
                // Only supports batched brush stroke - which is all we use now
                var preview = SketchControlsScript.m_Instance.StrokePreview;
                return new StrokeListApiWrapper(subsets.Select(x => x.m_Stroke).Where(x =>
                    x?.m_Type == Stroke.Type.BatchedBrushStroke && !preview.IsGenerated(x) &&
                    (x.IsGeometryEnabled || preview.IsHidden(x))).ToList());
            }
        }

        [LuaDocsDescription("All the images on this layer")]
        [LuaSafe]
        public ImageListApiWrapper images
        {
            get
            {
                var imageWidgets = _CanvasScript.transform.GetComponentsInChildren<ImageWidget>().Where(w => w.gameObject.activeSelf);
                return new ImageListApiWrapper(imageWidgets.ToList());
            }
        }

        [LuaDocsDescription("Sets whether or not individual strokes on this layer can be animated via ")]
        [LuaSafe]
        public bool allowStrokeAnimation
        {
            get => _CanvasScript.BatchManager.OneStrokePerBatch;
            [LuaSafe]
            set => _CanvasScript.BatchManager.OneStrokePerBatch = value;
        }

        [LuaDocsDescription("All the videos on this layer")]
        [LuaSafe]
        public VideoListApiWrapper videos
        {
            get
            {
                var videoWidgets = _CanvasScript.transform.GetComponentsInChildren<VideoWidget>().Where(w => w.gameObject.activeSelf);
                return new VideoListApiWrapper(videoWidgets.ToList());
            }
        }

        [LuaDocsDescription("All the models on this layer")]
        [LuaSafe]
        public ModelListApiWrapper models
        {
            get
            {
                var modelWidgets = _CanvasScript.transform.GetComponentsInChildren<ModelWidget>().Where(w => w.gameObject.activeSelf);
                return new ModelListApiWrapper(modelWidgets.ToList());
            }
        }

        [LuaDocsDescription("All the guides on this layer")]
        [LuaSafe]
        public GuideListApiWrapper guides
        {
            get
            {
                var guideWidgets = _CanvasScript.transform.GetComponentsInChildren<StencilWidget>().Where(w => w.gameObject.activeSelf);
                return new GuideListApiWrapper(guideWidgets.ToList());
            }
        }

        [LuaDocsDescription("All the camera paths on this layer")]
        [LuaSafe]
        public CameraPathListApiWrapper cameraPaths
        {
            get
            {
                var cameraPathWidgets = _CanvasScript.transform.GetComponentsInChildren<CameraPathWidget>().Where(w => w.gameObject.activeSelf);
                return new CameraPathListApiWrapper(cameraPathWidgets.ToList());
            }
        }

        [LuaDocsDescription("All the groups on this layer")]
        [LuaSafe]
        public GroupListApiWrapper groups
        {
            get
            {
                var tags = new HashSet<SketchGroupTag>();
                tags.UnionWith(strokes._Strokes.Select(x => x.Group));
                tags.UnionWith(images._Images.Select(x => x.Group));
                tags.UnionWith(videos._Videos.Select(x => x.Group));
                tags.UnionWith(models._Models.Select(x => x.Group));
                tags.UnionWith(guides._Guides.Select(x => x.Group));
                tags.UnionWith(cameraPaths._CameraPaths.Select(x => x.Group));
                var groups = tags.Select(x => new GroupApiWrapper(x, _CanvasScript)).ToList();
                return new GroupListApiWrapper(groups);
            }
        }

        [LuaDocsDescription("Gets the index of the layer in the layer canvases")]
        [LuaSafe]
        public int index => App.Scene.LayerCanvases.ToList().IndexOf(_CanvasScript);

        [LuaDocsDescription("The name shown in the Layers panel")]
        [LuaSafe]
        public string name => _CanvasScript.name;

        [LuaDocsDescription("Whether the layer is visible, independent of which layer is selected for editing")]
        [LuaSafe]
        public bool visible => App.Scene.IsLayerVisible(_CanvasScript);

        [LuaDocsDescription("Whether the layer contains interaction triggers, including on hidden layers")]
        [LuaSafe]
        public bool hasTriggers => _CanvasScript.GetComponentsInChildren<TriggerWidgetBase>(true)
            .Any(trigger => trigger.gameObject.activeSelf);

        [LuaDocsDescription("Creates a new layer")]
        [LuaDocsExample(@"myLayer = Layer:New()")]
        [LuaDocsReturnValue("The new layer")]
        [LuaSafe]
        public static LayerApiWrapper New()
        {
            var instance = new LayerApiWrapper();
            return instance;
        }

        [LuaDocsDescription("Returns a string that represents the current layer")]
        [LuaDocsReturnValue("A string that represents the current layer")]
        [LuaSafe]
        public override string ToString()
        {
            return $"Layer({_CanvasScript.name})";
        }

        [LuaDocsDescription("Is the layer the active layer. Making another layer inactive will make the main layer the active layer again.")]
        [LuaSafe]
        public bool active
        {
            get => App.Scene.ActiveCanvas == _CanvasScript;
            [LuaSafe]
            set
            {
                if (value)
                {
                    App.Scene.ActiveCanvas = _CanvasScript;
                }
                else if (active) // Only switch to the main layer if this layer already is the active layer
                {
                    App.Scene.ActiveCanvas = App.Scene.MainCanvas;
                }
            }
        }

        [LuaDocsDescription("The transform of the layer")]
        [LuaSafe]
        public TrTransform transform
        {
            get => _CanvasScript.LocalPose;
            [LuaSafe]
            set => _CanvasScript.LocalPose = value;
        }

        [LuaDocsDescription("The 3D position of the Layer (specifically the position of it's anchor point")]
        [LuaSafe]
        public Vector3 position
        {
            get => transform.translation;
            [LuaSafe]
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        // Stroke bounds are canvas-local. Use widget anchors in the same space,
        // excluding the controls themselves and avoiding an implicit point at the origin.
        private Vector3 ArtworkCenter()
        {
            var bounds = _CanvasScript.GetCanvasBoundingBox(onlyActive: true);
            bool hasContent = bounds.size != Vector3.zero;
            foreach (var widget in WidgetManager.m_Instance.GetAllUnselectedActiveWidgets(_CanvasScript))
            {
                if (widget is TriggerWidgetBase || widget.Canvas != _CanvasScript) { continue; }
                var point = _CanvasScript.transform.InverseTransformPoint(widget.transform.position);
                if (!hasContent) { bounds = new Bounds(point, Vector3.zero); }
                else { bounds.Encapsulate(point); }
                hasContent = true;
            }
            return bounds.center;
        }

        [LuaDocsDescription("Centre of the strokes and widget anchors in sketch space")]
        [LuaSafe]
        public Vector3 center => transform * ArtworkCenter();

        [LuaDocsDescription("Centre of the artwork using the layer pose at the start of View Only")]
        [LuaSafe]
        public Vector3 startCenter => SketchControlsScript.m_Instance.EntryLayerPose(_CanvasScript) * ArtworkCenter();

        [LuaDocsDescription("Whether the layer is moving in View Only")]
        [LuaSafe]
        public bool moving => SketchControlsScript.m_Instance.IsLayerMoving(_CanvasScript);

        [LuaDocsDescription("Move the artwork centre and rotate around it in View Only. Duration is in seconds.")]
        [LuaSafe]
        public void AnimateTo(Vector3 center, Quaternion rotation, float seconds)
        {
            SketchControlsScript.m_Instance.AnimateLayer(_CanvasScript, ArtworkCenter(), center, rotation, seconds);
        }

        [LuaDocsDescription("Turn around a fixed point in sketch space in View Only. Duration is in seconds.")]
        [LuaSafe]
        public void RotateAround(Vector3 pivot, Quaternion turn, float seconds)
        {
            var localPivot = transform.inverse * pivot;
            SketchControlsScript.m_Instance.AnimateLayer(_CanvasScript, localPivot, pivot, turn * rotation, seconds);
        }

        [LuaDocsDescription("The rotation of the layer in 3D space")]
        [LuaSafe]
        public Quaternion rotation
        {
            get => transform.rotation;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the layer")]
        [LuaSafe]
        public float scale
        {
            get => transform.scale;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription("Selects all strokes and widgets on this layer")]
        [LuaDocsExample("myLayer:SelectAll()")]
        [LuaSafe]
        public static void SelectAll() => SelectionManager.m_Instance.SelectAll(App.ActiveCanvas);

        [LuaDocsDescription("Move the pivot point of the layer to the average center of it's contents")]
        [LuaDocsExample(@"myLayer:CenterPivot()")]
        [LuaSafe]
        public void CenterPivot() => _CanvasScript.CenterPivot();

        [LuaDocsDescription("Shows a visible widget indicating the pivot point of the layer")]
        [LuaDocsExample(@"myLayer:ShowPivot()")]
        [LuaSafe]
        public void ShowPivot() => _CanvasScript.ShowGizmo();

        [LuaDocsDescription("Hides the visible widget indicating the pivot point of the layer")]
        [LuaDocsExample(@"myLayer:HidePivot()")]
        [LuaSafe]
        public void HidePivot() => _CanvasScript.HideGizmo();

        [LuaDocsDescription("Deletes all content from the layer")]
        [LuaDocsExample(@"myLayer:Clear()")]
        [LuaSafe]
        public void Clear()
        {
            ClearLayerCommand cmd = new ClearLayerCommand(_CanvasScript);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
        }

        [LuaDocsDescription("Deletes the layer and all it's content")]
        [LuaDocsExample(@"myLayer:Delete()")]
        [LuaSafe]
        public void Delete()
        {
            DeleteLayerCommand cmd = new DeleteLayerCommand(_CanvasScript);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
        }

        [LuaDocsDescription("Combines this layer and the one above it. If this layer is the first layer do nothing")]
        [LuaDocsReturnValue("The layer that contains the combined content")]
        [LuaDocsExample(@"combinedLayer = myLayer:Squash()")]
        [LuaSafe]
        public LayerApiWrapper Squash()
        {
            int destinationIndex = index - 1;
            if (destinationIndex >= 0)
            {
                return _SquashTo(SketchApiWrapper.layers[destinationIndex]);
            }
            return this;
        }

        [LuaDocsDescription("Combines this layer with the specified layer")]
        [LuaDocsParameter("destinationLayer", "The destination layer")]
        [LuaDocsExample(@"myLayer:SquashTo(otherLayer)")]
        [LuaSafe]
        public void SquashTo(LayerApiWrapper destinationLayer)
        {
            _SquashTo(destinationLayer);
        }

        private LayerApiWrapper _SquashTo(LayerApiWrapper destinationLayer)
        {
            SquashLayerCommand cmd = new SquashLayerCommand(
                _CanvasScript,
                destinationLayer._CanvasScript
            );
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
            return destinationLayer;
        }

        [LuaDocsDescription("Shows the layer")]
        [LuaDocsExample(@"myLayer:Show()")]
        [LuaSafe]
        public void Show()
        {
            App.Scene.ShowLayer(_CanvasScript);
        }

        [LuaDocsDescription("Hides the layer")]
        [LuaDocsExample(@"myLayer:Hide()")]
        [LuaSafe]
        public void Hide()
        {
            App.Scene.HideLayer(_CanvasScript);
        }

        private IEnumerable<Batch> _GetBatches(BrushDescriptor desc)
        {
            return _CanvasScript.BatchManager.AllBatches().Where(b => b.Brush == desc);
        }

        private BrushDescriptor _GetDesc(string brushType)
        {
            return ApiMethods.LookupBrushDescriptor(brushType);
        }

        [LuaDocsDescription("Hides the section of the each batch of strokes that is outside the specified range. Affects all strokes on this layer with this brush type")]
        [LuaDocsParameter("brushType", "Only strokes of this brush type will be affected")]
        [LuaDocsParameter("clipStart", "The amount of the stroke to hide from the start (0-1)")]
        [LuaDocsParameter("clipEnd", "The amount of the stroke to hide from the end (0-1)")]
        [LuaDocsExample("myLayer:SetShaderClipping(0.1, 0.9)")]
        [LuaSafe]
        public void SetShaderClipping(float clipStart, float clipEnd)
        {
            foreach (var batch in _CanvasScript.BatchManager.AllBatches())
            {
                float startIndex = clipStart * batch.Geometry.NumVerts;
                float endIndex = clipEnd * batch.Geometry.NumVerts;
                batch.InstantiatedMaterial.EnableKeyword("SHADER_SCRIPTING_ON");
                batch.InstantiatedMaterial.SetFloat("_ClipStart", startIndex);
                batch.InstantiatedMaterial.SetFloat("_ClipEnd", endIndex);
            }
        }

        [LuaDocsDescription("Hides the section of the each batch of strokes that is outside the specified range. Affects all strokes on this layer with this brush type")]
        [LuaDocsParameter("brushType", "Only strokes of this brush type will be affected")]
        [LuaDocsParameter("clipStart", "The amount of the stroke to hide from the start (0-1)")]
        [LuaDocsParameter("clipEnd", "The amount of the stroke to hide from the end (0-1)")]
        [LuaDocsExample("myLayer:SetShaderClipping(\"Ink\", 0.1, 0.9)")]
        [LuaSafe]
        public void SetShaderClipping(string brushType, float clipStart, float clipEnd)
        {
            var desc = _GetDesc(brushType);
            if (desc == null || !desc.Material.HasFloat("_ClipStart") || !desc.Material.HasFloat("_ClipEnd"))
            {
                foreach (var batch in _GetBatches(desc))
                {
                    float startIndex = clipStart * batch.Geometry.NumVerts;
                    float endIndex = clipEnd * batch.Geometry.NumVerts;
                    batch.InstantiatedMaterial.EnableKeyword("SHADER_SCRIPTING_ON");
                    batch.InstantiatedMaterial.SetFloat("_ClipStart", startIndex);
                    batch.InstantiatedMaterial.SetFloat("_ClipEnd", endIndex);
                }
            }
        }

        [LuaDocsDescription("Changes a shader float parameter. Affects all strokes on this layer")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("value", "The new value")]
        [LuaDocsExample("myLayer:SetShaderFloat(\"_EmissionGain\", 0.5)")]
        [LuaSafe]
        public void SetShaderFloat(string parameter, float value)
        {
            foreach (var batch in _CanvasScript.BatchManager.AllBatches())
            {
                if (ApiManager.ParameterRequiresScriptingKeyword(parameter))
                {
                    batch.InstantiatedMaterial.EnableKeyword("SHADER_SCRIPTING_ON");
                }
                if (!batch.InstantiatedMaterial.HasFloat(parameter)) continue;
                batch.InstantiatedMaterial.SetFloat(parameter, value);
            }
        }

        [LuaDocsDescription("Changes a shader float parameter. Affects all strokes on this layer with this brush type")]
        [LuaDocsParameter("brushType", "Only strokes of this brush type will be affected")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("value", "The new value")]
        [LuaDocsExample("myLayer:SetShaderFloat(\"Light\", \"_EmissionGain\", 0.5)")]
        [LuaSafe]
        public void SetShaderFloat(string brushType, string parameter, float value)
        {
            var desc = _GetDesc(brushType);
            if (desc == null || !desc.Material.HasFloat(parameter)) return;
            foreach (var batch in _GetBatches(desc))
            {
                if (ApiManager.ParameterRequiresScriptingKeyword(parameter))
                {
                    batch.InstantiatedMaterial.EnableKeyword("SHADER_SCRIPTING_ON");
                }
                batch.InstantiatedMaterial.SetFloat(parameter, value);
            }
        }

        [LuaDocsDescription("Changes a shader color parameter. Affects all strokes on this layer")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("color", "The new color")]
        [LuaDocsExample("myLayer:SetShaderColor(\"_TintColor\", Color.red)")]
        [LuaSafe]
        public void SetShaderColor(string parameter, ColorApiWrapper color)
        {
            foreach (var batch in _CanvasScript.BatchManager.AllBatches())
            {
                if (!batch.InstantiatedMaterial.HasColor(parameter)) continue;
                batch.InstantiatedMaterial.SetColor(parameter, color._Color);
            }
        }

        [LuaDocsDescription("Changes a shader color parameter. Affects all strokes on this layer with this brush type")]
        [LuaDocsParameter("brushType", "Only strokes of this brush type will be affected")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("color", "The new color")]
        [LuaDocsExample("myLayer:SetShaderColor(\"Embers\", \"_TintColor\", Color.red)")]
        [LuaSafe]
        public void SetShaderColor(string brushType, string parameter, ColorApiWrapper color)
        {
            var desc = _GetDesc(brushType);
            if (_GetDesc(brushType) == null || !_GetDesc(brushType).Material.HasColor(parameter)) return;
            foreach (var batch in _GetBatches(desc))
            {
                batch.InstantiatedMaterial.SetColor(parameter, color._Color);
            }
        }


        [LuaDocsDescription("Changes a shader texture parameter. Affects all strokes on this layer")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("image", "The new image to use as a texture")]
        [LuaDocsExample("myLayer:SetShaderTexture(\"_MainTex\", myImage)")]
        [LuaSafe]
        public void SetShaderTexture(string parameter, ImageApiWrapper image)
        {
            foreach (var batch in _CanvasScript.BatchManager.AllBatches())
            {
                if (!batch.InstantiatedMaterial.HasTexture(parameter)) continue;
                batch.InstantiatedMaterial.SetTexture(parameter, image._ImageWidget.ReferenceImage.FullSize);
            }
        }

        [LuaDocsDescription("Changes a shader texture parameter. Affects all strokes on this layer with this brush type")]
        [LuaDocsParameter("brushType", "Only strokes of this brush type will be affected")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("image", "The new image to use as a texture")]
        [LuaDocsExample("myLayer:SetShaderTexture(\"Ink\", \"_MainTex\", myImage)")]
        [LuaSafe]
        public void SetShaderTexture(string brushType, string parameter, ImageApiWrapper image)
        {
            var desc = _GetDesc(brushType);
            if (_GetDesc(brushType) == null || !_GetDesc(brushType).Material.HasTexture(parameter)) return;
            foreach (var batch in _GetBatches(desc))
            {
                batch.InstantiatedMaterial.SetTexture(parameter, image._ImageWidget.ReferenceImage.FullSize);
            }
        }

        [LuaDocsDescription("Changes a shader vector parameter. Affects all strokes on this layer")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("x", "The new x value")]
        [LuaDocsParameter("y", "The new y value")]
        [LuaDocsParameter("z", "The new z value")]
        [LuaDocsParameter("w", "The new w value")]
        [LuaDocsExample("myLayer:SetShaderVector(\"_TimeOverrideValue\", 0.5, 0, 0, 0)")]
        [LuaSafe]
        public void SetShaderVector(string parameter, float x, float y = 0, float z = 0, float w = 0)
        {
            foreach (var batch in _CanvasScript.BatchManager.AllBatches())
            {
                if (!batch.InstantiatedMaterial.HasVector(parameter)) continue;
                batch.InstantiatedMaterial.SetVector(parameter, new Vector4(x, y, z, w));
            }
        }

        [LuaDocsDescription("Changes a shader vector parameter. Affects all strokes on this layer with this brush type")]
        [LuaDocsParameter("brushType", "Only strokes of this brush type will be affected")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("x", "The new x value")]
        [LuaDocsParameter("y", "The new y value")]
        [LuaDocsParameter("z", "The new z value")]
        [LuaDocsParameter("w", "The new w value")]
        [LuaDocsExample("myLayer:SetShaderVector(\"NeonPulse\", \"_TimeOverrideValue\", 0.5, 0, 0, 0)")]
        [LuaSafe]
        public void SetShaderVector(string brushType, string parameter, float x, float y = 0, float z = 0, float w = 0)
        {
            var desc = _GetDesc(brushType);
            if (_GetDesc(brushType) == null || !_GetDesc(brushType).Material.HasVector(parameter)) return;
            foreach (var batch in _GetBatches(desc))
            {
                batch.InstantiatedMaterial.SetVector(parameter, new Vector4(x, y, z, w));
            }
        }
    }
}
