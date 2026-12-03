// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using com.google.apps.peltzer.client.model.export;

namespace TiltBrush
{
    internal sealed class ExtrudeBlocksFaceCommand : BaseCommand
    {
        private readonly ModelWidget m_Widget;
        private readonly PeltzerFile m_Before;
        private readonly PeltzerFile m_After;

        internal ExtrudeBlocksFaceCommand(ModelWidget widget, PeltzerFile after)
        {
            m_Widget = widget;
            m_Before = widget.EditableBlocksDocument;
            m_After = after;
        }

        public override bool NeedsSave => true;
        public override bool IsAvailable => m_Widget != null;
        protected override void OnRedo() => Apply(m_After);
        protected override void OnUndo() => Apply(m_Before);

        private void Apply(PeltzerFile document)
        {
            m_Widget.SetBlocksDocument(document);
            SaveLoadScript.m_Instance?.SketchChanged();
        }
    }
}
