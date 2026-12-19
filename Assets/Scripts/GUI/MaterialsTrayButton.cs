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

        protected override void Start()
        {
            base.Start();
            m_Tray = GetComponentInParent<BasePanel>().GetComponentInChildren<MaterialsTray>(true);
            UpdateVisuals();
        }

        // Keep light and transparent samples visible against the blank swatch texture.
        protected override void SetMaterialColor(Color color) =>
            base.SetMaterialColor(color * new Color(.18f, .18f, .18f, 1f));

        protected override void OnButtonPressed() => m_Tray.Toggle();

        public override void UpdateVisuals()
        {
            base.UpdateVisuals();
            if (m_Tray == null) return;
            SetButtonSelected(m_Tray.IsOpen);
            var paint = App.BrushColor;
            if (m_Revision == paint.BlocksPaintRevision) return;
            m_Revision = paint.BlocksPaintRevision;
            if (paint.BlocksMaterial != BlocksMaterialChoice.Color)
            {
                m_Sample.sharedMaterial = BlocksModelImporter.SlotMaterial((int)paint.BlocksMaterial);
                return;
            }
            var settings = paint.BlocksFinish is { } finish
                ? BlocksModelImporter.Settings(finish) : new EditableModelMaterialData();
            if (m_SampleMaterial == null)
                m_SampleMaterial = EditableModelMaterialRenderer.Create(settings, paint.BlocksColor);
            else EditableModelMaterialRenderer.Apply(m_SampleMaterial, settings, paint.BlocksColor);
            m_Sample.sharedMaterial = m_SampleMaterial;
        }

        protected override void OnDestroy()
        {
            if (m_SampleMaterial != null) Destroy(m_SampleMaterial);
            base.OnDestroy();
        }
    }
}
