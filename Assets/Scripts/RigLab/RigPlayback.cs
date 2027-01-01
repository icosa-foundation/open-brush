using System.Linq;
// SPDX-License-Identifier: Apache-2.0
using System;
using UnityEngine;

namespace TiltBrush
{
    // Retargeted clips use the same per-widget transport as embedded clips and IMM.
    // The skeleton is only taken over on an explicit edit, selection or restore.
    public sealed partial class ModelPlaybackController
    {
        const string RigPrefix = "rig:";
        RigModel m_Rig;
        double m_RigTime;
        bool m_RigLoop = true;
        bool m_PoseOverride;

        internal MotionData RigMotion { get; private set; }
        internal string RigMotionId { get; private set; }
        internal bool HasEmbeddedClip => m_Gltf != null && m_Gltf.Initialized;
        internal string EmbeddedClip => HasEmbeddedClip ? m_Gltf.ClipName : null;
        internal bool HasRigSource => RigMotion != null || m_PoseOverride;
        internal bool PoseOverride => m_PoseOverride;
        internal bool StoppedNaturally => !HasRigSource && !m_Paused && !Playing;

        internal void AttachRig(RigModel rig) => m_Rig = rig;

        // Capture the displayed frame before releasing the animation component.
        // Holding a manual pose keeps the source and time for a later resume.
        internal void HoldPose()
        {
            if (m_Rig == null || m_PoseOverride) return;
            if (RigMotion == null)
            {
                m_RigTime = HasEmbeddedClip ? m_Gltf.Time : 0;
                m_Rig.FreezeNative();
                m_Gltf?.SuspendForPose();
                m_Rig.UseGarmentBind(m_Rig.WindOn);
            }
            m_Paused = true;
            m_PoseOverride = true;
            foreach (var audio in m_Audio)
                if (audio && audio.isPlaying) audio.Pause();
        }

        void ReleasePose()
        {
            if (!HasRigSource) return;
            RigMotion = null;
            RigMotionId = null;
            m_PoseOverride = false;
            if (m_Rig == null) return;
            m_Rig.UseGarmentBind(false);
            foreach (var joint in m_Rig.joints)
                if (joint.mount && joint.bone)
                    joint.bone.SetLocalPositionAndRotation(joint.originalPosition, joint.originalRotation);
        }

        void ResumeEmbedded()
        {
            double time = RigMotion != null ? 0 : m_RigTime;
            ReleasePose();
            m_Gltf.SelectClip(EmbeddedClip);
            m_Gltf.Playing = false;
            SeekInternal(Math.Min(time, m_Gltf.Length));
        }

        internal void SelectMotion(RigModel rig, string id, MotionData motion, bool play)
        {
            if (rig != m_Rig || !rig.Live || rig.human?.Valid != true || motion == null)
                throw new InvalidOperationException(RigText.Get("RIGLAB_CHOOSE_A_HUMANOID_MODEL"));
            if (IsRestoring) throw new InvalidOperationException("Model playback is busy");
            HoldPose();
            RigMotion = motion;
            RigMotionId = id;
            m_PoseOverride = false;
            m_Paused = !play || motion.Length <= 0;
            SampleRig(0);
            rig.ResetMotion();
        }

        void SampleRig(double time)
        {
            m_RigTime = Math.Min(time, RigMotion.Length);
            m_PoseOverride = false;
            m_Rig.SampleLibrary();
        }

        void UpdateRigPlayback()
        {
            if (m_Rig == null || !m_Rig.Live || IsRestoring) return;
            bool advancing = RigMotion != null && !m_Paused;
            if (advancing)
            {
                double next = m_RigTime + UnityEngine.Time.unscaledDeltaTime;
                if (next >= RigMotion.Length)
                {
                    if (m_RigLoop && RigMotion.Length > 0) next %= RigMotion.Length;
                    else m_Paused = true;
                }
                SampleRig(next);
            }
            if (HasRigSource)
                m_Rig.Step(UnityEngine.Time.unscaledDeltaTime, UnityEngine.Time.unscaledTime);
            if ((advancing || !HasRigSource && Initialized) && RigLab.Instance)
                RigLab.Instance.SyncPlaybackFrame(m_Rig);
        }

        // Pose commands own dirty tracking for these operations, including live scrubs.
        internal void ToggleRigPlayback()
        {
            if (!IsRestoring && Length > 0) SetPlayingInternal(!Playing);
        }

        internal void ScrubRig(float fraction)
        {
            if (IsRestoring || Length <= 0) return;
            SetPlayingInternal(false);
            SeekInternal(Mathf.Clamp01(fraction) * Length);
            if (RigMotion == null) m_Rig.FreezeNative();
            else m_Rig.ResetMotion();
        }

        internal void PlayEmbedded()
        {
            if (!HasEmbeddedClip || IsRestoring) return;
            if (HasRigSource) ResumeEmbedded();
            SeekInternal(0);
            SetPlayingInternal(true);
        }

        internal void ToggleRigLoop()
        {
            if (CanLoop) SetLoopInternal(!Loop);
        }

        internal void ResetRig()
        {
            HoldPose();
            RigMotion = null;
            RigMotionId = null;
            m_RigTime = 0;
        }

        // Restore the sample saved with the skeleton before allowing playback to advance.
        // A missing external file leaves that sample editable.
        internal void RestorePosePlayback(ModelPlaybackState state, MotionData motion)
        {
            m_InitialState = null;
            m_RestoreFailed = false;
            if (state == null)
            {
                ReleasePose();
                return;
            }
            if (!state.PoseOverride && state.RigMotion == null)
            {
                ReleasePose();
                if (HasEmbeddedClip && state.Clip != null) m_Gltf.SelectClip(state.Clip);
                if (HasEmbeddedClip && state.Loop.HasValue) m_Gltf.Loop = state.Loop.Value;
                SeekInternal(Math.Min(state.Time, Length));
                SetPlayingInternal(!state.Paused);
                return;
            }
            if (HasEmbeddedClip && state.Clip != null && state.Clip != EmbeddedClip &&
                m_Gltf.ClipNames.Contains(state.Clip))
                m_Gltf.SelectClip(state.Clip);
            m_Gltf?.SuspendForPose();
            m_Paused = true;
            m_PoseOverride = true;
            RigMotion = motion;
            RigMotionId = state.RigMotion;
            m_RigTime = state.Time;
            if (motion != null)
            {
                m_RigLoop = state.Loop ?? true;
                m_RigTime = Math.Min(m_RigTime, motion.Length);
                m_PoseOverride = state.PoseOverride;
                m_Paused = state.Paused || motion.Length <= 0 || m_PoseOverride;
            }
            else if (HasEmbeddedClip && state.Loop.HasValue) m_Gltf.Loop = state.Loop.Value;
            m_Rig.UseGarmentBind(m_Rig.WindOn);
        }

        // Let a delayed skeleton load first. A discarded or missing pose must not block
        // the widget's normal transport indefinitely.
        void CheckPendingPose()
        {
            if (m_InitialState == null || (!m_InitialState.PoseOverride && m_InitialState.RigMotion == null))
                return;
            if (RigLab.Instance && RigLab.Instance.HasPendingPose(GetComponent<ModelWidget>())) return;
            m_InitialState.RigMotion = null;
            m_InitialState.PoseOverride = false;
            m_InitialState.Time = 0;
            if (!Initialized) m_InitialState = null;
        }

        internal void RestoreSketchTransport(string legacyId, float seconds, bool loop)
        {
            var state = m_InitialState;
            if (state == null || (!state.PoseOverride && state.RigMotion == null))
                state = new ModelPlaybackState
                {
                    RigMotion = legacyId, Time = seconds, Loop = loop, Paused = true, PoseOverride = true
                };
            if (m_InitialState != null)
            {
                SetVolumeInternal(m_InitialState.Volume);
                m_SpatialBlend = m_InitialState.SpatialBlend;
            }
            var motion = state.RigMotion != null && m_Rig.human?.Valid == true
                ? RigLab.Instance.ResolveMotion(state.RigMotion) : null;
            RestorePosePlayback(state, motion);
        }
    }

    internal sealed partial class RigModel
    {
        internal bool mirror, ground = true;
        internal int part;
        internal ModelPlaybackController Playback => widget.Playback;
        internal MotionData libraryMotion => Playback.RigMotion;
        internal string motionId => Playback.RigMotionId;
        internal bool Running => Playback.Playing;
        internal bool HasAnimation => Playback.HasEmbeddedClip;
        internal bool EmbeddedActive => HasAnimation && !Playback.HasRigSource;
        internal float Duration => (float)Playback.Length;
        internal float cursor => (float)Playback.Time;
        internal bool loop => Playback.Loop;

        internal void SampleLibrary()
        {
            human.Apply(libraryMotion, cursor, part, mirror, ground);
            framePinned = libraryMotion.Length > 0;
        }

        internal void FreezeNative()
        {
            foreach (var j in joints)
            {
                if (!j.bone) continue;
                var q = j.mount ? Quaternion.Inverse(j.mount.rotation) * j.bone.rotation : j.bone.localRotation;
                if (j.mount) j.mountPosition = j.mount.InverseTransformPoint(j.bone.position);
                var v = (Quaternion.Inverse(j.rest) * q).eulerAngles;
                j.offset = new Vector3(Mathf.DeltaAngle(0, v.x), Mathf.DeltaAngle(0, v.y), Mathf.DeltaAngle(0, v.z));
            }
            framePinned = true;
        }
        internal Vector3[] basePositions;
        internal Vector3[] baseScales;
        internal void ResetJoint(int index)
        {
            var joint = joints[index];
            joint.offset = Vector3.zero;
            if (joint.mount) joint.mountPosition = basePositions[index];
            else joint.bone.localPosition = basePositions[index];
            joint.bone.localScale = baseScales[index];
            joint.primed = false;
            joint.ApplyPose();
        }

        internal void ResetAll()
        {
            Playback.ResetRig();
            framePinned = false;
            mirror = false;
            for (int i = 0; i < joints.Count; ++i) ResetJoint(i);
        }
    }
}
