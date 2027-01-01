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

namespace TiltBrush.FrameAnimation
{
    // Import one pass of the source drawing table. Each hold owns one editable
    // drawing, including when the same source drawing recurs after another key.
    internal sealed class ImportPaintAnimationCommand : BaseCommand
    {
        internal sealed class PaintTrack
        {
            internal readonly string Name;
            // Defer media access until every frame table is validated. Undo and
            // Redo restore the resulting drawings without reopening the files.
            internal readonly List<(int Duration, List<Stroke> Strokes,
                System.Func<CanvasScript, GrabWidget> CreateWidget)> Holds = new();
            internal CameraPathMetadata Motion;
            // A short paint cycle may sample to one frame without being a still.
            internal bool HasSourceCycle;

            internal PaintTrack(string name) => Name = name;
            internal bool HasExposures => Holds.Exists(h => h.Strokes != null || h.CreateWidget != null);

            // A visibility gap may cross many hidden drawing or opacity keys.
            // Keep it as one gap. Authored empty drawings come through AddPaint
            // with an empty list and retain their own editable boundaries.
            internal void AddBlank(int duration)
            {
                if (Holds.Count > 0 && Holds[^1].Strokes == null && Holds[^1].CreateWidget == null)
                    Holds[^1] = (Holds[^1].Duration + duration, null, null);
                else
                    Holds.Add((duration, null, null));
            }

            internal void AddPaint(int duration, List<Stroke> strokes) => Holds.Add((duration, strokes, null));
            internal void AddWidget(int duration, System.Func<CanvasScript, GrabWidget> create) =>
                Holds.Add((duration, null, create));
        }

        private readonly AnimationUI_Manager m_Manager;
        private readonly (int Track, int Frame) m_Previous;
        private readonly BaseCommand m_Deselect;
        private List<PaintTrack> m_Tracks;
        private AnimationUI_Manager.KeyFrameOperation m_Operation;

        internal ImportPaintAnimationCommand(AnimationUI_Manager manager, List<PaintTrack> tracks)
        {
            m_Manager = manager;
            m_Tracks = tracks;
            int track = manager.GetCanvasLocation(App.Scene.ActiveCanvas).Item1;
            m_Previous = (track < 0 ? 0 : track, manager.FrameOn);
            if (SelectionManager.m_Instance.HasSelection)
                m_Deselect = SelectionManager.m_Instance.CreateEndSelectionCommand();
        }

        public override bool NeedsSave => true;

        protected override void OnRedo()
        {
            m_Deselect?.Redo();
            try
            {
                if (m_Operation == null)
                {
                    // The panel can retain the last command even on a failed import.
                    // Release source media and its decoded pixels in either case.
                    var tracks = m_Tracks;
                    m_Tracks = null;
                    m_Operation = m_Manager.ImportPaintTracks(tracks, m_Previous);
                }
                else
                {
                    m_Manager.RestoreKeyFrameOperation(m_Operation, m_Operation.Location);
                }
            }
            catch
            {
                m_Deselect?.Undo();
                throw;
            }
        }

        protected override void OnUndo()
        {
            m_Manager.RestoreKeyFrameOperation(m_Operation, m_Previous);
            m_Deselect?.Undo();
        }

        protected override void OnDispose()
        {
            m_Deselect?.Dispose();
            if (m_Operation != null)
                m_Manager.DiscardKeyFrameOperationUndoState(m_Operation, m_Operation.Applied);
        }
    }
}
