// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

namespace TiltBrush
{
    // Zero values preserve the meaning of legacy portal records.
    public enum TriggerAction { LoadSketch, ShowLayer, HideLayer, ToggleLayer }
    public enum TriggerAppearance { Thumbnail, Invisible, Visible }

    public struct TriggerSettings
    {
        public TriggerAction Action;
        public TriggerAppearance Appearance;
        public CanvasScript Target;
        public string Destination;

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
            if (widget is TriggerWidgetBase trigger && layer != null && trigger.Settings.Target == layer)
            {
                var settings = trigger.Settings;
                settings.Target = null;
                new EditTriggerCommand(trigger, settings, parent);
            }
        }
    }
}
