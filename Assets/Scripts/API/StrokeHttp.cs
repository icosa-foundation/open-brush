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
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Threading.Tasks;

namespace TiltBrush
{
    internal sealed class StrokeSendFailure
    {
        internal readonly string Message;
        internal readonly TimeSpan? RetryAfter;

        internal StrokeSendFailure(string message, TimeSpan? retryAfter = null)
        {
            Message = message;
            RetryAfter = retryAfter;
        }
    }

    // Sends strokes to registered listeners. These are usually plain http:// servers on
    // this computer or the local network, which UnityWebRequest refuses while the player
    // setting for insecure connections is off. HttpClient avoids allowing http:// app-wide.
    internal static class StrokeHttp
    {
        private static readonly HttpClient m_Client = CreateClient();

        private static HttpClient CreateClient()
        {
            var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
            // Simple listeners don't answer "Expect: 100-continue", which delays each POST.
            client.DefaultRequestHeaders.ExpectContinue = false;
            return client;
        }

        internal static Task<StrokeSendFailure> Get(Uri url) => Send(url, u => new HttpRequestMessage(HttpMethod.Get, u));

        internal static Task<StrokeSendFailure> Post(Uri url, byte[] body, string contentType, bool gzipped = false) =>
            Send(url, u =>
            {
                var content = new ByteArrayContent(body);
                content.Headers.ContentType = MediaTypeHeaderValue.Parse(contentType);
                if (gzipped) content.Headers.ContentEncoding.Add("gzip");
                return new HttpRequestMessage(HttpMethod.Post, u) { Content = content };
            });

        internal static void CancelAll() => m_Client.CancelPendingRequests();

        // Return null on success. Task.Run keeps name lookup off the main thread.
        private static Task<StrokeSendFailure> Send(Uri url, Func<Uri, HttpRequestMessage> create) => Task.Run(async () =>
        {
            try
            {
                if (url.Scheme == "http" && url.Host == "localhost")
                {
                    // Mono tries ::1 first, and Windows takes two seconds to refuse it when
                    // the listener is IPv4 only. Fall back for listeners that are IPv6 only.
                    try
                    {
                        var ipv4 = new UriBuilder(url) { Host = "127.0.0.1" }.Uri;
                        return await SendOnce(create(ipv4), url.Authority).ConfigureAwait(false);
                    }
                    catch (Exception e) when (e.GetBaseException() is SocketException
                    {
                        SocketErrorCode: SocketError.ConnectionRefused
                    })
                    {
                    }
                }
                return await SendOnce(create(url), url.Authority).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new StrokeSendFailure("Timed out or cancelled");
            }
            catch (Exception e)
            {
                return new StrokeSendFailure(e.GetBaseException().Message);
            }
        });

        private static async Task<StrokeSendFailure> SendOnce(HttpRequestMessage request, string host)
        {
            using (request)
            {
                request.Headers.Host = host;
                using var response = await m_Client.SendAsync(request).ConfigureAwait(false);
                if (response.IsSuccessStatusCode) return null;

                string message = $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
                if (response.StatusCode != System.Net.HttpStatusCode.TooManyRequests) return new StrokeSendFailure(message);

                var retry = response.Headers.RetryAfter;
                var delay = retry?.Delta ?? (retry?.Date - DateTimeOffset.UtcNow) ?? TimeSpan.FromSeconds(1);
                return new StrokeSendFailure(message, delay);
            }
        }
    }
}
