using System;
using System.Collections.Generic;
using System.Linq;

namespace TiltBrush
{
    // Only keep selection references while the confirmation panel is open.
    internal sealed class RamDuplicateRequest
    {
        readonly HashSet<Stroke> m_Strokes;
        readonly HashSet<GrabWidget> m_Widgets;
        readonly CanvasScript m_Canvas;
        readonly TrTransform m_Transform;
        readonly PointerManager.SymmetryMode m_Mode;
        readonly int m_Copies;
        readonly bool m_Stamp;
        readonly bool m_ToLayer;
        readonly MemorySeverity m_Severity;
        readonly bool m_HadFreshSample;

        RamDuplicateRequest(int copies, bool stamp, bool toLayer)
        {
            var selection = SelectionManager.m_Instance;
            m_Strokes = new HashSet<Stroke>(selection.SelectedStrokes);
            m_Widgets = new HashSet<GrabWidget>(selection.SelectedWidgets);
            m_Canvas = App.ActiveCanvas;
            m_Transform = selection.SelectionTransform;
            m_Mode = PointerManager.m_Instance.CurrentSymmetryMode;
            m_Copies = copies;
            m_Stamp = stamp;
            m_ToLayer = toLayer;
            m_Severity = App.Instance.RamWarnings.Severity;
            m_HadFreshSample = HasFreshSample(App.Instance.RamMonitor.Latest?.Sample);
        }

        static bool HasFreshSample(MemorySample sample) =>
            sample != null && MemorySample.Now - sample.Time <= RamWarningState.FreshSeconds;

        static int CopyCount()
        {
            // Match DuplicateSelectionCommand, including lattice copies. Avoid advancing scripts.
            var pointers = PointerManager.m_Instance;
            if (pointers.CurrentSymmetryMode == PointerManager.SymmetryMode.ScriptedSymmetryMode)
            {
                return pointers.GetScriptedTransforms(update: false).Count;
            }
            return pointers.GetSymmetriesForCurrentMode().Count;
        }

        static long StrokeBytes(Stroke stroke, ref long vertices)
        {
            // Control points contain nine 32-bit fields plus a separate drop mask.
            long retained = (stroke.m_ControlPoints?.LongLength ?? 0) * 37;
            var subset = stroke.m_BatchSubset;
            if (subset?.m_ParentBatch?.Geometry == null) { return retained; }
            var layout = subset.m_ParentBatch.Geometry.Layout;
            long stride = 12 + (layout.bUseNormals ? 12 : 0) + (layout.bUseColors ? 4 : 0) +
                (layout.bUseTangents ? 16 : 0) + (layout.bUseVertexIds ? 4 : 0) +
                4 * (layout.texcoord0.size + layout.texcoord1.size + layout.texcoord2.size);
            vertices += subset.m_VertLength;
            long geometry = stride * subset.m_VertLength + 4L * subset.m_nTriIndex;
            // Provisional allowance for the geometry pool, Unity mesh and transient upload.
            return retained + 3 * geometry;
        }

        static bool Risky(int copies)
        {
            var app = App.Instance;
            var selection = SelectionManager.m_Instance;
            var sample = app.RamMonitor.Latest?.Sample;
            bool fresh = HasFreshSample(sample);
            if (!fresh) { app.RamMonitor.Request(MemoryOperation.Duplicate); }
            if (app.RamWarnings.Active || SketchMemoryScript.m_Instance.MemoryExceeded) { return true; }

            long bytes = 0, vertices = 0;
            foreach (var stroke in selection.SelectedStrokes) { bytes += StrokeBytes(stroke, ref vertices); }
            foreach (var peer in SymmetryPeerEditing.PeersOutside(selection.SelectedStrokes))
            {
                bytes += StrokeBytes(peer, ref vertices);
            }
            foreach (var widget in selection.SelectedWidgets)
            {
                // Image textures and shared model meshes stay resident. Budget an instance
                // allowance, not another copy of the source asset. Calibrate on players.
                long instances = copies == 0 ? widget.SymmetryPeerGroup?.ActiveMembers.Count() ?? 1 : 1;
                bytes += 16384L * instances;
                if (widget is ModelWidget model) { vertices += model.GetNumVertsInModel() * instances; }
            }
            long growth = bytes * Math.Max(1, copies);
            if (app.RamLoggingActive)
            {
                UnityEngine.Debug.Log($"[OBRamWarning] t={MemorySample.Now:F3} event=DuplicateEstimate " +
                    $"copies={Math.Max(1, copies)} estimatedMiB={growth / 1048576.0:F2} fresh={fresh}");
            }
            if (fresh && RamWarningState.WouldExceed(sample, growth, app.RamWarnings.ReserveBytes))
            {
                return true;
            }
            if (fresh && sample.BudgetFraction.HasValue && !app.CheckVertexLimit) { return false; }
            return SketchMemoryScript.m_Instance.WillVertCountPutUsOverTheMemoryLimit(
                vertices * Math.Max(1, copies));
        }

        public static void TryDuplicate(bool stamp, bool toLayer = false)
        {
            var app = App.Instance;
            var panels = PanelManager.m_Instance;
            if (app.PendingDuplicate != null || panels.MemoryWarningActive() ||
                !app.CanDuplicateNow) { return; }
            int copies = CopyCount();
            if (!Risky(copies))
            {
                Execute(stamp, toLayer);
                return;
            }
            app.SetPendingDuplicate(new RamDuplicateRequest(copies, stamp, toLayer));
            panels.ToggleMemoryWarningMode();
        }

        public void Continue()
        {
            var selection = SelectionManager.m_Instance;
            if (!App.Instance.CanDuplicateNow || m_Canvas != App.ActiveCanvas ||
                m_Mode != PointerManager.m_Instance.CurrentSymmetryMode || m_Copies != CopyCount() ||
                m_Transform != selection.SelectionTransform || !m_Strokes.SetEquals(selection.SelectedStrokes) ||
                !m_Widgets.SetEquals(selection.SelectedWidgets)) { return; }
            if (App.Instance.RamWarnings.Severity > m_Severity ||
                m_HadFreshSample && !HasFreshSample(App.Instance.RamMonitor.Latest?.Sample))
            {
                TryDuplicate(m_Stamp, m_ToLayer);
                return;
            }
            Execute(m_Stamp, m_ToLayer);
        }

        static void Execute(bool stamp, bool toLayer)
        {
            if (toLayer)
            {
                SketchMemoryScript.m_Instance.PerformAndRecordCommand(
                    new DuplicateSelectionCommand(SelectionManager.m_Instance.SelectionTransform));
            }
            else { ClipboardManager.Instance.DuplicateSelection(stamp); }
        }
    }
}
