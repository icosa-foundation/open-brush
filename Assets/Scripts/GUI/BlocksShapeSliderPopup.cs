// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksShapeSliderPopup : PopUpWindow
    {
        [SerializeField] private AdvancedSlider m_SliderPrefab;
        [SerializeField] private TextMesh m_RowLabel;
        [SerializeField] private Transform m_PopupMesh;

        internal void Configure(BlocksTool.ShapeOptions shape, BlocksTool tool)
        {
            const float rowHeight = .55f;
            int count = shape.Parameters.Length;
            float height = rowHeight * count + .14f;
            // The standard popup mesh is 1.6 units high at unit scale.
            var scale = m_PopupMesh.localScale;
            scale.y = height / 1.6f;
            m_PopupMesh.localScale = scale;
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
