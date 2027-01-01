// Copyright The Open Brush Authors
// Licensed under the Apache License, Version 2.0
#if OPEN_BRUSH_PICO_SPATIAL && UNITY_ANDROID && !UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using UnityEngine;

namespace TiltBrush
{
    internal static class PicoSketchVolume
    {
        // Pointer arguments are borrowed only for this call. The adapter copies the data.
        [DllImport("obribbon")]
        private static extern int OBShowSketch([In] Vector3[] positions, [In] Color32[] colors,
            int vertexCount, [In] int[] triangles, int indexCount);

        public static void Open()
        {
            var vertices = new List<Vector3>();
            var colors = new List<Color32>();
            var indices = new List<int>();
            var bounds = new Bounds();
            int batches = 0;
            Matrix4x4 toSketch = App.Scene.MainCanvas.transform.worldToLocalMatrix;
            foreach (CanvasScript canvas in App.Scene.LayerCanvases)
            {
                if (!canvas.gameObject.activeInHierarchy) { continue; }
                foreach (Batch batch in canvas.BatchManager.AllBatches())
                {
                    if (!batch.gameObject.activeInHierarchy || !batch.GetComponent<Renderer>().enabled)
                    {
                        continue;
                    }
                    Mesh mesh = batch.GetComponent<MeshFilter>().sharedMesh;
                    if (!mesh || mesh.vertexCount == 0) { continue; }
                    int[] triangles = mesh.triangles;
                    if (triangles.Length == 0) { continue; }
                    int offset = vertices.Count;
                    var transform = toSketch * batch.transform.localToWorldMatrix;
                    var points = mesh.vertices;
                    var tint = mesh.colors32;
                    for (int i = 0; i < points.Length; ++i)
                    {
                        vertices.Add(transform.MultiplyPoint3x4(points[i]));
                        colors.Add(i < tint.Length ? tint[i] : new Color32(255, 255, 255, 255));
                    }
                    foreach (int index in triangles)
                    {
                        Vector3 point = vertices[offset + index];
                        if (indices.Count == 0) { bounds = new Bounds(point, Vector3.zero); }
                        else { bounds.Encapsulate(point); }
                        indices.Add(offset + index);
                    }
                    ++batches;
                }
            }

            float diameter = bounds.size.magnitude;
            if (!(diameter > 0) || float.IsInfinity(diameter))
            {
                throw new InvalidOperationException("No visible stroke geometry");
            }
            // Fit the drawing inside a one metre volume, allowing for rotation.
            float scale = .85f / diameter;
            Vector3 center = bounds.center;
            var positions = vertices.ToArray();
            for (int i = 0; i < positions.Length; ++i)
            {
                positions[i] = (positions[i] - center) * scale;
            }
            Debug.Log($"[OBVolume] batches={batches} vertices={positions.Length} indices={indices.Count} size={bounds.size}");
            using var bridge = new AndroidJavaClass("com.unity3d.player.SpatialAdapterPlayerActivity");
            bridge.CallStatic("prepareViewer");
            int status = OBShowSketch(positions, colors.ToArray(), positions.Length,
                indices.ToArray(), indices.Count);
            if (status != 0) { throw new InvalidOperationException($"Volume upload failed ({status})"); }
            bridge.CallStatic("openViewer");
            Debug.Log("[OBVolume] requested sketch window");
        }
    }
}
#endif
