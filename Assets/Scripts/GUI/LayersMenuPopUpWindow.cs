// Copyright 2023 The Open Brush Authors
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

using System.IO;
using TiltBrush.Layers;
using UnityEngine;

namespace TiltBrush
{

    class LayersMenuPopUpWindow : MenuPopUpWindow
    {
        [SerializeField] private ActionButton m_AddTrigger;
        private CanvasScript m_Target;

        public void AddTrigger()
        {
            if (m_Target == null || m_Target == App.ActiveCanvas) { return; }
            var brush = InputManager.m_Instance.GetBrushControllerAttachPoint();
            var command = new CreateWidgetCommand(WidgetManager.m_Instance.PortalBoxWidgetPrefab,
                TrTransform.TR(brush.position, brush.rotation), forceTransform: true);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
            var trigger = (TriggerWidgetBase)command.Widget;
            trigger.Configure(TriggerSettings.ForLayer(m_Target));
            trigger.SelectForEditing();
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            RequestClose(true);
        }

        public override void SetPopupCommandParameters(int iCommandParam, int iCommandParam2)
        {
            var layers = GetParentPanel().GetComponent<LayerUI_Manager>();
            m_Target = layers?.LayerAt(iCommandParam);
            m_AddTrigger.SetButtonAvailable(m_Target != null && m_Target != App.ActiveCanvas);
            if (m_Target == App.ActiveCanvas)
            {
                m_AddTrigger.SetExtraDescriptionText(
                    new UnityEngine.Localization.LocalizedString("Strings", "TRIGGER_OWN_LAYER").GetLocalizedString());
            }
            OptionButton[] optionButtons = GetComponentsInChildren<OptionButton>();
            foreach (OptionButton button in optionButtons)
            {
                button.SetCommandParameters(iCommandParam, iCommandParam2);
                if (iCommandParam == 0) { button.SetButtonAvailable(false); }
            }
        }

        public void SetInitialKeyboardText(RenameLayerButton btn)
        {
            var layer = App.Scene.GetCanvasByLayerIndex(btn.m_CommandParam);
            KeyboardPopUpWindow.m_InitialText = layer.name;
        }
    }

} // namespace TiltBrush
