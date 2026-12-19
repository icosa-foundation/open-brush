// Copyright 2026 The Open Brush Authors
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

using System;
using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("Mesh statistics for a runtime VOX model")]
    [MoonSharpUserData]
    public class VoxMeshStatsApiWrapper
    {
        [LuaDocsDescription("Mesh generation mode used")]
        [LuaSafe]
        public string mode { get; }

        [LuaDocsDescription("Number of mesh vertices")]
        [LuaSafe]
        public int vertexCount { get; }

        [LuaDocsDescription("Number of triangle indices")]
        [LuaSafe]
        public int triangleIndexCount { get; }

        [LuaDocsDescription("Mesh bounds center")]
        [LuaSafe]
        public Vector3 boundsCenter { get; }

        [LuaDocsDescription("Mesh bounds size")]
        [LuaSafe]
        public Vector3 boundsSize { get; }

        public VoxMeshStatsApiWrapper(string meshMode, Mesh mesh)
        {
            mode = meshMode;
            vertexCount = mesh.vertexCount;
            triangleIndexCount = mesh.triangles.Length;
            boundsCenter = mesh.bounds.center;
            boundsSize = mesh.bounds.size;
        }
    }

    [LuaDocsDescription("A runtime VOX model")]
    [MoonSharpUserData]
    public class VoxModelApiWrapper
    {
        [MoonSharpHidden] private readonly RuntimeVoxDocument m_Document;
        [MoonSharpHidden] private readonly VoxDocumentApiWrapper m_DocumentWrapper;
        [MoonSharpHidden] private readonly RuntimeVoxDocument.RuntimeModel m_Model;
        [MoonSharpHidden]
        public RuntimeVoxDocument.RuntimeModel _Model => isValid
            ? m_Model : throw new InvalidOperationException("This VOX model is no longer in its document.");

        [LuaDocsDescription("False while this model is removed; undo can restore the same model")]
        [LuaSafe]
        public bool isValid => m_Document.ContainsModel(m_Model) && m_DocumentWrapper.isValid;

        public VoxModelApiWrapper(
            RuntimeVoxDocument document,
            RuntimeVoxDocument.RuntimeModel model,
            VoxDocumentApiWrapper documentWrapper = null)
        {
            m_Document = document;
            m_Model = model;
            m_DocumentWrapper = documentWrapper ?? new VoxDocumentApiWrapper(document);
        }

        [LuaDocsDescription("The model name")]
        [LuaSafe]
        public string name => _Model.Name;

        [LuaDocsDescription("The zero-based model index within the containing document")]
        [LuaSafe]
        public int index
        {
            get
            {
                for (int i = 0; i < m_Document.Models.Count; i++)
                {
                    if (ReferenceEquals(m_Document.Models[i], m_Model))
                    {
                        return i;
                    }
                }

                return -1;
            }
        }

        [LuaDocsDescription("Number of voxels in this model")]
        [LuaSafe]
        public int voxelCount => _Model.Voxels.Count;

        [LuaDocsDescription("X size of the model in voxels")]
        [LuaSafe]
        public int sizeX => _Model.Size.x;

        [LuaDocsDescription("Y size of the model in voxels")]
        [LuaSafe]
        public int sizeY => _Model.Size.y;

        [LuaDocsDescription("Z size of the model in voxels")]
        [LuaSafe]
        public int sizeZ => _Model.Size.z;

        [LuaDocsDescription("The document containing this model")]
        [LuaSafe]
        public VoxDocumentApiWrapper document => m_DocumentWrapper;

        [LuaDocsDescription("The middle voxel coordinate, used as the anchor by PlaceAt")]
        [LuaSafe]
        public Vector3 centerVoxel => new Vector3(_Model.Size.x / 2, _Model.Size.y / 2, _Model.Size.z / 2);

        [LuaDocsDescription("The size of one voxel in canvas units")]
        [LuaSafe]
        public float voxelSize => Mathf.Abs(m_DocumentWrapper.GetSceneTransform().scale);

        [LuaDocsDescription("Places this model's middle voxel at a canvas position with the given voxel size")]
        [LuaDocsExample("model:PlaceAt(Brush.position, 0.1)")]
        [LuaSafe]
        public void PlaceAt(Vector3 canvasPosition, float voxelSize = 1f)
        {
            TrTransform transform = m_DocumentWrapper.GetSceneTransform();
            transform.scale = voxelSize;
            Vector3 modelCenter = VoxMeshBuilder.GetModelTransform(_Model) * centerVoxel;
            transform.translation = canvasPosition - transform.rotation *
                modelCenter * voxelSize;
            m_DocumentWrapper.SetTransform(transform);
        }

        [LuaDocsDescription("Returns the nearest voxel coordinate for a canvas position; it can be outside the model bounds")]
        [LuaSafe]
        public Vector3 CanvasToVoxel(Vector3 canvasPosition)
            => Vector3Int.RoundToInt(m_DocumentWrapper.GetModelTransform(_Model).inverse * canvasPosition);

        [LuaDocsDescription("Returns the canvas position of a voxel's center")]
        [LuaSafe]
        public Vector3 VoxelToCanvas(Vector3 voxelPosition)
            => m_DocumentWrapper.GetModelTransform(_Model) * voxelPosition;

        [LuaDocsDescription("Returns true when a canvas position maps to a cell inside this model's editable volume")]
        [LuaSafe]
        public bool ContainsAt(Vector3 canvasPosition)
            => _Model.IsInBounds(Vector3Int.RoundToInt(CanvasToVoxel(canvasPosition)));

        [LuaDocsDescription("Draws a model-aligned local voxel grid around a canvas position for this frame")]
        [LuaSafe]
        public void PreviewAt(Vector3 canvasPosition, Color color)
            => VoxEditPreviewRenderer.Draw(
                _Model,
                m_DocumentWrapper.GetModelTransform(_Model),
                canvasPosition,
                color);

        [MoonSharpHidden]
        internal void PreviewForTool(
            Vector3 canvasPosition,
            Color targetColor,
            Color guideColor,
            int brushSizeStep, bool allowOutside)
            => VoxEditPreviewRenderer.Draw(
                _Model,
                m_DocumentWrapper.GetModelTransform(_Model),
                canvasPosition,
                targetColor,
                guideColor,
                brushSizeStep, allowOutside);

        [LuaDocsDescription("Paints the voxel at a canvas position using an RGB color. Uses a matching diffuse palette entry or a compatible unused slot. Returns false outside the model, if unchanged, or if the palette is full.")]
        [LuaDocsExample("model:PaintAt(Brush.position, Brush.colorRgb)")]
        [LuaSafe]
        public bool PaintAt(Vector3 canvasPosition, Color color)
        {
            return m_DocumentWrapper.Mutate(() =>
            {
                Vector3Int cell = Vector3Int.RoundToInt(CanvasToVoxel(canvasPosition));
                if (!_Model.IsInBounds(cell)) return false;
                byte paletteIndex = m_Document.GetOrAddPaletteColor(color);
                return paletteIndex != 0 && _Model.AddOrUpdateVoxel(cell, paletteIndex);
            });
        }

        [LuaDocsDescription("Changes the color of an existing voxel at a canvas position. Returns false if the cell is empty, unchanged, or the palette is full; never creates a voxel.")]
        [LuaDocsExample("model:RecolorAt(Brush.position, Brush.colorRgb)")]
        [LuaSafe]
        public bool RecolorAt(Vector3 canvasPosition, Color color)
        {
            return m_DocumentWrapper.Mutate(() =>
            {
                Vector3Int cell = Vector3Int.RoundToInt(CanvasToVoxel(canvasPosition));
                if (!_Model.TryGetPaletteIndex(cell, out _)) return false;
                byte paletteIndex = m_Document.GetOrAddPaletteColor(color);
                return paletteIndex != 0 && _Model.AddOrUpdateVoxel(cell, paletteIndex);
            });
        }

        [LuaDocsDescription("Erases the voxel at a canvas position. Returns false if the cell is empty or outside the model.")]
        [LuaSafe]
        public bool EraseAt(Vector3 canvasPosition)
        {
            return m_DocumentWrapper.Mutate(() =>
            {
                Vector3Int cell = Vector3Int.RoundToInt(CanvasToVoxel(canvasPosition));
                return _Model.RemoveVoxel(cell);
            });
        }

        [LuaDocsDescription("Erases an occupied voxel at a canvas position, or paints an empty one with the given RGB color")]
        [LuaSafe]
        public bool ToggleAt(Vector3 canvasPosition, Color color)
            => EraseAt(canvasPosition) || PaintAt(canvasPosition, color);

        [LuaDocsDescription("Sets or adds one voxel")]
        [LuaDocsExample("model:SetVoxel(1,2,3,5)")]
        [LuaSafe]
        public bool SetVoxel(int x, int y, int z, int paletteIndex)
        {
            return m_DocumentWrapper.Mutate(() =>
                _Model.AddOrUpdateVoxel(new Vector3Int(x, y, z), (byte)Mathf.Clamp(paletteIndex, 0, 255)));
        }

        [LuaDocsDescription("Removes one voxel")]
        [LuaSafe]
        public bool RemoveVoxel(int x, int y, int z)
        {
            return m_DocumentWrapper.Mutate(() => _Model.RemoveVoxel(new Vector3Int(x, y, z)));
        }

        [LuaDocsDescription("Detaches this placed model from any shared voxel definition")]
        [LuaSafe]
        public bool MakeUnique()
        {
            return m_DocumentWrapper.Mutate(() =>
            {
                m_DocumentWrapper.PrepareStructuralEdit();
                return m_Document.MakeModelUnique(_Model);
            });
        }

        [LuaDocsDescription("Removes this placed model from the document; other instances are retained")]
        [LuaSafe]
        public bool Remove()
        {
            return m_DocumentWrapper.Mutate(() =>
            {
                m_DocumentWrapper.PrepareStructuralEdit();
                return m_Document.RemoveModel(_Model);
            });
        }

        [LuaDocsDescription("Moves one voxel")]
        [LuaSafe]
        public bool MoveVoxel(int fromX, int fromY, int fromZ, int toX, int toY, int toZ, bool overwrite = true)
        {
            return m_DocumentWrapper.Mutate(() =>
                (fromX != toX || fromY != toY || fromZ != toZ) && _Model.MoveVoxel(
                new Vector3Int(fromX, fromY, fromZ),
                new Vector3Int(toX, toY, toZ),
                overwrite));
        }

        [LuaDocsDescription("Alias for SetVoxel, intended for quick interactive editing")]
        [LuaSafe]
        public bool Set(int x, int y, int z, int paletteIndex)
            => SetVoxel(x, y, z, paletteIndex);

        [LuaDocsDescription("Alias for RemoveVoxel, intended for quick interactive editing")]
        [LuaSafe]
        public bool Remove(int x, int y, int z)
            => RemoveVoxel(x, y, z);

        [LuaDocsDescription("Alias for MoveVoxel, intended for quick interactive editing")]
        [LuaSafe]
        public bool Move(int fromX, int fromY, int fromZ, int toX, int toY, int toZ, bool overwrite = true)
            => MoveVoxel(fromX, fromY, fromZ, toX, toY, toZ, overwrite);

        [LuaDocsDescription("Builds a mesh and returns statistics for this model")]
        [LuaDocsExample("local stats = model:MeshStats(true)")]
        [LuaSafe]
        public VoxMeshStatsApiWrapper MeshStats(bool optimized = true)
        {
            var builder = new VoxMeshBuilder();
            Mesh mesh = optimized
                ? builder.GenerateOptimizedMesh(_Model, m_Document.Palette)
                : builder.GenerateSeparateCubesMesh(_Model, m_Document.Palette);

            try
            {
                return new VoxMeshStatsApiWrapper(optimized ? "optimized" : "cubes", mesh);
            }
            finally
            {
                UnityEngine.Object.Destroy(mesh);
            }
        }
    }

    [LuaDocsDescription("The list of runtime VOX models in this document")]
    [MoonSharpUserData]
    public class VoxModelListApiWrapper
    {
        [MoonSharpHidden] private readonly VoxDocumentApiWrapper m_DocumentWrapper;

        [MoonSharpHidden]
        public System.Collections.Generic.IReadOnlyList<RuntimeVoxDocument.RuntimeModel> _Models;

        public VoxModelListApiWrapper(VoxDocumentApiWrapper documentWrapper)
        {
            m_DocumentWrapper = documentWrapper;
            _Models = documentWrapper._Document.Models;
        }

        [LuaDocsDescription("Returns the last model")]
        [LuaSafe]
        public VoxModelApiWrapper last => (_Models == null || _Models.Count == 0)
            ? null
            : new VoxModelApiWrapper(m_DocumentWrapper._Document, _Models[^1], m_DocumentWrapper);

        [LuaDocsDescription("Returns the first model (model 0), for simple one-model-per-file use")]
        [LuaSafe]
        public VoxModelApiWrapper first => (_Models == null || _Models.Count == 0)
            ? null
            : new VoxModelApiWrapper(m_DocumentWrapper._Document, _Models[0], m_DocumentWrapper);

        [LuaDocsDescription("Returns the model at the given index")]
        [LuaSafe]
        public VoxModelApiWrapper this[int index]
            => new VoxModelApiWrapper(
                m_DocumentWrapper._Document,
                Utils.WrappedIndexerGet(() => _Models[index]),
                m_DocumentWrapper);

        [LuaDocsDescription("The number of models")]
        [LuaSafe]
        public int count => _Models?.Count ?? 0;
    }

    [LuaDocsDescription("An experimental editable VOX widget document. Data edits require its voxel selection to be finalized first with FinalizeSelection; query cell coordinates after finalizing.")]
    [MoonSharpUserData]
    public partial class VoxDocumentApiWrapper
    {
        [MoonSharpHidden] public RuntimeVoxDocument _Document;
        [MoonSharpHidden] private readonly RuntimeVoxDocument.WidgetViewState m_ViewState;
        [MoonSharpHidden] internal bool SuppressDirtyTracking { get; set; }
        [MoonSharpHidden] private readonly Model m_ExternalSource;
        [MoonSharpHidden] private bool m_RecordedMutation;


        public VoxDocumentApiWrapper(
            RuntimeVoxDocument document,
            ModelWidget widget = null,
            bool createWidgetOnRefresh = false,
            Model externalSource = null)
        {
            _Document = document;
            m_ExternalSource = externalSource;
            m_ViewState = document.ViewState;
            if (widget != null)
            {
                if (m_ViewState.Widget != null && m_ViewState.Widget != widget)
                {
                    throw new InvalidOperationException(
                        "A VOX document cannot be attached to more than one model widget.");
                }
                m_ViewState.Widget = widget;
                m_ViewState.WidgetWasCreated = true;
            }
            m_ViewState.WidgetBacked |= widget != null || createWidgetOnRefresh;
        }

        [LuaDocsDescription("All models in this VOX document")]
        [LuaSafe]
        public VoxModelListApiWrapper models => new VoxModelListApiWrapper(this);

        [LuaDocsDescription("Returns the number of models in this VOX document")]
        [LuaSafe]
        public int modelCount => _Document.Models.Count;

        [LuaDocsDescription("Returns a model by index. Omitting the index selects model 0 for simple one-model-per-file use.")]
        [LuaSafe]
        public VoxModelApiWrapper Model(int modelIndex = 0)
        {
            if (modelIndex < 0)
            {
                modelIndex += _Document.Models.Count;
            }

            if (modelIndex < 0 || modelIndex >= _Document.Models.Count)
            {
                return null;
            }

            return new VoxModelApiWrapper(_Document, _Document.Models[modelIndex], this);
        }

        [LuaDocsDescription("The default model (model 0), for simple one-model-per-file use")]
        [LuaSafe]
        public VoxModelApiWrapper defaultModel => Model();

        [LuaDocsDescription("If true, model/palette edits automatically rebuild scene geometry")]
        [LuaSafe]
        public bool autoVisuals => m_ViewState.AutoVisuals;

        [LuaDocsDescription("False after the widget is deleted or its document is replaced")]
        [LuaSafe]
        public bool isValid => !m_ViewState.WidgetBacked ||
            !m_ViewState.WidgetWasCreated || (m_ViewState.Widget != null &&
                (ReferenceEquals(m_ViewState.Widget.EditableVoxDocument, _Document) ||
                    (m_ExternalSource != null && m_ViewState.Widget.IsExternalVox &&
                        m_ViewState.Widget.Model == m_ExternalSource)));

        [MoonSharpHidden]
        internal ModelWidget Widget => m_ViewState.Widget;

        [LuaDocsDescription("Returns a model with the given name")]
        [LuaDocsExample("local m = doc:FindModel('model_0')")]
        [LuaSafe]
        public VoxModelApiWrapper FindModel(string name)
        {
            RuntimeVoxDocument.RuntimeModel model = _Document.Models.FirstOrDefault(x => x.Name == name);
            return model == null ? null : new VoxModelApiWrapper(_Document, model, this);
        }

        [LuaDocsDescription("Adds a model to this document")]
        [LuaDocsExample("local m = doc:AddModel(16,16,16,'model_1')")]
        [LuaSafe]
        public VoxModelApiWrapper AddModel(int sizeX, int sizeY, int sizeZ, string name = null)
        {
            RuntimeVoxDocument.RuntimeModel model = null;
            Mutate(() =>
            {
                PrepareStructuralEdit();
                string modelName = string.IsNullOrWhiteSpace(name) ? $"model_{_Document.Models.Count}" : name;
                model = _Document.CreateModel(modelName, new Vector3Int(sizeX, sizeY, sizeZ));
                return true;
            });
            return model == null ? null : new VoxModelApiWrapper(_Document, model, this);
        }

        [LuaDocsDescription("Sets one palette entry")]
        [LuaSafe]
        public bool SetPalette(int paletteIndex, int r, int g, int b, int a = 255)
        {
            var color = new Color32(
                (byte)Mathf.Clamp(r, 0, 255),
                (byte)Mathf.Clamp(g, 0, 255),
                (byte)Mathf.Clamp(b, 0, 255),
                (byte)Mathf.Clamp(a, 0, 255));
            return Mutate(() =>
            {
                if (paletteIndex >= 1 && paletteIndex <= byte.MaxValue && _Document.Palette[paletteIndex - 1].Equals(color))
                    return false;
                return _Document.ReplacePaletteEntry(paletteIndex, color);
            });
        }

        [LuaDocsDescription("Exports this document as base64 VOX bytes")]
        [LuaSafe]
        public string ExportBase64()
            => Convert.ToBase64String(_Document.ToVoxBytes());

        [LuaDocsDescription("Shows this document as an editable model widget, rebuilding its mesh if needed")]
        [LuaDocsExample("doc:Show(true)")]
        [LuaSafe]
        public void Show(bool optimized = true)
        {
            RequireValidDocument();
            if (VoxScriptEditGroup.IsPreview) return;
            m_ViewState.OptimizedMesh = optimized;
            if (m_ViewState.WidgetBacked)
            {
                if (!_Document.Models.Any(model => model.Voxels.Count > 0) &&
                    (m_ViewState.Widget == null || !m_ViewState.Widget.Showing))
                {
                    m_ViewState.Widget?.Hide();
                    m_ViewState.VisualsDirty = false;
                    return;
                }
                if (m_ViewState.Widget == null && m_ViewState.WidgetWasCreated)
                {
                    return;
                }
                bool visibilityChanged = m_ViewState.Widget == null || !m_ViewState.Widget.Showing;
                if (m_ViewState.Widget == null && !TryCreateWidget())
                {
                    return;
                }
                if (!m_ViewState.Widget.Showing)
                {
                    m_ViewState.Widget.Show(true, false);
                    // Hiding animates both size and position. Generated widgets skip
                    // the import animation, so restore their saved canvas pose here.
                    SetTransform(m_ViewState.WidgetTransform);
                }
                if (visibilityChanged) MarkWidgetVisibilityChanged();
                // Query previews retain the imported mesh until a successful edit
                // adopts their document; enabling visuals must not embed the model.
                if (!m_ViewState.Widget.IsExternalVox)
                {
                    m_ViewState.Widget.RefreshEditableVoxMeshes(optimized);
                }
                m_ViewState.VisualsDirty = false;
                return;
            }
        }

        [LuaDocsDescription("Shows this document as an editable model widget at a canvas position")]
        [LuaDocsExample("doc:ShowAt(0, 0, 0, true)")]
        [LuaSafe]
        public void ShowAt(float x, float y, float z, bool optimized = true)
        {
            if (VoxScriptEditGroup.IsPreview) return;
            m_ViewState.OptimizedMesh = optimized;
            var transform = m_ViewState.Widget != null && m_ViewState.Widget.Showing
                ? GetSceneTransform()
                : m_ViewState.WidgetTransform;
            transform.translation = new Vector3(x, y, z);
            SetTransform(transform);
            Show(optimized);
        }

        [LuaDocsDescription("Sets this document widget's position, rotation and scale in canvas space")]
        [LuaDocsExample("doc:SetTransform(Transform:New(Vector3:New(0,1,0), 0.1))")]
        [LuaSafe]
        public void SetTransform(TrTransform transform)
        {
            RequireValidDocument();
            if (VoxScriptEditGroup.IsPreview) return;
            if (transform.scale <= 0 || float.IsNaN(transform.scale) || float.IsInfinity(transform.scale))
            {
                throw new ArgumentOutOfRangeException(nameof(transform), "VOX scene scale must be positive and finite.");
            }

            m_ViewState.WidgetTransform = transform;
            if (m_ViewState.Widget != null)
            {
                TrTransform current = GetSceneTransform();
                if (current == transform)
                {
                    return;
                }
                var widget = m_ViewState.Widget;
                var canvas = App.Scene.ActiveCanvas.AsCanvas;
                // The widget stores its size relative to its parent, which may be a
                // scaled SelectionCanvas rather than the active drawing canvas.
                float parentScale = canvas[widget.transform.parent].scale;
                widget.SetSignedWidgetSize(transform.scale / parentScale);
                // Apply the actual (possibly clamped) size back in canvas space so
                // the transform and stored size still agree when deselecting.
                transform.scale = widget.GetSignedWidgetSize() * parentScale;
                canvas[widget.transform] = transform;
                m_ViewState.WidgetTransform = GetSceneTransform();
                if (!SuppressDirtyTracking)
                {
                    SketchMemoryScript.m_Instance?.MarkUnrecordedChange();
                }
                SaveLoadScript.m_Instance?.SketchChanged();
                return;
            }
        }

        [LuaDocsDescription("Configures automatic mesh updates. When disabled, call Refresh to show pending edits.")]
        [LuaDocsExample("doc:SetAutoVisuals(true, true)")]
        [LuaSafe]
        public void SetAutoVisuals(bool enabled = true, bool optimized = true)
        {
            if (VoxScriptEditGroup.IsPreview) return;
            m_ViewState.VisualsDirty |= m_ViewState.OptimizedMesh != optimized;
            m_ViewState.AutoVisuals = enabled;
            m_ViewState.OptimizedMesh = optimized;
            if (enabled)
            {
                Refresh();
            }
        }

        [LuaDocsDescription("Shows pending edits, or shows this document's widget if hidden. Does nothing if the visuals are already current.")]
        [LuaSafe]
        public void Refresh()
        {
            if (!isValid) return;
            if (m_ViewState.VisualsDirty || m_ViewState.Widget == null ||
                !m_ViewState.Widget.Showing)
            {
                Show(m_ViewState.OptimizedMesh);
            }
        }

        [LuaDocsDescription("Hides this document's model widget; hidden widgets are omitted from sketch saves")]
        [LuaSafe]
        public void Hide()
        {
            RequireValidDocument();
            if (VoxScriptEditGroup.IsPreview) return;
            if (m_ViewState.Widget == null || !m_ViewState.Widget.Showing) return;
            m_ViewState.WidgetTransform = GetSceneTransform();
            m_ViewState.Widget.Show(false, false);
            MarkWidgetVisibilityChanged();
        }

        [MoonSharpHidden]
        private void MarkWidgetVisibilityChanged()
        {
            if (!SuppressDirtyTracking && !m_RecordedMutation && !(ApiManager.Instance?.HasVoxEdit(_Document) ?? false))
            {
                SketchMemoryScript.m_Instance?.MarkUnrecordedChange();
            }
            SaveLoadScript.m_Instance?.SketchChanged();
        }

        [MoonSharpHidden]
        internal void OnDocumentMutated(bool undoRecorded = false)
        {
            if (m_ExternalSource != null && m_ViewState.Widget != null && m_ViewState.Widget.IsExternalVox &&
                m_ViewState.Widget.Model == m_ExternalSource)
                m_ViewState.Widget.AdoptEditableVoxDocument(_Document);
            m_ViewState.VisualsDirty = true;
            if (m_ViewState.WidgetBacked)
            {
                if (!SuppressDirtyTracking && !undoRecorded)
                {
                    SketchMemoryScript.m_Instance?.MarkUnrecordedChange();
                }
                SaveLoadScript.m_Instance?.SketchChanged();
                // Native gestures retain an empty grid. Scripted undo also records
                // visibility, so it can preserve the scripting API's hide-when-empty behavior.
                if (!SuppressDirtyTracking && !_Document.Models.Any(model => model.Voxels.Count > 0))
                {
                    // Capture the live pose once; later empty updates may see the
                    // hide animation's shrinking transform rather than the user's pose.
                    if (m_ViewState.Widget != null && m_ViewState.Widget.Showing)
                        m_ViewState.WidgetTransform = GetSceneTransform();
                    m_ViewState.Widget?.Hide();
                }
            }
            if (m_ViewState.AutoVisuals)
            {
                bool previous = m_RecordedMutation;
                m_RecordedMutation |= undoRecorded;
                try { Refresh(); }
                finally { m_RecordedMutation = previous; }
            }
        }

        [MoonSharpHidden]
        internal void PrepareStructuralEdit()
        {
            RequireValidDocument();
            var tool = SketchSurfacePanel.m_Instance?.GetToolOfType(BaseTool.ToolType.VoxelTool) as VoxelTool;
            tool?.FinishEditing();
        }

        [MoonSharpHidden]
        private void RequireValidDocument()
        {
            if (!isValid) throw new InvalidOperationException(
                "This VOX document is no longer attached to its editable widget.");
        }

        [MoonSharpHidden]
        internal TrTransform GetSceneTransform()
        {
            if (m_ViewState.Widget != null)
            {
                return App.Scene.ActiveCanvas.AsCanvas[m_ViewState.Widget.transform];
            }
            return m_ViewState.WidgetTransform;
        }

        [MoonSharpHidden]
        private bool TryCreateWidget()
        {
            if (!_Document.Models.Any(model => model.Voxels.Count > 0))
            {
                return false;
            }

            TiltBrush.Model model = TiltBrush.Model.CreateEditableVoxModelFromBytes(_Document.ToVoxBytes());
            if (model == null)
            {
                throw new InvalidOperationException("Could not create a model for the generated VOX document.");
            }

            ModelWidget widget = null;
            try
            {
                widget = UnityEngine.Object.Instantiate(WidgetManager.m_Instance.ModelWidgetPrefab);
                widget.LoadingFromSketch = true;
                widget.Model = model;
                widget.AdoptEditableVoxDocument(_Document);
                m_ViewState.Widget = widget;
                m_ViewState.WidgetWasCreated = true;
                SetTransform(m_ViewState.WidgetTransform);
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(widget.GetTiltMeterCost(), up: true);
                model.ReleaseFromCatalog();
            }
            catch
            {
                if (widget != null)
                {
                    UnityEngine.Object.Destroy(widget.gameObject);
                }
                model.ReleaseFromCatalog();
                m_ViewState.Widget = null;
                m_ViewState.WidgetWasCreated = false;
                throw;
            }

            // Edits made before this widget existed were document construction.
            // Record the resulting widget in the same gesture as subsequent edits.
            BaseCommand parent = ApiManager.Instance?.ActiveUndo;
            var creation = new CreateScriptVoxWidgetCommand(widget, parent);
            if (parent != null) creation.Redo();
            else SketchMemoryScript.m_Instance.PerformAndRecordCommand(creation);
            return true;
        }

        [MoonSharpHidden]
        internal TrTransform GetModelTransform(RuntimeVoxDocument.RuntimeModel model)
            => GetSceneTransform() * VoxMeshBuilder.GetModelTransform(model);

    }

    [LuaDocsDescription("Experimental editable VOX widget API")]
    [MoonSharpUserData]
    public partial class VoxApiWrapper
    {
        [LuaDocsDescription("Finds an occupied voxel in a visible editable VOX widget. Returns nil if none is found.")]
        [LuaDocsExample("local model = Vox:FindModelAt(Brush.position)")]
        [LuaSafe]
        public static VoxModelApiWrapper FindModelAt(Vector3 canvasPosition)
        {
            if (WidgetManager.m_Instance != null && WidgetManager.m_Instance.IsInitialized)
            {
                foreach (ModelWidget widget in WidgetManager.m_Instance.ModelWidgets.Reverse())
                {
                    RuntimeVoxDocument document = widget.EditableVoxDocument;
                    if (document == null || !widget.Showing || !widget.gameObject.activeInHierarchy ||
                        !string.IsNullOrEmpty(widget.Subtree))
                    {
                        continue;
                    }
                    var wrapper = new VoxDocumentApiWrapper(document, widget);
                    for (int i = document.Models.Count - 1; i >= 0; i--)
                    {
                        VoxModelApiWrapper model = wrapper.models[i];
                        if (!model._Model.IsVisible)
                        {
                            continue;
                        }
                        Vector3Int cell = Vector3Int.RoundToInt(model.CanvasToVoxel(canvasPosition));
                        if (model._Model.TryGetPaletteIndex(cell, out _))
                        {
                            return model;
                        }
                    }
                }
            }
            return null;
        }

        [LuaDocsDescription("Creates an editable document that becomes a normal model widget after its first voxel is painted")]
        [LuaDocsExample("local doc = Vox:NewWidget(16,16,16)")]
        [LuaSafe]
        public static VoxDocumentApiWrapper NewWidget(int sizeX, int sizeY, int sizeZ)
        {
            var document = new RuntimeVoxDocument();
            document.CreateModel("model_0", new Vector3Int(sizeX, sizeY, sizeZ));
            var wrapper = new VoxDocumentApiWrapper(document, createWidgetOnRefresh: true);
            wrapper.SetAutoVisuals(true);
            return wrapper;
        }

    }
}
