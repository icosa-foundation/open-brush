// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace TiltBrush
{
    // Asset requests and their continuations run on Unity's main thread.
    internal sealed class AssetDownloadLimiter
    {
        private static readonly Dictionary<string, AssetDownloadLimiter> s_Hosts =
            new Dictionary<string, AssetDownloadLimiter>(StringComparer.OrdinalIgnoreCase);

        public static AssetDownloadLimiter ForUrl(string url)
        {
            if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)) return null;

            if (!s_Hosts.TryGetValue(uri.Host, out var limiter))
            {
                limiter = new AssetDownloadLimiter();
                s_Hosts.Add(uri.Host, limiter);
            }
            return limiter;
        }

        private const int MaxConcurrency = 4;
        private int m_Limit = MaxConcurrency;
        private int m_Active;
        private int m_Successes;
        private int m_ConnectionFailures;
        private int m_Generation;
        private int m_LastThrottledGeneration = -1;
        private double m_NextStart;
        private double m_Spacing;

        // Only the head of the queue needs to check the clock each frame.
        private readonly SemaphoreSlim m_Admission = new SemaphoreSlim(1, 1);

        public async Task<Slot> EnterAsync(CancellationToken token)
        {
            await m_Admission.WaitAsync(token);
            try
            {
                while (m_Active >= m_Limit || Time.realtimeSinceStartupAsDouble < m_NextStart)
                {
                    token.ThrowIfCancellationRequested();
                    await Awaiters.NextFrame;
                }
                token.ThrowIfCancellationRequested();
                m_Active++;
                m_NextStart = Time.realtimeSinceStartupAsDouble + m_Spacing;
                return new Slot(this, m_Generation);
            }
            finally
            {
                m_Admission.Release();
            }
        }

        public readonly struct Slot : IDisposable
        {
            private readonly AssetDownloadLimiter m_Host;
            private readonly int m_Generation;

            internal Slot(AssetDownloadLimiter host, int generation)
            {
                m_Host = host;
                m_Generation = generation;
            }

            public void Dispose()
            {
                if (m_Host != null) m_Host.m_Active--;
            }

            public void Report(long status, bool connectionFailure, string retryAfter, float backoff)
            {
                m_Host?.Report(m_Generation, status, connectionFailure, retryAfter, backoff);
            }
        }

        private void Report(int generation, long status, bool connectionFailure,
                            string retryAfter, float backoff)
        {
            if (status == 429)
            {
                double delay = backoff;
                if (RetryConditionHeaderValue.TryParse(retryAfter, out var header))
                {
                    var wait = header.Delta ?? (header.Date.Value - DateTimeOffset.UtcNow);
                    delay = Math.Max(delay, wait.TotalSeconds);
                }
                m_NextStart = Math.Max(m_NextStart, Time.realtimeSinceStartupAsDouble + delay);

                // Growth doesn't invalidate a late 429. One decrease covers every request
                // already in flight, including those admitted since the window grew.
                if (generation <= m_LastThrottledGeneration) return;
                m_LastThrottledGeneration = m_Generation;
                m_Limit = Math.Max(1, m_Limit / 2);
                m_Spacing = 0.25;
            }
            else if (generation != m_Generation)
            {
                return;
            }
            else if (connectionFailure)
            {
                m_Successes = 0;
                if (++m_ConnectionFailures < 3) return;
                m_Limit = Math.Max(1, m_Limit - 1);
            }
            else
            {
                m_ConnectionFailures = 0;
                if (status < 200 || status >= 300 || m_Limit == MaxConcurrency) return;
                // Two successful windows earn one extra slot.
                if (++m_Successes < 2 * m_Limit) return;
                m_Limit++;
                m_Spacing = m_Limit == MaxConcurrency ? 0 : m_Spacing / 2;
            }
            m_Generation++;
            m_ConnectionFailures = 0;
            m_Successes = 0;
        }
    }
}
