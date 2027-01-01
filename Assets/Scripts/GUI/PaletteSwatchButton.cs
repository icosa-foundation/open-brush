// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0 (the "License");
using UnityEngine;

namespace TiltBrush
{
    public abstract class PaletteSwatchButton : BaseButton
    {
        protected int m_Index;
        private Material m_Material;
        private Color m_SwatchColor = Color.white;
        private Color m_InteractionColor = Color.white;
        [SerializeField] private Texture2D m_SelectedTexture;
        // Some palette textures place the checkmark in a corner of the transparent quad.
        [SerializeField] private Vector2 m_SelectedOverlayOffset;
        private GameObject m_SelectedOverlay;
        private Material m_SelectedMaterial;

        protected override void Awake()
        {
            base.Awake();
            if (!m_AtlasTexture) m_Material = m_ButtonRenderer.material;
        }

        internal void SetSwatch(int index, Color32 color, bool selected)
        {
            m_Index = index;
            m_SwatchColor = color;
            SetMaterialColor(m_InteractionColor);
            m_ToggleActive = selected;
            // The standard button shader inverts an activated icon. Keep the palette
            // colour intact and indicate selection with the existing overlay instead.
            SetButtonActivated(false);
            if (selected && m_SelectedOverlay == null && m_SelectedTexture != null)
            {
                m_SelectedOverlay = new GameObject("Selected palette slot");
                m_SelectedOverlay.layer = gameObject.layer;
                m_SelectedOverlay.transform.SetParent(transform, false);
                m_SelectedOverlay.transform.localPosition =
                    new Vector3(m_SelectedOverlayOffset.x, m_SelectedOverlayOffset.y, -.01f);
                m_SelectedOverlay.AddComponent<MeshFilter>().sharedMesh = GetComponent<MeshFilter>().sharedMesh;
                // The button shader is opaque; its transparent pixels would cover
                // the selected colour. Use the existing palette cutout shader.
                m_SelectedMaterial = new Material(Shader.Find("Custom/TextureNoFogCutoutTint"));
                m_SelectedMaterial.SetColor("_Tint", Color.white);
                m_SelectedMaterial.SetColor("_Color", Color.white);
                m_SelectedMaterial.SetTexture("_MainTex", m_SelectedTexture);
                m_SelectedOverlay.AddComponent<MeshRenderer>().sharedMaterial = m_SelectedMaterial;
            }
            if (m_SelectedOverlay != null) m_SelectedOverlay.SetActive(selected);
            SetDescriptionText($"Palette color {index} — #{color.r:X2}{color.g:X2}{color.b:X2}");
        }

        protected override void SetMaterialColor(Color color)
        {
            m_InteractionColor = color;
            base.SetMaterialColor(color * m_SwatchColor);
        }

        protected override void OnDestroy()
        {
            base.OnDestroy();
            if (m_Material != null) Destroy(m_Material);
            if (m_SelectedMaterial != null) Destroy(m_SelectedMaterial);
        }
    }
}
