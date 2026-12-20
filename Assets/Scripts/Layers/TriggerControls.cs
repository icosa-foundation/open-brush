// Copyright 2026 The Open Brush Authors
// Licensed under the Apache License, Version 2.0.

using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.Localization;
using UnityEngine.Localization.Settings;

namespace TiltBrush.Layers
{
    // Edits the last touched trigger. Only the active target picker intercepts Layers clicks.
    public sealed class TriggerControls : MonoBehaviour
    {
        [System.Serializable]
        private class Row
        {
            public GameObject Root;
            public OpenListPickerPopupButton Action, Script;
            public TextActionButton Target;
            public ActionButton Remove;
            public OptionButton Parameters;
            [System.NonSerialized] public string TargetName;
        }

        [SerializeField] private GameObject m_Controls;
        [SerializeField] private TextMeshPro m_Empty;
        [SerializeField] private Row[] m_Rows;
        [SerializeField] private ActionButton m_Add;
        [SerializeField] private OpenListPickerPopupButton m_Appearance;
        [SerializeField] private OpenListPickerPopupButton m_Gesture;
        [SerializeField] private TextMeshPro m_GestureHeading;
        [SerializeField] private TextMeshPro m_CreateLabel, m_ViewLabel, m_AddLabel;
        [SerializeField] private TextMeshPro m_AppearanceHeading, m_ActionsHeading;

        private static readonly TriggerAction[] Actions =
        {
            TriggerAction.ShowLayer, TriggerAction.HideLayer, TriggerAction.ToggleLayer,
            TriggerAction.RunScript, TriggerAction.LoadSketch
        };
        private static readonly TriggerAppearance[] Appearances =
        {
            TriggerAppearance.Invisible, TriggerAppearance.Visible, TriggerAppearance.Thumbnail
        };
        [SerializeField] private NavButton m_Previous, m_Next;
        [SerializeField] private TextMeshPro m_PageLabel;

        private TriggerWidgetBase m_Widget;
        private int m_Revision;
        private int m_ScriptRevision;
        private int m_Page;
        private int m_Picking = -1;
        private static TriggerWidgetBase s_AssigningSketch;
        internal static TriggerControls LayerPicker { get; private set; }
        internal static int PickerRevision { get; private set; }
        internal CanvasScript Target => IsCurrent && m_Picking >= 0 ? m_Widget.Settings[m_Picking].Target : null;

        private bool IsCurrent => m_Widget != null && m_Widget == TriggerWidgetBase.LastTouched &&
            m_Widget.gameObject.activeInHierarchy && m_Widget.SettingsRevision == m_Revision;
        private int First => m_Page * m_Rows.Length;
        private int LastPage => (m_Widget.Settings.Count - 1) / m_Rows.Length;

        private void OnEnable()
        {
            LocalizationSettings.SelectedLocaleChanged += LocaleChanged;
            m_Widget = null;
            m_Controls.SetActive(false);
            m_Empty.gameObject.SetActive(true);
            if (didStart) { Display(); }
        }

        private void OnDisable()
        {
            LocalizationSettings.SelectedLocaleChanged -= LocaleChanged;
            CancelPicking();
        }

        private void LocaleChanged(Locale locale) => Display();

        public void EnterViewOnly()
        {
            CancelPicking();
            SketchControlsScript.m_Instance.ViewOnly(true);
            SketchControlsScript.m_Instance.EatGazeObjectInput();
        }

        public void AddTrigger() => CreateTrigger(null);

        internal static void CreateTrigger(CanvasScript target)
        {
            var brush = InputManager.m_Instance.GetBrushControllerAttachPoint();
            var command = new CreateWidgetCommand(WidgetManager.m_Instance.PortalWidgetPrefab,
                TrTransform.TR(brush.position, brush.rotation), forceTransform: true);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
            var trigger = (TriggerWidgetBase)command.Widget;
            trigger.Configure(TriggerSettings.ForLayer(target));
            trigger.SelectForEditing();
            SketchControlsScript.m_Instance.EatGazeObjectInput();
        }

        private void Start() => Display();

        private static void SetChoices(OpenListPickerPopupButton picker, int index, string[] labels, string[] helpKeys)
        {
            picker.m_Items.Clear();
            picker.m_Items.AddRange(labels);
            picker.ItemIndex = Mathf.Clamp(index, 0, labels.Length - 1);
            picker.ButtonLabel = labels[picker.ItemIndex];
            picker.ItemDescription = i => Label(helpKeys[i]);
            picker.SetDescriptionText(picker.ButtonLabel, picker.ItemDescription(picker.ItemIndex));
        }

        private void LateUpdate()
        {
            var last = TriggerWidgetBase.LastTouched;
            if (last == null || !last.gameObject.activeInHierarchy) { last = null; }
            if (!ReferenceEquals(last, m_Widget))
            {
                CancelPicking();
                m_Widget = last;
                m_Page = 0;
                Display();
                return;
            }
            if (m_Widget == null) { return; }
            if (m_Widget.SettingsRevision != m_Revision ||
                (m_Picking >= 0 && !PanelManager.m_Instance.IsPanelOpen(BasePanel.PanelType.LayersPanel)))
            {
                CancelPicking();
                Display();
                return;
            }
            if (LuaManager.Instance != null && m_ScriptRevision != LuaManager.Instance.TriggerScriptsRevision &&
                GetComponent<InteractionsPanel>().PanelPopUp == null)
            {
                Display();
                return;
            }
            var settings = m_Widget.Settings;
            for (int i = 0; i < m_Rows.Length && First + i < settings.Count; ++i)
            {
                var layer = settings[First + i].Target;
                if (m_Rows[i].TargetName != (layer != null ? layer.name : null))
                {
                    Display();
                    break;
                }
            }
        }

        public void GotoPage(int page)
        {
            if (!IsCurrent) { return; }
            CancelPicking();
            m_Page = Mathf.Clamp(page, 0, LastPage);
            Display();
        }

        public void AdvancePage(int delta) => GotoPage(m_Page + delta);

        private void Display()
        {
            m_CreateLabel.text = Label("ADD");
            m_ViewLabel.text = Label("VIEW");
            m_Controls.SetActive(m_Widget != null);
            m_Empty.gameObject.SetActive(m_Widget == null);
            if (m_Widget == null)
            {
                m_Empty.text = Label("EMPTY");
                return;
            }
            m_Revision = m_Widget.SettingsRevision;
            var settings = m_Widget.Settings;
            m_Page = Mathf.Min(m_Page, LastPage);
            bool sketch = settings.Action == TriggerAction.LoadSketch;
            m_AppearanceHeading.text = Label("APPEARANCE");
            m_GestureHeading.text = Label("GESTURE");
            SetChoices(m_Gesture, (int)settings.Gesture, new[]
            {
                Label("POINT_CLICK"), Label("TOUCH"), Label("GRAB"), Label("LOOK_AT"),
                Label("POINT"), Label("ENTER"), Label("LEAVE"), Label("TOUCH_END"), Label("HIT")
            }, new[]
            {
                "POINT_CLICK_HELP", "TOUCH_HELP", "GRAB_HELP", "LOOK_AT_HELP", "POINT_HELP",
                "ENTER_HELP", "EXIT_HELP", "TOUCH_END_HELP", "HIT_HELP"
            });
            m_ActionsHeading.text = Label("ACTIONS");
            m_AddLabel.text = Label("ADD_SHORT");
            var appearances = sketch
                ? new[] { Label("HIDDEN"), Label("OUTLINE"), Label("IMAGE") }
                : new[] { Label("HIDDEN"), Label("OUTLINE") };
            int appearance = System.Array.IndexOf(Appearances, settings.Appearance);
            SetChoices(m_Appearance, appearance, appearances, new[] { "INVISIBLE", "VISIBLE", "THUMBNAIL" });
            var actionHelp = new[] { "SHOW_HELP", "HIDE_HELP", "TOGGLE_HELP", "RUN_SCRIPT_HELP", "LOAD_HELP" };

            var actions = settings.Count == 1
                ? new[] { Label("SHOW"), Label("HIDE"), Label("TOGGLE_SHORT"), Label("RUN_SCRIPT"), Label("LOAD") }
                : new[] { Label("SHOW"), Label("HIDE"), Label("TOGGLE_SHORT"), Label("RUN_SCRIPT") };
            m_Add.SetButtonAvailable(!sketch);
            m_AddLabel.alpha = sketch ? .4f : 1f;
            m_Previous.SetButtonAvailable(m_Page > 0);
            m_Next.SetButtonAvailable(m_Page < LastPage);
            m_PageLabel.text = $"{m_Page + 1} / {LastPage + 1}";
            for (int i = 0; i < m_Rows.Length; ++i)
            {
                var row = m_Rows[i];
                int index = First + i;
                row.Root.SetActive(index < settings.Count);
                if (index >= settings.Count) { continue; }

                var entry = settings[index];
                SetChoices(row.Action, System.Array.IndexOf(Actions, entry.Action), actions, actionHelp);
                row.Remove.SetButtonAvailable(settings.Count > 1);
                bool script = entry.Action == TriggerAction.RunScript;
                row.Target.gameObject.SetActive(!script);
                row.Script.gameObject.SetActive(script);
                if (script) { DisplayScript(row.Script, entry.Script); }
                bool configurable = script && LuaManager.Instance != null &&
                    entry.Script?.Configs?.Count > 0;
                row.Parameters.gameObject.SetActive(configurable);
                row.Parameters.SetCommandParameters((int)LuaApiCategory.TriggerScript, index);
                if (configurable) { row.Parameters.SetDescriptionText(Label("PARAMETERS"), entry.Script.Name); }
                var picker = row.Script.transform;
                picker.localPosition = new Vector3(configurable ? 0.16f : 0.268f, 0, picker.localPosition.z);
                if (script) { row.Script.SetHorizontalScale(configurable ? 0.49f : 0.66f); }
                row.TargetName = entry.Target != null ? entry.Target.name : null;
                if (script) { continue; }
                string target = sketch ? settings.Destination : row.TargetName;
                bool picking = index == m_Picking;
                row.Target.SetButtonSelected(picking);
                row.Target.m_ButtonLabel = picking ? Label("CANCEL") :
                    string.IsNullOrEmpty(target) ? Label(sketch ? "CHOOSE_SKETCH" : "CHOOSE_LAYER") : target;
                row.Target.GetComponentInChildren<TextMeshPro>().text = row.Target.m_ButtonLabel;
                row.Target.SetDescriptionText(row.Target.m_ButtonLabel,
                    Label(picking ? "CANCEL_TARGET" : sketch ? "DESTINATION_HELP" : "TARGET_HELP"));
            }
            m_ScriptRevision = LuaManager.Instance != null ? LuaManager.Instance.TriggerScriptsRevision : 0;
        }

        private static void DisplayScript(OpenListPickerPopupButton picker, TriggerScriptBinding binding)
        {
            string name = binding?.Name;
            var lua = LuaManager.Instance;
            if (lua != null) { lua.Init(immediate: true); }
            picker.m_Items.Clear();
            picker.m_Items.Add(Label("NO_SCRIPT"));
            if (lua != null) { picker.m_Items.AddRange(lua.GetScriptNames(LuaApiCategory.TriggerScript)); }
            picker.ItemDescription = index => index == 0 ? Label("NO_SCRIPT_HELP") :
                lua?.GetTriggerDescription(picker.m_Items[index]) ?? Label("RUN_SCRIPT_HELP");
            if (binding != null && !binding.IsLocal)
            {
                // Embedded scripts are not entries in the local picker.
                picker.ItemIndex = -1;
                picker.ButtonLabel = string.IsNullOrEmpty(binding.Source) ? $"{Label("SCRIPT_MISSING")} {name}" : name;
            }
            else
            {
                int index = picker.m_Items.IndexOf(name, 1);
                picker.ItemIndex = Mathf.Max(0, index);
                picker.ButtonLabel = string.IsNullOrEmpty(name) ? Label("CHOOSE_SCRIPT") :
                    index < 0 ? $"{Label("SCRIPT_MISSING")} {name}" : name;
            }
            picker.SetDescriptionText(picker.ButtonLabel, binding?.Description ?? Label("CHOOSE_SCRIPT_HELP"));
        }

        public void ChooseScript(OpenListPickerPopupButton picker)
        {
            if (!IsCurrent) { return; }
            int row = System.Array.FindIndex(m_Rows, r => r.Script == picker);
            var settings = m_Widget.Settings;
            int index = First + row;
            if (row < 0 || index >= settings.Count || settings[index].Action != TriggerAction.RunScript) { return; }
            string name = picker.ItemIndex == 0 ? null : picker.m_Items[picker.ItemIndex];
            var current = settings[index].Script;
            if (name != current?.Name || current?.IsLocal == false)
            {
                Apply(settings.WithAction(index, TriggerAction.RunScript, script: TriggerScriptBinding.Local(name)));
            }
            else { Display(); }
        }

        private static string Label(string key) =>
            new LocalizedString("Strings", $"TRIGGER_{key}").GetLocalizedString();

        public void AddAction()
        {
            if (!IsCurrent || m_Widget.Settings.Action == TriggerAction.LoadSketch) { return; }
            var settings = m_Widget.Settings;
            m_Page = settings.Count / m_Rows.Length;
            Apply(settings.WithAction(settings.Count, TriggerAction.ToggleLayer));
        }

        public void RemoveAction(int row)
        {
            if (!IsCurrent || m_Widget.Settings.Count <= 1) { return; }
            Apply(m_Widget.Settings.WithoutAction(First + row));
        }

        public void ChooseAction(OpenListPickerPopupButton picker)
        {
            if (!IsCurrent) { return; }
            int row = System.Array.FindIndex(m_Rows, r => r.Action == picker);
            var settings = m_Widget.Settings;
            int index = First + row;
            if (row < 0 || index >= settings.Count) { return; }
            var action = Actions[picker.ItemIndex];
            if (settings[index].Action == action) { return; }
            if (action == TriggerAction.LoadSketch)
            {
                if (settings.Count == 1)
                {
                    var travel = TriggerSettings.ForSketch(null);
                    travel.Gesture = settings.Gesture;
                    Apply(travel);
                }
                return;
            }
            Apply(settings.WithAction(index, action, settings[index].Target));
        }

        public void ChooseGesture(OpenListPickerPopupButton picker)
        {
            if (!IsCurrent || picker.ItemIndex < 0 || picker.ItemIndex >= picker.m_Items.Count) return;
            var settings = m_Widget.Settings;
            var gesture = (TriggerGesture)picker.ItemIndex;
            if (settings.Gesture == gesture) return;
            settings.Gesture = gesture;
            Apply(settings);
        }

        public void ChooseAppearance(OpenListPickerPopupButton picker)
        {
            var appearance = Appearances[picker.ItemIndex];
            if (!IsCurrent || m_Widget.Settings.Appearance == appearance) { return; }
            var settings = m_Widget.Settings;
            settings.Appearance = appearance;
            Apply(settings);
        }

        private void CancelPicking()
        {
            if (LayerPicker == this)
            {
                LayerPicker = null;
                ++PickerRevision;
            }
            m_Picking = -1;
        }

        public void PickTarget(int row)
        {
            if (!IsCurrent) { return; }
            if (m_Widget.Settings.Action == TriggerAction.LoadSketch)
            {
                s_AssigningSketch = m_Widget;
                SketchControlsScript.m_Instance.IssueGlobalCommand(SketchControlsScript.GlobalCommands.Sketchbook);
                return;
            }
            bool cancel = m_Picking == First + row;
            CancelPicking();
            if (!cancel)
            {
                m_Picking = First + row;
                LayerPicker = this;
                ++PickerRevision;
                InteractionsPanel.OpenBeside(GetComponent<InteractionsPanel>());
            }
            Display();
        }

        internal bool CanAssign(CanvasScript layer) => IsCurrent && layer != null &&
            !m_Widget.Settings.ContainsTarget(layer, m_Picking);

        internal void AssignLayer(CanvasScript layer)
        {
            if (m_Picking < 0 || !CanAssign(layer)) { return; }
            if (Target == layer)
            {
                CancelPicking();
                Display();
                return;
            }
            var settings = m_Widget.Settings;
            Apply(settings.WithAction(m_Picking, settings[m_Picking].Action, layer));
        }

        internal TriggerWidgetBase CurrentWidget => IsCurrent ? m_Widget : null;

        internal void SetParameters(TriggerWidgetBase widget, int revision, int index,
            Dictionary<string, string> parameters, Dictionary<string, CanvasScript> layers,
            Dictionary<string, CanvasScript[]> layerLists)
        {
            if (widget == null || widget.SettingsRevision != revision) { return; }
            var settings = widget.Settings;
            Edit(widget, settings.WithAction(index, TriggerAction.RunScript,
                script: settings[index].Script, scriptParameters: parameters.Count == 0 ? null : parameters,
                scriptLayerParameters: layers.Count == 0 ? null : layers,
                scriptLayerLists: layerLists.Count == 0 ? null : layerLists));
        }

        private void Apply(TriggerSettings settings)
        {
            CancelPicking();
            Edit(m_Widget, settings);
            Display();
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
