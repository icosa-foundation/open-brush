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
using TiltBrush.FrameAnimation;
using UnityEngine;
namespace TiltBrush
{
    public class SquashLayerCommand : BaseCommand
    {
        private CanvasScript m_SquashedLayer;
        private CanvasScript m_DestinationLayer;
        private Stroke[] m_OriginalStrokes;
        private GrabWidget[] m_ActiveWidgets;
        private bool SquashedLayerWasActive;
        private AnimationUI_Manager.KeyFrameOperation m_AnimationOperation;
        private bool m_AnimationApplied;
        private bool m_UsesAnimation;
        private BaseCommand m_DeselectCommand;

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
            m_UsesAnimation = App.Scene.animationUI_manager != null &&
                App.Scene.animationUI_manager.GetTimelineLength() > 0;
            if (m_UsesAnimation)
            {
                if (SelectionManager.m_Instance.HasSelection)
                    m_DeselectCommand = SelectionManager.m_Instance.CreateEndSelectionCommand();
                // SquashAnimationTrack copies drawings and their links. The source groups
                // remain on the original drawings for Undo.
                return;
            }
            m_OriginalStrokes = SketchMemoryScript.m_Instance.GetMemoryList
                .Where(x => x.Canvas == m_SquashedLayer).ToArray();
            SquashedLayerWasActive = App.Scene.ActiveCanvas == m_SquashedLayer;
            m_ActiveWidgets = m_SquashedLayer.GetComponentsInChildren<GrabWidget>();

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

        protected override void OnDispose()
        {
            m_DeselectCommand?.Dispose();
            if (m_AnimationOperation != null)
                App.Scene.animationUI_manager.DiscardKeyFrameOperationUndoState(m_AnimationOperation, m_AnimationApplied);
        }

        // PerformAndRecordCommand clears Redo after execution, even if the
        // operation was refused. Reject unsupported pairs before that point.
        public override bool IsAvailable => !m_UsesAnimation ||
            App.Scene.animationUI_manager.TryGetSquashTracks(m_SquashedLayer, m_DestinationLayer, out _, out _);

        public override bool NeedsSave { get { return true; } }

        protected override void OnRedo()
        {
            if (m_UsesAnimation)
            {
                if (m_AnimationOperation == null)
                {
                    m_AnimationOperation = App.Scene.animationUI_manager.SquashAnimationTrack(
                        m_SquashedLayer, m_DestinationLayer, () => m_DeselectCommand?.Redo());
                }
                else
                {
                    m_DeselectCommand?.Redo();
                    App.Scene.animationUI_manager.RestoreKeyFrameOperation(m_AnimationOperation, m_AnimationOperation.Location);
                }
                m_AnimationApplied = m_AnimationOperation?.Succeeded == true;
                if (m_AnimationApplied) App.Scene.MarkLayerAsDeleted(m_SquashedLayer);
                return;
            }
            foreach (var stroke in m_OriginalStrokes)
            {
                stroke.SetParentKeepWorldPosition(m_DestinationLayer);
            }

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
            if (m_UsesAnimation)
            {
                if (!m_AnimationApplied) return;
                App.Scene.animationUI_manager.RestoreKeyFrameOperation(m_AnimationOperation, m_AnimationOperation.Location);
                App.Scene.MarkLayerAsNotDeleted(m_SquashedLayer);
                m_DeselectCommand?.Undo();
                m_AnimationApplied = false;
                return;
            }
            m_SquashedLayer.gameObject.SetActive(true);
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

        }
    }

} // namespace TiltBrush
