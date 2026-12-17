using System;
using System.Collections.Generic;
using System.Linq;

namespace TiltBrush
{
    /// Command entry point for existing widget content controls.
    internal static class WidgetPropertyCommand
    {
        internal static void Set<TWidget, TValue>(TWidget driver, string property, TValue value,
            Func<TWidget, TValue> read, Action<TWidget, TValue> write) where TWidget : GrabWidget
        {
            // Media attached to an editable drawing keeps Undo across IMM and
            // canvas playback, even without symmetry peers.
            if (driver.SymmetryPeerGroup == null && !IsDrawingMedia(driver))
            {
                TValue before = read(driver);
                write(driver, value);
                if (!EqualityComparer<TValue>.Default.Equals(before, read(driver)))
                    SketchMemoryScript.m_Instance.MarkUnrecordedChange();
                return;
            }
            if (driver.SymmetryPeerGroup != null) SymmetryPeerPreview.Hide();
            var command = new Change<TWidget, TValue>(driver, property, value, read, write);
            if (command.HasChanges) SketchMemoryScript.m_Instance.PerformAndRecordCommand(command);
        }

        private static bool IsDrawingMedia(GrabWidget driver) =>
            driver is ImageWidget or SoundClipWidget or VideoWidget &&
            App.Scene?.animationUI_manager?.TryGetMediaDrawing(driver as Media2dWidget, out _) == true;

        internal interface IChange
        {
            GrabWidget Driver { get; }
        }

        private sealed class Change<TWidget, TValue> : BaseCommand, IChange where TWidget : GrabWidget
        {
            private readonly TWidget m_Driver;
            private readonly string m_Property;
            private readonly List<TWidget> m_Widgets;
            private readonly List<TValue> m_Before;
            private readonly Action<TWidget, TValue> m_Write;
            private TValue m_After;
            private double m_LastEdit = UnityEngine.Time.unscaledTimeAsDouble;
            public GrabWidget Driver => m_Driver;

            internal Change(TWidget driver, string property, TValue value,
                Func<TWidget, TValue> read, Action<TWidget, TValue> write)
            {
                m_Driver = driver;
                m_Property = property;
                m_Widgets = driver.SymmetryPeerGroup == null
                    ? new List<TWidget> { driver }
                    : driver.SymmetryPeerGroup.ActiveMembers.OfType<TWidget>().ToList();
                m_Before = m_Widgets.Select(read).ToList();
                m_Write = write;
                m_After = value;
            }

            internal bool HasChanges => m_Before.Any(before =>
                !EqualityComparer<TValue>.Default.Equals(before, m_After));

            public override bool NeedsSave => true;
            protected override void OnRedo()
            {
                foreach (var widget in m_Widgets) { m_Write(widget, m_After); }
            }
            protected override void OnUndo()
            {
                for (int i = 0; i < m_Widgets.Count; ++i) { m_Write(m_Widgets[i], m_Before[i]); }
            }
            public override bool Merge(BaseCommand other)
            {
                if (other is Change<TWidget, TValue> next && next.m_Driver == m_Driver &&
                    next.m_Property == m_Property)
                {
                    if (m_Driver is ImageWidget or SoundClipWidget or VideoWidget)
                    {
                        // Toggles are separate actions. Do not merge different sets of peers
                        // or the next gesture on a slider with the previous one.
                        if (typeof(TValue) == typeof(bool) ||
                            next.m_LastEdit - m_LastEdit >= Media2dWidget.EditSettleSeconds ||
                            !m_Widgets.SequenceEqual(next.m_Widgets)) return false;
                        m_LastEdit = next.m_LastEdit;
                    }
                    m_After = next.m_After;
                    return true;
                }
                return base.Merge(other);
            }
        }
    }
}
