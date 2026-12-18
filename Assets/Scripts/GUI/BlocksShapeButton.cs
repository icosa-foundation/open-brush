// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using TiltBrush.MeshEditing;
using UnityEngine;

namespace TiltBrush
{
    public sealed class BlocksShapeButton : LongPressButton
    {
        [SerializeField] private int m_Preset;
        [SerializeField] private Transform m_OptionsPopup;
        private BlocksTool m_Tool;
        private BlocksTool.ShapeOptions m_Options;
        private float m_DescribedValue = float.NaN;

        protected override void Start()
        {
            base.Start();
            m_Tool = (BlocksTool)SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.BlocksTool);
            m_Options = m_Tool.OptionsFor(m_Preset);
            m_Tool.ShapeChanged += RefreshSelection;
            RefreshSelection();
        }

        protected override void OnDestroy()
        {
            if (m_Tool != null) m_Tool.ShapeChanged -= RefreshSelection;
            base.OnDestroy();
        }

        private void RefreshSelection()
        {
            SetButtonSelected(m_Tool.ShapePreset == m_Preset);
            if (m_DescribedValue == m_Options.Value) return;
            m_DescribedValue = m_Options.Value;
            SetExtraDescriptionText($"{m_Options.Description} (hold to change)");
        }

        protected override void OnLongPress()
        {
            var panel = m_Manager.GetPanelForPopUps();
            if (panel == null) return;
            panel.CreatePopUp(m_OptionsPopup.gameObject, Vector3.zero, false, true);
            panel.PositionPopUp(transform.position + transform.forward * panel.PopUpOffset);
            ResetState();
            if (panel.PanelPopUp is StringItemPickerPopup popup)
            {
                popup.Configure(ProceduralShapes.SolidNames, (int)m_Options.Value, OnOptionSelected);
                return;
            }

            var window = panel.PanelPopUp;
            window.GetComponentInChildren<TextMesh>().text = m_Options.Label;
            var slider = window.GetComponentInChildren<AdvancedSlider>();
            slider.SliderType = m_Options.Decimals == 0 ? SliderTypes.Int : SliderTypes.Float;
            slider.m_DisplayDecimalPlaces = m_Options.Decimals;
            slider.SetMin(m_Options.Min);
            slider.SetMax(m_Options.Max);
            slider.SetDescriptionText(m_Options.Label);
            slider.SetInitialValueAndUpdate(m_Options.Value);
            slider.onUpdateValue.AddListener(input => m_Tool.SelectShape(m_Preset, input.z));
        }

        private void OnOptionSelected(int index)
        {
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            m_Tool.SelectShape(m_Preset, index);
        }

        protected override void OnButtonPressed()
        {
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            m_Tool.SelectShape(m_Preset);
        }
    }
}
