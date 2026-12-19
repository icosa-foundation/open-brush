// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0
using com.google.apps.peltzer.client.model.export;
using UnityEngine;

namespace TiltBrush
{
    public sealed class MaterialSwatchButton : PaletteSwatchButton
    {
        internal static Color32 Swatch(int index)
        {
            int rgb = PeltzerMaterial.PaletteRgb(index);
            return new Color32((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb, 255);
        }

        protected override void OnButtonPressed() =>
            App.BrushColor.SetBlocksPaint(BlocksMaterialChoice.Color, color: Swatch(m_Index));
    }
}
