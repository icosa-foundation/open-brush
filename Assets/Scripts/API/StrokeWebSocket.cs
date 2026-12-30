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
using System.Text;
using System.Threading.Tasks;
using NativeWebSocket;
using UnityEngine;

namespace TiltBrush
{
    internal sealed class StrokeWebSocket
    {
        private readonly Uri m_Url;
        private readonly WebSocket m_Socket;
        private bool m_Stopped;

        internal bool Closed { get; private set; }
        internal bool Ready => !Closed && m_Socket.State == WebSocketState.Open;

        internal static bool Supports(Uri url) => url.Scheme == "ws" || url.Scheme == "wss";

        internal StrokeWebSocket(Uri url)
        {
            m_Url = url;
            m_Socket = new WebSocket(url.ToString());
            m_Socket.OnError += message => Fail("transport", message);
            m_Socket.OnClose += code => Fail("connection", $"closed ({code})");
            _ = Connect();
        }

        private async Task Connect()
        {
            try
            {
                await m_Socket.Connect();
            }
            catch (Exception e)
            {
                Fail("connect", e.Message);
            }
        }

        internal void Update()
        {
            if (Closed) return;
#if !UNITY_WEBGL || UNITY_EDITOR
            // NativeWebSocket buffers incoming messages even for send-only connections.
            m_Socket.DispatchMessageQueue();
#endif
            if (m_Socket.State is WebSocketState.Closed or WebSocketState.Closing)
            {
                Fail("connection", "closed");
            }
        }

        internal Task SendText(string text) => Send(() => m_Socket.SendText(text));

        internal Task<StrokeSendFailure> SendPacket(byte[] bytes, bool json)
        {
            return Send(() => json ? m_Socket.SendText(Encoding.UTF8.GetString(bytes)) : m_Socket.Send(bytes));
        }

        private async Task<StrokeSendFailure> Send(Func<Task> send)
        {
            try
            {
#if UNITY_WEBGL && !UNITY_EDITOR
                await send();
#else
                // The native implementation waits synchronously for SendAsync to finish.
                await Task.Run(send);
#endif
                return null;
            }
            catch (Exception e)
            {
                Fail("send", e.Message);
                return new StrokeSendFailure(e.Message);
            }
        }

        private void Fail(string operation, string message)
        {
            if (Closed) return;
            Closed = true;
            Debug.LogWarning($"[OB_WS_LISTENERS] {m_Url} {operation}: {message}. Register again to reconnect.");
        }

        internal void Stop()
        {
            if (m_Stopped) return;
            m_Stopped = true;
            Closed = true;
#if UNITY_WEBGL && !UNITY_EDITOR
            _ = CloseBrowserSocket();
#else
            // Cancellation interrupts an in-progress handshake as well as a live receive.
            try
            {
                m_Socket.CancelConnection();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[OB_WS_LISTENERS] Unable to cancel {m_Url}: {e.Message}");
            }
#endif
        }

#if UNITY_WEBGL && !UNITY_EDITOR
        private async Task CloseBrowserSocket()
        {
            try
            {
                await m_Socket.Close();
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[OB_WS_LISTENERS] Unable to close {m_Url}: {e.Message}");
            }
        }
#endif
    }
}
