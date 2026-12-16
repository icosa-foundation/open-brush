using System;
using System.Collections;
using System.IO;
using UnityEngine;
using UnityEngine.Networking;
using UnityEngine.Video;
using RawImageView = UnityEngine.UI.RawImage;

namespace TiltBrush
{
    [RequireComponent(typeof(VideoPlayer), typeof(RawImageView))]
    public class WhatsNewVideo : MonoBehaviour
    {
        // The panel has separate beginner and advanced instances. Notify either visible copy
        // when its poster finishes downloading, even if the video has already failed.
        private static event Action<string> PlaceholderCached;
        private const float kOpeningFrameSeconds = 1f;
        [SerializeField] private CanvasRenderer[] m_LoadingDots;
        private Coroutine m_DotAnimation;
        private PanelWidget m_PanelWidget;
        private VideoPlayer m_Player;
        private RawImageView m_View;
        private Texture2D m_Placeholder;
        private string m_PlaceholderPath;

        private void Awake()
        {
            m_PanelWidget = GetComponentInParent<PanelWidget>();
            m_Player = GetComponent<VideoPlayer>();
            m_View = GetComponent<RawImageView>();
        }

        private void OnEnable()
        {
            m_PlaceholderPath = GetPlaceholderPath(m_Player.url);
            m_View.enabled = false;
            if (Application.internetReachability == NetworkReachability.NotReachable)
            {
                ShowOfflinePlaceholder();
                return;
            }

            m_Player.errorReceived += OnVideoError;
            m_Player.prepareCompleted += OnPrepared;
            m_Player.frameReady += OnFrameReady;
            m_Player.sendFrameReadyEvents = true;
            m_DotAnimation = StartCoroutine(PulseLoadingDots());
            StartCoroutine(PrepareWhenVisible());
        }

        private IEnumerator PulseLoadingDots()
        {
            foreach (var dot in m_LoadingDots)
            {
                dot.gameObject.SetActive(true);
            }

            float start = Time.unscaledTime;
            while (true)
            {
                float phase = (Time.unscaledTime - start) * (2f * Mathf.PI / 1.4f);
                for (int i = 0; i < m_LoadingDots.Length; i++)
                {
                    float wave = Mathf.Cos(phase - i * (2f * Mathf.PI / m_LoadingDots.Length));
                    m_LoadingDots[i].SetAlpha(Mathf.Lerp(0.3f, 1f, (wave + 1f) * 0.5f));
                }
                yield return null;
            }
        }

        private void HideLoadingDots()
        {
            if (m_DotAnimation == null) return;
            StopCoroutine(m_DotAnimation);
            m_DotAnimation = null;
            foreach (var dot in m_LoadingDots)
            {
                dot.gameObject.SetActive(false);
            }
        }

        private IEnumerator PrepareWhenVisible()
        {
            // PanelManager can activate the current card during startup or its opening animation.
            yield return null;
            while (m_PanelWidget && (!m_PanelWidget.Showing || m_PanelWidget.IsAnimating()))
            {
                yield return null;
            }
            m_Player.Prepare();
        }

        private void OnPrepared(VideoPlayer player)
        {
            // Stop() on leaving a card resets its position. Start the clock only after buffering.
            player.Play();
        }

        private void OnDisable()
        {
            HideLoadingDots();
            StopAllCoroutines();
            PlaceholderCached -= OnPlaceholderCached;
            m_Player.prepareCompleted -= OnPrepared;
            m_Player.errorReceived -= OnVideoError;
            m_Player.frameReady -= OnFrameReady;
            m_Player.sendFrameReadyEvents = false;
            m_View.texture = null;
            m_View.enabled = false;
            m_Player.Stop();
            Destroy(m_Placeholder);
            m_Placeholder = null;
        }

        private void OnFrameReady(VideoPlayer player, long frame)
        {
            if (player.texture == null) return;
            HideLoadingDots();
            m_View.texture = player.texture;
            m_View.enabled = true;
            player.sendFrameReadyEvents = false;
            player.Pause();
            StartCoroutine(PlayAfterOpeningFrame());
        }

        private IEnumerator PlayAfterOpeningFrame()
        {
            yield return new WaitForSecondsRealtime(kOpeningFrameSeconds);
            m_Player.Play();
        }

        private void OnVideoError(VideoPlayer player, string message)
        {
            Debug.LogWarning($"[WhatsNewVideo] Could not play {player.url}: {message}");
            HideLoadingDots();
            StopAllCoroutines();
            player.errorReceived -= OnVideoError;
            player.Stop();
            m_View.enabled = false;
            m_View.texture = null;
            StartCoroutine(CheckConnectivityAfterError());
        }

        private IEnumerator CheckConnectivityAfterError()
        {
            // Desktop can report LAN reachability while offline. An HTTP response from
            // a separate Open Brush host distinguishes a media failure from lost connectivity.
            if (Application.internetReachability != NetworkReachability.NotReachable)
            {
                using var request = UnityWebRequest.Head("https://openbrush.app/");
                request.timeout = 5;
                yield return request.SendWebRequest();
                if (request.responseCode > 0 || request.result != UnityWebRequest.Result.ConnectionError)
                {
                    yield break;
                }
            }
            ShowOfflinePlaceholder();
        }

        private void ShowOfflinePlaceholder()
        {
            PlaceholderCached += OnPlaceholderCached;
            ShowPlaceholder();
        }

        private void OnPlaceholderCached(string path)
        {
            if (path == m_PlaceholderPath && !m_View.enabled)
            {
                ShowPlaceholder();
            }
        }

        private void ShowPlaceholder()
        {
            if (m_Placeholder == null && File.Exists(m_PlaceholderPath))
            {
                try
                {
                    byte[] bytes = File.ReadAllBytes(m_PlaceholderPath);
                    m_Placeholder = new Texture2D(2, 2, TextureFormat.RGB24, false);
                    if (!m_Placeholder.LoadImage(bytes, markNonReadable: true))
                    {
                        Destroy(m_Placeholder);
                        m_Placeholder = null;
                        File.Delete(m_PlaceholderPath);
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[WhatsNewVideo] Could not read {m_PlaceholderPath}: {e.Message}");
                }
            }
            m_View.texture = m_Placeholder;
            m_View.enabled = m_Placeholder != null;
        }

        private static string GetPlaceholderPath(string videoUrl)
        {
            string filename = Path.ChangeExtension(Path.GetFileName(new Uri(videoUrl).AbsolutePath), ".jpg");
            return Path.Combine(Application.persistentDataPath, "WhatsNew", filename);
        }

        public static IEnumerator CacheMissingPlaceholders(WhatsNewPanel prefab)
        {
            foreach (var video in prefab.GetComponentsInChildren<WhatsNewVideo>(true))
            {
                string url = video.GetComponent<VideoPlayer>().url;
                if (string.IsNullOrEmpty(url)) continue;
                string path = GetPlaceholderPath(url);
                if (File.Exists(path)) continue;
                if (Application.internetReachability == NetworkReachability.NotReachable) yield break;

                using var request = UnityWebRequest.Get(Path.ChangeExtension(url, ".jpg"));
                request.timeout = 15;
                yield return request.SendWebRequest();
                if (request.result != UnityWebRequest.Result.Success) continue;

                byte[] jpg = request.downloadHandler.data;
                if (jpg == null || jpg.Length < 4 || jpg[0] != 0xff || jpg[1] != 0xd8) continue;
                if (SavePlaceholder(path, jpg))
                {
                    PlaceholderCached?.Invoke(path);
                }
            }
        }

        private static bool SavePlaceholder(string path, byte[] jpg)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                string temporaryPath = $"{path}.{Guid.NewGuid():N}.tmp";
                try
                {
                    File.WriteAllBytes(temporaryPath, jpg);
                    File.Move(temporaryPath, path);
                }
                finally
                {
                    File.Delete(temporaryPath);
                }
                return true;
            }
            catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[WhatsNewVideo] Could not cache {path}: {e.Message}");
                return false;
            }
        }
    }
}
