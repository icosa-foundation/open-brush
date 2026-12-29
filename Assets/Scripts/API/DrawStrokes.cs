// Copyright 2021 The Open Brush Authors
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
using System.IO;
using System.Linq;
using Unity.VectorGraphics.OpenBrush;
using UnityEngine;

namespace TiltBrush
{
    public static class DrawStrokes
    {
        public static List<Stroke> DrawNestedTrList(
            IEnumerable<IEnumerable<TrTransform>> pathEnumerable,
            TrTransform tr,
            List<Color> colors = null,
            List<List<Color32?>> controlPointColors = null,
            float brushScale = 1f,
            float smoothing = 0,
            uint group = GroupManager.kIdSketchGroupTagNone,
            BrushDescriptor brush = null,
            float? brushSize = null,
            CanvasScript canvas = null,
            SketchGroupTag? groupTag = null)
        {
            var paths = pathEnumerable.ToList();
            var strokes = new List<Stroke>();
            brush ??= PointerManager.m_Instance.MainPointer.CurrentBrush;
            canvas ??= App.Scene.ActiveCanvas;
            uint time = 0;
            int pathIndex = 0;
            for (var i = 0; i < paths.Count; i++)
            {
                var color = colors == null || i >= colors.Count ?
                    App.BrushColor.CurrentColor : colors[i];
                var item = paths[i];
                if (item == null) continue;
                var path = item.ToList();
                // Single joined paths
                if (path.Count < 2) continue;
                int cpCount = path.Count - 1;
                if (smoothing > 0) cpCount *= 3; // Three control points per original vertex
                var controlPoints = new List<PointerManager.ControlPoint>(cpCount);

                for (var vertexIndex = 0; vertexIndex < path.Count - 1; vertexIndex++)
                {
                    Vector3 position = path[vertexIndex].translation;
                    Quaternion orientation = path[vertexIndex].rotation;
                    float pressure = path[vertexIndex].scale;
                    Vector3 nextPosition = path[(vertexIndex + 1) % path.Count].translation;

                    void addPoint(Vector3 pos)
                    {
                        controlPoints.Add(new PointerManager.ControlPoint
                        {
                            m_Pos = pos,
                            m_Orient = orientation,
                            m_Pressure = pressure,
                            m_TimestampMs = time++
                        });
                    }

                    float tightness;
                    if (vertexIndex == 0 || vertexIndex == path.Count - 1)
                    {
                        tightness = 0.0001f;
                    }
                    else
                    {
                        tightness = smoothing;
                    }

                    addPoint(position);
                    if (tightness > 0)
                    {
                        // smoothing controls much to pull extra vertices towards the middle
                        // 0.25 smooths corners a lot, 0.1 is tighter
                        addPoint(position + (nextPosition - position) * tightness);
                        addPoint(position + (nextPosition - position) * .5f);
                        addPoint(position + (nextPosition - position) * (1 - tightness));
                    }

                    // Add the last point if needed
                    if (vertexIndex == path.Count - 1)
                    {
                        addPoint(nextPosition);
                    }
                }

                var stroke = new Stroke
                {
                    m_Type = Stroke.Type.NotCreated,
                    m_IntendedCanvas = canvas,
                    m_BrushGuid = brush.m_Guid,
                    m_BrushScale = brushScale,
                    m_BrushSize = brushSize ?? PointerManager.m_Instance.MainPointer.BrushSizeAbsolute,
                    m_Color = color,
                    m_Seed = 0,
                    m_ControlPoints = controlPoints.ToArray(),
                    m_OverrideColors = controlPointColors?[pathIndex]?.ToList()
                };
                stroke.Group = groupTag ?? new SketchGroupTag(group);
                CommitStroke(stroke, tr, canvas, pathIndex != 0);
                strokes.Add(stroke);
                pathIndex++;
            }
            return strokes;
        }

        // Unlike a path command, this already contains the exact samples. Do
        // not resample, touch the user's brush settings or replace the seed.
        internal static void DrawPacket(StrokePacket packet)
        {
            var brush = ApiMethods.LookupBrushDescriptor(packet.Brush);
            if (brush == null) return;
            var canvas = App.Scene.ActiveCanvas;
            var stroke = new Stroke
            {
                m_Type = Stroke.Type.NotCreated,
                m_IntendedCanvas = canvas,
                m_BrushGuid = brush.m_Guid,
                m_BrushScale = packet.Scale,
                m_BrushSize = packet.Size,
                m_Color = packet.Color,
                m_Seed = packet.Seed,
                m_ControlPoints = packet.Points
            };
            CommitStroke(stroke, TrTransform.identity, canvas, false);
        }

        private static void CommitStroke(Stroke stroke, TrTransform tr, CanvasScript canvas, bool continuation)
        {
            stroke.m_ControlPointsToDrop = new bool[stroke.m_ControlPoints.Length];
            stroke.Recreate(tr, canvas);
            if (continuation) stroke.m_Flags = SketchMemoryScript.StrokeFlags.IsGroupContinue;
            SketchMemoryScript.m_Instance.MemoryListAdd(stroke);
            var undoParent = ApiManager.Instance.ActiveUndo;
            var cmd = new BrushStrokeCommand(stroke, WidgetManager.m_Instance.ActiveStencil, 123, undoParent);
            if (undoParent == null) SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
        }

        public static List<List<TrTransform>> SvgPathStringToApiPaths(string svgPathString)
        {
            var svgText = $"<svg xmlns=\"http: //www.w3.org/2000/svg\"><path d=\"{svgPathString}\"/></svg>";
            return SvgDocumentToNestedPaths(svgText).paths;
        }

        public static (List<List<TrTransform>> paths, List<Color> colors) SvgDocumentToNestedPaths(
            string svgText,
            float offsetPerPath = 0,
            bool includeColors = false
        )
        {
            svgText = _PreProcessSvg(svgText);
            var geoms = _ParseSvg(svgText);
            var svgPolyline = new List<List<TrTransform>>(geoms.Count);
            List<Color> colors = null;
            if (includeColors)
            {
                colors = new List<Color>(geoms.Count);
            }
            float offset = 0;
            for (var i = 0; i < geoms.Count; i++)
            {
                var geom = geoms[i];
                var verts = new List<TrTransform>(geom.Vertices.Length);
                for (var j = 0; j < geom.Vertices.Length; j++)
                {
                    var v = geom.Vertices[j];
                    verts.Add(TrTransform.T(new Vector3(v.x, -v.y, offset))); // SVG is Y down, Unity is Y up
                }
                svgPolyline.Add(verts);
                if (includeColors)
                {
                    colors.Add(geom.Color);
                }
                offset += offsetPerPath;
            }
            return (svgPolyline, colors);
        }

        private static string _PreProcessSvg(string svgText)
        {
            var colorString = ColorUtility.ToHtmlStringRGB(App.BrushColor.CurrentColor);
            svgText = svgText.Replace("currentcolor", $"#{colorString}", StringComparison.OrdinalIgnoreCase);
            return svgText;
        }

        private static List<VectorUtils.Geometry> _ParseSvg(string svgText, bool outlinesOnly = true, bool convexOutlinesOnly = false)
        {
            TextReader stringReader = new StringReader(svgText);
            var sceneInfo = SVGParser.ImportSVG(stringReader);
            VectorUtils.TessellationOptions tessellationOptions = new VectorUtils.TessellationOptions
            {
                StepDistance = 100.0f,
                MaxCordDeviation = 0.5f,
                MaxTanAngleDeviation = 0.1f,
                SamplingStepSize = 0.01f,
                OutlinesOnly = outlinesOnly,
                ConvexOutlinesOnly = convexOutlinesOnly,
            };
            return VectorUtils.TessellateScene(sceneInfo.Scene, tessellationOptions);
        }
    }
}
