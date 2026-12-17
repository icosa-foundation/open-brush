// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Hands.ProviderImplementation;

namespace TiltBrush
{
    /// An XRHandSubsystem provider whose joints are written by SyntheticHands.
    /// Poses are in the bridge's tracking space, as a runtime provider would report them.
    public sealed class SyntheticHandProvider : XRHandSubsystemProvider
    {
        public const string DescriptorId = "OpenBrush-SyntheticHands";

        // Index 0 is the left hand, 1 the right.
        internal static readonly bool[] Tracked = new bool[2];
        internal static readonly Pose[][] JointPoses = { new Pose[SyntheticHandModel.kJointCount], new Pose[SyntheticHandModel.kJointCount] };

        public static XRHandSubsystemDescriptor Descriptor()
        {
            // Descriptors can outlive a Play mode session, so look before registering.
            var descriptors = new List<XRHandSubsystemDescriptor>();
            SubsystemManager.GetSubsystemDescriptors(descriptors);
            var descriptor = descriptors.Find(d => d.id == DescriptorId);
            if (descriptor != null) { return descriptor; }
            XRHandSubsystemDescriptor.Register(new XRHandSubsystemDescriptor.Cinfo
            {
                id = DescriptorId,
                providerType = typeof(SyntheticHandProvider)
            });
            SubsystemManager.GetSubsystemDescriptors(descriptors);
            return descriptors.Find(d => d.id == DescriptorId);
        }

        public override void Start() { }
        public override void Stop() { }
        public override void Destroy() { }

        public override void GetHandLayout(NativeArray<bool> handJointsInLayout)
        {
            for (int i = 0; i < handJointsInLayout.Length; ++i) { handJointsInLayout[i] = true; }
        }

        public override XRHandSubsystem.UpdateSuccessFlags TryUpdateHands(XRHandSubsystem.UpdateType updateType,
            ref Pose leftHandRootPose, NativeArray<XRHandJoint> leftHandJoints,
            ref Pose rightHandRootPose, NativeArray<XRHandJoint> rightHandJoints)
        {
            var flags = XRHandSubsystem.UpdateSuccessFlags.None;
            if (Tracked[0])
            {
                Fill(Handedness.Left, JointPoses[0], ref leftHandRootPose, leftHandJoints);
                flags |= XRHandSubsystem.UpdateSuccessFlags.LeftHandRootPose | XRHandSubsystem.UpdateSuccessFlags.LeftHandJoints;
            }
            if (Tracked[1])
            {
                Fill(Handedness.Right, JointPoses[1], ref rightHandRootPose, rightHandJoints);
                flags |= XRHandSubsystem.UpdateSuccessFlags.RightHandRootPose | XRHandSubsystem.UpdateSuccessFlags.RightHandJoints;
            }
            return flags;
        }

        private static void Fill(Handedness handedness, Pose[] poses, ref Pose root, NativeArray<XRHandJoint> joints)
        {
            root = poses[SyntheticHandModel.kWrist];
            for (int i = 0; i < joints.Length && i < poses.Length; ++i)
            {
                joints[i] = XRHandProviderUtility.CreateJoint(handedness,
                    XRHandJointTrackingState.Pose | XRHandJointTrackingState.HighFidelityPose,
                    XRHandJointIDUtility.FromIndex(i), poses[i]);
            }
        }
    }
}
