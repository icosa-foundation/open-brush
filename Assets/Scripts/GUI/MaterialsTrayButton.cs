// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using TiltBrush.MeshEditing;
using UnityEngine;

namespace TiltBrush
{
    public sealed class MaterialsTrayButton : BaseButton
    {
        [SerializeField] private MeshRenderer m_Sample;
        private Material m_SampleMaterial;
        private MaterialsTray m_Tray;
        private int m_Revision = -1;
        private EditableModelWidget m_DisplayedTarget;
        private EditableModelMaterialData m_DisplayedMaterial;
        private Color m_DisplayedColor;
        private Color m_PanelColor = Color.white;

        protected override void Start()
        {
            base.Start();
            m_Tray = GetComponentInParent<BasePanel>().GetComponentInChildren<MaterialsTray>(true);
            UpdateVisuals();
        }

        protected override void SetMaterialColor(Color color)
        {
            m_PanelColor = color;
            base.SetMaterialColor(m_ButtonSelected ? color : color * new Color(.06f, .06f, .06f, 1f));
        }

        public override void SetButtonSelected(bool selected)
        {
            // PanelButton's activated shader draws a square and moves the backing into the sphere.
            // Highlight the circular rim with the panel tint instead.
            if (m_ButtonSelected == selected) return;
            m_ButtonSelected = selected;
            SetMaterialColor(m_PanelColor);
        }

        protected override void OnButtonPressed() => m_Tray.Toggle();

        public override void UpdateVisuals()
        {
            base.UpdateVisuals();
            if (m_Tray == null) return;
            SetButtonSelected(m_Tray.IsOpen);
            var target = m_Tray.Target;
            var color = m_Tray.CurrentColor;
            var revision = target == null ? App.BrushColor.BlocksPaintRevision : -1;
            if (ReferenceEquals(m_DisplayedTarget, target) && m_DisplayedMaterial == target?.MaterialSettings &&
                m_DisplayedColor == color && m_Revision == revision) return;
            m_DisplayedTarget = target;
            m_DisplayedMaterial = target?.MaterialSettings;
            m_DisplayedColor = color;
            m_Revision = revision;
            if (m_Tray.Choice != BlocksMaterialChoice.Color)
            {
                TransparentShell.Set(m_Sample.GetComponent<MeshFilter>(), false);
                m_Sample.sharedMaterial = BlocksModelImporter.SlotMaterial((int)m_Tray.Choice);
                return;
            }
            var settings = m_Tray.GetSettings();
            TransparentShell.Set(m_Sample.GetComponent<MeshFilter>(), EditableModelMaterialRenderer.NeedsBlending(settings));
            if (m_SampleMaterial == null)
                m_SampleMaterial = EditableModelMaterialRenderer.Create(settings, color);
            else EditableModelMaterialRenderer.Apply(m_SampleMaterial, settings, color);
            m_Sample.sharedMaterial = m_SampleMaterial;
        }

        protected override void OnDestroy()
        {
            if (m_SampleMaterial != null) Destroy(m_SampleMaterial);
            base.OnDestroy();
        }
    }
}
