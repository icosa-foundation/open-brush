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

        // ThumbnailCameraTransformInRoomSpace persists the pose but not the FOV.
        // The save icon is square. Use the author's intended camera axes and
        // the Open Brush default lens, independent of this device's preferences.
        private const int GridSize = 20;
        private static readonly float HalfView = Mathf.Tan(CameraConfig.kFovDefault * Mathf.Deg2Rad * .5f);

        private static bool TryGetThumbnailView(out Matrix4x4 view)
        {
            view = App.Scene.MainCanvas.transform.worldToLocalMatrix;
            var thumbnail = SaveLoadScript.m_Instance.LastThumbnail_SS;
            if (!thumbnail.HasValue) { return false; }
            var pose = thumbnail.Value;
            float norm = Quaternion.Dot(pose.rotation, pose.rotation);
            if (!(norm > 1e-8f) || !float.IsFinite(norm) ||
                !float.IsFinite(pose.translation.sqrMagnitude)) { return false; }

            // LastThumbnail_SS is already relative to the scene, not to MainCanvas.
            // Keep +Z forward here; the PICO mesh bridge converts handedness.
            view = Matrix4x4.Rotate(Quaternion.Inverse(pose.rotation.normalized))
                * Matrix4x4.Translate(-pose.translation) * App.Scene.transform.worldToLocalMatrix;
            return true;
        }

        private static void RecordDepth(List<float>[] cells, Vector3 point)
        {
            if (point.z <= 0) { return; }
            float halfWidth = point.z * HalfView;
            if (Mathf.Abs(point.x) >= halfWidth || Mathf.Abs(point.y) >= halfWidth) { return; }
            int x = Mathf.Min(GridSize - 1, (int)((point.x / halfWidth + 1) * (GridSize / 2)));
            int y = Mathf.Min(GridSize - 1, (int)((point.y / halfWidth + 1) * (GridSize / 2)));
            (cells[y * GridSize + x] ??= new List<float>()).Add(point.z);
        }

        private static float SubjectDepth(List<float>[] cells)
        {
            // One vote per occupied patch of the image, not per control point.
            // Use a near percentile so a stray foreground point cannot dominate
            // a busy cell. Prefer the central subject over scenery at the edges.
            var votes = new List<float>();
            for (int i = 0; i < cells.Length; ++i)
            {
                var depths = cells[i];
                if (depths == null) { continue; }
                depths.Sort();
                float depth = depths[depths.Count / 5];
                float x = (i % GridSize + .5f) * 2 / GridSize - 1;
                float y = (i / GridSize + .5f) * 2 / GridSize - 1;
                float radiusSquared = x * x + y * y;
                int weight = radiusSquared < .04f ? 16 : radiusSquared < .16f ? 4 : 1;
                for (int j = 0; j < weight; ++j) { votes.Add(depth); }
            }
            if (votes.Count == 0) { return 0; }
            votes.Sort();
            return (votes[(votes.Count - 1) / 2] + votes[votes.Count / 2]) * .5f;
        }

        public PicoSketchVolume()
        {
            // Compute once from all loaded control points, including undrawn strokes.
            bool hasCamera = TryGetThumbnailView(out Matrix4x4 view);
            var cells = new List<float>[GridSize * GridSize];
            var bounds = new Bounds();
            bool started = false;
            foreach (Stroke stroke in SketchMemoryScript.m_Instance.GetMemoryList)
            {
                var canvas = stroke.m_IntendedCanvas ?? App.ActiveCanvas;
                if (!canvas.gameObject.activeInHierarchy || stroke.m_ControlPoints == null) { continue; }
                var matrix = view * canvas.transform.localToWorldMatrix;
                foreach (var point in stroke.m_ControlPoints)
                {
                    Vector3 pos = matrix.MultiplyPoint3x4(point.m_Pos);
                    if (!float.IsFinite(pos.sqrMagnitude)) { continue; }
                    if (!started) { bounds = new Bounds(pos, Vector3.zero); started = true; }
                    else { bounds.Encapsulate(pos); }
                    if (hasCamera) { RecordDepth(cells, pos); }
                }
            }
            if (!started) { throw new InvalidOperationException("No finite stroke bounds"); }

            float depth = SubjectDepth(cells);
            if (depth > 1e-5f)
            {
                // At the subject plane the saved view fills the one-metre window.
                // Preserve perspective cues by scaling all three axes uniformly.
                // PICO clips geometry outside the window. Do not recenter on it.
                float scale = 1f / (2 * depth * HalfView);
                m_Fit = Matrix4x4.Scale(Vector3.one * scale)
                    * Matrix4x4.Translate(Vector3.back * depth) * view;
                Debug.Log($"[OBVolume] thumbnail depth={depth} scale={scale} bounds={bounds.size}");
            }
            else
            {
                float scale = .94f / Mathf.Max(.01f, bounds.size.x, bounds.size.y, bounds.size.z);
                m_Fit = Matrix4x4.Scale(Vector3.one * scale) * Matrix4x4.Translate(-bounds.center) * view;
                Debug.Log($"[OBVolume] no thumbnail subject, bounds fit scale={scale}");
            }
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
