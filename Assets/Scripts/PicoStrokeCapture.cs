#if UNITY_EDITOR
using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using UnityEditor;
using UnityEngine;

namespace TiltBrush
{
    // Batch-mode fixture for a renderer which cannot load an Open Brush prefab.
    // Capture each mesh after the actual brush has tessellated its control points.
    public static class PicoStrokeCapture
    {
        private static readonly string BrushName =
            System.Environment.GetEnvironmentVariable("OB_SPATIAL_BRUSH") switch
            {
                "Wire" => "Wire",
                "Fire" => "Fire",
                "Paper" => "Paper",
                _ => "Flat"
            };

        private static void ExportPaperMaps(BrushDescriptor desc)
        {
            var material = new SerializedObject(desc).FindProperty("m_Material").objectReferenceValue as Material;
            if (!material || material != desc.Material)
                throw new InvalidDataException("Expected the standard Paper material");
            Directory.CreateDirectory("Builds/Paper");
            foreach (var slot in new[] { "_Albedo", "_Bump" })
            {
                var path = AssetDatabase.GetAssetPath(material.GetTexture(slot));
                var package = UnityEditor.PackageManager.PackageInfo.FindForAssetPath(path);
                if (package != null)
                    path = Path.Combine(package.resolvedPath, path.Substring(package.assetPath.Length + 1));
                if (Path.GetExtension(path).ToLowerInvariant() != ".png")
                    throw new InvalidDataException($"Expected a PNG for {slot}");
                File.Copy(path, $"Builds/Paper/{slot}.png", true);
            }
        }

        public static void Run()
        {
            CheckEditor();
            Directory.CreateDirectory("Builds");
            var name = string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("OB_SPATIAL_SKETCH")) ? BrushName : "Viewer";
            using var file = File.Create($"Builds/{name}.obmesh");
            Capture(file, false);
        }

        public static void Stream()
        {
            CheckEditor();
            var listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                listener.Start(1);
                var port = ((IPEndPoint)listener.LocalEndpoint).Port;
                Debug.Log($"[OBSpatialStroke] LISTEN {port}");
                if (!listener.Server.Poll(120_000_000, SelectMode.SelectRead))
                    throw new TimeoutException("No Space Pro connection");
                using var client = listener.AcceptTcpClient();
                client.NoDelay = true;
                client.ReceiveTimeout = client.SendTimeout = 20000;
                using var stream = new BufferedStream(client.GetStream(), 64 * 1024);
                Capture(stream, true);
            }
            finally { listener.Stop(); }
        }

        private static void CheckEditor()
        {
            if (!Application.isBatchMode || EditorApplication.isPlayingOrWillChangePlaymode)
                throw new InvalidOperationException("Use an idle batch editor.");
        }

        private static void Capture(Stream stream, bool waitForReceiver)
        {
            var desc = AssetDatabase.LoadAssetAtPath<BrushDescriptor>(
                $"Assets/Resources/Brushes/Basic/{BrushName}/{BrushName}.asset");
            if (!desc || !desc.m_BrushPrefab) throw new InvalidDataException($"Missing {BrushName} brush");
            if (BrushName == "Paper") ExportPaperMaps(desc);
            var previousConfig = Config.m_SingletonState;
            var previousApp = App.Instance;
            var previous = DevOptions.I;
            var root = new GameObject("Pico stroke capture");
            root.SetActive(false);
            try
            {
                // GeometryBrush reads the sketch clock even for a headless stroke.
                if (BrushName == "Wire" && !previousApp) App.Instance = root.AddComponent<App>();
                if (BrushName == "Wire" && !previousConfig) Config.m_SingletonState = root.AddComponent<Config>();
                if (!previous) DevOptions.I = root.AddComponent<DevOptions>();
                using var output = new BinaryWriter(stream, System.Text.Encoding.UTF8, true);
                output.Write(BrushName != "Flat" ? 0x334D424F : 0x324D424F); // OBM3 or OBM2
                var sketch = System.Environment.GetEnvironmentVariable("OB_SPATIAL_SKETCH");
                if (!string.IsNullOrEmpty(sketch))
                {
                    CaptureSketch(sketch, desc, root.transform, output);
                    return;
                }
                var brush = BaseBrushScript.Create(root.transform, Pose(0), desc,
                    new Color32(255, 135, 40, 255), .32f);
                if (!(brush is QuadStripBrush || brush is TubeBrush)) throw new InvalidDataException($"Unexpected {BrushName} geometry");
                var filter = brush.GetComponent<MeshFilter>();
                int frames = 0;
                for (int i = 1; i <= 96; ++i)
                {
                    brush.UpdatePosition_LS(Pose(i), .8f);
                    brush.ApplyChangesToVisuals();
                    if (WriteFrame(output, filter.sharedMesh, waitForReceiver, brush.GetNumUsedVerts())) ++frames;
                }
                brush.FinalizeSolitaryBrush();
                if (!WriteFrame(output, filter.sharedMesh, waitForReceiver) || frames == 0)
                    throw new InvalidDataException($"{BrushName} produced no triangles");
                output.Write(0);
                Debug.Log($"[OBSpatialStroke] {brush.GetType().Name} frames={frames+1} finalVertices={filter.sharedMesh.vertexCount}");
            }
            finally
            {
                Config.m_SingletonState = previousConfig;
                App.Instance = previousApp;
                DevOptions.I = previous;
                UnityEngine.Object.DestroyImmediate(root);
            }
        }

        // Exercise the real .tilt reader and brush tessellation before sending a complete
        // single-brush sketch to the isolated adapter. Never modify the saved scene pose.
        private static void CaptureSketch(string path, BrushDescriptor desc, Transform parent, BinaryWriter output)
        {
            if (BrushName != "Wire") throw new InvalidDataException("This fixture requires Wire");
            var file = new TiltFile(Path.GetFullPath(path));
            using var json = new StreamReader(file.GetReadStream(TiltFile.FN_METADATA));
            var metadata = Newtonsoft.Json.Linq.JObject.Parse(json.ReadToEnd());
            var brushes = metadata["BrushIndex"].ToObject<Guid[]>();
            using var data = file.GetReadStream(TiltFile.FN_SKETCH);
            var strokes = SketchWriter.GetStrokes(data, brushes, false, -1, 0);
            var parts = new System.Collections.Generic.List<CombineInstance>();
            var combined = new Mesh();
            try
            {
                foreach (var stroke in strokes)
                {
                    if (stroke.m_BrushGuid != desc.UniqueName || stroke.m_ControlPoints.Length < 2)
                        throw new InvalidDataException($"Unexpected stroke {parts.Count}");
                    TrTransform Pose(PointerManager.ControlPoint cp) =>
                        TrTransform.TRS(cp.m_Pos, cp.m_Orient, stroke.m_BrushScale);
                    var points = stroke.m_ControlPoints;
                    var brush = BaseBrushScript.Create(parent, Pose(points[0]), desc, stroke.m_Color, stroke.m_BrushSize);
                    brush.SetStrokeData(stroke);
                    for (int i = 1; i < points.Length; ++i)
                        brush.UpdatePosition_LS(Pose(points[i]), points[i].m_Pressure);
                    brush.ApplyChangesToVisuals();
                    brush.FinalizeSolitaryBrush();
                    var mesh = brush.GetComponent<MeshFilter>().sharedMesh;
                    if (mesh && mesh.vertexCount > 0)
                        parts.Add(new CombineInstance { mesh = mesh, transform = brush.transform.localToWorldMatrix });
                }
                combined.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                combined.CombineMeshes(parts.ToArray());
                combined.RecalculateBounds();
                if (combined.vertexCount > ushort.MaxValue || !WriteFrame(output, combined, false))
                    throw new InvalidDataException("Sketch does not fit a single probe mesh");
                output.Write(0);
                Debug.Log($"[OBVolumeViewer] strokes={strokes.Count} parts={parts.Count} vertices={combined.vertexCount} bounds={combined.bounds}");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(combined);
            }
        }


        private static TrTransform Pose(int i)
        {
            float t = i / 96f;
            var pose = TrTransform.identity;
            pose.translation = new Vector3(4f*t-2f, .68f*Mathf.Sin(t*2*Mathf.PI), .15f*Mathf.Sin(t*4*Mathf.PI));
            return pose;
        }

        private static bool WriteFrame(BinaryWriter writer, Mesh mesh, bool waitForReceiver, int used = -1)
        {
            if (!mesh || mesh.vertexCount == 0 || mesh.subMeshCount == 0) return false;
            int[] indices = mesh.triangles;
            if (indices.Length == 0) return false;
            var positions = mesh.vertices;
            var colors = mesh.colors32;
            var uv = mesh.uv;
            var normals = mesh.normals;
            var tangents = BrushName != "Flat" ? mesh.tangents : null;
            // QuadStripBrush keeps a full scratch mesh until finalization. Its triangle list
            // uses one index per live vertex (see QuadStripBrush.DebugGetGeometry).
            int count = used < 0 ? positions.Length : used;
            if (count == 0) return false;
            int indexCount = BrushName == "Wire" ? indices.Length : count;
            if (count > positions.Length || indexCount > indices.Length || indexCount % 3 != 0 ||
                count > ushort.MaxValue || colors.Length != positions.Length ||
                uv.Length != positions.Length || normals.Length != positions.Length) throw new InvalidDataException($"Unexpected {BrushName} layout");
            writer.Write(count);
            writer.Write(indexCount);
            for (int i = 0; i < count; ++i)
            {
                var p = positions[i] / App.METERS_TO_UNITS;
                writer.Write(p.x);
                writer.Write(p.y);
                writer.Write(-p.z);
                writer.Write(colors[i].r);
                writer.Write(colors[i].g);
                writer.Write(colors[i].b);
                writer.Write(colors[i].a);
                writer.Write(uv[i].x);
                writer.Write(uv[i].y);
                writer.Write(normals[i].x);
                writer.Write(normals[i].y);
                writer.Write(-normals[i].z);
                if (tangents != null)
                {
                    writer.Write(tangents[i].x);
                    writer.Write(tangents[i].y);
                    writer.Write(-tangents[i].z);
                    writer.Write(-tangents[i].w);
                }
            }
            for (int i = 0; i < indexCount; i += 3)
            {
                writer.Write(checked((ushort)indices[i]));
                writer.Write(checked((ushort)indices[i+2]));
                writer.Write(checked((ushort)indices[i+1]));
            }
            if (waitForReceiver)
            {
                writer.Flush();
                if (writer.BaseStream.ReadByte() != 1)
                    throw new IOException("RawMesh submission was not acknowledged");
            }
            return true;
        }
    }
}
#endif
