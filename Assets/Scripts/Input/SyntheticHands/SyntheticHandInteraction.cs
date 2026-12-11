// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Runtime.InteropServices;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.InputSystem.Layouts;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace TiltBrush
{
    /// The XR_EXT_hand_interaction controls AndroidXRHandBridge binds by name.
    [StructLayout(LayoutKind.Explicit, Size = 136)]
    public struct SyntheticHandInteractionState : IInputStateTypeInfo
    {
        public static FourCC Format => new FourCC('S', 'H', 'N', 'D');
        public FourCC format => Format;

        [InputControl(layout = "Button"), FieldOffset(0)] public float isTracked;
        [InputControl(layout = "Integer"), FieldOffset(4)] public int trackingState;
        [InputControl(layout = "Vector3"), FieldOffset(8)] public Vector3 devicePosition;
        [InputControl(layout = "Quaternion"), FieldOffset(20)] public Quaternion deviceRotation;
        [InputControl(layout = "Vector3"), FieldOffset(36)] public Vector3 pokePosition;
        [InputControl(layout = "Quaternion"), FieldOffset(48)] public Quaternion pokeRotation;
        [InputControl(layout = "Vector3"), FieldOffset(64)] public Vector3 pinchPosition;
        [InputControl(layout = "Quaternion"), FieldOffset(76)] public Quaternion pinchRotation;
        [InputControl(layout = "Vector3"), FieldOffset(92)] public Vector3 pointerPosition;
        [InputControl(layout = "Quaternion"), FieldOffset(104)] public Quaternion pointerRotation;
        [InputControl(layout = "Axis"), FieldOffset(120)] public float pinchValue;
        [InputControl(layout = "Axis"), FieldOffset(124)] public float graspValue;
        [InputControl(layout = "Button"), FieldOffset(128)] public float pinchReady;
        [InputControl(layout = "Button"), FieldOffset(132)] public float graspReady;
    }

    /// A Hand Interaction device fed by scripted automation. The layout name contains
    /// "HandInteraction", which is how the bridge recognises hand devices.
    [InputControlLayout(stateType = typeof(SyntheticHandInteractionState), displayName = "Synthetic Hand Interaction")]
    public sealed class SyntheticHandInteraction : InputDevice
    {
        public const string LayoutName = "SyntheticHandInteraction";

        // Scripted capture continues while another window has focus, like XR devices.
        protected override unsafe long ExecuteCommand(InputDeviceCommand* commandPtr)
        {
            if (commandPtr->type == QueryCanRunInBackground.Type)
            {
                ((QueryCanRunInBackground*)commandPtr)->canRunInBackground = true;
                return InputDeviceCommand.GenericSuccess;
            }
            return InputDeviceCommand.GenericFailure;
        }
    }
}
