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
using System.Linq;
using IsoMesh;
using UnityEngine;

namespace TiltBrush
{
    public class SdfStencil : StencilWidget
    {
        internal event Action ComponentsChanged;
        internal event Action PreviewChanged;

        internal enum PreviewStatus { Pending, Ready, Empty, Failed }
        internal PreviewStatus VisualStatus { get; private set; } = PreviewStatus.Pending;
        internal bool EditingOperands { get; set; }
        private Renderer m_AccessMarker;
        private MeshFilter m_GeneratedFilter;
        private const float k_AccessMarkerDiameter = 0.06f;

        private const double k_VisualRefreshIntervalSeconds = 0.1;
        private const double k_VisualRetryIdleDelaySeconds = 0.2;
#if UNITY_ANDROID
        private const int k_PreviewCellCount = 64;
#else
        private const int k_PreviewCellCount = 80;
#endif

        private SDFGroup m_SdfManager;
        private SDFPrimitive m_SharpBox;
        private SDFGroupMeshGenerator m_MeshGenerator;
        private int m_RequestedVisualRevision;
        private int m_StartedVisualRevision;
        private int m_CompletedVisualRevision;
        private int m_GeneratedVisualRevision = -1;
        private int m_LastIdleAttemptRevision;
        private bool m_StartedVisualGenerationWhileIdle;
        private double m_LastVisualMutationTime;
        private double m_LastVisualGenerationStartTime = double.NegativeInfinity;

        internal struct PrimitiveDefinition
        {
            public SDFPrimitiveType Type;
            public Vector4 Geometry;
            public TrTransform Transform;
            public SDFCombineType Operation;
            public float Blend;
            public bool Flip;

            public PrimitiveDefinition(
                SDFPrimitiveType type, Vector4 geometry, TrTransform transform,
                SDFCombineType operation, float blend, bool flip)
            {
                Type = type;
                Geometry = geometry;
                Transform = transform;
                Operation = operation;
                Blend = blend;
                Flip = flip;
            }
        }

        internal sealed class ComponentDefinition
        {
            internal Guid Identity { get; set; } = Guid.NewGuid();
            internal readonly PrimitiveDefinition? Primitive;
            internal readonly SDFMeshAsset MeshAsset;
            internal readonly TrTransform Transform;
            internal readonly SDFCombineType Operation;
            internal readonly float Blend;
            internal readonly bool Flip;

            internal bool IsPrimitive => Primitive.HasValue;

            internal ComponentDefinition(PrimitiveDefinition primitive)
            {
                Primitive = primitive;
                MeshAsset = null;
                Transform = primitive.Transform;
                Operation = primitive.Operation;
                Blend = primitive.Blend;
                Flip = primitive.Flip;
            }

            internal ComponentDefinition(
                SDFMeshAsset meshAsset, TrTransform transform,
                SDFCombineType operation, float blend, bool flip)
            {
                Primitive = null;
                MeshAsset = meshAsset;
                Transform = transform;
                Operation = operation;
                Blend = blend;
                Flip = flip;
            }
        }

        public int PrimitiveCount => GetPrimitives().Count;
        internal override bool HasSurface => m_SdfManager != null && !m_SdfManager.IsEmpty;
        public int ComponentCount => GetComponents().Count;

        public override Vector3 Extents
        {
            get
            {
                return m_Size * Vector3.one;
            }
            set
            {
                if (value.x == value.y && value.x == value.z)
                {
                    SetSignedWidgetSize(value.x);
                }
                else
                {
                    throw new ArgumentException("SDF Stencil does not support non-uniform extents");
                }
            }
        }

        public override GrabWidget Clone()
        {
            return Clone(transform.position, transform.rotation, m_Size);
        }

        public override GrabWidget Clone(Vector3 position, Quaternion rotation, float size)
        {
            SdfStencil clone = Instantiate(WidgetManager.m_Instance.SdfStencilPrefab);
            clone.m_PreviousCanvas = m_PreviousCanvas;
            clone.transform.position = position;
            clone.transform.rotation = rotation;
            clone.m_SkipIntroAnim = true;
            clone.m_ShowTimer = clone.m_ShowDuration;
            clone.transform.parent = transform.parent;
            clone.Show(true, false);
            clone.SetSignedWidgetSize(size);
            clone.CloneInitialMaterials(this);
            clone.Extents = Extents;
            clone.ReplaceComponents(GetComponentDefinitions());
            HierarchyUtils.RecursivelySetLayer(clone.transform, gameObject.layer);

            CanvasScript canvas = transform.parent.GetComponent<CanvasScript>();
            if (canvas != null)
            {
                IEnumerable<Material> materials = clone
                    .GetComponentsInChildren<Renderer>()
                    .SelectMany(renderer => renderer.materials);
                foreach (Material material in materials)
                {
                    foreach (string keyword in canvas.BatchManager.MaterialKeywords)
                    {
                        material.EnableKeyword(keyword);
                    }
                }
            }
            return clone;
        }

        protected override void Awake()
        {
            m_Type = StencilType.Custom;
            base.Awake();
            m_SdfManager = Instantiate(
                WidgetManager.m_Instance.m_SDFManager, transform, false);
            var sdfTransform = m_SdfManager.transform;
            sdfTransform.localPosition = Vector3.zero;
            sdfTransform.localRotation = Quaternion.identity;
            sdfTransform.localScale = Vector3.one;

            CreateBoundsCollider();
            RegisterGeneratedMeshRenderer();
            CreateAccessMarker();
            UpdateBoundsCollider();
            RequestVisualRefresh();
        }

        private void CreateBoundsCollider()
        {
            Collider previousCollider = m_Collider;
            GameObject boundsObject = new GameObject("SDF Bounds Collider");
            boundsObject.transform.SetParent(transform, false);
            boundsObject.layer = previousCollider.gameObject.layer;
            BoxCollider boundsCollider = boundsObject.AddComponent<BoxCollider>();
            boundsCollider.sharedMaterial = previousCollider.sharedMaterial;
            boundsCollider.isTrigger = previousCollider.isTrigger;
            boundsCollider.enabled = previousCollider.enabled;
            m_BoxCollider = boundsCollider;
            m_Collider = boundsCollider;
            m_GrabCollider = boundsCollider;
            previousCollider.enabled = false;
            Destroy(previousCollider);
        }

        private void CreateAccessMarker()
        {
            GameObject marker = GameObject.CreatePrimitive(PrimitiveType.Cube);
            marker.name = "SDF guide access";
            marker.transform.SetParent(transform, false);
            Destroy(marker.GetComponent<Collider>());
            m_AccessMarker = marker.GetComponent<Renderer>();
            m_AccessMarker.sharedMaterial = m_TintableMeshes[0].sharedMaterial;
            HierarchyUtils.RecursivelySetMaterialBatchID(marker.transform, m_BatchId);
            m_TintableMeshes = m_TintableMeshes.Concat(new[] { m_AccessMarker }).ToArray();
            m_HighlightMeshFilters = m_HighlightMeshFilters.Concat(
                new[] { marker.GetComponent<MeshFilter>() }).ToArray();
            UpdateAccessMarker();
        }

        private void UpdateAccessMarker()
        {
            if (m_AccessMarker == null) { return; }
            // A fixed world-space target at the guide origin survives empty operands and scaling.
            m_AccessMarker.transform.localScale = Vector3.one *
                (k_AccessMarkerDiameter / Mathf.Max(0.0001f, Mathf.Abs(transform.lossyScale.x)));
            m_AccessMarker.gameObject.layer = Pinned ? WidgetManager.m_Instance.PinnedStencilLayerIndex :
                WidgetManager.m_Instance.StencilLayerIndex;
        }

        public override Bounds GetBounds_SelectionCanvasSpace()
        {
            Bounds bounds = base.GetBounds_SelectionCanvasSpace();
            Vector3 origin = App.Scene.SelectionCanvas.transform.InverseTransformPoint(transform.position);
            float halfSize = k_AccessMarkerDiameter * 0.5f /
                Mathf.Max(0.0001f, Mathf.Abs(App.Scene.SelectionCanvas.Pose.scale));
            bounds.Encapsulate(origin - Vector3.one * halfSize);
            bounds.Encapsulate(origin + Vector3.one * halfSize);
            return bounds;
        }

        public override void RefreshVisibility(bool disabled)
        {
            base.RefreshVisibility(disabled);
            if (m_MeshGenerator != null && m_MeshGenerator.MeshRenderer != null)
            {
                m_MeshGenerator.MeshRenderer.enabled = !disabled &&
                    VisualStatus == PreviewStatus.Ready &&
                    m_GeneratedVisualRevision == m_RequestedVisualRevision;
            }
        }

        private void UpdateBoundsCollider()
        {
            var components = GetComponents();
            m_SharpBox = components.Count == 1 && components[0] is SDFPrimitive box &&
                box.Type == SDFPrimitiveType.Cuboid && box.Data.w == 0f &&
                box.Data.x > 0f && box.Data.y > 0f && box.Data.z > 0f &&
                box.Operation == SDFCombineType.SmoothUnion && !box.Flip ? box : null;
            Bounds bounds = CalculatePreviewBounds(GetComponentDefinitions(components));
            m_BoxCollider.transform.localPosition = bounds.center;
            m_BoxCollider.center = Vector3.zero;
            // A tiny nonzero box keeps Unity's collider valid for an empty SDF.
            m_BoxCollider.size = Vector3.Max(bounds.size, Vector3.one * 0.0001f);
        }

        private void RegisterGeneratedMeshRenderer()
        {
            m_MeshGenerator =
                m_SdfManager.GetComponentInChildren<SDFGroupMeshGenerator>(true);
            if (m_MeshGenerator == null)
            {
                Debug.LogWarning(
                    "SDFGuideSetup: SDF manager has no mesh generator", this);
                return;
            }

            m_MeshGenerator.MainSettings.AutoUpdate = false;
            m_MeshGenerator.MeshGenerationFinished += OnMeshGenerationFinished;

            MeshRenderer generatedRenderer = m_MeshGenerator.MeshRenderer;
            MeshFilter generatedFilter = generatedRenderer.GetComponent<MeshFilter>();
            if (generatedFilter == null)
            {
                Debug.LogWarning(
                    "SDFGuideSetup: Generated renderer has no mesh filter", this);
                return;
            }

            // The scene template may carry a baked demonstration mesh. It is borrowed,
            // not this guide's extraction result: detach it without clearing or destroying
            // the shared asset, so a pending/failed first extraction displays no stale shape.
            generatedFilter.sharedMesh = null;
            m_GeneratedFilter = generatedFilter;
            m_TintableMeshes = new Renderer[] { generatedRenderer };
            m_HighlightMeshFilters = new MeshFilter[] { generatedFilter };

            // The widget starts invisible; OnShow refreshes this using the current stencil state.
            generatedRenderer.enabled = false;
            HierarchyUtils.RecursivelySetMaterialBatchID(m_SdfManager.transform, m_BatchId);
            RestoreGameObjectLayer(App.Scene.MainCanvas.gameObject.layer);
            UpdateMaterialScale();
        }

        public static SDFPrimitiveType ParsePrimitiveType(string type)
        {
            switch (type?.Trim().ToLowerInvariant())
            {
                case "sphere": return SDFPrimitiveType.Sphere;
                case "torus": return SDFPrimitiveType.Torus;
                case "cuboid":
                case "box": return SDFPrimitiveType.Cuboid;
                case "boxframe":
                case "frame": return SDFPrimitiveType.BoxFrame;
                case "cylinder": return SDFPrimitiveType.Cylinder;
                case "capsule": return SDFPrimitiveType.Capsule;
                case "ellipsoid": return SDFPrimitiveType.Ellipsoid;
                case "cone": return SDFPrimitiveType.Cone;
                case "pyramid": return SDFPrimitiveType.Pyramid;
                default:
                    throw new ArgumentException(
                        $"Unknown SDF primitive type '{type}'. Expected sphere, torus, cuboid, boxframe, cylinder, capsule, ellipsoid, cone, or pyramid.",
                        nameof(type));
            }
        }

        public static string PrimitiveTypeName(SDFPrimitiveType type)
        {
            switch (type)
            {
                case SDFPrimitiveType.Sphere: return "sphere";
                case SDFPrimitiveType.Torus: return "torus";
                case SDFPrimitiveType.Cuboid: return "cuboid";
                case SDFPrimitiveType.BoxFrame: return "boxframe";
                case SDFPrimitiveType.Cylinder: return "cylinder";
                case SDFPrimitiveType.Capsule: return "capsule";
                case SDFPrimitiveType.Ellipsoid: return "ellipsoid";
                case SDFPrimitiveType.Cone: return "cone";
                case SDFPrimitiveType.Pyramid: return "pyramid";
                default: throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }
        }

        public static SDFCombineType ParseOperation(string operation)
        {
            switch (operation?.Trim().ToLowerInvariant())
            {
                case "union":
                case "add": return SDFCombineType.SmoothUnion;
                case "subtract": return SDFCombineType.SmoothSubtract;
                case "intersect": return SDFCombineType.SmoothIntersect;
                default:
                    throw new ArgumentException(
                        $"Unknown SDF operation '{operation}'. Expected union, subtract, or intersect.",
                        nameof(operation));
            }
        }

        public static string OperationName(SDFCombineType operation)
        {
            switch (operation)
            {
                case SDFCombineType.SmoothUnion: return "union";
                case SDFCombineType.SmoothSubtract: return "subtract";
                case SDFCombineType.SmoothIntersect: return "intersect";
                default: throw new ArgumentOutOfRangeException(nameof(operation), operation, null);
            }
        }

        public IReadOnlyList<SDFPrimitive> GetPrimitives()
        {
            return m_SdfManager.GetComponentsInChildren<SDFPrimitive>(true)
                .OrderBy(primitive => primitive.transform.GetSiblingIndex())
                .ToList();
        }

        internal void SetComponentTransform(int index, TrTransform transform)
        {
            var definitions = new List<ComponentDefinition>(GetComponentDefinitions());
            if (index < 0 || index >= definitions.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }

            ComponentDefinition component = definitions[index];
            if (component.IsPrimitive)
            {
                PrimitiveDefinition primitive = component.Primitive.Value;
                definitions[index] = new ComponentDefinition(new PrimitiveDefinition(
                    primitive.Type, primitive.Geometry, transform, primitive.Operation,
                    primitive.Blend, primitive.Flip));
            }
            else
            {
                definitions[index] = new ComponentDefinition(
                    component.MeshAsset, transform, component.Operation,
                    component.Blend, component.Flip);
            }
            definitions[index].Identity = component.Identity;
            ReplaceComponents(definitions);
        }

        internal void SetComponentPrimitiveGeometry(int index, Vector4 geometry)
        {
            List<ComponentDefinition> definitions =
                new List<ComponentDefinition>(GetComponentDefinitions());
            if (index < 0 || index >= definitions.Count)
            {
                throw new ArgumentOutOfRangeException(nameof(index));
            }
            ComponentDefinition component = definitions[index];
            if (!component.IsPrimitive)
            {
                throw new ArgumentException($"SDF component {index} is a mesh operand.");
            }
            PrimitiveDefinition primitive = component.Primitive.Value;
            definitions[index] = new ComponentDefinition(new PrimitiveDefinition(
                primitive.Type, geometry, primitive.Transform, primitive.Operation,
                primitive.Blend, primitive.Flip));
            definitions[index].Identity = component.Identity;
            ReplaceComponents(definitions);
        }

        internal IReadOnlyList<SDFObject> GetComponents()
        {
            return m_SdfManager.GetComponentsInChildren<SDFObject>(true)
                .Where(component => component.transform.parent == m_SdfManager.transform)
                .OrderBy(component => component.transform.GetSiblingIndex())
                .ToList();
        }

        private readonly Dictionary<SDFObject, Guid> m_ComponentIdentities =
            new Dictionary<SDFObject, Guid>();

        internal Guid GetComponentIdentity(SDFObject component)
        {
            if (!m_ComponentIdentities.TryGetValue(component, out Guid identity))
            {
                identity = Guid.NewGuid();
                m_ComponentIdentities.Add(component, identity);
            }
            return identity;
        }

        internal IReadOnlyList<ComponentDefinition> GetComponentDefinitions()
        {
            return GetComponentDefinitions(GetComponents());
        }

        private IReadOnlyList<ComponentDefinition> GetComponentDefinitions(IReadOnlyList<SDFObject> components)
        {
            var definitions = new List<ComponentDefinition>(components.Count);
            foreach (SDFObject component in components)
            {
                if (component is SDFPrimitive primitive)
                {
                    definitions.Add(new ComponentDefinition(new PrimitiveDefinition(
                        primitive.Type,
                        primitive.Data,
                        TrTransform.FromLocalTransform(primitive.transform),
                        primitive.Operation,
                        primitive.Smoothing,
                        primitive.Flip)));
                }
                else if (component is SDFMesh mesh)
                {
                    SDFGPUData gpuData = mesh.GetSDFGPUData(0);
                    definitions.Add(new ComponentDefinition(
                        mesh.Asset,
                        TrTransform.FromLocalTransform(mesh.transform),
                        (SDFCombineType)gpuData.CombineType,
                        mesh.Smoothing,
                        gpuData.Flip < 0));
                }
                definitions[definitions.Count - 1].Identity = GetComponentIdentity(component);
            }
            return definitions;
        }

        internal bool TryGetGeneratedMesh(out Mesh mesh, out Transform meshTransform)
        {
            mesh = null;
            meshTransform = null;
            if (VisualStatus != PreviewStatus.Ready ||
                m_MeshGenerator == null || m_MeshGenerator.MeshRenderer == null ||
                m_MeshGenerator.IsMeshGenerationPending ||
                m_CompletedVisualRevision != m_RequestedVisualRevision ||
                m_GeneratedVisualRevision != m_RequestedVisualRevision)
            {
                return false;
            }
            MeshFilter filter = m_MeshGenerator.MeshRenderer.GetComponent<MeshFilter>();
            if (filter == null || filter.sharedMesh == null || filter.sharedMesh.vertexCount == 0)
            {
                return false;
            }
            mesh = filter.sharedMesh;
            meshTransform = filter.transform;
            return true;
        }

        public SDFPrimitive GetPrimitive(int index)
        {
            IReadOnlyList<SDFPrimitive> primitives = GetPrimitives();
            if (index < 0)
            {
                index += primitives.Count;
            }
            if (index < 0 || index >= primitives.Count)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(index), index, $"SDF primitive index must be between 0 and {primitives.Count - 1}.");
            }
            return primitives[index];
        }

        public SDFPrimitive AddPrimitive(
            SDFPrimitiveType type, Vector4 geometry, TrTransform localTransform,
            SDFCombineType operation, float blend)
        {
            var definition = new PrimitiveDefinition(
                type, geometry, localTransform, operation, blend, false);
            ValidatePrimitiveDefinition(definition, ComponentCount);
            SDFPrimitive primitive = CreatePrimitive(definition);
            RefreshSdf();
            return primitive;
        }

        internal void ReplacePrimitives(IReadOnlyList<PrimitiveDefinition> definitions)
        {
            ValidatePrimitiveDefinitions(definitions);

            ReplaceComponents(definitions.Select(
                definition => new ComponentDefinition(definition)).ToList());
        }

        private static readonly Dictionary<SDFMeshAsset, int> sm_RuntimeAssetUsers =
            new Dictionary<SDFMeshAsset, int>();
        private List<SDFMeshAsset> m_OwnedMeshAssets = new List<SDFMeshAsset>();

        internal static List<SDFMeshAsset> RetainMeshAssets(
            IEnumerable<ComponentDefinition> definitions)
        {
            var assets = definitions.Where(component => !component.IsPrimitive)
                .Select(component => component.MeshAsset).Where(asset => asset != null &&
                    (asset.hideFlags & HideFlags.DontSave) == HideFlags.DontSave)
                .Distinct().ToList();
            foreach (SDFMeshAsset asset in assets)
            {
                sm_RuntimeAssetUsers.TryGetValue(asset, out int count);
                sm_RuntimeAssetUsers[asset] = count + 1;
            }
            return assets;
        }

        internal static void ReleaseMeshAssets(IEnumerable<SDFMeshAsset> assets)
        {
            foreach (SDFMeshAsset asset in assets)
            {
                if (asset == null || !sm_RuntimeAssetUsers.TryGetValue(asset, out int count))
                {
                    continue;
                }
                if (count > 1) { sm_RuntimeAssetUsers[asset] = count - 1; }
                else
                {
                    sm_RuntimeAssetUsers.Remove(asset);
                    if (Application.isPlaying) { Destroy(asset); }
                    else { DestroyImmediate(asset); }
                }
            }
        }

        internal void ReplaceComponents(IReadOnlyList<ComponentDefinition> definitions)
        {
            ValidateComponentDefinitions(definitions);
            List<SDFMeshAsset> previousAssets = m_OwnedMeshAssets;
            // Acquire before releasing previous components, since edits and clones share assets.
            m_OwnedMeshAssets = RetainMeshAssets(definitions);

            foreach (SDFObject component in GetComponents())
            {
                component.gameObject.SetActive(false);
                component.transform.SetParent(null, false);
                Destroy(component.gameObject);
            }

            m_ComponentIdentities.Clear();
            for (int i = 0; i < definitions.Count; ++i)
            {
                CreateComponent(definitions[i]);
            }
            ReleaseMeshAssets(previousAssets);
            RefreshSdf();
        }

        internal static void ValidatePrimitiveDefinitions(
            IReadOnlyList<PrimitiveDefinition> definitions)
        {
            if (definitions == null)
            {
                throw new ArgumentNullException(nameof(definitions));
            }
            for (int i = 0; i < definitions.Count; ++i)
            {
                ValidatePrimitiveDefinition(definitions[i], i);
            }
        }

        internal static void ValidateComponentDefinitions(
            IReadOnlyList<ComponentDefinition> definitions)
        {
            if (definitions == null)
            {
                throw new ArgumentNullException(nameof(definitions));
            }
            for (int i = 0; i < definitions.Count; ++i)
            {
                ComponentDefinition definition = definitions[i];
                if (definition == null)
                {
                    throw new ArgumentException($"SDF component {i} cannot be null.");
                }
                if (definition.IsPrimitive)
                {
                    ValidatePrimitiveDefinition(definition.Primitive.Value, i);
                }
                else
                {
                    ValidateMeshDefinition(definition, i);
                }
            }
        }

        public void SetPrimitiveGeometry(
            SDFPrimitive primitive, SDFPrimitiveType type, Vector4 geometry)
        {
            ValidatePrimitive(primitive);
            primitive.SetType(type);
            primitive.SetData(geometry);
            primitive.gameObject.name = PrimitiveTypeName(type);
            RefreshSdf();
        }

        public void SetPrimitiveTransform(SDFPrimitive primitive, TrTransform localTransform)
        {
            ValidatePrimitive(primitive);
            if (localTransform.scale <= 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(localTransform), localTransform.scale,
                    "An SDF primitive transform must have a positive scale.");
            }
            ApplyLocalTransform(primitive.transform, localTransform);
            RefreshSdf();
        }

        public void SetPrimitiveOperation(SDFPrimitive primitive, SDFCombineType operation)
        {
            ValidatePrimitive(primitive);
            if (IsFirstComponent(primitive) && operation != SDFCombineType.SmoothUnion)
            {
                throw new ArgumentException(
                    "The first SDF primitive must use the union operation.", nameof(operation));
            }
            primitive.SetOperation(operation);
            RefreshSdf();
        }

        public void SetPrimitiveBlend(SDFPrimitive primitive, float blend)
        {
            ValidatePrimitive(primitive);
            if (blend < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(blend), blend, "SDF blend cannot be negative.");
            }
            primitive.SetSmoothing(blend);
            RefreshSdf();
        }

        public void UpdatePrimitive(
            SDFPrimitive primitive, SDFPrimitiveType? type = null, Vector4? geometry = null,
            TrTransform? localTransform = null, SDFCombineType? operation = null,
            float? blend = null)
        {
            ValidatePrimitive(primitive);
            SDFCombineType updatedOperation = operation ?? primitive.Operation;
            float updatedBlend = blend ?? primitive.Smoothing;
            if (IsFirstComponent(primitive) && updatedOperation != SDFCombineType.SmoothUnion)
            {
                throw new ArgumentException("The first SDF primitive must use the union operation.");
            }
            if (updatedBlend < 0f)
            {
                throw new ArgumentOutOfRangeException(nameof(blend), updatedBlend, "SDF blend cannot be negative.");
            }
            if (localTransform.HasValue && localTransform.Value.scale <= 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(localTransform), localTransform.Value.scale,
                    "An SDF primitive transform must have a positive scale.");
            }

            SDFPrimitiveType updatedType = type ?? primitive.Type;
            primitive.Configure(
                updatedType, geometry ?? primitive.Data, updatedOperation, updatedBlend,
                primitive.Flip);
            primitive.gameObject.name = PrimitiveTypeName(updatedType);
            if (localTransform.HasValue)
            {
                ApplyLocalTransform(primitive.transform, localTransform.Value);
            }
            RefreshSdf();
        }

        public void RemovePrimitive(SDFPrimitive primitive)
        {
            ValidatePrimitive(primitive);
            primitive.gameObject.SetActive(false);
            primitive.transform.SetParent(null, false);
            Destroy(primitive.gameObject);

            IReadOnlyList<SDFObject> remaining = GetComponents();
            if (remaining.Count > 0 && remaining[0] is SDFPrimitive firstPrimitive &&
                firstPrimitive.Operation != SDFCombineType.SmoothUnion)
            {
                firstPrimitive.SetOperation(SDFCombineType.SmoothUnion);
            }
            else if (remaining.Count > 0 && remaining[0] is SDFMesh firstMesh)
            {
                SetPrivateField(firstMesh, "m_operation", SDFCombineType.SmoothUnion);
            }
            RefreshSdf();
        }

        public void ClearPrimitives()
        {
            ReplacePrimitives(Array.Empty<PrimitiveDefinition>());
        }

        protected override void PopulateSaveState(Guides.State state)
        {
            IReadOnlyList<SDFObject> components = GetComponents();
            var componentStates = new Guides.SdfPrimitiveState[components.Count];
            for (int i = 0; i < components.Count; ++i)
            {
                SDFObject component = components[i];
                if (component is SDFPrimitive primitive)
                {
                    componentStates[i] = new Guides.SdfPrimitiveState
                    {
                        Type = PrimitiveTypeName(primitive.Type),
                        Geometry = primitive.Data,
                        Transform = TrTransform.FromLocalTransform(primitive.transform),
                        Operation = OperationName(primitive.Operation),
                        Blend = primitive.Smoothing,
                        Flip = primitive.Flip
                    };
                }
                else if (component is SDFMesh mesh)
                {
                    componentStates[i] = CreateMeshSaveState(mesh);
                }
                else
                {
                    throw new InvalidOperationException(
                        $"Unsupported SDF component {component.GetType().Name}.");
                }
            }
            state.Sdf = new Guides.SdfGuideState { Primitives = componentStates };
        }

        protected override void ApplySaveState(Guides.State state)
        {
            if (state.Sdf == null)
            {
                throw new ArgumentException("An SDF guide state requires an Sdf definition.", nameof(state));
            }
            if (state.Sdf.Primitives == null)
            {
                throw new ArgumentException(
                    "An SDF guide definition requires a Primitives array.", nameof(state));
            }

            var restoredAssets = new List<SDFMeshAsset>();
            try
            {
                var definitions = new List<ComponentDefinition>(state.Sdf.Primitives.Length);
                for (int i = 0; i < state.Sdf.Primitives.Length; ++i)
                {
                    Guides.SdfPrimitiveState component = state.Sdf.Primitives[i];
                    if (component == null)
                    {
                        throw new ArgumentException($"SDF component {i} cannot be null.", nameof(state));
                    }
                    if (!component.HasTransform)
                    {
                        throw new ArgumentException($"SDF component {i} requires Transform.", nameof(state));
                    }
                    if (!component.HasBlend)
                    {
                        throw new ArgumentException($"SDF component {i} requires Blend.", nameof(state));
                    }
                    if (!component.HasFlip)
                    {
                        throw new ArgumentException($"SDF component {i} requires Flip.", nameof(state));
                    }

                    if (component.Mesh != null)
                    {
                        ComponentDefinition definition = CreateMeshDefinition(component, i);
                        restoredAssets.AddRange(RetainMeshAssets(new[] { definition }));
                        definitions.Add(definition);
                        continue;
                    }
                    if (!component.HasGeometry)
                    {
                        throw new ArgumentException(
                            $"SDF primitive {i} requires Geometry.", nameof(state));
                    }
                    definitions.Add(new ComponentDefinition(new PrimitiveDefinition(
                        ParsePrimitiveType(component.Type), component.Geometry,
                        component.Transform, ParseOperation(component.Operation),
                        component.Blend, component.Flip)));
                }
                ReplaceComponents(definitions);
            }
            finally
            {
                // ReplaceComponents acquires its own references only after validation.
                ReleaseMeshAssets(restoredAssets);
            }
        }

        public void RefreshSdf()
        {
            m_SdfManager.RequestUpdate(onlySendBufferOnChange: false);
            UpdateBoundsCollider();
            RequestVisualRefresh();
            ComponentsChanged?.Invoke();
        }

        private void RequestVisualRefresh()
        {
            ++m_RequestedVisualRevision;
            m_LastVisualMutationTime = Time.realtimeSinceStartupAsDouble;
            VisualStatus = PreviewStatus.Pending;
            // Selection highlights draw mesh filters independently of renderer visibility.
            if (m_GeneratedFilter != null && m_GeneratedFilter.sharedMesh != null)
            {
                m_GeneratedFilter.sharedMesh.Clear();
            }
            RefreshVisibility(WidgetManager.m_Instance.StencilsDisabled);
        }

        private void OnMeshGenerationFinished(bool succeeded)
        {
            bool hasGeometry = succeeded && m_MeshGenerator.MeshRenderer.enabled &&
                m_GeneratedFilter != null && m_GeneratedFilter.sharedMesh != null &&
                m_GeneratedFilter.sharedMesh.vertexCount > 0;
            if (!hasGeometry && m_GeneratedFilter != null && m_GeneratedFilter.sharedMesh != null)
            {
                m_GeneratedFilter.sharedMesh.Clear();
            }
            if (m_StartedVisualRevision == m_RequestedVisualRevision)
            {
                VisualStatus = !succeeded ? PreviewStatus.Failed :
                    hasGeometry ? PreviewStatus.Ready : PreviewStatus.Empty;
            }
            else
            {
                VisualStatus = PreviewStatus.Pending;
                if (m_GeneratedFilter != null && m_GeneratedFilter.sharedMesh != null)
                {
                    m_GeneratedFilter.sharedMesh.Clear();
                }
            }
            if (succeeded) { m_GeneratedVisualRevision = m_StartedVisualRevision; }
            // A revision is considered handled even if generation failed. This avoids an
            // unsupported or failing readback producing a retry-and-log loop every frame.
            // A failed generation can retry once after edits settle.
            m_CompletedVisualRevision = Math.Max(
                m_CompletedVisualRevision, m_StartedVisualRevision);
            if (m_StartedVisualGenerationWhileIdle)
            {
                m_LastIdleAttemptRevision = Math.Max(
                    m_LastIdleAttemptRevision, m_StartedVisualRevision);
            }

            RefreshVisibility(WidgetManager.m_Instance.StencilsDisabled);
            PreviewChanged?.Invoke();
        }

        protected override void OnUpdate()
        {
            UpdateAccessMarker();
            base.OnUpdate();
            // IsoMesh readback spans frames. Build the first mesh in the final creation
            // frame rather than letting the intro animation change its coordinate frame.
            if (m_IntroAnimState == IntroAnimState.In) { return; }

            if (m_MeshGenerator == null || m_SdfManager == null ||
                !m_SdfManager.gameObject.activeInHierarchy)
            {
                return;
            }

            if (m_SdfManager.IsEmpty)
            {
                MeshFilter filter = m_MeshGenerator.MeshRenderer.GetComponent<MeshFilter>();
                if (filter != null && filter.sharedMesh != null)
                {
                    filter.sharedMesh.Clear();
                }
                m_CompletedVisualRevision = m_RequestedVisualRevision;
                m_LastIdleAttemptRevision = m_RequestedVisualRevision;
                if (VisualStatus != PreviewStatus.Empty)
                {
                    VisualStatus = PreviewStatus.Empty;
                    RefreshVisibility(WidgetManager.m_Instance.StencilsDisabled);
                    PreviewChanged?.Invoke();
                }
                return;
            }

            if (m_MeshGenerator.IsMeshGenerationPending)
            {
                return;
            }

            double now = Time.realtimeSinceStartupAsDouble;
            bool refreshIntervalElapsed =
                now - m_LastVisualGenerationStartTime >= k_VisualRefreshIntervalSeconds;
            bool editingIsIdle =
                now - m_LastVisualMutationTime >= k_VisualRetryIdleDelaySeconds;
            bool needsUpdatedMesh =
                m_CompletedVisualRevision < m_RequestedVisualRevision;
            bool shouldRetryFailedMesh = editingIsIdle &&
                m_GeneratedVisualRevision != m_RequestedVisualRevision &&
                m_LastIdleAttemptRevision < m_RequestedVisualRevision;
            if (!needsUpdatedMesh && !shouldRetryFailedMesh)
            {
                return;
            }
            if (!refreshIntervalElapsed && !editingIsIdle)
            {
                return;
            }

            int targetRevision = m_RequestedVisualRevision;
            int previousStartedRevision = m_StartedVisualRevision;
            bool previousStartedWhileIdle = m_StartedVisualGenerationWhileIdle;
            int previousRequestCount = m_MeshGenerator.MeshGenerationRequestCount;
            FitPreviewGrid();
            // Creation animation moves the guide after the group's Update. Snapshot the
            // operand transforms at the same pose as the extraction grid before dispatch.
            m_SdfManager.RequestUpdate(onlySendBufferOnChange: false);
            m_StartedVisualRevision = targetRevision;
            m_StartedVisualGenerationWhileIdle = editingIsIdle;
            m_MeshGenerator.UpdateMesh();

            if (m_MeshGenerator.MeshGenerationRequestCount == previousRequestCount)
            {
                m_StartedVisualRevision = previousStartedRevision;
                m_StartedVisualGenerationWhileIdle = previousStartedWhileIdle;
                return;
            }

            m_LastVisualGenerationStartTime = now;
        }

        private void FitPreviewGrid()
        {
            Bounds bounds = CalculatePreviewBounds(GetComponentDefinitions());
            VoxelSettings settings = m_MeshGenerator.VoxelSettings;
            int previousCellCount = settings.CellCount;
            int cellCount = k_PreviewCellCount;
            // Reserve two cells on each side so extraction never reaches the volume edge.
            float cellSize = Mathf.Max(
                0.0001f, bounds.size.Max() / (cellCount - 4));

            // IsoMesh exposes voxel settings as read-only properties. Use a fixed preview
            // resolution, fitting the sampling scale and centre to the composite.
            const System.Reflection.BindingFlags fields =
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            typeof(VoxelSettings).GetField("m_cellSizeMode", fields)
                .SetValue(settings, CellSizeMode.Fixed);
            typeof(VoxelSettings).GetField("m_cellCount", fields).SetValue(settings, cellCount);
            typeof(VoxelSettings).GetField("m_cellSize", fields).SetValue(settings, cellSize);
            if (previousCellCount != cellCount)
            {
                m_MeshGenerator.OnCellCountChanged();
            }
            m_MeshGenerator.OnCellSizeChanged();

            // Move the sampling grid without moving the previous preview while readback
            // is pending. The mesh generator writes vertices in the renderer's own frame.
            Transform meshTransform = m_MeshGenerator.MeshRenderer.transform;
            Vector3 meshPosition = meshTransform.position;
            m_MeshGenerator.transform.position =
                m_SdfManager.transform.TransformPoint(bounds.center);
            meshTransform.position = meshPosition;
        }

        internal static Bounds CalculatePreviewBounds(IReadOnlyList<ComponentDefinition> components)
        {
            Bounds result = new Bounds();
            bool hasBounds = false;
            float smoothing = 0f;
            float maximumScale = 0f;
            foreach (ComponentDefinition component in components)
            {
                Bounds localBounds;
                if (component.IsPrimitive)
                {
                    PrimitiveDefinition primitive = component.Primitive.Value;
                    Vector4 data = primitive.Geometry;
                    Vector3 extents;
                    switch (primitive.Type)
                    {
                        case SDFPrimitiveType.Sphere:
                            extents = Vector3.one * data.x;
                            break;
                        case SDFPrimitiveType.Torus:
                            extents = new Vector3(data.x + data.y, data.y, data.x + data.y);
                            break;
                        case SDFPrimitiveType.Cuboid:
                        case SDFPrimitiveType.BoxFrame:
                        case SDFPrimitiveType.Ellipsoid:
                            extents = new Vector3(data.x, data.y, data.z);
                            break;
                        case SDFPrimitiveType.Cylinder:
                        case SDFPrimitiveType.Cone:
                        case SDFPrimitiveType.Pyramid:
                            extents = new Vector3(data.x, data.y, data.x);
                            break;
                        case SDFPrimitiveType.Capsule:
                            extents = new Vector3(data.x, data.x + data.y, data.x);
                            break;
                        default:
                            throw new ArgumentOutOfRangeException(nameof(primitive.Type));
                    }
                    localBounds = new Bounds(Vector3.zero, extents * 2f);
                }
                else
                {
                    localBounds = new Bounds(
                        (component.MeshAsset.MinBounds + component.MeshAsset.MaxBounds) * 0.5f,
                        component.MeshAsset.MaxBounds - component.MeshAsset.MinBounds);
                }

                // Include every operand conservatively, including rotated and scaled meshes.
                for (int corner = 0; corner < 8; ++corner)
                {
                    Vector3 point = localBounds.center + Vector3.Scale(localBounds.extents,
                        new Vector3((corner & 1) == 0 ? -1 : 1,
                            (corner & 2) == 0 ? -1 : 1, (corner & 4) == 0 ? -1 : 1));
                    point = component.Transform * point;
                    if (!hasBounds)
                    {
                        result = new Bounds(point, Vector3.zero);
                        hasBounds = true;
                    }
                    else
                    {
                        result.Encapsulate(point);
                    }
                }
                smoothing += Mathf.Max(0f, component.Blend);
                maximumScale = Mathf.Max(maximumScale, component.Transform.scale);
            }
            // Smoothing can expand a union beyond any individual operand's surface.
            // Accumulated full blend widths conservatively cover repeated smooth unions.
            result.Expand(2f * smoothing * maximumScale);
            return result;
        }

        private void ValidatePrimitive(SDFPrimitive primitive)
        {
            if (primitive == null || primitive.Group != m_SdfManager)
            {
                throw new ArgumentException("The primitive does not belong to this SDF guide.", nameof(primitive));
            }
        }

        private bool IsFirstComponent(SDFObject component)
        {
            IReadOnlyList<SDFObject> components = GetComponents();
            return components.Count > 0 && components[0] == component;
        }

        private SDFPrimitive CreatePrimitive(PrimitiveDefinition definition)
        {
            var primitiveObject = new GameObject(PrimitiveTypeName(definition.Type));
            primitiveObject.SetActive(false);
            primitiveObject.transform.SetParent(m_SdfManager.transform, false);
            ApplyLocalTransform(primitiveObject.transform, definition.Transform);

            SDFPrimitive primitive = primitiveObject.AddComponent<SDFPrimitive>();
            primitive.Configure(
                definition.Type, definition.Geometry, definition.Operation,
                definition.Blend, definition.Flip);
            primitiveObject.SetActive(true);
            return primitive;
        }

        private SDFObject CreateComponent(ComponentDefinition definition)
        {
            SDFObject component = definition.IsPrimitive
                ? CreatePrimitive(definition.Primitive.Value)
                : CreateMesh(definition);
            m_ComponentIdentities[component] = definition.Identity;
            return component;
        }

        private SDFMesh CreateMesh(ComponentDefinition definition)
        {
            var meshObject = new GameObject("Mesh");
            meshObject.SetActive(false);
            meshObject.transform.SetParent(m_SdfManager.transform, false);
            ApplyLocalTransform(meshObject.transform, definition.Transform);

            SDFMesh mesh = meshObject.AddComponent<SDFMesh>();
            SetPrivateField(mesh, "m_asset", definition.MeshAsset);
            SetPrivateField(mesh, "m_operation", definition.Operation);
            SetPrivateField(mesh, "m_flip", definition.Flip);
            mesh.SetSmoothing(definition.Blend);
            meshObject.SetActive(true);
            return mesh;
        }

        private static Guides.SdfPrimitiveState CreateMeshSaveState(SDFMesh mesh)
        {
            SDFMeshAsset asset = mesh.Asset;
            if (asset == null)
            {
                throw new InvalidOperationException("An SDF mesh component has no asset.");
            }
            asset.GetDataArrays(out float[] samples, out float[] packedUvs);
            SDFGPUData gpuData = mesh.GetSDFGPUData(0);
            return new Guides.SdfPrimitiveState
            {
                Type = "mesh",
                Transform = TrTransform.FromLocalTransform(mesh.transform),
                Operation = OperationName((SDFCombineType)gpuData.CombineType),
                Blend = mesh.Smoothing,
                Flip = gpuData.Flip < 0,
                Mesh = new Guides.SdfMeshState
                {
                    Size = asset.Size,
                    Padding = asset.Padding,
                    MinBounds = asset.MinBounds,
                    MaxBounds = asset.MaxBounds,
                    Samples = FloatsToBytes(samples),
                    PackedUvs = FloatsToBytes(packedUvs)
                }
            };
        }

        private static ComponentDefinition CreateMeshDefinition(
            Guides.SdfPrimitiveState component, int index)
        {
            SDFCombineType operation = ParseOperation(component.Operation);
            Guides.SdfMeshState mesh = component.Mesh;
            float[] samples = BytesToFloats(mesh.Samples, $"SDF mesh {index} samples");
            float[] packedUvs = BytesToFloats(mesh.PackedUvs, $"SDF mesh {index} UVs");
            SDFMeshAsset asset = RuntimeSDFGenerator.CreateSDFAsset(
                null, samples, packedUvs, mesh.Size, mesh.Padding,
                mesh.MinBounds, mesh.MaxBounds);
            return new ComponentDefinition(
                asset, component.Transform, operation,
                component.Blend, component.Flip);
        }

        private static byte[] FloatsToBytes(float[] values)
        {
            if (values == null || values.Length == 0)
            {
                return null;
            }
            var bytes = new byte[values.Length * sizeof(float)];
            Buffer.BlockCopy(values, 0, bytes, 0, bytes.Length);
            return bytes;
        }

        private static float[] BytesToFloats(byte[] bytes, string description)
        {
            if (bytes == null || bytes.Length == 0)
            {
                return null;
            }
            if (bytes.Length % sizeof(float) != 0)
            {
                throw new ArgumentException($"{description} have an invalid byte length.");
            }
            var values = new float[bytes.Length / sizeof(float)];
            Buffer.BlockCopy(bytes, 0, values, 0, bytes.Length);
            return values;
        }

        private static void SetPrivateField<T>(SDFMesh mesh, string fieldName, T value)
        {
            var field = typeof(SDFMesh).GetField(
                fieldName,
                System.Reflection.BindingFlags.NonPublic |
                System.Reflection.BindingFlags.Instance);
            if (field == null)
            {
                throw new MissingFieldException(typeof(SDFMesh).FullName, fieldName);
            }
            field.SetValue(mesh, value);
        }

        private static void ValidatePrimitiveDefinition(PrimitiveDefinition definition, int index)
        {
            if (!Enum.IsDefined(typeof(SDFPrimitiveType), definition.Type))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(definition), definition.Type, $"SDF primitive {index} has an unknown type.");
            }
            if (!Enum.IsDefined(typeof(SDFCombineType), definition.Operation))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(definition), definition.Operation,
                    $"SDF primitive {index} has an unknown operation.");
            }
            if (index == 0 && definition.Operation != SDFCombineType.SmoothUnion)
            {
                throw new ArgumentException("The first SDF primitive must use the union operation.");
            }
            if (!IsFinite(definition.Geometry))
            {
                throw new ArgumentException($"SDF primitive {index} geometry must be finite.");
            }
            if (!definition.Transform.IsFinite())
            {
                throw new ArgumentException($"SDF primitive {index} transform must be finite.");
            }
            if (definition.Transform.scale <= 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(definition), definition.Transform.scale,
                    $"SDF primitive {index} transform must have a positive scale.");
            }
            if (!IsFinite(definition.Blend) || definition.Blend < 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(definition), definition.Blend,
                    $"SDF primitive {index} blend must be finite and non-negative.");
            }
        }

        private static void ValidateMeshDefinition(ComponentDefinition definition, int index)
        {
            if (definition.MeshAsset == null)
            {
                throw new ArgumentException($"SDF mesh {index} requires an asset.");
            }
            if (!Enum.IsDefined(typeof(SDFCombineType), definition.Operation))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(definition), definition.Operation,
                    $"SDF mesh {index} has an unknown operation.");
            }
            if (index == 0 && definition.Operation != SDFCombineType.SmoothUnion)
            {
                throw new ArgumentException("The first SDF component must use the union operation.");
            }
            if (!definition.Transform.IsFinite() || definition.Transform.scale <= 0f)
            {
                throw new ArgumentException(
                    $"SDF mesh {index} transform must be finite with a positive scale.");
            }
            if (!IsFinite(definition.Blend) || definition.Blend < 0f)
            {
                throw new ArgumentOutOfRangeException(
                    nameof(definition), definition.Blend,
                    $"SDF mesh {index} blend must be finite and non-negative.");
            }
        }

        private static bool IsFinite(Vector4 value)
        {
            return IsFinite(value.x) && IsFinite(value.y) &&
                IsFinite(value.z) && IsFinite(value.w);
        }

        private static bool IsFinite(float value)
        {
            return !float.IsNaN(value) && !float.IsInfinity(value);
        }

        private static void ApplyLocalTransform(Transform target, TrTransform localTransform)
        {
            target.localPosition = localTransform.translation;
            target.localRotation = localTransform.rotation;
            target.localScale = Vector3.one * localTransform.scale;
        }

        protected override void OnShow()
        {
            base.OnShow();
            m_SdfManager.gameObject.SetActive(true);
            RequestVisualRefresh();
        }

        protected override void OnHideStart()
        {
            base.OnHideStart();
            m_SdfManager.gameObject.SetActive(false);
            m_hasValidHit = false;
        }

        protected override void OnDestroy()
        {
            ReleaseMeshAssets(m_OwnedMeshAssets);
            m_OwnedMeshAssets.Clear();
            if (m_MeshGenerator != null)
            {
                m_MeshGenerator.MeshGenerationFinished -= OnMeshGenerationFinished;
            }
            base.OnDestroy();
        }

        // Smoothing for jitter reduction
        private Vector3 m_lastHitPos = Vector3.zero;
        private Vector3 m_lastHitNormal = Vector3.forward;
        private bool m_hasValidHit = false;
        private const float SMOOTHING_FACTOR = 0.7f;
        private const float MAX_RAYCAST_DISTANCE = 0.5f;
        private static readonly Vector2[] sm_RayOffsets =
        {
            Vector2.zero,
            new Vector2(0.3f, 0),
            new Vector2(-0.3f, 0),
            new Vector2(0, 0.3f),
            new Vector2(0, -0.3f),
            new Vector2(0.2f, 0.2f),
            new Vector2(0.2f, -0.2f),
            new Vector2(-0.2f, 0.2f),
            new Vector2(-0.2f, -0.2f),
        };

        public override void FindClosestPointOnSurface(
            Vector3 pos, out Vector3 surfacePos, out Vector3 surfaceNorm)
        {
            if (!TryFindClosestPointOnSurface(pos, out surfacePos, out surfaceNorm))
            {
                throw new InvalidOperationException("No surface point could be obtained from this SDF guide.");
            }
        }

        public override bool TryFindClosestPointOnSurface(
            Vector3 pos, out Vector3 surfacePos, out Vector3 surfaceNorm)
        {
            if (!HasSurface)
            {
                surfacePos = pos;
                surfaceNorm = Vector3.zero;
                return false;
            }
            if (m_SharpBox != null)
            {
                ProjectToBox(m_SharpBox.transform, m_SharpBox.Data, pos, out surfacePos, out surfaceNorm);
                return true;
            }
            // IsoMesh evaluates distances in each shape's local units. Its nearest-point
            // query applies that distance directly in world space, which breaks when the
            // scene or guide is scaled. Keep the world-space gradient's magnitude to
            // convert the field value into a world-space displacement.
            Mapper mapper = m_SdfManager.Mapper;
            float radius = m_Collider != null ? m_Collider.bounds.extents.magnitude :
                Mathf.Abs(GetSignedWidgetSize() * Coords.CanvasPose.scale);
            radius = Mathf.Max(radius, 0.0001f);
            // Include the distance to the bounds so distant queries can reach the guide
            // within the iteration limit without removing the Newton-step safeguard.
            float distanceToBounds = m_Collider != null ?
                Mathf.Sqrt(m_Collider.bounds.SqrDistance(pos)) : Vector3.Distance(pos, transform.position);
            float maxStep = distanceToBounds + radius * 2f;
            if (!TryProjectToSurface(mapper, pos, radius, maxStep, out surfacePos) &&
                !TryProjectStationaryPointToSurface(mapper, pos, radius, maxStep, out surfacePos))
            {
                surfaceNorm = Vector3.zero;
                return false;
            }
            surfaceNorm = m_SdfManager.GetSurfaceNormal(surfacePos);
            return surfaceNorm.sqrMagnitude > 0f &&
                !float.IsNaN(surfaceNorm.sqrMagnitude) && !float.IsInfinity(surfaceNorm.sqrMagnitude);
        }

        internal static void ProjectToBox(Transform box, Vector3 halfWidth, Vector3 query,
            out Vector3 point, out Vector3 normal)
        {
            Vector3 local = box.InverseTransformPoint(query);
            CubeStencil.FindClosestPointOnBoxSurface(local, halfWidth, out point, out normal);
            // Unity's normalized returns zero for very short offsets just outside a face.
            if (normal == Vector3.zero)
            {
                Vector3 offset = local - point;
                normal = offset / offset.magnitude;
            }
            point = box.TransformPoint(point);
            normal = box.worldToLocalMatrix.transpose.MultiplyVector(normal).normalized;
        }

        internal static bool TryProjectToSurface(
            Mapper mapper, Vector3 query, float radius, float maxStep, out Vector3 surfacePos)
        {
            surfacePos = query;
            float tolerance = radius * 0.0001f;
            for (int iteration = 0; iteration <= 12; ++iteration)
            {
                float value = mapper.Map(surfacePos);
                if (value == 0f) return true;
                Vector3 gradient = mapper.MapGradient(surfacePos);
                float gradientSquared = gradient.sqrMagnitude;
                if (!(gradientSquared > 0f) || float.IsInfinity(gradientSquared)) return false;
                Vector3 displacement = gradient * (value / gradientSquared);
                float displacementSquared = displacement.sqrMagnitude;
                if (float.IsNaN(displacementSquared) || float.IsInfinity(displacementSquared)) return false;
                if (displacementSquared <= tolerance * tolerance) return true;
                if (iteration == 12) return false;

                // Blends can have small gradients. Limit Newton steps and backtrack until
                // the field residual decreases instead of accepting an overshoot.
                displacement = Vector3.ClampMagnitude(displacement, maxStep);
                bool improved = false;
                for (int backtrack = 0; backtrack < 8; ++backtrack)
                {
                    Vector3 candidate = surfacePos - displacement;
                    if (Mathf.Abs(mapper.Map(candidate)) < Mathf.Abs(value))
                    {
                        surfacePos = candidate;
                        improved = true;
                        break;
                    }
                    displacement *= 0.5f;
                }
                if (!improved) return false;
            }
            return false;
        }

        private static readonly Vector3[] sm_ProjectionDirections =
        {
            Vector3.right, Vector3.left, Vector3.up,
            Vector3.down, Vector3.forward, Vector3.back,
        };

        internal static bool TryProjectStationaryPointToSurface(
            Mapper mapper, Vector3 query, float radius, float maxStep, out Vector3 closest)
        {
            // A field extremum has no projection direction. Probe nearby points when
            // the direct projection cannot converge, then retain the nearest result.
            closest = query;
            float closestSquared = float.PositiveInfinity;
            foreach (Vector3 direction in sm_ProjectionDirections)
            {
                Vector3 candidate = query + direction * (radius * 0.01f);
                if (TryProjectToSurface(mapper, candidate, radius, maxStep, out candidate))
                {
                    float candidateSquared = (candidate - query).sqrMagnitude;
                    if (candidateSquared < closestSquared)
                    {
                        closest = candidate;
                        closestSquared = candidateSquared;
                    }
                }
            }
            return !float.IsPositiveInfinity(closestSquared);
        }

        public override void RaycastToNearest(Vector3 origin, Quaternion rot, out Vector3 surfacePos, out Vector3 surfaceNorm)
        {
            // Cast multiple rays in a cone pattern in front of the controller
            // Try -forward since controller might be pointing backwards
            Vector3 forward = rot * (-Vector3.forward);
            Vector3 right = rot * Vector3.right;
            Vector3 up = rot * Vector3.up;

            Vector3 closestHit = origin;
            Vector3 closestNormal = forward;
            float closestDistance = float.MaxValue;
            bool foundHit = false;

            foreach (Vector2 offset in sm_RayOffsets)
            {
                Vector3 rayDir = forward + right * offset.x + up * offset.y;
                Vector3 normalizedDir = rayDir.normalized;

                if (m_SdfManager.Raycast(
                    origin, normalizedDir, out Vector3 hitPoint, out Vector3 hitNormal,
                    MAX_RAYCAST_DISTANCE))
                {
                    float distance = Vector3.Distance(origin, hitPoint);

                    if (distance > 0.05f && distance <= MAX_RAYCAST_DISTANCE &&
                        distance < closestDistance)
                    {
                        closestHit = hitPoint;
                        closestNormal = hitNormal;
                        closestDistance = distance;
                        foundHit = true;
                    }
                }
            }

            if (foundHit)
            {
                // Apply smoothing to reduce jitter
                if (m_hasValidHit)
                {
                    closestHit = Vector3.Lerp(m_lastHitPos, closestHit, 1f - SMOOTHING_FACTOR);
                    closestNormal = Vector3.Slerp(m_lastHitNormal, closestNormal, 1f - SMOOTHING_FACTOR).normalized;
                }

                m_lastHitPos = closestHit;
                m_lastHitNormal = closestNormal;
                m_hasValidHit = true;

                surfacePos = closestHit;
                surfaceNorm = closestNormal;
            }
            else
            {
                surfacePos = origin;
                surfaceNorm = forward;
            }
        }

        override public float GetActivationScore(
            Vector3 vControllerPos, InputManager.ControllerName name)
        {
            if (m_AccessMarker != null && !EditingOperands &&
                m_AccessMarker.bounds.SqrDistance(vControllerPos) <= 0.0025f)
            {
                return 1f;
            }
            if (EditingOperands) { return -1f; }
            if (!HasSurface) { return -1f; }
            // Use the fitted bounds collider as a cheap broad-phase test, but use the signed
            // distance field itself to decide whether the controller is inside the guide.
            if (m_Collider != null && !m_Collider.bounds.Contains(vControllerPos))
            {
                return -1.0f;
            }

            float signedDistance = m_SdfManager.GetDistanceToSurface(vControllerPos);
            if (signedDistance > 0.0f)
            {
                return -1.0f;
            }

            float characteristicRadius = m_Collider != null
                ? m_Collider.bounds.extents.Max()
                : Mathf.Abs(GetSignedWidgetSize()) * 0.5f * Coords.CanvasPose.scale;
            if (characteristicRadius <= Mathf.Epsilon)
            {
                return -1.0f;
            }

            float penetrationScore = Mathf.Clamp01(-signedDistance / characteristicRadius);
            return penetrationScore * Mathf.Pow(1 - m_Size / m_MaxSize_CS, 2);
        }

        protected override Axis GetInferredManipulationAxis(
            Vector3 primaryHand, Vector3 secondaryHand, bool secondaryHandInside)
        {
            return Axis.Invalid;
        }

        protected override void RegisterHighlightForSpecificAxis(Axis highlightAxis)
        {
            throw new NotImplementedException();
        }

        public override Axis GetScaleAxis(
            Vector3 handA, Vector3 handB,
            out Vector3 axisVec, out float extent)
        {
            // Unexpected -- normally we're only called during a 2-handed manipulation
            Debug.Assert(m_LockedManipulationAxis != null);
            Axis axis = m_LockedManipulationAxis ?? Axis.Invalid;

            // Fill in axisVec, extent
            switch (axis)
            {
                case Axis.Invalid:
                    axisVec = default(Vector3);
                    extent = default(float);
                    break;
                default:
                    throw new NotImplementedException(axis.ToString());
            }

            return axis;
        }

    }
} // namespace TiltBrush
