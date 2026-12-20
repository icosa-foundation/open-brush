// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using System.Linq;

namespace TiltBrush
{
    // Zero values preserve the meaning of legacy portal records.
    public enum TriggerAction { LoadSketch, ShowLayer, HideLayer, ToggleLayer, RunScript }
    public enum TriggerAppearance { Thumbnail, Invisible, Visible }
    // Serialized in .tilt files. Legacy triggers default to pointing.
    public enum TriggerGesture
    {
        PointAndClick = 0, Touch = 1, Grab = 2, LookAt = 3, Point = 4,
        Enter = 5, Exit = 6, TouchEnd = 7, Hit = 8
    }

    public readonly struct TriggerActionEntry
    {
        public readonly TriggerAction Action;
        public readonly CanvasScript Target;
        public readonly TriggerScriptBinding Script;
        public readonly Dictionary<string, string> ScriptParameters;
        public readonly Dictionary<string, CanvasScript> ScriptLayerParameters;
        public readonly Dictionary<string, CanvasScript[]> ScriptLayerLists;

        public TriggerActionEntry(TriggerAction action, CanvasScript target, TriggerScriptBinding script,
            Dictionary<string, string> scriptParameters = null,
            Dictionary<string, CanvasScript> scriptLayerParameters = null,
            Dictionary<string, CanvasScript[]> scriptLayerLists = null)
        {
            Action = action;
            Target = target;
            Script = script;
            ScriptParameters = scriptParameters;
            ScriptLayerParameters = scriptLayerParameters;
            ScriptLayerLists = scriptLayerLists;
        }
    }

    public struct TriggerSettings
    {
        public TriggerAction Action;
        public TriggerAppearance Appearance;
        public TriggerGesture Gesture;
        public CanvasScript Target;
        public string Destination;
        public TriggerScriptBinding Script;
        public Dictionary<string, string> ScriptParameters;
        public Dictionary<string, CanvasScript> ScriptLayerParameters;
        public Dictionary<string, CanvasScript[]> ScriptLayerLists;

        // The first action retains the original portal fields. Never mutate the tail
        // in place because clones and undo commands share settings snapshots.
        private TriggerActionEntry[] m_Additional;
        public int Count => 1 + (m_Additional?.Length ?? 0);
        public TriggerActionEntry this[int index] => index == 0
            ? new TriggerActionEntry(Action, Target, Script, ScriptParameters, ScriptLayerParameters, ScriptLayerLists)
            : m_Additional[index - 1];

        public bool ContainsTarget(CanvasScript layer, int except = -1)
        {
            for (int i = 0; i < Count; ++i)
            {
                if (i != except && this[i].Target == layer) { return true; }
            }
            return false;
        }

        public TriggerSettings WithAction(int index, TriggerAction action, CanvasScript target = null,
            TriggerScriptBinding script = null, Dictionary<string, string> scriptParameters = null,
            Dictionary<string, CanvasScript> scriptLayerParameters = null,
            Dictionary<string, CanvasScript[]> scriptLayerLists = null)
        {
            if (action == TriggerAction.RunScript) { target = null; }
            else { script = null; scriptParameters = null; scriptLayerParameters = null; scriptLayerLists = null; }
            if (index < 0 || index > Count || action == TriggerAction.LoadSketch ||
                (index > 0 && Action == TriggerAction.LoadSketch) ||
                (target != null && ContainsTarget(target, index)))
            {
                throw new System.ArgumentException("Invalid trigger action");
            }
            var result = this;
            if (index == 0)
            {
                result.Action = action;
                result.Target = target;
                result.Script = script;
                result.ScriptParameters = scriptParameters;
                result.ScriptLayerParameters = scriptLayerParameters;
                result.ScriptLayerLists = scriptLayerLists;
                result.Destination = null;
                if (Appearance == TriggerAppearance.Thumbnail)
                {
                    result.Appearance = TriggerAppearance.Invisible;
                }
            }
            else
            {
                result.m_Additional = new TriggerActionEntry[System.Math.Max(index, Count - 1)];
                m_Additional?.CopyTo(result.m_Additional, 0);
                result.m_Additional[index - 1] = new TriggerActionEntry(action, target, script,
                    scriptParameters, scriptLayerParameters, scriptLayerLists);
            }
            return result;
        }

        public TriggerSettings WithoutAction(int index)
        {
            if (Count == 1 || index < 0 || index >= Count) { return this; }
            var result = this;
            if (index == 0)
            {
                result.Action = this[1].Action;
                result.Target = this[1].Target;
                result.Script = this[1].Script;
                result.ScriptParameters = this[1].ScriptParameters;
                result.ScriptLayerParameters = this[1].ScriptLayerParameters;
                result.ScriptLayerLists = this[1].ScriptLayerLists;
            }
            result.m_Additional = Count == 2 ? null : new TriggerActionEntry[Count - 2];
            for (int i = 1; i < Count - 1; ++i)
            {
                result.m_Additional[i - 1] = this[i < index ? i : i + 1];
            }
            return result;
        }

        // Script arguments may share a layer. Only native actions require distinct targets.
        public bool ReferencesLayer(CanvasScript layer)
        {
            if (layer == null) { return false; }
            for (int i = 0; i < Count; ++i)
            {
                var entry = this[i];
                if (entry.Target == layer || entry.ScriptLayerParameters?.ContainsValue(layer) == true ||
                    entry.ScriptLayerLists?.Values.Any(list => list.Contains(layer)) == true)
                    return true;
            }
            return false;
        }

        public TriggerSettings ClearLayerReferences(CanvasScript layer)
        {
            var result = this;
            if (layer == null) { return result; }
            for (int i = 0; i < Count; ++i)
            {
                var entry = this[i];
                if (entry.Target == layer)
                {
                    result = result.WithAction(i, entry.Action);
                }
                else if (entry.Action == TriggerAction.RunScript)
                {
                    // Keep the original dictionaries intact for undo and duplicated widgets.
                    var singles = entry.ScriptLayerParameters;
                    var lists = entry.ScriptLayerLists;
                    if (singles?.ContainsValue(layer) == true)
                    {
                        singles = singles.Where(p => p.Value != layer).ToDictionary(p => p.Key, p => p.Value);
                        if (singles.Count == 0) { singles = null; }
                    }
                    if (lists?.Values.Any(list => list.Contains(layer)) == true)
                    {
                        lists = lists.ToDictionary(p => p.Key, p => p.Value.Where(l => l != layer).ToArray());
                    }
                    if (singles != entry.ScriptLayerParameters || lists != entry.ScriptLayerLists)
                    {
                        result = result.WithAction(i, entry.Action, null, entry.Script,
                            entry.ScriptParameters, singles, lists);
                    }
                }
            }
            return result;
        }

        public static TriggerSettings ForSketch(string destination) =>
            new TriggerSettings { Destination = destination };

        public static TriggerSettings ForLayer(CanvasScript target) =>
            new TriggerSettings
            {
                Action = TriggerAction.ToggleLayer,
                Appearance = TriggerAppearance.Invisible,
                Target = target
            };
    }

    public class EditTriggerCommand : BaseCommand
    {
        private readonly TriggerWidgetBase m_Widget;
        private readonly TriggerSettings m_Before;
        private readonly TriggerSettings m_After;

        public EditTriggerCommand(TriggerWidgetBase widget, TriggerSettings settings,
            BaseCommand parent = null) : base(parent)
        {
            m_Widget = widget;
            m_Before = widget.Settings;
            m_After = settings;
        }

        public override bool NeedsSave => true;
        protected override void OnRedo() => m_Widget.Configure(m_After);
        protected override void OnUndo() => m_Widget.Configure(m_Before);

        public static void ClearReferences(CanvasScript removed, BaseCommand parent)
        {
            foreach (var item in WidgetManager.m_Instance.ActivePortalWidgets)
            {
                var trigger = item.WidgetScript;
                if (trigger.Settings.ReferencesLayer(removed))
                {
                    new EditTriggerCommand(trigger, trigger.Settings.ClearLayerReferences(removed), parent);
                }
            }
        }
    }
}
