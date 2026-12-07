// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0 (the "License");
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    public partial class ModelWidget
    {
        private VoxChunkRenderer m_VoxChunks;
        private bool m_VoxSnapGhostDirty;
        private readonly Dictionary<Material, Material> m_VoxKeywordMaterials = new();

        // UnityGLTF traverses the hierarchy and cannot see the immediate-mode floating preview.
        internal IDisposable CreateVoxExportGeometry()
        {
            if (m_ModelInstance == null || m_EditableVoxDocument?.FloatingSelection.HasValue != true)
                return null;
            return new VoxExportGeometry(m_ModelInstance, m_EditableVoxDocument,
                ModelCatalog.m_Instance.m_VoxLoaderStandardMaterial);
        }

        internal sealed class VoxExportGeometry : IDisposable
        {
            private readonly Transform m_LiveRoot;
            private readonly bool m_WasActive;
            private readonly string m_OriginalTag;
            private GameObject m_Root;
            private VoxMaterialSet m_Materials;
            private readonly List<Mesh> m_Meshes = new();

            internal VoxExportGeometry(Transform liveRoot, RuntimeVoxDocument source, Material defaultMaterial)
            {
                m_LiveRoot = liveRoot;
                m_WasActive = liveRoot.gameObject.activeSelf;
                m_OriginalTag = liveRoot.tag;
                try
                {
                    var document = source.CreateFinalizedCopy();
                    m_Materials = new VoxMaterialSet(document, defaultMaterial);
                    m_Root = new GameObject(liveRoot.name);
                    m_Root.transform.SetParent(liveRoot.parent, false);
                    m_Root.transform.localPosition = liveRoot.localPosition;
                    m_Root.transform.localRotation = liveRoot.localRotation;
                    m_Root.transform.localScale = liveRoot.localScale;
                    m_Root.layer = liveRoot.gameObject.layer;
                    m_Root.SetActive(m_WasActive);
                    var materials = m_Materials.Materials.ToArray();
                    foreach (var model in document.Models)
                    {
                        if (!model.IsVisible || model.Voxels.Count == 0) continue;
                        var mesh = new VoxMeshBuilder().GenerateOptimizedMesh(model, document.Palette,
                            m_Materials.PaletteSubmeshIndices, materials.Length, m_Materials.PaletteOccludesFaces);
                        m_Meshes.Add(mesh);
                        var child = new GameObject(model.Name);
                        child.transform.SetParent(m_Root.transform, false);
                        child.layer = m_Root.layer;
                        var pose = VoxMeshBuilder.GetModelTransform(model);
                        child.transform.localPosition = pose.translation;
                        child.transform.localRotation = pose.rotation;
                        child.AddComponent<MeshFilter>().sharedMesh = mesh;
                        child.AddComponent<MeshRenderer>().sharedMaterials = materials;
                    }
                    // Also exclude the live hierarchy when ExportDisabledGameObjects is enabled.
                    liveRoot.tag = "EditorOnly";
                    liveRoot.gameObject.SetActive(false);
                }
                catch
                {
                    Dispose();
                    throw;
                }
            }

            public void Dispose()
            {
                if (m_LiveRoot != null)
                {
                    m_LiveRoot.tag = m_OriginalTag;
                    m_LiveRoot.gameObject.SetActive(m_WasActive);
                }
                if (m_Root != null)
                {
                    m_Root.SetActive(false);
                    m_Root.transform.SetParent(null, false);
                    DestroyExportObject(m_Root);
                    m_Root = null;
                }
                foreach (var mesh in m_Meshes) DestroyExportObject(mesh);
                m_Meshes.Clear();
                if (m_Materials != null)
                    foreach (var material in m_Materials.OwnedMaterials) DestroyExportObject(material);
                m_Materials = null;
            }

            private static void DestroyExportObject(UnityEngine.Object value)
            {
                if (Application.isPlaying) UnityEngine.Object.Destroy(value);
                else UnityEngine.Object.DestroyImmediate(value);
            }
        }

        protected override void InitiateSnapping()
        {
            if (HasVoxRegionSelection) return;
            if (m_VoxSnapGhostDirty && m_ModelInstance != null)
            {
                // The ghost is a child of the model instance; detach it before
                // cloning so it cannot recursively clone its own old hierarchy.
                if (m_SnapGhost != null)
                {
                    m_SnapGhost.SetParent(null);
                    m_SnapGhost.gameObject.SetActive(false);
                    Destroy(m_SnapGhost.gameObject);
                }
                InitSnapGhost(m_ModelInstance, m_ModelInstance);
                m_VoxSnapGhostDirty = false;
            }
            base.InitiateSnapping();
        }

        protected override void CloneInitialMaterials(GrabWidget other)
        {
            var previous = m_InitialMaterials;
            if (!IsVoxModel())
            {
                base.CloneInitialMaterials(other);
                // Break Apart can revisit a renderer after its materials have been instanced.
                if (previous != null)
                {
                    foreach (var renderer in m_WidgetRenderers)
                    {
                        if (previous.TryGetValue(renderer, out var original))
                            m_InitialMaterials[renderer] = original;
                    }
                }
                return;
            }
            m_WidgetRenderers = GetComponentsInChildren<Renderer>(true);
            m_InitialMaterials = new Dictionary<Renderer, Material[]>();
            m_NewMaterials = new Dictionary<Renderer, Material[]>();
            for (int i = 0; i < m_WidgetRenderers.Length; ++i)
            {
                var renderer = m_WidgetRenderers[i];
                bool chunk = m_VoxChunks != null && renderer.GetComponent<VoxChunkTag>() != null &&
                    renderer.transform.IsChildOf(m_ModelInstance) && (m_SnapGhost == null || !renderer.transform.IsChildOf(m_SnapGhost));
                var materials = chunk ? m_VoxChunks.Materials :
                    previous != null && previous.TryGetValue(renderer, out var original) ? original : renderer.sharedMaterials;
                m_InitialMaterials[renderer] = materials;
                if (chunk)
                {
                    m_NewMaterials[renderer] = materials;
                    renderer.sharedMaterials = materials;
                    continue;
                }
                var instances = new Material[materials.Length];
                for (int j = 0; j < materials.Length; ++j)
                {
                    if (materials[j] == null) continue;
                    if (!m_VoxKeywordMaterials.TryGetValue(materials[j], out var instance))
                    {
                        instance = new Material(materials[j]);
                        m_VoxKeywordMaterials.Add(materials[j], instance);
                    }
                    instances[j] = instance;
                }
                m_NewMaterials[renderer] = instances;
                renderer.sharedMaterials = instances;
            }
        }

        private void RegisterVoxChunkMaterials()
        {
            m_InitialMaterials ??= new Dictionary<Renderer, Material[]>();
            m_NewMaterials ??= new Dictionary<Renderer, Material[]>();
            var chunks = new HashSet<Renderer>(m_VoxChunks.Renderers);
            foreach (var renderer in chunks)
            {
                m_InitialMaterials[renderer] = m_VoxChunks.Materials;
                m_NewMaterials[renderer] = m_VoxChunks.Materials;
            }
            foreach (var renderer in m_InitialMaterials.Keys.Where(renderer => renderer == null).ToArray())
            {
                m_InitialMaterials.Remove(renderer);
                m_NewMaterials.Remove(renderer);
            }
            m_WidgetRenderers = GetComponentsInChildren<Renderer>(true);
            foreach (var renderer in m_WidgetRenderers)
                if (!m_NewMaterials.ContainsKey(renderer))
                {
                    m_InitialMaterials[renderer] = renderer.sharedMaterials;
                    m_NewMaterials[renderer] = renderer.sharedMaterials;
                }
        }

        private void ReleaseVoxChunks()
        {
            if (m_VoxChunks == null && m_VoxKeywordMaterials.Count == 0) return;
            if (m_InitialMaterials != null)
                foreach (var pair in m_InitialMaterials)
                    if (pair.Key != null) pair.Key.sharedMaterials = pair.Value;
            m_VoxChunks?.Dispose();
            m_VoxChunks = null;
            m_VoxSnapGhostDirty = false;
            foreach (var material in m_VoxKeywordMaterials.Values) DestroyOwnedVoxMaterial(material);
            m_VoxKeywordMaterials.Clear();
            m_InitialMaterials = m_NewMaterials = null;
            m_WidgetRenderers = null;
        }
    }
}
