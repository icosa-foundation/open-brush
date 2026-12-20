// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class MaterialActionButton : BaseButton
    {
        internal enum Action { Glass, Gem, Color, Settings, Previous, Duplicate, Next }
        [SerializeField] private Action m_Action;

        private MaterialsTray m_Tray;

        protected override void Awake()
        {
            base.Awake();
            m_Tray = GetComponentInParent<MaterialsTray>(true);
        }

        protected override void OnButtonPressed()
        {
            m_Tray.Choose(m_Action, transform);
            ResetState();
        }

        public override void UpdateVisuals()
        {
            base.UpdateVisuals();
            var choice = m_Tray.Choice;
            bool available = m_Action switch
            {
                Action.Glass or Action.Gem => m_Tray.Target == null,
                Action.Settings or Action.Color => choice == BlocksMaterialChoice.Color,
                Action.Duplicate => m_Tray.Target == null && choice == BlocksMaterialChoice.Color,
                Action.Previous => m_Tray.HasPrevious,
                Action.Next => m_Tray.HasNext,
                _ => true
            };
            if (available != IsAvailable()) SetButtonAvailable(available);
            SetButtonSelected((m_Action == Action.Glass && choice == BlocksMaterialChoice.Glass) ||
                (m_Action == Action.Gem && choice == BlocksMaterialChoice.Gem));
        }
    }
}
