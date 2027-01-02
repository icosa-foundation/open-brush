using System;
using System.IO;
using UnityEngine;

// Plain Android Unity player, with a PICO Spatial host. All messages pass
// through the local Java bridge. The fixture is captured by PicoStrokeCapture.
public sealed class SpatialHostProbe : MonoBehaviour
{
    AndroidJavaClass m_Bridge;
    BinaryReader m_Source;
    int m_Frames;
    int m_MaxVertices;

    void Start()
    {
        Application.runInBackground = true;
        Application.targetFrameRate = 60;
        Debug.Log($"[OBUnityHost] Start {Application.unityVersion} graphics={SystemInfo.graphicsDeviceType}");
        try
        {
            m_Bridge = new AndroidJavaClass("com.openbrush.picoviewer.UnityStrokeBridge");
            m_Source = new BinaryReader(new MemoryStream(Resources.Load<TextAsset>("Paper").bytes));
            if (m_Source.ReadUInt32() != 0x334D424F) throw new InvalidDataException("Expected Paper OBM3");
        }
        catch (Exception ex) { Fail(ex); }
    }

    void Update()
    {
        try
        {
            if (!m_Bridge.CallStatic<bool>("ready")) return;
            int count = m_Source.ReadInt32();
            if (count == 0)
            {
                m_Bridge.CallStatic("finish", m_Frames);
                Debug.Log($"[OBUnityHost] COMPLETE frames={m_Frames} peak={m_MaxVertices}");
                enabled = false;
                return;
            }
            int indices = m_Source.ReadInt32();
            if (count < 0 || count > 2048 || indices < 3 || indices > 6144)
                throw new InvalidDataException("Paper mesh exceeds probe capacity");
            var payload = m_Source.ReadBytes(count*52 + indices*2);
            if (payload.Length != count*52 + indices*2) throw new EndOfStreamException();
            // Vary the orientation in Unity to distinguish execution from byte replay.
            float angle = 25f * Mathf.Sin(m_Frames * .055f);
            var rotation = Quaternion.AngleAxis(angle, Vector3.up);
            using (var writer = new BinaryWriter(new MemoryStream(payload)))
            {
                for (int i = 0; i < count; ++i)
                {
                    Rotate(writer, payload, i*52, rotation);
                    Rotate(writer, payload, i*52+24, rotation);
                    Rotate(writer, payload, i*52+36, rotation);
                }
            }
            // IL2CPP preserves the byte[] runtime type through an sbyte[] cast.
            var signed = new sbyte[payload.Length];
            Buffer.BlockCopy(payload, 0, signed, 0, payload.Length);
            m_Bridge.CallStatic("submit", m_Frames, count, indices, signed);
            m_MaxVertices = Mathf.Max(count, m_MaxVertices);
            if (m_Frames % 24 == 0) Debug.Log($"[OBUnityHost] frame={m_Frames} vertices={count} yaw={angle:F1}");
            ++m_Frames;
        }
        catch (Exception ex) { Fail(ex); }
    }

    static void Rotate(BinaryWriter writer, byte[] bytes, int offset, Quaternion rotation)
    {
        Vector3 p = rotation * new Vector3(BitConverter.ToSingle(bytes, offset),
            BitConverter.ToSingle(bytes, offset+4), BitConverter.ToSingle(bytes, offset+8));
        writer.BaseStream.Position = offset;
        writer.Write(p.x);
        writer.Write(p.y);
        writer.Write(p.z);
    }

    void Fail(Exception ex)
    {
        Debug.LogError($"[OBUnityHost] FAILED {ex}");
        enabled = false;
    }

    void OnDestroy()
    {
        m_Source?.Dispose();
        m_Bridge?.Dispose();
    }
}
