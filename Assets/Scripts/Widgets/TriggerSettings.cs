// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;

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

        public TriggerActionEntry(TriggerAction action, CanvasScript target, string scriptName,
            Dictionary<string, string> scriptParameters = null)
        {
            Action = action;
            Target = target;
            ScriptName = scriptName;
            ScriptParameters = scriptParameters;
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

        // The first action retains the original portal fields. Never mutate the tail
        // in place because clones and undo commands share settings snapshots.
        private TriggerActionEntry[] m_Additional;
        public int Count => 1 + (m_Additional?.Length ?? 0);
        public TriggerActionEntry this[int index] => index == 0
            ? new TriggerActionEntry(Action, Target, ScriptName, ScriptParameters) : m_Additional[index - 1];

        public bool ContainsTarget(CanvasScript layer, int except = -1)
        {
            for (int i = 0; i < Count; ++i)
            {
                if (i != except && this[i].Target == layer) { return true; }
            }
            return false;
        }

        public TriggerSettings WithAction(int index, TriggerAction action, CanvasScript target = null,
            string scriptName = null, Dictionary<string, string> scriptParameters = null)
        {
            if (action == TriggerAction.RunScript) { target = null; }
            else { scriptName = null; scriptParameters = null; }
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
                result.m_Additional[index - 1] = new TriggerActionEntry(action, target, scriptName, scriptParameters);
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
            }
            result.m_Additional = Count == 2 ? null : new TriggerActionEntry[Count - 2];
            for (int i = 1; i < Count - 1; ++i)
            {
                result.m_Additional[i - 1] = this[i < index ? i : i + 1];
            }
            return result;
        }

        public TriggerSettings ClearTarget(CanvasScript layer)
        {
            for (int i = 0; i < Count; ++i)
            {
                if (layer != null && this[i].Target == layer)
                {
                    return WithAction(i, this[i].Action, null);
                }
            }
            return this;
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
                ClearIfTarget(item.WidgetScript, removed, parent);
            }
        }

        public static void ClearIfTarget(GrabWidget widget, CanvasScript layer, BaseCommand parent)
        {
            if (widget is TriggerWidgetBase trigger && layer != null && trigger.Settings.ContainsTarget(layer))
            {
                new EditTriggerCommand(trigger, trigger.Settings.ClearTarget(layer), parent);
            }
        }
    }
}
