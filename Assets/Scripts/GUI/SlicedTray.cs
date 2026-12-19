// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using UnityEngine;

namespace TiltBrush
{
    public abstract class SlicedTray : BaseTray
    {
        [SerializeField] private Renderer m_BorderTop;
        [SerializeField] private Renderer m_BorderMiddle;
        [SerializeField] private Renderer m_BorderBottom;
        [SerializeField] private MeshFilter m_Backplate;
        private Mesh m_BackplateInstance;

        protected override void Awake()
        {
            base.Awake();
            // BaseTray tints the middle. Both caps must use that same material instance.
            m_BorderTop.sharedMaterial = m_BorderBottom.sharedMaterial = m_BorderMiddle.material;

            var size = ((BoxCollider)m_Collider).size;
            var scale = m_Backplate.transform.parent.localScale;
            m_BackplateInstance = m_Backplate.mesh;
            RoundedBackplate.Fit(m_BackplateInstance, m_Backplate.transform.localScale.x,
                size.x / scale.x, size.y / scale.y);
        }

        protected override void OnDestroy()
        {
            if (m_BackplateInstance != null) Destroy(m_BackplateInstance);
            base.OnDestroy();
        }
    }
}
