namespace TiltBrush
{
    // Timing arrays are immutable snapshots. Editing the clock leaves path
    // geometry, canvas ownership and the drawing's exposure unchanged.
    internal sealed class SetMotionTimingCommand : BaseCommand
    {
        private readonly CameraPath m_Path;
        private readonly int[] m_Before;
        private readonly int[] m_After;

        internal SetMotionTimingCommand(CameraPath path, int[] times)
        {
            m_Path = path;
            m_Before = path.MotionTimes;
            m_After = times;
        }

        public override bool NeedsSave => true;
        protected override void OnRedo() => Apply(m_After);
        protected override void OnUndo() => Apply(m_Before);

        private void Apply(int[] times)
        {
            m_Path.MotionTimes = times;
            App.Scene.animationUI_manager?.NotifyAnimationPathChanged(m_Path);
        }
    }
}
