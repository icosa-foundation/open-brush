// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using System.Collections.Generic;
using UnityEngine;

namespace TiltBrush
{

    public class IconTextureAtlas : MonoBehaviour
    {
        [SerializeField] private Material m_BaseMaterial;
        [SerializeField] private Material m_ActiveMaterial;
        [SerializeField] private float m_ActiveMaterialBorderPercent = 0.115f;

        // Each atlas needs its own texture and border dimensions in all four button states.
        sealed class Atlas
        {
            public Material normal, active, normalNoFocus, activeNoFocus;
            public readonly Dictionary<Texture2D, Rect> rects = new();

            public void Release()
            {
                Destroy(normal);
                Destroy(active);
                Destroy(normalNoFocus);
                Destroy(activeNoFocus);
            }
        }

        Atlas m_UI, m_Brushes;

        public void Init()
        {
            if (m_UI != null) { return; }
            m_UI = LoadAtlas("AtlasCatalog");
            m_Brushes = LoadAtlas("BrushAtlasCatalog");
        }

        void OnDestroy()
        {
            m_UI?.Release();
            m_Brushes?.Release();
        }

        public Material GetAppropriateMaterial(bool activated, bool focus, Texture2D texture = null)
        {
            // Brush buttons can switch to a UI preview background and back.
            var atlas = texture != null && m_Brushes.rects.ContainsKey(texture) ? m_Brushes : m_UI;
            if (activated) { return focus ? atlas.active : atlas.activeNoFocus; }
            return focus ? atlas.normal : atlas.normalNoFocus;
        }

        Atlas LoadAtlas(string catalogPath)
        {
            var catalog = Resources.Load<IconTextureAtlasCatalog>(catalogPath);
            var atlas = new Atlas();
            var texture = catalog.Atlas;
            var dims = new Vector2(texture.width, texture.height);
            var tint = new Color(UIComponent.kUnavailableTintAmount, UIComponent.kUnavailableTintAmount,
                UIComponent.kUnavailableTintAmount);

            atlas.normal = new Material(m_BaseMaterial) { mainTexture = texture };
            atlas.normalNoFocus = new Material(atlas.normal) { color = tint };

            // These uniforms aren't serialized shader properties. A material
            // clone doesn't inherit them, so configure both active states.
            Material CreateActive()
            {
                var material = new Material(m_ActiveMaterial) { mainTexture = texture };
                material.SetVector("_Dimensions", dims);
                material.SetVector("_TextureDim", Vector2.Scale(catalog[0].m_rect.size, dims));
                material.SetFloat("_Padding", catalog.Padding);
                material.SetFloat("_BorderPercent", m_ActiveMaterialBorderPercent);
                return material;
            }
            atlas.active = CreateActive();
            atlas.activeNoFocus = CreateActive();
            atlas.activeNoFocus.color = tint;

            for (int i = 0; i < catalog.Length; ++i)
            {
                var entry = catalog[i];
                if (entry?.m_texture != null)
                {
                    atlas.rects.Add(entry.m_texture, entry.m_rect);
                }
                else
                {
                    Debug.LogWarning($"A texture is missing from {catalogPath}. Repack its atlas.");
                }
            }
            return atlas;
        }

        public bool GetTextureUVs(Texture2D texture, out Rect uvs)
        {
            uvs = default;
            return texture != null && m_UI != null &&
                (m_Brushes.rects.TryGetValue(texture, out uvs) || m_UI.rects.TryGetValue(texture, out uvs));
        }

        static public List<Vector2> ScaleUvsWithAtlasRect(Rect r, List<Vector2> inUvs)
        {
            List<Vector2> outUvs = new List<Vector2>();
            Vector2 offset = new Vector2(r.xMin, r.yMin);
            Vector2 extent = new Vector2(r.xMax - r.xMin, r.yMax - r.yMin);
            for (int i = 0; i < inUvs.Count; ++i)
            {
                Vector2 scaledUv = new Vector2();
                scaledUv.x = (inUvs[i].x * extent.x) + offset.x;
                scaledUv.y = (inUvs[i].y * extent.y) + offset.y;
                outUvs.Add(scaledUv);
            }
            return outUvs;
        }
    }

} // namespace TiltBrush
