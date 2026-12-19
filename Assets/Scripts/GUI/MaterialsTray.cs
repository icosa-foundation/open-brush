// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using UnityEngine;
using Action = TiltBrush.MaterialActionButton.Action;

namespace TiltBrush
{
    public sealed class MaterialsTray : SlicedTray
    {
        [SerializeField] private MaterialSwatchButton[] m_Swatches;
        [SerializeField] private GameObject m_ColorPickerPrefab;
        [SerializeField] private MaterialsPopup m_SettingsPrefab;
        private BlocksShapeTray m_Shapes;
        private ShapesPanel m_ShapesPanel;
        private Color32 m_DisplayedColor;
        private BlocksMaterialChoice? m_DisplayedChoice;

        internal EditableModelWidget Target => m_ShapesPanel != null ? m_ShapesPanel.MaterialTarget : null;
        internal BlocksMaterialChoice Choice => Target != null ? BlocksMaterialChoice.Color : App.BrushColor.BlocksMaterial;
        internal Color CurrentColor => Target != null ? Target.m_Color : App.BrushColor.BlocksColor;

        internal bool IsOpen => m_AnimateIn;

        protected override void Awake()
        {
            base.Awake();
            m_ShapesPanel = GetComponentInParent<ShapesPanel>(true);
        }

        protected override void Start()
        {
            base.Start();
            m_Shapes = transform.parent.GetComponentInChildren<BlocksShapeTray>(true);
        }

        // Materials is opened explicitly, independent of the current tool.
        protected override void OnToolChanged() { }

        internal void Toggle()
        {
            if (!IsOpen) m_Shapes?.EnableTray(false);
            EnableTray(!IsOpen);
            if (!IsOpen) m_Shapes?.RefreshForTool();
        }

        internal EditableModelMaterialData GetSettings()
        {
            var target = Target;
            if (target != null) return target.GetMaterialSettings();
            return App.BrushColor.BlocksFinish is { } finish
                ? BlocksModelImporter.Settings(finish) : new EditableModelMaterialData();
        }

        internal void ChooseSwatch(Color32 color)
        {
            var target = Target;
            if (target == null) App.BrushColor.SetBlocksPaint(BlocksMaterialChoice.Color, color: color);
            else SketchMemoryScript.m_Instance.PerformAndRecordCommand(new RepaintShapeCommand(target, color));
        }

        internal void Choose(Action action, Transform button)
        {
            // Bind the entire gesture to the original target, even if it disappears.
            var target = Target;
            var paint = App.BrushColor;
            if (action == Action.Glass || action == Action.Gem)
            {
                if (target != null) return;
                var choice = action == Action.Glass ? BlocksMaterialChoice.Glass : BlocksMaterialChoice.Gem;
                paint.SetBlocksPaint(paint.BlocksMaterial == choice ? BlocksMaterialChoice.Color : choice);
                return;
            }

            var panel = m_Manager.GetPanelForPopUps();
            var prefab = action == Action.Color ? m_ColorPickerPrefab : m_SettingsPrefab.gameObject;
            var popup = panel.CreatePopUp(prefab, Vector3.zero, false, true);
            panel.PositionPopUp(button.position + button.forward * panel.PopUpOffset);
            if (action == Action.Settings)
            {
                popup.GetComponent<MaterialsPopup>().Configure(target, GetSettings());
                return;
            }
            var picker = popup.GetComponent<DraftColorPickerPopUpWindow>();
            if (target == null)
            {
                picker.BindColor(() => paint.BlocksColor,
                    value => paint.SetBlocksPaint(BlocksMaterialChoice.Color, paint.BlocksFinish, value),
                    applyImmediately: true);
                return;
            }

            object gesture = null;
            picker.BindColor(
                () => target != null && target.gameObject.activeInHierarchy ? target.m_Color : (Color?)null,
                color =>
                {
                    if (target == null || !target.gameObject.activeInHierarchy) return;
                    gesture ??= new object();
                    SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                        new RepaintShapeCommand(target, color, gesture: gesture));
                },
                applyImmediately: true, colorFinalized: () => gesture = null);
        }

        private void Update()
        {
            if (!IsOpen) return;
            var choice = Choice;
            Color32 color = CurrentColor;
            color.a = 255;
            if (m_DisplayedChoice == choice && m_DisplayedColor.Equals(color)) return;
            m_DisplayedColor = color;
            m_DisplayedChoice = choice;
            bool rgb = choice == BlocksMaterialChoice.Color;
            for (int i = 0; i < m_Swatches.Length; ++i)
            {
                var swatch = MaterialSwatchButton.Swatch(i);
                m_Swatches[i].SetSwatch(i, swatch, rgb && swatch.Equals(color));
            }
        }
    }
}
