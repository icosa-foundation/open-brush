// Copyright 2022 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using TiltBrush;
using UnityEngine;

public class ApiMainThreadObserver : MonoBehaviour
{

    public enum StatusTypes
    {
        Dormant,
        Requested,
        Ready,
    }

    private static ApiMainThreadObserver m_Instance;
    private static volatile string m_QualityStatus = "Quality status is not available yet.";
    private float m_NextQualityStatusUpdate;
    public static string QualityStatus => m_QualityStatus;
    [NonSerialized] public StatusTypes m_Status;
    [NonSerialized] public Vector3 SpectatorCamPosition;
    [NonSerialized] public Vector3 SpectatorCamTargetPosition;
    [NonSerialized] public Quaternion SpectatorCamRotation;

    public Transform SpectatorCamTarget;

    void Awake()
    {
        m_Instance = this;
    }

    public static ApiMainThreadObserver Instance => m_Instance;

    void Update()
    {
        // HTTP handlers run off the main thread. Publish a recent snapshot so they
        // can return quality information without calling Unity rendering APIs.
        if (Time.unscaledTime >= m_NextQualityStatusUpdate)
        {
            m_QualityStatus = ApiMethods.GetQualityLevel();
            m_NextQualityStatusUpdate = Time.unscaledTime + 1f;
        }

        UpdateAnimationStatus();

        // if (m_Status == StatusTypes.Requested)
        // {
        var spectator = SketchControlsScript.m_Instance.GetDropCampWidget();
        var spectatorTr = spectator.transform;
        SpectatorCamPosition = spectatorTr.position;
        SpectatorCamRotation = spectatorTr.rotation;
        SpectatorCamTargetPosition = SpectatorCamTarget.position;
        //     m_Status = StatusTypes.Ready;
        // }

    }

    // HTTP queries run on a worker thread. Publish an immutable snapshot and
    // serialize only when requested. An idle playhead creates no new snapshots.
    internal static volatile object AnimationStatus;
    private float m_NextAnimationUpdate;
    private (TiltBrush.FrameAnimation.AnimationUI_Manager, int, int, CanvasScript, bool, bool, object, object) m_LastAnimation;

    private void UpdateAnimationStatus()
    {
        if (Time.unscaledTime < m_NextAnimationUpdate) return;
        m_NextAnimationUpdate = Time.unscaledTime + 0.1f;
        var manager = App.Scene?.animationUI_manager;
        if (manager == null || manager.Timeline == null || manager.Timeline.Count == 0 ||
            manager.GetTimelineLength() == 0)
        {
            AnimationStatus = null;
            m_LastAnimation = default;
            return;
        }
        var state = (manager, manager.TimelineRevision, manager.FrameOn, App.Scene.ActiveCanvas,
            manager.IsPlaying, manager.IsScrubbing, manager.CameraPreview?.Status, manager.CameraPreview?.CaptureStatus);
        if (AnimationStatus != null && state == m_LastAnimation) return;
        AnimationStatus = ApiMethods.CaptureAnimationStatus(manager);
        m_LastAnimation = state;
    }

    private void OnDisable()
    {
        if (m_Instance == this) AnimationStatus = null;
    }

}
