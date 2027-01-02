using System.Collections.Generic;
using ByteDance.PICO.SpatialAdapter;
using UnityEngine;
using UnityEngine.InputSystem.EnhancedTouch;
using Touch = UnityEngine.InputSystem.EnhancedTouch.Touch;
using TouchPhase = UnityEngine.InputSystem.TouchPhase;

namespace TiltBrush.PicoSpatial
{
    // A bounded input and mesh diagnostic. It never enters a Stage or requests raw tracking.
    [RequireComponent(typeof(BoxCollider), typeof(MeshFilter), typeof(MeshRenderer))]
    public sealed class SharedRibbonProbe : MonoBehaviour
    {
        private const string Tag = "[OBSharedRibbon]";
        private const int MaxSamples = 2048;
        private const float HalfWidth = 0.012f;
        private const VertexAttributeFlags Attributes = VertexAttributeFlags.POSITION |
            VertexAttributeFlags.NORMAL | VertexAttributeFlags.TANGENT | VertexAttributeFlags.COLOR |
            VertexAttributeFlags.UV0 | VertexAttributeFlags.UV1;

        private readonly List<Vector3> m_Vertices = new();
        private readonly List<Vector2> m_Uvs = new();
        private readonly List<Vector2> m_Secondary = new();
        private readonly List<Color32> m_Colors = new();
        private readonly List<int> m_Indices = new();
        private MeshFilter m_Filter;
        private Mesh m_Mesh;
        private int? m_ActiveTouch;
        private Vector3 m_InitialDevice;
        private Vector3 m_InitialHit;
        private Quaternion m_InitialRotation;
        private Vector3 m_Last;
        private int m_Updates;
        private float m_Length;
        private bool m_Dirty;
        private bool m_ShowControl;
        private float m_OpenTime;

        private void OnEnable()
        {
            EnhancedTouchSupport.Enable();
            m_Filter = GetComponent<MeshFilter>();
            // Keep the exported asset immutable. The initial strip is the visual control.
            m_Mesh = m_Filter.mesh;
            m_Mesh.MarkDynamic();
            m_ShowControl = true;
            m_OpenTime = 0;
            Debug.Log($"{Tag} Ready. Drag the strip or aim anywhere in the surrounding volume.");
        }

        private void OnDisable()
        {
            Finish("disabled");
            EnhancedTouchSupport.Disable();
        }

        private void OnDestroy()
        {
            if (m_Mesh != null) { Destroy(m_Mesh); }
        }

        private void OnApplicationFocus(bool focused)
        {
            if (!focused) { Finish("focus lost"); }
        }

        private void Update()
        {
            var camera = SpatialCamera.Current;
            var runtime = SpatialAdapterRuntime.Instance;
            if (camera == null || !camera.WindowOpen || runtime == null)
            {
                Finish("volume unavailable");
                return;
            }

            // Distinguish a failed mesh upload from missing device pose data.
            if (m_ShowControl)
            {
                m_OpenTime += Time.unscaledDeltaTime;
                if (m_OpenTime >= 1f)
                {
                    ResetStrip();
                    for (int i = 0; i <= 48; ++i)
                    {
                        float t = i / 48f;
                        float angle = t * 2 * Mathf.PI;
                        Append(new Vector3(0.4f * (t - 0.5f), 0.06f * Mathf.Sin(angle),
                            0.04f * Mathf.Cos(angle)), Vector3.up);
                    }
                    m_ShowControl = false;
                    m_Dirty = true;
                    Debug.Log($"{Tag} Submitting control wave.");
                }
            }

            bool seen = false;
            foreach (var touch in Touch.activeTouches)
            {
                var input = SpatialInputSupport.GetInputState(touch);
                if (input.phase == TouchPhase.Began && input.targetObject == gameObject)
                {
                    Debug.Log($"{Tag} Begin touch={touch.touchId} hand={input.interactionId} " +
                        $"hit={input.currentPosition:F4} device={input.devicePosition:F4} rotation={input.deviceRotation:F3}");
                    if (!m_ActiveTouch.HasValue)
                    {
                        m_ShowControl = false;
                        m_ActiveTouch = touch.touchId;
                        m_InitialDevice = input.devicePosition;
                        m_InitialRotation = input.deviceRotation;
                        m_InitialHit = transform.InverseTransformPoint(input.currentPosition);
                        m_InitialHit.z = 0;
                        m_Updates = 0;
                    }
                }
                if (m_ActiveTouch != touch.touchId) { continue; }
                seen = true;
                if (input.phase == TouchPhase.Canceled || input.phase == TouchPhase.Ended ||
                    input.targetObject == null)
                {
                    Finish(input.phase.ToString());
                    continue;
                }
                // Compare the device delta against the reported intersection. The front face
                // of a box alone cannot convey depth. Do not clamp the delta at the edges.
                var delta = input.devicePosition - m_InitialDevice;
                var point = m_InitialHit + transform.InverseTransformVector(delta);
                var rotation = input.deviceRotation * Quaternion.Inverse(m_InitialRotation);
                if (m_Updates++ % 15 == 0)
                {
                    Debug.Log($"{Tag} Sample hand={input.interactionId} delta={delta:F4} " +
                        $"hit={input.currentPosition:F4} angle={Quaternion.Angle(input.deviceRotation, m_InitialRotation):F1} " +
                        $"touches={Touch.activeTouches.Count}");
                }
                if (m_Updates == 1)
                {
                    ResetStrip();
                    Append(point, Vector3.up);
                }
                else if ((point - m_Last).sqrMagnitude >= 0.001f * 0.001f &&
                         m_Vertices.Count < MaxSamples * 2)
                {
                    Append(point, transform.InverseTransformDirection(rotation * transform.up));
                    m_Dirty = true;
                }
            }
            if (!seen) { Finish("touch lost"); }
            if (m_Dirty)
            {
                Upload(m_Mesh);
                runtime.SyncMesh(m_Filter, Attributes);
                m_Dirty = false;
            }
        }

        private void Finish(string reason)
        {
            if (!m_ActiveTouch.HasValue) { return; }
            Debug.Log($"{Tag} End {reason} updates={m_Updates} points={m_Vertices.Count / 2} length={m_Length:F4}");
            m_ActiveTouch = null;
        }

        private void ResetStrip()
        {
            m_Vertices.Clear();
            m_Uvs.Clear();
            m_Secondary.Clear();
            m_Colors.Clear();
            m_Indices.Clear();
            m_Length = 0;
            m_Dirty = false;
        }

        private void Append(Vector3 point, Vector3 across)
        {
            int i = m_Vertices.Count;
            if (i > 0)
            {
                m_Length += Vector3.Distance(m_Last, point);
                m_Indices.Add(i - 2); m_Indices.Add(i - 1); m_Indices.Add(i);
                m_Indices.Add(i); m_Indices.Add(i - 1); m_Indices.Add(i + 1);
            }
            m_Last = point;
            m_Vertices.Add(point - across * HalfWidth);
            m_Vertices.Add(point + across * HalfWidth);
            m_Uvs.Add(new Vector2(m_Length / (2 * HalfWidth), 0));
            m_Uvs.Add(new Vector2(m_Length / (2 * HalfWidth), 1));
            m_Secondary.Add(new Vector2(m_Length, -1));
            m_Secondary.Add(new Vector2(m_Length, 1));
            m_Colors.Add(new Color32(32, 192, 255, 255));
            m_Colors.Add(new Color32(255, 96, 32, 255));
        }

        private void Upload(Mesh mesh)
        {
            mesh.Clear();
            mesh.SetVertices(m_Vertices);
            mesh.SetColors(m_Colors);
            mesh.SetUVs(0, m_Uvs);
            mesh.SetUVs(1, m_Secondary);
            mesh.SetTriangles(m_Indices, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
        }

#if UNITY_EDITOR
        internal void CreateReferenceStrip(Mesh mesh)
        {
            ResetStrip();
            Append(Vector3.left * 0.2f, Vector3.up);
            Append(Vector3.right * 0.2f, Vector3.up);
            Upload(mesh);
        }
#endif
    }
}

