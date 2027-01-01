// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    // Retained on widget and snap-ghost instances when the imported hierarchy is cloned.
    internal sealed class BlocksMeshPart : MonoBehaviour
    {
        public int DocumentIndex;
        public Mesh OriginalMesh;
        public int[] MaterialSlots;
    }
}
