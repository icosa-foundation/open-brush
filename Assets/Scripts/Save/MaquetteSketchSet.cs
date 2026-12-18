// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using TiltBrush.DocumentImport;
using UnityEngine;

namespace TiltBrush
{
    // Read-only sources. Neither opening nor merging adopts the project as a save target.
    internal sealed class MaquetteSketchSet : SketchSet
    {
        private List<SceneFileInfo> m_Projects = new();
        private readonly Dictionary<int, Texture2D> m_Icons = new();
        private readonly Queue<int> m_PendingIcons = new();
        private Task<List<string>> m_Refresh;

        public SketchSetType Type => SketchSetType.Maquette;
        public int NumSketches => m_Projects.Count;
        public bool IsReadyForAccess => true;
        public bool IsActivelyRefreshingSketches => m_Refresh != null;
        public bool RequestedIconsAreLoaded => m_PendingIcons.Count == 0;
        public event Action OnChanged;
        public event Action OnSketchRefreshingChanged;

        public void Init() { }
        public void RequestRefresh()
        {
            if (m_Refresh != null) return;
            string models = App.ModelLibraryPath();
            string sketches = App.UserSketchPath();
            m_Refresh = Task.Run(() => MaquetteProjectLibrary.Projects(models, sketches));
            OnSketchRefreshingChanged?.Invoke();
        }

        public void Update()
        {
            if (m_Refresh != null && m_Refresh.IsCompleted)
            {
                var refresh = m_Refresh;
                m_Refresh = null;
                if (refresh.IsFaulted)
                    Debug.LogWarning($"[MaquetteLibrary] {refresh.Exception.GetBaseException().Message}");
                else
                {
                    RequestOnlyLoadedMetadata(new List<int>());
                    m_Projects = refresh.Result.ConvertAll<SceneFileInfo>(path => new DiskSceneFileInfo(path, readOnly: true));
                    OnChanged?.Invoke();
                }
                OnSketchRefreshingChanged?.Invoke();
            }
            if (m_PendingIcons.Count > 0)
            {
                int index = m_PendingIcons.Dequeue();
                m_Icons[index] = ReadThumbnail(m_Projects[index].FullPath);
            }
        }

        public bool IsSketchIndexValid(int index) => (uint)index < m_Projects.Count;
        public SceneFileInfo GetSketchSceneFileInfo(int index) => IsSketchIndexValid(index)
            ? m_Projects[index] : null;
        public string GetSketchName(int index) => GetSketchSceneFileInfo(index)?.HumanName;

        public void RequestOnlyLoadedMetadata(List<int> requests)
        {
            m_PendingIcons.Clear();
            foreach (var index in m_Icons.Keys.Except(requests).ToArray())
            {
                if (m_Icons[index] != null) UnityEngine.Object.Destroy(m_Icons[index]);
                m_Icons.Remove(index);
            }
            foreach (int index in requests)
                if (IsSketchIndexValid(index) && !m_Icons.ContainsKey(index)) m_PendingIcons.Enqueue(index);
        }

        public bool GetSketchIcon(int index, out Texture2D icon, out string[] authors, out string description)
        {
            authors = null;
            description = null;
            return m_Icons.TryGetValue(index, out icon);
        }

        public void PrecacheSketchModels(int index) { }
        public void DeleteSketch(int index) { }
        public void RenameSketch(int index, string name) { }
        public void NotifySketchCreated(string path) { }
        public void NotifySketchChanged(string path) { }

        private static Texture2D ReadThumbnail(string path)
        {
            const string preview = "Thumbnails/.maq_folder.png";
            Texture2D texture = null;
            try
            {
                using var project = new NativeProjectSource(path);
                if (!project.Contains(preview)) return null;
                using var stream = project.OpenRead(preview);
                // Bound both file size and decoded dimensions before loading a project image.
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int read;
                while ((read = stream.Read(chunk, 0, chunk.Length)) > 0)
                {
                    if (buffer.Length + read > 4 * 1024 * 1024) return null;
                    buffer.Write(chunk, 0, read);
                }
                var data = buffer.ToArray();
                if (data.Length < 24 || data[0] != 137 || data[1] != 80 || data[2] != 78 || data[3] != 71) return null;
                uint Dimension(int i) => (uint)(data[i] << 24 | data[i + 1] << 16 | data[i + 2] << 8 | data[i + 3]);
                if (Dimension(16) > 2048 || Dimension(20) > 2048) return null;
                texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
                if (texture.LoadImage(data, markNonReadable: true)) return texture;
            }
            catch (Exception e)
            {
                Debug.LogWarning($"[MaquetteLibrary] Cannot load thumbnail for {path}: {e.Message}");
            }
            if (texture != null) UnityEngine.Object.Destroy(texture);
            return null;
        }
    }
}
