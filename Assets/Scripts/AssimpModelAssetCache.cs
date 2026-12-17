// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UObject = UnityEngine.Object;

namespace TiltBrush
{
    // A ScriptableObject reference is shared by Instantiate, while its serialized
    // user list survives Editor reloads. Hidden, previously activated instances
    // keep their meshes and clips until they are actually destroyed.
    internal sealed class AssimpModelAssetCache : ScriptableObject
    {
        [SerializeField] UObject[] m_Assets = Array.Empty<UObject>();
        [SerializeField] List<AssimpModelResources> m_Users = new List<AssimpModelResources>();

        internal void Initialize(IEnumerable<UObject> assets)
        {
            hideFlags = HideFlags.DontSave;
            m_Assets = assets.Where(asset => asset != null && !(asset is GameObject)).Distinct().ToArray();
        }
        internal void Register(AssimpModelResources user)
        {
            if (!m_Users.Contains(user)) m_Users.Add(user);
        }
        internal void Release(AssimpModelResources user)
        {
            if (!m_Users.Remove(user)) return;
            m_Users.RemoveAll(item => item == null);
            if (m_Users.Count != 0) return;
            var assets = m_Assets; m_Assets = Array.Empty<UObject>();
            foreach (var asset in assets) DestroyOwned(asset);
            DestroyOwned(this);
        }
        static void DestroyOwned(UObject asset)
        {
            if (asset == null) return;
            if (Application.isPlaying) Destroy(asset); else DestroyImmediate(asset);
        }
    }
}
