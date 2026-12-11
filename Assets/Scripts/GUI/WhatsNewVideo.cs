using UnityEngine;
using UnityEngine.Video;
using RawImageView = UnityEngine.UI.RawImage;

namespace TiltBrush
{
    [RequireComponent(typeof(VideoPlayer), typeof(RawImageView))]
    public class WhatsNewVideo : MonoBehaviour
    {
        private VideoPlayer m_Player;
        private RawImageView m_View;
        private void Awake()
        {
            m_Player = GetComponent<VideoPlayer>();
            m_View = GetComponent<RawImageView>();
        }

        private void OnEnable()
        {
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
            m_Player.errorReceived -= OnVideoError;
            m_Player.frameReady -= OnFrameReady;
            m_Player.sendFrameReadyEvents = false;
            m_View.texture = null;
            m_View.enabled = false;
            m_Player.Stop();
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
            m_View.texture = null;
            m_View.enabled = false;
        }
    }
}
