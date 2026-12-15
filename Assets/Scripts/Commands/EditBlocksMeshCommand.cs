// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.export;

namespace TiltBrush
{
    internal sealed class EditBlocksMeshCommand : BaseCommand
    {
        private readonly ModelWidget m_Widget;
        private readonly PeltzerFile m_Before;
        private readonly bool m_WasSnapshot;
        private readonly PeltzerFile m_After;

        internal EditBlocksMeshCommand(ModelWidget widget, PeltzerFile after)
        {
            m_Widget = widget;
            m_Before = widget.EditableBlocksDocument;
            m_WasSnapshot = widget.BlocksSnapshotOnly;
            m_After = after;
        }

        private int m_ReplacedCost;

        internal void ReplaceSelection(List<GrabWidget> selected)
        {
            // DeleteSelection leaves ordinary widget costs counted. SetBlocksDocument
            // already accounts for the change in the destination mesh cost.
            m_ReplacedCost = selected.Sum(widget => widget.GetTiltMeterCost());
            new DeleteSelectionCommand(Array.Empty<Stroke>(), selected, this);
        }

        public override bool NeedsSave => true;
        public override bool IsAvailable => m_Widget != null;
        protected override void OnRedo() => Apply(m_After, false);
        protected override void OnUndo() => Apply(m_Before, true);

        private void Apply(PeltzerFile document, bool undo)
        {
            m_Widget.SetBlocksDocument(document, snapshotOnly: undo && m_WasSnapshot);
            if (m_ReplacedCost != 0)
                TiltMeterScript.m_Instance.AdjustMeterWithWidget(m_ReplacedCost, up: undo);
            SaveLoadScript.m_Instance?.SketchChanged();
        }
    }
}
