// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class PoseTool : BaseTool
    {
        public override void EnableTool(bool enable)
        {
            base.EnableTool(enable);
            if (RigLab.Instance) RigLab.Instance.SetPosing(enable);
        }

        public override bool InputBlocked() => RigLab.Posing && RigLab.Instance.GestureActive;
        public override bool AllowWorldTransformation() => false;
        public override bool CanGrabWidget(GrabWidget widget, InputManager.ControllerName hand) =>
            hand == InputManager.ControllerName.Wand && widget is PanelWidget && !InputBlocked();

        public override void HideTool(bool hide)
        {
            base.HideTool(hide);
            if (hide && RigLab.Posing) RigLab.Instance.SuspendGesture();
        }

        public override void UpdateTool()
        {
            base.UpdateTool();
            if (RigLab.Posing && !ToolHidden() && !IsEatingInput) RigLab.Instance.UpdateSweep();
        }

        public override float GetSize01() => RigLab.Instance ? RigLab.Instance.OrbSize : 0;
        public override void UpdateSize(float amount) => RigLab.Instance.AdjustOrb(amount);
    }
}
