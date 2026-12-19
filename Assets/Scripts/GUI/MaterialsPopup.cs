// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using com.google.apps.peltzer.client.model.export;
using TiltBrush.MeshEditing;
using UnityEngine;

namespace TiltBrush
{
    public sealed class MaterialsPopup : SlicedPopupWindow
    {
        [SerializeField] private ShapeParameterSlider[] m_ParameterSliders;
        [SerializeField] private GameObject[] m_ParameterToggles;
        [SerializeField] private TextMesh m_Title;
        private EditableModelMaterialData m_Settings;

        internal void Configure()
        {
            m_Settings = App.BrushColor.BlocksFinish is { } finish
                ? BlocksModelImporter.Settings(finish) : new EditableModelMaterialData();
            Refresh();
        }

        private void Change(PbrMaterialParameter parameter, float value)
        {
            parameter.Write(m_Settings, value);
            var paint = App.BrushColor;
            paint.SetBlocksPaint(BlocksMaterialChoice.Color, new PeltzerFinish(m_Settings.Unlit,
                m_Settings.Transparent, m_Settings.Metallic, m_Settings.Smoothness, m_Settings.Opacity));
        }

        private void Refresh()
        {
            var parameters = PbrMaterialParameter.For(m_Settings);
            const float pitch = .22f;
            float height = .34f + parameters.Count * pitch;
            FitWindow(height);
            m_Title.transform.localPosition = new Vector3(0, height * .5f - .14f, -.03f);
            for (int i = 0; i < m_ParameterSliders.Length; ++i)
            {
                bool show = i < parameters.Count;
                var row = m_ParameterToggles[i];
                row.SetActive(show && parameters[i].Boolean);
                if (!show) { m_ParameterSliders[i].gameObject.SetActive(false); continue; }
                var parameter = parameters[i];
                var control = parameter.Boolean ? row.transform : m_ParameterSliders[i].transform;
                var position = control.localPosition;
                position.y = height * .5f - .38f - i * pitch;
                control.localPosition = position;
                parameter.Bind(m_ParameterSliders[i], row.GetComponentInChildren<ShapeParameterToggle>(true),
                    m_Settings, value => Change(parameter, value), Refresh);
            }
        }
    }
}
