// Copyright 2026 The Open Brush Authors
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
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using IsoMesh;
using UnityEngine;
using TMPro;

namespace TiltBrush
{
    /// Configures the reusable selection-options popup as a persistent SDF component editor.
    public class SdfEditorPopup : MonoBehaviour
    {
        private const float k_DimensionStep = 0.025f;
        private const float k_MinimumDimension = 0.005f;
        private const float k_BlendStep = 0.025f;

        private enum NumericValueKind
        {
            Dimension,
            Blend,
            Transform,
        }

        private readonly List<OptionButton> m_Buttons = new List<OptionButton>();
        private readonly Dictionary<Guid, SdfComponentHandle[]> m_ComponentHandles =
            new Dictionary<Guid, SdfComponentHandle[]>();

        private SdfStencil m_Stencil;
        private PopUpWindow m_Popup;
        private int m_ComponentIndex;
        private int m_DimensionIndex;
        private int m_TransformValueIndex;
        private int m_Page;
        private int m_ListStart;
        private bool m_EditComponentHandles = true;
        private bool m_IsolateOperand;
        private bool m_Closing;
        private bool m_Refreshing;
        private bool m_DisplaysVisible = true;
        private readonly Dictionary<Guid, SdfOperandVisual> m_OperandVisuals = new Dictionary<Guid, SdfOperandVisual>();
        [SerializeField] private TextOptionButton m_TextButtonPrefab;
        private TextMeshPro m_Title;
        private TextMeshPro m_StatusText;
        private TextMeshPro m_OperandContext;
        private TextOptionButton m_PreviousPageButton;
        private OptionButton m_DoneButton;
        private int m_LayoutPage = -1;
        private Vector3[] m_PendingLayoutScales;
        private readonly Vector3[] m_DesiredScales = new Vector3[6];
        private bool m_CheckSelection;
        private bool m_Released;

        internal static SdfEditorPopup Active { get; private set; }

        internal void Initialize(
            SdfStencil stencil, int componentIndex = 0,
            int dimensionIndex = 0, int page = 0, int transformValueIndex = 0)
        {
            m_Stencil = stencil != null
                ? stencil
                : throw new ArgumentNullException(nameof(stencil));
            m_Popup = GetComponent<PopUpWindow>();
            if (m_Popup == null)
            {
                throw new InvalidOperationException("The SDF editor requires a popup window.");
            }

            m_Popup.SetPersistent(true);
            m_ComponentIndex = componentIndex;
            m_DimensionIndex = dimensionIndex;
            m_TransformValueIndex = Mathf.Clamp(transformValueIndex, 0, 6);
            m_Page = Mathf.Clamp(page, 0, 6);
            ClampComponentSelection();
            ConfigureButtons();
            Active = this;
            App.Switchboard.SelectionChanged += OnSelectionChanged;
            App.Switchboard.ToolChanged += OnToolChanged;
            m_Stencil.ComponentsChanged += Refresh;
            m_Stencil.PreviewChanged += Refresh;
            m_Stencil.EditingOperands = true;
            SketchMemoryScript.m_Instance.CommandUndo += OnHistoryChanged;
            SketchMemoryScript.m_Instance.CommandRedo += OnHistoryChanged;
            Refresh();
        }

        internal bool CanHandle(
            SketchControlsScript.GlobalCommands command, int commandParam = -1)
        {
            if (m_Closing) { return false; }
            if (!m_DisplaysVisible && command != SketchControlsScript.GlobalCommands.SdfDoneEditing)
            {
                return false;
            }
            int count = m_Stencil != null ? m_Stencil.ComponentCount : 0;
            if (count > 0 && (m_ComponentIndex < 0 || m_ComponentIndex >= count))
            {
                return false;
            }
            switch (command)
            {
                case SketchControlsScript.GlobalCommands.SdfOperandListPage:
                    return count > 4;
                case SketchControlsScript.GlobalCommands.SdfDoneEditing:
                    return true;
                case SketchControlsScript.GlobalCommands.SdfSelectComponent:
                    return commandParam >= 0 && commandParam < count;
                case SketchControlsScript.GlobalCommands.SdfToggleOperandIsolation:
                    return count > 0;
                case SketchControlsScript.GlobalCommands.SdfPreviousComponent:
                    return count > 1 && m_ComponentIndex > 0;
                case SketchControlsScript.GlobalCommands.SdfNextComponent:
                    return count > 1 && m_ComponentIndex < count - 1;
                case SketchControlsScript.GlobalCommands.SdfMoveComponentUp:
                    return count > 1 && m_ComponentIndex > 0;
                case SketchControlsScript.GlobalCommands.SdfMoveComponentDown:
                    return count > 1 && m_ComponentIndex < count - 1;
                case SketchControlsScript.GlobalCommands.SdfCycleComponentOperation:
                    return count > 1 && m_ComponentIndex > 0;
                case SketchControlsScript.GlobalCommands.SdfRemoveComponent:
                    return count > 0;
                case SketchControlsScript.GlobalCommands.SdfDuplicateComponent:
                    return count > 0 && m_ComponentIndex >= 0;
                case SketchControlsScript.GlobalCommands.SdfEditorNextPage:
                    return true;
                case SketchControlsScript.GlobalCommands.SdfEditorPreviousPage:
                    return m_Page > 0;
                case SketchControlsScript.GlobalCommands.SdfAddPrimitive:
                    return Enum.IsDefined(typeof(SDFPrimitiveType), commandParam);
                case SketchControlsScript.GlobalCommands.SdfNextPrimitiveDimension:
                    return SelectedPrimitive.HasValue && DimensionCount > 1;
                case SketchControlsScript.GlobalCommands.SdfAdjustPrimitiveDimension:
                    if (!SelectedPrimitive.HasValue ||
                        (commandParam != -1 && commandParam != 1))
                    {
                        return false;
                    }
                    return commandParam > 0 ||
                        SelectedPrimitive.Value.Geometry[m_DimensionIndex] > k_MinimumDimension;
                case SketchControlsScript.GlobalCommands.SdfAdjustComponentBlend:
                    if (count <= 1 || m_ComponentIndex <= 0 ||
                        (commandParam != -1 && commandParam != 1))
                    {
                        return false;
                    }
                    return commandParam > 0 ||
                        m_Stencil.GetComponentDefinitions()[m_ComponentIndex].Blend > 0f;
                case SketchControlsScript.GlobalCommands.SdfSetPrimitiveDimension:
                    return SelectedPrimitive.HasValue;
                case SketchControlsScript.GlobalCommands.SdfSetComponentBlend:
                    return count > 1 && m_ComponentIndex > 0;
                case SketchControlsScript.GlobalCommands.SdfNextTransformValue:
                case SketchControlsScript.GlobalCommands.SdfSetTransformValue:
                    return count > 0 && m_ComponentIndex >= 0;
                case SketchControlsScript.GlobalCommands.SdfToggleComponentHandles:
                    return count > 0;
                case SketchControlsScript.GlobalCommands.SdfToggleComponentFlip:
                    return count > 0 && m_ComponentIndex >= 0;
                default:
                    return false;
            }
        }

        internal void Handle(
            SketchControlsScript.GlobalCommands command, int commandParam = -1)
        {
            if (!CanHandle(command, commandParam))
            {
                return;
            }

            FinishGestures();
            switch (command)
            {
                case SketchControlsScript.GlobalCommands.SdfOperandListPage:
                    m_ListStart = m_ListStart + 4 < m_Stencil.ComponentCount ? m_ListStart + 4 : 0;
                    break;
                case SketchControlsScript.GlobalCommands.SdfDoneEditing:
                    CloseEditor();
                    return;
                case SketchControlsScript.GlobalCommands.SdfSelectComponent:
                    m_ComponentIndex = commandParam;
                    m_DimensionIndex = 0;
                    break;
                case SketchControlsScript.GlobalCommands.SdfToggleOperandIsolation:
                    m_IsolateOperand = !m_IsolateOperand;
                    break;
                case SketchControlsScript.GlobalCommands.SdfPreviousComponent:
                    --m_ComponentIndex;
                    m_DimensionIndex = 0;
                    break;
                case SketchControlsScript.GlobalCommands.SdfNextComponent:
                    ++m_ComponentIndex;
                    m_DimensionIndex = 0;
                    break;
                case SketchControlsScript.GlobalCommands.SdfMoveComponentUp:
                    Perform(EditSdfGuideCommand.MoveComponent(
                        m_Stencil, m_ComponentIndex, m_ComponentIndex - 1));
                    --m_ComponentIndex;
                    m_DimensionIndex = 0;
                    break;
                case SketchControlsScript.GlobalCommands.SdfMoveComponentDown:
                    Perform(EditSdfGuideCommand.MoveComponent(
                        m_Stencil, m_ComponentIndex, m_ComponentIndex + 1));
                    ++m_ComponentIndex;
                    m_DimensionIndex = 0;
                    break;
                case SketchControlsScript.GlobalCommands.SdfCycleComponentOperation:
                    CycleOperation();
                    break;
                case SketchControlsScript.GlobalCommands.SdfRemoveComponent:
                    Perform(EditSdfGuideCommand.RemoveComponent(
                        m_Stencil, m_ComponentIndex));
                    m_ComponentIndex = Mathf.Min(
                        m_ComponentIndex, m_Stencil.ComponentCount - 1);
                    break;
                case SketchControlsScript.GlobalCommands.SdfDuplicateComponent:
                    Perform(EditSdfGuideCommand.DuplicateComponent(
                        m_Stencil, m_ComponentIndex));
                    ++m_ComponentIndex;
                    break;
                case SketchControlsScript.GlobalCommands.SdfEditorPreviousPage:
                    --m_Page;
                    break;
                case SketchControlsScript.GlobalCommands.SdfEditorNextPage:
                    m_Page = (m_Page + 1) % 7;
                    ConfigurePage();
                    break;
                case SketchControlsScript.GlobalCommands.SdfAddPrimitive:
                    AddPrimitive((SDFPrimitiveType)commandParam);
                    break;
                case SketchControlsScript.GlobalCommands.SdfNextPrimitiveDimension:
                    m_DimensionIndex = (m_DimensionIndex + 1) % DimensionCount;
                    ConfigurePage();
                    break;
                case SketchControlsScript.GlobalCommands.SdfAdjustPrimitiveDimension:
                    AdjustPrimitiveDimension(commandParam);
                    break;
                case SketchControlsScript.GlobalCommands.SdfAdjustComponentBlend:
                    AdjustBlend(commandParam);
                    break;
                case SketchControlsScript.GlobalCommands.SdfSetPrimitiveDimension:
                    OpenNumericInput(NumericValueKind.Dimension);
                    return;
                case SketchControlsScript.GlobalCommands.SdfSetComponentBlend:
                    OpenNumericInput(NumericValueKind.Blend);
                    return;
                case SketchControlsScript.GlobalCommands.SdfNextTransformValue:
                    m_TransformValueIndex = (m_TransformValueIndex + 1) % 7;
                    ConfigurePage();
                    break;
                case SketchControlsScript.GlobalCommands.SdfSetTransformValue:
                    OpenNumericInput(NumericValueKind.Transform);
                    return;
                case SketchControlsScript.GlobalCommands.SdfToggleComponentHandles:
                    m_EditComponentHandles = !m_EditComponentHandles;
                    m_Stencil.EditingOperands = m_EditComponentHandles;
                    ConfigurePage();
                    break;
                case SketchControlsScript.GlobalCommands.SdfToggleComponentFlip:
                    ToggleComponentFlip();
                    break;
            }
            Refresh();
        }

        private void ConfigureButtons()
        {
            if (m_TextButtonPrefab == null)
            {
                throw new InvalidOperationException("The SDF editor requires its text-button prefab.");
            }
            for (int i = 0; i < 6; ++i)
            {
                var button = Instantiate(m_TextButtonPrefab, transform, false);
                button.name = $"Operand action {i + 1}";
                button.m_ColorSelected = new Color(1f, 0.75f, 0.15f, 0.25f);
                button.m_ColorDeselected = Color.clear;
                m_Buttons.Add(button);
            }
            m_Title = CreateLabel("Title", new Vector3(-0.14f, 0.66f, -0.06f), 0.5f, 1.02f);
            m_Title.text = "Edit operands";
            m_StatusText = CreateLabel("Page and status", new Vector3(0f, 0.51f, -0.06f), 0.3f, 1.23f);
            m_OperandContext = CreateLabel("Selected operand", new Vector3(0f, 0.39f, -0.06f), 0.32f, 1.23f);
            m_DoneButton = Instantiate(m_TextButtonPrefab, transform, false);
            m_DoneButton.name = "Done editing operands";
            SetButtonLayout(m_DoneButton, new Vector2(0.5f, 0.66f), 0.25f, 0.12f);
            m_DoneButton.RegisterComponent();
            Configure(m_DoneButton, SketchControlsScript.GlobalCommands.SdfDoneEditing, "", "Done");
            m_PreviousPageButton = Instantiate(m_TextButtonPrefab, transform, false);
            m_PreviousPageButton.name = "Previous operand page";
            SetButtonLayout(m_PreviousPageButton, new Vector2(-0.44f, -0.64f), 0.38f, 0.13f);
            m_PreviousPageButton.RegisterComponent();
            Configure(m_PreviousPageButton, SketchControlsScript.GlobalCommands.SdfEditorPreviousPage, "", "Back");
            ConfigurePage();
        }

        private TextMeshPro CreateLabel(string name, Vector3 position, float fontSize, float width)
        {
            var labelObject = new GameObject(name);
            labelObject.transform.SetParent(transform, false);
            labelObject.transform.localPosition = position;
            labelObject.layer = gameObject.layer;
            var label = labelObject.AddComponent<TextMeshPro>();
            label.font = m_TextButtonPrefab.GetComponentInChildren<TextMeshPro>().font;
            label.fontSize = fontSize;
            label.alignment = TextAlignmentOptions.MidlineLeft;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.rectTransform.sizeDelta = new Vector2(width, 0.12f);
            return label;
        }

        private static Vector3 SetButtonLayout(OptionButton button, Vector2 center, float width, float height)
        {
            Vector3 size = button.GetComponent<BoxCollider>().size;
            Vector3 scale = new Vector3(width / size.x, height / size.y, 1f);
            button.transform.localPosition = new Vector3(center.x, center.y, -0.04f);
            button.transform.localRotation = Quaternion.identity;
            button.transform.localScale = scale;
            var text = button.GetComponentInChildren<TextMeshPro>();
            text.transform.localPosition = new Vector3(0f, 0f, -0.06f);
            text.transform.localScale = new Vector3(0.1f / scale.x, 0.1f / scale.y, 0.1f);
            text.rectTransform.sizeDelta = new Vector2((width - 0.07f) / 0.1f, (height - 0.02f) / 0.1f);
            text.margin = Vector4.zero;
            text.enableAutoSizing = true;
            text.fontSizeMin = 3.5f;
            text.fontSizeMax = 6f;
            text.fontSize = 6f;
            text.textWrappingMode = TextWrappingModes.NoWrap;
            text.overflowMode = TextOverflowModes.Ellipsis;
            text.alignment = TextAlignmentOptions.Midline;
            HierarchyUtils.RecursivelySetLayer(button.transform, button.transform.parent.gameObject.layer);
            return scale;
        }

        private void Configure(
            OptionButton button, SketchControlsScript.GlobalCommands command,
            string resourcePath, string description, int commandParam = -1)
        {
            button.gameObject.SetActive(true);
            button.SetContextCommand(command, null, description);
            button.SetCommandParameters(commandParam);
            string caption = description;
            switch (command)
            {
                case SketchControlsScript.GlobalCommands.SdfNextPrimitiveDimension:
                    caption = $"Dimension: {DimensionName}";
                    break;
                case SketchControlsScript.GlobalCommands.SdfAdjustPrimitiveDimension:
                    caption = $"{DimensionName} {(commandParam > 0 ? "+" : "-")}";
                    break;
                case SketchControlsScript.GlobalCommands.SdfAdjustComponentBlend:
                    caption = $"Blend {(commandParam > 0 ? "+" : "-")}";
                    break;
                case SketchControlsScript.GlobalCommands.SdfNextTransformValue:
                    caption = $"Value: {TransformValueName}";
                    break;
                case SketchControlsScript.GlobalCommands.SdfSetTransformValue:
                    caption = $"Set {TransformValueName}";
                    break;
                case SketchControlsScript.GlobalCommands.SdfEditorNextPage:
                    caption = m_Page == 0 ? "Controls" : m_Page == 6 ? "Operands" : "Next";
                    break;
            }
            ((TextOptionButton)button).ButtonLabel = caption;
        }

        private static void Disable(OptionButton button)
        {
            button.gameObject.SetActive(false);
        }

        private void ConfigurePage()
        {
            bool layoutChanged = m_LayoutPage != m_Page;
            m_LayoutPage = m_Page;
            for (int i = 0; i < m_Buttons.Count; ++i)
            {
                Vector2 center;
                float width;
                float height;
                if (i == 5)
                {
                    center = new Vector2(0.44f, -0.64f); width = 0.38f; height = 0.13f;
                }
                else if (m_Page == 0 && i < 4)
                {
                    center = new Vector2(0f, 0.25f - i * 0.17f); width = 1.22f; height = 0.135f;
                }
                else if (m_Page == 0)
                {
                    center = new Vector2(0f, -0.64f); width = 0.38f; height = 0.13f;
                }
                else
                {
                    center = new Vector2(i % 2 == 0 ? -0.32f : 0.32f, 0.21f - i / 2 * 0.25f);
                    width = 0.58f; height = 0.16f;
                }
                m_DesiredScales[i] = SetButtonLayout(m_Buttons[i], center, width, height);
            }
            m_PreviousPageButton.gameObject.SetActive(m_Page != 0);
            switch (m_Page)
            {
                case 0:
                    var components = m_Stencil.GetComponentDefinitions();
                    int start = m_ListStart < components.Count ? m_ListStart : 0;
                    for (int slot = 0; slot < 4; ++slot)
                    {
                        int index = start + slot;
                        Configure(m_Buttons[slot], SketchControlsScript.GlobalCommands.SdfSelectComponent,
                            "", index < components.Count ? OperandLabel(components[index], index) : "", index);
                        m_Buttons[slot].gameObject.SetActive(index < components.Count);
                    }
                    if (components.Count == 0)
                    {
                        Configure(m_Buttons[0], SketchControlsScript.GlobalCommands.SdfAddPrimitive,
                            "", "Add sphere operand", (int)SDFPrimitiveType.Sphere);
                    }
                    Configure(m_Buttons[4], SketchControlsScript.GlobalCommands.SdfOperandListPage,
                        "", "More operands");
                    m_Buttons[4].gameObject.SetActive(components.Count > 4);
                    Configure(m_Buttons[5], SketchControlsScript.GlobalCommands.SdfEditorNextPage,
                        "", "Controls");
                    break;
                case 1:
                    Configure(m_Buttons[0], SketchControlsScript.GlobalCommands.SdfPreviousComponent,
                        "Icons/backwardarrow", "Previous operand");
                    Configure(m_Buttons[1], SketchControlsScript.GlobalCommands.SdfNextComponent,
                        "Icons/forwardarrow", "Next operand");
                    Configure(m_Buttons[2], SketchControlsScript.GlobalCommands.SdfMoveComponentUp,
                        "Icons/uparrow", "Move operand up");
                    Configure(m_Buttons[3], SketchControlsScript.GlobalCommands.SdfMoveComponentDown,
                        "Icons/downarrow", "Move operand down");
                    Configure(m_Buttons[4], SketchControlsScript.GlobalCommands.SdfCycleComponentOperation,
                        "Icons/rebrush", "Change operation");
                    Configure(m_Buttons[5], SketchControlsScript.GlobalCommands.SdfEditorNextPage,
                        "Icons/forwardarrow", "Edit operand values");
                    break;
                case 2:
                    Configure(m_Buttons[0],
                        SketchControlsScript.GlobalCommands.SdfNextPrimitiveDimension,
                        "Icons/settings", $"Next dimension ({DimensionName})");
                    Configure(m_Buttons[1],
                        SketchControlsScript.GlobalCommands.SdfAdjustPrimitiveDimension,
                        "Icons/IcosaCategories/minus-solid", $"Decrease {DimensionName}", -1);
                    Configure(m_Buttons[2],
                        SketchControlsScript.GlobalCommands.SdfAdjustPrimitiveDimension,
                        "Icons/additive", $"Increase {DimensionName}", 1);
                    Configure(m_Buttons[3],
                        SketchControlsScript.GlobalCommands.SdfAdjustComponentBlend,
                        "Icons/IcosaCategories/minus-solid", "Decrease blend", -1);
                    Configure(m_Buttons[4],
                        SketchControlsScript.GlobalCommands.SdfAdjustComponentBlend,
                        "Icons/additive", "Increase blend", 1);
                    Configure(m_Buttons[5], SketchControlsScript.GlobalCommands.SdfEditorNextPage,
                        "Icons/forwardarrow", "Numeric values");
                    break;
                case 3:
                    Configure(m_Buttons[0],
                        SketchControlsScript.GlobalCommands.SdfNextPrimitiveDimension,
                        "Icons/settings", $"Next dimension ({DimensionName})");
                    Configure(m_Buttons[1],
                        SketchControlsScript.GlobalCommands.SdfSetPrimitiveDimension,
                        "Icons/settings", $"Set {DimensionName}");
                    Configure(m_Buttons[2],
                        SketchControlsScript.GlobalCommands.SdfSetComponentBlend,
                        "Icons/settings", "Set blend");
                    Configure(m_Buttons[3],
                        SketchControlsScript.GlobalCommands.SdfNextTransformValue,
                        "Icons/settings", $"Next transform value ({TransformValueName})");
                    Configure(m_Buttons[4],
                        SketchControlsScript.GlobalCommands.SdfSetTransformValue,
                        "Icons/settings", $"Set {TransformValueName}");
                    Configure(m_Buttons[5], SketchControlsScript.GlobalCommands.SdfEditorNextPage,
                        "Icons/forwardarrow", "Component tools");
                    break;
                case 4:
                    Configure(m_Buttons[0],
                        SketchControlsScript.GlobalCommands.SdfToggleOperandIsolation,
                        "Icons/selection", m_IsolateOperand ? "Show all operands" : "Isolate operand");
                    Configure(m_Buttons[1], SketchControlsScript.GlobalCommands.SdfRemoveComponent,
                        "Icons/Knot_Delete", "Remove component");
                    bool componentIsFlipped = m_ComponentIndex >= 0 &&
                        m_Stencil.GetComponentDefinitions()[m_ComponentIndex].Flip;
                    Configure(m_Buttons[2],
                        SketchControlsScript.GlobalCommands.SdfToggleComponentFlip,
                        "Icons/flipselection_outline",
                        componentIsFlipped ? "Restore component" : "Invert component");
                    Configure(m_Buttons[3],
                        SketchControlsScript.GlobalCommands.SdfDuplicateComponent,
                        "Icons/copy", "Duplicate component");
                    Configure(m_Buttons[4], SketchControlsScript.GlobalCommands.SdfDoneEditing,
                        "Icons/checked_overlay", "Done editing operands");
                    Configure(m_Buttons[5], SketchControlsScript.GlobalCommands.SdfEditorNextPage,
                        "Icons/forwardarrow", "Add operands");
                    break;
                case 5:
                    ConfigureAddButton(0, SDFPrimitiveType.Sphere, "Icons/guide_sphere");
                    ConfigureAddButton(1, SDFPrimitiveType.Torus, "Icons/settings");
                    ConfigureAddButton(2, SDFPrimitiveType.Cuboid, "Icons/guide_cube");
                    ConfigureAddButton(3, SDFPrimitiveType.BoxFrame, "Icons/settings");
                    ConfigureAddButton(4, SDFPrimitiveType.Cylinder, "Icons/settings");
                    Configure(m_Buttons[5], SketchControlsScript.GlobalCommands.SdfEditorNextPage,
                        "Icons/forwardarrow", "More component types");
                    break;
                default:
                    ConfigureAddButton(0, SDFPrimitiveType.Capsule, "Icons/guide_capsule");
                    ConfigureAddButton(1, SDFPrimitiveType.Ellipsoid, "Icons/guide_ellipsoid");
                    ConfigureAddButton(2, SDFPrimitiveType.Cone, "Icons/settings");
                    ConfigureAddButton(3, SDFPrimitiveType.Pyramid, "Icons/settings");
                    Disable(m_Buttons[4]);
                    Configure(m_Buttons[5], SketchControlsScript.GlobalCommands.SdfEditorNextPage,
                        "Icons/backwardarrow", "Component controls");
                    break;
            }
            if (layoutChanged)
            {
                m_PendingLayoutScales = (Vector3[])m_DesiredScales.Clone();
            }
        }

        private void LateUpdate()
        {
            if (m_CheckSelection)
            {
                m_CheckSelection = false;
                if (Active == this && SelectionManager.m_Instance.SelectedSdfGuide != m_Stencil)
                {
                    CloseEditor();
                }
            }
            if (m_PendingLayoutScales == null) { return; }
            // Refresh BaseButton's hover/availability scale after its UI manager finishes iterating.
            for (int i = 0; i < m_Buttons.Count; ++i)
            {
                m_Buttons[i].transform.localScale = m_PendingLayoutScales[i];
                Vector3 position = m_Buttons[i].transform.localPosition;
                position.z = -0.04f;
                m_Buttons[i].transform.localPosition = position;
                m_Buttons[i].RegisterComponent();
            }
            m_PendingLayoutScales = null;
        }

        private void ConfigureAddButton(
            int buttonIndex, SDFPrimitiveType type, string resourcePath)
        {
            Configure(
                m_Buttons[buttonIndex],
                SketchControlsScript.GlobalCommands.SdfAddPrimitive,
                resourcePath,
                $"Add {SdfStencil.PrimitiveTypeName(type)}",
                (int)type);
        }

        private void AddPrimitive(SDFPrimitiveType type)
        {
            Vector4 geometry;
            switch (type)
            {
                case SDFPrimitiveType.Sphere:
                    geometry = new Vector4(0.25f, 0f, 0f, 0f);
                    break;
                case SDFPrimitiveType.Torus:
                    geometry = new Vector4(0.25f, 0.08f, 0f, 0f);
                    break;
                case SDFPrimitiveType.Cuboid:
                    geometry = new Vector4(0.25f, 0.25f, 0.25f, 0f);
                    break;
                case SDFPrimitiveType.BoxFrame:
                    geometry = new Vector4(0.25f, 0.25f, 0.25f, 0.05f);
                    break;
                case SDFPrimitiveType.Cylinder:
                case SDFPrimitiveType.Cone:
                case SDFPrimitiveType.Pyramid:
                    geometry = new Vector4(0.25f, 0.25f, 0f, 0f);
                    break;
                case SDFPrimitiveType.Capsule:
                    geometry = new Vector4(0.15f, 0.25f, 0f, 0f);
                    break;
                case SDFPrimitiveType.Ellipsoid:
                    geometry = new Vector4(0.25f, 0.2f, 0.15f, 0f);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(type), type, null);
            }

            Perform(EditSdfGuideCommand.AddPrimitive(
                m_Stencil, type, geometry, TrTransform.identity));
            m_ComponentIndex = m_Stencil.ComponentCount - 1;
            m_DimensionIndex = 0;
            m_Page = 0;
            ConfigurePage();
        }

        private SdfStencil.PrimitiveDefinition? SelectedPrimitive
        {
            get
            {
                if (m_Stencil == null || m_ComponentIndex < 0 ||
                    m_ComponentIndex >= m_Stencil.ComponentCount)
                {
                    return null;
                }
                return m_Stencil.GetComponentDefinitions()[m_ComponentIndex].Primitive;
            }
        }

        private int DimensionCount
        {
            get
            {
                SdfStencil.PrimitiveDefinition? primitive = SelectedPrimitive;
                if (!primitive.HasValue)
                {
                    return 0;
                }
                return DimensionCountForPrimitive(primitive.Value.Type);
            }
        }

        private static int DimensionCountForPrimitive(SDFPrimitiveType type)
        {
            switch (type)
            {
                case SDFPrimitiveType.Sphere: return 1;
                case SDFPrimitiveType.Torus:
                case SDFPrimitiveType.Cylinder:
                case SDFPrimitiveType.Capsule:
                case SDFPrimitiveType.Cone:
                case SDFPrimitiveType.Pyramid:
                    return 2;
                case SDFPrimitiveType.Cuboid:
                case SDFPrimitiveType.Ellipsoid:
                    return 3;
                case SDFPrimitiveType.BoxFrame: return 4;
                default: return 0;
            }
        }

        private static Vector3 DimensionAxis(int dimensionIndex)
        {
            switch (dimensionIndex)
            {
                case 0: return Vector3.right;
                case 1: return Vector3.up;
                case 2: return Vector3.forward;
                default: return new Vector3(1f, 1f, 1f).normalized;
            }
        }

        private string DimensionName
        {
            get
            {
                SdfStencil.PrimitiveDefinition? primitive = SelectedPrimitive;
                if (!primitive.HasValue)
                {
                    return "dimension";
                }
                string[][] names =
                {
                    new[] { "radius" },
                    new[] { "major radius", "minor radius" },
                    new[] { "width", "height", "depth" },
                    new[] { "width", "height", "depth", "thickness" },
                    new[] { "radius", "half length" },
                    new[] { "radius", "half segment" },
                    new[] { "x radius", "y radius", "z radius" },
                    new[] { "radius", "half height" },
                    new[] { "half width", "half height" },
                };
                return names[(int)primitive.Value.Type][m_DimensionIndex];
            }
        }

        private void AdjustPrimitiveDimension(int direction)
        {
            SdfStencil.PrimitiveDefinition primitive = SelectedPrimitive.Value;
            Vector4 geometry = primitive.Geometry;
            geometry[m_DimensionIndex] = Mathf.Max(
                k_MinimumDimension,
                geometry[m_DimensionIndex] + direction * k_DimensionStep);
            Perform(EditSdfGuideCommand.SetPrimitiveGeometry(
                m_Stencil, m_ComponentIndex, primitive.Type, geometry));
        }

        private void AdjustBlend(int direction)
        {
            SdfStencil.ComponentDefinition component =
                m_Stencil.GetComponentDefinitions()[m_ComponentIndex];
            Perform(EditSdfGuideCommand.SetComponentBlend(
                m_Stencil, m_ComponentIndex,
                Mathf.Max(0f, component.Blend + direction * k_BlendStep)));
        }

        private string TransformValueName
        {
            get
            {
                string[] names =
                {
                    "position X", "position Y", "position Z",
                    "rotation X", "rotation Y", "rotation Z", "scale",
                };
                return names[m_TransformValueIndex];
            }
        }

        private float SelectedTransformValue
        {
            get
            {
                TrTransform transform =
                    m_Stencil.GetComponentDefinitions()[m_ComponentIndex].Transform;
                if (m_TransformValueIndex < 3)
                {
                    return transform.translation[m_TransformValueIndex];
                }
                if (m_TransformValueIndex < 6)
                {
                    return transform.rotation.eulerAngles[m_TransformValueIndex - 3];
                }
                return transform.scale;
            }
        }

        private void OpenNumericInput(NumericValueKind kind)
        {
            int componentIndex = m_ComponentIndex;
            int dimensionIndex = m_DimensionIndex;
            int transformValueIndex = m_TransformValueIndex;
            SdfStencil stencil = m_Stencil;
            Guid componentIdentity = stencil.GetComponentIdentity(stencil.GetComponents()[componentIndex]);
            string value;
            string title;
            if (kind == NumericValueKind.Dimension)
            {
                value = SelectedPrimitive.Value.Geometry[dimensionIndex]
                    .ToString("0.###", CultureInfo.InvariantCulture);
                title = $"Set {DimensionName}";
            }
            else if (kind == NumericValueKind.Blend)
            {
                value = stencil.GetComponentDefinitions()[componentIndex].Blend
                    .ToString("0.###", CultureInfo.InvariantCulture);
                title = "Set blend";
            }
            else
            {
                value = SelectedTransformValue.ToString("0.###", CultureInfo.InvariantCulture);
                title = $"Set {TransformValueName}";
            }

            m_Popup.SetPersistent(false);
            NumericInputPopupWindow numericPopup =
                SelectionTray.Instance?.OpenNumericInput(title);
            if (numericPopup == null)
            {
                m_Popup.SetPersistent(true);
                return;
            }

            numericPopup.Initialize(value, input => ApplyNumericInput(
                stencil, componentIdentity, dimensionIndex, transformValueIndex, kind, input));
            numericPopup.m_OnClose += () =>
            {
                if (stencil != null)
                {
                    stencil.StartCoroutine(ReopenEditorNextFrame(
                        stencil, componentIdentity, dimensionIndex, transformValueIndex));
                }
            };
        }

        private static void ApplyNumericInput(
            SdfStencil stencil, Guid componentIdentity, int dimensionIndex,
            int transformValueIndex, NumericValueKind kind, string input)
        {
            float minimum = kind == NumericValueKind.Dimension ||
                (kind == NumericValueKind.Transform && transformValueIndex == 6)
                ? k_MinimumDimension
                : kind == NumericValueKind.Blend ? 0f : float.NegativeInfinity;
            if (stencil == null ||
                !float.TryParse(input, NumberStyles.Float, CultureInfo.InvariantCulture,
                    out float value) || float.IsNaN(value) || float.IsInfinity(value) ||
                value < minimum)
            {
                OutputWindowScript.m_Instance.CreateInfoCardAtController(
                    InputManager.ControllerName.Brush,
                    kind == NumericValueKind.Dimension
                        ? $"Enter a dimension of at least {k_MinimumDimension:0.###}."
                        : kind == NumericValueKind.Blend
                        ? "Enter a blend value of zero or more."
                        : transformValueIndex == 6
                        ? $"Enter a scale of at least {k_MinimumDimension:0.###}."
                        : "Enter a finite transform value.");
                return;
            }

            int componentIndex = FindComponentIndex(stencil, componentIdentity);
            if (componentIndex < 0)
            {
                return;
            }

            SdfStencil.ComponentDefinition component =
                stencil.GetComponentDefinitions()[componentIndex];
            if (kind == NumericValueKind.Dimension)
            {
                if (!component.IsPrimitive || dimensionIndex < 0 ||
                    dimensionIndex >= DimensionCountForPrimitive(component.Primitive.Value.Type))
                {
                    return;
                }
                SdfStencil.PrimitiveDefinition primitive = component.Primitive.Value;
                Vector4 geometry = primitive.Geometry;
                geometry[dimensionIndex] = value;
                Perform(EditSdfGuideCommand.SetPrimitiveGeometry(
                    stencil, componentIndex, primitive.Type, geometry));
            }
            else if (kind == NumericValueKind.Blend)
            {
                Perform(EditSdfGuideCommand.SetComponentBlend(
                    stencil, componentIndex, value));
            }
            else
            {
                TrTransform transform = component.Transform;
                if (transformValueIndex < 3)
                {
                    transform.translation[transformValueIndex] = value;
                }
                else if (transformValueIndex < 6)
                {
                    Vector3 euler = transform.rotation.eulerAngles;
                    euler[transformValueIndex - 3] = value;
                    transform.rotation = Quaternion.Euler(euler);
                }
                else
                {
                    transform.scale = value;
                }
                Perform(EditSdfGuideCommand.SetComponentTransform(
                    stencil, componentIndex, transform));
            }
        }

        private static int FindComponentIndex(SdfStencil stencil, Guid identity)
        {
            var components = stencil.GetComponents();
            for (int i = 0; i < components.Count; ++i)
            {
                if (stencil.GetComponentIdentity(components[i]) == identity)
                {
                    return i;
                }
            }
            return -1;
        }

        private static IEnumerator ReopenEditorNextFrame(
            SdfStencil stencil, Guid componentIdentity, int dimensionIndex,
            int transformValueIndex)
        {
            yield return null;
            if (stencil != null && SelectionManager.m_Instance.SelectedSdfGuide == stencil)
            {
                SelectionTray.Instance?.OpenSdfEditor(
                    FindComponentIndex(stencil, componentIdentity), dimensionIndex, page: 2,
                    transformValueIndex: transformValueIndex);
            }
        }

        private void CycleOperation()
        {
            SdfStencil.ComponentDefinition component =
                m_Stencil.GetComponentDefinitions()[m_ComponentIndex];
            SDFCombineType operation;
            switch (component.Operation)
            {
                case SDFCombineType.SmoothUnion:
                    operation = SDFCombineType.SmoothSubtract;
                    break;
                case SDFCombineType.SmoothSubtract:
                    operation = SDFCombineType.SmoothIntersect;
                    break;
                default:
                    operation = SDFCombineType.SmoothUnion;
                    break;
            }
            Perform(EditSdfGuideCommand.SetComponentOperation(
                m_Stencil, m_ComponentIndex, operation));
        }

        private void ToggleComponentFlip()
        {
            SdfStencil.ComponentDefinition component =
                m_Stencil.GetComponentDefinitions()[m_ComponentIndex];
            Perform(EditSdfGuideCommand.SetComponentFlip(
                m_Stencil, m_ComponentIndex, !component.Flip));
        }

        private static void Perform(BaseCommand command)
        {
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
        }

        internal TrTransform BeginHandleTransform(SdfComponentHandle handle)
        {
            m_ComponentIndex = handle.ComponentIndex;
            m_ListStart = m_ComponentIndex / 4 * 4;
            handle.GestureStart = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
            handle.GesturePreview = handle.GestureStart;
            m_DimensionIndex = 0;
            Refresh();
            return m_Stencil.GetComponentDefinitions()[m_ComponentIndex].Transform;
        }

        internal Vector4 BeginHandleResize(SdfComponentHandle handle)
        {
            m_ComponentIndex = handle.ComponentIndex;
            m_ListStart = m_ComponentIndex / 4 * 4;
            handle.GestureStart = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
            handle.GesturePreview = handle.GestureStart;
            if (!handle.IsScaleHandle) { m_DimensionIndex = handle.DimensionIndex; }
            Refresh();
            if (handle.IsScaleHandle)
            {
                var component = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
                Vector3 center = (TrTransform.FromTransform(m_Stencil.transform) * component.Transform).translation;
                return new Vector4(component.Transform.scale,
                    Vector3.Distance(center, handle.transform.position), 0f, 0f);
            }
            return m_Stencil.GetComponentDefinitions()[m_ComponentIndex]
                .Primitive.Value.Geometry;
        }

        internal void PreviewHandleTransform(SdfComponentHandle handle)
        {
            if (!HandleTargetsCurrentOperand(handle)) { return; }
            if (!m_EditComponentHandles || handle.ComponentIndex < 0 ||
                handle.ComponentIndex >= m_Stencil.ComponentCount)
            {
                return;
            }

            TrTransform transform = ComponentTransformFromHandle(handle);
            TrTransform current =
                m_Stencil.GetComponentDefinitions()[handle.ComponentIndex].Transform;
            if (!TrTransform.Approximately(current, transform))
            {
                m_Stencil.SetComponentTransform(handle.ComponentIndex, transform);
                handle.GesturePreview = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
            }
        }

        internal void CommitHandleTransform(
            SdfComponentHandle handle, TrTransform dragStart)
        {
            if (!HandleTargetsCurrentOperand(handle)) { return; }
            if (!m_EditComponentHandles || handle.ComponentIndex < 0 ||
                handle.ComponentIndex >= m_Stencil.ComponentCount)
            {
                return;
            }

            PreviewHandleTransform(handle);
            TrTransform dragEnd =
                m_Stencil.GetComponentDefinitions()[handle.ComponentIndex].Transform;
            if (!TrTransform.Approximately(dragStart, dragEnd))
            {
                m_Stencil.SetComponentTransform(handle.ComponentIndex, dragStart);
                Perform(EditSdfGuideCommand.SetComponentTransform(
                    m_Stencil, handle.ComponentIndex, dragEnd));
            }
            Refresh();
        }

        internal void PreviewHandleResize(SdfComponentHandle handle)
        {
            if (!HandleTargetsCurrentOperand(handle)) { return; }
            if (!m_EditComponentHandles || (!handle.IsDimensionHandle && !handle.IsScaleHandle) ||
                handle.ComponentIndex < 0 ||
                handle.ComponentIndex >= m_Stencil.ComponentCount)
            {
                return;
            }

            SdfStencil.ComponentDefinition component =
                m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
            if (handle.IsScaleHandle)
            {
                TrTransform next = component.Transform;
                Vector3 center = (TrTransform.FromTransform(m_Stencil.transform) * next).translation;
                Vector4 start = handle.ResizeStart;
                next.scale = Mathf.Max(k_MinimumDimension,
                    start.x * Vector3.Distance(center, handle.transform.position) / Mathf.Max(0.001f, start.y));
                m_Stencil.SetComponentTransform(handle.ComponentIndex, next);
                handle.GesturePreview = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
                return;
            }
            if (!component.IsPrimitive) { return; }

            TrTransform componentPose_GS =
                TrTransform.FromTransform(m_Stencil.transform) * component.Transform;
            Vector3 axis_GS = componentPose_GS.rotation * handle.DimensionAxis;
            float dimension = Vector3.Dot(
                handle.transform.position - componentPose_GS.translation,
                axis_GS.normalized) / Mathf.Max(k_MinimumDimension, componentPose_GS.scale);
            Vector4 geometry = component.Primitive.Value.Geometry;
            geometry[handle.DimensionIndex] = Mathf.Max(k_MinimumDimension, dimension);
            if (!Mathf.Approximately(
                component.Primitive.Value.Geometry[handle.DimensionIndex],
                geometry[handle.DimensionIndex]))
            {
                m_Stencil.SetComponentPrimitiveGeometry(handle.ComponentIndex, geometry);
                handle.GesturePreview = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
            }
        }

        internal void CommitHandleResize(
            SdfComponentHandle handle, Vector4 dragStart)
        {
            if (!HandleTargetsCurrentOperand(handle)) { return; }
            if (!m_EditComponentHandles || (!handle.IsDimensionHandle && !handle.IsScaleHandle) ||
                handle.ComponentIndex < 0 ||
                handle.ComponentIndex >= m_Stencil.ComponentCount)
            {
                return;
            }

            if (handle.IsScaleHandle)
            {
                PreviewHandleResize(handle);
                TrTransform next = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex].Transform;
                TrTransform previous = next;
                previous.scale = dragStart.x;
                if (!TrTransform.Approximately(previous, next))
                {
                    m_Stencil.SetComponentTransform(handle.ComponentIndex, previous);
                    Perform(EditSdfGuideCommand.SetComponentTransform(m_Stencil, handle.ComponentIndex, next));
                }
                Refresh();
                return;
            }
            PreviewHandleResize(handle);
            SdfStencil.PrimitiveDefinition primitive =
                m_Stencil.GetComponentDefinitions()[handle.ComponentIndex].Primitive.Value;
            Vector4 dragEnd = primitive.Geometry;
            if (dragStart != dragEnd)
            {
                m_Stencil.SetComponentPrimitiveGeometry(handle.ComponentIndex, dragStart);
                Perform(EditSdfGuideCommand.SetPrimitiveGeometry(
                    m_Stencil, handle.ComponentIndex, primitive.Type, dragEnd));
            }
            Refresh();
        }

        private TrTransform ComponentTransformFromHandle(SdfComponentHandle handle)
        {
            TrTransform sdfPose_GS = TrTransform.FromTransform(m_Stencil.transform);
            float componentScale =
                m_Stencil.GetComponentDefinitions()[handle.ComponentIndex].Transform.scale;
            TrTransform handlePose_GS = TrTransform.TRS(
                handle.transform.position,
                handle.transform.rotation,
                sdfPose_GS.scale * componentScale);
            return sdfPose_GS.inverse * handlePose_GS;
        }

        private static string OperandLabel(SdfStencil.ComponentDefinition component, int index)
        {
            string shape = component.IsPrimitive ? SdfStencil.PrimitiveTypeName(component.Primitive.Value.Type) : "mesh";
            return $"{index + 1}. {shape} - {SdfStencil.OperationName(component.Operation)}{(component.Flip ? " - inverted" : string.Empty)}";
        }

        private void FinishGestures()
        {
            foreach (SdfComponentHandle[] handles in m_ComponentHandles.Values.ToArray())
                foreach (SdfComponentHandle handle in handles)
                {
                    if (handle != null) { handle.FinishGesture(); }
                }
        }

        private bool HandleTargetsCurrentOperand(SdfComponentHandle handle)
        {
            return m_Stencil != null && handle.GestureStart != null &&
                handle.ComponentIndex >= 0 && handle.ComponentIndex < m_Stencil.ComponentCount &&
                m_Stencil.GetComponentDefinitions()[handle.ComponentIndex].Identity == handle.GestureStart.Identity;
        }

        internal void CancelHandleGesture(SdfComponentHandle handle)
        {
            if (!HandleTargetsCurrentOperand(handle)) { return; }
            var current = m_Stencil.GetComponentDefinitions()[handle.ComponentIndex];
            var last = handle.GesturePreview;
            // An undo or external edit may already have replaced this field. Never overwrite it.
            if (last != null && TrTransform.Approximately(current.Transform, last.Transform))
            {
                m_Stencil.SetComponentTransform(handle.ComponentIndex, handle.GestureStart.Transform);
            }
            if (current.IsPrimitive && last != null && last.IsPrimitive &&
                current.Primitive.Value.Geometry == last.Primitive.Value.Geometry)
            {
                m_Stencil.SetComponentPrimitiveGeometry(handle.ComponentIndex,
                    handle.GestureStart.Primitive.Value.Geometry);
            }
        }

        private void OnHistoryChanged(BaseCommand command)
        {
            CancelGestures();
            Refresh();
        }

        private void CancelGestures()
        {
            foreach (var handles in m_ComponentHandles.Values.ToArray())
                foreach (var handle in handles)
                {
                    if (handle != null) { handle.CancelGesture(); }
                }
        }

        private void RefreshComponentHandles()
        {
            if (!m_EditComponentHandles || m_Stencil == null || !m_DisplaysVisible)
            {
                DestroyComponentHandles();
                foreach (var visual in m_OperandVisuals.Values) { visual.Hide(); }
                return;
            }

            IReadOnlyList<SdfStencil.ComponentDefinition> components =
                m_Stencil.GetComponentDefinitions();
            TrTransform guidePose = TrTransform.FromTransform(m_Stencil.transform);
            for (int i = 0; i < components.Count; ++i)
            {
                var component = components[i];
                int dimensions = component.IsPrimitive
                    ? DimensionCountForPrimitive(component.Primitive.Value.Type) : 0;
                TrTransform pose = guidePose * component.Transform;
                if (!m_ComponentHandles.TryGetValue(component.Identity, out var handles) ||
                    handles.Length != dimensions + 2)
                {
                    if (handles != null) { DisposeHandles(handles); }
                    Material material = m_Stencil.GetComponentInChildren<Renderer>(true)?.sharedMaterial;
                    handles = new SdfComponentHandle[dimensions + 2];
                    handles[0] = SdfComponentHandle.Create(this, i, pose, material);
                    for (int d = 0; d < dimensions; ++d)
                    {
                        handles[d + 1] = SdfComponentHandle.CreateDimension(
                            this, i, d, DimensionAxis(d), pose, material);
                    }
                    handles[dimensions + 1] = SdfComponentHandle.CreateScale(this, i, pose, material);
                    m_ComponentHandles[component.Identity] = handles;
                }

                if (!m_OperandVisuals.TryGetValue(component.Identity, out SdfOperandVisual visual))
                {
                    visual = new SdfOperandVisual(m_Stencil.transform);
                    m_OperandVisuals.Add(component.Identity, visual);
                }
                visual.Update(component, i == m_ComponentIndex, !m_IsolateOperand || i == m_ComponentIndex);
                handles[0].OperandVisual = visual;
                handles[0].CanPick = !m_IsolateOperand || i == m_ComponentIndex;
                for (int slot = 0; slot < handles.Length; ++slot)
                {
                    int dimension = slot - 1;
                    var handle = handles[slot];
                    handle.SetComponentIndex(i);
                    bool selected = i == m_ComponentIndex;
                    handle.gameObject.SetActive(slot == 0 || selected);
                    handle.SetControlsVisible(selected);
                    if (handle.IsScaleHandle)
                    {
                        Bounds bounds = SdfStencil.CalculatePreviewBounds(new[] { component });
                        float reach = Mathf.Max(bounds.extents.magnitude, 0.05f);
                        Vector3 center = m_Stencil.transform.TransformPoint(bounds.center);
                        handle.SetPose(TrTransform.TR(center + pose.rotation * Vector3.one.normalized *
                            (reach * Mathf.Abs(m_Stencil.transform.lossyScale.x) + 0.08f), pose.rotation));
                        continue;
                    }
                    handle.SetPose(slot == 0 ? pose : TrTransform.TRS(
                        pose * (DimensionAxis(dimension) * component.Primitive.Value.Geometry[dimension]),
                        pose.rotation, 1f));
                    handle.SetSelected(i == m_ComponentIndex && (slot == 0 || dimension == m_DimensionIndex));
                }
            }

            if (m_ComponentHandles.Count > components.Count)
            {
                var removed = new HashSet<Guid>(m_ComponentHandles.Keys);
                foreach (var component in components) { removed.Remove(component.Identity); }
                foreach (Guid id in removed)
                {
                    DisposeHandles(m_ComponentHandles[id]);
                    m_ComponentHandles.Remove(id);
                    if (m_OperandVisuals.TryGetValue(id, out SdfOperandVisual visual))
                    {
                        visual.Dispose();
                        m_OperandVisuals.Remove(id);
                    }
                }
            }
        }

        private static void DisposeHandles(SdfComponentHandle[] handles)
        {
            foreach (var handle in handles)
            {
                if (handle != null) { handle.DisposeHandle(); }
            }
        }

        private void DestroyComponentHandles()
        {
            foreach (var handles in m_ComponentHandles.Values) { DisposeHandles(handles); }
            m_ComponentHandles.Clear();
        }

        private void ClampComponentSelection()
        {
            int count = m_Stencil != null ? m_Stencil.ComponentCount : 0;
            m_ComponentIndex = count == 0
                ? -1
                : Mathf.Clamp(m_ComponentIndex, 0, count - 1);
            m_DimensionIndex = Mathf.Clamp(
                m_DimensionIndex, 0, Mathf.Max(0, DimensionCount - 1));
        }

        private void Refresh()
        {
            if (m_Closing || m_Refreshing || m_Stencil == null) { return; }
            m_Refreshing = true;
            try { RefreshContents(); }
            finally { m_Refreshing = false; }
        }

        private void RefreshContents()
        {
            ClampComponentSelection();
            string status = m_Stencil.VisualStatus == SdfStencil.PreviewStatus.Pending ? "Updating" :
                m_Stencil.VisualStatus == SdfStencil.PreviewStatus.Empty ? "No preview surface" :
                m_Stencil.VisualStatus == SdfStencil.PreviewStatus.Failed ? "Preview failed" : "Ready";
            string[] pages = { "Operands", "Order and operation", "Dimensions and blend",
                "Numeric values", "Operand tools", "Add operand", "More shapes" };
            m_StatusText.text = $"{pages[m_Page]} - {status}";
            int count = m_Stencil != null ? m_Stencil.ComponentCount : 0;
            string label = "No operands";
            if (m_ComponentIndex >= 0)
            {
                SdfStencil.ComponentDefinition component =
                    m_Stencil.GetComponentDefinitions()[m_ComponentIndex];
                string type = component.IsPrimitive
                    ? SdfStencil.PrimitiveTypeName(component.Primitive.Value.Type)
                    : "mesh";
                string dimension = component.IsPrimitive
                    ? $" · {DimensionName} {component.Primitive.Value.Geometry[m_DimensionIndex]:0.###}"
                    : string.Empty;
                label = $"Operand {m_ComponentIndex + 1}/{count}: " +
                    $"{type} · {SdfStencil.OperationName(component.Operation)}" +
                    $"{dimension} · blend {component.Blend:0.###}";
            }
            m_OperandContext.text = label;
            m_OperandContext.enableAutoSizing = true;
            m_OperandContext.fontSizeMin = 0.25f;
            m_OperandContext.fontSizeMax = 0.32f;
            m_Popup.SetWindowText($"Edit operands · {m_Stencil.VisualStatus}\n{label}");

            if (m_Page >= 0)
            {
                ConfigurePage();
            }

            RefreshComponentHandles();

            foreach (OptionButton button in m_Buttons)
            {
                bool available = CanHandle(button.m_Command, button.m_CommandParam);
                button.SetButtonAvailable(available);
                bool selected = button.m_Command == SketchControlsScript.GlobalCommands.SdfSelectComponent &&
                    button.m_CommandParam == m_ComponentIndex;
                button.SetButtonSelected(selected);
                button.GetComponentInChildren<TextMeshPro>().color = available ? Color.black : Color.gray;
            }
        }

        private void OnSelectionChanged()
        {
            if (Active != this) { return; }
            // Selection-tool activation can clear and restore selection during one update.
            m_CheckSelection = true;
        }

        private void OnToolChanged()
        {
            if (Active != this) { return; }
            if (SketchSurfacePanel.m_Instance.ActiveToolType == BaseTool.ToolType.SelectionTool)
            {
                return;
            }
            FinishGestures();
            CloseEditor();
        }

        private void Update()
        {
            if (m_Closing) { return; }
            if (m_Stencil == null)
            {
                if (Active == this) { CloseEditor(); }
                return;
            }
            bool visible = m_Stencil.gameObject.activeInHierarchy &&
                !WidgetManager.m_Instance.StencilsDisabled;
            if (visible != m_DisplaysVisible)
            {
                if (!m_Stencil.gameObject.activeInHierarchy) { CancelGestures(); }
                else { FinishGestures(); }
                m_DisplaysVisible = visible;
                Refresh();
            }
        }

        internal void CloseEditor()
        {
            ReleaseEditingState();
            if (m_Popup != null)
            {
                m_Popup.RequestClose(true);
                m_Popup.GetParentPanel()?.InvalidateIfActivePopup(m_Popup);
            }
        }

        private void OnDestroy() { ReleaseEditingState(); }

        private void ReleaseEditingState()
        {
            if (m_Released) { return; }
            m_Released = true;
            m_Closing = true;
            if (m_Stencil == null || !m_Stencil.gameObject.activeInHierarchy) { CancelGestures(); }
            else { FinishGestures(); }
            if (SketchMemoryScript.m_Instance != null)
            {
                SketchMemoryScript.m_Instance.CommandUndo -= OnHistoryChanged;
                SketchMemoryScript.m_Instance.CommandRedo -= OnHistoryChanged;
            }
            App.Switchboard.SelectionChanged -= OnSelectionChanged;
            App.Switchboard.ToolChanged -= OnToolChanged;
            if (m_Stencil != null)
            {
                m_Stencil.ComponentsChanged -= Refresh;
                m_Stencil.PreviewChanged -= Refresh;
                if (Active == this || Active == null || Active.m_Stencil != m_Stencil)
                {
                    m_Stencil.EditingOperands = false;
                }
            }
            DestroyComponentHandles();
            foreach (SdfOperandVisual visual in m_OperandVisuals.Values) { visual.Dispose(); }
            m_OperandVisuals.Clear();
            if (Active == this)
            {
                Active = null;
            }
        }
    }
}
