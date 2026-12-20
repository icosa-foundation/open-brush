// Copyright 2024 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System;
using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
using UnityEngine;
using UnityEngine.Localization;

namespace TiltBrush
{
    public class ScriptParametersPopUpWindow : OptionsPopUpWindow
    {
        private Script m_Script;
        private Dictionary<string, string> m_Overrides;
        private Dictionary<string, CanvasScript> m_LayerOverrides;
        private List<CanvasScript> m_LayerChoices;
        private Dictionary<string, CanvasScript[]> m_LayerLists;
        private bool m_Initializing, m_Changed;
        private List<Transform> m_Widgets;
        public Transform m_SliderPrefab;
        public Transform m_ColorPickerButtonPrefab;
        public Transform m_ToggleButtonPrefab;
        public Transform m_TextInputPrefab;
        public Transform m_ListButtonPrefab;
        public Transform m_EnumButtonPrefab;
        public Transform m_ImagePickerButtonPrefab;
        public Transform m_ModelPickerButtonPrefab;
        private Dictionary<string, ScriptWidgetConfig> m_WidgetConfigs;

        public override void SetPopupCommandParameters(int iCommandParam, int iCommandParam2)
        {
            var category = (LuaApiCategory)iCommandParam;
            var lua = LuaManager.Instance;
            m_Initializing = true;
            if (category == LuaApiCategory.TriggerScript)
            {
                var controls = m_ParentPanel.GetComponent<Layers.TriggerControls>();
                var widget = controls.CurrentWidget;
                if (widget == null || iCommandParam2 < 0 || iCommandParam2 >= widget.Settings.Count) { return; }
                var revision = widget.SettingsRevision;
                var entry = widget.Settings[iCommandParam2];
                m_WidgetConfigs = entry.Script?.Configs;
                if (m_WidgetConfigs == null) { return; }
                m_Overrides = entry.ScriptParameters == null ? new() : new(entry.ScriptParameters);
                m_LayerOverrides = entry.ScriptLayerParameters == null ? new() : new(entry.ScriptLayerParameters);
                m_LayerLists = entry.ScriptLayerLists == null ? new() : new(entry.ScriptLayerLists);
                m_LayerChoices = App.Scene.LayerCanvases.ToList();
                // One undo step per popup, even when dragging a slider through many values.
                m_OnClose += () =>
                {
                    if (m_Changed)
                    {
                        controls.SetParameters(widget, revision, iCommandParam2, m_Overrides, m_LayerOverrides, m_LayerLists);
                    }
                };
            }
            else
            {
                m_Script = lua.GetActiveScript(category);
                m_WidgetConfigs = lua.GetWidgetConfigs(lua.GetActiveScriptName(category));
            }
            if (m_Widgets != null)
            {
                m_Widgets.ForEach(Destroy);
            }
            m_Widgets = new List<Transform>();
            for (int i = 0; i < m_WidgetConfigs.Count; i++)
            {
                var propertyName = m_WidgetConfigs.Keys.ElementAt(i);
                var config = m_WidgetConfigs[propertyName];
                var val = m_Overrides == null
                    ? lua.GetOrSetWidgetCurrentValue(m_Script, propertyName, config)
                    : LuaManager.TriggerParameterValue(config, m_Overrides, m_LayerOverrides, propertyName, m_LayerLists);

                string label = string.IsNullOrWhiteSpace(config.label) ? propertyName : config.label;
                string help = null;
                Transform instance = null;
                switch (config.type.ToLower())
                {
                    case var value when value == LuaNames.widgetTypeInt || value == LuaNames.widgetTypeFloat:
                        instance = Instantiate(m_SliderPrefab, transform);
                        var slider = instance.GetComponent<AdvancedSlider>();
                        slider.SliderType = value == LuaNames.widgetTypeInt ? SliderTypes.Int : SliderTypes.Float;
                        slider.m_Param1 = m_Widgets.Count;
                        slider.SetMin((float)config.min.Number);
                        slider.SetMax((float)config.max.Number);
                        help = Help("VALUE");
                        slider.SetInitialValueAndUpdate((float)val.Number);
                        break;
                    case var value when value == LuaNames.widgetTypeColor:
                        instance = Instantiate(m_ColorPickerButtonPrefab, transform);
                        var colorPickerButton = instance.GetComponent<OpenColorPickerPopupButton>();
                        colorPickerButton.m_CommandParam = i;
                        colorPickerButton.ColorPropertyName = propertyName;
                        colorPickerButton.ChosenColor = ((ColorApiWrapper)val.ToObject())._Color;
                        help = Help("COLOR");
                        break;
                    case var value when value == LuaNames.widgetTypeToggle:
                        instance = Instantiate(m_ToggleButtonPrefab, transform);
                        instance.gameObject.SetActive(true); // ToggleState fails unless active so do it early
                        var toggleButton = instance.GetComponent<ScriptParametersToggleButton>();
                        help = Help("BOOL");
                        toggleButton.m_PropertyName = propertyName;
                        toggleButton.ToggleState = val.Boolean;
                        break;
                    case var value when value == LuaNames.widgetTypeText:
                        instance = Instantiate(m_TextInputPrefab, transform);
                        var textInputButton = instance.GetComponent<OpenTextInputPopupButton>();
                        help = Help("TEXT");
                        textInputButton.ButtonLabel = val.String;
                        textInputButton.m_PropertyName = propertyName;
                        break;
                    case var value when value == LuaNames.widgetTypeList:
                        instance = Instantiate(m_ListButtonPrefab, transform);
                        var listPickerButton = instance.GetComponent<OpenListPickerPopupButton>();
                        help = Help("LIST");
                        listPickerButton.ItemDescription = _ => Help("SELECT");
                        listPickerButton.m_PropertyName = propertyName;
                        listPickerButton.m_Items = config.items.Select(x => x.String).ToList();
                        listPickerButton.ButtonLabel = val.String;
                        listPickerButton.ItemIndex = listPickerButton.m_Items.IndexOf(val.String);
                        break;
                    case var value when value == LuaNames.widgetTypeEnum:
                        instance = Instantiate(m_EnumButtonPrefab, transform);
                        var enumPickerButton = instance.GetComponent<OpenListPickerPopupButton>();
                        help = Help("LIST");
                        enumPickerButton.ItemDescription = _ => Help("SELECT");
                        enumPickerButton.m_PropertyName = propertyName;
                        enumPickerButton.m_Items = Enum.GetNames(config.enumType).ToList();
                        var enumVal = Enum.ToObject(config.enumType, val.UserData.Object);
                        enumPickerButton.ButtonLabel = Enum.GetName(config.enumType, enumVal);
                        enumPickerButton.ItemIndex = enumPickerButton.m_Items.IndexOf(enumPickerButton.ButtonLabel);
                        break;
                    case var value when value == LuaNames.widgetTypeLayer:
                        instance = Instantiate(m_ListButtonPrefab, transform);
                        var layerPickerButton = instance.GetComponent<OpenListPickerPopupButton>();
                        help = Help(config.allowMultiple ? "LAYERS" : "LAYER");
                        layerPickerButton.ItemDescription = _ => Help(config.allowMultiple ? "MULTI" : "SELECT");
                        layerPickerButton.m_PropertyName = propertyName;
                        var choices = m_LayerChoices ??= App.Scene.LayerCanvases.ToList();
                        layerPickerButton.m_Items = choices.Select(x => x.name).ToList();
                        layerPickerButton.SetButtonAvailable(choices.Count > 0);
                        if (config.allowMultiple)
                        {
                            var list = (LayerListApiWrapper)val.UserData.Object;
                            layerPickerButton.SetMultipleSelection(label,
                                list._Layers.Select(item => choices.IndexOf(item)).Where(index => index >= 0));
                        }
                        else if (val.UserData?.Object is LayerApiWrapper layer && choices.Contains(layer._CanvasScript))
                        {
                            layerPickerButton.ItemIndex = choices.IndexOf(layer._CanvasScript);
                            layerPickerButton.ButtonLabel = layer.name;
                        }
                        else if (m_Overrides != null)
                        {
                            layerPickerButton.ItemIndex = -1;
                            layerPickerButton.ButtonLabel = label;
                        }
                        break;
                    case var value when value == LuaNames.widgetTypeBrush:
                        instance = Instantiate(m_ListButtonPrefab, transform);
                        var brushPickerButton = instance.GetComponent<OpenListPickerPopupButton>();
                        help = Help("BRUSH");
                        brushPickerButton.ItemDescription = _ => Help("SELECT");
                        brushPickerButton.m_PropertyName = propertyName;
                        brushPickerButton.m_Items = BrushCatalog.m_Instance.AllBrushes.Select(x => x.name).ToList();
                        if (val.String != null)
                        {
                            brushPickerButton.ButtonLabel = val.String;
                            brushPickerButton.ItemIndex = brushPickerButton.m_Items.IndexOf(val.String);
                        }
                        break;
                    case var value when value == LuaNames.widgetTypeImage:
                        instance = Instantiate(m_ImagePickerButtonPrefab, transform);
                        var imagePickerButton = instance.GetComponent<OpenImagePickerPopupButton>();
                        help = Help("IMAGE");
                        imagePickerButton.m_PropertyName = propertyName;
                        if (config.items != null)
                        {
                            imagePickerButton.ImageSet = config.items.Select(
                                x => ReferenceImageCatalog.m_Instance.FileNameToImage(x.String)
                            ).ToList();
                        }
                        string filename = val.String;
                        int itemIndex = imagePickerButton.FilenameToIndex(filename);
                        if (itemIndex != -1)
                        {
                            ReferenceImage image = imagePickerButton.GetImage(itemIndex);
                            imagePickerButton.UpdateValue(
                                image.Icon,
                                imagePickerButton.m_PropertyName,
                                itemIndex,
                                image.ImageAspect
                            );
                        }
                        break;
                    case var value when value == LuaNames.widgetTypeVideo:
                        instance = Instantiate(m_ImagePickerButtonPrefab, transform);
                        var videoPickerButton = instance.GetComponent<OpenImagePickerPopupButton>();
                        help = Help("VIDEO");
                        videoPickerButton.m_PropertyName = propertyName;
                        break;
                    case var value when value == LuaNames.widgetTypeModel:
                        instance = Instantiate(m_ModelPickerButtonPrefab, transform);
                        var modelPickerButton = instance.GetComponent<OpenImagePickerPopupButton>();
                        help = Help("MODEL");
                        modelPickerButton.m_PropertyName = propertyName;
                        break;
                }
                if (instance != null)
                {
                    instance.name = propertyName;
                    instance.transform.localPosition = new Vector3(0, 0.45f - (i * 0.28f), -0.03f);
                    instance.gameObject.SetActive(true);
                    instance.GetComponent<UIComponent>().SetDescriptionText(label, help);
                    m_Widgets.Add(instance);
                }
            }
            m_Initializing = false;
        }

        private static string Help(string key) =>
            new LocalizedString("Strings", $"TRIGGER_{key}_HELP").GetLocalizedString();

        private void SetValue(string key, DynValue value)
        {
            if (m_Overrides == null)
            {
                LuaManager.Instance.SetScriptParam(m_Script, key, value);
                return;
            }
            if (m_Initializing) { return; }
            var encoded = LuaManager.EncodeTriggerParameter(value);
            if (m_Overrides.TryGetValue(key, out var previous) && previous == encoded) { return; }
            m_LayerOverrides.Remove(key);
            m_LayerLists.Remove(key);
            m_Overrides[key] = encoded;
            m_Changed = true;
        }

        public void OnSliderChanged(Vector3 sliderValue)
        {
            int sliderIndex = Mathf.FloorToInt(sliderValue.x);
            var slider = m_Widgets[sliderIndex];
            var paramName = slider.name;
            SetValue(paramName, DynValue.NewNumber(sliderValue.z));
        }

        public void HandleColorParameterChanged((string propertyName, Color color) data)
        {
            var colorWrapper = new ColorApiWrapper(data.color);
            SetValue(data.propertyName, UserData.Create(colorWrapper));
        }

        public void HandleBoolParameterChanged(ScriptParametersToggleButton btn)
        {
            SetValue(btn.m_PropertyName, DynValue.NewBoolean(btn.ToggleState));
        }

        public void HandleStringInputParameterChanged(OpenTextInputPopupButton btn)
        {
            SetValue(btn.m_PropertyName, DynValue.NewString(KeyboardPopUpWindow.m_LastInput));
        }

        public void HandleStringPickerParameterChanged(OpenListPickerPopupButton btn)
        {
            // The layer and list controls share a prefab and therefore the same callback.
            if (btn.SelectedItems != null)
            {
                string key = btn.m_PropertyName;
                var chosen = btn.SelectedItems.Select(index => m_LayerChoices[index]).ToHashSet();
                var layers = App.Scene.LayerCanvases.Where(chosen.Contains).ToList();
                if (m_Overrides == null)
                {
                    SetValue(key, UserData.Create(new LayerListApiWrapper(layers)));
                }
                else
                {
                    m_LayerLists[key] = layers.ToArray();
                    m_LayerOverrides.Remove(key);
                    m_Overrides.Remove(key);
                    m_Changed = true;
                }
                return;
            }
            if (m_Overrides != null && string.Equals(m_WidgetConfigs[btn.m_PropertyName].type,
                LuaNames.widgetTypeLayer, StringComparison.OrdinalIgnoreCase))
            {
                HandleLayerParameterChanged(btn);
                return;
            }
            string text = btn.m_Items[btn.ItemIndex];
            SetValue(btn.m_PropertyName, DynValue.NewString(text));
        }

        public void HandleEnumPickerParameterChanged(OpenListPickerPopupButton btn)
        {
            string text = btn.m_Items[btn.ItemIndex];
            var config = m_WidgetConfigs[btn.m_PropertyName];
            var val = Enum.Parse(config.enumType, text);
            var enumVal = Enum.ToObject(config.enumType, val);
            SetValue(btn.m_PropertyName, DynValue.FromObject(m_Script, enumVal));
        }

        public void HandleImagePickerParameterChanged(OpenImagePickerPopupButton btn)
        {
            string imageFileName = btn.GetImage(btn.ImageIndex).FileName;
            SetValue(btn.m_PropertyName, DynValue.NewString(imageFileName));
        }

        public void HandleLayerParameterChanged(OpenListPickerPopupButton btn)
        {
            if (m_Overrides != null)
            {
                var selected = m_LayerChoices.ElementAtOrDefault(btn.ItemIndex);
                if (selected == null || !App.Scene.LayerCanvases.Contains(selected)) { return; }
                string key = btn.m_PropertyName;
                if (m_LayerOverrides.TryGetValue(key, out var previous) && previous == selected) { return; }
                m_Overrides.Remove(key);
                m_LayerLists.Remove(key);
                m_LayerOverrides[key] = selected;
                m_Changed = true;
                return;
            }
            var layer = App.Scene.LayerCanvases.ElementAt(btn.ItemIndex);
            var layerWrapper = new LayerApiWrapper(layer);
            SetValue(btn.m_PropertyName, UserData.Create(layerWrapper));
        }
    }
} // namespace TiltBrush
