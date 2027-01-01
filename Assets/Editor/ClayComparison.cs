// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Debug = UnityEngine.Debug;
using LabStroke = TiltBrush.ClayField.Stroke;

namespace TiltBrush
{
    public sealed class ClayComparison : EditorWindow
    {
        const string AssetPath = "Assets/Resources/X/Brushes/Clay/Clay";
        static readonly string[] Labels = { "A   Separate", "B   Blended normals", "C   Fused" };
        readonly Mesh[] m_Meshes = new Mesh[3];
        readonly double[] m_Times = new double[3];
        Material m_Material;
        RenderTexture m_Preview;
        float m_Blend = .18f, m_Reach = .14f, m_Detail = 1, m_Print = .8f;
        float m_Yaw, m_Pitch, m_Zoom = 1;
        // Fixed spacing keeps surface quality comparable when a stroke changes canvas.
        const float CellSize = .042f;
        enum Fixture { Joins, Coil, Character, OneGroup, TwoLayers, GroupAcrossLayers, PartialGroup }
        Fixture m_Example;
        bool m_Dirty = true;
        static readonly string[] Examples =
        {
            "Joins", "Coil", "Character", "One group", "Two layers", "Group across layers", "Partial group"
        };

        [MenuItem("Open Brush/Clay comparison")]
        static void Open()
        {
            var window = GetWindow<ClayComparison>("Clay comparison");
            window.minSize = new Vector2(720, 405);
        }

        static LabStroke Curve(Func<float, Vector3> point, int count, float radius, Color32 color,
            ulong canvas = 0, SketchGroupTag group = default)
        {
            var points = new Vector3[count + 1];
            for (int i = 0; i <= count; ++i) { points[i] = point((float)i / count); }
            return new LabStroke(points, radius, color, canvas, group);
        }

        static List<LabStroke> Example(Fixture example)
        {
            var coral = new Color32(233, 119, 89, 255);
            var ochre = new Color32(249, 185, 84, 255);
            var teal = new Color32(71, 176, 167, 255);
            var strokes = new List<LabStroke>();
            if (example != Fixture.Coil && example != Fixture.Character)
            {
                // Same curves in every join comparison. Only the stroke metadata changes.
                bool split = example == Fixture.TwoLayers || example == Fixture.GroupAcrossLayers;
                bool grouped = example == Fixture.OneGroup || example == Fixture.GroupAcrossLayers ||
                    example == Fixture.PartialGroup;
                SketchGroupTag group = grouped ? new GroupManager().NewUnusedGroup() : SketchGroupTag.None;
                strokes.Add(Curve(t => new Vector3(1.94f * t - .97f, -.31f + .25f * Mathf.Cos(5 * t), 0),
                    32, .29f, coral, group: group));
                strokes.Add(Curve(t => new Vector3(-.63f + .42f * t, .77f - 1.18f * t, -.06f),
                    18, .235f, coral, split ? 1UL : 0UL, example == Fixture.PartialGroup ? SketchGroupTag.None : group));
                strokes.Add(Curve(t => new Vector3(.88f - .96f * t, .84f - 1.42f * t, -.26f),
                    24, .21f, ochre, group: group));
            }
            else if (example == Fixture.Coil)
            {
                for (int j = 0; j < 3; ++j)
                {
                    int turn = j;
                    strokes.Add(Curve(t =>
                    {
                        float angle = (t + turn) * Mathf.PI * 2;
                        float r = .16f + .30f * (turn + t);
                        return new Vector3(r * Mathf.Cos(angle), r * Mathf.Sin(angle), .07f * Mathf.Sin(angle * 2));
                    }, 48, .163f, teal));
                }
            }
            else
            {
                strokes.Add(Curve(t => new Vector3(0, -.30f + .42f * t, 0), 8, .64f, teal));
                for (int j = -1; j <= 1; j += 2)
                {
                    int side = j;
                    strokes.Add(Curve(t => new Vector3(side * (.22f + .24f * t), .32f + .76f * t, 0),
                        12, .204f, teal));
                    strokes.Add(Curve(t => new Vector3(side * .24f, .09f + .035f * t, -.58f),
                        1, .088f, new Color32(55, 41, 54, 255)));
                }
                strokes.Add(Curve(t => new Vector3(.10f * t - .05f, -.115f, -.65f), 2, .09f, coral));
            }
            return strokes;
        }

        void Build()
        {
            if (!m_Material)
            {
                Material source = AssetDatabase.LoadAssetAtPath<Material>($"{AssetPath}.mat");
                m_Material = new Material(source) { hideFlags = HideFlags.HideAndDontSave };
                m_Material.SetFloat("_Studio", 1);
            }
            var strokes = Example(m_Example);
            for (int i = 0; i < 3; ++i)
            {
                if (m_Meshes[i]) { DestroyImmediate(m_Meshes[i]); }
                var timer = Stopwatch.StartNew();
                m_Meshes[i] = ClayField.Build(strokes, m_Blend, m_Reach, (ClayField.Surface)i, CellSize);
                m_Times[i] = timer.Elapsed.TotalMilliseconds;
            }
            m_Dirty = true;
        }

        void Render(int side)
        {
            if (!m_Preview || m_Preview.height != side)
            {
                if (m_Preview) { DestroyImmediate(m_Preview); }
                m_Preview = new RenderTexture(side * 3, side, 24, RenderTextureFormat.ARGB32)
                { hideFlags = HideFlags.HideAndDontSave, antiAliasing = 4 };
                m_Preview.Create();
            }
            m_Material.SetFloat("_Detail", m_Detail);
            m_Material.SetFloat("_Prints", m_Print);
            var view = Matrix4x4.TRS(new Vector3(0, 0, -4), Quaternion.identity, new Vector3(1, 1, -1));
            float span = 1.42f / m_Zoom;
            var projection = Matrix4x4.Ortho(-span, span, -span, span, .1f, 10);
            var rotation = Matrix4x4.Rotate(Quaternion.Euler(m_Pitch, m_Yaw, 0));
            using (var cb = new CommandBuffer { name = "Clay comparison" })
            {
                cb.SetRenderTarget(m_Preview);
                cb.ClearRenderTarget(true, true, new Color(.145f, .154f, .19f, 1));
                cb.SetViewProjectionMatrices(view, projection);
                for (int i = 0; i < 3; ++i)
                {
                    cb.SetViewport(new Rect(side * i, 0, side, side));
                    cb.DrawMesh(m_Meshes[i], rotation, m_Material, 0, 0);
                }
                Graphics.ExecuteCommandBuffer(cb);
            }
            m_Dirty = false;
        }

        void OnGUI()
        {
            var example = (Fixture)GUILayout.Toolbar((int)m_Example, Examples);
            if (example != m_Example || !m_Meshes[0])
            {
                m_Example = example;
                Build();
            }
            EditorGUILayout.BeginHorizontal();
            m_Blend = EditorGUILayout.Slider("Blend width", m_Blend, 0, .35f);
            m_Reach = EditorGUILayout.Slider("AO reach", m_Reach, 0, .35f);
            if (GUILayout.Button("Rebuild", GUILayout.Width(90))) { Build(); }
            EditorGUILayout.EndHorizontal();
            EditorGUI.BeginChangeCheck();
            EditorGUILayout.BeginHorizontal();
            m_Detail = EditorGUILayout.Slider("Thumb pressure", m_Detail, 0, 2);
            m_Print = EditorGUILayout.Slider("Ridges", m_Print, 0, 2);
            if (GUILayout.Button("Reset view", GUILayout.Width(90)))
            {
                m_Pitch = m_Yaw = 0;
                m_Zoom = 1;
                m_Dirty = true;
            }
            EditorGUILayout.EndHorizontal();
            if (EditorGUI.EndChangeCheck()) { m_Dirty = true; }
            EditorGUILayout.BeginHorizontal();
            GUILayout.Label("Fusion follows layer, then group or RGB.", EditorStyles.miniLabel);
            GUILayout.Label("Rebuild after changing blend or AO. Drag to rotate, scroll to zoom.", EditorStyles.miniLabel);
            EditorGUILayout.EndHorizontal();
            int side = Mathf.Max(1, Mathf.FloorToInt(Mathf.Min(position.width / 3, position.height - 133)));
            Rect rect = GUILayoutUtility.GetRect(side * 3, side);
            rect.x = (position.width - side * 3) * .5f;
            rect.width = side * 3;
            Event e = Event.current;
            if (rect.Contains(e.mousePosition))
            {
                if (e.type == EventType.MouseDrag)
                {
                    m_Yaw -= e.delta.x;
                    m_Pitch += e.delta.y;
                    m_Dirty = true;
                    e.Use();
                    Repaint();
                }
                else if (e.type == EventType.ScrollWheel)
                {
                    m_Zoom = Mathf.Clamp(m_Zoom * Mathf.Exp(-e.delta.y * .04f), .5f, 4);
                    m_Dirty = true;
                    e.Use();
                    Repaint();
                }
            }
            if (e.type != EventType.Repaint) { return; }
            if (m_Dirty || !m_Preview || m_Preview.height != side) { Render(side); }
            GUI.DrawTexture(rect, m_Preview);
            for (int i = 0; i < 3; ++i)
            {
                var label = new Rect(rect.x + i * side, rect.yMax + 3, side, 20);
                GUI.Label(label, Labels[i], EditorStyles.centeredGreyMiniLabel);
                label.y += 18;
                GUI.Label(label, $"{m_Meshes[i].vertexCount:N0} vertices    {m_Times[i]:F1} ms",
                    EditorStyles.centeredGreyMiniLabel);
            }
        }

        void OnDisable()
        {
            foreach (Mesh mesh in m_Meshes) { if (mesh) { DestroyImmediate(mesh); } }
            if (m_Material) { DestroyImmediate(m_Material); }
            if (m_Preview) { DestroyImmediate(m_Preview); }
        }

        // Control for partition count by also comparing identical single-colour
        // meshes with and without a group. Run only after the captures warm up.
        void MeasureGroups()
        {
            var plain = Example(Fixture.Joins);
            var grouped = Example(Fixture.OneGroup);
            var cases = new[] { plain, grouped, Example(Fixture.Joins), Example(Fixture.OneGroup) };
            foreach (var strokes in new[] { plain, grouped })
            {
                var last = strokes[2];
                strokes[2] = new LabStroke(last.points, last.radius, strokes[0].color, last.canvas, last.group);
            }
            var times = new double[cases.Length][];
            for (int i = 0; i < cases.Length; ++i) { times[i] = new double[3]; }
            for (int pass = 0; pass < 3; ++pass)
                for (int i = 0; i < cases.Length; ++i)
                {
                    int j = (i + pass) % cases.Length;
                    var timer = Stopwatch.StartNew();
                    var mesh = ClayField.Build(cases[j], m_Blend, m_Reach, ClayField.Surface.Fused, CellSize);
                    times[j][pass] = timer.Elapsed.TotalMilliseconds;
                    DestroyImmediate(mesh);
                }
            for (int j = 0; j < cases.Length; ++j)
            {
                Array.Sort(times[j]);
                Debug.Log($"[ClayFusion] Colours {1 + j / 2}, grouped {j % 2 == 1}, median of 3 full builds {times[j][1]:F1} ms");
            }
        }

        // Repeatable Edit Mode capture. No scene or Play Mode required.
        public static void Capture()
        {
            var lab = CreateInstance<ClayComparison>();
            RenderTexture before = RenderTexture.active;
            var pixels = new Texture2D(1800, 600, TextureFormat.RGB24, false);
            var panels = new[] { Fixture.Joins, Fixture.OneGroup, Fixture.PartialGroup, Fixture.GroupAcrossLayers };
            var rules = new Texture2D(1200, 1200, TextureFormat.RGB24, false);
            try
            {
                var desc = AssetDatabase.LoadAssetAtPath<BrushDescriptor>($"{AssetPath}.asset");
                if (!desc || !desc.m_BrushPrefab.GetComponent<ClayBrush>() || !desc.Material)
                {
                    throw new InvalidOperationException("[ClayLab] Missing brush assets");
                }
                CheckRuntimeBake(desc);
                Directory.CreateDirectory("Logs/Clay");
                for (int i = 0; i < Examples.Length; ++i)
                {
                    lab.m_Example = (Fixture)i;
                    lab.Build();
                    lab.Render(600);
                    RenderTexture.active = lab.m_Preview;
                    pixels.ReadPixels(new Rect(0, 0, 1800, 600), 0, 0);
                    int panel = Array.IndexOf(panels, lab.m_Example);
                    if (panel >= 0)
                    {
                        rules.ReadPixels(new Rect(1200, 0, 600, 600), 600 * (panel % 2), 600 * (1 - panel / 2));
                    }
                    pixels.Apply();
                    File.WriteAllBytes($"Logs/Clay/Fusion-{i}.png", pixels.EncodeToPNG());
                    for (int j = 0; j < lab.m_Meshes.Length; ++j)
                    {
                        Mesh mesh = lab.m_Meshes[j];
                        Debug.Log($"[ClayFusion] {Examples[i]} {mesh.name} {mesh.vertexCount} vertices {mesh.GetIndexCount(0) / 3} triangles {lab.m_Times[j]:F2} ms");
                    }
                }
                rules.Apply();
                File.WriteAllBytes("Logs/Clay/Fusion-rules.png", rules.EncodeToPNG());
                if (ShaderUtil.ShaderHasError(desc.Material.shader))
                {
                    throw new InvalidOperationException("[ClayLab] Shader compilation failed");
                }
                if (Array.IndexOf(System.Environment.GetCommandLineArgs(), "-measureClayGroups") >= 0)
                {
                    lab.MeasureGroups();
                }
            }
            finally
            {
                RenderTexture.active = before;
                DestroyImmediate(rules);
                DestroyImmediate(pixels);
                DestroyImmediate(lab);
            }
        }

        static void CheckRuntimeBake(BrushDescriptor desc)
        {
            var strokes = new List<LabStroke>();
            foreach (var curve in Example(Fixture.Joins))
            {
                var source = new Stroke
                {
                    m_BrushSize = curve.radius * 2, m_BrushScale = 1, m_Color = curve.color,
                    m_ControlPoints = new PointerManager.ControlPoint[curve.points.Length]
                };
                for (int i = 0; i < curve.points.Length; ++i)
                {
                    source.m_ControlPoints[i].m_Pos = curve.points[i];
                    source.m_ControlPoints[i].m_Pressure = .5f + .5f * i / (curve.points.Length - 1);
                }
                var snapshot = ClayFusion.Snapshot(source, desc.PressureSizeMin(false));
                if (snapshot.radii[0] >= snapshot.radii[snapshot.radii.Length - 1])
                {
                    throw new InvalidOperationException("[ClayFusion] Pressure lost in snapshot");
                }
                strokes.Add(snapshot);
            }
            using var cancellation = new System.Threading.CancellationTokenSource();
            var stale = ClayFusion.BakeAsync(strokes, cancellation.Token);
            cancellation.Cancel();
            try { stale.GetAwaiter().GetResult(); }
            catch (OperationCanceledException) { }
            var result = ClayFusion.BakeAsync(strokes, default).GetAwaiter().GetResult();
            Mesh mesh = ClayField.Upload(result, ClayField.Surface.Fused);
            try
            {
                if (!stale.IsCanceled || mesh.vertexCount == 0 || mesh.GetIndexCount(0) == 0)
                {
                    throw new InvalidOperationException("[ClayFusion] Worker validation failed");
                }
                Debug.Log($"[ClayFusion] Cancelled obsolete bake. Uploaded {mesh.vertexCount} pressure-varying vertices.");
            }
            finally { DestroyImmediate(mesh); }
        }
    }
}
