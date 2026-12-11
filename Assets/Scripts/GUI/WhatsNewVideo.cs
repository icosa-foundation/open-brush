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
        private VideoPlayer m_Player;
        private RawImageView m_View;
        private Texture2D m_Placeholder;
        private string m_PlaceholderPath;

        private void Awake()
        {
            m_Player = GetComponent<VideoPlayer>();
            m_View = GetComponent<RawImageView>();
        }

        private void OnEnable()
        {
            m_PlaceholderPath = GetPlaceholderPath(m_Player.url);
            PlaceholderCached += OnPlaceholderCached;
            ShowPlaceholder();

            m_Player.errorReceived += OnVideoError;
            m_Player.frameReady += OnFrameReady;
            m_Player.sendFrameReadyEvents = true;
            if (Application.internetReachability != NetworkReachability.NotReachable)
            {
                m_Player.Play();
            }
        }

        private void OnDisable()
        {
            PlaceholderCached -= OnPlaceholderCached;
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
            m_View.texture = player.texture;
            m_View.enabled = true;
            player.sendFrameReadyEvents = false;
        }

        private void OnVideoError(VideoPlayer player, string message)
        {
            Debug.LogWarning($"[WhatsNewVideo] Could not play {player.url}: {message}");
            player.Stop();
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
