namespace TiltBrush
{
    // Timing arrays are immutable snapshots. Editing the clock leaves path
    // geometry, canvas ownership and the drawing's exposure unchanged.
    internal sealed class SetMotionTimingCommand : BaseCommand
    {
        private readonly CameraPath m_Path;
        private readonly (int[] Times, MotionEase[] Easing) m_Before;
        private readonly (int[] Times, MotionEase[] Easing) m_After;

        internal SetMotionTimingCommand(CameraPath path, int[] times, MotionEase[] easing)
        {
            m_Path = path;
            m_Before = (path.MotionTimes, path.MotionEasing);
            m_After = (times, easing);
        }

        public override bool NeedsSave => true;
        protected override void OnRedo() => Apply(m_After);
        protected override void OnUndo() => Apply(m_Before);

        private void Apply((int[] Times, MotionEase[] Easing) timing)
        {
            (m_Path.MotionTimes, m_Path.MotionEasing) = timing;
            App.Scene.animationUI_manager?.NotifyAnimationPathChanged(m_Path);
        }
    }
}
