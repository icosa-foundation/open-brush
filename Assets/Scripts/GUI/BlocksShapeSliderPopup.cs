// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksShapeSliderPopup : PopUpWindow
    {
        [SerializeField] private AdvancedSlider m_SliderPrefab;
        [SerializeField] private TextMesh m_RowLabel;
        [SerializeField] private MeshFilter m_BorderTop;
        [SerializeField] private MeshFilter m_BorderMiddle;
        [SerializeField] private MeshFilter m_BorderBottom;
        [SerializeField] private MeshFilter m_Backplate;
        private Mesh m_BackplateInstance;

        private void FitBorder(float height)
        {
            // PanelBorder_Stretchable shares an origin across all three meshes.
            // Move the caps intact and match the straight sides to their inner edges.
            var top = m_BorderTop.sharedMesh.bounds;
            var bottom = m_BorderBottom.sharedMesh.bounds;
            var middle = m_BorderMiddle.sharedMesh.bounds;
            float scale = m_BorderTop.transform.localScale.y;
            float topOffset = height * .5f - top.max.y * scale;
            float bottomOffset = -height * .5f - bottom.min.y * scale;
            float upper = topOffset + top.min.y * scale;
            float lower = bottomOffset + bottom.max.y * scale;
            float stretch = (upper - lower) / middle.size.y;

            var origin = m_BorderMiddle.transform.localPosition;
            origin.y = 0;
            m_BorderTop.transform.localPosition = origin + Vector3.up * topOffset;
            m_BorderBottom.transform.localPosition = origin + Vector3.up * bottomOffset;
            m_BorderMiddle.transform.localScale = new Vector3(scale, stretch, scale);
            m_BorderMiddle.transform.localPosition = origin + Vector3.up * (lower - middle.min.y * stretch);
        }

        private void FitBackplate(float width, float height)
        {
            // The standard popup backing lies in XZ. Its vertices form two rounded
            // ends connected by straight edges. Translate each end without resizing it.
            if (m_BackplateInstance == null) m_BackplateInstance = m_Backplate.mesh;
            var bounds = m_BackplateInstance.bounds;
            float scale = m_Backplate.transform.localScale.x;
            float inset = width - bounds.size.x * scale;
            float offset = ((height - inset) / scale - bounds.size.z) * .5f;
            var vertices = m_BackplateInstance.vertices;
            for (int i = 0; i < vertices.Length; ++i)
            {
                vertices[i].z += Mathf.Sign(vertices[i].z - bounds.center.z) * offset;
            }
            m_BackplateInstance.vertices = vertices;
            m_BackplateInstance.RecalculateBounds();
        }

        private void OnDestroy()
        {
            if (m_BackplateInstance != null) Destroy(m_BackplateInstance);
        }

        internal void Configure(BlocksTool.ShapeOptions shape, BlocksTool tool)
        {
            const float rowHeight = .55f;
            int count = shape.Parameters.Length;
            // Leave room for both fixed-height border caps even on a single row.
            float height = Mathf.Max(1f, rowHeight * count + .14f);
            FitBorder(height);
            FitBackplate(m_WindowCollider.size.x, height);
            var size = m_WindowCollider.size;
            size.y = height;
            m_WindowCollider.size = size;
            // Preserve the standard popup's extra reticle travel beyond its edges.
            m_ReticleBounds.x = size.x + .9f;
            m_ReticleBounds.y = size.y + .9f;

            for (int i = 0; i < count; i++)
            {
                int index = i;
                var parameter = shape.Parameters[i];
                float y = ((count - 1) * .5f - i) * rowHeight;
                var label = i == 0 ? m_RowLabel : Instantiate(m_RowLabel, transform);
                label.text = parameter.Label;
                label.transform.localPosition = new Vector3(0, y + .15f, -.03f);

                var slider = Instantiate(m_SliderPrefab, transform);
                slider.transform.localPosition = new Vector3(0, y - .08f, -.04f);
                slider.SliderType = parameter.Decimals == 0 ? SliderTypes.Int : SliderTypes.Float;
                slider.m_DisplayDecimalPlaces = parameter.Decimals;
                slider.SetMin(parameter.Min);
                slider.SetMax(parameter.Max);
                slider.SetDescriptionText(parameter.Label);
                slider.SetInitialValueAndUpdate(parameter.Value);
                slider.onUpdateValue.AddListener(input => tool.SelectShape(shape.Preset, input.z, index));
            }
        }
    }
}
