// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using TiltBrush.Layers;

namespace TiltBrush
{
    public class InteractionsPanel : BasePanel
    {
        // Both panels use the same footprint. Keep the source visible while choosing a layer.
        internal static void OpenBeside(BasePanel source)
        {
            bool fromLayers = source.Type == PanelType.LayersPanel;
            var target = fromLayers ? PanelType.Interactions : PanelType.LayersPanel;
            if (PanelManager.m_Instance.IsPanelOpen(target)) { return; }

            var pose = TrTransform.FromTransform(source.transform);
            pose.translation += source.transform.right * (fromLayers ? -2.1f : 2.1f);
            SketchControlsScript.m_Instance.OpenPanelOfType(target, pose);
        }

        public override void GotoPage(int index) => GetComponent<TriggerControls>().GotoPage(index);
        public override void AdvancePage(int amount) => GetComponent<TriggerControls>().AdvancePage(amount);
    }
}
