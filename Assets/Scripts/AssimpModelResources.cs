// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{
    [ExecuteAlways]
    internal sealed class AssimpModelResources : MonoBehaviour
    {
        [SerializeField] AssimpModelAssetCache m_Cache;

        internal void Initialize(IEnumerable<UnityEngine.Object> assets)
        {
            if (m_Cache != null) throw new InvalidOperationException("Assimp model resources are already initialized");
            m_Cache = ScriptableObject.CreateInstance<AssimpModelAssetCache>();
            m_Cache.Initialize(assets); m_Cache.Register(this);
        }
        void Awake() { if (m_Cache != null) m_Cache.Register(this); }
        void OnEnable() { if (m_Cache != null) m_Cache.Register(this); }
        void OnDestroy() { if (m_Cache != null) m_Cache.Release(this); }
    }
}
