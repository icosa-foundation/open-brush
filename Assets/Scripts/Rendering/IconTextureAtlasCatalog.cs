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
using System.Linq;
using System.Text;
using UnityEngine;
#if UNITY_EDITOR
using UnityEditor;
#endif

namespace TiltBrush
{
    /// Stores the details of a texture atlas so that it can be generated offline.
    [CreateAssetMenu(fileName = "AtlasCatalog", menuName = "Atlas Catalog", order = 1)]
    public class IconTextureAtlasCatalog : ScriptableObject
    {

        [System.Serializable]
        public class TextureEntry
        {
            public Texture2D m_texture;
            public Rect m_rect;
        }

        [SerializeField] private TiltBrushManifest[] m_brushManifests;
        [SerializeField] private Texture2D m_Atlas;
#pragma warning disable 414
        [SerializeField] private Vector2Int m_AtlasSize = new Vector2Int(2048, 2048);
        [SerializeField] private int m_IconSize = 96;
        [Tooltip("Set <= 0 to disable.")]
        [SerializeField] private int m_VerifyTextureSize = 128;
#pragma warning restore 414
        [SerializeField] private string[] m_paths;
        [SerializeField] private TextureEntry[] m_entries;
        [SerializeField] private int m_padding = 8;

        public Texture2D Atlas { get { return m_Atlas; } }
        public int Padding { get { return m_padding; } }
        public int Length { get { return m_entries.Length; } }

        public TextureEntry this[int key]
        {
            get { return m_entries[key]; }
        }

#if UNITY_EDITOR
        static IEnumerable<T> IterAssets<T>(string query = null, string[] folders = null)
            where T : UnityEngine.Object
        {
            if (query == null)
            {
                query = "t:" + typeof(T).Name;
            }
            string[] guids;
            if (folders != null && folders.Length == 0) { return Enumerable.Empty<T>(); }
            if (folders == null)
            {
                guids = AssetDatabase.FindAssets(query);
            }
            else
            {
                guids = AssetDatabase.FindAssets(query, folders);
            }

            return guids.Select(g => AssetDatabase.LoadAssetAtPath<T>(AssetDatabase.GUIDToAssetPath(g)));
        }

        static IEnumerable<Texture2D> IterTextures(TiltBrushManifest[] manifests)
        {
            foreach (var manifest in manifests)
            {
                foreach (var brush in manifest.Brushes.Concat(manifest.CompatibilityBrushes))
                {
                    var tex = brush.m_ButtonTexture;
                    if (tex == null) { continue; }
                    yield return brush.m_ButtonTexture;
                }
            }
        }

        static bool TextureIsReadable(Texture2D texture)
        {
            if (texture == null) { return false; }
            try
            {
                texture.GetPixel(0, 0);
                return true;
            }
            catch (UnityException)
            {
                return false;
            }
        }

        // TODO: maybe call this from BuildTiltBrush?
        [MenuItem("Open Brush/Pack all atlases")]
        public static void PackAll()
        {
            foreach (var catalog in IterAssets<IconTextureAtlasCatalog>())
            {
                catalog.Pack();
            }
        }

        [ContextMenu("RePack")]
        void Pack()
        {
            try
            {
                Progress("Reading Textures", 0.5f);

                Texture2D[] textures = new Texture2D[0];
                foreach (var group in IterAssets<Texture2D>(folders: m_paths ?? System.Array.Empty<string>())
                    .Concat(IterTextures(m_brushManifests))
                    .Distinct()
                    .GroupBy(TextureIsReadable))
                {
                    if (group.Key)
                    {
                        textures = group.OrderBy(AssetDatabase.GetAssetPath, System.StringComparer.Ordinal).ToArray();
                    }
                    else
                    {
                        var unreadableTextures = group
                            .Select(AssetDatabase.GetAssetPath)
                            .OrderBy(x => x).ToArray();
                        Debug.LogWarningFormat(
                            this,
                            "{0} texture(s) are not CPU-readable and cannot be atlased:\n{1}",
                            unreadableTextures.Length, string.Join("\n", unreadableTextures));
                    }
                }

                string thisPath = AssetDatabase.GetAssetPath(this);
                string atlasPath = thisPath.Substring(
                    0, thisPath.Length - System.IO.Path.GetExtension(thisPath).Length) + ".png";
                if (m_Atlas != null)
                {
                    atlasPath = AssetDatabase.GetAssetPath(m_Atlas);
                }

                if (m_VerifyTextureSize > 0)
                {
                    StringBuilder missizedTextures = new StringBuilder();
                    for (int i = 0; i < textures.Length; ++i)
                    {
                        if (textures[i].width != m_VerifyTextureSize ||
                            textures[i].height != m_VerifyTextureSize)
                        {
                            missizedTextures.AppendLine(textures[i].name);
                        }
                    }
                    if (missizedTextures.Length != 0)
                    {
                        Debug.LogWarningFormat("The following textures are incorrectly sized:\n{0}",
                            missizedTextures);
                    }
                }

                Progress($"Packing {textures.Length} textures", 0.75f);
                // The active-button shader uses the same stride for every icon.
                // PackTextures can silently change that stride when a sheet fills up.
                int stride = m_IconSize + m_padding;
                int width = m_AtlasSize.x, height = m_AtlasSize.y;
                int columns = (width + m_padding) / stride;
                int rows = (height + m_padding) / stride;
                if (textures.Length == 0 || textures.Length > columns * rows)
                {
                    Debug.LogError($"[IconAtlas] {name} has {textures.Length} icons for {columns * rows} slots. " +
                        "Leaving the existing atlas unchanged.", this);
                    return;
                }

                var entries = new TextureEntry[textures.Length];
                var atlas = new Texture2D(width, height, TextureFormat.RGBA32, false);
                try
                {
                    var pixels = new Color32[width * height];
                    for (int i = 0; i < textures.Length; ++i)
                    {
                        int left = (i % columns) * stride, bottom = (i / columns) * stride;
                        CopyIcon(textures[i], pixels, left, bottom);
                        entries[i] = new TextureEntry
                        {
                            m_texture = textures[i],
                            m_rect = new Rect((float)left / width, (float)bottom / height,
                                (float)m_IconSize / width, (float)m_IconSize / height)
                        };
                    }
                    atlas.SetPixels32(pixels);
                    Progress("Saving Atlas", 0.85f);
                    System.IO.File.WriteAllBytes(atlasPath, atlas.EncodeToPNG());
                }
                finally
                {
                    DestroyImmediate(atlas);
                }

                AssetDatabase.ImportAsset(atlasPath);
                m_Atlas = AssetDatabase.LoadAssetAtPath<Texture2D>(atlasPath);
                m_entries = entries;
                EditorUtility.SetDirty(this);
                AssetDatabase.SaveAssetIfDirty(this);
                Debug.Log($"[IconAtlas] {name}: {entries.Length}/{columns * rows} slots, {width}x{height}, {m_IconSize}px icons.", this);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }
        }

        void CopyIcon(Texture2D source, Color32[] pixels, int left, int bottom)
        {
            // Extend edge pixels halfway into the gap for bilinear and mip filtering.
            int pad = m_padding / 2;
            int right = Mathf.Min(left + m_IconSize + pad, m_AtlasSize.x);
            int top = Mathf.Min(bottom + m_IconSize + pad, m_AtlasSize.y);
            for (int y = Mathf.Max(0, bottom - pad); y < top; ++y)
            {
                float v = (Mathf.Clamp(y - bottom, 0, m_IconSize - 1) + .5f) / m_IconSize;
                for (int x = Mathf.Max(0, left - pad); x < right; ++x)
                {
                    float u = (Mathf.Clamp(x - left, 0, m_IconSize - 1) + .5f) / m_IconSize;
                    pixels[y * m_AtlasSize.x + x] = source.GetPixelBilinear(u, v);
                }
            }
        }

        private void Progress(string action, float p)
        {
            EditorUtility.DisplayProgressBar("Icon Texture Atlas Catalog", action, p);
        }
#endif
    }
} // namespace TiltBrush
