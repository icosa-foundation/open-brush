// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0 (the "License");
using UnityEngine;

namespace TiltBrush
{
    public sealed class VoxPaletteButton : PaletteSwatchButton
    {
        internal enum Action { Swatch, Previous, Next, BrushColour, ClearUnused, Sort, ColourTab, MaterialTab }
        private VoxPalettePopUpWindow m_Popup;
        private Action m_Action;
        public override bool IsAvailable() => m_Popup != null ? m_Popup.IsActionAvailable(m_Action) : base.IsAvailable();

        internal void Configure(VoxPalettePopUpWindow popup, Action action, Texture2D texture, string description)
        {
            m_Popup = popup;
            m_Action = action;
            m_ToggleButton = action == Action.Swatch || action == Action.BrushColour || action == Action.ColourTab || action == Action.MaterialTab;
            SetButtonActivated(false);
            if (texture != null) SetButtonTexture(texture);
            if (description != null) SetDescriptionText(description);
        }

        internal void SetActionSelected(bool selected)
        {
            m_ToggleActive = selected;
            SetButtonActivated(selected);
        }

        protected override void OnButtonPressed()
        {
            switch (m_Action)
            {
                case Action.Swatch: m_Popup.SelectColor(m_Index); break;
                case Action.Previous: m_Popup.ChangePage(-1); break;
                case Action.Next: m_Popup.ChangePage(1); break;
                case Action.BrushColour: m_Popup.UseBrushColor(); break;
                case Action.ColourTab: m_Popup.ShowMaterial(false); break;
                case Action.MaterialTab: m_Popup.ShowMaterial(true); break;
                case Action.ClearUnused: m_Popup.ClearUnusedColors(); break;
                case Action.Sort: m_Popup.SortColors(); break;
            }
        }
    }
}
