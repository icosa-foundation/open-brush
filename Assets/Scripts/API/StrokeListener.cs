// Copyright 2026 The Open Brush Authors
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
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;
using UnityEngine.Networking;

namespace TiltBrush
{
    internal sealed class StrokeListener
    {
        internal static byte[] Compress(byte[] bytes)
        {
            using var output = new MemoryStream();
            using (var gzip = new GZipStream(output, System.IO.Compression.CompressionLevel.Fastest, true))
            {
                gzip.Write(bytes, 0, bytes.Length);
            }
            return output.ToArray();
        }

        // Each listener has at most one POST in flight. Drain strokes together
        // during playback without making a single brush wait for a batch.
        private readonly Queue<byte[]> m_Pending = new Queue<byte[]>();
        private readonly Uri m_Url;
        private int m_QueuedBytes;
        private bool m_Sending;
        private const int kMaxQueuedBytes = StrokePacket.MaxBytes;

        internal readonly bool Json;
        internal readonly bool Gzip;

        internal StrokeListener(Uri url, bool json, bool gzip)
        {
            m_Url = url;
            Json = json;
            Gzip = gzip;
        }

        internal void Enqueue(byte[] record)
        {
            if (m_QueuedBytes + record.Length > kMaxQueuedBytes)
            {
                Debug.LogWarning("Open Brush stroke listener is falling behind. Dropping a stroke.");
                return;
            }
            m_Pending.Enqueue(record);
            m_QueuedBytes += record.Length;
        }

        internal void Update(MonoBehaviour owner)
        {
            if (!m_Sending && m_Pending.Count > 0)
            {
                owner.StartCoroutine(Send());
            }
        }

        internal byte[] TakeBatch()
        {
            var first = m_Pending.Dequeue();
            m_QueuedBytes -= first.Length;
            const int limit = 256 * 1024;
            if (Json || m_Pending.Count == 0 || first.Length + m_Pending.Peek().Length > limit)
            {
                return first;
            }
            using var buffer = new MemoryStream();
            buffer.Write(first, 0, first.Length);
            while (m_Pending.Count != 0 && buffer.Length + m_Pending.Peek().Length <= limit)
            {
                var next = m_Pending.Dequeue();
                buffer.Write(next, 0, next.Length);
                m_QueuedBytes -= next.Length;
            }
            return buffer.ToArray();
        }

        private IEnumerator Send()
        {
            m_Sending = true;
            try
            {
                byte[] bytes = TakeBatch();
                using var request = new UnityWebRequest(m_Url, "POST");
                if (Gzip && bytes.Length >= 4096)
                {
                    bytes = Compress(bytes);
                    request.SetRequestHeader("Content-Encoding", "gzip");
                }
                request.uploadHandler = new UploadHandlerRaw(bytes);
                request.uploadHandler.contentType = Json ? StrokePacket.Json : StrokePacket.Binary;
                request.timeout = 10;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success)
                {
                    Debug.LogWarning($"Open Brush stroke delivery failed: {request.error}");
                }
            }
            finally
            {
                m_Sending = false;
            }
        }
    }
}
