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

using System.Linq;
using UnityEngine;
namespace TiltBrush
{
    public class DeleteLayerCommand : BaseCommand
    {
        private readonly CanvasScript m_Layer;

        public DeleteLayerCommand(int layerIndex, BaseCommand parent = null) : base(parent)
        {
            if (layerIndex > 0) m_Layer = App.Scene.GetCanvasFromLayerNum(layerIndex);
        }

        public DeleteLayerCommand(CanvasScript layer, BaseCommand parent = null) : base(parent)
        {
            m_Layer = layer;
        }

        // A saved Lua layer can refer to an offscreen drawing on the main track.
        // Reject the entire track before touching visibility or clearing Redo.
        public override bool IsAvailable => m_Layer != null && m_Layer != App.Scene.MainCanvas &&
            App.Scene.GetIndexOfCanvas(m_Layer) > 0 && !App.Scene.IsLayerDeleted(m_Layer);

        public override bool NeedsSave { get { return true; } }

        protected override void OnRedo()
        {
            if (IsAvailable)
            {
                App.Scene.SetCanvasVisibility(m_Layer, false);
                App.Scene.MarkLayerAsDeleted(m_Layer);
                if (App.Scene.ActiveCanvas == m_Layer)
                {
                    // If we've deleted the active canvas the switch to main
                    App.Scene.ActiveCanvas = App.Scene.CurrentMainCanvas;
                }
            }
        }

        protected override void OnUndo()
        {
            if (App.Scene.IsLayerDeleted(m_Layer))
            {
                // The timeline restores the drawing at the playhead. Activating the
                // original canvas first can briefly restart an offscreen sound.
                if (App.Scene.animationUI_manager == null || App.Scene.animationUI_manager.GetTimelineLength() == 0)
                    m_Layer.gameObject.SetActive(true);
                App.Scene.MarkLayerAsNotDeleted(m_Layer);
            }
        }
    }

} // namespace TiltBrush
