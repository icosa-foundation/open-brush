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

namespace TiltBrush
{
    public static partial class ApiMethods
    {
        [ApiEndpoint("load.quill", "Load Quill or IMM. For editable paint, motion, flat pictures and sound cues, stop playback, set loadAnimations to true and omit chapterIndex. Optional sampleAtSketchRate preserves cycle timing by skipping or repeating source frames. Models, non-flat pictures and unsupported channels are skipped. Leave optional arguments empty to use defaults, e.g. load.quill=path,0,true,,,true.",
            UseDefaultsForEmptyArguments = true)]
        public static void LoadQuill(string path, int maxStrokes = 0, bool loadAnimations = false,
            string layerName = null, int chapterIndex = -1, bool sampleAtSketchRate = false)
        {
            // Avoid decoding a whole project if the timeline cannot accept an edit.
            if (loadAnimations)
            {
                if (GetAnimationTimeline() != null)
                    Quill.LoadAnimation(path, maxStrokes, layerName, chapterIndex, sampleAtSketchRate);
                return;
            }
            Quill.Load(path, maxStrokes, layerName: layerName, flattenHierarchy: true, chapterIndex: chapterIndex);
        }
    }
}
