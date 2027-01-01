using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using static TiltBrush.TransformHandles;

namespace TiltBrush
{
    // One shared layout, one draw per frame. No scene colliders or per-handle GameObjects.
    internal sealed class TransformHandleDisplay
    {
        private readonly Mesh m_Mesh = BuildMesh();
        private readonly Material m_Material = new Material(Resources.Load<Shader>("Shaders/TransformHandles"));
        private readonly MaterialPropertyBlock m_Properties = new MaterialPropertyBlock();

        public void Dispose()
        {
            Object.Destroy(m_Mesh);
            Object.Destroy(m_Material);
        }

        public void Draw(Vector3 pivot, Quaternion orientation, int mask, Handle brush, Handle wand, Vector3 normal,
            bool translationOnly = false)
        {
            // The outer ring faces the user independently of the local-axis gimbal.
            Vector3 right = Vector3.zero, up = Vector3.zero;
            if (normal != Vector3.zero)
            {
                var basis = Quaternion.Inverse(orientation) * Quaternion.LookRotation(normal,
                    Mathf.Abs(normal.y) > .99f ? Vector3.forward : Vector3.up);
                right = basis * Vector3.right;
                up = basis * Vector3.up;
            }
            m_Properties.SetVector("_RingRight", right);
            m_Properties.SetVector("_RingUp", up);
            m_Properties.SetFloat("_LastHandle", (int)(translationOnly ? Handle.PlaneXY : Handle.Uniform));
            m_Properties.SetFloat("_Hover", (int)brush);
            m_Properties.SetFloat("_OtherHover", (int)wand);
            m_Properties.SetVector("_ScaleAxes", new Vector4(mask & 1, (mask >> 1) & 1, (mask >> 2) & 1, 1));
            Graphics.DrawMesh(m_Mesh, Matrix4x4.TRS(pivot, orientation, Vector3.one * Radius),
                m_Material, SketchSurfacePanel.m_Instance.ActiveTool.gameObject.layer, null, 0, m_Properties, ShadowCastingMode.Off, false, null, LightProbeUsage.Off);
        }

        private static Mesh BuildMesh()
        {
            var vertices = new List<Vector3>();
            var colors = new List<Color>();
            var ids = new List<Vector2>();
            var indices = new List<int>();
            var palette = new[] { new Color(1, .07f, .04f), new Color(.07f, .95f, .2f), new Color(.08f, .4f, 1) };

            void Quad(Handle h, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                int start = vertices.Count;
                vertices.Add(a); vertices.Add(b); vertices.Add(c); vertices.Add(d);
                for (int j = 0; j < 4; j++)
                {
                    colors.Add(h == Handle.Center || h == Handle.Uniform ? Color.white : palette[Index(h)]);
                    ids.Add(new Vector2((int)h, h == Handle.Uniform ? 4 : IsAxisScale(h) ? Index(h) : 3));
                }
                indices.Add(start); indices.Add(start + 1); indices.Add(start + 2);
                indices.Add(start); indices.Add(start + 2); indices.Add(start + 3);
            }

            for (int i = 0; i < 3; i++)
            {
                Vector3 n = Axis(i), u = Axis((i + 1) % 3), v = Axis((i + 2) % 3);
                Vector3 Circle(float t) => u * Mathf.Cos(t) + v * Mathf.Sin(t);
                Vector3 Ring(int k, int j)
                {
                    float t = j * Mathf.PI / 3;
                    return Circle(k * Mathf.PI / 32) * (1 + .018f * Mathf.Cos(t)) + n * (.018f * Mathf.Sin(t));
                }
                for (int k = 0; k < 64; k++)
                {
                    for (int j = 0; j < 6; j++)
                    {
                        Quad(Handle.RotateX + i, Ring(k, j), Ring(k + 1, j), Ring(k + 1, j + 1), Ring(k, j + 1));
                    }
                }
            }
            for (int i = 0; i < 3; i++)
            {
                Vector3 n = Axis(i), u = Axis((i + 1) % 3), v = Axis((i + 2) % 3);
                Vector3 square = (u + v) * PlaneOffset;
                Vector3 du = u * PlaneHalfSize, dv = v * PlaneHalfSize;
                Quad(Handle.PlaneYZ + i, square - du - dv, square + du - dv,
                    square + du + dv, square - du + dv);

                Vector3 basePoint = n * (Arrow - .23f);
                Vector3 Circle(int k) => u * Mathf.Cos(k * Mathf.PI / 6) + v * Mathf.Sin(k * Mathf.PI / 6);
                for (int k = 0; k < 12; k++)
                {
                    Vector3 a = Circle(k), b = Circle(k + 1);
                    Quad(Handle.MoveX + i, a * .022f, b * .022f, basePoint + b * .022f, basePoint + a * .022f);
                    Quad(Handle.MoveX + i, basePoint, basePoint + a * .09f, n * Arrow, basePoint + b * .09f);
                    Quad(Handle.ScaleX + i, a * .015f, b * .015f, b * .015f - n * Cube, a * .015f - n * Cube);
                }
                for (int j = 0; j < 3; j++)
                {
                    Vector3 x = Axis((j + 1) % 3) * .075f, y = Axis((j + 2) % 3) * .075f;
                    for (int side = -1; side <= 1; side += 2)
                    {
                        Vector3 c = -n * Cube + Axis(j) * (.075f * side);
                        Quad(Handle.ScaleX + i, c - x - y, c + x - y, c + x + y, c - x + y);
                    }
                }
            }
            Vector3 Sphere(int k, int j)
            {
                float t = k * Mathf.PI / 8, p = j * Mathf.PI / 10;
                return new Vector3(Mathf.Sin(p) * Mathf.Cos(t), Mathf.Cos(p), Mathf.Sin(p) * Mathf.Sin(t)) * .13f;
            }
            for (int k = 0; k < 16; k++)
            {
                for (int j = 0; j < 10; j++)
                {
                    Quad(Handle.Center, Sphere(k, j), Sphere(k + 1, j), Sphere(k + 1, j + 1), Sphere(k, j + 1));
                }
            }
            Vector3 Rim(int k, float width)
            {
                float t = k * Mathf.PI / 40;
                return new Vector3(Mathf.Cos(t), Mathf.Sin(t), 0) * (OuterRadius + width);
            }
            for (int k = 0; k < 80; k++)
            {
                Quad(Handle.Uniform, Rim(k, -.022f), Rim(k, .022f), Rim(k + 1, .022f), Rim(k + 1, -.022f));
            }
            var mesh = new Mesh { name = "Selection transform handles" };
            mesh.SetVertices(vertices);
            mesh.SetColors(colors);
            mesh.SetUVs(0, ids);
            mesh.SetTriangles(indices, 0);
            mesh.bounds = new Bounds(Vector3.zero, Vector3.one * (2 * (OuterRadius + .022f)));
            mesh.UploadMeshData(true);
            return mesh;
        }
    }
}
