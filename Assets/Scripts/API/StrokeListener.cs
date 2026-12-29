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
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Networking;

namespace TiltBrush
{
    // Admit a complete stroke at once so a full queue never splits its settings from draw.stroke.
    internal sealed class StrokeCommandQueue
    {
        private readonly Queue<KeyValuePair<string, string>> m_Commands = new Queue<KeyValuePair<string, string>>();
        private long m_QueuedBytes;

        internal int Count => m_Commands.Count;

        private static long Size(KeyValuePair<string, string> command)
        {
            // Budget the UTF-16 command text, including '=' and a line separator.
            return (command.Key.Length + (long)command.Value.Length + 2) * sizeof(char);
        }

        internal bool TryEnqueue(IReadOnlyList<KeyValuePair<string, string>> commands)
        {
            long bytes = m_QueuedBytes;
            foreach (var command in commands) bytes += Size(command);
            if (bytes > StrokePacket.MaxBytes) return false;

            foreach (var command in commands) m_Commands.Enqueue(command);
            m_QueuedBytes = bytes;
            return true;
        }

        internal KeyValuePair<string, string> Dequeue()
        {
            var command = m_Commands.Dequeue();
            m_QueuedBytes -= Size(command);
            return command;
        }
    }

    internal sealed class StrokeCommandListener
    {
        private readonly Uri m_Url;
        private readonly StrokeWebSocket m_Socket;
        private Task m_Send = Task.CompletedTask;
        internal readonly StrokeCommandQueue Commands = new StrokeCommandQueue();

        internal StrokeCommandListener(Uri url, StrokeWebSocket socket)
        {
            m_Url = url;
            m_Socket = socket;
        }

        internal void Update()
        {
            if (Commands.Count == 0 || !m_Send.IsCompleted) return;

            if (m_Socket != null && !m_Socket.Ready) return;
            var command = Commands.Dequeue();
            string text = $"{command.Key}={command.Value}";
            if (m_Socket != null)
            {
                m_Send = m_Socket.SendText(text);
                return;
            }

            string getUri = $"{m_Url}?{text}";
            if (getUri.Length < 512)
            {
                m_Send = StrokeHttp.Get(new Uri(getUri));
            }
            else
            {
                var formData = new Dictionary<string, string> { { command.Key, command.Value } };
                m_Send = StrokeHttp.Post(m_Url, UnityWebRequest.SerializeSimpleForm(formData),
                    "application/x-www-form-urlencoded");
            }
        }
    }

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
        private readonly StrokeWebSocket m_Socket;
        private int m_QueuedBytes;
        private Task<StrokeSendFailure> m_Send;
        private byte[] m_Batch;
        private int m_BatchBytes;
        private bool m_Compressed;
        private double m_RetryAt;
        private const int kMaxQueuedBytes = StrokePacket.MaxBytes;

        internal readonly bool Json;
        internal readonly bool Gzip;

        internal StrokeListener(Uri url, bool json, bool gzip, StrokeWebSocket socket = null)
        {
            m_Url = url;
            m_Socket = socket;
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

        internal void Update(double now)
        {
            if (m_Send != null)
            {
                if (!m_Send.IsCompleted) return;
                var failure = m_Send.Result;
                m_Send = null;
                if (failure?.RetryAfter is TimeSpan delay)
                {
                    // Only an explicit rejection is safe to retry. Keep the same bytes ahead
                    // of later strokes and charge their uncompressed size until delivery ends.
                    m_RetryAt = now + delay.TotalSeconds;
                }
                else
                {
                    if (failure != null) Debug.LogWarning($"Open Brush stroke delivery failed: {failure.Message}");
                    m_QueuedBytes -= m_BatchBytes;
                    m_Batch = null;
                }
            }

            if (m_Batch == null)
            {
                if (m_Pending.Count == 0 || (m_Socket != null && !m_Socket.Ready)) return;
                m_Batch = TakeBatch();
                m_BatchBytes = m_Batch.Length;
                m_Compressed = Gzip && m_BatchBytes >= 4096;
                if (m_Compressed) m_Batch = Compress(m_Batch);
            }
            else if (now < m_RetryAt)
            {
                return;
            }

            m_Send = m_Socket != null
                ? m_Socket.SendPacket(m_Batch, Json)
                : StrokeHttp.Post(m_Url, m_Batch, Json ? StrokePacket.Json : StrokePacket.Binary, m_Compressed);
        }

        internal byte[] TakeBatch()
        {
            var first = m_Pending.Dequeue();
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
            }
            return buffer.ToArray();
        }
    }
}
