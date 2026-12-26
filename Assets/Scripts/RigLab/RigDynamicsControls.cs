// SPDX-License-Identifier: Apache-2.0
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigDynamicsControls : MonoBehaviour
    {
        [SerializeField] private ActionToggleButton m_Wind;
        [SerializeField] private ActionToggleButton m_Collision;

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

        private void Refresh()
        {
            m_Wind.ToggleState = m_Lab.WindEnabled;
            m_Collision.ToggleState = m_Lab.CollisionEnabled;
        }

        public void SetWindEnabled() => m_Lab.SetWindEnabled(m_Wind.ToggleState);
        public void SetCollisionEnabled() => m_Lab.SetCollisionEnabled(m_Collision.ToggleState);
    }
}
