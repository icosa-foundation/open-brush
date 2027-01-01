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
using System.Collections.Concurrent;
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
        private volatile bool m_FolderChanged;
        private List<FileWatcher> m_FileWatchers;
        private string m_CurrentModelsDirectory;
        public string CurrentModelsDirectory => m_CurrentModelsDirectory;
        private HashSet<string> m_ModelExtensions;
        private readonly ConcurrentDictionary<string, byte> m_ChangedFiles = new(StringComparer.OrdinalIgnoreCase);

        public bool IsScanning
        {
            get { return false; } // ModelCatalog has no background processing.
        }

        public int ItemCount
        {
            get { return m_OrderedModelNames[m_CurrentModelsDirectory].Count; }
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
            m_OrderedModelNames = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            m_CurrentModelsDirectory = HomeDirectory;
            WatchModelRoots();
            ForceCatalogScan();
        }

        private IEnumerable<string> GetModelDirectories()
        {
            return new List<string> { App.ModelLibraryPath(), App.BlocksModelLibraryPath(), App.QuillMediaLibraryPath() }
                .Where(p => !string.IsNullOrEmpty(p))
                .Distinct();
        }

        private string GetModelRoot(string path)
        {
            path = Path.GetFullPath(path);
            return GetModelDirectories().FirstOrDefault(directory =>
            {
                var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                return path.Equals(root, StringComparison.OrdinalIgnoreCase) ||
                    path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            });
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

        public void ChangeDirectory(string newPath)
        {
            m_CurrentModelsDirectory = newPath;
            LoadModelsForNewDirectory(newPath);
        }

        // The watchers already include subdirectories. Their lifetime follows the library roots.
        private void WatchModelRoots()
        {
            DisposeFileWatchers();
            m_FileWatchers = new List<FileWatcher>();
            foreach (var directory in GetModelDirectories())
            {
                Directory.CreateDirectory(directory);
                var watcher = new FileWatcher(directory)
                {
                    NotifyFilter = NotifyFilters.LastWrite
                };
                watcher.FileChanged += OnChanged;
                watcher.FileCreated += OnChanged;
                watcher.FileDeleted += OnChanged;
                watcher.EnableRaisingEvents = true;
                m_FileWatchers.Add(watcher);
            }
        }

        public string HomeDirectory => App.ModelLibraryPath();

        public bool IsHomeDirectory()
        {
            return m_CurrentModelsDirectory == HomeDirectory;
        }

        public bool IsSubDirectoryOfHome()
        {
            return IsLibraryDirectory(m_CurrentModelsDirectory);
        }

        public bool IsLibraryDirectory(string path)
        {
            return GetModelRoot(path) != null;
        }

        public string GetCurrentDirectory()
        {
            return m_CurrentModelsDirectory;
        }

        private void OnChanged(object source, FileSystemEventArgs e)
        {
            var path = WidgetManager.GetModelSubpath(e.FullPath);
            if (path != null)
            {
                m_ChangedFiles.TryAdd(path, 0);
                if (string.Equals(Path.GetFileName(e.FullPath), "model.blocks", StringComparison.OrdinalIgnoreCase))
                {
                    var obj = Path.ChangeExtension(e.FullPath, ".obj");
                    if (Model.IsBlocksLibraryObj(obj))
                        m_ChangedFiles.TryAdd(Path.ChangeExtension(path, ".obj"), 0);
                }
            }
            m_FolderChanged = true;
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
            return m_ModelsByRelativePath[m_OrderedModelNames[m_CurrentModelsDirectory][i]];
        }

        public void LoadModels()
        {
            m_FolderChanged = false;
            var oldModels = new Dictionary<string, Model>(m_ModelsByRelativePath);
            m_OrderedModelNames.Clear();
            m_OrderedModelNames[m_CurrentModelsDirectory] = new List<string>();

            // If we changed a file, pretend like we don't have it.
            foreach (var path in oldModels.Keys.ToArray())
            {
                if (!m_ChangedFiles.TryRemove(path, out _)) continue;
                oldModels[path].ReleaseFromCatalog();
                oldModels.Remove(path);
            }
            // Discard events for shadowed native companions and files that weren't catalogued.
            foreach (var path in m_ChangedFiles.Keys)
                if (!m_ModelsByRelativePath.ContainsKey(path)) m_ChangedFiles.TryRemove(path, out _);

            m_ModelsByRelativePath.Clear();
            foreach (var directory in GetModelDirectories())
            {
                ProcessDirectory(directory, directory, oldModels, recurse: true);
            }

            m_OrderedModelNames[m_CurrentModelsDirectory].Sort();
            if (oldModels.Count > 0)
            {
                foreach (var entry in oldModels)
                {
                    entry.Value.ReleaseFromCatalog();
                }
                Resources.UnloadUnusedAssets();
            }
        }

        public void LoadModelsForNewDirectory(string path)
        {
            // Refresh only this folder. Other models can still be referenced by the sketch.
            var root = GetModelRoot(path);
            var oldModels = new Dictionary<string, Model>();
            if (m_OrderedModelNames.TryGetValue(path, out var previous))
            {
                foreach (var key in previous)
                {
                    if (m_ModelsByRelativePath.Remove(key, out var model)) oldModels[key] = model;
                }
            }
            bool flatBlocks = root != null && root == App.BlocksModelLibraryPath() &&
                path.Equals(root, StringComparison.OrdinalIgnoreCase);
            ProcessDirectory(path, root, oldModels, recurse: flatBlocks);
            m_OrderedModelNames[path].Sort();
            foreach (var removed in oldModels.Values) removed.ReleaseFromCatalog();
            PublishDirectory(path);
        }

        private void PublishDirectory(string path)
        {
            var modelsInDirectory = m_OrderedModelNames[path];
            foreach (string relativePath in modelsInDirectory)
            {
                var records = m_MissingModelRecords.Where(m => m.FilePath == relativePath).ToList();
                if (records.Count > 0)
                {
                    foreach (var record in records)
                    {
                        // A catalog file cannot recover an embedded edit. Retrying
                        // without the sketch would discard any recoverable payloads.
                        if (record.EditableBlocksPaths != null) continue;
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
            if (CatalogChanged != null)
            {
                CatalogChanged();
            }
        }

        public void ForceCatalogScan()
        {
            LoadModels();
            PublishDirectory(m_CurrentModelsDirectory);
        }

        void Update()
        {
            if (m_FolderChanged)
            {
                ForceCatalogScan();
            }
        }

        internal static string[] RigExtensions()
        {
            var supported = ModelExtensions();
            return new[] { ".glb", ".gltf", ".gltf2", ".vrm", ".vrma", ".bvh", ".fbx",
                           ".usd", ".usda", ".usdc" }.Where(supported.Contains).ToArray();
        }

        private static HashSet<string> ModelExtensions()
        {
            // Models we download from Poly are called ".gltf2", but ".gltf" is more standard
            var extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                ".gltf2", ".gltf", ".glb", ".vrm", ".vrma", ".bvh", ".imm", ".ply", ".spz", ".sog", ".svg", ".obj", ".vox", ".blocks"
            };

#if USD_SUPPORTED
            extensions.UnionWith(new [] { ".usda", ".usdc", ".usd" });
#endif
#if FBX_SUPPORTED
            extensions.Add(".fbx");
#endif
            foreach (string extension in AssimpData.CandidateExtensions)
                if (!extensions.Contains(extension) && AssimpImportScene.SupportsExtension(extension)) extensions.Add(extension);

            return extensions;
        }

        private void ProcessDirectory(string sPath, string rootDirectory, Dictionary<string, Model> oldModels,
            bool recurse)
        {
            var names = new List<string>();
            m_OrderedModelNames[sPath] = names;
            if (rootDirectory != null && Directory.Exists(sPath))
            {
                var blocksRoot = App.BlocksModelLibraryPath();
                bool isBlocksTree = rootDirectory == blocksRoot;
                bool isBlocksRoot = isBlocksTree && sPath.Equals(blocksRoot, StringComparison.OrdinalIgnoreCase);
                if (!isBlocksRoot)
                {
                    var aFiles = AndroidDirectStorage.GetFiles(sPath);
                    var extensions = m_ModelExtensions ??= ModelExtensions();
                    bool hasBlocksObj = isBlocksTree && aFiles.Any(path =>
                        Path.GetFileName(path).Equals("model.obj", StringComparison.OrdinalIgnoreCase));
                    for (int i = 0; i < aFiles.Length; ++i)
                    {
                        string filename = Path.GetFileName(aFiles[i]);
                        string sExtension = Path.GetExtension(aFiles[i]);

                        // Keep the existing OBJ tile and saved path when both forms are present.
                        if (isBlocksTree && !filename.Equals("model.obj", StringComparison.OrdinalIgnoreCase) &&
                            (hasBlocksObj || !filename.Equals("model.blocks", StringComparison.OrdinalIgnoreCase)))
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
                            m_ModelsByRelativePath.TryAdd(rNewModel.RelativePath, rNewModel);
                            names.Add(rNewModel.RelativePath);
                        }
                    }
                }

                // Recurse into subdirectories if requested
                if (recurse)
                {
                    string[] aSubdirectories = AndroidDirectStorage.GetDirectories(sPath);
                    for (int i = 0; i < aSubdirectories.Length; ++i)
                    {
                        var child = aSubdirectories[i];
                        ProcessDirectory(child, rootDirectory, oldModels, recurse);
                        // Blocks presents every nested model.obj in one flat root view.
                        if (isBlocksTree) names.AddRange(m_OrderedModelNames[child]);
                    }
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
                // A newly added file may not have reached the watcher yet.
                LoadModels();
                m_ModelsByRelativePath.TryGetValue(relativePath, out m);
            }
            return m;
        }
    }
} // namespace TiltBrush
