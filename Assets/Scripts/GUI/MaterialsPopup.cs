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
        private EditableModelWidget m_Target;
        private EditableModelMaterialData m_AppliedMaterial;
        private object m_Gesture;

        internal void Configure(EditableModelWidget target, EditableModelMaterialData settings)
        {
            m_Target = target;
            m_AppliedMaterial = target?.MaterialSettings;
            m_Settings = settings;
            Refresh();
        }

        protected override void UpdateVisuals()
        {
            base.UpdateVisuals();
            // Undo, redo and edits to linked shapes replace the widget's material instance.
            if (m_Target != null && m_Target.gameObject.activeInHierarchy &&
                m_Target.MaterialSettings != m_AppliedMaterial)
            {
                Configure(m_Target, m_Target.GetMaterialSettings());
            }
        }

        private void Change(PbrMaterialParameter parameter, float value)
        {
            if (Mathf.Approximately(parameter.Read(m_Settings), value)) return;
            parameter.Write(m_Settings, value);
            // A destroyed Unity object compares equal to null, but must never redirect edits to paint.
            if (!ReferenceEquals(m_Target, null))
            {
                if (m_Target == null || !m_Target.gameObject.activeInHierarchy) return;
                m_Gesture ??= new object();
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new ModifyShapeMaterialCommand(m_Target, m_Settings, m_Gesture));
                m_AppliedMaterial = m_Target.MaterialSettings;
                return;
            }
            var paint = App.BrushColor;
            paint.SetBlocksPaint(BlocksMaterialChoice.Color, new PeltzerFinish(m_Settings.Unlit,
                m_Settings.Transparent, m_Settings.Metallic, m_Settings.Smoothness, m_Settings.Opacity));
        }

        private void Refresh()
        {
            m_Gesture = null;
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
