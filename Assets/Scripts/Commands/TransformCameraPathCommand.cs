using System.Linq;

namespace TiltBrush
{
    internal sealed class TransformCameraPathCommand : BaseCommand
    {
        private readonly CameraPathWidget m_Widget;
        private readonly TrTransform m_Before;
        private readonly TrTransform m_After;
        private readonly (CameraPathPositionKnot knot, float magnitude)[] m_Tangents;

        internal TransformCameraPathCommand(CameraPathWidget widget, TrTransform localPose)
        {
            m_Widget = widget;
            m_Before = TrTransform.FromLocalTransform(widget.transform);
            m_After = localPose;
            // Hermite magnitudes use scene units independently of the widget scale.
            if (m_Before.scale != m_After.scale)
            {
                m_Tangents = widget.Path.PositionKnots.Select(k => (k, k.TangentMagnitude)).ToArray();
            }
        }

        public override bool NeedsSave => true;
        protected override void OnRedo() => Apply(m_After);
        protected override void OnUndo() => Apply(m_Before);

        private void Apply(TrTransform pose)
        {
            pose.ToLocalTransform(m_Widget.transform);
            if (m_Tangents != null)
            {
                float ratio = pose.scale / m_Before.scale;
                foreach (var (knot, magnitude) in m_Tangents)
                    knot.TangentMagnitude = magnitude * ratio;
            }
            m_Widget.Path.RefreshAfterTransform();
        }
    }
}
