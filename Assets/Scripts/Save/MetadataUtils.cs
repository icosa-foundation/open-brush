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

using com.google.apps.peltzer.client.model.export;
using UnityEngine;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace TiltBrush
{
    public static class MetadataUtils
    {
        public struct WidgetMetadata
        {
            public WidgetLink widgetLink;
            public TrTransform xf;
            public ModelWidget modelWidget;
            public string subtree;
            public bool pinned;
            public ModelPlaybackState playback;
            public bool tinted;
            public uint groupId;
            public int layerId;
            public bool twoSided;
            public float extrusionDepth;
            public Color extrusionColor;
            public Color imageColor;
            public ImageBlendMode imageBlendMode;
        }

        private static CanvasScript GetSavedCanvas(GrabWidget widget) =>
            widget.Canvas == App.Scene.SelectionCanvas && widget.m_PreviousCanvas != null
                ? widget.m_PreviousCanvas : widget.Canvas;

        private static TrTransform GetSavedTransform(GrabWidget widget, TrTransform transform)
        {
            var canvas = GetSavedCanvas(widget);
            return canvas == widget.Canvas ? transform : canvas.Pose.inverse * widget.Canvas.Pose * transform;
        }

        internal sealed class EmbeddedModelPayload
        {
            public string FilePath;
            public byte[] Bytes;
        }

        public sealed class EditableVoxSavePayload
        {
            public string FilePath;
            public byte[] VoxBytes;
        }

        /// Sanitizes potentially-invalid data coming from the .tilt file.
        /// Returns an array of valid TrTransforms; may return the input array.
        public static TrTransform[] Sanitize(TrTransform[] data)
        {
            if (data != null)
            {
                for (int i = 0; i < data.Length; ++i)
                {
                    if (!data[i].IsFinite())
                    {
                        Debug.LogWarningFormat("Found non-finite TrTransform: {0}", data[i]);
                        return data.Where(xf => xf.IsFinite()).ToArray();
                    }
                }
            }

            return data;
        }

        private static float ByTranslation(WidgetMetadata meta)
        {
            return Vector3.Dot(meta.xf.translation, new Vector3(256 * 256, 256, 1));
        }

        private static float ByTranslation(TrTransform xf)
        {
            return Vector3.Dot(xf.translation, new Vector3(256 * 256, 256, 1));
        }

        private static string ByModelLocation(TiltModels75 models)
        {
            if (models.AssetId != null)
            {
                return "AssetId:" + models.AssetId;
            }
            else if (models.FilePath != null)
            {
                return "FilePath:" + models.FilePath;
            }
            Debug.LogWarning("Attempted to save model without asset id or filepath");
            return "";
        }

        public static CameraPathMetadata[] GetCameraPaths(WidgetLinkSaveContext links = null)
        {
            return WidgetManager.m_Instance.CameraPathWidgets
                .Where(cpw => cpw.WidgetScript.ShouldSerialize() && (links == null || !links.SelectedOnly || links.Includes(cpw.WidgetScript)))
                .Select(cpw => cpw.WidgetScript.AsSerializable())
                .ToArray();
        }

        public static LayerMetadata[] GetLayers()
        {
            return App.Scene.LayerCanvasesSerialized();
        }

        public static TiltModels75[] GetTiltModels(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
            => GetTiltModelsWithPayloads(groupIdMapping, out _, links);

        public static TiltModels75[] GetTiltModels(
            GroupIdMapping groupIdMapping, out EditableVoxSavePayload[] editableVoxPayloads, WidgetLinkSaveContext links = null)
        {
            var models = GetTiltModelsWithPayloads(groupIdMapping, out var payloads, links);
            editableVoxPayloads = payloads?.Where(p => p.FilePath.StartsWith("vox/", StringComparison.Ordinal))
                .Select(p => new EditableVoxSavePayload { FilePath = p.FilePath, VoxBytes = p.Bytes }).ToArray();
            if (editableVoxPayloads?.Length == 0) editableVoxPayloads = null;
            return models;
        }

        internal static TiltModels75[] GetTiltModelsWithPayloads(
            GroupIdMapping groupIdMapping, out EmbeddedModelPayload[] embeddedPayloads, WidgetLinkSaveContext links = null)
        {
            var payloads = new List<EmbeddedModelPayload>();
            int voxCount = 0;
            int blocksCount = 0;
            Dictionary<PeltzerFile, byte[]> blocksBytes = null;
            var widgets =
                WidgetManager.m_Instance.ModelWidgets.Where(w => w.gameObject.activeSelf && (links == null || links.Includes(w))).ToArray();
            if (widgets.Length == 0 && !ModelCatalog.m_Instance.MissingModels.Any())
            {
                embeddedPayloads = null;
                return null;
            }
            var widgetModels = widgets.Select(w => w.Model).Distinct();

            // Pending gallery models have no file path, so neither location alone nor asset ID alone
            // can distinguish their saved representations.
            var modelLocationMap = new Dictionary<(Model.Location location, string assetId, string assetFormat, bool? legacyFbx), List<WidgetMetadata>>();
            var modelSplitsMap = new Dictionary<(Model.Location location, string assetId, string assetFormat, bool? legacyFbx),
                (List<string> m_SplitMeshPaths, List<string> m_NotSplittableMeshPaths)>();
            foreach (var model in widgetModels)
            {
                var loc = GetModelSaveKey(model);
                modelLocationMap[loc] = new List<WidgetMetadata>();
                modelSplitsMap[loc] = (model.m_SplitMeshPaths, model.m_NotSplittableMeshPaths);
            }
            foreach (var widget in widgets)
            {
                WidgetMetadata newEntry = new WidgetMetadata();
                newEntry.xf = GetSavedTransform(widget, widget.GetSaveTransform());
                newEntry.modelWidget = widget;
                newEntry.widgetLink = links?.Get(widget);
                newEntry.subtree = widget.Subtree;
                newEntry.pinned = widget.Pinned;
                newEntry.playback = widget.GetComponent<ModelPlaybackController>()?.GetSaveState();
                newEntry.groupId = groupIdMapping.GetId(widget.Group);
                newEntry.layerId = App.Scene.GetIndexOfCanvas(GetSavedCanvas(widget));
                modelLocationMap[GetModelSaveKey(widget.Model)].Add(newEntry);
            }

            List<TiltModels75> models = new List<TiltModels75>();
            foreach (var elem in modelLocationMap)
            {
                // Editable VOX widgets carry embedded document paths, while legacy split/subtree
                // widgets reload from the original model location. Keep those representations in
                // separate entries so an embedded-path array never contains null legacy slots.
                foreach (var widgetGroup in elem.Value.GroupBy(metadata =>
                             (metadata.modelWidget.EditableVoxDocument != null, metadata.modelWidget.EditableBlocksDocument != null)))
                {
                    var val = new TiltModels75
                    {
                        Location = elem.Key.location,
                        ImmSketch = NativeImmImport.IsSketchLocation(elem.Key.location),
                        AssetFormat = elem.Key.assetFormat,
                        LegacyFbx = elem.Key.legacyFbx,
                        SplitMeshPaths = modelSplitsMap[elem.Key].m_SplitMeshPaths?.ToList(),
                        NotSplittableMeshPaths = modelSplitsMap[elem.Key].m_NotSplittableMeshPaths?.ToList(),
                    };

                    // Order and align the metadata.
                    WidgetMetadata[] ordered = widgetGroup.OrderBy(ByTranslation).ToArray();
                    val.PlaybackStates = ordered.Any(entry => entry.playback != null)
                        ? ordered.Select(entry => entry.playback).ToArray() : null;
                    val.WidgetLinks = ordered.Select(m => m.widgetLink).ToArray();
                    val.PinStates = new bool[ordered.Length];
                    val.Subtrees = new string[ordered.Length];
                    val.RawTransforms = new TrTransform[ordered.Length];
                    val.GroupIds = new uint[ordered.Length];
                    val.LayerIds = new int[ordered.Length];
                    string[] editableVoxPaths = null;
                    bool[] editableVoxPreserveSource = null;
                    for (int i = 0; i < ordered.Length; ++i)
                    {
                        val.Subtrees[i] = ordered[i].subtree;
                        val.PinStates[i] = ordered[i].pinned;
                        val.RawTransforms[i] = ordered[i].xf;
                        val.GroupIds[i] = ordered[i].groupId;
                        val.LayerIds[i] = ordered[i].layerId;
                        var blocks = ordered[i].modelWidget.EditableBlocksDocument;
                        if (blocks != null)
                        {
                            val.EditableBlocksPaths ??= new string[ordered.Length];
                            string path = $"blocks/widgets/{blocksCount++}.blocks";
                            val.EditableBlocksPaths[i] = path;
                            if (ordered[i].modelWidget.BlocksSnapshotOnly)
                            {
                                val.BlocksSnapshots ??= new bool[ordered.Length];
                                val.BlocksSnapshots[i] = true;
                            }
                            // Duplicates can share an immutable revision until edited.
                            // Keep independent archive entries, but serialize that revision
                            // only once in this snapshot. Both writers only read the bytes.
                            blocksBytes ??= new Dictionary<PeltzerFile, byte[]>();
                            if (!blocksBytes.TryGetValue(blocks, out var bytes))
                            {
                                bytes = BlocksModelImporter.Write(blocks);
                                blocksBytes.Add(blocks, bytes);
                            }
                            payloads.Add(new EmbeddedModelPayload { FilePath = path, Bytes = bytes });
                        }
                        RuntimeVoxDocument document = ordered[i].modelWidget.EditableVoxDocument;
                        if (document != null)
                        {
                            editableVoxPaths ??= new string[ordered.Length];
                            editableVoxPreserveSource ??= new bool[ordered.Length];
                            string path = $"vox/widgets/{voxCount++}.vox";
                            editableVoxPaths[i] = path;
                            editableVoxPreserveSource[i] = document.HasPreservedSourceData;
                            payloads.Add(new EmbeddedModelPayload
                            {
                                FilePath = path,
                                Bytes = document.ToVoxBytes(),
                            });
                        }
                    }
                    val.EditableVoxPaths = editableVoxPaths;
                    val.EditableVoxPreserveSource = editableVoxPreserveSource;
                    val.RigLabPoses = RigLab.CaptureSketchPoses(ordered, groupIdMapping);
                    models.Add(val);
                }
            }

            if (links?.SelectedOnly != true)
            {
                foreach (var missing in ModelCatalog.m_Instance.MissingModels)
                {
                    var copy = links == null ? missing.CopyForSave(missing.WidgetLinks) : links.CaptureMissing(missing);
                    if (missing.EditableBlocksPaths != null)
                    {
                        copy.EditableBlocksPaths = new string[missing.EditableBlocksPaths.Length];
                        for (int i = 0; i < copy.EditableBlocksPaths.Length; i++)
                        {
                            string path = $"blocks/widgets/{blocksCount++}.blocks";
                            copy.EditableBlocksPaths[i] = path;
                            var bytes = missing.MissingBlocksBytes?[i];
                            if (bytes != null) payloads.Add(new EmbeddedModelPayload { FilePath = path, Bytes = bytes });
                        }
                    }
                    models.Add(copy);
                }
            }
            embeddedPayloads = payloads.Count == 0 ? null : payloads.ToArray();
            return models.OrderBy(ByModelLocation).ThenBy(model => model.AssetFormat).ToArray();
        }

        private static (Model.Location location, string assetId, string assetFormat, bool? legacyFbx) GetModelSaveKey(Model model)
        {
            var location = model.GetLocation();
            return location.GetLocationType() == Model.Location.Type.IcosaAssetId
                ? (Model.Location.IcosaAsset(model.AssetId, null), model.AssetId, model.AssetFormat, null)
                : (location, null, null, model.LegacyFbx);
        }

        public static Dictionary<string, EditableModelDefinitionData> GetEditableModelDefinitions()
        {
            var definitions = new Dictionary<string, EditableModelDefinitionData>(
                MeshEditing.EditableModelManager.RetainedDefinitions);
            foreach (var widget in WidgetManager.m_Instance.EditableModelWidgets.Where(widget => widget.gameObject.activeSelf))
            {
                definitions[widget.Definition.Id] = widget.Definition.Data;
            }
            return definitions.Count == 0 ? null : definitions;
        }

        public static TiltEditableModels[] GetTiltEditableModels(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            var models = new List<TiltEditableModels>();
            foreach (var group in WidgetManager.m_Instance.EditableModelWidgets
                         .Where(widget => widget.gameObject.activeSelf).GroupBy(widget => widget.Definition.Id))
            {
                var widgets = group.OrderBy(widget => ByTranslation(GetSavedTransform(widget, widget.GetSaveTransform()))).ToArray();
                models.Add(new TiltEditableModels
                {
                    Location = Model.Location.Generated(group.Key),
                    RawTransforms = widgets.Select(widget => GetSavedTransform(widget, widget.GetSaveTransform())).ToArray(),
                    PinStates = widgets.Select(widget => widget.Pinned).ToArray(),
                    GroupIds = widgets.Select(widget => groupIdMapping.GetId(widget.Group)).ToArray(),
                    LayerIds = widgets.Select(widget => App.Scene.GetIndexOfCanvas(GetSavedCanvas(widget))).ToArray(),
                    Colors = widgets.Select(widget => widget.m_Color).ToArray(),
                    AxisScales = widgets.Select(widget => widget.CustomDimension).ToArray(),
                    WidgetLinks = links == null ? null : widgets.Select(links.Get).ToArray(),
                    Materials = widgets.Any(widget => widget.MaterialSettings != null)
                        ? widgets.Select(widget => widget.MaterialSettings?.Clone()).ToArray() : null
                });
            }
            models.AddRange(MeshEditing.EditableModelManager.RetainedInstances.Select(model =>
                links == null ? model : links.CaptureMissing(model)));
            return models.Count == 0 ? null : models.ToArray();
        }

        public static TiltText[] GetTiltText(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            return WidgetManager.m_Instance.TextWidgets.Where(x => x.gameObject.activeSelf && (links == null || links.Includes(x))).Select(x => ConvertTextWidgetToTiltText(x)).ToArray();

            TiltText ConvertTextWidgetToTiltText(TextWidget widget)
            {
                CanvasScript savedCanvas = GetSavedCanvas(widget);
                TrTransform savedTransform = GetSavedTransform(widget, widget.SaveTransform);
                TiltText text = new TiltText
                {
                    Transform = savedTransform,
                    Text = widget.Text,
                    LayerId = App.Scene.GetIndexOfCanvas(savedCanvas),
                    FillColor = widget.TextColor,
                    Pinned = widget.Pinned,
                    GroupId = groupIdMapping.GetId(widget.Group),
                    WidgetLink = links?.Get(widget),
                    StrokeColor = widget.StrokeColor,
                    Font = widget.FontReference,
                    Layout = widget.CaptureLayout(),
                    ExtrudeDepth = 0,
                    Mode = widget.Mode,
                };
                return text;
            }
        }

        public static TiltSoundClip[] GetTiltSoundClip(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            return WidgetManager.m_Instance.SoundClipWidgets.Where(x => x.gameObject.activeSelf && (links == null || links.Includes(x))).Select(x => ConvertSoundClipWidgetToTiltSoundClip(x)).ToArray();

            TiltSoundClip ConvertSoundClipWidgetToTiltSoundClip(SoundClipWidget widget)
            {
                var audioState = widget.GetAudioSaveState();
                TiltSoundClip soundClip = new TiltSoundClip
                {
                    FilePath = widget.SoundClip.PersistentPath,
                    AspectRatio = widget.SoundClip.Aspect,
                    Pinned = widget.Pinned,
                    Transform = widget.LocalTransform,
                    GroupId = groupIdMapping.GetId(widget.Group),
                    WidgetLink = links?.Get(widget),
                    LayerId = App.Scene.GetIndexOfCanvas(widget.Canvas),
                    Paused = audioState.paused,
                    Time = audioState.time,
                    Volume = audioState.volume,
                    Loop = audioState.loop,
                    SpatialBlend = audioState.spatialBlend,
                    MinDistance = audioState.minDistance,
                    MaxDistance = audioState.maxDistance
                };
                return soundClip;
            }
        }

        public static TiltPortal[] GetTiltPortals(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            var portals = WidgetManager.m_Instance.ActivePortalWidgets
                .Select(x => x.WidgetScript)
                .Where(x => x.gameObject.activeSelf && (links == null || links.Includes(x)))
                .ToArray();
            if (portals.Length == 0)
            {
                return null;
            }

            // The saved layer list omits deleted layers, unlike the runtime canvas indices.
            var layers = App.Scene.LayerCanvases.ToList();
            Dictionary<string, int> SaveLayerParameters(Dictionary<string, CanvasScript> parameters)
            {
                if (parameters == null) { return null; }
                var ids = new Dictionary<string, int>();
                foreach (var pair in parameters)
                {
                    int index = layers.IndexOf(pair.Value);
                    if (index >= 0) { ids.Add(pair.Key, index); }
                }
                return ids.Count == 0 ? null : ids;
            }
            Dictionary<string, int[]> SaveLayerLists(Dictionary<string, CanvasScript[]> lists) =>
                lists?.ToDictionary(pair => pair.Key, pair => layers
                    .Select((layer, index) => pair.Value.Contains(layer) ? index : -1)
                    .Where(index => index >= 0).ToArray());

            return portals
                .Where(portal => layers.Contains(portal.OwnerLayer))
                .OrderBy(x => ByTranslation(x.GetSaveTransform()))
                .Select(portal => new TiltPortal
                {
                    ShapeType = portal.PortalShapeType,
                    Transform = portal.GetSaveTransform(),
                    Destination = portal.Destination,
                    Action = portal.Settings.Action,
                    ScriptName = portal.Settings.Script?.Name,
                    Script = portal.Settings.Script,
                    ScriptParameters = portal.Settings.ScriptParameters,
                    ScriptLayerParameters = SaveLayerParameters(portal.Settings.ScriptLayerParameters),
                    ScriptLayerLists = SaveLayerLists(portal.Settings.ScriptLayerLists),
                    AdditionalActions = portal.Settings.Count == 1 ? null :
                        Enumerable.Range(1, portal.Settings.Count - 1).Select(i =>
                        {
                            var entry = portal.Settings[i];
                            return new TiltTriggerActionEntry
                            {
                                Action = entry.Action,
                                ScriptName = entry.Script?.Name,
                                Script = entry.Script,
                                ScriptParameters = entry.ScriptParameters,
                                ScriptLayerParameters = SaveLayerParameters(entry.ScriptLayerParameters),
                                ScriptLayerLists = SaveLayerLists(entry.ScriptLayerLists),
                                TargetLayerId = entry.Target != null && layers.Contains(entry.Target)
                                    ? (int?)layers.IndexOf(entry.Target) : null
                            };
                        }).ToArray(),
                    Appearance = portal.Settings.Appearance,
                    Gesture = portal.Settings.Gesture,
                    TargetLayerId = portal.Settings.Target != null && layers.Contains(portal.Settings.Target)
                        ? (int?)layers.IndexOf(portal.Settings.Target) : null,
                    Pinned = portal.Pinned,
                    GroupId = groupIdMapping.GetId(portal.Group),
                    WidgetLink = links?.Get(portal),
                    LayerId = layers.IndexOf(portal.OwnerLayer),
                })
                .ToArray();
        }

        public static TiltGaussianCapture[] GetTiltGaussianCaptures(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            var captures = WidgetManager.m_Instance.ActiveGaussianCaptureWidgets
                .Select(x => x.WidgetScript)
                .Where(x => x.gameObject.activeSelf && (links == null || links.Includes(x)));

            var results = captures
                .Select(widget =>
                {
                    if (widget is GaussianCaptureBoxWidget box)
                    {
                        return new TiltGaussianCapture
                        {
                            ShapeType = StencilType.Cube,
                            Transform = box.GetSaveTransform(),
                            AspectRatio = box.CustomDimension,
                            SubdivX = box.SubdivX,
                            SubdivY = box.SubdivY,
                            SubdivZ = box.SubdivZ,
                            Pinned = box.Pinned,
                            GroupId = groupIdMapping.GetId(box.Group),
                            WidgetLink = links?.Get(box),
                            LayerId = App.Scene.GetIndexOfCanvas(box.Canvas),
                        };
                    }

                    if (widget is GaussianCaptureEllipsoidWidget ellipsoid)
                    {
                        return new TiltGaussianCapture
                        {
                            ShapeType = ellipsoid.CaptureShapeType,
                            Transform = ellipsoid.GetSaveTransform(),
                            AspectRatio = ellipsoid.CustomDimension,
                            NumRings = ellipsoid.NumRings,
                            ViewsPerRing = ellipsoid.ViewsPerRing,
                            Pinned = ellipsoid.Pinned,
                            GroupId = groupIdMapping.GetId(ellipsoid.Group),
                            WidgetLink = links?.Get(ellipsoid),
                            LayerId = App.Scene.GetIndexOfCanvas(ellipsoid.Canvas),
                        };
                    }

                    if (widget is GaussianCaptureSphereWidget dome)
                    {
                        return new TiltGaussianCapture
                        {
                            ShapeType = dome.CaptureShapeType,
                            Transform = dome.GetSaveTransform(),
                            AspectRatio = Vector3.one,
                            NumRings = dome.NumRings,
                            ViewsPerRing = dome.ViewsPerRing,
                            Pinned = dome.Pinned,
                            GroupId = groupIdMapping.GetId(dome.Group),
                            WidgetLink = links?.Get(dome),
                            LayerId = App.Scene.GetIndexOfCanvas(dome.Canvas),
                        };
                    }

                    return null;
                })
                .Where(x => x != null)
                .OrderBy(x => ByTranslation(x.Transform))
                .ToArray();

            return results.Length == 0 ? null : results;
        }

        public static TiltVideo[] GetTiltVideos(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            return WidgetManager.m_Instance.VideoWidgets.Where(x => x.gameObject.activeSelf && (links == null || links.Includes(x))).Select(x => ConvertVideoToTiltVideo(x)).ToArray();

            TiltVideo ConvertVideoToTiltVideo(VideoWidget widget)
            {
                TiltVideo video = new TiltVideo
                {
                    // Annoyingly Images now use forward slash and a leading dot. So this is inconsistent.
                    // Switching videos would have led to backwards incompatible changes in .tilt files
                    // or an annoying legacy
                    FilePath = widget.Video.PersistentPath,
                    AspectRatio = widget.Video.Aspect,
                    Pinned = widget.Pinned,
                    Transform = widget.SaveTransform,
                    GroupId = groupIdMapping.GetId(widget.Group),
                    WidgetLink = links?.Get(widget),
                    LayerId = App.Scene.GetIndexOfCanvas(widget.Canvas),
                    TwoSided = widget.TwoSided
                };
                if (widget.VideoController != null)
                {
                    video.Paused = !widget.VideoController.Playing;
                    video.Time = widget.VideoController.Time;
                    video.Volume = widget.VideoController.Volume;
                    video.Loop = widget.VideoController.Loop;
                }
                return video;
            }
        }

        public static Guides[] GetGuideIndex(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            var stencils =
                WidgetManager.m_Instance.StencilWidgets.Where(s => s.gameObject.activeSelf && (links == null || links.Includes(s))).ToList();
            if (stencils.Count == 0)
            {
                return null;
            }
            Dictionary<StencilType, List<Guides.State>> guides =
                new Dictionary<StencilType, List<Guides.State>>();
            foreach (var stencil in stencils)
            {
                if (!guides.ContainsKey(stencil.Type))
                {
                    guides[stencil.Type] = new List<Guides.State>();
                }
                guides[stencil.Type].Add(stencil.GetSaveState(groupIdMapping));
            }
            List<Guides> guideIndex = new List<Guides>();
            foreach (var elem in guides)
            {
                guideIndex.Add(new Guides
                {
                    Type = elem.Key,
                    States = elem.Value.OrderBy(s => ByTranslation(s.Transform)).ToArray()
                });
            }
            return guideIndex.OrderBy(g => g.Type).ToArray();
        }

        public static TiltLights[] GetTiltLights(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            var imports = WidgetManager.m_Instance.LightWidgets
                .Where(w => w.gameObject.activeSelf && (links == null || links.Includes(w))).ToArray();
            if (imports.Length == 0)
            {
                return null;
            }

            var lightIndex = new List<TiltLights>();
            foreach (var lightWidget in imports)
            {
                var light = lightWidget.GetComponentInChildren<Light>();
                var newEntry = new TiltLights();
                newEntry.Transform = GetSavedTransform(lightWidget, lightWidget.GetSaveTransform());
                newEntry.Pinned = lightWidget.Pinned;
                newEntry.GroupId = groupIdMapping.GetId(lightWidget.Group);
                newEntry.WidgetLink = links?.Get(lightWidget);
                newEntry.LayerId = App.Scene.GetIndexOfCanvas(GetSavedCanvas(lightWidget));

                newEntry.PunctualLightType = light.type;
                newEntry.Intensity = light.intensity;
                newEntry.LightColor = light.color;
                newEntry.Enabled = light.enabled;
                newEntry.Shadows = light.shadows;

                if (light.type == LightType.Spot)
                {
                    newEntry.InnerConeAngle = light.innerSpotAngle;
                    newEntry.OuterConeAngle = light.spotAngle;
                }

                if (light.type == LightType.Point || light.type == LightType.Spot)
                {
                    newEntry.Range = light.range;
                    newEntry.SceneScaleAtSave = lightWidget.LightSceneScale;
                }

                lightIndex.Add(newEntry);
            }
            return lightIndex.ToArray();
        }

        public static TiltImages75[] GetTiltImages(GroupIdMapping groupIdMapping, WidgetLinkSaveContext links = null)
        {
            var imports = WidgetManager.m_Instance.ImageWidgets
                .Where(w => w.gameObject.activeSelf && (links == null || links.Includes(w))).ToArray();
            if (imports.Length == 0)
            {
                return null;
            }

            // From the list of image widgets in the sketch, create a map that contains a unique
            // entry per image, with associated metadata (transform and pin state) stored as arrays.
            var imagesByPath = new Dictionary<(string Path, float Aspect), List<WidgetMetadata>>();
            foreach (var image in imports)
            {
                string path = image.RelativePath;
                var key = (Path: path, Aspect: image.AspectRatio ?? 1);
                if (image.AspectRatio == null)
                {
                    Debug.LogError("Trying to save partially-initialized image {fileName}");
                }
                if (!imagesByPath.ContainsKey(key))
                {
                    imagesByPath[key] = new List<WidgetMetadata>();
                }
                WidgetMetadata newEntry = new WidgetMetadata();
                newEntry.xf = GetSavedTransform(image, image.SaveTransform);
                newEntry.pinned = image.Pinned;
                newEntry.tinted = image.UseLegacyTint;
                newEntry.groupId = groupIdMapping.GetId(image.Group);
                newEntry.layerId = App.Scene.GetIndexOfCanvas(GetSavedCanvas(image));
                newEntry.twoSided = image.TwoSided;
                newEntry.imageColor = image.ImageColor;
                newEntry.imageBlendMode = image.BlendMode;
                newEntry.widgetLink = links?.Get(image);
                newEntry.extrusionDepth = image.ExtrusionDepth;
                newEntry.extrusionColor = image.ExtrusionColor;
                imagesByPath[key].Add(newEntry);
            }

            // Build the save metadata from our unique map.
            List<TiltImages75> imageIndex = new List<TiltImages75>();
            foreach (var elem in imagesByPath)
            {
                var val = new TiltImages75
                {
                    FilePath = elem.Key.Path,
                    FileName = Path.GetFileName(elem.Key.Path),
                    AspectRatio = elem.Key.Aspect
                };

                // Order and align the metadata.
                WidgetMetadata[] ordered =
                    elem.Value.OrderBy(ByTranslation).ToArray();
                val.PinStates = new bool[ordered.Length];
                val.TintStates = new bool[ordered.Length];
                val.Transforms = new TrTransform[ordered.Length];
                val.GroupIds = new uint[ordered.Length];
                val.LayerIds = new int[ordered.Length];
                val.WidgetLinks = ordered.Select(m => m.widgetLink).ToArray();
                val.TwoSidedFlags = new bool[ordered.Length];
                val.ExtrusionDepths = new float[ordered.Length];
                val.ExtrusionColors = new Color[ordered.Length];
                for (int i = 0; i < ordered.Length; ++i)
                {
                    val.PinStates[i] = ordered[i].pinned;
                    val.TintStates[i] = ordered[i].tinted;
                    val.Transforms[i] = ordered[i].xf;
                    val.GroupIds[i] = ordered[i].groupId;
                    val.LayerIds[i] = ordered[i].layerId;
                    val.TwoSidedFlags[i] = ordered[i].twoSided;
                    val.ExtrusionDepths[i] = ordered[i].extrusionDepth;
                    val.ExtrusionColors[i] = ordered[i].extrusionColor;
                }
                if (ordered.Any(m => !m.imageColor.Equals(Color.white)))
                {
                    val.Colors = ordered.Select(m => m.imageColor).ToArray();
                }
                if (ordered.Any(m => m.imageBlendMode != ImageBlendMode.Cutout))
                { val.BlendModes = ordered.Select(m => m.imageBlendMode).ToArray(); }
                imageIndex.Add(val);
            }
            return imageIndex.OrderBy(i => i.FileName).ThenBy(i => i.AspectRatio).ToArray();
        }

        public static void VerifyMetadataVersion(SketchMetadata data)
        {
            Upgrade_Set_ModelIndexInSet(data);

            if (data.SchemaVersion < 1)
            {
                UpgradeSchema_0to1(data);
            }
            if (data.SchemaVersion < 2)
            {
                UpgradeSchema_1to2(data);
            }
            if (data.SchemaVersion < 3)
            {
                UpgradeSchema_2to3(data);
            }
        }

        // Converts data.Set_deprecated[] to data.ModelIndex[].InSet
        static void Upgrade_Set_ModelIndexInSet(SketchMetadata data)
        {
            if (data == null || data.Set_deprecated == null)
            {
                return;
            }

            TiltModels75[] index = data.ModelIndex;

            string[] set = data.Set_deprecated;
            if (index == null) { index = new TiltModels75[] { }; }
            List<string> setOnly = new List<string>(set);
            foreach (TiltModels75 m in index)
            {
                if (set.Contains(m.FilePath))
                {
                    m.InSet_deprecated = true;
                    setOnly.Remove(m.FilePath);
                }
            }
            index = index.Concat(setOnly.Select(s => new TiltModels75
            {
                FilePath = s,
                InSet_deprecated = true
            })).ToArray();

            data.ModelIndex = index;
            data.Set_deprecated = null;
        }

        /// SchemaVersion 1 was released in M15.
        /// It adds bool[] TiltModels75.PinStates, bool[] TiltModels75.TintStates, bool Guides.State.Pinned
        static void UpgradeSchema_0to1(SketchMetadata data)
        {
            // Pin flags were not written out previous to v15, so default guides to pinned.
            if (data.GuideIndex != null)
            {
                for (int i = 0; i < data.GuideIndex.Length; ++i)
                {
                    for (int j = 0; j < data.GuideIndex[i].States.Length; ++j)
                    {
                        data.GuideIndex[i].States[j].Pinned = true;
                    }
                }
            }

            // Default images to pinned, tinted, and not grouped.
            if (data.ImageIndex != null)
            {
                for (int i = 0; i < data.ImageIndex.Length; ++i)
                {
                    int numXfs = data.ImageIndex[i].Transforms.Length;
                    data.ImageIndex[i].PinStates = Enumerable.Repeat(true, numXfs).ToArray();
                    data.ImageIndex[i].TintStates = Enumerable.Repeat(true, numXfs).ToArray();
                    data.ImageIndex[i].GroupIds = Enumerable.Repeat(0u, numXfs).ToArray();
                }
            }

            // Default models to pinned, if they're local.  Poly assets are unpinned.
            if (data.ModelIndex != null)
            {
                for (int i = 0; i < data.ModelIndex.Length; ++i)
                {
                    if (data.ModelIndex[i].PinStates == null)
                    {
                        int numXfs = (data.ModelIndex[i].Transforms != null) ?
                            data.ModelIndex[i].Transforms.Length :
                            data.ModelIndex[i].RawTransforms.Length;
                        data.ModelIndex[i].PinStates = new bool[numXfs];
                    }

                    for (int j = 0; j < data.ModelIndex[i].PinStates.Length; ++j)
                    {
                        data.ModelIndex[i].PinStates[j] = (data.ModelIndex[i].Location.GetLocationType() !=
                            Model.Location.Type.IcosaAssetId);
                    }
                }
            }

            data.SchemaVersion = 1;
        }

        // Append value to array, creating array if necessary
        static T[] SafeAppend<T>(T[] array, T value)
        {
            T[] asArray = { value };
            return (array == null) ? asArray : array.Concat(asArray).ToArray();
        }

        // SchemaVersion 2: M19
        // Converts data.ModelIndex[].InSet to data.ModelIndex[].RawTransforms[]
        // This changes the behavior slightly: sets are immovable, but RawTransforms[] can be unpinned.
        // This essentially removes the experimental Set feature.
        static void UpgradeSchema_1to2(SketchMetadata data)
        {
            Debug.Assert(data.SchemaVersion == 1);
            if (data.ModelIndex == null) { return; }
            foreach (TiltModels75 tm75 in data.ModelIndex)
            {
                if (!tm75.InSet_deprecated) { continue; }
                // Only one of Transforms[] or RawTransforms[] can be non-null.
                // Therefore, we can only append to RawTransforms[] if Transforms[] is null.
                if (tm75.Transforms != null)
                {
                    Debug.LogError("Cannot upgrade InSet if Transforms[] is non-null");
                    continue;
                }
                tm75.InSet_deprecated = false;
                tm75.m_rawTransforms = SafeAppend(tm75.m_rawTransforms, TrTransform.identity);
                tm75.PinStates = SafeAppend(tm75.PinStates, true);
            }
            data.SchemaVersion = 2;
        }

        static void UpgradeSchema_2to3(SketchMetadata data)
        {
            Debug.Assert(data.SchemaVersion == 2);
            data.SchemaVersion = 3;
        }
    }
} // namespace TiltBrush
