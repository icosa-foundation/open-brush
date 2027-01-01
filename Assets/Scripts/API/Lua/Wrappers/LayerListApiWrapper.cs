using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
namespace TiltBrush
{
    [LuaDocsDescription("The list of Layers in the scene. (You don't instantiate this yourself. Access this via Sketch.layers)")]
    [MoonSharpUserData]
    public class LayerListApiWrapper
    {
        [MoonSharpHidden]
        public List<CanvasScript> _Layers;

        [LuaDocsDescription("Returns the last layer")]
        [LuaSafe]
        public LayerApiWrapper last => new(_Layers[^1]);

        public LayerListApiWrapper()
        {
            _Layers = new List<CanvasScript>();
        }

        public LayerListApiWrapper(List<CanvasScript> layers)
        {
            _Layers = layers;
        }

        [LuaDocsDescription("Returns the layer at the given index")]
        [LuaSafe]
        public LayerApiWrapper this[int index] => new(Utils.WrappedIndexerGet(() => _Layers[index]));

        [LuaDocsDescription("Returns the layer with the given name")]
        [LuaSafe]
        public LayerApiWrapper this[string name] => new(_Layers.First(x => x.name == name));

        [LuaDocsDescription("Returns the main layer")]
        [LuaSafe]
        public LayerApiWrapper main => new(Utils.WrappedIndexerGet(() => _Layers[0]));

        [LuaDocsDescription("The number of layers")]
        [LuaSafe]
        public int count => _Layers?.Count ?? 0;

        [LuaDocsDescription("Returns the active layer")]
        [LuaSafe]
        public LayerApiWrapper active
        {
            get => new(App.Scene.ActiveCanvas);
            [LuaSafe]
            set => App.Scene.ActiveCanvas = value._CanvasScript;
        }

    }
}