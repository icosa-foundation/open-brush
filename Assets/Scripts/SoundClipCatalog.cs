// Copyright 2023 The Open Brush Authors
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
using System.Linq;
using UnityEngine;

namespace TiltBrush
{
    public class SoundClipCatalog : MonoBehaviour, IReferenceItemCatalog
    {
        static public SoundClipCatalog Instance { get; private set; }
        [SerializeField] private string[] m_DefaultSoundClips;
        [SerializeField] private bool m_DebugOutput;
        [SerializeField] private string[] m_supportedSoundClipExtensions;

        private FileWatcher m_FileWatcher;
        private bool m_ScanningDirectory;
        private bool m_DirectoryScanRequired;
        private int m_ScanGeneration;
        private HashSet<string> m_ChangedFiles;

        private List<SoundClip> m_SoundClips;
        private string m_CurrentSoundClipDirectory;
        public string CurrentSoundClipDirectory => m_CurrentSoundClipDirectory;
        private List<SoundClip> m_SoundClip;

        public bool IsScanning => m_ScanningDirectory;

        private void Awake()
        {
            Instance = this;
            Init();
        }

        private void Init()
        {
            App.InitMediaLibraryPath();
            App.InitSoundClipLibraryPath(m_DefaultSoundClips);
            ChangeDirectory(HomeDirectory);
        }

        public event Action CatalogChanged;
        public int ItemCount
        {
            get { return m_SoundClips.Count; }
        }

        private void OnDestroy()
        {
            foreach (var clip in m_SoundClips)
            {
                clip.Dispose();
            }
            DisposeFileWatcher();
        }

        private void DisposeFileWatcher()
        {
            if (m_FileWatcher == null) return;

            m_FileWatcher.EnableRaisingEvents = false;
            m_FileWatcher.FileChanged -= OnDirectoryChanged;
            m_FileWatcher.FileCreated -= OnDirectoryChanged;
            m_FileWatcher.FileDeleted -= OnDirectoryChanged;
            m_FileWatcher.Dispose();
            m_FileWatcher = null;
        }

        public SoundClip GetSoundClipAtIndex(int index)
        {
            if (index < m_SoundClips.Count && index >= 0)
            {
                return m_SoundClips[index];
            }
            throw new ArgumentException(
                $"Sound Clip Catalog has {m_SoundClips.Count} soundclips. Clip {index} requested.");
        }

        // Directory scanning works in the following manner:
        // Scanning is triggered when the directory scan required flag is set, and no scanning is
        // currently in progress. A Filewatcher watches the directory for changes and will set the scan
        // required flag if it sees a change. If a file has changed, then it adds it to a list of changed
        // files, so that it will force a rescan of that file, rather than ignoring it as a file it
        // has already scanned.
        private void Update()
        {
            if (m_DirectoryScanRequired)
            {
                ForceCatalogScan();
            }
        }

        public void ForceCatalogScan()
        {
            if (!m_ScanningDirectory)
            {
                StartCatalogScan();
            }
        }

        private void OnDirectoryChanged(object source, FileSystemEventArgs e)
        {
            m_DirectoryScanRequired = true;
            if (e.ChangeType == WatcherChangeTypes.Changed)
            {
                lock (m_ChangedFiles)
                {
                    m_ChangedFiles.Add(e.FullPath);
                }
            }
        }

        private void StartCatalogScan()
        {
            m_DirectoryScanRequired = false;
            m_ScanningDirectory = true;
            int generation = ++m_ScanGeneration;

            // We do a switcheroo on the changed list here so that there isn't a conflict with it
            // if a filewatch callback happens.
            HashSet<string> changedSet;
            lock (m_ChangedFiles)
            {
                changedSet = m_ChangedFiles;
                m_ChangedFiles = new HashSet<string>();
            }

            StartCoroutine(ScanReferenceDirectory(
                m_CurrentSoundClipDirectory, m_SoundClips, changedSet, generation));
        }

        private IEnumerator<object> ScanReferenceDirectory(
            string directory, List<SoundClip> soundClips, HashSet<string> changedSet, int generation)
        {
            try
            {
                var existing = new HashSet<string>(soundClips.Select(x => x.AbsolutePath));
                HashSet<string> detected;
                try
                {
                    detected = new HashSet<string>(
                        AndroidDirectStorage.GetFiles(directory).Where(
                            x => m_supportedSoundClipExtensions.Contains(
                                Path.GetExtension(x), StringComparer.OrdinalIgnoreCase)));
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException ||
                                          e is ArgumentException || e is NotSupportedException)
                {
                    // An unreadable or missing folder gives an empty catalog rather than
                    // ending the scan, so the panel stays usable and recovers by itself.
                    Debug.LogWarning(
                        $"CATALOG_SCAN Could not scan sound clip folder {directory}: {e.Message}");
                    detected = new HashSet<string>();
                }
                StringComparer pathComparer = Path.DirectorySeparatorChar == '\\'
                    ? StringComparer.OrdinalIgnoreCase
                    : StringComparer.Ordinal;
                // The watcher covers subdirectories and reports files of any type, so a changed
                // path is only a member of this folder's catalog if it is a direct child of the
                // folder being shown and is a supported sound clip that still exists.
                var changedDetected = CatalogChangeSet.GetChangedDetectedPaths(
                    changedSet.Where(x => IsDirectChildSupportedPath(
                        directory, x, m_supportedSoundClipExtensions)),
                    detected, pathComparer);
                var toDelete = existing.Except(detected, pathComparer)
                    .Concat(changedDetected).Distinct(pathComparer).ToArray();
                var toScan = detected.Except(existing, pathComparer)
                    .Concat(changedDetected).Distinct(pathComparer).ToArray();

                // Remove deleted sound clips from the list. Currently playing clips may continue to play, but will
                // not appear in the reference panel.
                var retiredSoundClips = soundClips.Where(x => toDelete.Contains(x.AbsolutePath)).ToArray();
                soundClips.RemoveAll(x => toDelete.Contains(x.AbsolutePath));
                foreach (var soundClip in retiredSoundClips)
                {
                    soundClip.ReleaseThumbnail();
                }

                var newSoundClips = new List<SoundClip>();
                foreach (var filePath in toScan)
                {
                    SoundClip clipRef = new SoundClip(filePath);
                    newSoundClips.Add(clipRef);
                    soundClips.Add(clipRef);
                }

                // If we have a lot of clips, they may take a while to create thumbnails. Make sure we refresh
                // every few seconds so the user sees progress if they go straight to the reference panel.
                TimeSpan interval = TimeSpan.FromSeconds(4);
                DateTime nextRefresh = DateTime.Now + interval;
                foreach (var clipRef in newSoundClips)
                {
                    if (DateTime.Now > nextRefresh)
                    {
                        CatalogChanged?.Invoke();
                        nextRefresh = DateTime.Now + interval;
                    }
                    yield return clipRef.Initialize();
                    if (generation != m_ScanGeneration)
                    {
                        clipRef.ReleaseThumbnail();
                        // The replacement scan owns m_ScanningDirectory. A stale scan must not clear
                        // it while the replacement may still be running.
                        yield break;
                    }
                }
            }
            finally
            {
                // Rescans are gated on this flag, so it must be cleared however the scan
                // ends, but only by the scan that still owns it.
                if (generation == m_ScanGeneration)
                {
                    m_ScanningDirectory = false;
                }
            }

            CatalogChanged?.Invoke();
            if (m_DebugOutput)
            {
                DebugListSoundClips();
            }
        }

        /// Gets a clip form the catalog, given its filename. Returns null if no such clip is found.
        public SoundClip GetSoundClipByPersistentPath(string path)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                return null;
            }

            SoundClip soundClip = m_SoundClips.FirstOrDefault(x => x.PersistentPath == path);
            // The file may have been removed since the panel last refreshed.
            if (soundClip != null && File.Exists(soundClip.AbsolutePath))
            {
                return soundClip;
            }

            // The catalog contains only the directory currently shown in the reference panel.
            // Resolve saved paths directly so clips in subdirectories can be restored without the
            // user first navigating to their directory.
            if (Path.IsPathRooted(path))
            {
                return null;
            }

            try
            {
                string libraryPath = Path.GetFullPath(App.SoundClipLibraryPath());
                string normalizedPath = path
                    .Replace('\\', Path.DirectorySeparatorChar)
                    .Replace('/', Path.DirectorySeparatorChar);
                string absolutePath = Path.GetFullPath(Path.Combine(libraryPath, normalizedPath));
                string libraryPathWithSeparator = libraryPath.TrimEnd(
                    Path.DirectorySeparatorChar,
                    Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                StringComparison pathComparison = Path.DirectorySeparatorChar == '\\'
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal;

                if (!absolutePath.StartsWith(libraryPathWithSeparator, pathComparison) ||
                    !m_supportedSoundClipExtensions.Contains(
                        Path.GetExtension(absolutePath), StringComparer.OrdinalIgnoreCase) ||
                    !File.Exists(absolutePath))
                {
                    return null;
                }

                return new SoundClip(absolutePath);
            }
            catch (Exception e) when (
                e is ArgumentException ||
                e is NotSupportedException ||
                e is PathTooLongException)
            {
                return null;
            }
        }

        public void DebugListSoundClips()
        {
            foreach (var clip in m_SoundClips)
            {
                Debug.Log(clip);
            }
        }

        public void ChangeDirectory(string newPath)
        {
            DisposeFileWatcher();
            ++m_ScanGeneration;
            m_DirectoryScanRequired = false;
            if (m_SoundClips != null)
            {
                foreach (var soundClip in m_SoundClips)
                {
                    soundClip.ReleaseThumbnail();
                }
            }
            m_CurrentSoundClipDirectory = newPath;
            m_SoundClips = new List<SoundClip>();
            m_ChangedFiles = new HashSet<string>();

            StartCatalogScan();

            if (Directory.Exists(m_CurrentSoundClipDirectory))
            {
                m_FileWatcher = new FileWatcher(m_CurrentSoundClipDirectory);
                m_FileWatcher.NotifyFilter = NotifyFilters.LastWrite;
                m_FileWatcher.FileChanged += OnDirectoryChanged;
                m_FileWatcher.FileCreated += OnDirectoryChanged;
                m_FileWatcher.FileDeleted += OnDirectoryChanged;
                m_FileWatcher.EnableRaisingEvents = true;
            }
        }

        /// True when path is a direct child of directory and has a supported sound clip
        /// extension. Changed paths come from a watcher that covers subdirectories and
        /// every file type, so they need this before joining a folder's catalog.
        internal static bool IsDirectChildSupportedPath(
            string directory, string path, IEnumerable<string> supportedExtensions)
        {
            try
            {
                string fullDirectory = Path.GetFullPath(directory).TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                string fullPath = Path.GetFullPath(path);
                return string.Equals(Path.GetDirectoryName(fullPath), fullDirectory,
                        Path.DirectorySeparatorChar == '\\'
                            ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) &&
                    supportedExtensions.Contains(Path.GetExtension(fullPath),
                        StringComparer.OrdinalIgnoreCase);
            }
            catch (Exception e) when (e is ArgumentException || e is NotSupportedException ||
                e is PathTooLongException)
            {
                return false;
            }
        }

        public string HomeDirectory => App.SoundClipLibraryPath();
        public bool IsHomeDirectory() => m_CurrentSoundClipDirectory == HomeDirectory;

        public bool IsSubDirectoryOfHome()
        {
            return m_CurrentSoundClipDirectory.StartsWith(HomeDirectory);
        }
        public string GetCurrentDirectory()
        {
            return m_CurrentSoundClipDirectory;
        }

    }
}
