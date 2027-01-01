// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

namespace TiltBrush
{
    public sealed class MaterialSwatchButton : PaletteSwatchButton
    {
        protected override void OnButtonPressed() =>
            GetComponentInParent<MaterialsTray>().ChooseSwatch(m_Index);
    }
}
