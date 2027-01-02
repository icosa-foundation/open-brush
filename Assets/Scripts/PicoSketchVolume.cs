// Copyright The Open Brush Authors
// Licensed under the Apache License, Version 2.0
#if OPEN_BRUSH_PICO_SPATIAL && UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace TiltBrush
{
    // A playback owns one stable placement and a set of independently replaceable meshes.
    internal sealed class PicoSketchVolume
    {
        [DllImport("obribbon")]
        private static extern int OBUpdateSketch([In] Vector3[] positions, [In] Color32[] colors,
            int vertexCount, [In] int[] triangles, int indexCount, [In] int[] changes,
            int changeCount, int reset);

        private readonly Dictionary<Batch, int> m_Slots = new Dictionary<Batch, int>();
        private readonly Dictionary<Batch, int> m_Uploaded = new Dictionary<Batch, int>();
        private readonly List<Vector3> m_Positions = new List<Vector3>();
        private readonly List<Color32> m_Colors = new List<Color32>();
        private readonly List<int> m_Indices = new List<int>();
        private readonly List<int> m_Changes = new List<int>();
        private readonly Matrix4x4 m_Fit;
        private bool m_HasTip;
        private int m_Frames;
        private float m_NextSample;

        private static Matrix4x4 GetVolumeFromWorld()
        {
            Transform canvas = App.Scene.MainCanvas.transform;
            var thumbnail = SaveLoadScript.m_Instance.LastThumbnail_SS;
            if (!thumbnail.HasValue) { return canvas.worldToLocalMatrix; }

            // Match GenerateReplacementSaveIcon. The thumbnail is in scene space,
            // so include the saved scene rotation even when the canvas is rotated.
            Quaternion camera = App.Scene.Pose.rotation * thumbnail.Value.rotation;
            float norm = Quaternion.Dot(camera, camera);
            if (!(norm > 1e-8f) || float.IsInfinity(norm))
            {
                Debug.LogWarning("[OBVolume] invalid thumbnail rotation, using canvas axes");
                return canvas.worldToLocalMatrix;
            }

            // Only match the camera axes. The user controls viewing distance,
            // and the fitted bounds below replace the thumbnail's framing.
            Quaternion orient = Quaternion.Inverse(camera.normalized) * canvas.rotation;
            Debug.Log($"[OBVolume] thumbnail orientation={orient:F4}");
            return Matrix4x4.Rotate(orient) * canvas.worldToLocalMatrix;
        }

        public PicoSketchVolume()
        {
            // The reader has already populated all control points. Fit once, including
            // layers, before the first batch exists. Never refit as the drawing grows.
            Matrix4x4 toVolume = GetVolumeFromWorld();
            var bounds = new Bounds();
            bool started = false;
            foreach (Stroke stroke in SketchMemoryScript.m_Instance.GetMemoryList)
            {
                var canvas = stroke.m_IntendedCanvas ?? App.ActiveCanvas;
                if (!canvas.gameObject.activeInHierarchy || stroke.m_ControlPoints == null) { continue; }
                var matrix = toVolume * canvas.transform.localToWorldMatrix;
                foreach (var point in stroke.m_ControlPoints)
                {
                    Vector3 pos = matrix.MultiplyPoint3x4(point.m_Pos);
                    if (!started) { bounds = new Bounds(pos, Vector3.zero); started = true; }
                    else { bounds.Encapsulate(pos); }
                }
            }
            float diameter = bounds.size.magnitude;
            if (!started || float.IsNaN(diameter) || float.IsInfinity(diameter))
            {
                throw new InvalidOperationException("No finite stroke bounds");
            }
            float scale = .85f / Mathf.Max(.01f, diameter);
            m_Fit = Matrix4x4.Scale(Vector3.one * scale) * Matrix4x4.Translate(-bounds.center) * toVolume;
            Debug.Log($"[OBVolume] fixed bounds={bounds.size} scale={scale}");
        }

        private bool Append(int slot, MeshFilter filter)
        {
            var mesh = filter ? filter.sharedMesh : null;
            if (!mesh || !mesh.isReadable || mesh.vertexCount == 0) { return false; }
            int[] triangles = mesh.triangles;
            if (triangles.Length == 0) { return false; }
            var transform = m_Fit * filter.transform.localToWorldMatrix;
            var points = mesh.vertices;
            var tint = mesh.colors32;
            for (int i = 0; i < points.Length; ++i)
            {
                m_Positions.Add(transform.MultiplyPoint3x4(points[i]));
                m_Colors.Add(i < tint.Length ? tint[i] : new Color32(255, 255, 255, 255));
            }
            // Indices stay local to this mesh. A triple with zero counts hides a slot.
            m_Changes.Add(slot);
            m_Changes.Add(points.Length);
            m_Changes.Add(triangles.Length);
            m_Indices.AddRange(triangles);
            return true;
        }

        public void Sample(bool final)
        {
            if (!final && Time.unscaledTime < m_NextSample) { return; }
            m_NextSample = Time.unscaledTime + .1f;
            m_Positions.Clear();
            m_Colors.Clear();
            m_Indices.Clear();
            m_Changes.Clear();

            foreach (CanvasScript canvas in App.Scene.LayerCanvases)
            {
                if (!canvas.gameObject.activeInHierarchy) { continue; }
                foreach (Batch batch in canvas.BatchManager.AllBatches())
                {
                    if (!batch.gameObject.activeInHierarchy || !batch.GetComponent<Renderer>().enabled)
                    {
                        continue;
                    }
                    if (m_Uploaded.TryGetValue(batch, out int stamp) && stamp == batch.LastMeshUpdate)
                    {
                        continue;
                    }
                    if (!m_Slots.TryGetValue(batch, out int slot))
                    {
                        slot = m_Slots.Count + 1;
                        m_Slots.Add(batch, slot);
                    }
                    if (Append(slot, batch.GetComponent<MeshFilter>()))
                    {
                        m_Uploaded[batch] = batch.LastMeshUpdate;
                    }
                }
            }

            // Slot zero is transient. Clear it in the same update as its finalized batch.
            var brush = final ? null : PointerManager.m_Instance.GetPointer(
                InputManager.ControllerName.Brush).CurrentBrushScript;
            bool tip = brush && brush.gameObject.activeInHierarchy && Append(0, brush.GetComponent<MeshFilter>());
            if (!tip && m_HasTip) { m_Changes.Add(0); m_Changes.Add(0); m_Changes.Add(0); }
            m_HasTip = tip;

            if (m_Changes.Count > 0)
            {
                using var bridge = new AndroidJavaClass("com.unity3d.player.SpatialAdapterPlayerActivity");
                if (m_Frames == 0) { bridge.CallStatic("prepareViewer"); }
                int status = OBUpdateSketch(m_Positions.ToArray(), m_Colors.ToArray(), m_Positions.Count,
                    m_Indices.ToArray(), m_Indices.Count, m_Changes.ToArray(), m_Changes.Count / 3,
                    m_Frames == 0 ? 1 : 0);
                if (status != 0) { throw new InvalidOperationException($"Volume upload failed ({status})"); }
                if (++m_Frames == 1) { bridge.CallStatic("openViewer"); }
                if (m_Frames <= 3 || m_Frames % 50 == 0)
                {
                    Debug.Log($"[OBVolume] frame={m_Frames} final={final} batches={m_Uploaded.Count} tip={tip} changedIndices={m_Indices.Count}");
                }
            }
            if (final)
            {
                if (m_Uploaded.Count == 0) { throw new InvalidOperationException("No visible batches"); }
                Debug.Log($"[OBVolume] completed frames={m_Frames} batches={m_Uploaded.Count}");
            }
        }
    }
}
#endif
