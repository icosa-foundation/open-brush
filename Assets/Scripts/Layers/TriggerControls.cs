// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using UnityEngine;

namespace TiltBrush.Layers
{
    // The last touched trigger owns the controls until the artist touches another trigger.
    internal sealed class TriggerControls
    {
        private readonly LayerUI_Manager m_Layers;
        private readonly TextActionButton m_Action;
        private readonly TextActionButton m_Appearance;
        private readonly TextActionButton m_Target;
        private readonly TextActionButton[] m_Choices;
        private TriggerWidgetBase m_Widget;
        private TriggerSettings m_Displayed;
        private string m_TargetName;
        private static TriggerWidgetBase s_AssigningSketch;

        public bool HasWidget => m_Widget != null;
        public bool PickingLayer { get; private set; }
        public CanvasScript Target => HasWidget ? m_Widget.Settings.Target : null;
        public CanvasScript Owner => HasWidget ? m_Widget.OwnerLayer : null;

        public TriggerControls(LayerUI_Manager layers, TextActionButton prefab)
        {
            m_Layers = layers;
            var parent = layers.transform;
            prefab.Create(parent, "View Only", new Vector3(-.18f, .78f, -.05f), .72f, () =>
            {
                s_AssigningSketch = null;
                PickingLayer = false;
                SketchControlsScript.m_Instance.ViewOnly(true);
                SketchControlsScript.m_Instance.EatGazeObjectInput();
            });

            m_Action = prefab.Create(parent, "Trigger action", new Vector3(-.43f, -.55f, -.05f),
                .81f, () => ShowActions(true));
            m_Appearance = prefab.Create(parent, "Trigger appearance", new Vector3(.43f, -.55f, -.05f),
                .81f, CycleAppearance);
            m_Target = prefab.Create(parent, "Set target", new Vector3(-.25f, -.78f, -.05f),
                1.1f, PickTarget);
            m_Choices = new[]
            {
                Choice("Show", -.645f, TriggerAction.ShowLayer),
                Choice("Hide", -.215f, TriggerAction.HideLayer),
                Choice("Toggle", .215f, TriggerAction.ToggleLayer),
                Choice("Sketch", .645f, TriggerAction.LoadSketch)
            };
            Show(false);

            TextActionButton Choice(string label, float x, TriggerAction action) =>
                prefab.Create(parent, label, new Vector3(x, -.55f, -.05f), .39f, () => SetAction(action));
        }

        private void Show(bool visible)
        {
            foreach (var choice in m_Choices) { choice.gameObject.SetActive(false); }
            m_Action.gameObject.SetActive(visible);
            m_Appearance.gameObject.SetActive(visible);
            m_Target.gameObject.SetActive(visible);
        }

        public void Refresh()
        {
            var last = TriggerWidgetBase.LastTouched;
            if (last == null || !last.gameObject.activeInHierarchy) { last = null; }
            if (!ReferenceEquals(last, m_Widget))
            {
                m_Widget = last;
                PickingLayer = false;
                Show(HasWidget);
                m_Layers.RefreshTriggerRows();
                if (HasWidget) { Display(); }
                return;
            }
            if (!HasWidget) { return; }
            var current = m_Widget.Settings;
            if (current.Action != m_Displayed.Action || current.Appearance != m_Displayed.Appearance ||
                current.Target != m_Displayed.Target || current.Destination != m_Displayed.Destination ||
                m_TargetName != (current.Target != null ? current.Target.name : null))
            {
                PickingLayer = false;
                Display();
                m_Layers.RefreshTriggerRows();
            }
        }

        private void Display()
        {
            m_Displayed = m_Widget.Settings;
            m_TargetName = Target != null ? Target.name : null;
            string action = m_Displayed.Action switch
            {
                TriggerAction.ShowLayer => "Show layer",
                TriggerAction.HideLayer => "Hide layer",
                TriggerAction.ToggleLayer => "Toggle layer",
                _ => "Load sketch"
            };
            m_Action.SetLabel(action);
            m_Appearance.SetLabel(m_Displayed.Appearance.ToString());
            bool sketch = m_Displayed.Action == TriggerAction.LoadSketch;
            string target = sketch ? (string.IsNullOrEmpty(m_Displayed.Destination)
                ? "Set destination · None" : "Set destination") : $"Set target · {m_TargetName ?? "No target"}";
            m_Target.SetLabel(PickingLayer ? "Choose layer · Cancel" : target);
            m_Target.SetDescriptionText(sketch && !string.IsNullOrEmpty(m_Displayed.Destination)
                ? m_Displayed.Destination : target);
            m_Target.SetButtonSelected(PickingLayer);
        }

        private void ShowActions(bool choosing)
        {
            foreach (var choice in m_Choices) { choice.gameObject.SetActive(choosing); }
            m_Action.gameObject.SetActive(!choosing);
            m_Appearance.gameObject.SetActive(!choosing);
        }

        private void SetAction(TriggerAction action)
        {
            ShowActions(false);
            var settings = m_Widget.Settings;
            if (settings.Action == action) { return; }
            settings.Action = action;
            if (settings.Action == TriggerAction.LoadSketch)
            {
                settings.Target = null;
                settings.Appearance = TriggerAppearance.Thumbnail;
            }
            else if (settings.Appearance == TriggerAppearance.Thumbnail)
            {
                settings.Appearance = TriggerAppearance.Invisible;
            }
            if (settings.Action != TriggerAction.LoadSketch) { settings.Destination = null; }
            Edit(m_Widget, settings);
        }

        private void CycleAppearance()
        {
            var settings = m_Widget.Settings;
            settings.Appearance = settings.Appearance switch
            {
                TriggerAppearance.Invisible => TriggerAppearance.Visible,
                TriggerAppearance.Visible when settings.Action == TriggerAction.LoadSketch
                    => TriggerAppearance.Thumbnail,
                _ => TriggerAppearance.Invisible
            };
            Edit(m_Widget, settings);
        }

        private void PickTarget()
        {
            if (m_Widget.Settings.Action == TriggerAction.LoadSketch)
            {
                s_AssigningSketch = m_Widget;
                SketchControlsScript.m_Instance.IssueGlobalCommand(SketchControlsScript.GlobalCommands.Sketchbook);
                return;
            }
            PickingLayer = !PickingLayer;
            Display();
            m_Layers.RefreshTriggerRows();
        }

        public void AssignLayer(CanvasScript layer)
        {
            if (!HasWidget || layer == Owner) { return; }
            var settings = m_Widget.Settings;
            PickingLayer = false;
            if (settings.Target != layer)
            {
                settings.Target = layer;
                Edit(m_Widget, settings);
            }
            Display();
            m_Layers.RefreshTriggerRows();
        }

        public static void CancelSketchAssignment() => s_AssigningSketch = null;

        public static bool TryAssignSketch(SceneFileInfo file)
        {
            var widget = s_AssigningSketch;
            if (widget == null) { return false; }
            if (string.IsNullOrWhiteSpace(file.AssetId))
            {
                ControllerConsoleScript.m_Instance.AddNewLine("Choose a sketch with an Icosa asset ID.");
                return true;
            }
            CancelSketchAssignment();
            var settings = widget.Settings;
            settings.Destination = file.AssetId;
            Edit(widget, settings);
            PanelManager.m_Instance.ToggleSketchbookPanels();
            return true;
        }

        private static void Edit(TriggerWidgetBase widget, TriggerSettings settings)
        {
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new EditTriggerCommand(widget, settings));
        }
    }
}
