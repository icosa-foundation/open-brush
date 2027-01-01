using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
namespace TiltBrush
{
    [LuaDocsDescription("The list of Guides in the scene. (You don't instantiate this yourself. Access this via Sketch.guides)")]
    [MoonSharpUserData]
    public class GuideListApiWrapper
    {
        [MoonSharpHidden]
        public List<StencilWidget> _Guides;

        [LuaDocsDescription("Returns the last guide that was selected")]
        [LuaSafe]
        public GuideApiWrapper lastSelected => new(SelectionManager.m_Instance.LastSelectedStencil);

        [LuaDocsDescription("Returns the last Guide")]
        [LuaSafe]
        public GuideApiWrapper last => (_Guides == null || _Guides.Count == 0) ? null : new GuideApiWrapper(_Guides[^1]);

        public GuideListApiWrapper()
        {
            _Guides = new List<StencilWidget>();
        }

        public GuideListApiWrapper(List<StencilWidget> guides)
        {
            _Guides = guides;
        }

        [LuaDocsDescription(@"Gets or sets the state of ""Enable guides""")]
        [LuaSafe]
        public bool enabled
        {
            get => WidgetManager.m_Instance.StencilsDisabled;
            [LuaSafe]
            set => WidgetManager.m_Instance.StencilsDisabled = value;
        }

        [LuaDocsDescription("Returns the guide at the specified index")]
        [LuaSafe]
        public GuideApiWrapper this[int index] => new(Utils.WrappedIndexerGet(() => _Guides[index]));

        [LuaDocsDescription("The number of guides")]
        [LuaSafe]
        public int count => _Guides?.Count ?? 0;

    }
}