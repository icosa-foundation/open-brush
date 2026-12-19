// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using com.google.apps.peltzer.client.model.export;
using TiltBrush.MeshEditing;
using TMPro;
using UnityEngine;

namespace TiltBrush
{
    public class MaterialsPanel : BasePanel
    {
        [SerializeField] private MaterialSwatchButton[] m_Swatches;
        [SerializeField] private TextActionButton m_Glass;
        [SerializeField] private TextActionButton m_Gem;
        [SerializeField] private TextActionButton m_ColorButton;
        [SerializeField] private GameObject m_ColorPickerPrefab;
        [SerializeField] private ShapeParameterSlider[] m_ParameterSliders;
        [SerializeField] private GameObject[] m_ParameterToggles;
        [SerializeField] private TextMeshPro m_StatusLabel;
        [SerializeField] private MeshRenderer m_Sample;
        private Material m_SampleMaterial;
        private int m_Revision = -1;
        private EditableModelMaterialData m_Settings;

        public override void InitPanel()
        {
            base.InitPanel();
            Refresh();
        }

        private void Update()
        {
            BaseUpdate();
            if (App.BrushColor.BlocksPaintRevision != m_Revision) Refresh();
        }

        public void Glass() => Choose(BlocksMaterialChoice.Glass);
        public void Gem() => Choose(BlocksMaterialChoice.Gem);

        private void Choose(BlocksMaterialChoice choice)
        {
            var paint = App.BrushColor;
            paint.SetBlocksPaint(paint.BlocksMaterial == choice ? BlocksMaterialChoice.Color : choice);
        }

        public void OpenColorPicker()
        {
            var paint = App.BrushColor;
            var popup = CreatePopUp(m_ColorPickerPrefab, Vector3.zero, false, true);
            popup.GetComponent<DraftColorPickerPopUpWindow>().BindColor(
                () => paint.BlocksColor,
                value => paint.SetBlocksPaint(BlocksMaterialChoice.Color, paint.BlocksFinish, value),
                applyImmediately: true, colorFinalized: Refresh);
        }

        private void Change(PbrMaterialParameter parameter, float value)
        {
            parameter.Write(m_Settings, value);
            var paint = App.BrushColor;
            paint.SetBlocksPaint(BlocksMaterialChoice.Color, new PeltzerFinish(m_Settings.Unlit,
                m_Settings.Transparent, m_Settings.Metallic, m_Settings.Smoothness, m_Settings.Opacity));
            // A slider owns its grab until release. Rebinding mid-drag resets its value.
            m_Revision = paint.BlocksPaintRevision;
            UpdateSample();
        }

        private void Refresh()
        {
            var paint = App.BrushColor;
            m_Revision = paint.BlocksPaintRevision;
            var choice = paint.BlocksMaterial;
            bool rgb = choice == BlocksMaterialChoice.Color;
            Color32 color = paint.BlocksColor;
            color.a = 255;
            for (int i = 0; i < m_Swatches.Length; ++i)
            {
                var swatch = MaterialSwatchButton.Swatch(i);
                m_Swatches[i].SetSwatch(i, swatch, rgb && swatch.Equals(color));
            }
            m_ColorButton.SetButtonSelected(rgb);
            m_Glass.SetButtonSelected(choice == BlocksMaterialChoice.Glass);
            m_Gem.SetButtonSelected(choice == BlocksMaterialChoice.Gem);
            m_StatusLabel.text = rgb ? $"#{color.r:X2}{color.g:X2}{color.b:X2}" : choice.ToString();
            m_Settings = paint.BlocksFinish is { } f ? BlocksModelImporter.Settings(f) : new EditableModelMaterialData();
            var parameters = PbrMaterialParameter.For(m_Settings);
            for (int i = 0; i < m_ParameterSliders.Length; ++i)
            {
                bool show = rgb && i < parameters.Count;
                var row = m_ParameterToggles[i];
                row.SetActive(show && parameters[i].Boolean);
                if (!show) { m_ParameterSliders[i].gameObject.SetActive(false); continue; }
                var parameter = parameters[i];
                parameter.Bind(m_ParameterSliders[i], row.GetComponentInChildren<ShapeParameterToggle>(true),
                    m_Settings, value => Change(parameter, value), Refresh);
            }
            UpdateSample();
        }

        private void UpdateSample()
        {
            var paint = App.BrushColor;
            if (paint.BlocksMaterial != BlocksMaterialChoice.Color)
            {
                m_Sample.sharedMaterial = BlocksModelImporter.SlotMaterial((int)paint.BlocksMaterial);
                return;
            }
            if (m_SampleMaterial == null)
                m_SampleMaterial = EditableModelMaterialRenderer.Create(m_Settings, paint.BlocksColor);
            else EditableModelMaterialRenderer.Apply(m_SampleMaterial, m_Settings, paint.BlocksColor);
            m_Sample.sharedMaterial = m_SampleMaterial;
        }

        protected override void OnDisablePanel()
        {
            if (m_SampleMaterial != null) Destroy(m_SampleMaterial);
            m_Revision = -1;
            base.OnDisablePanel();
        }
    }
}
