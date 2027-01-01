// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using Unity.VectorGraphics.OpenBrush;
using UnityEngine;

namespace TiltBrush
{
    internal static class BlocksSvgImport
    {
        internal static bool IsSvg(GrabWidget item) => item switch
        {
            ImageWidget image => image.ReferenceImage?.FilePath?.EndsWith(".svg", StringComparison.OrdinalIgnoreCase) == true,
            ModelWidget model => model.Model?.SvgSceneInfo.Scene?.Root != null,
            _ => false
        };

        internal static IEnumerable<MMesh> Convert(GrabWidget item, PeltzerFile destination, HashSet<int> reserved)
        {
            var image = item as ImageWidget;
            var scene = image != null ? image.ReferenceImage.GetOrLoadSvgScene() :
                ((ModelWidget)item).Model.SvgSceneInfo;
            var options = new RuntimeSVGImporter().GenerateTessellationOptions(scene);
            var geometry = VectorUtils.TessellateScene(scene.Scene, options, scene.NodeOpacity);
            var transform = image != null ? FitImage(geometry) : SvgMeshReader.SvgToModel;
            var tint = image != null ? image.ImageColor : Color.white;

            // Tessellation emits fills and outlined strokes in drawing order. Keep their
            // topology separate even where outlines of different colours coincide.
            foreach (var part in geometry)
            {
                if (part.Indices.Length == 0) continue;
                Color color = part.Color * tint;
                if (part.Fill is GradientFill gradient) color *= Midpoint(gradient.Stops);
                if (color.a <= 0) continue;

                var points = new Vector3[part.Vertices.Length];
                for (int i = 0; i < points.Length; ++i)
                    points[i] = transform.MultiplyPoint3x4(part.WorldTransform * part.Vertices[i]);

                // Match the front of the local XY plane after SVG and widget axis flips.
                var indices = new int[part.Indices.Length];
                for (int i = 0; i < indices.Length; i += 3)
                {
                    int a = part.Indices[i], b = part.Indices[i + 1], c = part.Indices[i + 2];
                    if (Vector3.Cross(points[b] - points[a], points[c] - points[a]).z > 0) (b, c) = (c, b);
                    indices[i] = a;
                    indices[i + 1] = b;
                    indices[i + 2] = c;
                }

                PeltzerFinish? finish = color.a < 1f ? new PeltzerFinish(false, true, 0, .5f, color.a) : null;
                var paint = BlocksModelImporter.PaintMaterial(destination, color, reserved, finish: finish);
                var mesh = BlocksPolygonImport.Convert(points, new[] { (indices, paint.materialId) });
                if (mesh == null) continue;
                if (reserved.Add(paint.materialId)) destination.materials.Add(paint);
                yield return mesh;
            }
        }

        private static Matrix4x4 FitImage(List<VectorUtils.Geometry> geometry)
        {
            // The image importer fits the tight drawing bounds (including strokes) to a
            // unit quad with Y flipped. The quad transform already includes aspect and size.
            var min = Vector2.positiveInfinity;
            var max = Vector2.negativeInfinity;
            foreach (var part in geometry)
            {
                if (part.Indices.Length == 0) continue;
                foreach (var vertex in part.Vertices)
                {
                    var point = part.WorldTransform * vertex;
                    min = Vector2.Min(min, point);
                    max = Vector2.Max(max, point);
                }
            }
            var size = max - min;
            if (size.x <= 0 || size.y <= 0) throw new InvalidOperationException("Empty SVG image.");
            return Matrix4x4.Scale(new Vector3(1f / size.x, -1f / size.y, 1)) *
                Matrix4x4.Translate(-(min + max) * .5f);
        }

        // Blocks paint has one colour per face.
        private static Color Midpoint(GradientStop[] stops)
        {
            if (stops == null || stops.Length == 0) return Color.white;
            for (int i = 0; i < stops.Length; ++i)
            {
                if (stops[i].StopPercentage < .5f) continue;
                if (i == 0) return stops[i].Color;
                float t = Mathf.InverseLerp(stops[i - 1].StopPercentage, stops[i].StopPercentage, .5f);
                return Color.Lerp(stops[i - 1].Color, stops[i].Color, t);
            }
            return stops[stops.Length - 1].Color;
        }
    }
}
