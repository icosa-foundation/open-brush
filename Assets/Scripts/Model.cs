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

using UnityEngine;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Gsplat;
using TiltBrushToolkit;
using Unity.Profiling;
using Unity.VectorGraphics.OpenBrush;
using Debug = UnityEngine.Debug;
using UObject = UnityEngine.Object;

namespace TiltBrush
{

    public class Model
    {
        public struct Location
        {
            public enum Type
            {
                Invalid,
                LocalFile,
                IcosaAssetId,
                Generated
            }

            private Type type;
            private string path;
            private string id; // Valid for IcosaAssetId and Generated locations.

            public bool IsGenerated() => type == Type.Generated;

            public static Location Generated(string id)
            {
                return new Location { type = Type.Generated, id = id };
            }

            public static Location File(string relativePath)
            {
                int lastIndex = relativePath.LastIndexOf('#');
                string path, fragment;

                if (lastIndex == -1)
                {
                    path = relativePath;
                    fragment = null;
                }
                else
                {
                    path = relativePath.Substring(0, lastIndex);
                    fragment = relativePath.Substring(lastIndex + 1);
                }
                return new Location
                {
                    type = Type.LocalFile,
                    path = path,
                };
            }

            /// A filesystem path, without the legacy URI-fragment interpretation of File().
            public static Location FilePath(string path) => new Location { type = Type.LocalFile, path = path };

            public static Location IcosaAsset(string assetId, string path)
            {
                return new Location
                {
                    type = Type.IcosaAssetId,
                    path = path,
                    id = assetId
                };
            }

            /// Can return null if this is a location for a fake Model (like the ones ModelWidget
            /// assigns itself while the real Model content is in progress of being loaded).
            public string AbsolutePath
            {
                get
                {
                    if (path == null)
                    {
                        return null;
                    }
                    switch (type)
                    {
                        case Type.LocalFile:
                            string blocksPath = Path.Combine(App.BlocksModelLibraryPath(), path);
                            if (!path.StartsWith("../") && !path.StartsWith("..\\") &&
                                System.IO.File.Exists(blocksPath))
                            {
                                return blocksPath.Replace("\\", "/");
                            }

                            return Path.Combine(App.ModelLibraryPath(), path).Replace("\\", "/");
                        case Type.IcosaAssetId:
                            return path.Replace("\\", "/");
                    }
                    return null;
                }
            }

            public string RelativePath
            {
                get
                {
                    if (type == Type.LocalFile) { return path; }
                    throw new Exception("Invalid relative path request");
                }
            }

            public string Extension => Path.GetExtension(AbsolutePath)?.ToLowerInvariant() ?? "";

            public string AssetId
            {
                get
                {
                    if (type == Type.IcosaAssetId || type == Type.Generated) { return id; }
                    throw new Exception("Invalid Icosa asset id request");
                }
            }

            public Type GetLocationType() { return type; }

            public override int GetHashCode()
            {
                return this.ToString().GetHashCode();
            }

            public override string ToString()
            {
                string str;
                if (type == Type.IcosaAssetId || type == Type.Generated)
                {
                    str = $"{type}:{id}";
                }
                else
                {
                    str = $"{type}:{path}";
                }
                return str;
            }

            public override bool Equals(object obj)
            {
                if (!(obj is Location))
                {
                    return false;
                }
                return this == (Location)obj;
            }

            public static bool operator ==(Location a, Location b)
            {
                return a.type == b.type && a.path == b.path &&
                    (a.type != Type.Generated || a.id == b.id);
            }

            public static bool operator !=(Location a, Location b)
            {
                return !(a == b);
            }
        }

        private static readonly float kMeshMsPerFrame = 1.0f;

        private static readonly GltfImportOptions kPolyGltfImportOptions = new GltfImportOptions
        {
            rescalingMode = GltfImportOptions.RescalingMode.CONVERT,
            scaleFactor = App.METERS_TO_UNITS,
            axisConventionOverride = AxisConvention.kGltfAccordingToIcosa,
            recenter = false
        };

        private static readonly GltfImportOptions kGltfImportOptions = new GltfImportOptions
        {
            rescalingMode = GltfImportOptions.RescalingMode.CONVERT,
            scaleFactor = App.METERS_TO_UNITS,
            recenter = false
        };

        static RateLimiter sm_Limiter = new RateLimiter(maxEventsPerFrame: 1);

        // This is the object that is cloned when attached to a button or widget.
        // It is the object that contains ObjModelScript.
        public Transform m_ModelParent;
        public Bounds m_MeshBounds;
        // The legacy importers convert metres to canvas units; UnityGLTF retains metre units.
        // This describes the loaded hierarchy, without changing existing model loading behavior.
        public float UnitsPerMetre { get; internal set; } = App.METERS_TO_UNITS;

        // Data & properties associated with current the state:
        // - Unloaded
        // - Trying to be loaded
        // - Load finished successfully
        // - Load finished unsuccessfully
        // Not all of these states are modeled explicitly; this is a WIP.

        public struct LoadError
        {
            public LoadError(string message, string detail = null)
            {
                this.message = message;
                this.detail = detail;
            }
            public readonly string message; // Human-readable short message
            public readonly string detail;  // Maybe non-human-readable details
            // maybe? public bool transient;  // true if we know for sure that this error is transient
        }

        /// Is m_ModelParent assigned?
        /// m_Valid = true implies m_LoadError == null
        public bool m_Valid;

        /// m_LoadError != null implies m_Valid == false
        private LoadError? m_LoadError;
        // Unsupported formats are part of the reference, so their error survives unloading a placeholder.
        public LoadError? Error => m_LoadError ??
            (AssetFormat != null && GalleryFormat == VrAssetFormat.Unknown
                ? new LoadError("Unsupported gallery model format", AssetFormat) : (LoadError?)null);

        // How many widgets are using this model?
        public int m_UsageCount;
        private bool m_CatalogOwnershipReleased;

        // Store the paths of meshes that have been through MeshSplitter
        public List<string> m_SplitMeshPaths;
        public List<string> m_NotSplittableMeshPaths;
        private HashSet<string> m_AppliedMeshSplits;

        private Location m_Location;
        // Exact service format for persistence, or null for legacy caches identified only by extension.
        public string AssetFormat { get; }
        // The inferred format can still be used to load legacy cache files.
        public VrAssetFormat GalleryFormat { get; }

        // Can the geometry in this model be exported.
        private bool m_AllowExport;

        private ImportMaterialCollector m_ImportMaterialCollector;

        // Store SVG scene info for SVG models (persists across instantiation)
        public SVGParser.SceneInfo SvgSceneInfo { get; private set; }

        public bool IsNativeImmModel => GalleryFormat == VrAssetFormat.IMM || m_Location.Extension == ".imm";
        public bool IsGsplatModel { get; private set; }
        private GsplatAsset m_OwnedGsplatAsset;
        private readonly List<Material> m_OwnedGeneratedMaterials = new List<Material>();
        private GeneratedMeshHandle m_GeneratedMesh;

        // Each procedural model owns one reference, even when linked widgets share its mesh.
        internal sealed class GeneratedMeshHandle
        {
            internal readonly Mesh Mesh;
            private int m_References;

            internal GeneratedMeshHandle(Mesh mesh) { Mesh = mesh; }
            internal void Retain() { ++m_References; }
            internal void Release()
            {
                if (--m_References == 0) { UObject.Destroy(Mesh); }
            }
        }

        internal Mesh GeneratedMesh => m_GeneratedMesh?.Mesh;

        internal void SetGeneratedMesh(GeneratedMeshHandle mesh)
        {
            if (ReferenceEquals(m_GeneratedMesh, mesh)) { return; }
            mesh?.Retain();
            m_GeneratedMesh?.Release();
            m_GeneratedMesh = mesh;
        }

        internal void TakeGeneratedMaterialOwnership(Material material) => m_OwnedGeneratedMaterials.Add(material);
        // Models are catalog-cached and shared by widgets, so retain immutable source bytes here.
        // Each widget creates its own mutable RuntimeVoxDocument from this template.
        private byte[] m_EditableVoxSource;

        // Returns the path starting after Media Library/Models
        // e.g. subdirectory/example.obj
        public string RelativePath
        {
            get { return m_Location.RelativePath; }
        }

        public string AssetId
        {
            get { return m_Location.AssetId; }
        }

        public string HumanName
        {
            get
            {
                if (m_Location.IsGenerated()) { return "[Generated]"; }
                if (m_Location.GetLocationType() == Location.Type.IcosaAssetId)
                {
                    return AssetId;
                }

                string relativePath = m_Location.RelativePath;
                string filename = Path.GetFileName(relativePath);

                // Blocks saves each creation in its own named directory.
                if (string.Equals(filename, "model.obj", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(filename, "model.blocks", StringComparison.OrdinalIgnoreCase))
                {
                    string parentDir = Path.GetDirectoryName(relativePath);
                    if (!string.IsNullOrEmpty(parentDir))
                    {
                        // Get the last directory name in the path
                        return Path.GetFileName(parentDir);
                    }
                }

                return Path.GetFileNameWithoutExtension(relativePath);
            }
        }

        public bool AllowExport
        {
            get { return m_AllowExport; }
        }

        // Once published, this native document is immutable. Instances replace only the mesh they edit.
        internal Dictionary<(int, com.google.apps.peltzer.client.model.export.PeltzerFinish), Material> BlocksFinishes;
        internal com.google.apps.peltzer.client.model.export.PeltzerFile BlocksSource { get; private set; }

        internal void LoadBlocks(byte[] bytes, List<string> warnings)
            => LoadBlocks(BlocksModelImporter.Read(bytes), warnings);

        internal void LoadBlocks(com.google.apps.peltzer.client.model.export.PeltzerFile source, List<string> warnings)
        {
            // Embedded edits retain the original catalog path, so they use the same coordinates
            // even when reopened with neither of the original files available.
            bool matchObj = string.Equals(Path.GetFileName(RelativePath), "model.obj", StringComparison.OrdinalIgnoreCase);
            var root = BlocksModelImporter.Import(source, Path.GetFileNameWithoutExtension(RelativePath), this, matchObj);
            CalcBoundsNonGltf(root);
            m_ImportMaterialCollector = new ImportMaterialCollector(
                Path.GetDirectoryName(RelativePath), RelativePath);
            m_AllowExport = EndCreatePrefab(root, warnings);
            if (!m_AllowExport) throw new InvalidDataException($"Cannot load Blocks model '{RelativePath}'.");
            BlocksSource = source;
        }

        internal static bool IsBlocksLibraryObj(string path)
        {
            if (path == null || !string.Equals(Path.GetFileName(path), "model.obj", StringComparison.OrdinalIgnoreCase))
                return false;
            var root = Path.GetFullPath(App.BlocksModelLibraryPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            return Path.GetFullPath(path).StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
        }

        private bool TryLoadBlocksCompanion(List<string> warnings)
        {
            var objPath = m_Location.AbsolutePath;
            if (!IsBlocksLibraryObj(objPath)) return false;

            try
            {
                var directory = Path.GetDirectoryName(objPath);
                var native = Path.Combine(directory, "model.blocks");
                if (!File.Exists(native))
                    native = Directory.EnumerateFiles(directory)
                        .FirstOrDefault(file => string.Equals(Path.GetFileName(file), "model.blocks", StringComparison.OrdinalIgnoreCase));
                if (native != null)
                {
                    LoadBlocks(File.ReadAllBytes(native), warnings);
                    return true;
                }
                warnings.Add("Blocks mesh editing requires the original model.blocks file. Loaded the OBJ reference.");
            }
            catch (Exception ex)
            {
                m_LoadError = null;
                Debug.LogWarning($"[BlocksLoad] Unable to load the native companion for {objPath}: {ex.Message}");
                warnings.Add("The native Blocks companion could not be read. Loaded the OBJ reference.");
            }
            return false;
        }

        internal bool HasVoxSource => m_EditableVoxSource != null;

        internal RuntimeVoxDocument CreateEditableVoxDocument()
        {
            return m_EditableVoxSource == null
                ? null
                : RuntimeVoxDocument.FromBytes(m_EditableVoxSource);
        }

        // An embedded widget still needs an ordinary Model hierarchy to participate in
        // selection, batching, cloning, and widget geometry accounting. The path is only
        // a location label: the importer uses these bytes, not a Media Library file.
        internal static Model CreateEditableVoxModelFromBytes(
            byte[] voxBytes, string relativePath = null)
        {
            string modelPath = string.IsNullOrEmpty(relativePath)
                ? $"GeneratedVox_{Guid.NewGuid():N}.vox"
                : relativePath;
            var model = new Model(modelPath);
            var importer = new VoxImporter(voxBytes, sourceName: modelPath);
            var (root, warnings, collector) = importer.Import();
            model.m_ImportMaterialCollector = collector;
            model.CalcBoundsNonGltf(root);
            if (!model.EndCreatePrefab(root, warnings))
            {
                model.ReleaseFromCatalog();
                return null;
            }
            model.m_AllowExport = collector != null;
            model.SetEditableVoxSource(voxBytes);
            return model;
        }

        private void SetEditableVoxSource(byte[] source)
        {
            m_EditableVoxSource = source == null ? null : (byte[])source.Clone();
        }

        private void Init()
        {
            m_SplitMeshPaths = new List<string>();
            m_NotSplittableMeshPaths = new List<string>();
            m_AppliedMeshSplits = new HashSet<string>();
        }

        /// Only allowed if AllowExport = true
        public IExportableMaterial GetExportableMaterial(Material material)
        {
            EnsureCollectorExists(); // TODO Remove this and thus probably remove AssignMaterialsToCollector
            return m_ImportMaterialCollector.GetExportableMaterial(material);
        }

        // Local FBX path references depend on the hierarchy produced by the importer.
        internal bool? LegacyFbx { get; set; }

        // Constructor for local models i.e. Media Library assets
        public Model(string relativePath)
        {
            m_Location = Location.File(relativePath);
            Init();
        }

        // Generated model support ported from the 3D Shapes branch.
        public Model(Location location)
        {
            m_Location = location;
            Init();
        }

        // Constructor for remote models i.e. Icosa Gallery assets
        public Model(string assetId, string path, VrAssetFormat galleryFormat = VrAssetFormat.Unknown,
            string assetFormat = null)
        {
            m_Location = Location.IcosaAsset(assetId, path);
            // A pending gallery model has no path yet, but must retain its requested representation.
            AssetFormat = assetFormat ?? (galleryFormat == VrAssetFormat.Unknown ? null : galleryFormat.ToString());
            GalleryFormat = AssetFormat == null ? GetGalleryFormat(path) :
                TryParseGalleryFormat(AssetFormat, out var parsed) ? parsed : VrAssetFormat.Unknown;
            Init();
        }

        public static bool TryParseGalleryFormat(string name, out VrAssetFormat format)
        {
            if (Enum.TryParse(name, out format) && name == format.ToString())
            {
                switch (format)
                {
                    case VrAssetFormat.GLTF:
                    case VrAssetFormat.GLTF2:
                    case VrAssetFormat.OBJ:
                    case VrAssetFormat.OBJ_NGON:
                    case VrAssetFormat.PLY:
                    case VrAssetFormat.VOX:
                    case VrAssetFormat.IMM:
                        return true;
                }
            }
            format = VrAssetFormat.Unknown;
            return false;
        }

        // Legacy disk caches did not record the service's format identifier.
        internal static VrAssetFormat GetGalleryFormat(string path)
        {
            switch (Path.GetExtension(path)?.ToLowerInvariant())
            {
                case ".imm": return VrAssetFormat.IMM;
                case ".vox": return VrAssetFormat.VOX;
                case ".gltf2": return VrAssetFormat.GLTF2;
                case ".gltf": return VrAssetFormat.GLTF;
                case ".glb": return VrAssetFormat.GLTF2;
                case ".obj": return VrAssetFormat.OBJ;
                case ".ply": return VrAssetFormat.PLY;
                default: return VrAssetFormat.Unknown;
            }
        }

        /// <summary>Creates a bounded template; each widget owns its native document separately.</summary>
        public static Model CreateNativeImm(string assetId, string path, Bounds bounds)
        {
            var model = assetId == null ? new Model(path) : new Model(assetId, path, VrAssetFormat.IMM);
            model.CreateNativeImmPrefab(bounds);
            return model;
        }

        internal void CreateNativeImmPrefab(Bounds bounds)
        {
            var size = bounds.size;
            if (!IsFinite(bounds.center) || !IsFinite(size) ||
                size.x < 0 || size.y < 0 || size.z < 0 || Mathf.Max(size.x, Mathf.Max(size.y, size.z)) <= Mathf.Epsilon)
                throw new ArgumentException("IMM document has no usable bounds", nameof(bounds));

            m_MeshBounds = bounds;
            var root = new GameObject("Native IMM reference template");
            root.SetActive(false);
            if (!EndCreatePrefab(root, new List<string>()))
                throw new InvalidOperationException("Could not create IMM reference template");
        }

        private static bool IsFinite(Vector3 value) =>
            !float.IsNaN(value.x) && !float.IsInfinity(value.x) &&
            !float.IsNaN(value.y) && !float.IsInfinity(value.y) &&
            !float.IsNaN(value.z) && !float.IsInfinity(value.z);

        public Location GetLocation() { return m_Location; }

        internal void AcquireUsage()
        {
            m_UsageCount++;
        }

        internal void ReleaseUsage()
        {
            Debug.Assert(m_UsageCount > 0, $"Model usage count underflow for {m_Location}.");
            if (m_UsageCount <= 0)
            {
                return;
            }

            m_UsageCount--;
            if (m_UsageCount == 0 && m_CatalogOwnershipReleased)
            {
                UnloadModel();
            }
        }

        internal void ReleaseFromCatalog()
        {
            m_CatalogOwnershipReleased = true;
            if (m_UsageCount == 0)
            {
                UnloadModel();
            }
            // Otherwise retain the inactive owner hierarchy. Active widgets borrow its
            // procedural meshes and runtime splat asset, and may still consult it for
            // operations such as breaking a model apart. The final ReleaseUsage unloads it.
        }

        /// A helper class which allows import to run I/O on a background thread before producing Unity
        /// GameObject(s). Usage:
        ///   BeginAsyncLoad()
        ///   TryEndAsyncLoad()   repeat until it returns true; a bit of work is done each time(*)
        ///   CancelAsyncLoad()   if you give up waiting for it to return true
        ///
        /// (*) Although the caller appears to have the responsibility of a scheduler, ModelBuilder
        /// actually implements its own rate-limiting. After a set number of calls to TryEndAsyncLoad
        /// in one frame (whether on one or many objects), further calls will be very fast no-ops.
        /// So the caller can be (should be) a naive, performance-unaware scheduler that creates and
        /// pumps as many ModelBuilders as it likes.
        ///
        /// However, note that this does not apply to the background-thread work. Nothing managages
        /// that, so if N ModelBuilders are instantiated, N background threads will start running
        /// and competing with each other. Your implementation may want to restrict that work to I/O.
        abstract class ModelBuilder
        {
            protected string m_localPath;
            private Future<IDisposable> m_stateReader;
            private IEnumerator<Null> m_meshEnumerator;
            private ImportMaterialCollector m_ImportMaterialCollector;
            private GameObject m_root;

            /// In the current implementation:
            /// Before the first call to TryEndAsyncLoad, do not look at IsValid.
            /// After the first call to TryEndAsyncLoad, IsValid is always true.
            ///
            /// TODO: semantics of IsValid = false are unclear and DoUnityThreadWork looks buggy
            /// It's unclear if the intent is that the user should continue calling TryEndAsyncLoad
            /// until it returns true, or if they should stop calling TryEndAsyncLoad. etc. Probably
            /// we should remove this.
            public bool IsValid
            {
                get;
                protected set;
            }

            public ModelBuilder(string localPath)
            {
                m_localPath = localPath;
                IsValid = false;
            }

            public void BeginAsyncLoad()
            {
                if (m_stateReader != null)
                {
                    throw new ApplicationException("BeginImport should only be called once.");
                }

                m_stateReader = new Future<IDisposable>(DoBackgroundThreadWork, id => id.Dispose());
            }

            public void CancelAsyncLoad()
            {
                // If we have already created a mesh, we need to destroy it and the gameobject it is on so
                // that we don't leave it orphaned in the heirarchy, and we don't leak meshes.
                if (m_root != null)
                {
                    foreach (var mesh in m_root.GetComponentsInChildren<MeshFilter>()
                        .Select(x => x.sharedMesh))
                    {
                        UObject.Destroy(mesh);
                    }
                    UObject.Destroy(m_root);
                    m_root = null;
                }
                m_stateReader.Close();
            }

            /// Returns:
            ///   bool - false if incomplete, true upon successful completion.
            ///   GameObject - caller should check output GameObject to determine success.
            ///   ImportMaterialCollector - non-null upon successful completion.
            /// Raises an exception on unsuccessful completion.
            public bool TryEndAsyncLoad(out GameObject root,
                                        out ImportMaterialCollector importMaterialCollector)
            {
                // Three things happen in this function.
                // 1: It waits to try and get the result of reading the model on a background thread
                // 2: It checks the rate limiter to make sure we don't have too many of these going on at once.
                // 3: It enumerates through, creating meshes for the model. These are time-limited so that
                //    it will stop if it has taken too long in a single frame.
                root = null;
                importMaterialCollector = null;
                if (m_meshEnumerator == null)
                {
                    IDisposable state;
                    if (!m_stateReader.TryGetResult(out state)) { return false; }

                    IEnumerable<Null> enumerable;
                    m_root = DoUnityThreadWork(state, out enumerable, out m_ImportMaterialCollector);
                    // TODO: Possible bugs if DoUnityThreadWork ever did fail:
                    // We assume the invariant that (root == null) == (IsValid == false)
                    // We assume the invariant that m_ImportMaterialCollector != null
                    // We don't dispose the GameObject or the enumerable
                    // If the user calls TryEndAsyncLoad again we might try to call DoUnityThreadWork again
                    if (m_root == null)
                    {
                        return false;
                    }
                    m_ImportMaterialCollector = new ImportMaterialCollector(
                        Path.GetDirectoryName(m_localPath),
                        uniqueSeed: m_localPath
                    );
                    m_meshEnumerator = enumerable.GetEnumerator();
                    m_root.SetActive(false);
                }
                // Yield until the limiter unblocks.
                // Multiple calls to TryGetResult above are harmless.
                if (sm_Limiter.IsBlocked())
                {
                    return false;
                }

                // Finish constructing the actual game object.
                Stopwatch stopwatch = new Stopwatch();
                stopwatch.Start();
                long numTicks = (long)((Stopwatch.Frequency * kMeshMsPerFrame) / 1000);
                while (true)
                {
                    if (!m_meshEnumerator.MoveNext())
                    {
                        m_root.SetActive(true);
                        root = m_root;
                        importMaterialCollector = m_ImportMaterialCollector;
                        stopwatch.Stop();
                        return true;
                    }
                    if (stopwatch.ElapsedTicks > numTicks)
                    {
                        stopwatch.Stop();
                        return false;
                    }
                }
            }

            // Performs whatever of the import process that can happen on a non-Unity thread.
            // Returns:
            //   disposable - passed to DoUnityThreadWork, or disposed of if the load is canceled.
            protected abstract IDisposable DoBackgroundThreadWork();

            // Performs whatever portion of the import process that is left.
            //
            // Pass:
            //   state - the value returned from DoBackgroundThreadWork. Ownership is transferred;
            //     callee is responsible for Disposing it.
            // Returns:
            //   GameObject - the root of the object hierarchy.
            //   ImportMaterialCollector - the materials that were created, and info about them
            //   IEnumerable<Null> - a coroutine that will be pumped to completion
            protected abstract GameObject DoUnityThreadWork(
                IDisposable state,
                out IEnumerable<Null> meshCreator,
                out ImportMaterialCollector importMaterialCollector);
        }

        /// The glTF ModelBuilder.
        class GltfModelBuilder : ModelBuilder
        {
            private readonly bool m_useThreadedImageLoad;
            private readonly bool m_fromIcosa;

            public GltfModelBuilder(Location location, bool useThreadedImageLoad)
                : base(location.AbsolutePath)
            {
                m_useThreadedImageLoad = useThreadedImageLoad;
                m_fromIcosa = (location.GetLocationType() == Location.Type.IcosaAssetId);
            }

            protected override IDisposable DoBackgroundThreadWork()
            {
                var loader = new TiltBrushUriLoader(
                    m_localPath, Path.GetDirectoryName(m_localPath), m_useThreadedImageLoad);
                var options = m_fromIcosa ? kPolyGltfImportOptions : kGltfImportOptions;
                if (m_fromIcosa)
                {
                    return ImportGltf.BeginImport(m_localPath, loader, options);
                }
                return new NewGltfImporter.ImportState(AxisConvention.kGltf2);
            }

            protected override GameObject DoUnityThreadWork(IDisposable state__,
                                                            out IEnumerable<Null> meshEnumerable,
                                                            out ImportMaterialCollector
                                                                importMaterialCollector)
            {
                GameObject rootObject = null;
                if (m_fromIcosa)
                {
                    var state = state__ as ImportGltf.ImportState;
                    if (state != null)
                    {
                        string assetLocation = Path.GetDirectoryName(m_localPath);
                        // EndImport doesn't try to use the loadImages functionality of UriLoader anyway.
                        // It knows it's on the main thread, so chooses to use Unity's fast loading.
                        var loader = new TiltBrushUriLoader(m_localPath, assetLocation, loadImages: false);
                        ImportGltf.GltfImportResult result =
                            ImportGltf.EndImport(
                                state, loader,
                                new ImportMaterialCollector(assetLocation, uniqueSeed: m_localPath),
                                out meshEnumerable);

                        if (result != null)
                        {
                            rootObject = result.root;
                            importMaterialCollector = (ImportMaterialCollector)result.materialCollector;
                        }
                    }
                    IsValid = rootObject != null;
                    meshEnumerable = null;
                    importMaterialCollector = null;
                    return rootObject;
                }
                else
                {
                    meshEnumerable = null;
                    importMaterialCollector = null;
                    using (IDisposable state_ = state__)
                    {
                        var state = state_ as NewGltfImporter.ImportState;
                        if (state != null)
                        {
                            string assetLocation = Path.GetDirectoryName(m_localPath);
                            // EndImport doesn't try to use the loadImages functionality of UriLoader anyway.
                            // It knows it's on the main thread, so chooses to use Unity's fast loading.
                            rootObject = state.root;
                            importMaterialCollector = new ImportMaterialCollector(assetLocation, uniqueSeed: m_localPath);
                        }
                    }
                    IsValid = rootObject != null;
                    return rootObject;
                }
            }
        } // GltfModelBuilder

        // Untested. Not used as we aren't using the async path currently
        // I sketched out an implementation before realizing this
        // so keeping it here for reference.
        class ObjModelBuilder : ModelBuilder
        {
            private readonly bool m_useThreadedImageLoad;
            private readonly bool m_fromIcosa;

            public ObjModelBuilder(Location location, bool useThreadedImageLoad)
                : base(location.AbsolutePath)
            {
                m_useThreadedImageLoad = useThreadedImageLoad;
                m_fromIcosa = (location.GetLocationType() == Location.Type.IcosaAssetId);
            }

            class DummyDisposable : IDisposable
            {
                public void Dispose() { }
            }

            protected override IDisposable DoBackgroundThreadWork()
            {
                return new DummyDisposable();
            }

            protected override GameObject DoUnityThreadWork(IDisposable state__,
                                                            out IEnumerable<Null> meshEnumerable,
                                                            out ImportMaterialCollector
                                                                importMaterialCollector)
            {
                GameObject rootObject = new GameObject("ImportedObjModel");
                var objLoader = rootObject.AddComponent<OBJ>();
                objLoader.BeginLoad(m_localPath);
                meshEnumerable = null;
                importMaterialCollector = null;
                string assetLocation = Path.GetDirectoryName(m_localPath);
                importMaterialCollector = new ImportMaterialCollector(assetLocation, uniqueSeed: m_localPath);
                IsValid = rootObject != null;
                return rootObject;
            }
        }

        GameObject LoadUsd(List<string> warnings)
        {
#if USD_SUPPORTED
            return ImportUsd.Import(m_Location.AbsolutePath, out warnings);
#else
            m_LoadError = new LoadError("usd not supported");
            return null;
#endif
        }

        GameObject LoadPly(List<string> warningsOut)
        {

            try
            {
                var reader = new PlyReader(m_Location.AbsolutePath);
                var (gameObject, warnings, collector) = reader.Import();
                warningsOut.AddRange(warnings);
                m_ImportMaterialCollector = collector;
                m_AllowExport = (m_ImportMaterialCollector != null);
                return gameObject;
            }
            catch (Exception ex)
            {
                m_LoadError = new LoadError("Invalid data", ex.Message);
                m_AllowExport = false;
                Debug.LogException(ex);
                return null;
            }
        }

        static bool IsGsplatPly(string path)
        {
            bool hasColor = false;
            bool hasOpacity = false;
            bool hasScale = false;
            bool hasRotation = false;

            using (var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var reader = new StreamReader(stream))
            {
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    if (line == "end_header")
                    {
                        break;
                    }

                    string[] tokens = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                    if (tokens.Length != 3 || tokens[0] != "property")
                    {
                        continue;
                    }

                    switch (tokens[2])
                    {
                        case "f_dc_0":
                            hasColor = true;
                            break;
                        case "opacity":
                            hasOpacity = true;
                            break;
                        case "scale_0":
                            hasScale = true;
                            break;
                        case "rot_0":
                            hasRotation = true;
                            break;
                    }
                }
            }

            return hasColor && hasOpacity && hasScale && hasRotation;
        }

        GameObject LoadGsplat(List<string> warningsOut)
        {
            GsplatAsset asset = null;
            GameObject root = null;
            try
            {
                string path = m_Location.AbsolutePath;
                string ext = m_Location.Extension;
                SourceCoordinates sourceCoordinates = GetGsplatSourceCoordinates(ext);
                asset = GsplatRuntimeLoader.LoadFile(
                    path,
                    Gsplat.CompressionMode.Spark,
                    sourceCoordinates,
                    filter: App.UserConfig.Splats.CreateImportFilter());

                root = new GameObject("ImportedGsplatRoot");
                GameObject rendererObject = new GameObject(Path.GetFileNameWithoutExtension(path));
                rendererObject.transform.SetParent(root.transform, false);

                var gsplatRenderer = rendererObject.AddComponent<GsplatRenderer>();
                gsplatRenderer.GsplatAsset = asset;
                gsplatRenderer.SHDegree = asset.SHBands;
                gsplatRenderer.AsyncUpload = true;
                gsplatRenderer.RenderBeforeUploadComplete = false;
                gsplatRenderer.GammaToLinear = QualitySettings.activeColorSpace == ColorSpace.Linear;
                App.UserConfig.Splats.ApplyTo(gsplatRenderer, GsplatSettings.Instance);

                var collider = rendererObject.AddComponent<BoxCollider>();
                collider.center = asset.Bounds.center;
                collider.size = asset.Bounds.size;

                warningsOut.Add(
                    "Gaussian splat models are viewable in Open Brush, but are not exportable as mesh geometry.");
                IsGsplatModel = true;
                m_AllowExport = false;
                return root;
            }
            catch (Exception ex)
            {
                if (root != null)
                {
                    UObject.Destroy(root);
                }
                DestroyRuntimeGsplatAsset(asset);
                m_LoadError = new LoadError("Invalid data", ex.Message);
                m_AllowExport = false;
                Debug.LogException(ex);
                return null;
            }
        }

        private static SourceCoordinates GetGsplatSourceCoordinates(string extension)
        {
            return extension == ".sog" ? SourceCoordinates.RDB : SourceCoordinates.RUB;
        }

        private void FinishGsplatLoad(GameObject root, List<string> warnings)
        {
            if (root == null)
            {
                DisplayWarnings(warnings);
                return;
            }

            GsplatAsset asset = root
                .GetComponentInChildren<GsplatRenderer>(includeInactive: true)?.GsplatAsset;
            try
            {
                CalcBoundsNonGltf(root);
                EndCreatePrefab(root, warnings);
            }
            catch (Exception ex)
            {
                if (m_ModelParent == root.transform)
                {
                    m_ModelParent = null;
                    m_OwnedGsplatAsset = null;
                }
                UObject.Destroy(root);
                DestroyRuntimeGsplatAsset(asset);
                IsGsplatModel = false;
                m_Valid = false;
                m_LoadError = new LoadError("Invalid data", ex.Message);
                m_AllowExport = false;
                Debug.LogException(ex);
            }
        }

        GameObject LoadVox(List<string> warningsOut)
        {
            SetEditableVoxSource(null);
            try
            {
                // Default to optimized mode with face culling
                var reader = new VoxImporter(m_Location.AbsolutePath, VoxImporter.MeshMode.Optimized);
                var (gameObject, warnings, collector) = reader.Import();
                warningsOut.AddRange(warnings);
                m_ImportMaterialCollector = collector;
                m_AllowExport = (m_ImportMaterialCollector != null);
                SetEditableVoxSource(reader.CopySourceBytes());
                return gameObject;
            }
            catch (Exception ex)
            {
                m_LoadError = new LoadError("Invalid data", ex.Message);
                m_AllowExport = false;
                Debug.LogException(ex);
                return null;
            }
        }

        GameObject LoadSvg(List<string> warningsOut, out SVGParser.SceneInfo sceneInfo)
        {
            try
            {
                var reader = new SvgMeshReader(m_Location.AbsolutePath);
                var (gameObject, warnings, collector, si) = reader.Import();
                sceneInfo = si;
                warningsOut.AddRange(warnings);
                m_ImportMaterialCollector = collector;
                m_AllowExport = (m_ImportMaterialCollector != null);
                return gameObject;
            }
            catch (Exception ex)
            {
                m_LoadError = new LoadError("Invalid data", ex.Message);
                m_AllowExport = false;
                Debug.LogException(ex);
                sceneInfo = new SVGParser.SceneInfo();
                return null;
            }
        }

        async Task<GameObject> LoadObj()
        {
            try
            {
                GameObject gameObject = new GameObject("ImportedObjRoot");
                var objLoader = gameObject.AddComponent<OBJ>();
                await objLoader.BeginLoadAsync(m_Location.AbsolutePath);
                string assetLocation = Path.GetDirectoryName(m_Location.AbsolutePath);
                gameObject.transform.localScale = Vector3.one * 10f; // Match the scale of the legacy obj importer
                m_ImportMaterialCollector = new ImportMaterialCollector(assetLocation, uniqueSeed: m_Location.AbsolutePath);
                m_AllowExport = (m_ImportMaterialCollector != null);
                // m_Valid = true;
                GameObject parent = new GameObject("ImportedObjParent");
                gameObject.transform.SetParent(parent.transform, true);

                // Apply unique naming during import (matching GLTF EnsureUniquePathsImport plugin behavior)
                // This ensures OBJ files have unique node names immediately after loading
                // Note: Apply to gameObject, not parent, since the OBJ hierarchy is under gameObject
                GenerateUniqueNames(gameObject.transform);
                return parent;
            }
            catch (Exception ex)
            {
                m_LoadError = new LoadError("Invalid data", ex.Message);
                m_AllowExport = false;
                Debug.LogException(ex);
                return null;
            }
        }

        /// Load enabled Assimp formats, retaining the SDK fallback for existing FBX/OBJ paths.
        GameObject LoadAssimpOrFbx(List<string> warningsOut)
        {
            try
            {
                (GameObject gameObject, List<string> warnings, ImportMaterialCollector collector) result;
                string extension = Path.GetExtension(m_Location.AbsolutePath).ToLowerInvariant();
                if (LegacyFbx != true && AssimpImportScene.SupportsExtension(extension))
                {
                    result = new AssimpModelReader(m_Location.AbsolutePath).Import();
                    if (extension == ".fbx") LegacyFbx = false;
                }
#if FBX_SUPPORTED
                else if (extension == ".fbx" || extension == ".obj")
                {
                    result = new FbxReader(m_Location.AbsolutePath).Import();
                    if (extension == ".fbx") LegacyFbx = true;
                }
#endif
                else
                {
                    m_LoadError = new LoadError($"{extension} import is unavailable on this platform");
                    return null;
                }
                var (gameObject, warnings, collector) = result;
                warningsOut.AddRange(warnings);
                m_ImportMaterialCollector = collector;
                m_AllowExport = (m_ImportMaterialCollector != null);
                return gameObject;
            }
            catch (Exception ex)
            {
                m_LoadError = new LoadError("Invalid data", ex.Message);
                m_AllowExport = false;
                Debug.LogException(ex);
                return null;
            }
        }

        async Task LoadGltf(List<string> warnings)
        {
            string localPath = m_Location.AbsolutePath;
            string assetLocation = Path.GetDirectoryName(localPath);
            try
            {
                Task t = NewGltfImporter.StartSyncImport(
                    localPath,
                    assetLocation,
                    this,
                    warnings
                );
                m_AllowExport = true;
                await t;
            }
            catch (Exception ex)
            {
                m_AllowExport = false;
                m_LoadError = new LoadError("Invalid data", ex.Message);
                Debug.LogException(ex);
            }
        }

        private ModelBuilder m_builder;

        public void CancelLoadModelAsync()
        {
            if (m_builder != null)
            {
                m_builder.CancelAsyncLoad();
                m_builder = null;
            }
        }

        /// Threaded image loading is slower, but won't block the main thread.
        /// If you're running in compositor and don't care about hitching, better to turn it off.
        public void LoadModelAsync(bool useThreadedImageLoad)
        {
            if (m_builder != null)
            {
                throw new ApplicationException("Load in progress");
            }

            bool allowUsd = false;
#if USD_SUPPORTED
            allowUsd = true;
#endif

            // Experimental usd loading.
            if (allowUsd &&
                m_Location.GetLocationType() == Location.Type.LocalFile &&
                m_Location.Extension == ".usd")
            {
                throw new NotImplementedException();
            }

            if (m_Location.GetLocationType() == Location.Type.IcosaAssetId)
            {
                if (m_Location.Extension is ".gltf" or ".gltf2" or ".glb" or ".vrm" or ".vrma")
                {
                    m_builder = new GltfModelBuilder(m_Location, useThreadedImageLoad);
                }
                else if (m_Location.Extension == ".obj")
                {
                    m_builder = new ObjModelBuilder(m_Location, useThreadedImageLoad);
                }
                else
                {
                    throw new NotImplementedException($"Unsupported format {m_Location.Extension}");
                }
            }
            else
            {
                // Assume local files load with the FbxReader.
                throw new NotImplementedException();
            }

            m_builder.BeginAsyncLoad();
        }

        public bool IsLoading()
        {
            return m_builder != null;
        }

        /// For use in conjunction with LoadModelAsync(), returns true when the async load is complete,
        /// false while still loading.
        ///
        /// Throws if called after async load is complete or before async load started.
        /// When this returns, the Model will be either Valid, or LoadError will be set.
        public bool TryLoadModel()
        {
            GameObject go = null;
            bool isValid = false;
            LoadError? error = null;
            try
            {
                if (!m_builder.TryEndAsyncLoad(out go, out m_ImportMaterialCollector))
                {
                    return false;
                }
                isValid = m_builder.IsValid;
            }
            catch (ObjectDisposedException ex)
            {
                // This is a bad exception, it means we closed the future before calling TryGetModel.
                error = new LoadError("Internal error", ex.Message);
                Debug.LogException(ex);
            }
            catch (FutureFailed ex)
            {
                // Something went wrong in the glTF loader on the background thread.
                error = new LoadError("Invalid data", ex.InnerException?.Message);
                Debug.LogException(ex);
                // TODO: Temporary, for b/139759540 and b/134430318
                // Leave the other exception alone so our analytics get the aggregated results.
                Debug.LogException(
                    new Exception(string.Format("Failed loading model {0}", m_Location), ex));
            }

            m_builder = null;

            if (!isValid)
            {
                m_LoadError = error ?? new LoadError("Unexpected Failure");
            }
            else
            {
                m_AllowExport = go != null;
                _ = StartCreatePrefab(go);
            }

            AssignMaterialsToCollector(m_ImportMaterialCollector);

            // Even if an exception occurs above, return true because the return value indicates async load
            // is complete.
            return true;
        }

        public async Task LoadModelAsync()
        {
            Task t = StartCreatePrefab(null);
            await t;
        }

        internal Task LoadLegacyBlocksObjAsync() => StartCreatePrefab(null, preferBlocksCompanion: false);

        public void LoadModel()
        {
            _ = StartCreatePrefab(null);
        }

        public void LoadEditableModel(GameObject go)
        {
            if (go == null) { throw new ArgumentNullException(nameof(go)); }
            InitializeGeneratedModel();
            AdoptModelHierarchy(go, new List<string>());
        }

        private void InitializeGeneratedModel()
        {
            if (!m_Location.IsGenerated()) { return; }
            m_AllowExport = true;
            m_ImportMaterialCollector = new ImportMaterialCollector("generated", m_Location.ToString());
        }

        private void AdoptModelHierarchy(GameObject go, List<string> warnings)
        {
            CalcBoundsNonGltf(go);
            EndCreatePrefab(go, warnings);
        }

        /// Either synchronously load a GameObject hierarchy and convert it to a "prefab"
        /// or take a previously (probably asynchronously-loaded) GameObject hierarchy and do the same.
        ///
        /// Sets m_ModelParent and m_MeshBounds.
        ///
        /// Requirements for the passed GameObject:
        /// - Its transform is identity
        /// - Every visible mesh also has a BoxCollider
        /// - Every BoxCollider also has a visible mesh
        private async Task StartCreatePrefab(GameObject go, bool preferBlocksCompanion = true)
        {
            if (m_Valid && !m_Location.IsGenerated())
            {
                // This case is handled properly but it seems wasteful.
                Debug.LogWarning($"Replacing already-loaded {m_Location}: did you mean to?");
            }

            List<string> warnings = new List<string>();

            InitializeGeneratedModel();

            // If we weren't provided a GameObject, construct one now.
            if (go == null)
            {
                m_AllowExport = false;
                BlocksSource = null;
                // TODO: if it's not already null, why did we get here? Probably want to check for error
                // and bail at a higher level, and require as a precondition that error == null
                m_LoadError = null;
                IsGsplatModel = false;
                bool isLocal = m_Location.GetLocationType() == Location.Type.LocalFile;

                string ext = m_Location.Extension;
                if (isLocal && preferBlocksCompanion && ext == ".obj" && TryLoadBlocksCompanion(warnings)) return;
                if (isLocal && ext is ".usd" or ".usda" or ".usdc")
                {
                    // Experimental usd loading.
                    go = LoadUsd(warnings);
                    CalcBoundsNonGltf(go);
                    EndCreatePrefab(go, warnings);
                }
                else if (ext == ".imm")
                {
                    if (!await NativeImmReference.LoadModelAsync(this))
                        m_LoadError = new LoadError("Could not load IMM reference", m_Location.AbsolutePath);
                }
                else if (ext is ".gltf" or ".gltf2" or ".glb" or ".vrm" or ".vrma")
                {
                    Task t = LoadGltf(warnings);
                    await t;
                }
#if FBX_SUPPORTED
                // Allow users to force the old OBJ loader.
                // Currently - always use the legacy OBJ loader for local files.
                // This is to ensure we don't change the behavior of existing sketches
                else if (ext == ".obj" && (!App.UserConfig.Import.UseLegacyObjForIcosa || isLocal))
#else
                // Always use the new loader when FBX SDK is not supported.
                else if (ext == ".obj")
#endif
                {
                    go = await LoadObj();
                    CalcBoundsNonGltf(go);
                    EndCreatePrefab(go, warnings);
                }
                else if (ext == ".bvh")
                {
                    try
                    {
                        go = RigMotionReader.ImportBvh(m_Location.AbsolutePath);
                        CalcBoundsNonGltf(go);
                        EndCreatePrefab(go, warnings);
                    }
                    catch (Exception e)
                    {
                        m_LoadError = new LoadError("Invalid BVH", e.Message);
                    }
                }
                else if (ext == ".fbx" || ext == ".obj" || ext == ".3ds" || ext == ".stl")
                {
                    go = LoadAssimpOrFbx(warnings);
                    CalcBoundsNonGltf(go);
                    EndCreatePrefab(go, warnings);
                }
                else if (ext == ".ply")
                {
                    bool isGsplatPly = IsGsplatPly(m_Location.AbsolutePath);
                    go = isGsplatPly ? LoadGsplat(warnings) : LoadPly(warnings);
                    if (isGsplatPly)
                    {
                        FinishGsplatLoad(go, warnings);
                    }
                    else
                    {
                        CalcBoundsNonGltf(go);
                        EndCreatePrefab(go, warnings);
                    }
                }
                else if (ext == ".spz" || ext == ".sog")
                {
                    go = LoadGsplat(warnings);
                    FinishGsplatLoad(go, warnings);
                }
                else if (ext == ".blocks")
                {
                    try
                    {
                        LoadBlocks(File.ReadAllBytes(m_Location.AbsolutePath), warnings);
                    }
                    catch (Exception ex)
                    {
                        m_LoadError = new LoadError("Invalid Blocks model", ex.Message);
                        m_AllowExport = false;
                        Debug.LogException(ex);
                    }
                }
                else if (ext == ".vox")
                {
                    go = LoadVox(warnings);
                    CalcBoundsNonGltf(go);
                    EndCreatePrefab(go, warnings);
                }
                else if (ext == ".svg")
                {
                    go = LoadSvg(warnings, out SVGParser.SceneInfo sceneInfo);
                    SvgSceneInfo = sceneInfo;
                    CalcBoundsNonGltf(go);
                    EndCreatePrefab(go, warnings);
                }
                else
                {
                    m_LoadError = new LoadError("Unknown format", ext);
                }
            }
            else
            {
                AdoptModelHierarchy(go, warnings);
            }

        }

        public void CalcBoundsGltf(GameObject go)
        {
            if (go.TryGetComponent<StandaloneRig>(out var rig))
            {
                m_MeshBounds = rig.Bounds;
                return;
            }
            Bounds b = new Bounds();
            bool first = true;
            var boundsList = go.GetComponentsInChildren<MeshRenderer>().Select(x => x.bounds).ToList();
            var skinnedMeshRenderers = go.GetComponentsInChildren<SkinnedMeshRenderer>();
            boundsList.AddRange(skinnedMeshRenderers.Select(x => x.bounds));
            foreach (Bounds bounds in boundsList)
            {
                if (first)
                {
                    b = bounds;
                    first = false;
                }
                else
                {
                    b.Encapsulate(bounds);
                }
            }
            m_MeshBounds = b;
            if (first)
            {
                // There was no geometry
                Debug.LogErrorFormat("No usable geometry in model. LoadModel({0})", go.name);
            }
        }

        private void CalcBoundsNonGltf(GameObject go)
        {
            if (!go) return;
            if (go.TryGetComponent<StandaloneRig>(out var rig))
            {
                m_MeshBounds = rig.Bounds;
                return;
            }
            // TODO: this list of colliders is assumed to match the modelScript.m_MeshChildren array
            // This should be enforced.

            // bc.bounds is world-space; therefore this calculation requires that
            // go.transform be identity
            Debug.Assert(Coords.AsGlobal[go.transform] == TrTransform.identity);
            Bounds b = new Bounds();
            bool first = true;
            foreach (BoxCollider bc in go.GetComponentsInChildren<BoxCollider>(includeInactive: true))
            {
                // Collider.bounds is empty on inactive objects. Transform the local box
                // explicitly so hidden VOX instances still contribute import bounds.
                Transform colliderTransform = bc.transform;
                Vector3 localExtents = bc.size * 0.5f;
                Vector3 x = colliderTransform.TransformVector(new Vector3(localExtents.x, 0, 0));
                Vector3 y = colliderTransform.TransformVector(new Vector3(0, localExtents.y, 0));
                Vector3 z = colliderTransform.TransformVector(new Vector3(0, 0, localExtents.z));
                Vector3 worldExtents = new Vector3(
                    Mathf.Abs(x.x) + Mathf.Abs(y.x) + Mathf.Abs(z.x),
                    Mathf.Abs(x.y) + Mathf.Abs(y.y) + Mathf.Abs(z.y),
                    Mathf.Abs(x.z) + Mathf.Abs(y.z) + Mathf.Abs(z.z));
                var colliderBounds = new Bounds(colliderTransform.TransformPoint(bc.center), 2f * worldExtents);
                if (first)
                {
                    b = colliderBounds;
                    first = false;
                }
                else
                {
                    b.Encapsulate(colliderBounds);
                }
                UnityEngine.Object.Destroy(bc);
            }
            m_MeshBounds = b;
            if (first)
            {
                // There was no geometry
                Debug.LogErrorFormat("No usable geometry in model. LoadModel({0})", go.name);
            }
        }

        public bool EndCreatePrefab(GameObject go, List<string> warnings)
        {
            if (go == null)
            {
                m_LoadError = m_LoadError ?? new LoadError("Bad data");
                DisplayWarnings(warnings);
                return false;
            }

            float maxSide = Mathf.Max(m_MeshBounds.size.x,
                Mathf.Max(m_MeshBounds.size.y, m_MeshBounds.size.z));
            if (maxSide <= Mathf.Epsilon)
            {
                m_Valid = false;
                m_LoadError = new LoadError("No usable geometry");
                UObject.Destroy(go);
                DisplayWarnings(warnings);
                return false;
            }

            GsplatAsset newOwnedGsplatAsset = go
                .GetComponentInChildren<GsplatRenderer>(includeInactive: true)?.GsplatAsset;

            // Adopt the GameObject
            go.name = m_Location.ToString();
            go.AddComponent<ObjModelScript>().UpdateAllMeshChildren();
            go.SetActive(false);
            if (m_ModelParent != null)
            {
                UnityEngine.Object.Destroy(m_ModelParent.gameObject);
            }
            DestroyRuntimeGsplatAsset(m_OwnedGsplatAsset);
            m_OwnedGsplatAsset = newOwnedGsplatAsset;
            m_ModelParent = go.transform;

            // For glTF format models, we will have already done this via the import plugin
            // It's safe to run for all formats as it checks for existing suffixes
            // For a small performance improvement on deep hierarchies
            // we could skip this for glTF models
            GenerateUniqueNames(m_ModelParent);

            // Clear the applied splits tracker since we have a new hierarchy
            // This ensures splits are re-applied when models are reloaded
            if (m_AppliedMeshSplits != null)
            {
                m_AppliedMeshSplits.Clear();
            }

            if (m_SplitMeshPaths != null && m_SplitMeshPaths.Count > 0)
            {
                InitMeshSplits();
            }

            // !!! Add to material dictionary here?
            m_Valid = true;
            EnsureCollectorExists();
            // TODO We are probably calling the following too many times on import
            // However the code paths have become a bit convoluted so err on the side of caution
            AssignMaterialsToCollector(m_ImportMaterialCollector);
            DisplayWarnings(warnings);
            return true;
        }

        // This method is called when the model has been loaded and the node tree is available
        // This method is necessary because (1) nodes in e.g glTF files don't need to have unique names
        // and (2) there's code in at least ModelWidget that searches for specific nodes using node names
        // 
        // CRITICAL: This logic must match EnsureUniquePathsImportContext exactly.
        // Both functions ensure unique node names using the same naming pattern and safety checks.
        // If you modify this function, you MUST update EnsureUniquePathsImportContext accordingly.
        internal static void GenerateUniqueNames(Transform rootNode)
        {
            void SetUniqueNameForNode(Transform node)
            {
                int index = 0;
                foreach (Transform child in node)
                {
                    string oldName = child.name;

                    // Skip renaming if already has our suffix (safety check - matches EnsureUniquePathsImportContext)
                    if (!System.Text.RegularExpressions.Regex.IsMatch(oldName, @"\[ob:\d+\]$"))
                    {
                        string newName = oldName + $"[ob:{index}]";
                        child.name = newName;
                    }
                    index++;
                    SetUniqueNameForNode(child);
                }
            }
            SetUniqueNameForNode(rootNode);
        }

        public void UnloadModel()
        {
            if (m_builder != null)
            {
                m_builder.CancelAsyncLoad();
                m_builder = null;
            }
            m_Valid = false;
            m_LoadError = null;
            if (m_ModelParent != null)
            {
                // Procedurally created meshes need to be explicitly destroyed - you can't just destroy
                // the MeshFilter that references them.
                // Assimp instances share an explicit cache, including inactive
                // skinned meshes and clips. Its final borrower releases assets.
                if (m_ModelParent.GetComponent<AssimpModelResources>() == null)
                {
                    foreach (var mesh in m_ModelParent.GetComponentsInChildren<MeshFilter>()
                        .Select(x => x.sharedMesh))
                    {
                        if (mesh != GeneratedMesh) { UObject.Destroy(mesh); }
                    }
                }
                UObject.Destroy(m_ModelParent.gameObject);
                m_ModelParent = null;
            }
            SetGeneratedMesh(null);
            DestroyRuntimeGsplatAsset(m_OwnedGsplatAsset);
            m_OwnedGsplatAsset = null;
            foreach (var material in m_OwnedGeneratedMaterials) { UObject.Destroy(material); }
            m_OwnedGeneratedMaterials.Clear();
            BlocksFinishes = null;
            SetEditableVoxSource(null);
            BlocksSource = null;
            m_AppliedMeshSplits?.Clear();
        }

        private static void DestroyRuntimeGsplatAsset(GsplatAsset asset)
        {
            if (asset == null)
            {
                return;
            }

            if (Application.isPlaying)
            {
                UObject.Destroy(asset);
            }
            else
            {
                UObject.DestroyImmediate(asset);
            }
        }

        /// Resets this.Error and tries to load the model again.
        /// Pass the reason the Model is being pulled into memory, for logging purposes.
        ///
        /// When this coroutine terminates, you are guaranteed that m_Valid == true
        /// or m_LoadError != null.
        public IEnumerator LoadFullyCoroutine(string reason)
        {
            m_LoadError = null;
            var type = m_Location.GetLocationType();
            switch (type)
            {
                case Location.Type.LocalFile:
                    yield return OverlayManager.m_Instance.RunInCompositor(
                        OverlayType.LoadModel, LoadModel, 0.25f);
                    break;
                case Location.Type.IcosaAssetId:
                    App.IcosaAssetCatalog.RequestModelLoad(this, reason);
                    yield return null;
                    while (!m_Valid && !m_LoadError.HasValue)
                    {
                        yield return null;
                    }
                    break;
                default:
                    m_LoadError = new LoadError($"Unknown load type {type}");
                    break;
            }
        }

        private void DisplayWarnings(List<string> warnings)
        {
            if (warnings.Count > 0)
            {
                TiltBrush.ControllerConsoleScript.m_Instance.AddNewLine(
                    "Loading " + Path.GetFileName(m_Location.AbsolutePath), true);
                foreach (string warning in warnings)
                {
                    TiltBrush.ControllerConsoleScript.m_Instance.AddNewLine(
                        OutputWindowScript.GetShorterFileName(warning.Replace("/", @"\")), false);
                }
            }
        }

        public bool IsCached()
        {
            return m_Location.GetLocationType() == Location.Type.IcosaAssetId &&
                Directory.Exists(m_Location.AbsolutePath);
        }

        public void RefreshCache()
        {
            Directory.SetLastAccessTimeUtc(
                Path.GetDirectoryName(m_Location.AbsolutePath), System.DateTime.UtcNow);
        }

        // Returns all leaf meshes which are part of the model.
        // Analagous to ModelWidget.GetMeshes().
        // Do not mutate the return value.
        public MeshFilter[] GetMeshes()
        {
            if (!m_Valid)
            {
                throw new InvalidOperationException();
            }
            return m_ModelParent.GetComponent<ObjModelScript>().m_MeshChildren;
        }

        public string GetExportName()
        {
            switch (GetLocation().GetLocationType())
            {
                case Model.Location.Type.LocalFile:
                    return Path.GetFileNameWithoutExtension(RelativePath);
                case Model.Location.Type.IcosaAssetId:
                    return AssetId;
                case Model.Location.Type.Generated:
                    return HumanName;
            }
            return "Unknown";
        }

        public void AssignMaterialsToCollector(ImportMaterialCollector collector)
        {
            m_ImportMaterialCollector = collector;
            foreach (var mf in GetMeshes())
            {
                foreach (var unityMat in mf.GetComponent<MeshRenderer>().materials)
                {
                    m_ImportMaterialCollector.Add(unityMat);
                }
            }
        }

        public void EnsureCollectorExists()
        {
            if (m_ImportMaterialCollector == null)
            {
                var localPath = GetLocation().AbsolutePath;
                m_ImportMaterialCollector = new ImportMaterialCollector(
                    Path.GetDirectoryName(localPath),
                    uniqueSeed: localPath
                );
            }
        }

        public void SetMeshSplitData(IEnumerable<string> splitMeshPaths, IEnumerable<string> notSplittableMeshPaths)
        {
            m_SplitMeshPaths = splitMeshPaths?.ToList() ?? new List<string>();
            m_NotSplittableMeshPaths = notSplittableMeshPaths?.ToList() ?? new List<string>();
            if (m_AppliedMeshSplits == null)
            {
                m_AppliedMeshSplits = new HashSet<string>();
            }
            m_AppliedMeshSplits.Clear();
        }

        public void RegisterMeshSplit(string splitPath)
        {
            splitPath ??= string.Empty;
            if (m_SplitMeshPaths == null)
            {
                m_SplitMeshPaths = new List<string>();
            }
            if (!m_SplitMeshPaths.Contains(splitPath))
            {
                m_SplitMeshPaths.Add(splitPath);
            }
            if (m_NotSplittableMeshPaths == null)
            {
                m_NotSplittableMeshPaths = new List<string>();
            }
            m_NotSplittableMeshPaths.Remove(splitPath);
            if (m_AppliedMeshSplits == null)
            {
                m_AppliedMeshSplits = new HashSet<string>();
            }
            m_AppliedMeshSplits.Remove(splitPath);
        }

        public static List<MeshFilter> ApplySplits(MeshFilter rootMf)
        {
            var splits = MeshSplitter.DoSplit(rootMf);
            return splits;
        }

        public void InitMeshSplits()
        {
            if (m_ModelParent == null)
            {
                Debug.LogWarning($"[MeshSplit] Model {m_Location}: m_ModelParent is null, skipping");
                return;
            }
            if (m_SplitMeshPaths == null || m_SplitMeshPaths.Count == 0)
            {
                return;
            }
            if (m_AppliedMeshSplits == null)
            {
                m_AppliedMeshSplits = new HashSet<string>();
            }

            var modelObjScript = m_ModelParent.GetComponentInChildren<ObjModelScript>();
            if (modelObjScript == null)
            {
                Debug.LogError($"[MeshSplit] Model {m_Location} has no ObjModelScript to process mesh splits");
                return;
            }

            foreach (var split in m_SplitMeshPaths)
            {
                if (m_NotSplittableMeshPaths != null && m_NotSplittableMeshPaths.Contains(split))
                {
                    continue;
                }
                if (m_AppliedMeshSplits.Contains(split))
                {
                    continue;
                }

                Transform destRoot;
                if (string.IsNullOrEmpty(split))
                {
                    if (modelObjScript.m_MeshChildren == null || modelObjScript.m_MeshChildren.Length == 0)
                    {
                        Debug.LogError($"[MeshSplit] Model {m_Location} has no meshes to split for root path");
                        continue;
                    }
                    destRoot = modelObjScript.m_MeshChildren[0]?.transform;
                }
                else
                {
                    var (subTreeRoot, _) = ModelWidget.FindSubtreeRoot(
                        modelObjScript.transform,
                        split
                    );
                    destRoot = subTreeRoot;
                }

                if (destRoot == null)
                {
                    Debug.LogError($"[MeshSplit] Model {m_Location} has no subtree for split '{split}'");
                    // Log the hierarchy to help debug
                    Debug.LogError($"[MeshSplit] Available hierarchy under {modelObjScript.transform.name}:");
                    LogHierarchy(modelObjScript.transform, 0);
                    continue;
                }

                var modelMf = destRoot.GetComponent<MeshFilter>();
                if (modelMf == null)
                {
                    Debug.LogWarning($"[MeshSplit] Node '{destRoot.name}' has no MeshFilter (already split or not a mesh)");
                    // Already split or nothing to split at this node.
                    m_AppliedMeshSplits.Add(split);
                    continue;
                }

                ApplySplits(modelMf);
                // Remove the meshfilter from the original game object
                GameObject.DestroyImmediate(modelMf);
                modelObjScript.UpdateAllMeshChildren();
                m_AppliedMeshSplits.Add(split);
            }
        }

        private void LogHierarchy(Transform root, int depth)
        {
            string indent = new string(' ', depth * 2);
            Debug.LogError($"[MeshSplit] {indent}- {root.name} (MeshFilter: {root.GetComponent<MeshFilter>() != null})");
            foreach (Transform child in root)
            {
                LogHierarchy(child, depth + 1);
            }
        }
    }
} // namespace TiltBrush;
