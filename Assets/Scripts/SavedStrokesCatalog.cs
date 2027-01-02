// Copyright 2024 The Tilt Brush Authors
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
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TiltBrush
{
    // A thin wrapper around SketchSet to conform to the interface needed by reference panel tabs
    public class SavedStrokesCatalog : MonoBehaviour, IReferenceItemCatalog
    {
        static public SavedStrokesCatalog Instance { get; private set; }
        [SerializeField] private string[] m_DefaultSavedStrokes;
        private FileWatcher m_FileWatcher;
        private string m_CurrentSavedStrokesDirectory;
        public string CurrentSavedStrokesDirectory => m_CurrentSavedStrokesDirectory;
        private List<SavedStrokeFile> m_SavedStrokeFiles;
        private SketchSet m_SketchSet;
        public bool IsScanning { get; private set; }

        private void Awake()
        {
            Instance = this;
            Init();
        }

        private void Init()
        {
            App.InitMediaLibraryPath();
            App.InitSavedStrokesLibraryPath(m_DefaultSavedStrokes);
            ChangeDirectory(HomeDirectory);
        }

        private void Start()
        {
            // Both catalogues initialise in Awake. Either Start can run first.
            m_SketchSet = SketchCatalog.m_Instance.GetSet(SketchSetType.SavedStrokes);
            m_SketchSet.OnChanged += RebuildCurrentPage;
            if (m_SketchSet.IsReadyForAccess) RebuildCurrentPage();
        }

        public void ChangeDirectory(string newPath)
        {
            StopWatchingCurrentDirectory();
            m_CurrentSavedStrokesDirectory = newPath;
            m_SavedStrokeFiles = new List<SavedStrokeFile>();
            ForceCatalogScan();

            if (Directory.Exists(m_CurrentSavedStrokesDirectory))
            {
                m_FileWatcher = new FileWatcher(m_CurrentSavedStrokesDirectory);
                m_FileWatcher.NotifyFilter = NotifyFilters.LastWrite
                    | NotifyFilters.FileName | NotifyFilters.DirectoryName;
                m_FileWatcher.FileChanged += OnDirectoryChanged;
                m_FileWatcher.FileCreated += OnDirectoryChanged;
                m_FileWatcher.FileDeleted += OnDirectoryChanged;
                m_FileWatcher.EnableRaisingEvents = true;
            }
        }

        public string HomeDirectory => App.SavedStrokesPath();
        public bool IsHomeDirectory() => m_CurrentSavedStrokesDirectory == HomeDirectory;

        public bool IsSubDirectoryOfHome()
        {
            return IsPathWithinDirectory(HomeDirectory, m_CurrentSavedStrokesDirectory);
        }

        /// True when path is root or lives beneath it. Compares whole path segments, so
        /// a sibling whose name merely starts with root's is not treated as contained.
        internal static bool IsPathWithinDirectory(string root, string path)
        {
            string fullRoot = Path.GetFullPath(root).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            string fullPath = Path.GetFullPath(path).TrimEnd(
                Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            StringComparison comparison = Path.DirectorySeparatorChar == '\\'
                ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            return fullPath.Equals(fullRoot, comparison) ||
                fullPath.StartsWith(fullRoot + Path.DirectorySeparatorChar, comparison);
        }

        /// True when path is a direct child of directory, one level down and no further.
        internal static bool IsDirectChildPath(string directory, string path)
        {
            return string.Equals(
                Path.GetFullPath(Path.GetDirectoryName(path) ?? "").TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.GetFullPath(directory).TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                Path.DirectorySeparatorChar == '\\'
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
        }

        public string GetCurrentDirectory()
        {
            return m_CurrentSavedStrokesDirectory;
        }

        public event Action CatalogChanged;
        public int ItemCount
        {
            get { return m_SavedStrokeFiles.Count; }
        }

        private void OnDestroy()
        {
            StopWatchingCurrentDirectory();

            if (m_SketchSet != null) m_SketchSet.OnChanged -= RebuildCurrentPage;
        }

        public SavedStrokeFile GetSavedStrokeFileAtIndex(int index)
        {
            if (index < m_SavedStrokeFiles.Count && index >= 0)
            {
                return m_SavedStrokeFiles[index];
            }
            throw new ArgumentException(
                $"Saved Strokes Catalog has {m_SavedStrokeFiles.Count} files. File {index} requested.");
        }

        public void ForceCatalogScan()
        {
            // The page is a view of the tree index. Copy it only after the index has refreshed.
            IsScanning = true;
            m_SketchSet?.RequestRefresh();
        }

        private void OnDirectoryChanged(object source, FileSystemEventArgs e)
        {
            // Only signal the index from the watcher thread. It raises OnChanged on the main thread.
            if (ReferenceEquals(source, m_FileWatcher)) m_SketchSet?.RequestRefresh();
        }

        private void StopWatchingCurrentDirectory()
        {
            if (m_FileWatcher == null) { return; }
            m_FileWatcher.EnableRaisingEvents = false;
            m_FileWatcher.FileChanged -= OnDirectoryChanged;
            m_FileWatcher.FileCreated -= OnDirectoryChanged;
            m_FileWatcher.FileDeleted -= OnDirectoryChanged;
            m_FileWatcher.Dispose();
            m_FileWatcher = null;
        }

        private void RebuildCurrentPage()
        {
            m_SavedStrokeFiles.Clear();
            for (int i = 0; i < m_SketchSet.NumSketches; i++)
            {
                var sketchFileInfo = m_SketchSet.GetSketchSceneFileInfo(i);
                if (!IsInCurrentDirectory(sketchFileInfo)) continue;

                m_SketchSet.GetSketchIcon(i, out var icon, out _, out _);
                m_SavedStrokeFiles.Add(new SavedStrokeFile(i, sketchFileInfo, icon));
            }
            IsScanning = false;
            CatalogChanged?.Invoke();
        }

        // The sketch set indexes the whole Saved Strokes tree, because saved strokes may
        // be organised into subfolders. This panel is a folder page, so it shows the
        // direct children of the selected folder only.
        private bool IsInCurrentDirectory(SceneFileInfo fileInfo)
        {
            if (fileInfo == null)
            {
                return false;
            }
            return IsDirectChildPath(m_CurrentSavedStrokesDirectory, fileInfo.FullPath);
        }
    }
}
