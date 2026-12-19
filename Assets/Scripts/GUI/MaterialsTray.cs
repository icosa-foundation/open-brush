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
        private int m_Revision = -1;
        internal bool IsOpen => m_AnimateIn;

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

        internal void Choose(Action action, Transform button)
        {
            var paint = App.BrushColor;
            if (action == Action.Glass || action == Action.Gem)
            {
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
                popup.GetComponent<MaterialsPopup>().Configure();
                return;
            }
            popup.GetComponent<DraftColorPickerPopUpWindow>().BindColor(
                () => paint.BlocksColor,
                value => paint.SetBlocksPaint(BlocksMaterialChoice.Color, paint.BlocksFinish, value),
                applyImmediately: true, colorFinalized: Refresh);
        }

        private void Update()
        {
            if (IsOpen && App.BrushColor.BlocksPaintRevision != m_Revision) Refresh();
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
        }
    }
}
