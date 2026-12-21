// SPDX-License-Identifier: Apache-2.0
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    public sealed class RigBall : UIComponent
    {
        RigLines globe, arrow;
        Vector3 previous;
        bool dragging;
        protected override void Awake()
        {
            m_DescriptionText = RigText.Get("RIGLAB_WIND_DIRECTION_DRAG");
            m_HoldFocus = true;
            base.Awake();
            globe = new RigLines(transform, "Wind globe", Color.gray);
            arrow = new RigLines(transform, "Direction arrow", Color.white);
            globe.obj.transform.localPosition = arrow.obj.transform.localPosition = new Vector3(0, 0, -.225f);
            globe.obj.transform.localScale = arrow.obj.transform.localScale = new Vector3(1, 1, .59f);
            const float radius = .34f;
            globe.Ring(Vector3.zero, Vector3.right, Vector3.up, radius, .007f);
            for (int i = 1; i < 4; i++)
            {
                var axis = Quaternion.AngleAxis(i * 45, Vector3.up) * Vector3.right;
                globe.Ring(Vector3.zero, axis, Vector3.up, radius, .0036f);
            }
            for (int i = -1; i <= 1; i++)
            {
                float y = i * .175f;
                globe.Ring(Vector3.up * y, Vector3.right, Vector3.forward, Mathf.Sqrt(radius * radius - y * y), .004f);
            }
            globe.Flush();
            arrow.Dot(Vector3.zero, .035f);
            arrow.Tube(Vector3.zero, Vector3.forward * .235f, .017f, .017f, 12);
            arrow.Tube(Vector3.forward * .223f, Vector3.forward * .357f, .064f, 0, 18);
            arrow.Tube(Vector3.forward * .223f, Vector3.forward * .222f, .064f, 0, 18);
            arrow.Flush();
        }
        public override void GainFocus()
        {
            globe.material.color = Color.white;
            SetDescriptionActive(true);
        }
        public override void LostFocus()
        {
            globe.material.color = Color.gray;
            SetDescriptionActive(false);
        }
        public override void ButtonPressed(RaycastHit hit)
        {
            previous = transform.InverseTransformPoint(hit.point);
            RigLab.Instance.BeginControlEdit(this);
            dragging = true;
            SetDescriptionActive(false);
        }
        public override void ButtonHeld(RaycastHit hit)
        {
            var p = transform.InverseTransformPoint(hit.point);
            if (dragging)
                Turn(p - previous);
            previous = p;
        }
        internal void Turn(Vector3 delta)
        {
            var lab = RigLab.Instance;
            var local = transform.InverseTransformDirection(lab.Breeze);
            var q = Quaternion.Euler(delta.y * 240, -delta.x * 240, 0);
            // Spin about the panel axes. If dragging along the projected arrow,
            // roll it through the depth axis instead of trapping it at a pole.
            lab.SetWind(transform.TransformDirection(q * local));
        }
        public override void ButtonReleased()
        {
            dragging = false;
            if (RigLab.Instance) RigLab.Instance.EndControlEdit(this);
        }
        protected override void OnDisable()
        {
            ButtonReleased();
            base.OnDisable();
        }
        public override void ResetState()
        {
            ButtonReleased();
            LostFocus();
        }
        void LateUpdate()
        {
            if (!RigLab.Instance)
                return;
            var local = transform.InverseTransformDirection(RigLab.Instance.Breeze);
            arrow.obj.transform.localRotation = Quaternion.FromToRotation(Vector3.forward, local);
            arrow.material.color = local.z > .04f ? Color.gray : Color.white;
        }
    }
}
