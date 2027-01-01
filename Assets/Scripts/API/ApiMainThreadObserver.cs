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
using System.Collections.Generic;
using System.Linq;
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
    private static volatile ModelQuerySnapshot[] m_ModelSnapshots = Array.Empty<ModelQuerySnapshot>();
    private float m_NextQualityStatusUpdate;
    private float m_NextModelSnapshotUpdate;
    public static string QualityStatus => m_QualityStatus;
    [NonSerialized] public StatusTypes m_Status;
    [NonSerialized] public Vector3 SpectatorCamPosition;
    [NonSerialized] public Vector3 SpectatorCamTargetPosition;
    [NonSerialized] public Quaternion SpectatorCamRotation;

    public Transform SpectatorCamTarget;

    void Awake()
    {
        m_Instance = this;
        m_ModelSnapshots = Array.Empty<ModelQuerySnapshot>();
    }

    public static ApiMainThreadObserver Instance => m_Instance;

    private sealed class ModelQuerySnapshot
    {
        public readonly string Playback;
        public readonly string Viewpoints;

        public ModelQuerySnapshot(ModelPlaybackController playback)
        {
            Playback = ApiMethods.GetModelPlaybackSnapshot(playback);
            Viewpoints = ApiMethods.GetModelViewpointsSnapshot(playback);
        }
    }

    public static string GetModelQuery(int index, bool viewpoints)
    {
        // Read one published array so the count and contents belong to the same
        // snapshot. No Unity objects are accessed on the HTTP listener thread.
        var snapshots = m_ModelSnapshots;
        return ApiMethods.InvokeModelPlayback(() =>
        {
            var snapshot = snapshots[ApiMethods.NormalizeModelPlaybackIndex(index, snapshots.Length)];
            return viewpoints ? snapshot.Viewpoints : snapshot.Playback;
        });
    }

    void LateUpdate()
    {
        if (Time.unscaledTime < m_NextModelSnapshotUpdate) return;
        var widgets = WidgetManager.m_Instance;
        PublishModelSnapshots(widgets != null
            ? widgets.ActiveModelWidgets.Select(model => model.WidgetScript.Playback)
            : Enumerable.Empty<ModelPlaybackController>());
        m_NextModelSnapshotUpdate = Time.unscaledTime + 0.1f;
    }

    internal static void PublishModelSnapshots(IEnumerable<ModelPlaybackController> models)
    {
        var snapshots = models.Select(model => new ModelQuerySnapshot(model)).ToArray();
        // Publish only after the entire snapshot is populated. Readers keep the
        // previous immutable array while the main thread builds its replacement.
        m_ModelSnapshots = snapshots;
    }

    void Update()
    {
        // HTTP handlers run off the main thread. Publish a recent snapshot so they
        // can return quality information without calling Unity rendering APIs.
        if (Time.unscaledTime >= m_NextQualityStatusUpdate)
        {
            m_QualityStatus = ApiMethods.GetQualityLevel();
            m_NextQualityStatusUpdate = Time.unscaledTime + 1f;
        }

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

}
