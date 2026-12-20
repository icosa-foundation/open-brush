using MoonSharp.Interpreter;
namespace TiltBrush
{
    [LuaDocsDescription("Various actions related to selections of strokes and widgets")]
    [MoonSharpUserData]
    public static class SelectionApiWrapper
    {
        [LuaSafe]
        public static void Deselect() => SelectionManager.m_Instance.ClearActiveSelection();

        [LuaDocsDescription("Duplicates the currently selected items")]
        [LuaDocsExample("Selection:Duplicate()")]
        [LuaSafe]
        public static void Duplicate() => ApiMethods.DuplicateSelection();

        [LuaDocsDescription("Groups or ungroups the currently selected strokes and widgets")]
        [LuaDocsExample("Selection:Group()")]
        [LuaSafe]
        public static void Group() => ApiMethods.ToggleGroupStrokesAndWidgets();

        [LuaDocsDescription("Inverts the current selection")]
        [LuaDocsExample("Selection:Invert()")]
        [LuaSafe]
        public static void Invert() => ApiMethods.InvertSelection();

        [LuaDocsDescription("Flips (mirrors) the current selected items horizontally")]
        [LuaDocsExample("Selection:Flip()")]
        [LuaSafe]
        public static void Flip() => ApiMethods.FlipSelection();

        [LuaDocsDescription("Changes the color of all currently selected brush strokes")]
        [LuaDocsExample("Selection:Recolor()")]
        [LuaSafe]
        public static void Recolor() => ApiMethods.RecolorSelection();

        [LuaDocsDescription("Changes the brush type for all currently selected brush strokes")]
        [LuaDocsExample("Selection:Rebrush()")]
        [LuaSafe]
        public static void Rebrush() => ApiMethods.RebrushSelection();

        [LuaDocsDescription("Changes the size of all currently selected brush strokes")]
        [LuaDocsExample("Selection:Resize()")]
        [LuaSafe]
        public static void Resize() => ApiMethods.ResizeSelection();

        [LuaDocsDescription("Trims control points from all selected brush strokes. Resulting empty strokes are deleted.")]
        [LuaDocsExample("Selection:Trim(5)")]
        [LuaDocsParameter("count", "The number of points to trim from each stroke")]
        [LuaSafe]
        public static void Trim(int count) => ApiMethods.TrimSelection(count);
    }
}
