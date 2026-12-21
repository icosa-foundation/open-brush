// SPDX-License-Identifier: Apache-2.0

namespace TiltBrush
{
    public sealed class RigLabButton : BaseButton
    {
        protected override void Awake()
        {
            m_LocalizedDescription = new UnityEngine.Localization.LocalizedString("Strings", "RIGLAB_RIG_LAB_POSE_AND_WIND");
            m_AtlasTexture = false;
            base.Awake();
        }
        protected override void OnButtonPressed()
        {
            RigLab.Instance.OpenFromLab(transform);
        }
    }
}
