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
        [LuaSafe]
        public int index => WidgetManager.m_Instance.GetActiveWidgetIndex(_VideoWidget);

        [LuaSafe]
        public override string ToString()
        {
            return $"CameraPath({_VideoWidget})";
        }

        [LuaDocsDescription("The layer the video is on")]
        [LuaSafe]
        public LayerApiWrapper layer
        {
            get => _VideoWidget != null ? new LayerApiWrapper(_VideoWidget.Canvas) : null;
            [LuaSafe]
            set => ApiMethods.MoveWidgetToLayer(_VideoWidget, value._CanvasScript);
        }

        [LuaDocsDescription("The group this video is part of")]
        [LuaSafe]
        public GroupApiWrapper group
        {
            get => _VideoWidget != null ? new GroupApiWrapper(_VideoWidget.Group, layer._CanvasScript) : null;
            [LuaSafe]
            set => _VideoWidget.Group = value._Group;
        }

        [LuaDocsDescription("The Transform (position, rotation, scale) of the Video Widget")]
        [LuaSafe]
        public TrTransform transform
        {
            get => ApiMethods.GetWidgetTransform(_VideoWidget);
            [LuaSafe]
            set
            {
                ApiMethods.SetWidgetTransform(_VideoWidget, value);
            }
        }

        [LuaDocsDescription("The 3D position of the Video Widget")]
        [LuaSafe]
        public Vector3 position
        {
            get => transform.translation;
            [LuaSafe]
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription("The 3D orientation of the Video Widget")]
        [LuaSafe]
        public Quaternion rotation
        {
            get => transform.rotation;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the Video Widget")]
        [LuaSafe]
        public float scale
        {
            get => transform.scale;
            [LuaSafe]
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
        [LuaSafe]
        public void Select() => ApiMethods.SelectWidget(_VideoWidget);

        [LuaDocsDescription("Removes this Video Widget from the current selection")]
        [LuaDocsExample("myVideo:Deselect()")]
        [LuaSafe]
        public void Deselect() => ApiMethods.DeselectWidget(_VideoWidget);

        [LuaDocsDescription("Deletes this Video Widget")]
        [LuaDocsExample("myVideo:Delete()")]
        [LuaSafe]
        public void Delete() => ApiMethods.DeleteWidget(_VideoWidget);
    }
}
