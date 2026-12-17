// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace TiltBrush.Layers
{
    // The last touched trigger owns the controls until the artist touches another trigger.
    public sealed class TriggerControls : MonoBehaviour
    {
        [SerializeField] private LayerUI_Manager m_Layers;
        [SerializeField] private GameObject m_Controls;
        [SerializeField] private ActionButton m_Show;
        [SerializeField] private ActionButton m_Hide;
        [SerializeField] private ActionButton m_Toggle;
        [SerializeField] private ActionButton m_Load;
        [SerializeField] private ActionButton m_Invisible;
        [SerializeField] private ActionButton m_Visible;
        [SerializeField] private ActionButton m_Thumbnail;
        [SerializeField] private ActionButton m_Target;
        [SerializeField] private TextMeshPro m_TargetLabel;

        private TriggerWidgetBase m_Widget;
        private TriggerSettings m_Displayed;
        private string m_TargetName;
        private static TriggerWidgetBase s_AssigningSketch;

        public bool HasWidget => m_Widget != null;
        public bool PickingLayer { get; private set; }
        public CanvasScript Target => HasWidget ? m_Widget.Settings.Target : null;
        public CanvasScript Owner => HasWidget ? m_Widget.OwnerLayer : null;

        private void OnEnable()
        {
            LocalizationSettings.SelectedLocaleChanged += LocaleChanged;
            if (HasWidget) { Display(); }
        }

        private void OnDisable()
        {
            LocalizationSettings.SelectedLocaleChanged -= LocaleChanged;
        }

        private void LocaleChanged(Locale locale)
        {
            if (HasWidget) { Display(); }
        }

        public void EnterViewOnly()
        {
            PickingLayer = false;
            m_Layers.RefreshTriggerRows();
            SketchControlsScript.m_Instance.ViewOnly(true);
            SketchControlsScript.m_Instance.EatGazeObjectInput();
        }

        public void Refresh()
        {
            var last = TriggerWidgetBase.LastTouched;
            if (last == null || !last.gameObject.activeInHierarchy) { last = null; }
            if (!ReferenceEquals(last, m_Widget))
            {
                m_Widget = last;
                PickingLayer = false;
                m_Controls.SetActive(HasWidget);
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
            bool sketch = m_Displayed.Action == TriggerAction.LoadSketch;
            m_Show.SetButtonSelected(m_Displayed.Action == TriggerAction.ShowLayer);
            m_Hide.SetButtonSelected(m_Displayed.Action == TriggerAction.HideLayer);
            m_Toggle.SetButtonSelected(m_Displayed.Action == TriggerAction.ToggleLayer);
            m_Load.SetButtonSelected(sketch);
            m_Invisible.SetButtonSelected(m_Displayed.Appearance == TriggerAppearance.Invisible);
            m_Visible.SetButtonSelected(m_Displayed.Appearance == TriggerAppearance.Visible);
            m_Thumbnail.SetButtonAvailable(sketch);
            m_Thumbnail.SetButtonSelected(m_Displayed.Appearance == TriggerAppearance.Thumbnail);

            string target = sketch ? m_Displayed.Destination : m_TargetName;
            m_Target.SetButtonSelected(PickingLayer);
            m_TargetLabel.text = PickingLayer ? Label("CANCEL_TARGET") :
                string.IsNullOrEmpty(target) ? Label("NONE") : target;
            m_Target.SetDescriptionText(Label(PickingLayer ? "CANCEL_TARGET" :
                sketch ? "DESTINATION" : "TARGET"), target);
        }

        private static string Label(string key) =>
            new LocalizedString("Strings", $"TRIGGER_{key}").GetLocalizedString();

        public void ShowLayer() => SetAction(TriggerAction.ShowLayer);
        public void HideLayer() => SetAction(TriggerAction.HideLayer);
        public void ToggleLayer() => SetAction(TriggerAction.ToggleLayer);
        public void LoadSketch() => SetAction(TriggerAction.LoadSketch);

        private void SetAction(TriggerAction action)
        {
            if (!HasWidget) { return; }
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

        public void Invisible() => SetAppearance(TriggerAppearance.Invisible);
        public void Visible() => SetAppearance(TriggerAppearance.Visible);
        public void Thumbnail() => SetAppearance(TriggerAppearance.Thumbnail);

        private void SetAppearance(TriggerAppearance appearance)
        {
            if (!HasWidget || m_Widget.Settings.Appearance == appearance) { return; }
            var settings = m_Widget.Settings;
            settings.Appearance = appearance;
            Edit(m_Widget, settings);
        }

        public void PickTarget()
        {
            if (!HasWidget) { return; }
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
                ControllerConsoleScript.m_Instance.AddNewLine(Label("ICOSA"));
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
