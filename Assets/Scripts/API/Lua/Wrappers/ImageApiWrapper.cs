using System;
using System.IO;
using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("An image widget")]
    [MoonSharpUserData]
    public class ImageApiWrapper
    {
        public ImageWidget _ImageWidget;

        public ImageApiWrapper(ImageWidget widget)
        {
            _ImageWidget = widget;
        }

        [LuaDocsDescription("The index of the active widget")]
        [LuaSafe]
        public int index => WidgetManager.m_Instance.GetActiveWidgetIndex(_ImageWidget);

        [LuaDocsDescription("Returns a string representation of the image widget")]
        [LuaDocsReturnValue("The string representation of the image widget")]
        [LuaSafe]
        public override string ToString()
        {
            return $"Image({_ImageWidget})";
        }

        [LuaDocsDescription("The layer the image is on")]
        [LuaSafe]
        public LayerApiWrapper layer
        {
            get => _ImageWidget != null ? new LayerApiWrapper(_ImageWidget.Canvas) : null;
            [LuaSafe]
            set => ApiMethods.MoveWidgetToLayer(_ImageWidget, value._CanvasScript);
        }

        [LuaDocsDescription("The group this image is part of")]
        [LuaSafe]
        public GroupApiWrapper group
        {
            get => _ImageWidget != null ? new GroupApiWrapper(_ImageWidget.Group, layer._CanvasScript) : null;
            [LuaSafe]
            set => _ImageWidget.Group = value._Group;
        }

        [LuaDocsDescription("The transform of the image widget")]
        [LuaSafe]
        public TrTransform transform
        {
            get => ApiMethods.GetWidgetTransform(_ImageWidget);
            [LuaSafe]
            set
            {
                ApiMethods.SetWidgetTransform(_ImageWidget, value);
            }
        }

        [LuaDocsDescription("The 3D position of the Image Widget")]
        [LuaSafe]
        public Vector3 position
        {
            get => transform.translation;
            [LuaSafe]
            set => transform = TrTransform.TRS(value, transform.rotation, transform.scale);
        }

        [LuaDocsDescription("The 3D orientation of the Image Widget")]
        [LuaSafe]
        public Quaternion rotation
        {
            get => transform.rotation;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, value, transform.scale);
        }

        [LuaDocsDescription("The scale of the image widget")]
        [LuaSafe]
        public float scale
        {
            get => transform.scale;
            [LuaSafe]
            set => transform = TrTransform.TRS(transform.translation, transform.rotation, value);
        }

        [LuaDocsDescription("Whether the widget is visible or not")]
        [LuaSafe]
        public bool visible
        {
            get => _ImageWidget.IsHiding();
            [LuaSafe]
            set => _ImageWidget.Show(value);
        }

        [LuaDocsDescription("The aspect ration of the image")]
        [LuaSafe]
        public float aspect => _ImageWidget.ReferenceImage.ImageAspect;

        [LuaDocsDescription("The filename of the image")]
        public string filename => _ImageWidget.FileName;

        [LuaDocsDescription("Get a pixel color from the image")]
        [LuaDocsExample(@"myColor = myImage:GetPixel(10, 20)")]
        [LuaDocsParameter("x", "The x coordinate of the pixel")]
        [LuaDocsParameter("x", "The y coordinate of the pixel")]
        [LuaDocsReturnValue("The pixel color")]
        [LuaSafe]
        public ColorApiWrapper GetPixel(int x, int y)
        {
            return new ColorApiWrapper(_ImageWidget.ReferenceImage.FullSize.GetPixel(x, y));
        }

        [LuaDocsDescription("Imports an image widget from MediaLibrary/Images or a URL permitted for image responses by Flags.PluginWebRequestRules; Flags.EnablePluginWebRequests permits any HTTP(S) host")]
        [LuaDocsExample(@"Image:Import(""test.png"")")]
        [LuaDocsParameter("location", "A filename in MediaLibrary/Images, or an HTTP(S) URL permitted by the Lua network configuration")]
        [LuaDocsReturnValue("The imported image widget")]
        public static ImageApiWrapper Import(string location)
        {
            WebRequestApiWrapper.EnsureLuaNetworkAccessForLocation(location, "image");
            return new ImageApiWrapper(ApiMethods.ImportImage(
                location,
                allowRedirects: WebRequestApiWrapper.AllowsLuaNetworkRedirects,
                requiredContentTypePrefix: "image/"));
        }

        [LuaDocsDescription("Selects the image widget")]
        [LuaDocsExample(@"myImage:Select()")]
        [LuaSafe]
        public void Select() => ApiMethods.SelectWidget(_ImageWidget);

        [LuaDocsDescription("Removes the image from the current selection")]
        [LuaDocsExample("myImage:Deselect()")]
        [LuaSafe]
        public void Deselect() => ApiMethods.DeselectWidget(_ImageWidget);

        [LuaDocsDescription("Deletes the image widget")]
        [LuaDocsExample(@"myImage:Delete()")]
        [LuaSafe]
        public void Delete() => ApiMethods.DeleteWidget(_ImageWidget);

        [LuaDocsDescription("Extrudes the image widget with the specified depth and color")]
        [LuaDocsExample(@"Image:Extrude(5, Color.green)")]
        [LuaDocsParameter("depth", "The depth of the extrusion")]
        [LuaDocsParameter("color", "The color of the extrusion")]
        [LuaSafe]
        public void Extrude(float depth, ColorApiWrapper color = null)
        {
            WidgetPropertyCommand.Set(_ImageWidget, "ImageExtrusion", (depth, color?._Color ?? UnityEngine.Color.white),
                w => (w.ExtrusionDepth, w.ExtrusionColor), (w, v) => w.SetExtrusion(v.Item1, v.Item2));
        }

        [LuaDocsDescription("Encodes the image as a form")]
        [LuaDocsExample(@"formdata = myImage:FormEncode()")]
        [LuaDocsReturnValue("The encoded image so it can be submitted as a response to a HTML form")]
        public string FormEncode() => Convert.ToBase64String(File.ReadAllBytes(_ImageWidget.ReferenceImage.FileFullPath));

        [LuaDocsDescription("Saves an image as a png based on base64 data")]
        [LuaDocsExample(@"Image:SaveBase64(someData, ""image.png"")")]
        [LuaDocsParameter("base64", "The base64 data for the image")]
        [LuaDocsParameter("filename", "The filename to save as")]
        public string SaveBase64(string base64, string filename) => ApiMethods.SaveBase64(base64, filename);
    }
}
