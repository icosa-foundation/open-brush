// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class MaterialActionButton : BaseButton
    {
        internal enum Action { Glass, Gem, Color, Settings }
        [SerializeField] private Action m_Action;

        protected override void OnButtonPressed()
        {
            GetComponentInParent<MaterialsTray>().Choose(m_Action, transform);
            ResetState();
        }

        public override void UpdateVisuals()
        {
            base.UpdateVisuals();
            var choice = App.BrushColor.BlocksMaterial;
            if (m_Action == Action.Settings)
            {
                bool available = choice == BlocksMaterialChoice.Color;
                if (available != IsAvailable()) SetButtonAvailable(available);
                return;
            }
            SetButtonSelected((m_Action == Action.Glass && choice == BlocksMaterialChoice.Glass) ||
                (m_Action == Action.Gem && choice == BlocksMaterialChoice.Gem));
        }
    }
}
