using MoonSharp.Interpreter;
using UnityEngine;
namespace TiltBrush
{
    [LuaDocsDescription("A video widget")]
    [MoonSharpUserData]
    public class VideoApiWrapper
    {

        public VideoWidget _VideoWidget;

        public VideoApiWrapper(VideoWidget widget)
        {
            _VideoWidget = widget;
        }

        [LuaDocsDescription("Gets the index of this Video")]
        public int index => WidgetManager.m_Instance.GetActiveWidgetIndex(_VideoWidget);

        public override string ToString()
        {
            return $"Video({_VideoWidget})";
        }

        private VideoWidget PlaybackWidget => _VideoWidget != null && _VideoWidget.VideoController != null
            ? _VideoWidget : throw new ScriptRuntimeException("This video is no longer available.");

        [LuaDocsDescription("True once the video is prepared for playback")]
        public bool ready => PlaybackWidget.VideoController.Initialized && !failed;

        [LuaDocsDescription("True if the file is unavailable or playback failed")]
        public bool failed => PlaybackWidget.VideoController.Error != null;

        [LuaDocsDescription("Current playhead in seconds")]
        public float time => PlaybackWidget.VideoController.Time;

        [LuaDocsDescription("Video duration in seconds, or zero while loading")]
        public float length => PlaybackWidget.VideoController.Length;

        [LuaDocsDescription("Plays or pauses this video when its drawing is visible")]
        public bool playing
        {
            get => PlaybackWidget.VideoController.Playing;
            set => MediaPlaybackCommands.SetPlaying(PlaybackWidget, value);
        }

        [LuaDocsDescription("Playback volume from 0 to 1")]
        public float volume
        {
            get => PlaybackWidget.VideoController.Volume;
            set
            {
                if (float.IsNaN(value) || float.IsInfinity(value))
                    throw new ScriptRuntimeException("Expected a finite video volume.");
                MediaPlaybackCommands.SetVolume(PlaybackWidget, Mathf.Clamp01(value));
            }
        }

        [LuaDocsDescription("Whether the video repeats")]
        public bool loop
        {
            get => PlaybackWidget.VideoController.Loop;
            set => MediaPlaybackCommands.SetLoop(PlaybackWidget, value);
        }

        [LuaDocsDescription("The layer the video is on")]
        public LayerApiWrapper layer
        {
            get => _VideoWidget != null ? new LayerApiWrapper(_VideoWidget.Canvas) : null;
            set => ApiMethods.MoveWidgetToLayer(_VideoWidget, value._CanvasScript);
        }

        [LuaDocsDescription("The group this video is part of")]
        public GroupApiWrapper group
        {
            get => _VideoWidget != null ? new GroupApiWrapper(_VideoWidget.Group, layer._CanvasScript) : null;
            set => ApiMethods.SetWidgetGroup(_VideoWidget, value._Group);
        }

        [LuaDocsDescription("The Transform (position, rotation, scale) of the Video Widget")]
        public TrTransform transform
        {
            get => ApiMethods.GetWidgetTransform(_VideoWidget);
            set
            {
                ApiMethods.SetWidgetTransform(_VideoWidget, value);
            }
        }

        [LuaDocsDescription("The 3D position of the Video Widget")]
        public Vector3 position
        {
            get => transform.translation;
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription("The 3D orientation of the Video Widget")]
        public Quaternion rotation
        {
            get => transform.rotation;
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the Video Widget")]
        public float scale
        {
            get => transform.scale;
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription("Imports a video from MediaLibrary/Videos or a URL permitted for video responses by Flags.PluginWebRequestRules; Flags.EnablePluginWebRequests permits any HTTP(S) host")]
        [LuaDocsExample(@"myVideo = Video.Import(""myVideo.mp4"")")]
        [LuaDocsParameter("location", "A filename in MediaLibrary/Videos, or an HTTP(S) URL permitted by the Lua network configuration")]
        public static VideoApiWrapper Import(string location)
        {
            WebRequestApiWrapper.EnsureLuaNetworkAccessForLocation(location, "video");
            return new VideoApiWrapper(ApiMethods.ImportVideo(
                location,
                allowRedirects: WebRequestApiWrapper.AllowsLuaNetworkRedirects,
                requiredContentTypePrefix: "video/"));
        }

        [LuaDocsDescription("Adds this Video Widget to the current selection")]
        [LuaDocsExample("myVideo:Select()")]
        public void Select() => ApiMethods.SelectWidget(_VideoWidget);

        [LuaDocsDescription("Removes this Video Widget from the current selection")]
        [LuaDocsExample("myVideo:Deselect()")]
        public void Deselect() => ApiMethods.DeselectWidget(_VideoWidget);

        [LuaDocsDescription("Deletes this Video Widget")]
        [LuaDocsExample("myVideo:Delete()")]
        public void Delete() => ApiMethods.DeleteWidget(_VideoWidget);
    }
}
