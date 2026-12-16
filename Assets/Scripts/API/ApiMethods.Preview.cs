using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR;
using UnityEngine.XR.Management;

namespace TiltBrush
{
    public static partial class ApiMethods
    {
        private static PreviewStats s_PreviewStats;

        [ApiEndpoint("debug.previewmsaa",
            "Set live preview MSAA and log timing every two seconds (1, 2, 4). " +
            "Use 0 to restore platform defaults and stop logging.", "1")]
        public static void SetPreviewMsaa(int samples)
        {
            if (samples != 0 && samples != 1 && samples != 2 && samples != 4)
            {
                Debug.LogWarning($"[OBPreview] Invalid sample count {samples}. Use 0, 1, 2 or 4.");
                return;
            }

            s_PreviewStats?.Stop();
            s_PreviewStats = null;
            CaptureColorUtils.PreviewSamples = samples;
            // Also update tools that have already allocated a target but are currently hidden.
            foreach (var manager in Object.FindObjectsByType<ScreenshotManager>(FindObjectsInactive.Include))
            {
                manager.RefreshPreview();
            }
            foreach (var screen in Object.FindObjectsByType<DropCamPreviewScreen>(FindObjectsInactive.Include))
            {
                screen.RefreshPreview();
            }

            if (samples == 0)
            {
                Debug.Log("[OBPreview] Platform defaults restored. Logging stopped.");
                return;
            }
            s_PreviewStats = new PreviewStats();
            App.Instance.StartCoroutine(s_PreviewStats.Measure());
        }

        private sealed class PreviewStats
        {
            private readonly Dictionary<RenderTexture, bool> m_Targets = new();
            private int m_Renders;
            private double m_Begin;
            private double m_RenderSeconds;
            private Camera m_Camera;
            private bool m_Stopped;

            public void Stop()
            {
                m_Stopped = true;
                RenderPipelineManager.beginCameraRendering -= Begin;
                RenderPipelineManager.endCameraRendering -= End;
            }

            private void Begin(ScriptableRenderContext context, Camera camera)
            {
                var target = camera.targetTexture;
                if (target == null) return;
                if (!m_Targets.TryGetValue(target, out bool preview))
                {
                    preview = target.name is "SshotTexL" or "SshotTexR";
                    m_Targets.Add(target, preview);
                    if (preview)
                    {
                        camera.TryGetComponent<UniversalAdditionalCameraData>(out var data);
                        Debug.Log($"[OBPreview] {camera.name} {target.width}x{target.height} " +
                            $"{target.graphicsFormat} depth={target.depthStencilFormat} " +
                            $"targetMSAA={target.antiAliasing} post={data?.renderPostProcessing} " +
                            $"depthCopyRequested={data?.requiresDepthTexture} hdr={camera.allowHDR}");
                    }
                }
                if (!preview) return;
                m_Camera = camera;
                m_Begin = Time.realtimeSinceStartupAsDouble;
            }

            private void End(ScriptableRenderContext context, Camera camera)
            {
                if (camera != m_Camera) return;
                m_RenderSeconds += Time.realtimeSinceStartupAsDouble - m_Begin;
                ++m_Renders;
                m_Camera = null;
            }

            public IEnumerator Measure()
            {
                var display = XRGeneralSettings.Instance?.Manager?.activeLoader
                    ?.GetLoadedSubsystem<XRDisplaySubsystem>();
                RenderPipelineManager.beginCameraRendering += Begin;
                RenderPipelineManager.endCameraRendering += End;
                try
                {
                    while (!m_Stopped)
                    {
                        double start = Time.realtimeSinceStartupAsDouble;
                        int frames = 0;
                        int gpuFrames = 0;
                        double gpuSeconds = 0;
                        m_Renders = 0;
                        m_RenderSeconds = 0;
                        double elapsed;
                        do
                        {
                            yield return null;
                            if (m_Stopped) yield break;
                            ++frames;
                            if (display != null && display.TryGetAppGPUTimeLastFrame(out float seconds)
                                && seconds > 0)
                            {
                                gpuSeconds += seconds;
                                ++gpuFrames;
                            }
                            elapsed = Time.realtimeSinceStartupAsDouble - start;
                        } while (elapsed < 2);

                        // Camera callbacks measure elapsed submission time, not GPU execution.
                        string gpu = gpuFrames > 0 ? $"{1000 * gpuSeconds / gpuFrames:F2}ms" : "n/a";
                        double submit = m_Renders > 0 ? 1000 * m_RenderSeconds / m_Renders : 0;
                        Debug.Log($"[OBPreview] requested={CaptureColorUtils.PreviewSamples}x " +
                            $"fps={frames / elapsed:F1} frame={1000 * elapsed / frames:F2}ms " +
                            $"appGPU={gpu} previews/s={m_Renders / elapsed:F1} submit/preview={submit:F2}ms");
                    }
                }
                finally
                {
                    Stop();
                }
            }
        }
    }
}
