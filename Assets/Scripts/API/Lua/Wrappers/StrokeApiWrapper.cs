using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    [LuaDocsDescription("A specific brush stroke")]
    [MoonSharpUserData]
    public class StrokeApiWrapper
    {
        public Stroke _Stroke;

        private PathApiWrapper m_Path;
        private uint m_PathRevision;

        [LuaDocsDescription("The stroke's path. Each transform's scale represents pen pressure.")]
        public PathApiWrapper path
        {
            get
            {
                if (_Stroke == null) return new PathApiWrapper();
                if (m_Path == null || m_PathRevision != _Stroke.DataRevision)
                {
                    int count = _Stroke.m_ControlPoints.Length;
                    var path = new List<TrTransform>(count);
                    for (int i = 0; i < count; i++)
                    {
                        var cp = _Stroke.m_ControlPoints[i];
                        var tr = TrTransform.TRS(cp.m_Pos, cp.m_Orient, cp.m_Pressure);
                        path.Add(tr);
                    }
                    m_Path = new PathApiWrapper(path);
                    m_PathRevision = _Stroke.DataRevision;
                }
                return m_Path;
            }
            set
            {
                var original = _Stroke.m_ControlPoints;
                if (value == null || value.count == 0 || original.Length == 0)
                    throw new ScriptRuntimeException("A stroke path needs at least one control point.");

                // A Path carries position, orientation and pressure. Preserve the
                // original timestamps and colour samples at matching path positions.
                var points = new PointerManager.ControlPoint[value.count];
                var colors = _Stroke.m_OverrideColors;
                bool resizeColors = colors != null && points.Length != original.Length;
                var resized = resizeColors ? new List<Color32?>(points.Length) : colors;
                for (int i = 0; i < points.Length; ++i)
                {
                    var tr = value._Path[i];
                    double sample = (double)i * (original.Length - 1) / System.Math.Max(1, points.Length - 1);
                    int left = (int)sample;
                    int right = System.Math.Min(left + 1, original.Length - 1);
                    double t = sample - left;
                    points[i] = new PointerManager.ControlPoint
                    {
                        m_Pos = tr.translation,
                        m_Orient = tr.rotation,
                        m_Pressure = tr.scale,
                        m_TimestampMs = (uint)System.Math.Round(
                            (1 - t) * original[left].m_TimestampMs + t * original[right].m_TimestampMs)
                    };
                    if (!resizeColors) continue;
                    Color32? a = left < colors.Count ? colors[left] : null;
                    Color32? b = right < colors.Count ? colors[right] : null;
                    resized.Add(a.HasValue && b.HasValue
                        ? Color32.Lerp(a.Value, b.Value, (float)t)
                        : t < 0.5 ? a : b);
                }
                EditStroke(() =>
                {
                    _Stroke.m_ControlPoints = points;
                    _Stroke.m_ControlPointsToDrop = new bool[points.Length];
                    _Stroke.m_OverrideColors = resized;
                    m_Path = null;
                }, geometry: true);
            }
        }

        private void EditStroke(System.Action edit, bool geometry = false)
        {
            // Capture peer relationships before changing the driver. Lua setters
            // are direct edits, so no command event will refresh the IMM drawing.
            var canvas = _Stroke.Canvas;
            if (canvas == App.Scene.SelectionCanvas) canvas = _Stroke.m_PreviousCanvas;
            using var peers = !SymmetryPeerEditing.IsLinked(_Stroke) ? null :
                geometry ? new RederiveSymmetryGroupCommand(_Stroke) :
                RederiveSymmetryGroupCommand.Appearance(_Stroke);
            _Stroke.RebuildPreservingVisibility(edit);
            peers?.Redo();
            App.Scene.animationUI_manager?.NotifyDrawingContentChanged(canvas);
            SketchMemoryScript.m_Instance.MarkUnrecordedChange();
        }

        [LuaDocsDescription("The stroke's brush type")]
        public string brushType
        {
            get => _Stroke == null ? null : BrushCatalog.m_Instance.GetBrush(_Stroke.m_BrushGuid)?.Description;
            set
            {
                var brush = ApiMethods.LookupBrushDescriptor(value);
                if (brush != null && brush.m_Guid != _Stroke.m_BrushGuid)
                    EditStroke(() => _Stroke.m_BrushGuid = brush.m_Guid);
            }
        }

        [LuaDocsDescription("The stroke's size")]
        public float brushSize
        {
            get => _Stroke.m_BrushSize;
            set
            {
                if (value != _Stroke.m_BrushSize) EditStroke(() => _Stroke.m_BrushSize = value);
            }
        }

        [LuaDocsDescription("The base brush color. Per-point colors can override it.")]
        public ColorApiWrapper brushColor
        {
            get => new(_Stroke.m_Color);
            set
            {
                if (value._Color != _Stroke.m_Color) EditStroke(() => _Stroke.m_Color = value._Color);
            }
        }

        [LuaDocsDescription("A Lua array of RGBA colors in path order, starting at index 1. Assign the array back to replace all point colors in one edit.")]
        public ColorApiWrapper[] pointColors
        {
            get
            {
                var colors = new ColorApiWrapper[count];
                for (int i = 0; i < colors.Length; ++i)
                    colors[i] = new ColorApiWrapper(_Stroke.GetColor(i));
                return colors;
            }
            set
            {
                if (_Stroke == null || value == null || value.Length != count)
                    throw new ScriptRuntimeException("Expected one color for each stroke control point.");
                var colors = new List<Color32?>(value.Length);
                bool changed = false;
                for (int i = 0; i < value.Length; ++i)
                {
                    if (value[i] == null)
                        throw new ScriptRuntimeException($"Missing stroke color at position {i + 1}.");
                    Color32 color = value[i]._Color;
                    colors.Add(color);
                    changed |= !color.Equals(_Stroke.GetColor(i));
                }
                if (!changed) return;
                EditStroke(() =>
                {
                    _Stroke.m_OverrideColors = colors;
                    _Stroke.m_ColorOverrideMode = ColorOverrideMode.Replace;
                });
            }
        }

        [LuaDocsDescription("Remove all per-point colors and opacity overrides to use the base brush color.")]
        [LuaDocsExample("myStroke:ClearPointColors()")]
        public void ClearPointColors()
        {
            if (_Stroke == null || _Stroke.m_OverrideColors == null) return;
            EditStroke(() =>
            {
                _Stroke.m_OverrideColors = null;
                _Stroke.m_ColorOverrideMode = ColorOverrideMode.None;
            });
        }

        [LuaDocsDescription("The layer the stroke is on")]
        public LayerApiWrapper layer
        {
            get => _Stroke != null ? new LayerApiWrapper(_Stroke.Canvas) : null;
            set => MoveToLayer(_Stroke, value._CanvasScript);
        }

        /// Moves a stroke to a layer, taking the rest of its linked symmetry group with it, so
        /// the group stays in one layer under a mirror there. Unrecorded, as Lua edits are.
        internal static void MoveToLayer(Stroke stroke, CanvasScript layer)
        {
            if (stroke.Canvas == layer) { return; }
            if (SymmetryPeerEditing.IsLinked(stroke) && stroke.SymmetryPeerGroup.Mirror.Canvas != layer)
            {
                SymmetryMirrors.EndSelectionOwnedBy(stroke.SymmetryPeerGroup.Mirror);
                var move = new MoveSymmetryGroupsToLayerCommand(new[] { stroke.SymmetryPeerGroup }, layer);
                move.Redo();
                move.ForgetDrawingHistory();
            }
            stroke.SetParentKeepWorldPosition(layer);
            App.Scene.animationUI_manager?.CommitUnrecordedDrawingEdit(layer);
            SketchMemoryScript.m_Instance.MarkUnrecordedChange();
        }

        [LuaDocsDescription("The group this stroke is part of")]
        public GroupApiWrapper group
        {
            get => _Stroke != null ? new GroupApiWrapper(_Stroke.Group, layer._CanvasScript) : null;
            set
            {
                if (_Stroke.Group == value._Group) return;
                _Stroke.Group = value._Group;
                SketchMemoryScript.m_Instance.MarkUnrecordedChange();
            }
        }

        public StrokeApiWrapper(Stroke stroke)
        {
            _Stroke = stroke;
        }

        public override string ToString()
        {
            return _Stroke == null ? "Empty Stroke" : $"{brushType} stroke on {layer._CanvasScript.name})";
        }

        // Highly experimental
        [LuaDocsDescription("Assigns the material from another brush type to this stroke (Experimental. Results are unpredictable and are not saved with the scene)")]
        [LuaDocsExample(@"myStroke.ChangeMaterial(""Light"")")]
        [LuaDocsParameter("brushName", "The name (or guid) of the brush to get the material from")]
        public void ChangeMaterial(string brushName)
        {
            var brush = ApiMethods.LookupBrushDescriptor(brushName);
            _Stroke.RequireBrushBatch().ReplaceMaterial(brush.Material);
        }

        [LuaDocsDescription("Gets or sets a control point by index")]
        public TrTransform this[int index]
        {
            get => Utils.WrappedIndexerGet(() => path._Path[index]);
            set => Utils.WrappedIndexerSet(() =>
            {
                var newPath = path._Path.ToList();
                newPath[index] = value;
                path = new PathApiWrapper(newPath);
            });
        }

        [LuaDocsDescription("The number of control points in this stroke")]
        public int count => _Stroke?.m_ControlPoints.Length ?? 0;

        [LuaDocsDescription("Deletes the current stroke")]
        [LuaDocsExample("myStroke:Delete()")]
        public void Delete()
        {
            DeleteWithoutHistory(_Stroke);
            _Stroke = null;
        }

        internal static void DeleteWithoutHistory(Stroke stroke)
        {
            var memory = SketchMemoryScript.m_Instance;
            // A retained list can still point at a stroke already deleted by another script.
            if (stroke?.m_NodeByTime?.List != memory.GetMemoryList) return;
            memory.RemoveMemoryObject(stroke);
            stroke.Uncreate();
            memory.MarkUnrecordedChange();
        }

        [LuaDocsDescription("Adds this stroke to the current selection")]
        [LuaDocsExample("myStroke:Select()")]
        public void Select()
        {
            SelectionManager.m_Instance.SelectStrokes(new List<Stroke> { _Stroke });
        }

        [LuaDocsDescription("Removes this stroke from the current selection")]
        [LuaDocsExample("myStroke:Deselect()")]
        public void Deselect() => SelectionManager.m_Instance.DeselectStrokes(new[] { _Stroke });

        [LuaDocsDescription("Adds multiple strokes to the current selection")]
        [LuaDocsExample("Stroke:SelectMultiple(0, 4) --Adds the first 5 strokes on the sketch")]
        [LuaDocsParameter("from", "Start stroke index (0 is the first stroke that was drawn")]
        [LuaDocsParameter("to", "End stroke index")]
        public static void SelectRange(int from, int to) => ApiMethods.SelectStrokes(from, to);

        [LuaDocsDescription("Joins multiple strokes into one stroke")]
        [LuaDocsExample("newStroke = myStroke:JoinRange(0, 10)")]
        [LuaDocsParameter("from", "Start stroke index (0 is the first stroke that was drawn")]
        [LuaDocsParameter("to", "End stroke index")]
        public StrokeApiWrapper JoinRange(int from, int to) => new(ApiMethods.JoinStrokes(from, to));

        [LuaDocsDescription("Joins a stroke with the previous stroke")]
        [LuaDocsExample("newStroke = myStroke:JoinToPrevious()")]
        public StrokeApiWrapper JoinToPrevious() => new(ApiMethods.JoinPreviousStroke(_Stroke));

        [LuaDocsDescription("Appends this stroke to another stroke in the same drawing.")]
        [LuaDocsExample("newStroke = myStroke:Join(otherStroke)")]
        [LuaDocsParameter("stroke2", "The destination stroke")]
        public StrokeApiWrapper Join(StrokeApiWrapper stroke2) => new(ApiMethods.JoinStrokes(_Stroke, stroke2._Stroke));

        [LuaDocsDescription("Imports the file with the specified name from the user's Sketches folder and merges it's strokes into the current sketch")]
        [LuaDocsExample("Stroke:MergeFrom(string name)")]
        [LuaDocsParameter("name", "Name of the file to be merged")]
        public void MergeFrom(string name) => ApiMethods.MergeNamedFile(name);

        [LuaDocsDescription("Hides the section of the stroke that is outside the specified range")]
        [LuaDocsParameter("clipStart", "The amount of the stroke to hide from the start (0-1)")]
        [LuaDocsParameter("clipEnd", "The amount of the stroke to hide from the end (0-1)")]
        [LuaDocsExample("myStroke:SetShaderClipping(0.1, 0.9)")]
        public void SetShaderClipping(float clipStart, float clipEnd)
        {
            _Stroke.SetShaderClipping(clipStart, clipEnd);
        }

        [LuaDocsDescription("Changes a shader float parameter")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("value", "The new value")]
        [LuaDocsExample("myStroke:SetShaderFloat(\"_EmissionGain\", 0.5)")]
        public void SetShaderFloat(string parameter, float value)
        {
            try
            {
                _Stroke.SetShaderFloat(parameter, value);
            }
            catch (StrokeShaderModifierException e) { LuaManager.LogLuaError(e); }
        }

        [LuaDocsDescription("Changes a shader color parameter")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("color", "The new color")]
        [LuaDocsExample("myStroke:SetShaderColor(\"_TintColor\", Color.red)")]
        public void SetShaderColor(string parameter, ColorApiWrapper color)
        {
            try
            {
                _Stroke.SetShaderColor(parameter, color);
            }
            catch (StrokeShaderModifierException e) { LuaManager.LogLuaError(e); }
        }

        [LuaDocsDescription("Changes a shader texture parameter")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("image", "The new image to use as a texture")]
        [LuaDocsExample("myStroke:SetShaderTexture(\"_MainTex\", myImage)")]
        public void SetShaderTexture(string parameter, ImageApiWrapper image)
        {
            var texture = image._ImageWidget.ReferenceImage.FullSize;
            try
            {
                _Stroke.SetShaderTexture(parameter, texture);
            }
            catch (StrokeShaderModifierException e) { LuaManager.LogLuaError(e); }
        }

        [LuaDocsDescription("Changes a shader vector parameter")]
        [LuaDocsParameter("parameter", "The shader parameter name")]
        [LuaDocsParameter("x", "The new x value")]
        [LuaDocsParameter("y", "The new y value")]
        [LuaDocsParameter("z", "The new z value")]
        [LuaDocsParameter("w", "The new w value")]
        [LuaDocsExample("myStroke:SetShaderVector(\"_TimeOverrideValue\", 0.5, 0, 0, 0)")]
        public void SetShaderVector(string parameter, float x, float y = 0, float z = 0, float w = 0)
        {
            try
            {
                _Stroke.SetShaderVector(parameter, x, y, z, w);
            }
            catch (StrokeShaderModifierException e) { LuaManager.LogLuaError(e); }
        }
    }
}
