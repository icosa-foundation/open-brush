// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0. See LICENSE for details.

using System;
using System.Collections.Generic;
using TiltBrush.DocumentImport;
using TiltBrush.MeshEditing;
using TMPro;
using UnityEngine;

namespace TiltBrush
{
    public class ShapesPanel : BasePanel
    {
        [SerializeField] private TextMeshPro m_TargetLabel;
        [SerializeField] private TextMeshPro m_PageLabel;
        [SerializeField] private TextMeshPro m_StatusLabel;
        [SerializeField] private ShapeParameterSlider[] m_ParameterSliders;
        [SerializeField] private GameObject[] m_ParameterToggles;
        [SerializeField] private OpenListPickerPopupButton m_SolidPicker;
        [SerializeField] private ActionButton[] m_PresetButtons;
        [SerializeField] private BaseButton m_PreviousPage;
        [SerializeField] private BaseButton m_NextPage;
        [SerializeField] private TextActionButton m_ShapeTab;
        [SerializeField] private TextActionButton m_MaterialTabButton;
        [SerializeField] private TextActionButton m_ColorButton;
        [SerializeField] private GameObject m_ColorPickerPrefab;

        private EditableModelWidget m_Target;
        private GeometryRecipeData m_DisplayedRecipe;
        private List<ProceduralShapes.Parameter> m_Parameters = new List<ProceduralShapes.Parameter>();
        private ProceduralShapes.Parameter m_SolidParameter;
        private int m_Page;
        private object m_Gesture;
        private bool m_MaterialTab;
        private EditableModelMaterialData m_DisplayedMaterial;
        private Color m_DisplayedColor;
        private List<PbrMaterialParameter> m_MaterialParameters = new List<PbrMaterialParameter>();
        public bool EllipseEnabled => m_Target != null && m_Target.EllipseEnabled;

        public override void InitPanel()
        {
            base.InitPanel();
            Refresh();
        }

        private void Update()
        {
            BaseUpdate();
            if (m_ParameterSliders == null || m_Gesture != null || PanelPopUp != null) { return; }
            var last = EditableModelWidget.LastActivated;
            if (last != null && last.gameObject.activeInHierarchy && last != m_Target)
            {
                m_Target = last;
                m_Page = 0;
                Refresh();
            }
            else if ((m_Target != null && !m_Target.gameObject.activeInHierarchy) ||
                (m_Target == null && m_DisplayedRecipe != null))
            {
                m_Target = null;
                Refresh();
            }
            else if (m_Target != null && (m_Target.m_PolyRecipe != m_DisplayedRecipe ||
                m_Target.MaterialSettings != m_DisplayedMaterial || m_Target.m_Color != m_DisplayedColor))
            {
                Refresh();
            }
        }

        // Preset buttons and their Inspector events are authored in ShapesPanel.prefab.
        public void CreateShape(int preset)
        {
            if (!ProceduralShapes.IsPresetVisible(preset)) { return; }
            CreateShape(preset, m_PresetButtons[preset].transform);
        }

        public void CreateShape(int preset, Transform button)
        {
            if (!ProceduralShapes.IsPresetVisible(preset)) { return; }
            FinishChange();
            if (SketchSurfacePanel.m_Instance.ActiveTool is BlocksTool blocks &&
                blocks.Mode == BlocksTool.EditMode.Boolean)
            {
                blocks.SetBooleanShape(preset);
                return;
            }
            try
            {
                var recipe = ProceduralShapes.CreateRecipe(preset);
                var spawn = Coords.AsGlobal[button] * TrTransform.R(Quaternion.AngleAxis(180, Vector3.up));
                // Match model-library placement, with a 30 cm initial working size.
                spawn.scale = App.Scene.Pose.scale;
                var widget = EditableModelManager.GetOrCreate().GeneratePolyMesh(
                    EditableModelManager.Evaluate(recipe), recipe, spawn, Quaternion.identity,
                    forceTransform: false, snapGrid: SelectionManager.m_Instance.SnappingGridSize,
                    snapAngle: SelectionManager.m_Instance.SnappingAngle,
                    color: PointerManager.m_Instance.MainPointer.GetCurrentColor());
                widget.Activate(true);
                m_Target = widget;
                m_Page = 0;
                WidgetManager.m_Instance.WidgetsDormant = false;
                SketchControlsScript.m_Instance.EatGazeObjectInput();
                SelectionManager.m_Instance.RemoveFromSelection(false);
                Refresh();
            }
            catch (Exception e) { ShowError(e); }
        }

        public void ChangePage(int direction)
        {
            FinishChange();
            int count = m_MaterialTab ? m_MaterialParameters.Count : m_Parameters.Count;
            int pages = Mathf.Max(1, Mathf.CeilToInt((float)count / m_ParameterSliders.Length));
            m_Page = Mathf.Clamp(m_Page + direction, 0, pages - 1);
            Refresh();
        }

        public void ShowMaterial(bool material)
        {
            FinishChange();
            m_MaterialTab = material;
            m_Page = 0;
            Refresh();
        }

        public void OpenColorPicker()
        {
            if (m_Target == null || !m_Target.gameObject.activeInHierarchy) return;
            FinishChange();
            var popup = CreatePopUp(m_ColorPickerPrefab, Vector3.zero, false, true);
            var target = m_Target;
            object gesture = null;
            popup.GetComponent<DraftColorPickerPopUpWindow>().BindColor(
                () => target != null && target.gameObject.activeInHierarchy ? target.m_Color : (Color?)null,
                color =>
                {
                    if (gesture == null) gesture = new object();
                    SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                        new RepaintShapeCommand(target, color, gesture: gesture));
                },
                applyImmediately: true, colorFinalized: () => gesture = null);
        }

        public void ChangeMaterialParameter(PbrMaterialParameter parameter, float value)
        {
            if (m_Target == null || !m_Target.gameObject.activeInHierarchy) return;
            var material = m_Target.GetMaterialSettings();
            if (Mathf.Approximately(parameter.Read(material), value)) return;
            parameter.Write(material, value);
            if (m_Gesture == null) m_Gesture = new object();
            try
            {
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new ModifyShapeMaterialCommand(m_Target, material, m_Gesture));
                m_DisplayedMaterial = m_Target.MaterialSettings;
                m_DisplayedColor = m_Target.m_Color;
                m_StatusLabel.text = "";
            }
            catch (Exception e) { ShowError(e); }
        }

        public void SelectSolid(OpenListPickerPopupButton button)
        {
            if (m_SolidParameter == null) { return; }
            ChangeParameter(m_SolidParameter, button.ItemIndex);
            FinishChange();
        }

        public void ChangeParameter(ProceduralShapes.Parameter parameter, float value)
        {
            if (m_Target == null || !m_Target.gameObject.activeInHierarchy) { return; }
            float current = parameter.Ellipse ? (EllipseEnabled ? 1f : 0f) : parameter.Read(m_Target.m_PolyRecipe);
            if (Mathf.Approximately(current, value)) { return; }
            if (parameter.Ellipse)
            {
                m_Target.EllipseEnabled = value >= .5f;
                if (value >= .5f || !ProceduralShapes.IsElliptical(m_Target.m_PolyRecipe))
                {
                    Refresh();
                    return;
                }
            }
            if (m_Gesture == null) { m_Gesture = new object(); }
            try
            {
                var recipe = ProceduralShapes.WithValue(m_Target.m_PolyRecipe, parameter, value);
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ModifyShapeCommand(m_Target, recipe, ShapeEditScope.Instance, m_Gesture));
                m_DisplayedRecipe = recipe;
                m_StatusLabel.text = "";
            }
            catch (Exception e) { ShowError(e); }
        }

        public void FinishChange()
        {
            if (m_Gesture == null) { return; }
            m_Gesture = null;
            if (m_ParameterSliders != null) { Refresh(); }
        }

        protected override void OnDisablePanel()
        {
            FinishChange();
            base.OnDisablePanel();
        }

        private void Refresh()
        {
            m_DisplayedRecipe = m_Target != null ? m_Target.m_PolyRecipe : null;
            m_DisplayedMaterial = m_Target != null ? m_Target.MaterialSettings : null;
            m_DisplayedColor = m_Target != null ? m_Target.m_Color : Color.white;
            var material = m_Target != null ? m_Target.GetMaterialSettings() : null;
            m_MaterialParameters = material != null ? PbrMaterialParameter.For(material) : new List<PbrMaterialParameter>();
            m_Parameters = m_DisplayedRecipe != null
                ? ProceduralShapes.GetParameters(m_DisplayedRecipe, EllipseEnabled) : new List<ProceduralShapes.Parameter>();
            int count = m_MaterialTab ? m_MaterialParameters.Count : m_Parameters.Count;
            int pages = Mathf.Max(1, Mathf.CeilToInt((float)count / m_ParameterSliders.Length));
            m_Page = Mathf.Clamp(m_Page, 0, pages - 1);
            m_TargetLabel.text = m_Target != null ? $"Editing: {ProceduralShapes.DisplayName(m_DisplayedRecipe)}" : "Create a shape or point at one";
            m_PageLabel.text = count > 0 ? $"{m_Page + 1} / {pages}" : "";
            m_StatusLabel.text = "";
            bool showPagination = pages > 1;
            m_PageLabel.gameObject.SetActive(showPagination);
            m_PreviousPage.gameObject.SetActive(showPagination);
            m_NextPage.gameObject.SetActive(showPagination);
            m_PreviousPage.SetButtonAvailable(count > 0 && m_Page > 0);
            m_NextPage.SetButtonAvailable(m_Page + 1 < pages);
            m_ShapeTab.SetButtonSelected(!m_MaterialTab);
            m_MaterialTabButton.SetButtonSelected(m_MaterialTab);
            m_ColorButton.SetButtonAvailable(m_Target != null);
            m_SolidParameter = null;
            for (int i = 0; i < m_ParameterSliders.Length; ++i)
            {
                int index = m_Page * m_ParameterSliders.Length + i;
                bool visible = index < count;
                bool boolean = visible && (m_MaterialTab ? m_MaterialParameters[index].Boolean : m_Parameters[index].Boolean);
                bool solid = visible && !m_MaterialTab && m_Parameters[index].Name == "solid";
                m_ParameterSliders[i].gameObject.SetActive(visible && !boolean && !solid);
                m_ParameterToggles[i].SetActive(boolean);
                var toggle = m_ParameterToggles[i].GetComponentInChildren<ShapeParameterToggle>(true);
                if (m_MaterialTab && visible)
                {
                    var parameter = m_MaterialParameters[index];
                    parameter.Bind(m_ParameterSliders[i], toggle, material,
                        value => ChangeMaterialParameter(parameter, value), FinishChange);
                }
                else if (boolean) { toggle.Configure(this, m_Parameters[index], m_DisplayedRecipe); }
                else if (solid) { m_SolidParameter = m_Parameters[index]; }
                else if (visible) { m_ParameterSliders[i].Configure(this, m_Parameters[index], m_DisplayedRecipe); }
            }
            m_SolidPicker.gameObject.SetActive(m_SolidParameter != null);
            if (m_SolidParameter != null)
            {
                m_SolidPicker.m_Items = new List<string>(m_SolidParameter.Choices);
                int index = (int)m_SolidParameter.Read(m_DisplayedRecipe);
                m_SolidPicker.ItemIndex = index;
                m_SolidPicker.ButtonLabel = index >= 0 ? m_SolidPicker.m_Items[index] : "Choose solid";
            }
        }

        private void ShowError(Exception e)
        {
            m_StatusLabel.text = "Could not apply shape settings";
            Debug.LogWarning($"[OB_SHAPES] {e.Message}");
        }
    }
}
