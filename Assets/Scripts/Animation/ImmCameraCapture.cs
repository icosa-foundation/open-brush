// Copyright 2026 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//     http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.IO;
using ImmPlayer;
using ImmPlayer.Exporter;
using UnityEngine;

namespace TiltBrush.FrameAnimation
{
    // Live recording samples the borrowed model's own clock. File export uses
    // the output frame index as the clock, independently of GPU and seek latency.
    internal sealed class ImmCameraCapture
    {
        private readonly AnimationUI_Manager m_Timeline;
        private readonly bool m_Offline;
        private readonly float m_Fps;
        private readonly int m_Length, m_TimelineFps, m_Count;
        private readonly float m_PreviousFrame;
        private MultiCamCaptureRig m_Rig;
        private ScreenshotManager m_Manager;
        private GameObject m_CameraObject;
        private bool m_CameraActive;
        private VideoRecorder m_Video;
        private StillFrameSequenceExporter m_Sequence;
        private RenderTexture m_Target;
        private bool m_RigActive, m_VideoActive, m_Scrubbing;
        private int m_StartFrame, m_Index;
        private double m_Started, m_LastProgress;
        private string m_Path;

        internal object Status { get; private set; }
        internal long? TargetTicks => m_Offline ? Sample(m_Index, m_Fps, ExportLayerTiming.TicksPerSecond) : null;
        internal bool Finished { get; private set; }

        internal static int FrameCount(int length, int timelineFps, float fps) =>
            checked((int)decimal.Ceiling(length * (decimal)fps / timelineFps));

        internal static long Sample(int index, float fps, long unitsPerSecond) =>
            (long)(index * (decimal)unitsPerSecond / (decimal)fps);

        internal ImmCameraCapture(AnimationUI_Manager timeline, bool offline)
        {
            m_Timeline = timeline;
            m_Offline = offline;
            m_Fps = offline ? App.UserConfig.Video.OfflineFPS : App.UserConfig.Video.FPS;
            m_Length = timeline.GetTimelineLength();
            m_TimelineFps = timeline.PlaybackFrameRate;
            m_PreviousFrame = timeline.CapturePlayhead;
            if (!float.IsFinite(m_Fps) || m_Fps <= 0 || m_TimelineFps <= 0 || m_Length <= 0)
                throw new InvalidOperationException("Invalid capture timing.");
            m_Count = offline ? FrameCount(m_Length, m_TimelineFps, m_Fps) : 0;
        }

        internal void Start()
        {
            if (VideoRecorderUtils.IsCapturing) throw new InvalidOperationException("Recorder busy.");
            if (m_Offline && m_Timeline.GetChanging())
                throw new InvalidOperationException("Stop playback before exporting the timeline.");

            m_Rig = SketchControlsScript.m_Instance.MultiCamCaptureRig;
            m_RigActive = m_Rig.gameObject.activeSelf;
            m_VideoActive = m_Rig.IsCaptureObjectEnabled(MultiCamStyle.Video);
            // MultiCam may disable camera objects separately from their parent
            // on platforms without a live viewfinder. Wake just the video camera.
            m_CameraObject = m_Rig.CameraObjectFromStyle(MultiCamStyle.Video);
            m_CameraActive = m_CameraObject.activeSelf;
            m_Rig.gameObject.SetActive(true);
            m_Rig.EnableCaptureObject(MultiCamStyle.Video, true);
            m_CameraObject.SetActive(true);
            // ScreenshotManager creates its targets in Start.
            m_StartFrame = Time.frameCount;
            m_LastProgress = Time.realtimeSinceStartupAsDouble;
            if (m_Offline)
            {
                m_Timeline.TimelineSlideDown(true);
                m_Scrubbing = true;
            }
            Publish("starting");
        }

        private void Publish(string state)
        {
            Status = new { state, path = m_Path, frames = m_Index, total = m_Count, fps = m_Fps };
        }

        private void StartRecorder()
        {
            m_Manager = m_Rig.ManagerFromStyle(MultiCamStyle.Video);
            var recorder = m_Manager.GetComponent<VideoRecorder>();
            if (recorder == null || !recorder.isActiveAndEnabled || recorder.IsCapturing ||
                recorder.IsSaving || VideoRecorderUtils.IsCapturing)
                throw new InvalidOperationException("Video recorder unavailable.");
            string path = MultiCamTool.GetSaveName(MultiCamStyle.Video);
            if (File.Exists(path) || Directory.Exists(StillFrameSequenceExporter.GetOutputDirectory(path)))
                throw new IOException("Capture destination already exists.");
            // Keep the live viewfinder at its current resolution. The output
            // size is constant even when consecutive lenses have different aspects.
            int width = (m_Offline ? App.UserConfig.Video.OfflineResolution : m_Manager.m_DisplayWidth) & ~1;
            int height = (int)((long)m_Manager.m_DisplayHeight * width / m_Manager.m_DisplayWidth) & ~1;
            if (width <= 0 || height <= 0 || width > SystemInfo.maxTextureSize || height > SystemInfo.maxTextureSize)
                throw new InvalidOperationException("Unsupported capture resolution.");
            if (!VideoRecorderUtils.StartVideoCapture(path, recorder, null, m_Offline, new Vector2Int(width, height)))
                throw new InvalidOperationException("Could not start the video recorder.");

            m_Sequence = VideoRecorderUtils.ActiveStillFrameExporter;
            m_Video = VideoRecorderUtils.ActiveVideoRecording;
            m_Path = m_Sequence != null ? m_Sequence.OutputDirectory : path;
            m_Target = RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            m_LastProgress = m_Started = Time.realtimeSinceStartupAsDouble;
        }

        private bool OwnsRecorder =>
            (m_Sequence != null && m_Sequence == VideoRecorderUtils.ActiveStillFrameExporter) ||
            (m_Video != null && m_Video == VideoRecorderUtils.ActiveVideoRecording);

        internal void Prepare()
        {
            if (App.VrSdk.IsAppFocusBlocked()) throw new InvalidOperationException("Application lost focus.");
            if (m_Offline)
            {
                if (!m_Timeline.IsScrubbing || m_Timeline.IsPlaying ||
                    m_Timeline.GetTimelineLength() != m_Length || m_Timeline.PlaybackFrameRate != m_TimelineFps)
                    throw new InvalidOperationException("Timeline changed during export.");
                if (m_Index < m_Count)
                    m_Timeline.SetCameraCaptureFrame((float)(m_Index * (double)m_TimelineFps / m_Fps));
            }
        }

        internal void Submit(Pose world, ImmCameraLens lens)
        {
            if (Time.frameCount == m_StartFrame) return;
            if (m_Target == null) StartRecorder();
            if (!OwnsRecorder || (m_Video != null && m_Video.ManualFrameFailed))
                throw new InvalidOperationException("Video capture interrupted or readback failed.");
            double now = Time.realtimeSinceStartupAsDouble;
            if (m_Video != null && !m_Video.CanSubmitFrame)
            {
                if (now - m_LastProgress > 30) throw new TimeoutException("Video encoder stalled.");
                return;
            }
            if (!m_Offline && (now - m_Started) * m_Fps < m_Index) return;
            Render(world, lens);
            if (m_Sequence != null) m_Sequence.SubmitFrame(m_Target);
            else m_Video.SubmitFrame(m_Target);
            ++m_Index;
            m_LastProgress = now;
            Publish("recording");
            if (m_Offline && m_Index == m_Count) Finish("submitted");
        }

        // A camera rendering to a texture ignores its viewport. Render at the
        // shot aspect, then centre the pixels in a fixed-size black output.
        private void Render(Pose world, ImmCameraLens lens)
        {
            var camera = m_Manager.LeftEye;
            var pose = new Pose(camera.transform.localPosition, camera.transform.localRotation);
            float fov = camera.fieldOfView, aspect = camera.aspect;
            bool automaticAspect = Mathf.Approximately(aspect, camera.pixelWidth / (float)camera.pixelHeight);
            var area = ImmCameraPreview.Fit(new Rect(0, 0, 1, 1),
                (float)m_Target.width / m_Target.height, lens.Aspect);
            int width = Mathf.Clamp(Mathf.RoundToInt(area.width * m_Target.width), 1, m_Target.width);
            int height = Mathf.Clamp(Mathf.RoundToInt(area.height * m_Target.height), 1, m_Target.height);
            var shot = width == m_Target.width && height == m_Target.height ? m_Target :
                RenderTexture.GetTemporary(width, height, 0, RenderTextureFormat.ARGB32);
            var previous = RenderTexture.active;
            try
            {
                camera.transform.SetPositionAndRotation(world.position, world.rotation);
                camera.fieldOfView = lens.VerticalFovDegrees;
                camera.aspect = lens.Aspect;
                m_Manager.RenderToTexture(shot, includePostProcessing: CameraConfig.PostEffects);
                if (shot != m_Target)
                {
                    RenderTexture.active = m_Target;
                    GL.Clear(false, true, Color.black);
                    Graphics.CopyTexture(shot, 0, 0, 0, 0, width, height, m_Target, 0, 0,
                        (m_Target.width - width) / 2, (m_Target.height - height) / 2);
                }
            }
            finally
            {
                RenderTexture.active = previous;
                if (shot != m_Target) RenderTexture.ReleaseTemporary(shot);
                camera.transform.SetLocalPositionAndRotation(pose.position, pose.rotation);
                camera.fieldOfView = fov;
                if (automaticAspect) camera.ResetAspect();
                else camera.aspect = aspect;
            }
        }

        internal void Finish(string state)
        {
            if (Finished) return;
            Finished = true;
            try
            {
                if (OwnsRecorder)
                {
                    float captureDelta = Time.captureDeltaTime;
                    try { VideoRecorderUtils.StopVideoCapture(saveCapture: m_Index > 0); }
                    finally { Time.captureDeltaTime = captureDelta; }
                    if (m_Video != null && m_Video.ManualFrameFailed) state = "readback failed";
                }
            }
            finally
            {
                Publish(state);
                if (m_Target != null) RenderTexture.ReleaseTemporary(m_Target);
                if (m_Rig != null && !VideoRecorderUtils.IsCapturing)
                {
                    if (m_CameraObject != null) m_CameraObject.SetActive(m_CameraActive);
                    m_Rig.EnableCaptureObject(MultiCamStyle.Video, m_VideoActive);
                    m_Rig.gameObject.SetActive(m_RigActive);
                }
                if (m_Scrubbing && m_Timeline != null && m_Timeline.IsScrubbing && !m_Timeline.IsPlaying)
                {
                    m_Timeline.SetCameraCaptureFrame(m_PreviousFrame);
                    m_Timeline.TimelineSlideDown(false);
                }
            }
        }
    }
}
