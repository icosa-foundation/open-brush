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
using System.Linq;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TiltBrush
{

    public class ModelCatalog : MonoBehaviour, IReferenceItemCatalog
    {
        static public ModelCatalog m_Instance;

        [SerializeField] private string[] m_DefaultModels;

        public event Action CatalogChanged;
        public Material m_ObjLoaderStandardMaterial;
        public Material m_ObjLoaderTransparentMaterial;
        public Material m_ObjLoaderPointCloudMaterial;
        public Material m_ObjLoaderPointCloudInvisibleMaterial;
        public Material m_VoxLoaderStandardMaterial;
        [NonSerialized] public Dictionary<string, Model> m_ModelsByRelativePath;

        // Transforms for missing models.
        // One dictionary for the pre-m13 format (normalized to unit box about the origin)
        private Dictionary<string, TrTransform[]> m_MissingNormalizedModelsByRelativePath;
        // The other is post-m13 and contains raw transforms (original model's pivot and size)
        private Dictionary<string, TrTransform[]> m_MissingModelsByRelativePath;
        private readonly List<TiltModels75> m_MissingModelRecords = new List<TiltModels75>();

        private Dictionary<string, List<string>> m_OrderedModelNames;
        private bool m_FolderChanged;
        private List<FileWatcher> m_FileWatchers;
        private string m_CurrentModelsDirectory;
        public string CurrentModelsDirectory => m_CurrentModelsDirectory;
        private string m_ChangedFile;
        private IReadOnlyList<string> m_CurrentModelNames = Array.Empty<string>();

        public bool IsScanning
        {
            get { return false; } // ModelCatalog has no background processing.
        }

        public int ItemCount
        {
            get { return m_CurrentModelNames.Count; }
        }

        public IEnumerable<TiltModels75> MissingModels
        {
            get
            {
                var missingModels = m_MissingModelsByRelativePath.Select(e => new TiltModels75
                {
                    FilePath = e.Key,
                    Transforms = m_MissingNormalizedModelsByRelativePath.ContainsKey(e.Key) ?
                        m_MissingNormalizedModelsByRelativePath[e.Key] : null,
                    RawTransforms = e.Value
                });
                var missingNormalizedModels = m_MissingNormalizedModelsByRelativePath.Select(e =>
                    m_MissingModelsByRelativePath.ContainsKey(e.Key) ? null :
                        new TiltModels75
                        {
                            FilePath = e.Key,
                            Transforms = e.Value
                        }).Where(m => m != null);
                var recordedPaths = new HashSet<string>(m_MissingModelRecords.Select(m => m.FilePath));
                return m_MissingModelRecords.Concat(missingModels.Concat(missingNormalizedModels)
                    .Where(m => !recordedPaths.Contains(m.FilePath)));
            }
        }

        void Awake()
        {
            m_Instance = this;
            Init();
        }

        public void Init()
        {
            App.InitMediaLibraryPath();
            App.InitModelLibraryPath(m_DefaultModels);
            m_ModelsByRelativePath = new Dictionary<string, Model>();
            m_MissingNormalizedModelsByRelativePath = new Dictionary<string, TrTransform[]>();
            m_MissingModelsByRelativePath = new Dictionary<string, TrTransform[]>();
            m_OrderedModelNames = new Dictionary<string, List<string>>();
            m_CurrentModelsDirectory = HomeDirectory;
            WatchModelDirectories();
            ForceCatalogScan();
        }

        private IEnumerable<string> GetModelDirectories()
        {
            return new List<string> { App.ModelLibraryPath(), App.BlocksModelLibraryPath() }
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct();
        }

        private void OnDestroy()
        {
            DisposeFileWatchers();
        }

        private void DisposeFileWatchers()
        {
            if (m_FileWatchers == null) { return; }
            foreach (var watcher in m_FileWatchers)
            {
                watcher.EnableRaisingEvents = false;
                watcher.FileChanged -= OnChanged;
                watcher.FileCreated -= OnChanged;
                watcher.FileDeleted -= OnChanged;
                watcher.Dispose();
            }
            m_FileWatchers = null;
        }

        // Both watchers cover their entire trees, independent of the folder being viewed.
        private void WatchModelDirectories()
        {
            DisposeFileWatchers();

            m_FileWatchers = new List<FileWatcher>();
            foreach (var directory in GetModelDirectories())
            {
                Directory.CreateDirectory(directory);
                var watcher = new FileWatcher(directory)
                {
                    NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.DirectoryName
                };
                watcher.FileChanged += OnChanged;
                watcher.FileCreated += OnChanged;
                watcher.FileDeleted += OnChanged;
                watcher.EnableRaisingEvents = true;
                m_FileWatchers.Add(watcher);
            }
        }

        public void ChangeDirectory(string newPath)
        {
            m_CurrentModelsDirectory = newPath;
            ShowCurrentDirectory();
        }

        public string HomeDirectory => App.ModelLibraryPath();

        public bool IsHomeDirectory()
        {
            return m_CurrentModelsDirectory == HomeDirectory;
        }

        public bool IsSubDirectoryOfHome()
        {
            // Check if current directory is under the main Models directory OR is the Blocks root
            var blocksRoot = App.BlocksModelLibraryPath();
            bool isUnderMainRoot = m_CurrentModelsDirectory.StartsWith(HomeDirectory, StringComparison.OrdinalIgnoreCase);
            bool isBlocksRoot = !string.IsNullOrEmpty(blocksRoot) &&
                               m_CurrentModelsDirectory.Equals(blocksRoot, StringComparison.OrdinalIgnoreCase);

            return isUnderMainRoot || isBlocksRoot;
        }

        public string GetCurrentDirectory()
        {
            return m_CurrentModelsDirectory;
        }

        private void OnChanged(object source, FileSystemEventArgs e)
        {
            m_FolderChanged = true;

            if (e.ChangeType == WatcherChangeTypes.Changed)
            {
                m_ChangedFile = WidgetManager.GetModelSubpath(e.FullPath);
            }
            else
            {
                m_ChangedFile = null;
            }
        }

        public void ClearMissingModels()
        {
            m_MissingModelRecords.Clear();
            m_MissingNormalizedModelsByRelativePath.Clear();
            m_MissingModelsByRelativePath.Clear();
        }

        public void AddMissingModel(TiltModels75 record)
        {
            m_MissingModelRecords.Add(record);
            if (record.FilePath != null) { AddMissingModel(record.FilePath, record.Transforms, record.RawTransforms); }
        }

        public void AddMissingModel(
            string relativePath, TrTransform[] xfs, TrTransform[] rawXfs)
        {
            if (xfs != null)
            {
                m_MissingNormalizedModelsByRelativePath[relativePath] = xfs;
            }
            if (rawXfs != null)
            {
                m_MissingModelsByRelativePath[relativePath] = rawXfs;
            }
        }

        public void PrintMissingModelWarnings()
        {
            var missing =
                m_MissingModelsByRelativePath.Keys.Concat(m_MissingNormalizedModelsByRelativePath.Keys).Distinct().ToList();
            if (!missing.Any()) { return; }
            ControllerConsoleScript.m_Instance.AddNewLine("Models not found!", true);
            foreach (var name in missing)
            {
                ControllerConsoleScript.m_Instance.AddNewLine(name);
            }
        }

        public Model GetModelAtIndex(int i)
        {
            return m_ModelsByRelativePath[m_CurrentModelNames[i]];
        }

        public void LoadModels()
        {
            var oldModels = new Dictionary<string, Model>(m_ModelsByRelativePath);
            m_OrderedModelNames.Clear();

            // If we changed a file, pretend like we don't have it.
            if (m_ChangedFile != null)
            {
                if (oldModels.ContainsKey(m_ChangedFile))
                {
                    oldModels.Remove(m_ChangedFile);
                }
                m_ChangedFile = null;
            }

            m_ModelsByRelativePath.Clear();
            var blocksRoot = App.BlocksModelLibraryPath();
            foreach (var directory in GetModelDirectories())
            {
                ProcessDirectory(directory, oldModels, directory == blocksRoot ? blocksRoot : null);
            }
            foreach (var names in m_OrderedModelNames.Values)
            {
                names.Sort();
            }

            if (oldModels.Count > 0)
            {
                foreach (var entry in oldModels)
                {
                    entry.Value.ReleaseFromCatalog();
                }
                Resources.UnloadUnusedAssets();
            }

            m_FolderChanged = false;
        }

        public void LoadModelsForNewDirectory(string path)
        {
            LoadModels();
            ChangeDirectory(path);
        }

        private static string DirectoryKey(string path)
        {
            return Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        }

        private void ShowCurrentDirectory()
        {
            // Navigation uses the index built during discovery, even for empty folders.
            m_CurrentModelNames = m_OrderedModelNames.TryGetValue(
                DirectoryKey(m_CurrentModelsDirectory), out var names) ? names : Array.Empty<string>();

            if (m_MissingModelRecords.Count > 0 || m_MissingModelsByRelativePath.Count > 0 ||
                m_MissingNormalizedModelsByRelativePath.Count > 0)
            {
                RestoreMissingModels();
            }
            CatalogChanged?.Invoke();
        }

        private void RestoreMissingModels()
        {
            foreach (string relativePath in m_CurrentModelNames)
            {
                var records = m_MissingModelRecords.Where(m => m.FilePath == relativePath).ToList();
                if (records.Count > 0)
                {
                    foreach (var record in records)
                    {
                        m_MissingModelRecords.Remove(record);
                        _ = ModelWidget.CreateModelFromSaveData(record);
                    }
                    m_MissingModelsByRelativePath.Remove(relativePath);
                    m_MissingNormalizedModelsByRelativePath.Remove(relativePath);
                    continue;
                }

                if (m_MissingModelsByRelativePath.ContainsKey(relativePath))
                {
                    _ = ModelWidget.CreateModelsFromRelativePath(
                        relativePath, null, m_MissingModelsByRelativePath[relativePath], null, null, null, null, null, null);
                    m_MissingModelsByRelativePath.Remove(relativePath);
                }
                if (m_MissingNormalizedModelsByRelativePath.ContainsKey(relativePath))
                {
                    _ = ModelWidget.CreateModelsFromRelativePath(
                        relativePath, null, m_MissingNormalizedModelsByRelativePath[relativePath], null, null, null, null, null, null);
                    m_MissingNormalizedModelsByRelativePath.Remove(relativePath);
                }
            }
        }

        public void ForceCatalogScan()
        {
            LoadModelsForNewDirectory(m_CurrentModelsDirectory);
        }

        void Update()
        {
            if (m_FolderChanged)
            {
                ForceCatalogScan();
            }
        }

        void ProcessDirectory(string sPath, Dictionary<string, Model> oldModels, string blocksRoot)
        {
            if (Directory.Exists(sPath))
            {
                // Open Blocks exposes one flat list of model.obj files below its root.
                if (sPath != blocksRoot)
                {
                    string[] aFiles = AndroidDirectStorage.GetFiles(sPath);
                    string directoryKey = DirectoryKey(blocksRoot ?? sPath);
                    // Models we download from Poly are called ".gltf2", but ".gltf" is more standard
                    List<string> extensions = new() { ".gltf2", ".gltf", ".glb", ".ply", ".spz", ".sog", ".svg", ".obj", ".vox" };

#if USD_SUPPORTED
                    extensions.AddRange(new [] { ".usda", ".usdc", ".usd" });
#endif
#if FBX_SUPPORTED
                    extensions.Add( ".fbx" );
#endif

                    for (int i = 0; i < aFiles.Length; ++i)
                    {
                        string filename = Path.GetFileName(aFiles[i]);
                        string sExtension = Path.GetExtension(aFiles[i]).ToLower();

                        // For Blocks tree: only process files named "model.obj"
                        if (blocksRoot != null && !filename.Equals("model.obj", StringComparison.OrdinalIgnoreCase))
                        {
                            continue;
                        }

                        if (extensions.Contains(sExtension))
                        {
                            Model rNewModel;
                            string path = aFiles[i].Replace("\\", "/");
                            string relativePath = WidgetManager.GetModelSubpath(path);
                            if (relativePath == null)
                            {
                                continue;
                            }
                            if (!oldModels.TryGetValue(relativePath, out rNewModel))
                            {
                                rNewModel = new Model(relativePath);
                            }
                            else
                            {
                                oldModels.Remove(relativePath);
                            }
                            if (m_ModelsByRelativePath.TryAdd(rNewModel.RelativePath, rNewModel))
                            {
                                if (!m_OrderedModelNames.TryGetValue(directoryKey, out var names))
                                {
                                    names = new List<string>();
                                    m_OrderedModelNames.Add(directoryKey, names);
                                }
                                names.Add(rNewModel.RelativePath);
                            }
                        }
                    }
                }

                foreach (var subdirectory in AndroidDirectStorage.GetDirectories(sPath))
                {
                    ProcessDirectory(subdirectory, oldModels, blocksRoot);
                }
            }
        }

        /// GetModel, for .tilt files written by TB 7.5 and up
        /// Paths are always relative to Media Library/, unless someone hacked the tilt file
        /// in which case we ignore the model.
        public Model GetModel(string relativePath)
        {
            Model m;
            m_ModelsByRelativePath.TryGetValue(relativePath, out m);
            if (m == null)
            {
                // Look for newly added files without changing the folder displayed in the panel.
                ForceCatalogScan();
                m_ModelsByRelativePath.TryGetValue(relativePath, out m);
            }
            return m;
        }
    }
} // namespace TiltBrush
