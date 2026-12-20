// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using com.google.apps.peltzer.client.model.export;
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
        private BlocksPalette m_Palette;
        private PeltzerMaterial m_DisplayedSelection;
        private EditableModelWidget m_DisplayedTarget;
        private int m_Revision = -1;
        private int m_Page;
        internal bool HasPrevious => m_Page > 0;
        internal bool HasNext => m_Palette != null && (m_Page + 1) * m_Swatches.Length < m_Palette.Swatches.Count;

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

        internal void ChooseSwatch(int index)
        {
            var palette = BlocksPalette.Active;
            if (palette != m_Palette || (uint)index >= palette.Swatches.Count) return;
            var entry = palette.Swatches[index];
            var target = Target;
            if (target == null) palette.Select(entry);
            else
            {
                // Procedural shapes receive a copy. They do not belong to the Blocks model.
                var settings = entry.finish is { } finish ? BlocksModelImporter.Settings(finish)
                    : new EditableModelMaterialData();
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new ModifyShapeMaterialCommand(target, settings, null, BlocksPalette.ColorOf(entry)));
            }
        }

        internal void Choose(Action action, Transform button)
        {
            // Bind the entire gesture to the original target, even if it disappears.
            var target = Target;
            var paint = App.BrushColor;
            var palette = BlocksPalette.Active;
            if (action == Action.Previous || action == Action.Next)
            {
                m_Page += action == Action.Next ? 1 : -1;
                m_Revision = -1;
                return;
            }
            if (action == Action.Duplicate)
            {
                if (target == null && palette.Choice == BlocksMaterialChoice.Color)
                    palette.Edit(paint.BlocksColor, paint.BlocksFinish, null, duplicate: true);
                return;
            }
            if (action == Action.Glass || action == Action.Gem)
            {
                if (target != null) return;
                var choice = action == Action.Glass ? BlocksMaterialChoice.Glass : BlocksMaterialChoice.Gem;
                palette.Toggle(choice);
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
            object gesture = null;
            if (target == null)
            {
                picker.BindColor(() => palette == BlocksPalette.Active ? paint.BlocksColor : (Color?)null,
                    value => palette.Edit(value, paint.BlocksFinish, gesture ??= new object()),
                    applyImmediately: true, colorFinalized: () => gesture = null);
                return;
            }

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
            var palette = BlocksPalette.Active;
            var entries = palette.Swatches;
            var target = Target;
            var selected = target == null ? palette.Selected : null;
            if (m_Palette == palette && m_Revision == palette.Revision && m_DisplayedTarget == target) return;
            if (m_Palette != palette) m_Page = 0;
            if (selected != null && (m_Palette != palette || m_DisplayedSelection != selected))
            {
                for (int i = 0; i < entries.Count; ++i)
                    if (entries[i] == selected) { m_Page = i / m_Swatches.Length; break; }
            }
            m_Palette = palette;
            m_DisplayedSelection = selected;
            m_DisplayedTarget = target;
            m_Revision = palette.Revision;
            m_Page = Mathf.Clamp(m_Page, 0, (entries.Count - 1) / m_Swatches.Length);
            for (int i = 0; i < m_Swatches.Length; ++i)
            {
                int index = m_Page * m_Swatches.Length + i;
                var button = m_Swatches[i];
                bool visible = index < entries.Count;
                if (button.gameObject.activeSelf != visible) button.gameObject.SetActive(visible);
                if (!visible) continue;
                var entry = entries[index];
                button.SetSwatch(index, BlocksPalette.ColorOf(entry), entry == selected);
            }
        }
    }
}
