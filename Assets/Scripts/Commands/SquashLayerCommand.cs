// Copyright 2020 The Tilt Brush Authors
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
using System.Linq;
using UnityEngine;
namespace TiltBrush
{
    public class SquashLayerCommand : BaseCommand
    {
        private CanvasScript m_SquashedLayer;
        private bool m_WasVisible;
        private CanvasScript m_DestinationLayer;
        private Stroke[] m_OriginalStrokes;
        private GrabWidget[] m_ActiveWidgets;
        private List<ModelWidget> m_DisplacedBlocksOwners;
        private bool SquashedLayerWasActive;

        public SquashLayerCommand(int squashedLayerIndex, int destinationLayerIndex, BaseCommand parent = null) : base(parent)
        {
            m_SquashedLayer = App.Scene.GetCanvasByLayerIndex(squashedLayerIndex);
            m_DestinationLayer = App.Scene.GetCanvasByLayerIndex(destinationLayerIndex);
            Init();
        }

        public SquashLayerCommand(CanvasScript squashedLayer, CanvasScript destinationLayer, BaseCommand parent = null) : base(parent)
        {
            m_SquashedLayer = squashedLayer;
            m_DestinationLayer = destinationLayer;
            Init();
        }

        private void Init()
        {
            m_OriginalStrokes = SketchMemoryScript.m_Instance.GetMemoryList
                // The model moves its bound strokes with their bind coordinates intact.
                .Where(x => !x.SkinOwner && x.Canvas == m_SquashedLayer).ToArray();
            SquashedLayerWasActive = App.Scene.ActiveCanvas == m_SquashedLayer;
            m_WasVisible = m_SquashedLayer.gameObject.activeSelf;
            m_ActiveWidgets = m_SquashedLayer.GetComponentsInChildren<GrabWidget>(true)
                .Where(widget => widget.gameObject.activeSelf).ToArray();
            EditTriggerCommand.ClearReferences(m_SquashedLayer, this);

            // Linked groups drawn in the squashed layer go with their strokes, under a new
            // mirror in the destination layer.
            var linkedGroups = m_OriginalStrokes
                .Select(stroke => stroke.SymmetryPeerGroup)
                .Where(group => group?.Mirror != null && group.Mirror.Canvas == m_SquashedLayer)
                .Distinct()
                .ToList();
            var widgetGroups = m_ActiveWidgets.Select(w => w.SymmetryPeerGroup).Where(g => g != null).Distinct();
            if (linkedGroups.Count > 0 || widgetGroups.Any())
            {
                new MoveSymmetryGroupsToLayerCommand(
                    linkedGroups, m_DestinationLayer, this, moveStrokes: false, widgetGroups: widgetGroups);
            }
        }

        public override bool NeedsSave { get { return true; } }

        protected override void OnRedo()
        {
            foreach (var stroke in m_OriginalStrokes)
            {
                stroke.SetParentKeepWorldPosition(m_DestinationLayer);
            }

            m_DisplacedBlocksOwners = ModelWidget.PrepareBlocksLayerMove(m_ActiveWidgets, m_DestinationLayer);
            foreach (var widget in m_ActiveWidgets)
            {
                widget.transform.SetParent(m_DestinationLayer.transform, true);
            }

            App.Scene.ActiveCanvas = m_DestinationLayer;
            App.Scene.MarkLayerAsDeleted(m_SquashedLayer);
            if (SquashedLayerWasActive) App.Scene.ActiveCanvas = m_DestinationLayer;
        }

        protected override void OnUndo()
        {
            m_SquashedLayer.gameObject.SetActive(m_WasVisible);
            App.Scene.MarkLayerAsNotDeleted(m_SquashedLayer);
            if (SquashedLayerWasActive) App.Scene.ActiveCanvas = m_SquashedLayer;
            foreach (var stroke in m_OriginalStrokes)
            {
                stroke.SetParentKeepWorldPosition(m_SquashedLayer);
            }

            foreach (var widget in m_ActiveWidgets)
            {
                widget.transform.SetParent(m_SquashedLayer.transform, true);
            }
            ModelWidget.RestoreBlocksLayerOwners(m_DisplacedBlocksOwners);

        }
    }

} // namespace TiltBrush
