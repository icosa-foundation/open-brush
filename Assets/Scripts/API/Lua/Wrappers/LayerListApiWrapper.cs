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
        private Dictionary<int, (string Name, System.Func<CanvasScript> Open)> m_Stored;

        internal static LayerListApiWrapper FromSketch()
        {
            var manager = App.Scene.animationUI_manager;
            if (manager == null || manager.GetTimelineLength() == 0)
                return new LayerListApiWrapper(App.Scene.LayerCanvases.ToList());

            var result = new LayerListApiWrapper();
            foreach (int track in manager.ActiveTrackIndexes())
            {
                var frame = manager.Timeline[track].Frames[manager.FrameOn];
                if (frame.Canvas == null && !frame.DrawingId.IsEmpty)
                {
                    result.m_Stored ??= new();
                    result.m_Stored.Add(result.count, (manager.GetTrackLayerSerialized(track).Name,
                        manager.CaptureStoredDrawing(frame.DrawingId)));
                }
                result._Layers.Add(frame.Canvas);
            }
            return result;
        }

        private CanvasScript Resolve(int index)
        {
            if (m_Stored != null && m_Stored.TryGetValue(index, out var stored))
            {
                var canvas = stored.Open?.Invoke();
                if (canvas == null) throw new ScriptRuntimeException("This drawing no longer belongs to the sketch.");
                _Layers[index] = canvas;
                m_Stored.Remove(index);
            }
            return _Layers[index];
        }

        private string LayerName(int index) =>
            m_Stored != null && m_Stored.TryGetValue(index, out var stored) ? stored.Name : _Layers[index].name;

        [LuaDocsDescription("Returns the last layer")]
        public LayerApiWrapper last => this[count - 1];

        public LayerListApiWrapper()
        {
            _Layers = new List<CanvasScript>();
        }

        public LayerListApiWrapper(List<CanvasScript> layers)
        {
            _Layers = layers;
        }

        [LuaDocsDescription("Returns the layer at the given index")]
        public LayerApiWrapper this[int index] => new(Utils.WrappedIndexerGet(() => Resolve(index)));

        [LuaDocsDescription("Returns the layer with the given name")]
        public LayerApiWrapper this[string name] => this[Enumerable.Range(0, count).First(i => LayerName(i) == name)];

        [LuaDocsDescription("Returns the main layer")]
        public LayerApiWrapper main => this[0];

        [LuaDocsDescription("The number of layers")]
        public int count => _Layers?.Count ?? 0;

        [LuaDocsDescription("Returns the active layer")]
        public LayerApiWrapper active
        {
            get => new(App.Scene.ActiveCanvas);
            set => App.Scene.ActiveCanvas = value._CanvasScript;
        }

    }
}