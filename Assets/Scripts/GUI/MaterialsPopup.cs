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
        private BlocksPalette m_Palette;
        private PeltzerMaterial m_AppliedEntry;

        internal void Configure(EditableModelWidget target, EditableModelMaterialData settings)
        {
            m_Target = target;
            m_Palette = target == null ? BlocksPalette.Active : null;
            m_AppliedEntry = m_Palette?.Selected;
            m_AppliedMaterial = target?.MaterialSettings;
            m_Settings = settings;
            Refresh();
        }

        protected override void UpdateVisuals()
        {
            base.UpdateVisuals();
            if (m_Palette != null && m_Palette == BlocksPalette.Active && m_Palette.Selected != m_AppliedEntry)
            {
                m_AppliedEntry = m_Palette.Selected;
                m_Settings = m_AppliedEntry?.finish is { } finish
                    ? BlocksModelImporter.Settings(finish) : new EditableModelMaterialData();
                Refresh();
            }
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
            if (m_Palette != BlocksPalette.Active) return;
            m_Palette.Edit(App.BrushColor.BlocksColor, new PeltzerFinish(m_Settings.Unlit,
                m_Settings.Transparent, m_Settings.Metallic, m_Settings.Smoothness, m_Settings.Opacity, m_Settings.TwoSided),
                m_Gesture ??= new object());
            m_AppliedEntry = m_Palette.Selected;
        }

        private void Refresh()
        {
            m_Gesture = null;
            var parameters = PbrMaterialParameter.For(m_Settings);
            const float pitch = .22f;
            float height = .34f + parameters.Count * pitch;
            FitWindow(height);
            m_Title.transform.localPosition = new Vector3(0, height * .5f - .14f, -.03f);
            // Sliders and checkboxes come from separate pools in the prefab.
            int sliders = 0, toggles = 0;
            for (int i = 0; i < parameters.Count; ++i)
            {
                var parameter = parameters[i];
                var slider = parameter.Boolean ? null : m_ParameterSliders[sliders++];
                var row = parameter.Boolean ? m_ParameterToggles[toggles++] : slider.gameObject;
                row.SetActive(true);
                var position = row.transform.localPosition;
                position.y = height * .5f - .38f - i * pitch;
                row.transform.localPosition = position;
                var toggle = parameter.Boolean ? row.GetComponentInChildren<ShapeParameterToggle>(true) : null;
                parameter.Bind(slider, toggle, m_Settings, value => Change(parameter, value), Refresh);
            }
            for (; sliders < m_ParameterSliders.Length; ++sliders) m_ParameterSliders[sliders].gameObject.SetActive(false);
            for (; toggles < m_ParameterToggles.Length; ++toggles) m_ParameterToggles[toggles].SetActive(false);
        }
    }
}
