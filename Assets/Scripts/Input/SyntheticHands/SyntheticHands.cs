// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Hands.ProviderImplementation;

namespace TiltBrush
{
    /// Drives AndroidXRHandBridge with procedural hands during scripted automation.
    /// Each frame's joints and Hand Interaction values come from one hand shape, so the
    /// bridge's joint-based rules (fist, brush point, aim) and its pinch value agree.
    ///
    /// Hand 0 is the left hand (wand), 1 the right hand (brush). The automation plans a
    /// controller pose for each hand; the palm centre is placed on that pose, and the bridge
    /// then positions the wand and brush from the joints exactly as it does on a headset.
    public sealed class SyntheticHands : IDisposable
    {
        private readonly AndroidXRHandBridge m_Bridge;
        private readonly Transform m_Origin;
        private readonly XRHandSubsystem m_Subsystem;
        private readonly XRHandProviderUtility.SubsystemUpdater m_Updater;
        private readonly SyntheticHandInteraction[] m_Devices = new SyntheticHandInteraction[2];
        private readonly SyntheticHandShape[] m_Shapes = new SyntheticHandShape[2];
        private readonly Pose[] m_Joints = new Pose[SyntheticHandModel.kJointCount];
        private bool m_Disposed;

        /// Both sides are routed to hands and the bridge is driving the controllers.
        public bool Ready => AndroidXRHandBridge.UseHand(false) && AndroidXRHandBridge.UseHand(true);

        /// The bridge's own offset from the palm (or grab anchor) to the controller root it
        /// drives, in the palm frame and world units. XRRig sets one for the wand.
        private static Vector3 BridgeOffset(int hand)
        {
            var bridge = AndroidXRHandBridge.Instance;
            if (bridge == null || bridge.UsesExactRestoredPose) { return Vector3.zero; }
            return hand == 0 ? bridge.wandPositionOffset : bridge.brushPositionOffset;
        }

        /// The wrist relative to the planned controller pose, in world units. The wand's
        /// palm sits so that the bridge's wand root, and its panels, land on the planned pose.
        public static Pose WristInController(int hand)
        {
            Vector3 palm = SyntheticHandModel.PalmPosition(hand == 1) * App.METERS_TO_UNITS;
            return new Pose(-palm - (hand == 0 ? BridgeOffset(0) : Vector3.zero), Quaternion.identity);
        }

        /// The point used for "pinch" attachments, relative to the planned controller pose:
        /// the bridge's brush point while pinching.
        public static Vector3 PinchContact(int hand) =>
            WristInController(hand).position + PinchedPoints()[hand].brush * App.METERS_TO_UNITS;

        /// The point the bridge drives each controller root to while it grabs: the grab anchor
        /// (midway from wrist to middle knuckle) plus the bridge offset. Two-hand world
        /// transforms follow these points, so arcs authored on them turn the scene rigidly.
        public static Vector3 GrabContact(int hand) =>
            WristInController(hand).position + PinchedPoints()[hand].grab * App.METERS_TO_UNITS + BridgeOffset(hand);

        // Planning evaluates contacts for every path sample of every framing candidate.
        private static (Vector3 brush, Vector3 grab)[] PinchedPoints()
        {
            if (s_PinchedPoints != null) { return s_PinchedPoints; }
            var points = new (Vector3, Vector3)[2];
            var joints = new Pose[SyntheticHandModel.kJointCount];
            for (int side = 0; side < 2; ++side)
            {
                SyntheticHandModel.Joints(SyntheticHandModel.Gesture("pinch"), side == 1, joints);
                points[side] = (SyntheticHandModel.BrushPoint(joints), SyntheticHandModel.GrabCenter(joints));
            }
            return s_PinchedPoints = points;
        }
        private static (Vector3 brush, Vector3 grab)[] s_PinchedPoints;

        public SyntheticHands()
        {
            m_Bridge = AndroidXRHandBridge.Instance;
            if (m_Bridge == null) { throw new InvalidOperationException("Hand input needs the Android XR hand bridge in the scene."); }
            var running = new List<XRHandSubsystem>();
            SubsystemManager.GetSubsystems(running);
            if (running.Exists(s => s.running))
                throw new InvalidOperationException("Synthetic hands cannot run while a hand-tracking runtime is active.");
            SyntheticHandModel.Validate();

            m_Origin = m_Bridge.trackingOrigin != null ? m_Bridge.trackingOrigin : m_Bridge.transform;
            Debug.Log($"[SyntheticHands] tracking origin {m_Origin.name} scale {m_Origin.lossyScale.x:F3}");
            if (Mathf.Abs(m_Origin.lossyScale.x - App.METERS_TO_UNITS) > 0.01f * App.METERS_TO_UNITS)
                Debug.LogWarning($"[SyntheticHands] Tracking origin scale {m_Origin.lossyScale.x} differs from {App.METERS_TO_UNITS}; hands will be mis-sized.");
            var visualizer = UnityEngine.Object.FindFirstObjectByType<HandVisualizer_TwoMaterials>();
            if (visualizer != null && (Vector3.Distance(visualizer.transform.position, m_Origin.position) > 0.001f ||
                Quaternion.Angle(visualizer.transform.rotation, m_Origin.rotation) > 0.1f))
                Debug.LogWarning("[SyntheticHands] The hand visualizer is not aligned with the bridge's tracking origin.");

            try
            {
                m_Subsystem = SyntheticHandProvider.Descriptor()?.Create() ??
                    throw new InvalidOperationException("The synthetic hand subsystem could not be created.");
                m_Shapes[0] = SyntheticHandModel.Gesture("open");
                m_Shapes[1] = SyntheticHandModel.Gesture("open");
                m_Subsystem.Start();
                m_Updater = new XRHandProviderUtility.SubsystemUpdater(m_Subsystem);
                m_Updater.Start();

                InputSystem.RegisterLayout<SyntheticHandInteraction>(SyntheticHandInteraction.LayoutName);
                for (int hand = 0; hand < 2; ++hand)
                {
                    m_Devices[hand] = InputSystem.AddDevice<SyntheticHandInteraction>(
                        $"Synthetic Hand Interaction {(hand == 0 ? "Left" : "Right")}");
                    InputSystem.SetDeviceUsage(m_Devices[hand], hand == 0 ? CommonUsages.LeftHand : CommonUsages.RightHand);
                }
            }
            catch
            {
                Dispose();
                throw;
            }
        }

        public SyntheticHandShape Shape(int hand) => m_Shapes[hand].Clone();
        public void SetShape(int hand, SyntheticHandShape shape) => m_Shapes[hand] = shape.Clone();

        /// Publishes the hand for the given planned controller pose. The subsystem and the
        /// Input System both deliver it before the bridge's next Update.
        public void Apply(int hand, Pose controller)
        {
            if (m_Disposed) { return; }
            var shape = m_Shapes[hand];
            SyntheticHandModel.Joints(shape, hand == 1, m_Joints);
            Pose offset = WristInController(hand);
            var wrist = new Pose(controller.position + controller.rotation * offset.position, controller.rotation * offset.rotation);
            Quaternion toTracking = Quaternion.Inverse(m_Origin.rotation);
            Pose[] tracked = SyntheticHandProvider.JointPoses[hand];
            for (int i = 0; i < m_Joints.Length; ++i)
            {
                Vector3 world = wrist.position + wrist.rotation * (m_Joints[i].position * App.METERS_TO_UNITS);
                tracked[i] = new Pose(m_Origin.InverseTransformPoint(world), toTracking * wrist.rotation * m_Joints[i].rotation);
            }
            SyntheticHandProvider.Tracked[hand] = true;

            Pose palm = tracked[SyntheticHandModel.kPalm];
            Pose indexTip = tracked[SyntheticHandModel.kIndexTip];
            Vector3 thumbTip = tracked[SyntheticHandModel.kThumbTip].position;
            var state = new SyntheticHandInteractionState
            {
                isTracked = 1,
                trackingState = 3,
                devicePosition = palm.position,
                deviceRotation = palm.rotation,
                pokePosition = indexTip.position,
                pokeRotation = indexTip.rotation,
                pinchPosition = (indexTip.position + thumbTip) * 0.5f,
                pinchRotation = tracked[SyntheticHandModel.kWrist].rotation,
                pointerPosition = tracked[SyntheticHandModel.kIndexProximal].position,
                // The bridge reads the aim direction as the pointer pose's back vector.
                pointerRotation = tracked[SyntheticHandModel.kWrist].rotation * Quaternion.Euler(0, 180, 0),
                pinchValue = SyntheticHandModel.PinchValue(m_Joints),
                graspValue = SyntheticHandModel.GraspValue(shape),
                pinchReady = 1,
                graspReady = 1
            };
            InputSystem.QueueStateEvent(m_Devices[hand], state);
        }

        public void Dispose()
        {
            if (m_Disposed) { return; }
            m_Disposed = true;
            SyntheticHandProvider.Tracked[0] = SyntheticHandProvider.Tracked[1] = false;
            foreach (var device in m_Devices)
                if (device != null && device.added) { InputSystem.RemoveDevice(device); }
            m_Updater?.Destroy();
            if (m_Subsystem != null)
            {
                m_Subsystem.Stop();
                m_Subsystem.Destroy();
            }
            if (m_Bridge != null) { m_Bridge.ResetHandRouting(); }
        }
    }
}
