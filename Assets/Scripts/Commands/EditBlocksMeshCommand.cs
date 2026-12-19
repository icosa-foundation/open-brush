// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.export;

namespace TiltBrush
{
    // One instance per trigger press. Only adjacent edits from that press merge.
    internal sealed class BlocksSurfaceStroke
    {
        internal static void Record(BaseCommand edit, BlocksSurfaceStroke stroke)
        {
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                stroke == null ? edit : new StrokeCommand(stroke, edit));
        }

        private sealed class StrokeCommand : BaseCommand
        {
            private readonly BlocksSurfaceStroke m_Stroke;

            internal StrokeCommand(BlocksSurfaceStroke stroke, BaseCommand edit)
            {
                m_Stroke = stroke;
                Append(edit);
            }

            private void Append(BaseCommand edit)
            {
                edit.SetParent(this);
                m_Children.Add(edit);
            }

            public override bool IsAvailable => m_Children.All(edit => edit.IsAvailable);

            public override bool Merge(BaseCommand other)
            {
                if (base.Merge(other)) return true;
                if (other is not StrokeCommand next || next.m_Stroke != m_Stroke) return false;
                // SketchMemory runs the incoming delta after merging. Keep its
                // children intact so the live edit is applied exactly once.
                foreach (var edit in next.m_Children)
                {
                    if (m_Children.Last() is EditBlocksMeshCommand previous &&
                        edit is EditBlocksMeshCommand revision && previous.TryExtend(revision)) continue;
                    Append(edit);
                }
                return true;
            }
        }
    }

    internal sealed class EditBlocksMeshCommand : BaseCommand
    {
        private readonly ModelWidget m_Widget;
        private readonly PeltzerFile m_Before;
        private readonly bool m_WasSnapshot;
        private PeltzerFile m_After;

        internal EditBlocksMeshCommand(ModelWidget widget, PeltzerFile after)
        {
            m_Widget = widget;
            m_Before = widget.EditableBlocksDocument;
            m_WasSnapshot = widget.BlocksSnapshotOnly;
            m_After = after;
        }

        // A sweep can touch hundreds of faces. Keep the original and final revisions
        // only, without folding away adoption, hide or selection command children.
        internal bool TryExtend(EditBlocksMeshCommand next)
        {
            if (next.m_Widget != m_Widget || next.m_Before != m_After || next.HasChildren || HasChildren)
                return false;
            m_After = next.m_After;
            return true;
        }

        public override bool NeedsSave => true;
        public override bool IsAvailable => m_Widget != null;
        protected override void OnRedo() => m_Widget.SetBlocksDocument(m_After);
        protected override void OnUndo() => m_Widget.SetBlocksDocument(m_Before, snapshotOnly: m_WasSnapshot);
    }
}
