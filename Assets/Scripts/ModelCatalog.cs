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
        // Only models requested by a button or sketch are shared. Folder listings contain names.
        private readonly Dictionary<string, (Model model, DateTime modified)> m_Models = new(
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);

        private static readonly HashSet<string> kModelExtensions = new(StringComparer.OrdinalIgnoreCase)
        {
            ".gltf2", ".gltf", ".glb", ".ply", ".spz", ".sog", ".svg", ".obj", ".vox",
#if USD_SUPPORTED
            ".usda", ".usdc", ".usd",
#endif
#if FBX_SUPPORTED
            ".fbx",
#endif
        };

        // Transforms for missing models.
        // One dictionary for the pre-m13 format (normalized to unit box about the origin)
        private Dictionary<string, TrTransform[]> m_MissingNormalizedModelsByRelativePath;
        // The other is post-m13 and contains raw transforms (original model's pivot and size)
        private Dictionary<string, TrTransform[]> m_MissingModelsByRelativePath;
        private readonly List<TiltModels75> m_MissingModelRecords = new List<TiltModels75>();

        private List<string> m_CurrentModelNames = new();
        private volatile bool m_FolderChanged;
        private FileWatcher m_FileWatcher;
        private string m_CurrentModelsDirectory;
        public string CurrentModelsDirectory => m_CurrentModelsDirectory;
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
            m_MissingNormalizedModelsByRelativePath = new Dictionary<string, TrTransform[]>();
            m_MissingModelsByRelativePath = new Dictionary<string, TrTransform[]>();
            Directory.CreateDirectory(HomeDirectory);
            Directory.CreateDirectory(App.BlocksModelLibraryPath());
            // The reference panel requests the first listing when the Models tab opens.
            m_CurrentModelsDirectory = HomeDirectory;
        }

        private void OnDestroy()
        {
            StopWatchingCurrentDirectory();
            foreach (var entry in m_Models.Values) entry.model.ReleaseFromCatalog();
            m_Models.Clear();
        }

        private void StopWatchingCurrentDirectory()
        {
            if (m_FileWatcher == null) { return; }
            m_FileWatcher.FileChanged -= OnChanged;
            m_FileWatcher.FileCreated -= OnChanged;
            m_FileWatcher.FileDeleted -= OnChanged;
            m_FileWatcher.Dispose();
            m_FileWatcher = null;
        }

        public void ChangeDirectory(string newPath)
        {
            StopWatchingCurrentDirectory();
            m_CurrentModelsDirectory = newPath;
            m_CurrentModelNames.Clear();
            ForceCatalogScan();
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
            if (ReferenceEquals(source, m_FileWatcher)) m_FolderChanged = true;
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
            return GetOrCreateModel(m_CurrentModelNames[i]);
        }

        private Model GetOrCreateModel(string relativePath)
        {
            // A file may have changed while another folder was being watched.
            var modified = File.GetLastWriteTimeUtc(Model.Location.File(relativePath).AbsolutePath);
            if (m_Models.TryGetValue(relativePath, out var cached))
            {
                if (cached.modified == modified) return cached.model;
                cached.model.ReleaseFromCatalog();
            }
            var model = new Model(relativePath);
            m_Models[relativePath] = (model, modified);
            return model;
        }

        private void RestoreMissingModels()
        {
            // Retry the sketch's recorded paths even if the user is browsing another folder.
            // Take a snapshot because a failed import can add its record back immediately.
            foreach (var record in MissingModels.ToArray())
            {
                if (GetModel(record.FilePath) == null) continue;
                m_MissingModelRecords.Remove(record);
                m_MissingModelsByRelativePath.Remove(record.FilePath);
                m_MissingNormalizedModelsByRelativePath.Remove(record.FilePath);
                _ = ModelWidget.CreateModelFromSaveData(record);
            }
        }

        public void ForceCatalogScan()
        {
            m_FolderChanged = false;
            string directory = m_CurrentModelsDirectory;
            var names = new List<string>();
            if (Directory.Exists(directory))
            {
                if (m_FileWatcher == null && App.PlatformConfig.UseFileSystemWatcher)
                {
                    m_FileWatcher = new FileWatcher(directory);
                    m_FileWatcher.FileChanged += OnChanged;
                    m_FileWatcher.FileCreated += OnChanged;
                    m_FileWatcher.FileDeleted += OnChanged;
                    m_FileWatcher.EnableRaisingEvents = true;
                }

                // Open Blocks presents nested model.obj files as a single flat library.
                bool blocks = directory.Equals(App.BlocksModelLibraryPath(), StringComparison.OrdinalIgnoreCase);
                var scope = blocks ? SearchOption.AllDirectories : SearchOption.TopDirectoryOnly;
                foreach (string file in AndroidDirectStorage.GetFiles(directory, scope))
                {
                    if (!kModelExtensions.Contains(Path.GetExtension(file))) continue;
                    string relativePath = WidgetManager.GetModelSubpath(file.Replace('\\', '/'));
                    if (relativePath == null || (blocks && !IsBlocksModel(relativePath))) continue;
                    names.Add(relativePath);
                }
            }

            foreach (string removed in m_CurrentModelNames.Except(names))
            {
                if (m_Models.Remove(removed, out var cached)) cached.model.ReleaseFromCatalog();
            }
            names.Sort();
            m_CurrentModelNames = names;

            if (m_MissingModelRecords.Count > 0 || m_MissingModelsByRelativePath.Count > 0 ||
                m_MissingNormalizedModelsByRelativePath.Count > 0)
            {
                RestoreMissingModels();
            }
            CatalogChanged?.Invoke();
        }

        void Update()
        {
            if (m_FolderChanged) ForceCatalogScan();
        }

        private static bool IsBlocksModel(string relativePath)
        {
            return relativePath.EndsWith("/model.obj", StringComparison.OrdinalIgnoreCase);
        }

        // A sketch supplies a library-relative filename. Resolve it without scanning either tree
        // or changing which folder the reference panel displays.
        public Model GetModel(string relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath)) return null;
            relativePath = relativePath.Replace('\\', '/');
            if (relativePath.Contains('\0') || relativePath.Contains('#') || relativePath.Contains(':') ||
                Path.IsPathRooted(relativePath) ||
                relativePath.Split('/').Any(part => part == ".." || part == "." || part.Length == 0) ||
                !kModelExtensions.Contains(Path.GetExtension(relativePath))) return null;

            if (File.Exists(Path.Combine(HomeDirectory, relativePath)) ||
                (IsBlocksModel(relativePath) && File.Exists(Path.Combine(App.BlocksModelLibraryPath(), relativePath))))
            {
                return GetOrCreateModel(relativePath);
            }
            return null;
        }
    }
} // namespace TiltBrush
