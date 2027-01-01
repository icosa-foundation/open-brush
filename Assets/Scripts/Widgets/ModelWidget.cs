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

using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;
using System.Linq;
using System.Threading.Tasks;
using Gsplat;

namespace TiltBrush
{

    public partial class ModelWidget : MediaWidget
    {
        // Do not change otherwise will break backward compatibility with 7.5 save format.
        private const float kInitialSizeMeters_RS = 0.25f;

        [SerializeField] private float m_MinContainerRatio; // [0, 1]
        [SerializeField] private float m_MaxBloat;

        private Model m_Model;
        internal RigStrokeSkin BoundPaint { get; set; }

        private void OnTransformParentChanged()
        {
            if (BoundPaint != null && transform.parent)
                BoundPaint.MoveToLayer(transform.parent.GetComponent<CanvasScript>());
        }
        private ModelPlaybackController m_Playback;
        public ModelPlaybackController Playback => m_Playback != null ? m_Playback :
            (m_Playback = gameObject.AddComponent<ModelPlaybackController>());
        private RuntimeVoxDocument m_EditableVoxDocument;

        private bool m_HasEditableVoxVisuals;

        private bool m_PreserveCustomSize;

        // What is Subtree?
        // e.g. if we have 3d model with 3 chairs with the hierarchy below,
        // then when the model is broken apart, we create a separate ModelWidget for each Chair1,Chair2,Chair3
        // e.g for Chair1, Subtree = "Root/Chair1"
        /*
         Root (empty node) 
            Chair1 (mesh)
            Chair2 (mesh)
            Chair3 (mesh)
         */
        private string m_Subtree;
        public string Subtree
        {
            get => m_Subtree ??= "";
            set => m_Subtree = value;
        }

        public event Action ScaleChanged;

        private Transform m_ModelInstance;
        private StandaloneRig m_StandaloneRig;
        private ObjModelScript m_ObjModelScript;
        private bool m_KeepMobileHighlight;
        private GsplatRenderer m_GsplatRenderer;
        private MeshFilter m_BoundsHighlight;
        private bool m_SyncHierarchyPending;
        private float m_InitSize_CS;
        public float InitSize_CS => m_InitSize_CS;
        private float m_HideSize_CS;
        protected bool m_PolyCallbackActive;

        private int m_NumVertsTrackedByWidgetManager;

        /// Returns null if there's no model.
        /// Note that it's an error to ask for a model's AssetId unless location type is PolyAssetId.
        public string AssetId => m_Model?.AssetId;

        // Returns all leaf meshes which are part of the model, not including those created for auxillary
        // purposes, such as ghosting or snapping.
        // Analagous to Model.GetMeshes().
        // Do not mutate the return value.
        public MeshFilter[] GetMeshes()
        {
            return m_ObjModelScript?.m_MeshChildren ?? Array.Empty<MeshFilter>();
        }
        internal Transform ExportModelRoot => m_ModelInstance;

        internal SkinnedMeshRenderer[] GetSkinnedMeshes()
            => m_ObjModelScript?.m_SkinnedMeshChildren ?? Array.Empty<SkinnedMeshRenderer>();

        // Selection and highlighting can temporarily replace the imported materials.
        internal Material[] GetExportMaterials(Renderer renderer)
            => m_InitialMaterials != null && m_InitialMaterials.TryGetValue(renderer, out var materials)
                ? materials : renderer.sharedMaterials;

        public Model Model
        {
            get { return m_Model; }
            set
            {
                ReleaseBlocksMeshes();
                EditableBlocksDocument = null;
                BlocksSnapshotOnly = false;
                // Reduce usage count on old model.
                if (m_Model != null)
                {
                    m_Model.ReleaseUsage();
                }
                m_Model = value;
                // Importing a catalog model never converts it to embedded sketch content.
                // Generated/embedded content is adopted explicitly by its creator/loader.
                m_EditableVoxDocument = null;
                // Increment usage count on new model.
                if (m_Model != null)
                {
                    m_Model.AcquireUsage();
                }

                m_SyncHierarchyPending = m_Model != null && !string.IsNullOrEmpty(Subtree);
                LoadModel();
            }
        }

        // Owned by this widget. Never shared with the catalog Model or another widget.
        public RuntimeVoxDocument EditableVoxDocument => m_EditableVoxDocument;

        private bool HasEmptyEditableVoxGrid => m_EditableVoxDocument != null &&
            m_EditableVoxDocument.Models.Any(model => model.IsVisible) &&
            !m_EditableVoxDocument.Models.Any(model => model.IsVisible && model.Voxels.Count > 0);

        public bool IsExternalVox => IsVoxModel() && m_EditableVoxDocument == null;

        internal void RestoreExternalVoxContent()
        {
            int previousCost = GetTiltMeterCost();
            m_EditableVoxDocument = null;
            LoadModel();
            TiltMeterScript.m_Instance.AdjustMeterWithWidget(previousCost, up: false);
            TiltMeterScript.m_Instance.AdjustMeterWithWidget(GetTiltMeterCost(), up: true);
            SetSignedWidgetSize(m_Size);
            if (transform.parent != null)
            {
                HierarchyUtils.RecursivelySetLayer(transform, transform.parent.gameObject.layer);
            }
            RefreshVoxMaterialCaches();
            if (SelectionManager.m_Instance != null && SelectionManager.m_Instance.IsWidgetSelected(this))
                SelectionManager.m_Instance.UpdateSelectionWidget();
        }

        internal void AdoptEditableVoxDocument(RuntimeVoxDocument document)
        {
            if (document == null || !IsVoxModel())
            {
                throw new InvalidOperationException("Only VOX model widgets can adopt an editable document.");
            }
            if (!string.IsNullOrEmpty(Subtree))
            {
                throw new InvalidOperationException(
                    "A split model subtree cannot adopt a complete editable VOX document.");
            }
            m_EditableVoxDocument = document;
        }

        internal bool TryGetVoxelGridCorner_GS(out Vector3 corner_GS)
        {
            bool found = TryGetVoxelGridTransform_GS(out var grid);
            corner_GS = found ? grid * (Vector3.one * -0.5f) : default;
            return found;
        }

        internal float GetVoxelGridSize_CS()
            => TryGetVoxelGridTransform_GS(out var grid)
                ? Mathf.Abs((App.Scene.ActiveCanvas.Pose.inverse * grid).scale) : 0;

        protected override float QuickSnapGridSize_CS => GetVoxelGridSize_CS();

        private bool TryGetVoxelGridTransform_GS(out TrTransform grid_GS)
        {
            if (IsVoxModel())
            {
                // Imported and editable VOX meshes both use cell centres at integer
                // coordinates. Follow the rendered hierarchy so external imports use
                // the same face corner, including their authored grid transform.
                var gridMesh = GetMeshes().FirstOrDefault(mesh =>
                    mesh != null && mesh.gameObject.activeInHierarchy);
                if (gridMesh != null)
                {
                    grid_GS = TrTransform.FromTransform(gridMesh.transform);
                    return true;
                }
            }
            var grid = m_EditableVoxDocument?.Models.FirstOrDefault(model => model.IsVisible);
            if (grid == null)
            {
                grid_GS = default;
                return false;
            }
            grid_GS = TrTransform.FromTransform(transform) * VoxMeshBuilder.GetModelTransform(grid);
            return true;
        }

        protected override Vector3 GetGridSnapOffset_GS(Quaternion rotation_GS)
        {
            if (!TryGetVoxelGridCorner_GS(out Vector3 corner_GS)) return Vector3.zero;
            // Input pose scale is ignored by RecordAndSetPosRot. The current widget
            // transform already includes its size and canvas scale.
            return rotation_GS * Quaternion.Inverse(transform.rotation) * (corner_GS - transform.position);
        }

        protected override Vector3 HomeSnapOffset
        {
            get
            {
                Vector3 box = m_BoxCollider.size - m_ContainerBloat * App.Scene.Pose.scale;
                return m_Size * box * 0.5f * App.Scene.Pose.scale;
            }
        }

        protected override Vector3 GetHomeSnapLocation(Quaternion snapOrient)
        {
            return base.GetHomeSnapLocation(snapOrient) -
                snapOrient * (App.Scene.Pose.scale * m_Size * MeshBounds.center);
        }

        public override float MaxAxisScale
        {
            get
            {
                return Mathf.Max(transform.localScale.x * m_BoxCollider.size.x,
                    Mathf.Max(transform.localScale.y * m_BoxCollider.size.y,
                        transform.localScale.z * m_BoxCollider.size.z));
            }
        }

        public Bounds WorldSpaceBounds
        {
            get { return m_BoxCollider.bounds; }
        }

        public int NumVertsTrackedByWidgetManager
        {
            get { return m_NumVertsTrackedByWidgetManager; }
        }

        override public int GetTiltMeterCost()
        {
            if (IsVoxModel() && string.IsNullOrEmpty(Subtree) && m_ModelInstance != null)
            {
                // Chunks are render partitions of a VOX model, not extra widgets.
                int count = 0;
                foreach (Transform child in m_ModelInstance)
                    if (child.gameObject.activeSelf && child.name.StartsWith("Model_", StringComparison.Ordinal)) ++count;
                return count;
            }
            return (m_ObjModelScript != null) ? m_ObjModelScript.NumMeshes : 0;
        }

        public int GetNumVertsInModel()
        {
            return (m_ObjModelScript != null) ? m_ObjModelScript.GetNumVertsInMeshes() : 0;
        }

        override protected void Awake()
        {
            base.Awake();
            transform.parent = App.ActiveCanvas.transform;
            transform.localScale = Vector3.one;

            // Custom pin scalar for models.
            m_PinScalar = 0.5f;
        }

        public override void Activate(bool active)
        {
            base.Activate(active);
            if (active) App.Switchboard.TriggerModelWidgetActivated(this);
        }

        protected override void OnUserBeginInteracting()
        {
            BeginVoxRegionGrab();
            base.OnUserBeginInteracting();
            App.Switchboard.TriggerModelWidgetGrabbed(this);
        }

        override public void OnPreDestroy()
        {
            ReleaseVoxChunks();
            m_VoxDragPreview?.Dispose();
            m_VoxDragPreview = null;
            base.OnPreDestroy();

            if (m_PolyCallbackActive)
            {
                App.IcosaAssetCatalog.CatalogChanged -= OnPacCatalogChanged;
                m_PolyCallbackActive = false;
            }
            // Set our model to null so its usage count is decremented.
            Model = null;
        }

        public override GrabWidget Clone()
        {
            return Clone(transform.position, transform.rotation, m_Size);
        }

        public override GrabWidget Clone(Vector3 position, Quaternion rotation, float size)
            => CloneWithVoxDocument(position, rotation, size, null);

        internal ModelWidget CloneWithVoxDocument(RuntimeVoxDocument document)
            => CloneWithVoxDocument(transform.position, transform.rotation, m_Size, document);

        private ModelWidget CloneWithVoxDocument(Vector3 position, Quaternion rotation, float size,
            RuntimeVoxDocument document)
        {
            ModelWidget clone = Instantiate(WidgetManager.m_Instance.ModelWidgetPrefab);
            bool metered = false;
            try
            {
                clone.m_PreviousCanvas = m_PreviousCanvas;
                clone.transform.position = position;
                clone.transform.rotation = rotation;
                clone.m_Subtree = m_Subtree;
                clone.Playback.Restore(Playback.GetSaveState(), restorePlayingPosition: true);
                clone.Model = Model;
                if (document != null)
                {
                    clone.AdoptEditableVoxDocument(document);
                }
                else if (m_EditableVoxDocument != null)
                {
                    clone.AdoptEditableVoxDocument(m_EditableVoxDocument.CloneDocument());
                }
                // We're obviously not loading from a sketch.  This is to prevent the intro animation.
                // TODO: Change variable name to something more explicit of what this flag does.
                clone.m_LoadingFromSketch = true;
                clone.Show(true, false);
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(clone.GetTiltMeterCost(), up: true);
                metered = true;
                if (clone.EditableVoxDocument != null)
                {
                    clone.RefreshEditableVoxMeshes();
                }
                if (EditableBlocksDocument != null) clone.SetBlocksDocument(EditableBlocksDocument, snapshotOnly: true);
                clone.AddSceneLightGizmos();
                clone.transform.parent = transform.parent;
                clone.SetSignedWidgetSize(size);
                HierarchyUtils.RecursivelySetLayer(clone.transform, gameObject.layer);

                if (!clone.Model.m_Valid)
                {
                    App.IcosaAssetCatalog.CatalogChanged += clone.OnPacCatalogChanged;
                    clone.m_PolyCallbackActive = true;
                }
                clone.CloneInitialMaterials(this);
                clone.TrySetCanvasKeywordsFromObject(transform);
                RigLab.CopySketchPose(this, clone);
                return clone;
            }
            catch
            {
                if (metered)
                    TiltMeterScript.m_Instance.AdjustMeterWithWidget(clone.GetTiltMeterCost(), up: false);
                WidgetManager.m_Instance.UnregisterGrabWidget(clone.gameObject);
                Destroy(clone.gameObject);
                throw;
            }
        }

        protected override void OnHideStart()
        {
            m_HideSize_CS = m_Size;
        }

        public void OnPacCatalogChanged()
        {
            var format = VrAssetFormat.Unknown;
            if (m_Model.AssetFormat != null && !Model.TryParseGalleryFormat(m_Model.AssetFormat, out format)) return;
            Model model = App.IcosaAssetCatalog.GetModel(AssetId, format);
            if (model != null && model.m_Valid && m_Model.IsNativeImmModel == model.IsNativeImmModel)
            {
                Model = model;
                SetSignedWidgetSize(m_Size);

                // TODO: We may not want to do this, eventually.  Perhaps we continue to receive messages,
                // get our asset each time, and do a diff to see if we should reload it.
                App.IcosaAssetCatalog.CatalogChanged -= OnPacCatalogChanged;
                m_PolyCallbackActive = false;
            }
        }

        override protected void SetWidgetSizeInternal(float fScale)
        {
            base.SetWidgetSizeInternal(fScale);
            if (Mathf.Abs(fScale - m_Size) > float.Epsilon)
            {
                ScaleChanged?.Invoke();
            }
        }

        public override string GetExportName()
        {
            return Model.GetExportName();
        }

        /// Prevents automatic size recalculation when model is set
        public void SetPreserveCustomSize(bool preserve)
        {
            m_PreserveCustomSize = preserve;
        }

        /// Override to check if custom size should be preserved
        protected override bool ShouldPreserveCustomSize()
        {
            return m_PreserveCustomSize;
        }

        /// Public accessor for API to check preserve flag
        public bool ShouldPreserveCustomSizePublic()
        {
            return m_PreserveCustomSize;
        }

        /// Override SetSignedWidgetSize to respect preserve flag
        public new void SetSignedWidgetSize(float fScale)
        {
            if (m_PreserveCustomSize)
            {
                return;
            }
            base.SetSignedWidgetSize(fScale);
        }

        void LoadModel()
        {
            ReleaseVoxChunks();
            m_VoxDragPreview?.Dispose();
            m_VoxDragPreview = null;
            // Clean up existing model
            m_HasEditableVoxVisuals = false;

            if (m_ModelInstance != null)
            {
                // Stop old geometry participating in hierarchy queries until deferred destruction.
                m_ModelInstance.gameObject.SetActive(false);
                GameObject.Destroy(m_ModelInstance.gameObject);
            }
            m_GsplatRenderer = null;

            // Early out if we don't have a model to clone.
            // This can happen if model loading is deferred.
            if (m_Model == null || m_Model.m_ModelParent == null)
            {
                return;
            }

            m_ModelInstance = Instantiate(m_Model.m_ModelParent);
            m_StandaloneRig = m_ModelInstance.GetComponent<StandaloneRig>();
            m_ModelInstance.parent = this.transform;
            m_ModelInstance.gameObject.SetActive(true);
            // Animation can write materials and property blocks between camera renders.
            m_KeepMobileHighlight = Application.isMobilePlatform && !IsVoxModel() &&
                !m_Model.IsGsplatModel &&
                m_ModelInstance.GetComponentInChildren<Animation>(true) == null &&
                m_ModelInstance.GetComponentInChildren<Animator>(true) == null;
            m_GsplatRenderer = m_ModelInstance.GetComponentInChildren<GsplatRenderer>(includeInactive: true);

            Coords.AsLocal[m_ModelInstance] = TrTransform.identity;
            Playback.Bind(m_ModelInstance);
            if (m_Model.IsNativeImmModel)
                m_ModelInstance.GetComponent<NativeImmReference>().Activate(
                    m_Model.m_ModelParent.GetComponent<NativeImmReference>());
            float maxExtent = 2 * Mathf.Max(m_Model.m_MeshBounds.extents.x,
                Mathf.Max(m_Model.m_MeshBounds.extents.y, m_Model.m_MeshBounds.extents.z));
            float size;
            if (IsVoxModel())
            {
                // Keep VOX models at their authored voxel scale instead of normalizing to the
                // generic initial size.
                size = 0.1f * App.Scene.Pose.scale;
            }
            else if (maxExtent == 0.0f)
            {
                // If we created a widget with a model that doesn't have geo, we won't have calculated a
                // bounds worth much.  In that case, give us a default size.
                size = 1.0f;
            }
            else
            {
                size = kInitialSizeMeters_RS * App.METERS_TO_UNITS / maxExtent;
            }

            if (!m_PreserveCustomSize)
            {
                m_InitSize_CS = size / Coords.CanvasPose.scale;
            }

            // Models are created in the main canvas.  Cache model layer in case it's overridden later.
            HierarchyUtils.RecursivelySetLayer(transform, App.Scene.MainCanvas.gameObject.layer);
            m_BackupLayer = m_ModelInstance.gameObject.layer;

            // Set a new batchId on this model so it can be picked up in GPU intersections.
            m_BatchId = GpuIntersector.GetNextBatchId();
            HierarchyUtils.RecursivelySetMaterialBatchID(m_ModelInstance, m_BatchId);
            WidgetManager.m_Instance.AddWidgetToBatchMap(this, m_BatchId);

            if (m_Model.IsGsplatModel)
            {
                m_ContainerBloat = Vector3.zero;
            }
            else
            {
                Vector3 ratios = GetBoundsRatios(m_Model.m_MeshBounds);
                m_ContainerBloat.x = Mathf.Max(0, m_MinContainerRatio - ratios.x);
                m_ContainerBloat.y = Mathf.Max(0, m_MinContainerRatio - ratios.y);
                m_ContainerBloat.z = Mathf.Max(0, m_MinContainerRatio - ratios.z);
                m_ContainerBloat /= m_MinContainerRatio;               // Normalize for the min ratio.
                m_ContainerBloat *= m_MaxBloat / App.Scene.Pose.scale; // Apply bloat to appropriate axes.
            }

            m_BoxCollider.size = m_Model.m_MeshBounds.size + m_ContainerBloat;
            m_BoxCollider.transform.localPosition = m_Model.m_MeshBounds.center;

            if (m_Model.BlocksSource is { } blocks) InitBlocksShells(blocks);
            InitSnapGhost(m_Model.m_ModelParent, m_ModelInstance);

            // Remove previous model vertex recording.
            WidgetManager.m_Instance.AdjustModelVertCount(-m_NumVertsTrackedByWidgetManager);
            m_NumVertsTrackedByWidgetManager = 0;

            m_ObjModelScript = m_ModelInstance.GetComponentInChildren<ObjModelScript>();
            if (m_ObjModelScript == null)
            {
                OutputWindowScript.Error("Failed to find ObjModelScript on loaded model");
                return;
            }
            m_ObjModelScript.UpdateAllMeshChildren();

            if (m_SyncHierarchyPending && m_ObjModelScript != null)
            {
                SyncHierarchyToSubtree();
                m_SyncHierarchyPending = false;
            }
            if (m_ObjModelScript.NumMeshes == 0 && !m_Model.IsGsplatModel && !m_Model.IsNativeImmModel &&
                !m_StandaloneRig)
            {
                OutputWindowScript.Error("No usable geometry in model");
            }
            else
            {
                m_NumVertsTrackedByWidgetManager = m_ObjModelScript.GetNumVertsInMeshes();
                WidgetManager.m_Instance.AdjustModelVertCount(m_NumVertsTrackedByWidgetManager);
            }

            if (m_Model.IsCached())
            {
                m_Model.RefreshCache();
            }
        }

        // Explicit refresh keeps a painting gesture free to defer expensive mesh rebuilds.
        // Only this widget's cloned hierarchy is modified; the catalog Model remains shared.
        public void RefreshEditableVoxMeshes(bool optimized = true)
        {
            if (m_EditableVoxDocument == null || m_ModelInstance == null || m_ObjModelScript == null)
            {
                throw new InvalidOperationException("This widget has no loaded editable VOX model.");
            }
            if (!string.IsNullOrEmpty(Subtree))
            {
                throw new NotSupportedException(
                    "Editable VOX mesh refresh for a split model subtree is not supported yet.");
            }

            int previousCost = GetTiltMeterCost();
            m_VoxChunks ??= new VoxChunkRenderer(m_ModelInstance, ModelCatalog.m_Instance.m_VoxLoaderStandardMaterial, m_BatchId);
            m_VoxChunks.Update(m_EditableVoxDocument, m_Keywords);
            m_VoxSnapGhostDirty = true;
            RegisterVoxChunkMaterials();
            m_ObjModelScript.UpdateAllMeshChildren();
            int currentCost = GetTiltMeterCost();
            if (currentCost != previousCost)
            {
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(previousCost, up: false);
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(currentCost, up: true);
            }
            WidgetManager.m_Instance.AdjustModelVertCount(-m_NumVertsTrackedByWidgetManager);
            m_ObjModelScript.InvalidateMeshVertexCount();
            m_NumVertsTrackedByWidgetManager = m_ObjModelScript.GetNumVertsInMeshes();
            WidgetManager.m_Instance.AdjustModelVertCount(m_NumVertsTrackedByWidgetManager);
            m_HasEditableVoxVisuals = true;

            RecalculateColliderBounds();
            if (SelectionManager.m_Instance != null && SelectionManager.m_Instance.IsWidgetSelected(this))
                SelectionManager.m_Instance.UpdateSelectionWidget();
        }
        private void RefreshVoxMaterialCaches()
        {
            CloneInitialMaterials(null);
            foreach (var materials in m_NewMaterials.Values)
                foreach (var material in materials)
                    foreach (string keyword in m_Keywords)
                        if (material != null) material.EnableKeyword(keyword);
            TrySetCanvasKeywordsFromObject(transform);
        }

        private Bounds GetEditableVoxModelBounds()
        {
            var bounds = new Bounds();
            bool first = true;
            void Include(TrTransform pose, Vector3Int min, Vector3Int max)
            {
                for (int corner = 0; corner < 8; ++corner)
                {
                    Vector3 point = pose * new Vector3(
                        (corner & 1) == 0 ? min.x - .5f : max.x + .5f,
                        (corner & 2) == 0 ? min.y - .5f : max.y + .5f,
                        (corner & 4) == 0 ? min.z - .5f : max.z + .5f);
                    if (first) { bounds = new Bounds(point, Vector3.zero); first = false; }
                    else bounds.Encapsulate(point);
                }
            }
            foreach (var model in m_EditableVoxDocument.Models)
            {
                if (!model.IsVisible || model.Definition.Grid.Empty) continue;
                Include(VoxMeshBuilder.GetModelTransform(model), model.Definition.Grid.Min, model.Definition.Grid.Max);
            }
            if (m_EditableVoxDocument.FloatingSelection.HasValue)
            {
                var layer = m_EditableVoxDocument.FloatingSelection.Value;
                Include(VoxMeshBuilder.GetModelTransform(layer.Region.AnchorOffset, layer.Region.Model.GlobalRotation) * layer.Pose,
                    layer.Region.CellMin, layer.Region.CellMax);
            }
            if (first)
                foreach (var model in m_EditableVoxDocument.Models)
                    if (model.IsVisible) Include(VoxMeshBuilder.GetModelTransform(model), Vector3Int.zero, model.Size - Vector3Int.one);
            return bounds;
        }
        private static void DestroyOwnedVoxMaterial(Material material)
        {
            if (material == null)
            {
                return;
            }
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(material);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(material);
            }
        }

        public bool HasMultipleNodes()
        {
            if (m_Model.IsNativeImmModel) return false;
            if (EditableBlocksDocument != null) return false;
            if (IsVoxModel() && string.IsNullOrEmpty(Subtree)) { return true; }
            // VOX internal models remain document implementation details. Exposing the generic
            // model Break Apart operation would create subtree widgets that no longer own a
            // complete editable document.
            if (m_EditableVoxDocument != null)
            {
                return false;
            }

            // TODO test all other 3d model formats work with "break apart" command
            // Currently we assume that they do

            // Check SVG models using different logic
            if (m_Model.GetLocation().Extension == ".svg")
            {
                // SVG break-apart is not yet implemented, so return false
                // TODO: When SVG break-apart is implemented, check SvgSceneInfo for sub-shapes
                // return m_Model.SvgSceneInfo.Scene?.Root != null && m_Model.SvgSceneInfo.HasSubShapes();
                return false;
            }

            // Check if we have more than one light or mesh
            int meshCount = GetMeshes().Length;
            int lightCount = m_ObjModelScript.GetComponentsInChildren<SceneLightGizmo>().Length;
            if (lightCount + meshCount > 1) return true;
            return false;
        }

        public bool MeshSplitPossible()
        {
            if (m_Model.IsNativeImmModel) return false;
            if (EditableBlocksDocument != null) return false;
            if (IsVoxModel() && string.IsNullOrEmpty(Subtree)) { return true; }
            if (m_EditableVoxDocument != null)
            {
                return false;
            }

            // Unsplit models initially always have the possibility of being split.
            // We only return false if we're already tried to split this mesh
            bool hasBeenSplit = false;
            var allSplits = m_Model.m_SplitMeshPaths.Concat(m_Model.m_NotSplittableMeshPaths);
            foreach (var path in allSplits)
            {
                if (Subtree.StartsWith(path))
                {
                    hasBeenSplit = true;
                    break;
                }
            }

            // If the model hasn't been split, then assume it splitting is possible.
            return !hasBeenSplit;
        }

        public static (Transform node, bool excludeChildren) FindSubtreeRoot(Transform root, string subtree, string previousSubtree = null)
        {
            if (string.IsNullOrEmpty(subtree)) return (null, false);
            // Walk the hierarchy and find the matching node
            Transform node = root;

            // We only want to walk the new part of the hierarchy
            string subpathToTraverse;
            if (!string.IsNullOrEmpty(previousSubtree))
            {
                // Example case:
                //      previousSubtree = "/CarBody/Floor"
                //      subtree = "/CarBody/Floor/Wheel1"
                //      subpathToTraverse should be "Wheel1"
                //
                // Saved subtree paths may also include the imported root node, e.g.
                // "/ImportedObjRoot[ob:0]/group688506095[ob:45]". Normalize leading
                // slashes here so prefix matching works with both saved and runtime paths.
                string normalizedPrevious = previousSubtree.Trim('/');
                string normalizedSubtree = subtree.Trim('/');
                subpathToTraverse = normalizedSubtree.StartsWith($"{normalizedPrevious}/")
                    ? normalizedSubtree.Substring(normalizedPrevious.Length + 1)
                    : normalizedSubtree;
            }
            else
            {
                subpathToTraverse = subtree;
            }
            subpathToTraverse = subpathToTraverse.Trim('/');

            bool excludeChildren = false;
            if (subpathToTraverse.EndsWith(".mesh"))
            {
                subpathToTraverse = subpathToTraverse.Substring(0, subpathToTraverse.Length - ".mesh".Length);
                excludeChildren = true;
            }
            if (node.name == subpathToTraverse)
            {
                // We're already at the right node
                // No need to do anything
                Debug.LogWarning($"Didn't expect to get here...");
            }
            else
            {
                if (subpathToTraverse.StartsWith($"{node.name}/"))
                {
                    subpathToTraverse = subpathToTraverse.Substring(node.name.Length + 1);
                }
                node = string.IsNullOrEmpty(subpathToTraverse) ? node : node.Find(subpathToTraverse);
            }
            return (node, excludeChildren);
        }

        // Update the transform hierarchy of this ModelWidget to only contain m_Subtree
        // e.g if Subtree = "CarBody/Floor/Wheel1", then this method will update the transform hierarchy to contain nodes
        // starting at CarBody/Floor/Wheel1
        public void SyncHierarchyToSubtree(string previousSubtree = null)
        {
            if (m_ObjModelScript == null)
            {
                m_ObjModelScript = GetComponentInChildren<ObjModelScript>(includeInactive: true);
            }
            if (m_ObjModelScript == null)
            {
                Debug.LogError("No ObjModelScript found in children");
                // This is clunky but widgets with broken apart models weren't initialized properly when loading from sketch
                var container = GetComponentInChildren<BoxCollider>().gameObject;
                m_ObjModelScript = container.AddComponent<ObjModelScript>();
                m_ObjModelScript.UpdateAllMeshChildren();
                SyncHierarchyToSubtree();
                return;
            }
            var originalCost = GetTiltMeterCost();
            if (!m_ObjModelScript)
            {
                Debug.LogWarning($"Can't get m_ObjModelScript...");
                return;
                // m_ObjModelScript = m_Model.m_ModelParent.gameObject.AddComponent<ObjModelScript>();
            }

            var (node, excludeChildren) = FindSubtreeRoot(
                m_ObjModelScript.transform,
                Subtree,
                previousSubtree
            );

            Transform oldRoot = m_ObjModelScript.transform;
            if (node != null)
            {
                if (excludeChildren)
                {
                    foreach (Transform child in node)
                    {
                        Destroy(child.gameObject);
                    }
                }
                var newRoot = new GameObject();
                newRoot.transform.SetParent(transform);
                switch (m_Model.GetLocation().GetLocationType())
                {
                    case Model.Location.Type.LocalFile:
                        newRoot.name = $"LocalFile:{m_Model.RelativePath}#{m_Subtree}";
                        break;
                    case Model.Location.Type.IcosaAssetId:
                        newRoot.name = $"RemoteFile:{m_Model.AssetId}#{m_Subtree}";
                        break;
                    case Model.Location.Type.Invalid:
                        throw new InvalidOperationException("Invalid model location type");
                }
                m_ObjModelScript = newRoot.AddComponent<ObjModelScript>();
                node.SetParent(newRoot.transform, worldPositionStays: true);

                oldRoot.gameObject.SetActive(false); // TODO destroy might fail on first load so also hide
                Destroy(oldRoot.gameObject);

                m_ObjModelScript.UpdateAllMeshChildren();
                if (excludeChildren)
                {
                    // Destroyed children aren't destroyed immediately, so we need to assign them manually
                    var mf = node.GetComponent<MeshFilter>();
                    var smr = node.GetComponent<SkinnedMeshRenderer>();
                    m_ObjModelScript.m_MeshChildren = mf != null ? new[] { mf } : Array.Empty<MeshFilter>();
                    m_ObjModelScript.m_SkinnedMeshChildren = smr != null ? new[] { smr } : Array.Empty<SkinnedMeshRenderer>();
                }

                CloneInitialMaterials(null);
                RecalculateColliderBounds();

                // Adjust the tilt meter cost based on the new model
                var newCost = GetTiltMeterCost();
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(originalCost, up: false);
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(newCost, up: true);

            }
        }

        protected void RefreshModelGeometry()
        {
            m_ObjModelScript.InvalidateMeshVertexCount();
            int vertexCount = m_ObjModelScript.GetNumVertsInMeshes();
            WidgetManager.m_Instance.AdjustModelVertCount(vertexCount - m_NumVertsTrackedByWidgetManager);
            m_NumVertsTrackedByWidgetManager = vertexCount;
            RecalculateColliderBounds();
            HierarchyUtils.RecursivelySetMaterialBatchID(m_ModelInstance, m_BatchId);
        }

        public void RecalculateColliderBounds()
        {
            if (m_StandaloneRig || m_EditableVoxDocument != null)
            {
                m_MeshBounds = m_StandaloneRig ? m_StandaloneRig.Bounds : GetEditableVoxModelBounds();
                m_BoxCollider.transform.localPosition = m_MeshBounds.center;
                m_BoxCollider.size = m_MeshBounds.size + m_ContainerBloat;
                return;
            }

            var widgetTransform = m_ObjModelScript.transform.parent;

            // Save the widget's original transform
            var oldParent = widgetTransform.parent;
            var oldPosition = widgetTransform.localPosition;
            var oldRotation = widgetTransform.localRotation;
            var oldScale = widgetTransform.localScale;

            // Move it to the origin
            widgetTransform.SetParent(null);
            widgetTransform.localPosition = Vector3.zero;
            widgetTransform.localRotation = Quaternion.identity;
            widgetTransform.localScale = Vector3.one;

            // Reset the collider gameobject transform
            m_BoxCollider.transform.localPosition = Vector3.zero;
            m_BoxCollider.transform.localRotation = Quaternion.identity;
            m_BoxCollider.transform.localScale = Vector3.one;

            // Collect the renderers
            var meshRenderers = m_ObjModelScript
                .m_MeshChildren
                .Select(x => x.GetComponent<MeshRenderer>());
            var skinnedMeshRenderers = m_ObjModelScript.m_SkinnedMeshChildren;

            // Calculate the bounds
            Bounds b = new Bounds();
            bool first = true;
            var boundsList = meshRenderers.Select(x => x.bounds).ToList();
            boundsList.AddRange(skinnedMeshRenderers.Select(x => x.bounds));

            for (var i = 0; i < boundsList.Count; i++)
            {
                var bounds = boundsList[i];

                if (first)
                {
                    b = bounds;
                    first = false;
                }
                else
                {
                    b.Encapsulate(bounds);
                }
            }

            m_MeshBounds = b;
            m_BoxCollider.transform.localPosition = m_MeshBounds.center;
            m_BoxCollider.size = m_MeshBounds.size;

            // Restore the widget's original transform
            widgetTransform.SetParent(oldParent);
            widgetTransform.localPosition = oldPosition;
            widgetTransform.localRotation = oldRotation;
            widgetTransform.localScale = oldScale;
        }

        public override float GetActivationScore(Vector3 vControllerPos, InputManager.ControllerName name)
        {
            if (TryIntersectNonMeshModel(vControllerPos, m_CollisionRadius, out float gsplatScore))
            {
                return gsplatScore;
            }

            if (m_Model != null && m_Model.IsGsplatModel)
            {
                return -1.0f;
            }

            Vector3 vInvTransformedPos = m_BoxCollider.transform.InverseTransformPoint(vControllerPos);
            Vector3 vSize = m_BoxCollider.size * 0.5f;
            float xDiff = vSize.x - Mathf.Abs(vInvTransformedPos.x);
            float yDiff = vSize.y - Mathf.Abs(vInvTransformedPos.y);
            float zDiff = vSize.z - Mathf.Abs(vInvTransformedPos.z);
            if (xDiff > 0.0f && yDiff > 0.0f && zDiff > 0.0f)
            {
                float minSize = Mathf.Abs(m_Size) *
                    Mathf.Min(m_BoxCollider.size.x, Mathf.Min(m_BoxCollider.size.y, m_BoxCollider.size.z));
                return (xDiff / vSize.x + yDiff / vSize.y + zDiff / vSize.z) / 3 / (minSize + 1);
            }
            return -1.0f;
        }

        public bool TryIntersectNonGpuModel(Vector3 center_GS, float radius_GS, out float score)
        {
            if (TryIntersectNonMeshModel(center_GS, radius_GS, out score)) return true;
            if (!HasEmptyEditableVoxGrid || !Showing || !gameObject.activeInHierarchy || radius_GS < 0)
                return false;
            Vector3 local = m_BoxCollider.transform.InverseTransformPoint(center_GS);
            Vector3 min = m_BoxCollider.center - m_BoxCollider.size * 0.5f;
            Vector3 max = m_BoxCollider.center + m_BoxCollider.size * 0.5f;
            Vector3 closest = m_BoxCollider.transform.TransformPoint(new Vector3(
                Mathf.Clamp(local.x, min.x, max.x), Mathf.Clamp(local.y, min.y, max.y),
                Mathf.Clamp(local.z, min.z, max.z)));
            float distance = Vector3.Distance(closest, center_GS);
            if (distance > radius_GS) return false;
            score = 1f - distance / Mathf.Max(radius_GS, 0.000001f);
            return true;
        }

        public bool TryIntersectNonMeshModel(Vector3 center_GS, float radius_GS, out float score)
        {
            score = -1.0f;
            if (m_Model != null && m_Model.IsNativeImmModel)
            {
                if (GrabCollider == null || !GrabCollider.gameObject.activeInHierarchy) return false;
                float distance = Vector3.Distance(center_GS, GrabCollider.ClosestPoint(center_GS));
                if (distance > radius_GS) return false;
                score = 1.0f / (1.0f + distance);
                return true;
            }
            if (m_Model == null || !m_Model.IsGsplatModel)
            {
                return false;
            }

            Collider collider = GrabCollider;
            if (collider == null || collider.bounds.SqrDistance(center_GS) > radius_GS * radius_GS)
            {
                return false;
            }

            if (m_GsplatRenderer == null && m_ModelInstance != null)
            {
                m_GsplatRenderer = m_ModelInstance.GetComponentInChildren<GsplatRenderer>(
                    includeInactive: true);
            }

            return m_GsplatRenderer != null &&
                m_GsplatRenderer.SupportsSpatialQueries &&
                m_GsplatRenderer.TryIntersectSphere(center_GS, radius_GS, out score);
        }

        private static Vector3 GetBoundsRatios(Bounds bounds)
        {
            float maxExtent = 0.001f; // epsilon to avoid division by zero
            maxExtent = Mathf.Max(maxExtent, bounds.extents.x);
            maxExtent = Mathf.Max(maxExtent, bounds.extents.y);
            maxExtent = Mathf.Max(maxExtent, bounds.extents.z);

            return new Vector3(
                bounds.extents.x / maxExtent,
                bounds.extents.y / maxExtent,
                bounds.extents.z / maxExtent);
        }

        protected override void OnShow()
        {
            base.OnShow();

            if (!m_LoadingFromSketch)
            {
                if (m_Model != null && m_Model.m_Valid)
                {
                    SetSignedWidgetSize(0.0f);
                }
                m_IntroAnimState = IntroAnimState.In;
                Debug.Assert(!IsMoving(), "Shouldn't have velocity!");
                ClearVelocities();
                m_IntroAnimValue = 0.0f;
                UpdateIntroAnim();
            }
            else
            {
                m_IntroAnimState = IntroAnimState.On;
            }
        }

        protected override void OnUpdate()
        {
            DrawVoxRegionSelection();
            if (HasEmptyEditableVoxGrid && Showing && App.Scene?.ActiveCanvas != null)
            {
                var tool = SketchSurfacePanel.m_Instance?.ActiveTool as VoxelTool;
                // The active voxel tool already draws its target volume and cell guide.
                if (tool == null || tool.ToolHidden() || tool.CurrentTargetWidget != this)
                {
                    TrTransform widgetToCanvas = App.Scene.ActiveCanvas.AsCanvas[transform];
                    foreach (RuntimeVoxDocument.RuntimeModel model in m_EditableVoxDocument.Models)
                    {
                        if (model.IsVisible)
                            VoxEditPreviewRenderer.DrawEmptyGridBounds(
                                widgetToCanvas * VoxMeshBuilder.GetModelTransform(model), model.Size);
                    }
                }
            }
            // During transitions, scale up and down.
            if (m_CurrentState == State.Hiding)
            {
                SetWidgetSizeAboutCenterOfMass(m_HideSize_CS * GetShowRatio());
            }
        }

        protected override void OnLateUpdate()
        {
            // Animation has evaluated by LateUpdate. Use renderer boxes rather than baking
            // vertices each frame; retain the imported box so the interaction volume cannot
            // collapse at a compact pose. Never change the shared Model's normalization bounds.
            if (m_Playback == null || !m_Playback.CanLoop || m_ObjModelScript == null ||
                m_Model == null || !m_Model.m_Valid || Mathf.Abs(m_Size) < 1e-6f)
            {
                return;
            }

            Bounds bounds = MeshBounds;
            Matrix4x4 worldToWidget = transform.worldToLocalMatrix;
            if (m_StandaloneRig)
            {
                foreach (var joint in m_StandaloneRig.Joints)
                    bounds.Encapsulate(worldToWidget.MultiplyPoint3x4(joint.position));
            }
            foreach (var filter in m_ObjModelScript.m_MeshChildren)
            {
                if (filter == null || filter.sharedMesh == null) continue;
                EncapsulateTransformedBounds(ref bounds, filter.sharedMesh.bounds,
                    worldToWidget * filter.transform.localToWorldMatrix);
            }
            foreach (var renderer in m_ObjModelScript.m_SkinnedMeshChildren)
            {
                if (renderer == null || renderer.sharedMesh == null) continue;
                // Unity's evaluated world bounds include skinning. Its automatic localBounds
                // need not use the same space as the renderer transform (notably with FBX
                // geometric transforms), so transforming that box again can inflate it greatly.
                EncapsulateTransformedBounds(ref bounds, renderer.bounds, worldToWidget);
            }
            m_BoxCollider.transform.localPosition = bounds.center;
            m_BoxCollider.size = bounds.size + m_ContainerBloat;
        }

        internal static void EncapsulateTransformedBounds(ref Bounds bounds, Bounds source,
            Matrix4x4 matrix)
        {
            Vector3 center = matrix.MultiplyPoint3x4(source.center);
            Vector3 x = matrix.MultiplyVector(new Vector3(source.extents.x, 0, 0));
            Vector3 y = matrix.MultiplyVector(new Vector3(0, source.extents.y, 0));
            Vector3 z = matrix.MultiplyVector(new Vector3(0, 0, source.extents.z));
            Vector3 extents = new Vector3(
                Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
            bounds.Encapsulate(center - extents);
            bounds.Encapsulate(center + extents);
        }

        protected override void UpdateIntroAnim()
        {
            base.UpdateIntroAnim();
            if (!m_LoadingFromSketch)
            {
                SetWidgetSizeAboutCenterOfMass(m_InitSize_CS * m_IntroAnimValue);
            }
        }

        protected override void UpdateScale()
        {
            if (this == null) return; // BreakModelApartCommand can destroy us
            transform.localScale = Vector3.one * m_Size;
            if (m_Model != null && m_Model.m_Valid)
            {
                m_BoxCollider.size = MeshBounds.size + m_ContainerBloat;
            }
        }

        private Bounds m_MeshBounds;
        public Bounds MeshBounds
        {
            get
            {
                if (EditableBlocksDocument != null || m_HasEditableVoxVisuals || !string.IsNullOrEmpty(m_Subtree))
                {
                    return m_MeshBounds;
                }
                return m_Model.m_MeshBounds;
            }
        }

        override protected void InitPin()
        {
            base.InitPin();
            // Move the pin closer to the center since the bounds around the mesh might not be very tight.
            m_Pin.SetPenetrationScalar(.25f);
        }

        private bool UsesBoundsHighlight => m_Model != null && m_Model.m_Valid &&
            (m_Model.IsNativeImmModel || m_Model.IsGsplatModel);

        public override void RegisterHighlight()
        {
            if (HasVoxRegionSelection)
            {
                m_VoxRegionHighlightFrame = Time.frameCount;
                return;
            }
            if (UsesBoundsHighlight)
            {
                RegisterBoundsHighlight();
#if UNITY_ANDROID || UNITY_IOS
                // Mobile skips the outline renderer and needs the base material-tint state.
                base.RegisterHighlight();
#endif
                return;
            }
            if (m_ObjModelScript != null && m_ObjModelScript.NumMeshes > 0)
            {
                m_ObjModelScript.RegisterHighlight(m_KeepMobileHighlight);
                return;
            }
            base.RegisterHighlight();
        }

        protected override void UnregisterHighlight()
        {
            m_VoxRegionHighlightFrame = -1;
            if (m_BoundsHighlight != null)
            {
                App.Instance.SelectionEffect.UnregisterMesh(m_BoundsHighlight);
            }
            if (UsesBoundsHighlight)
            {
#if UNITY_ANDROID || UNITY_IOS
                base.UnregisterHighlight();
#endif
                return;
            }
            if (m_ObjModelScript != null && m_ObjModelScript.NumMeshes > 0)
            {
                m_ObjModelScript.UnregisterHighlight();
                return;
            }
            base.UnregisterHighlight();
        }

        private void RegisterBoundsHighlight()
        {
            if (m_BoundsHighlight == null)
            {
                // The grab container already has the prefab's box-corner selection mesh.
                m_BoundsHighlight = m_BoxCollider.GetComponentInChildren<MeshFilter>(includeInactive: true);
            }
            if (m_BoundsHighlight == null || m_BoundsHighlight.sharedMesh == null) return;

            var meshBounds = m_BoundsHighlight.sharedMesh.bounds;
            var size = meshBounds.size;
            var scale = new Vector3(m_BoxCollider.size.x / size.x,
                m_BoxCollider.size.y / size.y, m_BoxCollider.size.z / size.z);
            var highlight = m_BoundsHighlight.transform;
            highlight.localPosition = m_BoxCollider.center - Vector3.Scale(meshBounds.center, scale);
            highlight.localRotation = Quaternion.identity;
            highlight.localScale = scale;
            App.Instance.SelectionEffect.RegisterMesh(m_BoundsHighlight);
        }

        public TrTransform GetSaveTransform()
        {
            var xf = TrTransform.FromLocalTransform(transform);
            xf.scale = GetSignedWidgetSize();
            return xf;
        }

        public override Vector2 GetWidgetSizeRange()
        {
            if (VoxRegionGrabActive) return Vector2.one * Mathf.Abs(GetSignedWidgetSize());
            // m_Model can be null in the event we're pulling the model from Poly.
            if (m_Model == null || !m_Model.m_Valid)
            {
                // Don't enforce a size range if we don't know the extents yet.
                // It will be contrained when the model loads in and the bounds are known.
                return new Vector2(float.MinValue, float.MaxValue);
            }
            var extents = MeshBounds.extents;
            float maxExtent = 2 * Mathf.Max(extents.x, Mathf.Max(extents.y, extents.z));
            // If we created a widget with a model that doesn't have geo, we won't have calculated a
            // bounds with great data.  Protect against divide by zero.
            if (maxExtent == 0.0f)
            {
                maxExtent = 1.0f;
            }
            return new Vector2(m_MinSize_CS / maxExtent, m_MaxSize_CS / maxExtent);
        }

        /// This method is for use when loading widgets that use the pre-M13 file format,
        /// which is normalized with respect to min and max size (ie: the transform is not "raw")
        public void SetWidgetSizeNonRaw(float fScale)
        {
            Vector3 extents = m_Model.m_MeshBounds.extents;
            float maxExtent = Mathf.Max(extents.x, Mathf.Max(extents.y, extents.z));
            // If we created a widget with a model that doesn't have geo, we won't have calculated a
            // bounds with great data.  Protect against divide by zero.
            if (maxExtent == 0.0f)
            {
                maxExtent = 1.0f;
            }
            float sizeRatio = kInitialSizeMeters_RS / 2 / maxExtent;
            SetSignedWidgetSize(fScale * sizeRatio * 10);
        }

        /// Updates the scale of the object, but with the center-of-scale
        /// being the center of mass's origin, as opposed to the widget's origin.
        /// Postconditions:
        /// - GetWidgetSize() == size
        /// - CenterOfMassPose_LS is unchanged (modulo precision issues)
        protected void SetWidgetSizeAboutCenterOfMass(float size)
        {
            if (m_Size == size) { return; }
            if (m_PreserveCustomSize) { return; }

            // Use WithUnitScale because we want only the pos/rot difference
            // Find delta such that delta * new = old
            var oldCm_LS = WithUnitScale(CenterOfMassPose_LS);
            m_Size = size;
            UpdateScale();
            var newCm_LS = WithUnitScale(CenterOfMassPose_LS);
            var delta_LS = oldCm_LS * newCm_LS.inverse;
            if (CenterOfMassTransform == transform)
            {
                // Edge case when they are equal: delta_LS will only be approximately identity.
                // Make it exactly identity for a smidge more accuracy
                delta_LS = TrTransform.identity;
            }

            LocalTransform = delta_LS * LocalTransform;
        }

        /// I believe (but am not sure) that Media Library content loads synchronously,
        /// and PAC content loads asynchronously.
        public static async Task CreateModelFromSaveData(
            TiltModels75 modelDatas, SceneFileInfo fileInfo = null)
        {
            RigLab.StageSketchPoses(modelDatas.RawTransforms, modelDatas.RigLabPoses);
            Debug.AssertFormat(modelDatas.AssetId == null || modelDatas.FilePath == null,
                "Model Data should not have an AssetID *and* a File Path");
            Debug.AssertFormat(!modelDatas.InSet_deprecated,
                "InSet should have been removed at load time");

            bool ok;
            if (modelDatas.EditableBlocksPaths != null)
            {
                ok = CreateEmbeddedBlocksWidgets(modelDatas, fileInfo);
            }
            else if (modelDatas.EditableVoxPaths != null)
            {
                ok = CreateEmbeddedVoxWidgetsFromSaveData(modelDatas, fileInfo);
            }
            else if (modelDatas.FilePath != null)
            {

                Task<bool> okTask = CreateModelsFromRelativePath(
                    modelDatas.FilePath,
                    modelDatas.Subtrees,
                    modelDatas.Transforms,
                    modelDatas.RawTransforms,
                    modelDatas.PinStates,
                    modelDatas.GroupIds,
                    modelDatas.LayerIds,
                    modelDatas.SplitMeshPaths,
                    modelDatas.NotSplittableMeshPaths,
                    modelDatas.PlaybackStates, modelDatas.WidgetLinks, modelDatas.LegacyFbx
                );
                ok = await okTask;

            }
            else if (modelDatas.AssetId != null)
            {
                ok = await CreateModelsFromAssetId(
                    modelDatas.AssetId,
                    modelDatas.Subtrees,
                    modelDatas.RawTransforms,
                    modelDatas.PinStates,
                    modelDatas.GroupIds,
                    modelDatas.LayerIds,
                    modelDatas.SplitMeshPaths,
                    modelDatas.NotSplittableMeshPaths,
                    modelDatas.PlaybackStates,
                    modelDatas.AssetFormat, modelDatas.WidgetLinks
                );
            }
            else
            {
                Debug.LogError("Model Data doesn't contain an AssetID or File Path.");
                ok = false;
            }

            if (!ok && modelDatas.FilePath != null)
            {
                ModelCatalog.m_Instance.AddMissingModel(
                    modelDatas);
            }
        }

        private static void CreateEmbeddedWidget(Model model, TiltModels75 modelDatas, int i,
            RuntimeVoxDocument vox = null, bool blocks = false)
        {
            bool pin = modelDatas.PinStates != null && i < modelDatas.PinStates.Length &&
                modelDatas.PinStates[i];
            uint groupId = modelDatas.GroupIds != null && i < modelDatas.GroupIds.Length
                ? modelDatas.GroupIds[i] : 0;
            int layerId = modelDatas.LayerIds != null && i < modelDatas.LayerIds.Length
                ? modelDatas.LayerIds[i] : 0;
            string subtree = modelDatas.Subtrees != null && i < modelDatas.Subtrees.Length
                ? modelDatas.Subtrees[i] : null;
            CreateModel(model, subtree, modelDatas.RawTransforms[i], pin,
                isNonRawTransform: false, groupId, layerId,
                editableDocument: vox, embeddedBlocks: blocks,
                blocksSnapshotOnly: modelDatas.BlocksSnapshots != null && i < modelDatas.BlocksSnapshots.Length &&
                    modelDatas.BlocksSnapshots[i],
                widgetLink: modelDatas.WidgetLinks != null && i < modelDatas.WidgetLinks.Length
                    ? modelDatas.WidgetLinks[i] : null);
        }

        private static bool CreateEmbeddedVoxWidgetsFromSaveData(
            TiltModels75 modelDatas, SceneFileInfo fileInfo = null)
        {
            TrTransform[] transforms = modelDatas.RawTransforms;
            string[] paths = modelDatas.EditableVoxPaths;
            bool[] preserveSource = modelDatas.EditableVoxPreserveSource;
            if (fileInfo == null || transforms == null || paths.Length != transforms.Length ||
                (preserveSource != null && preserveSource.Length != paths.Length) ||
                paths.Any(path => string.IsNullOrEmpty(path) ||
                    !path.StartsWith("vox/widgets/", StringComparison.Ordinal) ||
                    !path.EndsWith(".vox", StringComparison.OrdinalIgnoreCase) ||
                    path.Contains("..") || path.Contains("\\")))
            {
                Debug.LogWarning("VOXWIDGET-PERSIST: Invalid embedded VOX widget index.");
                return false;
            }

            var models = new List<Model>(paths.Length);
            var documents = new List<RuntimeVoxDocument>(paths.Length);
            try
            {
                foreach (string path in paths)
                {
                    byte[] bytes;
                    using (Stream source = fileInfo.GetReadStream(path))
                    using (var copy = new MemoryStream())
                    {
                        source.CopyTo(copy);
                        bytes = copy.ToArray();
                    }
                    // Validate every runtime payload before creating any scene widgets.
                    bool preserveImportedSource = preserveSource == null || preserveSource[documents.Count];
                    documents.Add(RuntimeVoxDocument.FromBytes(bytes, preserveImportedSource));
                    Model model = Model.CreateEditableVoxModelFromBytes(
                        bytes, modelDatas.FilePath);
                    if (model == null)
                    {
                        throw new InvalidDataException($"Could not import embedded VOX '{path}'.");
                    }
                    models.Add(model);
                    model.SetMeshSplitData(
                        modelDatas.SplitMeshPaths, modelDatas.NotSplittableMeshPaths);
                    model.InitMeshSplits();
                }

                for (int i = 0; i < models.Count; i++)
                {
                    CreateEmbeddedWidget(models[i], modelDatas, i, vox: documents[i]);
                }
                return true;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"VOXWIDGET-PERSIST: Failed to restore embedded VOX widgets: {e.Message}");
                return false;
            }
            finally
            {
                foreach (Model model in models)
                {
                    model.ReleaseFromCatalog();
                }
            }
        }

        /// I believe (but am not sure) that this is synchronous.
        /// Returns false if the model can't be loaded -- in this case, caller is responsible
        /// for creating the missing-model placeholder.
        public static async Task<bool> CreateModelsFromRelativePath(
            string relativePath, string[] subtrees, TrTransform[] xfs, TrTransform[] rawXfs,
            bool[] pinStates, uint[] groupIds, int[] layerIds, List<string> splitMeshPaths, List<string> noSplitMeshPaths,
            ModelPlaybackState[] playbackStates = null, WidgetLink[] widgetLinks = null, bool? legacyFbx = null)
        {
            // Verify model is loaded.  Or, at least, has been tried to be loaded.
            Model model = NativeImmImport.IsSketchReference(relativePath)
                ? await NativeImmImport.GetSketchModelAsync()
                : ModelCatalog.m_Instance.GetModel(relativePath);
            if (model == null) { return false; }

            // Older sketches can refer to OBJ group names that don't exist in the native hierarchy.
            bool IsLegacyObjPath(string path) => !string.IsNullOrEmpty(path) &&
                !path.TrimStart('/').StartsWith(BlocksModelImporter.ObjCoordinateRoot, StringComparison.Ordinal);
            bool usesObjSubtrees = subtrees?.Any(IsLegacyObjPath) == true ||
                splitMeshPaths?.Any(IsLegacyObjPath) == true || noSplitMeshPaths?.Any(IsLegacyObjPath) == true;
            if (usesObjSubtrees && Model.IsBlocksLibraryObj(model.GetLocation().AbsolutePath))
            {
                model = new Model(model.GetLocation());
                try
                {
                    await model.LoadLegacyBlocksObjAsync();
                    return await RestoreWidgets();
                }
                finally
                {
                    model.ReleaseFromCatalog();
                }
            }

#if FBX_SUPPORTED
            // Before the importer was recorded, local FBX parts used the SDK hierarchy.
            // Keep this template separate from the catalog so new imports still use Assimp.
            if (relativePath.EndsWith(".fbx", StringComparison.OrdinalIgnoreCase) &&
                (legacyFbx ?? (subtrees?.Any(path => !string.IsNullOrEmpty(path)) == true ||
                    splitMeshPaths?.Count > 0 || noSplitMeshPaths?.Count > 0)))
            {
                model = new Model(model.RelativePath) { LegacyFbx = true };
                try
                {
                    return await RestoreWidgets();
                }
                finally
                {
                    model.ReleaseFromCatalog();
                }
            }
#endif
            return await RestoreWidgets();

            async Task<bool> RestoreWidgets()
            {
                if (!model.m_Valid)
                {
                    // Reload the model if it's not valid or if we're loading a subtree.
                    Task t = model.LoadModelAsync();
                    await t;
                }
                if (!model.m_Valid)
                {
                    return false;
                }

                // Use SetMeshSplitData to properly clear m_AppliedMeshSplits before applying splits
                model.SetMeshSplitData(splitMeshPaths, noSplitMeshPaths);
                model.InitMeshSplits();

                if (xfs != null)
                {
                    // Pre M13 format
                    for (int i = 0; i < xfs.Length; ++i)
                    {
                        bool pin = (pinStates != null && i < pinStates.Length) ? pinStates[i] : true;
                        uint groupId = (groupIds != null && i < groupIds.Length) ? groupIds[i] : 0;
                        CreateModel(model, subtrees[i], xfs[i], pin, isNonRawTransform: true, groupId, 0,
                            playbackState: playbackStates != null && i < playbackStates.Length ? playbackStates[i] : null,
                            widgetLink: widgetLinks != null && i < widgetLinks.Length ? widgetLinks[i] : null);
                    }
                }
                if (rawXfs != null)
                {
                    // Post M13 format
                    for (int i = 0; i < rawXfs.Length; ++i)
                    {
                        bool pin = (pinStates != null && i < pinStates.Length) ? pinStates[i] : true;
                        uint groupId = (groupIds != null && i < groupIds.Length) ? groupIds[i] : 0;
                        int layerId = (layerIds != null && i < layerIds.Length) ? layerIds[i] : 0;
                        var widget = CreateModel(model, subtrees[i], rawXfs[i], pin, isNonRawTransform: false, groupId, layerId,
                            playbackState: playbackStates != null && i < playbackStates.Length ? playbackStates[i] : null,
                            widgetLink: widgetLinks != null && i < widgetLinks.Length ? widgetLinks[i] : null);
                        RigLab.RestoreSketchPose(widget, rawXfs, i);
                    }
                }
                return true;
            }
        }

        /// isNonRawTransform - true if the transform uses the pre-M13 meaning of transform.scale.
        internal static ModelWidget CreateModel(Model model, string subtree, TrTransform xf, bool pin,
                                bool isNonRawTransform, uint groupId, int layerId, string assetId = null,
                                ModelPlaybackState playbackState = null, RuntimeVoxDocument editableDocument = null, WidgetLink widgetLink = null,
            bool embeddedBlocks = false, bool blocksSnapshotOnly = false)
        {
            var modelWidget = Instantiate(WidgetManager.m_Instance.ModelWidgetPrefab) as ModelWidget;
            var canvas = App.Scene.GetOrCreateLayer(layerId);
            // Serialized transforms are local to their owning layer, not the active layer.
            modelWidget.transform.SetParent(canvas.transform, worldPositionStays: false);
            modelWidget.m_LoadingFromSketch = true;
            modelWidget.transform.localPosition = xf.translation;
            modelWidget.transform.localRotation = xf.rotation;
            modelWidget.m_Subtree = subtree;
            if (playbackState != null) modelWidget.Playback.Restore(playbackState);
            modelWidget.Model = model;
            if (embeddedBlocks)
            {
                // Older sketches can contain several independently edited widgets.
                // Keep their poses and only absorb the additional ones on an edit.
                modelWidget.BlocksSnapshotOnly = blocksSnapshotOnly || LayerBlocksModel(modelWidget.Canvas) != null;
                modelWidget.AdoptBlocksDocument(model.BlocksSource);
            }
            if (editableDocument != null)
            {
                modelWidget.AdoptEditableVoxDocument(editableDocument);
            }
            modelWidget.Show(true, false);
            if (isNonRawTransform)
            {
                modelWidget.SetWidgetSizeNonRaw(xf.scale);
                modelWidget.transform.localPosition -=
                    xf.rotation * modelWidget.Model.m_MeshBounds.center * modelWidget.GetSignedWidgetSize();
            }
            else
            {
                modelWidget.RestoreSignedWidgetSize(xf.scale);
            }
            TiltMeterScript.m_Instance.AdjustMeterWithWidget(modelWidget.GetTiltMeterCost(), up: true);
            if (pin)
            {
                modelWidget.PinFromSave();
            }

            if (assetId != null && !model.m_Valid &&
                (model.AssetFormat == null || Model.TryParseGalleryFormat(model.AssetFormat, out _)))
            {
                App.IcosaAssetCatalog.CatalogChanged += modelWidget.OnPacCatalogChanged;
                modelWidget.m_PolyCallbackActive = true;
            }
            modelWidget.Group = App.GroupManager.GetGroupFromId(groupId);
            modelWidget.SetCanvas(canvas);
            widgetLink?.Attach(modelWidget);
            return modelWidget;
        }

        // Used when loading model assetIds from a serialized format (e.g. Tilt file).
        static async Task<bool> CreateModelsFromAssetId(string assetId, string[] subtrees, TrTransform[] rawXfs,
                bool[] pinStates, uint[] groupIds, int[] layerIds, List<string> splitMeshPaths, List<string> noSplitMeshPaths,
            ModelPlaybackState[] playbackStates = null, string assetFormat = null, WidgetLink[] widgetLinks = null)
        {
            // An absent format retains the ordinary selection used by released sketches.
            // Unsupported explicit formats remain missing; never replace them with that selection.
            var format = VrAssetFormat.Unknown;
            bool supported = assetFormat == null || Model.TryParseGalleryFormat(assetFormat, out format);
            bool immModel = format == VrAssetFormat.IMM;
            Model model = supported ? App.IcosaAssetCatalog.GetModel(assetId, format) : null;
            if (immModel && (model == null || !model.m_Valid || !model.IsNativeImmModel))
            {
                model = await LoadImmAssetTemplate(assetId);
            }

            if (model == null)
            {
                // Preserve the requested representation while it is pending or unsupported.
                model = new Model(assetId, null, assetFormat: assetFormat);
                model.ReleaseFromCatalog();
            }
            if (!supported)
                OutputWindowScript.Error(NativeImmStrings.Get("LOAD_GALLERY_FAILED", "Could not load gallery reference"),
                    $"{assetId}: unsupported format '{assetFormat}'");
            // Use SetMeshSplitData to properly clear m_AppliedMeshSplits before applying splits.
            // Set this before loading so mesh splits are available when the prefab is built.
            model.SetMeshSplitData(splitMeshPaths, noSplitMeshPaths);

            if (!model.m_Valid && model.GetLocation().AbsolutePath != null)
            {
                Task t = model.LoadModelAsync();
                await t;
            }
            else if (!model.m_Valid && !immModel && supported)
            {
                App.IcosaAssetCatalog.RequestModelLoad(assetId, "widget", format);
            }

            if (model.m_Valid)
            {
                model.InitMeshSplits();
            }

            if (rawXfs == null)
            {
                return false;
            }

            // Create a widget for each transform.
            for (int i = 0; i < rawXfs.Length; ++i)
            {
                bool pin = (pinStates != null && i < pinStates.Length) ? pinStates[i] : true;
                uint groupId = (groupIds != null && i < groupIds.Length) ? groupIds[i] : 0;
                int layerId = (layerIds != null && i < layerIds.Length) ? layerIds[i] : 0;
                string subtree = (subtrees != null && i < subtrees.Length) ? subtrees[i] : null;
                var widget = CreateModel(model, subtree, rawXfs[i], pin, isNonRawTransform: false,
                    groupId, layerId, assetId,
                    playbackStates != null && i < playbackStates.Length ? playbackStates[i] : null,
                    widgetLink: widgetLinks != null && i < widgetLinks.Length ? widgetLinks[i] : null);
                RigLab.RestoreSketchPose(widget, rawXfs, i);
            }
            return true;
        }

        private static async Task<Model> LoadImmAssetTemplate(string assetId)
        {
            Model loaded = null;
            float started = Time.realtimeSinceStartup;
            while (!App.IcosaAssetCatalog.RequestImmModel(assetId, model => loaded = model))
            {
                if (Time.realtimeSinceStartup - started > 120f) return null;
                await Task.Yield();
            }
            while (loaded == null && App.IcosaAssetCatalog.IsLoadingImm(assetId))
            {
                if (Time.realtimeSinceStartup - started > 120f) return null;
                await Task.Yield();
            }
            return loaded != null && loaded.m_Valid && loaded.IsNativeImmModel ? loaded : null;
        }

        override public bool HasGPUIntersectionObject()
        {
            return m_ModelInstance != null && !HasEmptyEditableVoxGrid && (m_Model == null || (!m_Model.IsGsplatModel && !m_Model.IsNativeImmModel));
        }

        override public void SetGPUIntersectionObjectLayer(int layer)
        {
            HierarchyUtils.RecursivelySetLayer(m_ModelInstance, layer);
        }

        override public void RestoreGPUIntersectionObjectLayer()
        {
            HierarchyUtils.RecursivelySetLayer(m_ModelInstance, m_BackupLayer);
        }

        override public bool CanSnapToHome()
        {
            return MeshBounds.center == Vector3.zero;
        }

        private bool IsVoxModel()
        {
            string extension = m_Model?.GetLocation().Extension;
            return string.Equals(extension, ".vox", StringComparison.OrdinalIgnoreCase);
        }

        public void AddSceneLightGizmos()
        {
            var lights = m_ObjModelScript.transform.GetComponentsInChildren<Light>();
            foreach (var light in lights)
            {
                // Probably not the right place to do it but we have to it somewhere
                light.renderMode = LightRenderMode.ForceVertex;
                Transform tr = Instantiate(
                    WidgetManager.m_Instance.SceneLightGizmoPrefab.transform,
                    light.transform
                );
                var gizmo = tr.GetComponent<SceneLightGizmo>();
                gizmo.SetupLightGizmos(light);
            }
        }

        public void UpdateBatchInfo()
        {
            // Set a new batchId on this model so it can be picked up in GPU intersections.
            m_BatchId = GpuIntersector.GetNextBatchId();
            HierarchyUtils.RecursivelySetMaterialBatchID(m_ModelInstance, m_BatchId);
            WidgetManager.m_Instance.AddWidgetToBatchMap(this, m_BatchId);
        }
    }
} // namespace TiltBrush
