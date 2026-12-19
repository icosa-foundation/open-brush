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

using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    public class LoadQuillCommand : BaseCommand
    {
        private readonly bool m_TimelineImport;
        private List<Stroke> m_Strokes;
        private List<CanvasScript> m_Layers;
        private List<GrabWidget> m_Widgets;
        private bool m_Active;

        public override bool NeedsSave => true;

        public LoadQuillCommand(List<Stroke> strokes, List<CanvasScript> layers, List<GrabWidget> widgets, BaseCommand parent = null)
            : base(parent)
        {
            m_Strokes = strokes;
            m_Layers = layers;
            m_Widgets = widgets;
            m_TimelineImport = RegisterImportedDrawings();
            m_Active = true;
        }

        protected override void OnRedo()
        {
            if (m_Active)
            {
                return;
            }

            foreach (var layer in m_Layers)
            {
                layer.gameObject.SetActive(true);
                App.Scene.MarkLayerAsNotDeleted(layer);
            }
            if (m_Widgets != null)
            {
                foreach (var widget in m_Widgets)
                {
                    if (widget == null) continue;
                    widget.gameObject.SetActive(true);
                    widget.RestoreFromToss();
                    TiltMeterScript.m_Instance.AdjustMeterWithWidget(
                        widget.GetTiltMeterCost(), up: true);
                }
            }
            foreach (var stroke in m_Strokes)
            {
                if (stroke.m_Type == Stroke.Type.NotCreated) continue;
                stroke.Hide(false);
                TiltMeterScript.m_Instance.AdjustMeter(stroke, up: true);
            }
            m_Active = true;
        }

        protected override void OnUndo()
        {
            if (!m_Active)
            {
                return;
            }

            foreach (var stroke in m_Strokes)
            {
                if (stroke.m_Type == Stroke.Type.NotCreated) continue;
                TiltMeterScript.m_Instance.AdjustMeter(stroke, up: false);
                stroke.Hide(true);
            }
            if (m_Widgets != null)
            {
                foreach (var widget in m_Widgets)
                {
                    if (widget == null) continue;
                    TiltMeterScript.m_Instance.AdjustMeterWithWidget(
                        widget.GetTiltMeterCost(), up: false);
                    widget.Hide();
                }
            }
            foreach (var layer in m_Layers)
            {
                layer.gameObject.SetActive(false);
                App.Scene.MarkLayerAsDeleted(layer);
            }
            m_Active = false;
        }

        // Both ordinary imports and native current-frame conversion render
        // directly into new layers, bypassing individual brush/widget commands.
        // Register the result here, independently of the source widget's lifetime.
        private bool RegisterImportedDrawings()
        {
            var manager = App.Scene.animationUI_manager;
            if (manager == null || manager.GetTimelineLength() == 0 || m_Layers.Count == 0)
                return false;

            if (m_Widgets != null)
            {
                foreach (var widget in m_Widgets) manager.NotifyWidgetAdded(widget);
            }
            foreach (var layer in m_Layers) AttachDrawingForEdit(layer);
            return true;
        }

        protected override void OnDispose()
        {
            // After Undo the timeline still owns the deleted track slots. The
            // base command releases the detached canvases and their contents.
            if (m_TimelineImport) return;
            if (m_Strokes != null)
            {
                foreach (var stroke in m_Strokes)
                {
                    SketchMemoryScript.m_Instance.RemoveMemoryObject(stroke);
                    stroke.DestroyStroke();
                }
            }
            if (m_Layers != null)
            {
                // Clear all deleted-layer indices before removing any layers. DestroyLayer removes
                // entries from the layer list, which changes the indices of the remaining layers.
                foreach (var layer in m_Layers)
                {
                    if (App.Scene.IsLayerDeleted(layer))
                    {
                        App.Scene.MarkLayerAsNotDeleted(layer);
                    }
                }
                foreach (var layer in m_Layers)
                {
                    App.Scene.DestroyLayer(layer);
                }
            }
            if (m_Widgets != null)
            {
                foreach (var widget in m_Widgets)
                {
                    if (widget == null) continue;
                    WidgetManager.m_Instance.UnregisterGrabWidget(widget.gameObject);
                    Object.Destroy(widget.gameObject);
                }
            }
        }
    }
}
