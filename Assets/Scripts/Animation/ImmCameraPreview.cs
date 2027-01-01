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
using System.Linq;
using ImmPlayer;
using UnityEngine;

namespace TiltBrush.FrameAnimation
{
    // A borrowed document keeps the model's clock, placement, audio and lifetime.
    // Only an explicitly opened file is driven by the animation playhead.
    internal sealed class ImmCameraPreview
    {
        private ImmDocument m_Document;
        private ImmPlayerManager m_Owner;
        private Transform m_Root;
        private NativeImmRenderer m_Renderer;
        private DropCamWidget m_Monitor;
        private Camera m_Camera;
        private Pose m_PreviousPose, m_PreviousMonitorPose;
        private Rect m_PreviousRect;
        private float m_PreviousFov, m_PreviousAspect;
        private bool m_WasActive, m_AutomaticAspect, m_PauseRequested;
        private int m_Group, m_Current = -1;
        private ImmCameraLens[] m_Lenses;
        private ImmCameraCut[] m_Cuts;
        private int m_Default;
        private ulong m_Seek;
        private long m_TargetTicks = -1;
        private float m_Started;

        internal object Status { get; private set; }
        private ImmCameraCapture m_Capture;
        internal object CaptureStatus { get; private set; }

        internal void StartCapture(AnimationUI_Manager timeline, bool offline)
        {
            if (m_Capture != null || m_Document == null || (offline && m_Owner == null))
            {
                Debug.LogWarning("[OB_IMM_CAMERA] Start one file preview for export, or a live preview for recording.");
                return;
            }
            try
            {
                m_Capture = new ImmCameraCapture(timeline, offline);
                m_Capture.Start();
                CaptureStatus = m_Capture.Status;
            }
            catch (Exception error) { StopCapture(error.Message); }
        }

        internal void PrepareCapture()
        {
            if (m_Capture == null) return;
            try { m_Capture.Prepare(); }
            catch (Exception error) { StopCapture(error.Message); }
        }

        internal void StopCapture(string error = null)
        {
            var capture = m_Capture;
            m_Capture = null;
            if (capture != null)
            {
                try { capture.Finish(error ?? "stopped"); }
                catch (Exception failure) { error = failure.Message; }
                CaptureStatus = capture.Status;
            }
            if (error != null) Debug.LogWarning($"[OB_IMM_CAPTURE] {error}");
        }

        internal void FollowModel(int index, int group)
        {
            Stop();
            var widgets = WidgetManager.m_Instance.ActiveModelWidgets;
            if ((uint)index >= (uint)widgets.Count) { Stop("model unavailable"); return; }

            // NativeImmReference lives on the native model branch. Resolve its
            // public Document once at bind time. Never reload or seek the model.
            var instance = widgets[index].WidgetScript.GetComponentsInChildren<MonoBehaviour>(true)
                .FirstOrDefault(item => item != null && item.GetType().FullName == "TiltBrush.NativeImmReference");
            if (instance == null ||
                instance.GetType().GetProperty("Document")?.GetValue(instance) is not ImmDocument document)
            {
                Stop("native model unavailable");
                return;
            }
            m_Root = instance.transform;
            m_Document = document;
            m_Group = group;
            m_Started = Time.realtimeSinceStartup;
            Status = new { state = "loading" };
        }

        internal void OpenFile(string path, int group)
        {
            Stop();
            try
            {
                var player = ImmPlayerManager.Instance;
                if (player == null || (!player.IsInitialized && !player.Initialize()))
                {
                    Stop("native player unavailable");
                    return;
                }
                m_Owner = player;
                m_Document = player.LoadDocument(path, new ImmDocumentLoadOptions
                {
                    InitiallyHidden = true, Suppress360Backdrops = true
                });
                if (m_Document == null) { Stop("load failed"); return; }
                m_Root = App.Scene.transform;
                m_Group = group;
                m_Started = Time.realtimeSinceStartup;
                Status = new { state = "loading" };
            }
            catch (Exception error) { Stop($"load failed ({error.Message})"); }
        }

        internal void Update(int frame, int fps)
        {
            if (m_Document == null) return;
            try
            {
                if (m_Root == null || !m_Root.gameObject.activeInHierarchy || !m_Document.IsLoaded)
                {
                    Stop("source unavailable");
                    return;
                }
                if (m_Lenses == null && !Begin()) return;
                if (m_Camera == null || m_Monitor == null || !m_Monitor.gameObject.activeInHierarchy)
                {
                    Stop();
                    return;
                }
                var placement = m_Root.localToWorldMatrix;
                if (m_Owner != null)
                {
                    m_Document.SetTransform(placement);
                    if (!Seek(frame, fps)) return;
                }
                if (!m_Document.TryEvaluateCamera(out var lens, out var local, m_Group) ||
                    !TryPlace(placement, local, out var world) ||
                    !TryFit(m_Camera, lens, out var viewport))
                {
                    Stop("camera evaluation unavailable");
                    return;
                }

                m_Camera.transform.SetPositionAndRotation(world.position, world.rotation);
                m_Camera.rect = viewport;
                m_Camera.aspect = lens.Aspect;
                m_Camera.fieldOfView = lens.VerticalFovDegrees;
                if (m_Capture != null && (m_Capture.TargetTicks == null || m_Seek == 0))
                {
                    try
                    {
                        m_Capture.Submit(world, lens);
                        CaptureStatus = m_Capture.Status;
                        if (m_Capture.Finished) m_Capture = null;
                    }
                    catch (Exception error) { StopCapture(error.Message); }
                }
                if (m_Current == lens.Layer) return;
                m_Current = lens.Layer;
                Status = new
                {
                    state = "preview", group = m_Group, current = m_Current, defaultGroup = m_Default,
                    cameras = m_Lenses.Select(c => new
                        { group = c.Layer, verticalFov = c.VerticalFovDegrees, aspect = c.Aspect }).ToArray(),
                    cuts = m_Cuts.Select(c => new { tick = c.Tick, group = c.Layer }).ToArray()
                };
            }
            catch (Exception error) { Stop($"preview unavailable ({error.Message})"); }
        }

        private bool Begin()
        {
            var loading = m_Document.GetStateInfo().Loading;
            if (loading != ImmDocument.LoadingState.Loaded || !m_Document.IsSequenceReady())
            {
                if (loading == ImmDocument.LoadingState.Failed || Time.realtimeSinceStartup - m_Started > 30)
                    Stop("load failed");
                return false;
            }
            if (!m_Document.TryGetCameraTrack(out m_Default, out m_Lenses, out m_Cuts))
                Stop("camera track unavailable");
            else if (m_Lenses.Length == 0) Stop("no cameras");
            else if (m_Group != -1 && !m_Lenses.Any(c => c.Layer == m_Group)) Stop("unknown camera group");
            if (m_Document == null) return false;

            var monitor = SketchControlsScript.m_Instance.GetDropCampWidget();
            var camera = monitor != null ? monitor.GetComponentInChildren<Camera>(true) : null;
            if (camera == null || camera == App.VrSdk.GetVrCamera())
            {
                Stop("spectator camera unavailable");
                return false;
            }
            m_Monitor = monitor;
            m_Camera = camera;
            m_WasActive = monitor.gameObject.activeSelf;
            m_PreviousMonitorPose = new Pose(monitor.transform.localPosition, monitor.transform.localRotation);
            m_PreviousPose = new Pose(camera.transform.localPosition, camera.transform.localRotation);
            m_PreviousRect = camera.rect;
            m_PreviousFov = camera.fieldOfView;
            m_PreviousAspect = camera.aspect;
            m_AutomaticAspect = Mathf.Approximately(camera.aspect, camera.pixelWidth / (float)camera.pixelHeight);
            if (!m_WasActive) monitor.ShowInstantly(true);
            m_Renderer = NativeImmRenderer.Retain(camera, ImmPlayerManager.Instance);
            if (m_Owner != null)
            {
                m_Document.SetVolume(0);
                m_Document.SetTransform(m_Root.localToWorldMatrix);
                m_Document.Show();
                m_Started = Time.realtimeSinceStartup;
            }
            return true;
        }

        private bool Seek(int frame, int fps)
        {
            // Show, Pause and Seek share a single native command slot.
            if (m_TargetTicks < 0)
            {
                var state = m_Document.GetStateInfo().Playback;
                if (state != ImmDocument.PlaybackState.Paused)
                {
                    if (Time.realtimeSinceStartup - m_Started > 5) Stop("pause failed");
                    else if (state != ImmDocument.PlaybackState.PausedAndHidden && !m_PauseRequested)
                    {
                        m_Document.Pause();
                        m_PauseRequested = true;
                    }
                    return false;
                }
            }

            // Sample each completed request, even when the playhead has moved
            // again. Queue only the latest frame so scrubbing cannot build a backlog.
            bool completed = m_Seek != 0;
            if (completed)
            {
                bool ready = m_Document.TryGetSpawnAreaSnapshot(null, out var snapshot);
                if (!ready || !snapshot.IsComplete(m_Seek))
                {
                    if (Time.realtimeSinceStartup - m_Started > 5 ||
                        (ready && snapshot.requestedCommand == m_Seek &&
                         snapshot.commandStatus is PlaybackRequestStatus.Rejected or PlaybackRequestStatus.Superseded))
                        Stop("seek failed");
                    return false;
                }
                m_Seek = 0;
            }
            long ticks = m_Capture?.TargetTicks ??
                (long)frame * ImmPlayer.Exporter.ExportLayerTiming.TicksPerSecond / fps;
            if (m_TargetTicks == ticks) return true;
            m_Seek = m_Document.RequestSetTime(ticks, 0);
            if (m_Seek == 0) { Stop("seek unavailable"); return false; }
            m_TargetTicks = ticks;
            m_Started = Time.realtimeSinceStartup;
            return completed;
        }

        internal static bool TryPlace(Matrix4x4 placement, Pose local, out Pose world)
        {
            // IMM already converted handedness. Transform the two axes to
            // include reflected placements without scaling the field of view.
            world = default;
            var position = placement.MultiplyPoint3x4(local.position);
            var forward = placement.MultiplyVector(local.forward);
            var up = placement.MultiplyVector(local.up);
            float area = Vector3.Cross(forward, up).sqrMagnitude;
            if (!(area > 0) || !float.IsFinite(area) || !float.IsFinite(position.sqrMagnitude)) return false;
            world = new Pose(position, Quaternion.LookRotation(forward, up));
            return true;
        }

        private bool TryFit(Camera camera, ImmCameraLens lens, out Rect viewport)
        {
            float width = camera.targetTexture != null ? camera.targetTexture.width : Screen.width;
            float height = camera.targetTexture != null ? camera.targetTexture.height : Screen.height;
            float aspect = width * m_PreviousRect.width / (height * m_PreviousRect.height);
            viewport = Fit(m_PreviousRect, aspect, lens.Aspect);
            return lens.VerticalFovDegrees > 0 && lens.VerticalFovDegrees < 180 &&
                viewport.width > 0 && viewport.height > 0 && float.IsFinite(viewport.width + viewport.height);
        }

        internal static Rect Fit(Rect area, float screenAspect, float lensAspect)
        {
            if (!(lensAspect > 0 && screenAspect > 0) ||
                !float.IsFinite(lensAspect) || !float.IsFinite(screenAspect)) return default;
            float scale = lensAspect / screenAspect;
            var size = new Vector2(area.width * Mathf.Min(1, scale), area.height * Mathf.Min(1, 1 / scale));
            return new Rect(area.center - size * .5f, size);
        }

        internal void Stop(string error = null)
        {
            if (m_Capture != null) StopCapture(error);
            if (m_Renderer != null) m_Renderer.Release();
            if (m_Camera != null)
            {
                m_Camera.transform.SetLocalPositionAndRotation(m_PreviousPose.position, m_PreviousPose.rotation);
                m_Camera.rect = m_PreviousRect;
                m_Camera.fieldOfView = m_PreviousFov;
                if (m_AutomaticAspect) m_Camera.ResetAspect();
                else m_Camera.aspect = m_PreviousAspect;
            }
            if (!m_WasActive && m_Monitor != null)
            {
                if (m_Monitor.gameObject.activeSelf) m_Monitor.ShowInstantly(false);
                m_Monitor.transform.SetLocalPositionAndRotation(m_PreviousMonitorPose.position,
                    m_PreviousMonitorPose.rotation);
            }
            if (m_Owner != null && m_Document != null) m_Owner.UnloadDocument(m_Document);
            m_Renderer = null;
            m_Monitor = null;
            m_Camera = null;
            m_Root = null;
            m_Owner = null;
            m_Document = null;
            m_Lenses = null;
            m_Cuts = null;
            m_Seek = 0;
            m_PauseRequested = false;
            m_TargetTicks = -1;
            m_Current = -1;
            Status = error == null ? null : new { state = error };
            if (error != null) Debug.LogWarning($"[OB_IMM_CAMERA] {error}");
        }
    }
}
