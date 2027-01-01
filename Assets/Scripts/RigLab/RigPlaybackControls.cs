// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigPlaybackControls : MonoBehaviour
    {
        [SerializeField] private ActionButton m_Save;
        private RigLab m_Lab;

        private void Start() => Connect();

        private void OnEnable()
        {
            if (didStart) Connect();
        }

        private void Connect()
        {
            m_Lab = RigLab.Instance;
            if (!m_Lab) return;
            m_Lab.BoneSettingsChanged += Refresh;
            Refresh();
        }

        private void OnDisable()
        {
            if (m_Lab) m_Lab.BoneSettingsChanged -= Refresh;
        }

        private void Refresh() => m_Save.SetButtonAvailable(m_Lab.CanRetarget);

        public void SavePose() => m_Lab.RunLibraryAction(m_Lab.SaveCard);
        public void StepFrame(int direction) => m_Lab.RunLibraryAction(() => m_Lab.StepFrame(direction));
    }
}
