// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using System.Linq;

namespace TiltBrush
{
    // Zero values preserve the meaning of legacy portal records.
    public enum TriggerAction { LoadSketch, ShowLayer, HideLayer, ToggleLayer, RunScript }
    public enum TriggerAppearance { Thumbnail, Invisible, Visible }

    public readonly struct TriggerActionEntry
    {
        public readonly TriggerAction Action;
        public readonly CanvasScript Target;
        public readonly string ScriptName;
        public readonly Dictionary<string, string> ScriptParameters;
        public readonly Dictionary<string, CanvasScript> ScriptLayerParameters;

        public TriggerActionEntry(TriggerAction action, CanvasScript target, string scriptName,
            Dictionary<string, string> scriptParameters = null,
            Dictionary<string, CanvasScript> scriptLayerParameters = null)
        {
            Action = action;
            Target = target;
            ScriptName = scriptName;
            ScriptParameters = scriptParameters;
            ScriptLayerParameters = scriptLayerParameters;
        }
    }

    public struct TriggerSettings
    {
        public TriggerAction Action;
        public TriggerAppearance Appearance;
        public CanvasScript Target;
        public string Destination;
        public string ScriptName;
        public Dictionary<string, string> ScriptParameters;
        public Dictionary<string, CanvasScript> ScriptLayerParameters;

        // The first action retains the original portal fields. Never mutate the tail
        // in place because clones and undo commands share settings snapshots.
        private TriggerActionEntry[] m_Additional;
        public int Count => 1 + (m_Additional?.Length ?? 0);
        public TriggerActionEntry this[int index] => index == 0
            ? new TriggerActionEntry(Action, Target, ScriptName, ScriptParameters, ScriptLayerParameters) : m_Additional[index - 1];

        public bool ContainsTarget(CanvasScript layer, int except = -1)
        {
            for (int i = 0; i < Count; ++i)
            {
                if (i != except && this[i].Target == layer) { return true; }
            }
            return false;
        }

        public TriggerSettings WithAction(int index, TriggerAction action, CanvasScript target = null,
            string scriptName = null, Dictionary<string, string> scriptParameters = null,
            Dictionary<string, CanvasScript> scriptLayerParameters = null)
        {
            if (action == TriggerAction.RunScript) { target = null; }
            else { scriptName = null; scriptParameters = null; scriptLayerParameters = null; }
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
                result.ScriptName = scriptName;
                result.ScriptParameters = scriptParameters;
                result.ScriptLayerParameters = scriptLayerParameters;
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
                result.m_Additional[index - 1] = new TriggerActionEntry(action, target, scriptName, scriptParameters, scriptLayerParameters);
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
                result.ScriptName = this[1].ScriptName;
                result.ScriptParameters = this[1].ScriptParameters;
                result.ScriptLayerParameters = this[1].ScriptLayerParameters;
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
                if (entry.Target == layer || entry.ScriptLayerParameters?.ContainsValue(layer) == true)
                    return true;
            }
            return false;
        }

        // Moving onto a layer only invalidates native targets. Deletion also clears Lua arguments.
        public TriggerSettings ClearNativeTarget(CanvasScript layer)
        {
            if (layer == null) { return this; }
            for (int i = 0; i < Count; ++i)
            {
                if (this[i].Target == layer) { return WithAction(i, this[i].Action); }
            }
            return this;
        }

        public TriggerSettings ClearLayerReferences(CanvasScript layer)
        {
            var result = ClearNativeTarget(layer);
            if (layer == null) { return result; }
            for (int i = 0; i < Count; ++i)
            {
                var entry = this[i];
                if (entry.ScriptLayerParameters?.ContainsValue(layer) == true)
                {
                    // Keep the original dictionary intact for undo and duplicated widgets.
                    var remaining = entry.ScriptLayerParameters.Where(p => p.Value != layer)
                        .ToDictionary(p => p.Key, p => p.Value);
                    result = result.WithAction(i, entry.Action, null, entry.ScriptName,
                        entry.ScriptParameters, remaining.Count == 0 ? null : remaining);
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

        public static void ClearIfTarget(GrabWidget widget, CanvasScript layer, BaseCommand parent)
        {
            if (widget is TriggerWidgetBase trigger && layer != null && trigger.Settings.ContainsTarget(layer))
            {
                new EditTriggerCommand(trigger, trigger.Settings.ClearNativeTarget(layer), parent);
            }
        }
    }
}
