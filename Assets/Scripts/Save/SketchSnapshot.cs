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
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;
using Newtonsoft.Json;
using Unity.SharpZipLib.Zip;
using static TiltBrush.SketchWriter;

namespace TiltBrush
{

    public class SketchSnapshot
    {
        private const int kNanoSecondsPerSnapshotSlice = 250;

        private byte[] m_ThumbnailBytes;
        private byte[] m_HiResBytes;
        private byte[] m_MultiplanePixels;
        private TrTransform m_LastThumbnail_SS;
        private List<SketchWriter.AdjustedMemoryBrushStroke> m_Strokes;
        private SketchMetadata m_Metadata;
        internal TrTransform SavedScenePose => m_Metadata.SceneTransformInRoomSpace;
        private MetadataUtils.EmbeddedModelPayload[] m_EmbeddedModelPayloads;
        private readonly Dictionary<string, byte[]> m_EditableGeometry = new Dictionary<string, byte[]>();

        private JsonSerializer m_JsonSerializer;
        private SaveIconCaptureScript m_SaveIconCapture;
        private GroupIdMapping m_GroupIdMapping;
        // The linked mirrors and their settings, captured with the strokes on the main thread.
        private SketchWriter.SymmetrySaveState m_SymmetryState;
        private WidgetLinkSaveContext m_WidgetLinks;

        private bool m_SelectedOnly;
        public long UnrecordedChangesRevision { get; private set; }

        public byte[] Thumbnail
        {
            get { return m_ThumbnailBytes; }
            set { m_ThumbnailBytes = value; m_MultiplanePixels = null; }
        }

        public TrTransform LastThumbnail_SS { get { return m_LastThumbnail_SS; } }

        public string SourceId { set { m_Metadata.SourceId = value; } }

        public string AssetId
        {
            get => m_Metadata.AssetId;
            set => m_Metadata.AssetId = value;
        }

        // This does not return a fully-constructed SketchSnapshot.
        // You must run timeslicedConstructor to completion before the snapshot is usable.
        // Also, if you want thumbnail icons, you want SaveLoadScript.CreateSnapshotWithIcons() instead.
        public SketchSnapshot(
            JsonSerializer jsonSerializer,
            SaveIconCaptureScript saveIconCapture,
            out IEnumerator<Timeslice> timeslicedConstructor, bool selectedOnly)
        {
            m_JsonSerializer = jsonSerializer;
            m_SaveIconCapture = saveIconCapture;
            m_GroupIdMapping = new GroupIdMapping();
            m_SelectedOnly = selectedOnly;
            timeslicedConstructor = TimeslicedConstructor();
        }

        public static void ExportMetadata(string path)
        {
            var instance = new SketchSnapshot();
            using (var jsonWriter = new CustomJsonWriter(new StreamWriter(new FileStream(path, FileMode.Create))))
            {
                instance.m_JsonSerializer.Serialize(jsonWriter, instance.m_Metadata);
            }
        }

        // Initialize just enough to generate metadata JSON for export
        public SketchSnapshot()
        {
            m_JsonSerializer = new JsonSerializer();
            m_JsonSerializer.ContractResolver = new CustomJsonContractResolver();
            m_SaveIconCapture = null;
            m_GroupIdMapping = new GroupIdMapping();
            UnrecordedChangesRevision = SketchMemoryScript.m_Instance.UnrecordedChangesRevision;
            m_Metadata = GetSketchMetadata();
            EditableModelDefinitionData.CollectGeometryFiles(m_Metadata.EditableModelDefinitions?.Values, m_EditableGeometry);
            m_LastThumbnail_SS = SaveLoadScript.m_Instance.ReasonableThumbnail_SS;
        }

        private IEnumerator<Timeslice> TimeslicedConstructor()
        {
            System.Diagnostics.Stopwatch stopwatch = new System.Diagnostics.Stopwatch();
            stopwatch.Start();
            long maxTicks =
                (System.Diagnostics.Stopwatch.Frequency * kNanoSecondsPerSnapshotSlice) / 1000000;

            var selection = SelectionManager.m_Instance;
            var selectedStrokes = selection.SelectedStrokes.ToList();
            var selectedWidgets = selection.SelectedWidgets.ToList();
            var deselectCommand = selection.HasSelection ? selection.CreateEndSelectionCommand() : null;
            try
            {
                if (deselectCommand != null)
                {
                    deselectCommand.Redo();
                    App.Scene.MainCanvas.gameObject.SetActive(true);
                }
                IEnumerable<Stroke> strokes = m_SelectedOnly
                    ? selectedStrokes.Concat(SymmetryPeerEditing.PeersOutside(selectedStrokes)).ToList()
                    : SketchMemoryScript.AllStrokes();
                m_WidgetLinks = new WidgetLinkSaveContext(m_SelectedOnly
                    ? selectedWidgets : SymmetryWidgetGroup.ActiveWidgets, m_SelectedOnly);
                m_SymmetryState = SketchWriter.SymmetrySaveState.Capture(includeUnreferenced: !m_SelectedOnly);
                UnrecordedChangesRevision = SketchMemoryScript.m_Instance.UnrecordedChangesRevision;
                m_Metadata = GetSketchMetadata();
                EditableModelDefinitionData.CollectGeometryFiles(m_Metadata.EditableModelDefinitions?.Values, m_EditableGeometry);
                foreach (var mirror in m_WidgetLinks.Mirrors)
                {
                    m_SymmetryState.WidgetMirrors.Add(mirror);
                    m_SymmetryState.Settings[mirror] = mirror.Settings;
                }
                m_Strokes = new List<AdjustedMemoryBrushStroke>(strokes.Count());
                foreach (var strokeSnapshot in EnumerateAdjustedSnapshots(strokes))
                {
                    if (stopwatch.ElapsedTicks > maxTicks)
                    {
                        stopwatch.Reset();
                        yield return null;
                        stopwatch.Start();
                    }
                    m_Strokes.Add(strokeSnapshot);
                }
            }
            finally
            {
                stopwatch.Stop();
                // Reverse the temporary bake, including peer movement and selection join baselines,
                // without adding a command to undo history, even if capture fails or is disposed.
                deselectCommand?.Undo();
            }
        }

        public SketchMetadata GetSketchMetadata()
        {
            // Note: This assumes Room space == Global space.
            TrTransform xfThumbnail_RS = SketchControlsScript.m_Instance.GetSaveIconTool()
                .LastSaveCameraRigState.GetLossyTrTransform();

            bool hasAuthor = !string.IsNullOrEmpty(App.UserConfig.User.Author);

            var metadata = new SketchMetadata
            {
                //      BrushIndex = brushGuids.ToArray(), // Need to do this on actual save!
                EnvironmentPreset = SceneSettings.m_Instance.GetDesiredPreset().m_Guid.ToString("D"),
                AudioPreset = null,
                ThumbnailCameraTransformInRoomSpace = xfThumbnail_RS,
                Authors = hasAuthor ? new[] { App.UserConfig.User.Author } : null,
                Palette = CustomColorPaletteStorage.m_Instance.GetPaletteForSaving(),
                Lights = LightsControlScript.m_Instance.CustomLights,
                Environment = SceneSettings.m_Instance.CustomEnvironment,
                SceneTransformInRoomSpace = Coords.AsRoom[App.Instance.m_SceneTransform],
                SourceId =
                    SaveLoadScript.m_Instance.TransferredSourceIdFrom(SaveLoadScript.m_Instance.SceneFile),
                AssetId = SaveLoadScript.m_Instance.SceneFile.AssetId,
                Layers = MetadataUtils.GetLayers(),
                SchemaVersion = SketchMetadata.kSchemaVersion,
                ApplicationName = App.kAppDisplayName,
                ApplicationVersion = App.Config.m_VersionNumber,
            };

            // Saved strokes contain no widgets, even when the selection includes widgets.
            if (!m_SelectedOnly)
            {
                m_WidgetLinks ??= new WidgetLinkSaveContext(SymmetryWidgetGroup.ActiveWidgets, false);
                metadata.ModelIndex = MetadataUtils.GetTiltModelsWithPayloads(m_GroupIdMapping, out m_EmbeddedModelPayloads, m_WidgetLinks);
                int layerIndex = 0;
                foreach (var canvas in App.Scene.LayerCanvases)
                {
                    var draft = canvas.PaletteState?.Draft;
                    if (draft != null && ModelWidget.LayerBlocksModel(canvas) == null)
                    {
                        metadata.Layers[layerIndex].HasEmptyBlocksModel = true;
                        var payload = new MetadataUtils.EmbeddedModelPayload
                        {
                            FilePath = BlocksPalette.EmptyPath(layerIndex),
                            Bytes = BlocksModelImporter.Write(draft)
                        };
                        Array.Resize(ref m_EmbeddedModelPayloads, (m_EmbeddedModelPayloads?.Length ?? 0) + 1);
                        m_EmbeddedModelPayloads[m_EmbeddedModelPayloads.Length - 1] = payload;
                    }
                    ++layerIndex;
                }
                metadata.EditableModelDefinitions = MetadataUtils.GetEditableModelDefinitions();
                metadata.EditableModelIndex = MetadataUtils.GetTiltEditableModels(m_GroupIdMapping, m_WidgetLinks);
                metadata.LightIndex = MetadataUtils.GetTiltLights(m_GroupIdMapping, m_WidgetLinks);
                metadata.ImageIndex = MetadataUtils.GetTiltImages(m_GroupIdMapping, m_WidgetLinks);
                metadata.Videos = MetadataUtils.GetTiltVideos(m_GroupIdMapping, m_WidgetLinks);
                metadata.TextWidgets = MetadataUtils.GetTiltText(m_GroupIdMapping, m_WidgetLinks);
                metadata.SoundClips = MetadataUtils.GetTiltSoundClip(m_GroupIdMapping, m_WidgetLinks);
                metadata.Portals = MetadataUtils.GetTiltPortals(m_GroupIdMapping, m_WidgetLinks);
                metadata.GaussianCaptures = MetadataUtils.GetTiltGaussianCaptures(m_GroupIdMapping, m_WidgetLinks);
                metadata.Mirror = PointerManager.m_Instance.SymmetryWidgetToMirror();
                metadata.GuideIndex = MetadataUtils.GetGuideIndex(m_GroupIdMapping, m_WidgetLinks);
                metadata.CameraPaths = MetadataUtils.GetCameraPaths(m_WidgetLinks);
                metadata.WidgetLinks = m_WidgetLinks.Table;
            }

            SketchControlsScript.m_Instance?.ApplyAuthoredViewState(metadata);
            return metadata;
        }

        public IEnumerator<Timeslice> CreateSnapshotIcons(RenderTexture saveIconTexture,
                                                          RenderTexture hiResTexture, RenderTexture[] gifTextures)
        {
            var tool = SketchControlsScript.m_Instance.GetSaveIconTool();
            var iconXform = tool.LastSaveCameraRigState;
            var prevXform = tool.CurrentCameraRigState;
            var saveIconScreenshotManager = m_SaveIconCapture.GetComponent<ScreenshotManager>();

            if (hiResTexture != null)
            {
                tool.CurrentCameraRigState = iconXform;
                saveIconScreenshotManager.RenderToTexture(hiResTexture, includePostProcessing: true);
                yield return null;
            }

            if (gifTextures != null)
            {
                Vector3 basePos;
                Quaternion baseRot;
                iconXform.GetLossyTransform(out basePos, out baseRot);
                //position camera for gif shots
                for (int i = 0; i < gifTextures.Length; ++i)
                {
                    m_SaveIconCapture.SetSaveIconTransformForGifFrame(basePos, baseRot, i);
                    saveIconScreenshotManager.RenderToTexture(gifTextures[i], includePostProcessing: true);
                    yield return null;
                }
            }

            m_ThumbnailBytes = ScreenshotManager.SaveToMemory(saveIconTexture, true);

            if (hiResTexture != null)
            {
                yield return null;
                m_HiResBytes = ScreenshotManager.SaveToMemory(hiResTexture, false);
            }

            tool.CurrentCameraRigState = prevXform;

            m_MultiplanePixels = null;
            if (!m_SelectedOnly && MultiplaneThumbnail.IsSupported)
            {
                using var capture = new MultiplaneThumbnail.Capture();
                for (int i = 0; i < MultiplaneThumbnail.Layers; ++i)
                {
                    yield return null;
                    if (!capture.TrySlice(tool, iconXform, i, saveIconTexture)) break;
                }
                m_MultiplanePixels = capture.Pixels;
                if (capture.Pixels != null && capture.FlatThumbnail != null)
                    m_ThumbnailBytes = capture.FlatThumbnail;
            }

            // We need to save off the thumbnail position so that future quicksaves will know
            // where to take a thumbnail from.
            m_LastThumbnail_SS = App.Scene.Pose.inverse * iconXform.GetLossyTrTransform();
        }

        /// Follows the "force-superseded by" chain backwards until the beginning is reached,
        /// then returns that brush. This brush is considered the maximally-backwards-compatible brush.
        /// If the passed Guid is invalid, returns it verbatim.
        static Guid GetForcePrecededBy(Guid original)
        {
            var brush = BrushCatalog.m_Instance.GetBrush(original);
            if (brush == null)
            {
                Debug.LogErrorFormat("Unknown brush guid {0:N}", original);
                return original;
            }
            // The reason this is okay is that at load time we re-upgrade the brush;
            // see GetForceSupersededBy().
            while (brush.m_Supersedes != null && brush.m_LooksIdentical)
            {
                brush = brush.m_Supersedes;
            }
            return brush.m_Guid;
        }

        // Encode on the save thread, before opening the optional archive entry.
        private byte[] EncodeMultiplane()
        {
            if (m_MultiplanePixels == null) return null;
            try { return MultiplaneThumbnail.Encode(m_MultiplanePixels); }
            catch (Exception ex)
            {
                Debug.LogWarning($"Keeping flat thumbnail: {ex.Message}");
                return null;
            }
        }

        public string WriteSnapshotToStream(Stream outputStream)
        {
            try
            {
                using (var zip = new ZipOutputStream(outputStream))
                {
                    zip.SetLevel(9); // Set compression level

                    // Write metadata
                    zip.PutNextEntry(new ZipEntry(TiltFile.FN_METADATA));
                    using (var writer = new StreamWriter(zip, Encoding.UTF8, 1024, true))
                    {
                        m_JsonSerializer.Serialize(writer, m_Metadata);
                    }
                    zip.CloseEntry();

                    // Prepare the necessary data for WriteMemory
                    foreach (var geometry in m_EditableGeometry)
                    {
                        zip.PutNextEntry(new ZipEntry(geometry.Key));
                        zip.Write(geometry.Value, 0, geometry.Value.Length);
                        zip.CloseEntry();
                    }

                    List<Stroke> strokes = new List<Stroke>(SketchMemoryScript.m_Instance.GetMemoryList);
                    IList<AdjustedMemoryBrushStroke> strokeCopies = EnumerateAdjustedSnapshots(strokes).ToList();
                    GroupIdMapping groupIdMapping = new GroupIdMapping();
                    List<Guid> brushList;

                    // Write sketch data
                    zip.PutNextEntry(new ZipEntry(TiltFile.FN_SKETCH));
                    WriteMemory(zip, strokeCopies, groupIdMapping, out brushList);
                    zip.CloseEntry();

                    // Write thumbnail if available
                    if (Thumbnail != null)
                    {
                        zip.PutNextEntry(new ZipEntry(TiltFile.FN_THUMBNAIL));
                        zip.Write(Thumbnail, 0, Thumbnail.Length);
                        zip.CloseEntry();
                    }

                    var mpi = EncodeMultiplane();
                    if (mpi != null)
                    {
                        zip.PutNextEntry(new ZipEntry(TiltFile.FN_MULTIPLANE));
                        zip.Write(mpi, 0, mpi.Length);
                        zip.CloseEntry();
                    }

                    if (m_EmbeddedModelPayloads != null)
                    {
                        foreach (MetadataUtils.EmbeddedModelPayload payload in m_EmbeddedModelPayloads)
                        {
                            zip.PutNextEntry(new ZipEntry(payload.FilePath));
                            zip.Write(payload.Bytes, 0, payload.Bytes.Length);
                            zip.CloseEntry();
                        }
                    }

                    // Add other necessary files as needed
                }

                return null; // No error
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }


        /// Returns null on successful completion. If IO or UnauthorizedAccess exceptions are thrown,
        /// returns their messages. Should not normally raise exceptions.
        public string WriteSnapshotToFile(string path) => WriteSnapshotToFile(path, m_Metadata);

        internal SketchMetadata GetIcosaUploadMetadata() => m_Metadata.ForIcosaUpload();

        internal string WriteSnapshotToFile(string path, SketchMetadata metadata)
        {
            try
            {
                using (var tiltWriter = new TiltFile.AtomicWriter(path))
                {
                    if (m_ThumbnailBytes != null)
                    {
                        using (var stream = tiltWriter.GetWriteStream(TiltFile.FN_THUMBNAIL))
                        {
                            stream.Write(m_ThumbnailBytes, 0, m_ThumbnailBytes.Length);
                        }
                    }

                    if (m_HiResBytes != null)
                    {
                        using (var stream = tiltWriter.GetWriteStream(TiltFile.FN_THUMBNAIL))
                        {
                            stream.Write(m_HiResBytes, 0, m_HiResBytes.Length);
                        }
                    }

                    var mpi = EncodeMultiplane();
                    if (mpi != null)
                    {
                        using var stream = tiltWriter.GetWriteStream(TiltFile.FN_MULTIPLANE);
                        stream.Write(mpi, 0, mpi.Length);
                    }

                    List<Guid> brushGuids;
                    using (var stream = tiltWriter.GetWriteStream(TiltFile.FN_SKETCH))
                    {
                        SketchWriter.WriteMemory(stream, m_Strokes, m_GroupIdMapping, out brushGuids,
                            m_SymmetryState);
                    }
                    metadata.BrushIndex = brushGuids.Select(GetForcePrecededBy).ToArray();

                    if (m_EmbeddedModelPayloads != null)
                    {
                        foreach (MetadataUtils.EmbeddedModelPayload payload in m_EmbeddedModelPayloads)
                        {
                            using (var stream = tiltWriter.GetWriteStream(payload.FilePath))
                            {
                                stream.Write(payload.Bytes, 0, payload.Bytes.Length);
                            }
                        }
                    }

                    using (var jsonWriter = new CustomJsonWriter(new StreamWriter(
                        tiltWriter.GetWriteStream(TiltFile.FN_METADATA))))
                    {
                        m_JsonSerializer.Serialize(jsonWriter, metadata);
                    }

                    foreach (var geometry in m_EditableGeometry)
                    {
                        using var stream = tiltWriter.GetWriteStream(geometry.Key);
                        stream.Write(geometry.Value, 0, geometry.Value.Length);
                    }
                    tiltWriter.Commit();
                }
            }
            catch (IOException ex)
            {
                return ex.Message;
            }
            catch (UnauthorizedAccessException ex)
            {
                return ex.Message;
            }
            return null;
        }

    }

} // namespace TiltBrush
