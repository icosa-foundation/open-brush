// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy at http://www.apache.org/licenses/LICENSE-2.0

using System;
using UnityEngine;

namespace TiltBrush
{
    /// Input edges stay valid for the whole frame, regardless of how many consumers query them.
    public sealed class ProceduralControllerInfo : NonVrControllerInfo
    {
        private bool m_Trigger;
        private bool m_PreviousTrigger;
        private Vector2 m_Thumbstick;
        private VrInput[] m_Buttons = Array.Empty<VrInput>();
        private VrInput[] m_PreviousButtons = Array.Empty<VrInput>();
        // Set when scripted hands drive this side; null for scripted controller input.
        private bool? m_HandIsBrush;

        public ProceduralControllerInfo(BaseControllerBehavior behavior) : base(behavior)
        {
            IsTrackedObjectValid = true;
        }

        /// Takes trigger and grip from AndroidXRHandBridge while it routes this side to a
        /// hand, as UnityXRControllerInfo does. isBrush selects the right hand.
        public void RouteToHand(bool isBrush) => m_HandIsBrush = isBrush;

        private bool UsesHand => m_HandIsBrush.HasValue && AndroidXRHandBridge.UseHand(m_HandIsBrush.Value);

        public void SetTrigger(bool pressed)
        {
            m_PreviousTrigger = m_Trigger;
            m_Trigger = pressed;
        }

        public override float GetTriggerRatio() => GetTriggerValue();
        public void SetButtons(VrInput[] buttons)
        {
            m_PreviousButtons = m_Buttons;
            m_Buttons = buttons;
        }

        public override float GetGripValue() => UsesHand ? AndroidXRHandBridge.GripValue(m_HandIsBrush.Value) :
            GetVrInput(VrInput.Grip) ? 1 : 0;
        public void SetThumbstick(Vector2 value) => m_Thumbstick = Vector2.ClampMagnitude(value, 1);
        private Vector2 Thumbstick => UsesHand ? Vector2.zero : m_Thumbstick;
        public override Vector2 GetThumbStickValue() => Thumbstick;
        public override Vector2 GetPadValueDelta() => Thumbstick;
        public override float GetScrollXDelta() => Thumbstick.x;
        public override float GetScrollYDelta() => Thumbstick.y;
        public override bool GetVrInputTouch(VrInput input) =>
            input == VrInput.Thumbstick && (Thumbstick.sqrMagnitude > 0 || GetVrInput(input));
        public override float GetTriggerValue() => UsesHand ? AndroidXRHandBridge.TriggerValue(m_HandIsBrush.Value) :
            m_Trigger ? 1 : 0;

        public override bool GetVrInput(VrInput input)
        {
            if (UsesHand)
            {
                bool isBrush = m_HandIsBrush.Value;
                return input == VrInput.Trigger ? AndroidXRHandBridge.Trigger(isBrush) :
                    input == VrInput.Grip && AndroidXRHandBridge.Grip(isBrush);
            }
            return input == VrInput.Trigger ? m_Trigger : Array.IndexOf(m_Buttons, input) >= 0;
        }

        public override bool GetVrInputDown(VrInput input)
        {
            if (UsesHand)
            {
                bool isBrush = m_HandIsBrush.Value;
                return input == VrInput.Trigger ? AndroidXRHandBridge.TriggerDown(isBrush) :
                    input == VrInput.Grip && AndroidXRHandBridge.GripDown(isBrush);
            }
            return input == VrInput.Trigger ? m_Trigger && !m_PreviousTrigger :
                Array.IndexOf(m_Buttons, input) >= 0 && Array.IndexOf(m_PreviousButtons, input) < 0;
        }

        public override bool GetVrInputUp(VrInput input)
        {
            if (UsesHand)
            {
                bool isBrush = m_HandIsBrush.Value;
                return input == VrInput.Trigger ? AndroidXRHandBridge.TriggerUp(isBrush) :
                    input == VrInput.Grip && AndroidXRHandBridge.GripUp(isBrush);
            }
            return input == VrInput.Trigger ? !m_Trigger && m_PreviousTrigger :
                Array.IndexOf(m_Buttons, input) < 0 && Array.IndexOf(m_PreviousButtons, input) >= 0;
        }
    }
}
