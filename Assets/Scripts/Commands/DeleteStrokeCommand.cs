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

using System;
using UnityEditor;
using UnityEngine;

namespace TiltBrush
{
    public class DeleteStrokeCommand : BaseCommand
    {
        public Stroke m_TargetStroke;
        private bool m_SilenceFirstAudio;
        private bool m_ErasedDeferredPaint;

        private Vector3 CommandAudioPosition
        {
            get { return GetPositionForCommand(m_TargetStroke); }
        }

        public DeleteStrokeCommand(Stroke stroke, BaseCommand parent = null)
            : base(parent)
        {
            m_TargetStroke = stroke;
            m_SilenceFirstAudio = true;
        }

        public DeleteStrokeCommand(Stroke stroke, Guid existingGuid, int timestamp, BaseCommand parent = null)
            : base(existingGuid, timestamp, parent)
        {
            m_TargetStroke = stroke;
            m_SilenceFirstAudio = true;
        }

        public override bool NeedsSave { get { return true; } }

        protected override void OnRedo()
        {
            if (!m_SilenceFirstAudio)
            {
                AudioManager.m_Instance.PlayUndoSound(CommandAudioPosition);
            }
            m_SilenceFirstAudio = false;
            // Keep the node, canvas and memory order for global Undo. No geometry
            // or meter entry exists for a stroke drawn only by IMM.
            m_ErasedDeferredPaint = m_TargetStroke.IsDeferredPaint;
            if (m_ErasedDeferredPaint) m_TargetStroke.IsDeferredPaint = false;
            else m_TargetStroke.Hide(true);
        }

        protected override void OnUndo()
        {
            if (!m_SilenceFirstAudio)
            {
                AudioManager.m_Instance.PlayRedoSound(CommandAudioPosition);
            }
            m_SilenceFirstAudio = false;
            if (m_ErasedDeferredPaint)
            {
                // Inside the native edit session Undo only changes its mask. If
                // the canvas has since opened, restore just this stroke's mesh.
                m_TargetStroke.IsDeferredPaint = true;
                if (App.Scene?.animationUI_manager?.OwnsDeferredPaint(m_TargetStroke) != true)
                    m_TargetStroke.MaterializePaint();
            }
            else m_TargetStroke.Hide(false);
        }
    }
} // namespace TiltBrush
