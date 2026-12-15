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

using System;
using System.Collections;
using System.IO;
using TiltBrush.DocumentImport;
using UnityEngine;

namespace TiltBrush
{

    public class LocalModelButton : ModelButton
    {
        // ReSharper disable once NotAccessedField.Local
        // Buttons in the prefab still have a "..." menu, but it's currently unused
        [SerializeField] private BaseButton m_MenuButton;

        private string m_ProjectPath;
        private Texture2D m_ProjectThumbnail;

        internal void SetMaquetteProject(string path)
        {
            if (m_ProjectPath == path) return;
            if (m_ProjectThumbnail != null) Destroy(m_ProjectThumbnail);
            m_ProjectThumbnail = null;
            m_ProjectPath = path;
            if (path == null) return;

            DestroyModelPreview();
            m_Model = null;
            m_ProjectThumbnail = ReadThumbnail(path);
            SetButtonTexture(m_ProjectThumbnail ?? UnloadedTexture, 1);
            var name = Directory.Exists(path) ? Path.GetFileName(path) : Path.GetFileNameWithoutExtension(path);
            SetDescriptionText(App.ShortenForDescriptionText(name), "Import Maquette scene");
        }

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
            if (texture != null) Destroy(texture);
            return null;
        }

        protected override void OnDestroy()
        {
            if (m_ProjectThumbnail != null) Destroy(m_ProjectThumbnail);
            base.OnDestroy();
        }

        protected override void OnButtonPressed()
        {
            if (m_ProjectPath == null)
            {
                base.OnButtonPressed();
                return;
            }
            try
            {
                var report = NativeDocumentImporter.BeginMaquette(m_ProjectPath);
                ModelCatalog.m_Instance.StartCoroutine(ReportImport(report));
            }
            catch (InvalidOperationException e)
            {
                OutputWindowScript.Error(e.Message);
            }
        }

        private static IEnumerator ReportImport(NativeDocumentImportReport report)
        {
            while (report.Status == "running") yield return null;
            if (report.Status == "failed") OutputWindowScript.Error("Maquette import failed", report.Error);
            else OutputWindowScript.m_Instance.AddNewLine("Maquette import {0}: {1}", report.Status, report.SourceScene);
        }

        override protected void RequestModelPreloadInternal(string reason)
        {
            if (m_Model != null) StartCoroutine(m_Model.LoadFullyCoroutine(reason));
        }

        /// We don't want the preload any more; try to tear it down.
        override protected void CancelRequestModelPreload()
        {
            // Unlike Poly's loads, these loads aren't queued and so can't be just plucked from the queue.
            // So just let it keep going.
        }
    }
} // namespace TiltBrush
