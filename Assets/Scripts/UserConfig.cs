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

// UAC1001/UAC1015 are Unity's serialization analyzer reporting fields that *Unity's*
// serializer skips - System.Guid, Dictionary<>, nullable types. The classes in this
// file are never serialized by Unity: they are JSON DTOs round-tripped by
// Newtonsoft.Json, which handles all of those types fine. So the warnings are false
// positives and the code is correct as written.
//
// Do NOT silence them by adding [NonSerialized] to the fields. Newtonsoft honours that
// attribute and would silently stop reading and writing them.
//
// A pragma is used rather than an .editorconfig entry because Unity compiles through
// Bee rather than the generated .csproj and does not pass the analyzer config through,
// so dotnet_diagnostic severity settings there have no effect. Verified: adding them
// changed nothing across two recompiles.
#pragma warning disable UAC1001, UAC1015

using System;
using System.Collections.Generic;
using Newtonsoft.Json;
using UnityEngine;
using UnityEngine.Serialization;

namespace TiltBrush
{

    // Use "struct" instead of "class" to prohibit the use of default values,
    // which won't work the way you want. Use Nullable<> instead.
    [Serializable]
    public class UserConfig
    {
        [Serializable]
        public struct HandtrackingConfig
        {
            // Experimental menu ray: finger (default), aim or pinch.
            public string RayMode;
            // Pinch detector: openxr (default) or xrhands.
            public string PinchMode;
            // Use a closed fist for grabbing instead of interpreting a pinch by context.
            public bool UseExplicitGrab;
            // Optional five minimum full-curl values: thumb, index, middle, ring, little.
            // Omitted uses the Aura-tested defaults: 0.05, 0.75, 0.75, 0.75, 0.70.
            public float[] FistMinimumCurl;
            // Enable hand bridge, gesture, subsystem, visualizer and permission diagnostics.
            // Errors and actionable warnings remain enabled regardless of this flag.
            public bool DebugLogging;
        }

        public HandtrackingConfig Handtracking;

        [Serializable]
        public struct PanelsConfig
        {
            // Shared translation of the wand-panel layout in view-only mode, in metres
            // along the wand's local axes. Omitted values use 0 right, 0.015 up, 0.2 forward.
            public float? ViewOnlyOffsetRight;
            public float? ViewOnlyOffsetUp;
            public float? ViewOnlyOffsetForward;
        }

        public PanelsConfig Panels;

        [Serializable]
        public struct PostProcessingFxConfig
        {
            // Null leaves bloom at its default amount of 1 for every quality level.
            public float? BloomAmount;
            // Null uses the renderer's default bloom threshold for the current HDR mode.
            public float? BloomThreshold;
        }

        public PostProcessingFxConfig PostProcessingFx;

        [Serializable]
        public struct PluginWebRequestRule
        {
            // Exact host, HTTP methods, and response categories documented in
            // Support/PluginWebRequestRules.md.
            public string Host;
            public string[] Methods;
            public string[] FileTypes;
        }

        [Serializable]
        public struct YouTubeConfig
        {
            public string ChannelID;
        }
        public YouTubeConfig YouTube;

        [Serializable]
        public struct SplatsConfig
        {
            // Null leaves the imported asset or library/project default unchanged.
            public int? SHDegree;
            public float? SplatDownscaleFactor;
            // User-facing frame interval: 1 sorts every frame, 2 every other frame.
            public int? SortEveryNFrames;
            public float? DepthPrepassAlphaCutoff;
            public float? CameraTranslationRefreshThreshold;
            public float? CameraRotationRefreshThreshold;
            public bool? EnableGlobalSort;
            public float? PruneOpacityBelow;
            public float? PruneScaleFractionAbove;

            internal Gsplat.GsplatImportFilter CreateImportFilter()
            {
                // Requiring both values avoids enabling pruning by default.
                if (!PruneOpacityBelow.HasValue || !PruneScaleFractionAbove.HasValue) return null;
                return new Gsplat.GsplatImportFilter(PruneOpacityBelow.Value, PruneScaleFractionAbove.Value);
            }

            internal void ApplyTo(Gsplat.GsplatRenderer renderer, Gsplat.GsplatSettings settings)
            {
                if (SHDegree.HasValue)
                {
                    renderer.SHDegree = Mathf.Clamp(SHDegree.Value, 0, renderer.GsplatAsset.SHBands);
                }
                if (SplatDownscaleFactor.HasValue)
                {
                    renderer.SplatDownscaleFactor = ClampFinite(SplatDownscaleFactor.Value, 0, 1);
                }
                if (SortEveryNFrames.HasValue)
                {
                    int interval = Math.Max(1, SortEveryNFrames.Value);
                    renderer.SortMode = interval == 1
                        ? Gsplat.GsplatRenderer.GsplatSortMode.Always
                        : Gsplat.GsplatRenderer.GsplatSortMode.SortEveryNFrames;
                    // UnitySplats converts the full interval to skipped frames internally.
                    renderer.SortRefreshRate = (uint)interval;
                }
                if (DepthPrepassAlphaCutoff.HasValue)
                {
                    settings.DepthPrepassAlphaCutoff = ClampFinite(DepthPrepassAlphaCutoff.Value, 0, 1.1f);
                }
                if (CameraTranslationRefreshThreshold.HasValue)
                {
                    settings.CameraTranslationRefreshTreshold =
                        ClampFinite(CameraTranslationRefreshThreshold.Value, 0.05f, 1);
                }
                if (CameraRotationRefreshThreshold.HasValue)
                {
                    settings.CameraRotationRefreshTreshold =
                        ClampFinite(CameraRotationRefreshThreshold.Value, 0.2f, 30);
                }
                if (EnableGlobalSort.HasValue)
                {
                    settings.EnableGlobalSort = EnableGlobalSort.Value;
                }
            }

            private static float ClampFinite(float value, float min, float max)
            {
                if (float.IsNaN(value) || float.IsInfinity(value))
                {
                    throw new ArgumentOutOfRangeException(nameof(value), "Splat settings must be finite.");
                }
                return Mathf.Clamp(value, min, max);
            }
        }
        public SplatsConfig Splats;

        [Serializable]
        public struct FlagsConfig
        {
            // Positive values override the device's vertex warning threshold at startup.
            // Zero (the default) uses automatic device selection.
            public int MemoryWarningVertCount;
            public bool DisableAudio;
            public bool DisableAutosave;
            [FormerlySerializedAs("DisablePoly")] public bool DisableIcosa;
            public bool UnlockScale;
            public bool GuideToggleVisiblityOnly;
            public bool HighResolutionSnapshots; // Deprecated
            public bool ShowDroppedFrames;
            public bool LargeMeshSupport;
            public bool EnableMonoscopicMode;
            private bool m_ForceViewOnly;
            public bool ForceViewOnly
            {
                get
                {
#if OPEN_BRUSH_VIEWER
                    return true;
#else
                    return m_ForceViewOnly;
#endif
                }
                set { m_ForceViewOnly = value; }
            }

            private bool? m_DisableXrMode;
            public bool DisableXrMode
            {
                get
                {
#if UNITY_EDITOR_OSX || UNITY_STANDALONE_OSX
                    return true;
#else
                    return (m_DisableXrMode ?? false) || EnableMonoscopicMode;
#endif
                }
                set { m_DisableXrMode = value; }
            }

            public bool EnableApiRemoteCalls;
            public bool EnableApiCorsHeaders;
            public bool WebScriptsCanControlPlugins;
            public bool EnablePluginWebRequests;
            private PluginWebRequestRule[] m_PluginWebRequestRules;
            public PluginWebRequestRule[] PluginWebRequestRules
            {
                get
                {
                    // Missing or null uses code defaults; an explicit [] stays empty.
                    if (m_PluginWebRequestRules == null)
                    {
                        m_PluginWebRequestRules = new[]
                        {
                            new PluginWebRequestRule
                            {
                                Host = "api.openverse.org",
                                Methods = new[] { "GET" },
                                FileTypes = new[] { "json" }
                            },
                            new PluginWebRequestRule
                            {
                                Host = "upload.wikimedia.org",
                                Methods = new[] { "GET" },
                                FileTypes = new[] { "image" }
                            },
                            new PluginWebRequestRule
                            {
                                Host = "avatars.openbrush.app",
                                Methods = new[] { "GET" },
                                FileTypes = new[] { "image" }
                            },
                            new PluginWebRequestRule
                            {
                                Host = "icosa.gallery",
                                Methods = new[] { "GET" },
                                FileTypes = new[] { "any" }
                            },
                            new PluginWebRequestRule
                            {
                                Host = "openbrush.app",
                                Methods = new[] { "GET" },
                                FileTypes = new[] { "any" }
                            }
                        };
                    }
                    return m_PluginWebRequestRules;
                }
                set { m_PluginWebRequestRules = value; }
            }
            public bool EnablePluginClipboardAccess;

            bool? m_AdvancedKeyboardShortcuts;
            public bool AdvancedKeyboardShortcuts
            {
                get
                {
                    return m_AdvancedKeyboardShortcuts ?? false;
                }
                set { m_AdvancedKeyboardShortcuts = value; }
            }

            bool? m_PostEffectsOnCapture;
            public bool PostEffectsOnCaptureValid { get { return m_PostEffectsOnCapture != null; } }
            public bool PostEffectsOnCapture
            {
                get { return m_PostEffectsOnCapture ?? true; }
                set { m_PostEffectsOnCapture = value; }
            }

            // Spectator-cam watermark doesn't update on the fly
            // The snapshot/video watermark does, though
            bool? m_ShowWatermark;
            public bool ShowWatermarkValid { get { return m_ShowWatermark != null; } }
            public bool ShowWatermark
            {
                get { return m_ShowWatermark ?? true; }
                set { m_ShowWatermark = value; }
            }

            // This doesn't update on the fly
            bool? m_ShowHeadset;
            public bool ShowHeadset
            {
                get { return m_ShowHeadset ?? true; }
                set { m_ShowHeadset = value; }
            }

            // This doesn't update on the fly
            bool? m_ShowControllers;
            public bool ShowControllers
            {
                get { return m_ShowControllers ?? true; }
                set { m_ShowControllers = value; }
            }

            bool? m_SkipIntro;
            public bool SkipIntro
            {
                get { return m_SkipIntro ?? false; }
                set { m_SkipIntro = value; }
            }

            int? m_SnapshotHeight;
            public int SnapshotHeight
            {
                get { return m_SnapshotHeight ?? -1; }
                set { m_SnapshotHeight = value; }
            }

            int? m_SnapshotWidth;
            public int SnapshotWidth
            {
                get { return m_SnapshotWidth ?? -1; }
                set { m_SnapshotWidth = value; }
            }

            public void ClampSnapshotDimensions(int max)
            {
                if (m_SnapshotHeight > max)
                {
                    OutputWindowScript.Error(
                        $"Snapshot height of {m_SnapshotHeight} is not supported. Set to {max} pixels.");
                    m_SnapshotHeight = max;
                }

                if (m_SnapshotWidth > max)
                {
                    OutputWindowScript.Error(
                        $"Snapshot width of {m_SnapshotWidth} is not supported. Set to {max} pixels.");
                    m_SnapshotWidth = max;
                }
            }

            float? m_Fov;
            public bool FovValid { get { return m_Fov != null; } }
            public float Fov
            {
                get { return m_Fov ?? CameraConfig.kFovDefault; }
                set
                {
                    m_Fov = UnityEngine.Mathf.Clamp(value, CameraConfig.kFovMin, CameraConfig.kFovMax);
                    if (m_Fov != value)
                    {
                        OutputWindowScript.Error(string.Format("FOV of '{0}' not supported.", value),
                            string.Format("FOV must be between {0} and {1}.\nFOV set to {2}.",
                                CameraConfig.kFovMin, CameraConfig.kFovMax, m_Fov));
                    }
                }
            }

            private bool? m_IcosaModelPreload;
            public bool IcosaModelPreload
            {
                get
                {
                    // TODO Should we avoid preload if we are running offline rendering?
                    return m_IcosaModelPreload ?? App.PlatformConfig.EnableIcosaPreload;
                }
                set { m_IcosaModelPreload = value; }
            }

            // Models whose reported triangle count exceeds this are not auto-preloaded or previewed in
            // the Icosa panel (they still load when explicitly selected). 0 or negative disables the
            // limit. Triangle count is the only size signal the Icosa API exposes before download.
            private int? m_IcosaMaxPreviewTriangleCount;
            public int IcosaMaxPreviewTriangleCount
            {
                get { return m_IcosaMaxPreviewTriangleCount ?? 200000; }
                set { m_IcosaMaxPreviewTriangleCount = value; }
            }
        }

        public FlagsConfig Flags;

        [Serializable]
        public struct PerformanceConfig
        {
            // Null values retain the active PlatformConfig or quality-level setting.
            public int? HullBrushMaxVertInputs;
            public int? HullBrushMaxKnots;
            public int? ReferenceImagesMaxFileSize;
            public int? ReferenceImagesMaxDimension;
            public int? ReferenceImagesResizeDimension;
            public bool? UseFileSystemWatcher;
            public bool? EnableAutosave;
            public float? QuickLoadMaxDistancePerFrame;
            public bool? AvoidUploadHandlerFile;
            public bool? EnableExportMemoryOptimization;
            public bool? EnableMulticamPreview;
            public int? MaxSnapshotDimension;
            public int? OverrideQuestFoveationLevel;
            public bool? AnisotropicFiltering;
            public bool? BillboardsFaceCameraPosition;
            public int? ShadowMode;
            public int? ShadowResolution;
            public float? ShadowDistance;
            public float? LodBias;
            public int? SkinWeights;

            public void Validate()
            {
                ValidatePositive(ref HullBrushMaxVertInputs, nameof(HullBrushMaxVertInputs));
                ValidatePositive(ref HullBrushMaxKnots, nameof(HullBrushMaxKnots));
                ValidatePositive(ref ReferenceImagesMaxFileSize, nameof(ReferenceImagesMaxFileSize));
                ValidatePositive(ref ReferenceImagesMaxDimension, nameof(ReferenceImagesMaxDimension));
                ValidatePositive(
                    ref ReferenceImagesResizeDimension, nameof(ReferenceImagesResizeDimension));
                ValidatePositive(
                    ref QuickLoadMaxDistancePerFrame, nameof(QuickLoadMaxDistancePerFrame));
                ValidatePositive(ref MaxSnapshotDimension, nameof(MaxSnapshotDimension));
                ValidateRange(
                    ref OverrideQuestFoveationLevel, 0, 3, nameof(OverrideQuestFoveationLevel));
                ValidateEnum<ShadowQuality>(ref ShadowMode, nameof(ShadowMode));
                ValidateEnum<ShadowResolution>(ref ShadowResolution, nameof(ShadowResolution));
                ValidateNonNegative(ref ShadowDistance, nameof(ShadowDistance));
                ValidatePositive(ref LodBias, nameof(LodBias));
                ValidateEnum<SkinWeights>(ref SkinWeights, nameof(SkinWeights));
            }

            private static void ValidatePositive(ref int? value, string settingName)
            {
                if (value.HasValue && value.Value <= 0)
                {
                    LogInvalidValue(settingName, value.Value);
                    value = null;
                }
            }

            private static void ValidatePositive(ref float? value, string settingName)
            {
                if (value.HasValue &&
                    (value.Value <= 0 || float.IsNaN(value.Value) || float.IsInfinity(value.Value)))
                {
                    LogInvalidValue(settingName, value.Value);
                    value = null;
                }
            }

            private static void ValidateNonNegative(ref float? value, string settingName)
            {
                if (value.HasValue &&
                    (value.Value < 0 || float.IsNaN(value.Value) || float.IsInfinity(value.Value)))
                {
                    LogInvalidValue(settingName, value.Value);
                    value = null;
                }
            }

            private static void ValidateRange(
                ref int? value, int minimum, int maximum, string settingName)
            {
                if (value.HasValue && (value.Value < minimum || value.Value > maximum))
                {
                    LogInvalidValue(settingName, value.Value);
                    value = null;
                }
            }

            private static void ValidateEnum<T>(ref int? value, string settingName)
                where T : struct
            {
                if (value.HasValue && !Enum.IsDefined(typeof(T), value.Value))
                {
                    LogInvalidValue(settingName, value.Value);
                    value = null;
                }
            }

            private static void LogInvalidValue(string settingName, object value)
            {
                Debug.LogWarning(
                    $"[PerformanceOverrides] Ignoring invalid {settingName} value {value}.");
            }
        }

        public PerformanceConfig Performance;

        public static class PerformanceOverrides
        {
            // Read the struct on each access so RefreshUserConfig takes effect immediately.
            private static PerformanceConfig o => App.UserConfig.Performance;
            public static int HullBrushMaxVertInputs => o.HullBrushMaxVertInputs ?? App.PlatformConfig.HullBrushMaxVertInputs;
            public static int HullBrushMaxKnots => o.HullBrushMaxKnots ?? App.PlatformConfig.HullBrushMaxKnots;
            public static int ReferenceImagesMaxFileSize => o.ReferenceImagesMaxFileSize ?? App.PlatformConfig.ReferenceImagesMaxFileSize;
            public static int ReferenceImagesMaxDimension => o.ReferenceImagesMaxDimension ?? App.PlatformConfig.ReferenceImagesMaxDimension;
            public static int ReferenceImagesResizeDimension => o.ReferenceImagesResizeDimension ?? App.PlatformConfig.ReferenceImagesResizeDimension;
            public static bool UseFileSystemWatcher => o.UseFileSystemWatcher ?? App.PlatformConfig.UseFileSystemWatcher;
            public static bool EnableAutosave => o.EnableAutosave ?? App.PlatformConfig.EnableAutosave;
            public static float QuickLoadMaxDistancePerFrame => o.QuickLoadMaxDistancePerFrame ?? App.PlatformConfig.QuickLoadMaxDistancePerFrame;
            public static bool AvoidUploadHandlerFile => o.AvoidUploadHandlerFile ?? App.PlatformConfig.AvoidUploadHandlerFile;
            public static bool EnableExportMemoryOptimization => o.EnableExportMemoryOptimization ?? App.PlatformConfig.EnableExportMemoryOptimization;
            public static bool EnableMulticamPreview => o.EnableMulticamPreview ?? App.PlatformConfig.EnableMulticamPreview;
            public static int MaxSnapshotDimension => o.MaxSnapshotDimension ?? App.PlatformConfig.MaxSnapshotDimension;
            public static int? OverrideQuestFoveationLevel => o.OverrideQuestFoveationLevel;
            public static bool? AnisotropicFiltering => o.AnisotropicFiltering;
            public static bool? BillboardsFaceCameraPosition => o.BillboardsFaceCameraPosition;
            public static int? ShadowMode => o.ShadowMode;
            public static int? ShadowResolution => o.ShadowResolution;
            public static float? ShadowDistance => o.ShadowDistance;
            public static float? LodBias => o.LodBias;
            public static int? SkinWeights => o.SkinWeights;
        }

        public void ApplyPerformanceLimits()
        {
            PerformanceConfig performance = Performance;
            performance.Validate();
            Performance = performance;

            FlagsConfig flags = Flags;
            flags.ClampSnapshotDimensions(PerformanceOverrides.MaxSnapshotDimension);
            Flags = flags;
        }

        [Serializable]
        public struct DemoConfig
        {
            public bool Enabled;
            public uint? Duration;
            public bool PublishAutomatically;

            private string m_PublishTitle;
            public string PublishTitle
            {
                get { return m_PublishTitle ?? $"Sketch from {App.kAppDisplayName} demo"; }
                set { m_PublishTitle = value; }
            }

            private string m_PublishDescription;
            public string PublishDescription
            {
                get { return m_PublishDescription ?? ""; }
                set { m_PublishDescription = value; }
            }
        }
        public DemoConfig Demo;

        [Serializable]
        public struct BrushConfig
        {
            private Dictionary<string, string[]> m_AddTagsToBrushes;
            private Dictionary<string, string[]> m_RemoveTagsFromBrushes;
            private string[] m_IncludeTags;
            private string[] m_ExcludeTags;

            public Dictionary<string, string[]> AddTagsToBrushes
            {
                get => m_AddTagsToBrushes ?? (m_AddTagsToBrushes = new Dictionary<string, string[]>());
                set => m_AddTagsToBrushes = value;
            }

            public Dictionary<string, string[]> RemoveTagsFromBrushes
            {
                get => m_RemoveTagsFromBrushes ?? (m_RemoveTagsFromBrushes = new Dictionary<string, string[]>());
                set => m_RemoveTagsFromBrushes = value;
            }

            public string[] IncludeTags
            {
                get
                {
                    if (m_IncludeTags == null)
                    {
                        m_IncludeTags = new[] { "default", "experimental" };
                    }
                    return m_IncludeTags;
                }
                set => m_IncludeTags = value;
            }

            public string[] ExcludeTags
            {
                get => m_ExcludeTags ?? (ExcludeTags = Array.Empty<string>());
                set => m_ExcludeTags = value;
            }
        }
        public BrushConfig Brushes;

        [Serializable]
        public struct ImportConfig
        {
            public bool UseLegacyObjForIcosa;
        }

        [Serializable]
        public struct ExportConfig
        {
            // Write float32 linear-depth TIFFs alongside Gaussian splat pose captures.
            bool? m_ExportGaussianSplatDepth;
            public bool ExportGaussianSplatDepth
            {
                get { return m_ExportGaussianSplatDepth ?? false; }
                set { m_ExportGaussianSplatDepth = value; }
            }

            bool? m_ExportBinaryFbx;
            public bool ExportBinaryFbx
            {
                get { return m_ExportBinaryFbx ?? true; }
                set { m_ExportBinaryFbx = value; }
            }

            string m_ExportFbxVersion;
            public string ExportFbxVersion
            {
                get { return m_ExportFbxVersion ?? "FBX201400"; }
                set { m_ExportFbxVersion = value; }
            }

            bool? m_ExportStrokeTimestamp;
            public bool ExportStrokeTimestamp
            {
                get { return m_ExportStrokeTimestamp ?? true; }
                set { m_ExportStrokeTimestamp = value; }
            }

            // Used by UnityGLTF exporter
            bool? m_ExportStrokeMetadata;
            public bool ExportStrokeMetadata
            {
                get { return m_ExportStrokeMetadata ?? false; }
                set { m_ExportStrokeMetadata = value; }
            }

            // Used by UnityGLTF exporter
            bool? m_KeepStrokes;
            public bool KeepStrokes
            {
                get { return m_KeepStrokes ?? false; }
                set { m_KeepStrokes = value; }
            }

            // Used by UnityGLTF exporter
            bool? m_KeepGroups;
            public bool KeepGroups
            {
                get { return m_KeepGroups ?? true; }
                set { m_KeepGroups = value; }
            }

            // Used by UnityGLTF exporter
            private bool? m_ExportEnvironment;
            public bool ExportEnvironment
            {
                get { return m_ExportEnvironment ?? false; }
                set { m_ExportEnvironment = value; }
            }

            // Used by UnityGLTF exporter
            private bool? m_ExportCustomSkybox;
            public bool ExportCustomSkybox
            {
                get { return m_ExportCustomSkybox ?? false; }
                set { m_ExportCustomSkybox = value; }
            }

            private Dictionary<string, bool> m_Formats;
            [JsonProperty]
            public Dictionary<string, bool> Formats
            {
                get { return m_Formats ?? null; }
                set => m_Formats = value;
            }
        }

        public ImportConfig Import;
        public ExportConfig Export;

        [Serializable]
        public struct SharingConfig
        {
            public string IcosaApiRoot;
            public string IcosaHomePage;
            public bool UseNewGlb;
        }
        public SharingConfig Sharing;

        [Serializable]
        public struct IdentityConfig
        {
            public string Author;
        }
        public IdentityConfig User;

        [Serializable]
        public struct VideoConfig
        {
            // Default values and limits.
            private const float kDefaultFps = 30f;
            private const float kDefaultOfflineFps = 60f;
            private const float kMinFps = 1f;
            private const float kMaxFps = 60f;
            private const float kMaxOfflineFps = 1000f;
            private const int kDefaultRes = 1280;
            private const int kDefaultOfflineRes = 1920;
            private const int kMinRes = 640;
            private const int kMaxRes = 2560;
            private const int kMaxOfflineRes = 8000;
            private const string kDefaultContainer = "mp4";
            private static readonly List<string> kSupportedContainers = new List<string>
            {
                "mp4", "mov", "avi", "mpeg", "ogv", "ogx",
            };

            private const string kDefaultVideoEncoder = "h.264";
            private static readonly List<string> kSupportedVideoEncoders = new List<string>
            {
                "h.264", "h.265",
            };

            // x264/x265 constant rate factor: lower is higher quality. 18 is close to visually lossless
            // for x264; x265 at the same value is higher quality still.
            private const int kDefaultQuality = 18;
            private const int kMinQuality = 0;
            private const int kMaxQuality = 51;
            // Live capture must encode in real time, offline renders can afford a slower preset.
            private const string kDefaultLivePreset = "faster";
            private const string kDefaultOfflinePreset = "slow";
            private static readonly List<string> kSupportedPresets = new List<string>
            {
                "ultrafast", "superfast", "veryfast", "faster", "fast",
                "medium", "slow", "slower", "veryslow",
            };

            private const float kDefaultSmoothing = 0.98f;
            private const float kDefaultOdsPoleCollapsing = 1.0f;

            float? m_FPS;
            public float FPS
            {
                get { return m_FPS ?? kDefaultFps; }
                set
                {
                    m_FPS = UnityEngine.Mathf.Clamp(value, kMinFps, kMaxFps);
                    if (m_FPS != value)
                    {
                        OutputWindowScript.Error(string.Format("Video FPS of '{0}' not supported.", value),
                            string.Format("FPS must be between {0} and {1}.\nFPS set to {2}.",
                                UnityEngine.Mathf.RoundToInt(kMinFps),
                                UnityEngine.Mathf.RoundToInt(kMaxFps), m_FPS));
                    }
                }
            }

            float? m_OfflineFps;
            public float OfflineFPS
            {
                get { return m_OfflineFps ?? kDefaultOfflineFps; }
                set
                {
                    m_OfflineFps = UnityEngine.Mathf.Clamp(value, kMinFps, kMaxOfflineFps);
                    if (OfflineFPS != value)
                    {
                        OutputWindowScript.Error(string.Format("Offline Video FPS of '{0}' not supported.", value),
                            string.Format("FPS must be between {0} and {1}.\nFPS set to {2}.",
                                UnityEngine.Mathf.RoundToInt(kMinFps),
                                UnityEngine.Mathf.RoundToInt(kMaxOfflineFps), OfflineFPS));
                    }
                }
            }

            float? m_Fov;
            public bool FovValid { get { return m_Fov != null; } }
            public float Fov
            {
                get { return m_Fov ?? CameraConfig.kFovDefault; }
                set
                {
                    m_Fov = UnityEngine.Mathf.Clamp(value, CameraConfig.kFovMin, CameraConfig.kFovMax);
                    if (m_Fov != value)
                    {
                        OutputWindowScript.Error(string.Format("FOV of '{0}' not supported.", value),
                            string.Format("FOV must be between {0} and {1}.\nFOV set to {2}.",
                                CameraConfig.kFovMin, CameraConfig.kFovMax, m_Fov));
                    }
                }
            }

            bool? m_UsePngForFrameSequence;
            public bool UsePngForFrameSequence
            {
                get { return m_UsePngForFrameSequence ?? false; }
                set
                {
                    m_UsePngForFrameSequence = value;
                }
            }

            bool? m_ForceFrameSequenceRender;
            public bool ForceFrameSequenceRender
            {
                get { return m_ForceFrameSequenceRender ?? false; }
                set
                {
                    m_ForceFrameSequenceRender = value;
                }
            }

            int? m_Resolution;
            public int Resolution
            {
                get { return m_Resolution ?? kDefaultRes; }
                set
                {
                    m_Resolution = UnityEngine.Mathf.Clamp(value, kMinRes, kMaxRes);
                    if (m_Resolution != value)
                    {
                        OutputWindowScript.Error(string.Format("Video Resolution of '{0}' not supported.", value),
                            string.Format("Resolution must be between {0} and {1}.\nResolution set to {2}.",
                                kMinRes, kMaxRes, m_Resolution));
                    }
                }
            }

            int? m_OfflineResolution;
            public bool OfflineResolutionValid { get { return m_OfflineResolution != null; } }
            public int OfflineResolution
            {
                get { return m_OfflineResolution ?? kDefaultOfflineRes; }
                set
                {
                    m_OfflineResolution = UnityEngine.Mathf.Clamp(value, 640, kMaxOfflineRes);
                    if (m_OfflineResolution != value)
                    {
                        OutputWindowScript.Error(string.Format("Video Resolution of '{0}' not supported.", value),
                            string.Format("Resolution must be between {0} and {1}.\nResolution set to {2}.",
                                kMinRes, kMaxOfflineRes, m_OfflineResolution));
                    }
                }
            }

            private bool? m_SaveCameraPath;
            public bool SaveCameraPath
            {
                get { return m_SaveCameraPath ?? true; }
                set
                {
                    m_SaveCameraPath = value;
                }
            }

            string m_VideoEncoder;
            public string Encoder
            {
                get { return m_VideoEncoder ?? kDefaultVideoEncoder; }
                set
                {
                    string lowered = value.ToLowerInvariant();
                    if (kSupportedVideoEncoders.Contains(lowered))
                    {
                        m_VideoEncoder = lowered;
                    }
                    else
                    {
                        m_VideoEncoder = null;
                        OutputWindowScript.Error(
                            $"VideoEncoder '{lowered}' not supported in {App.kConfigFileName}",
                            string.Format("Supported: {0}.\nContainer type set to {1}.",
                                string.Join(", ", kSupportedVideoEncoders.ToArray()),
                                kDefaultVideoEncoder));
                    }
                }
            }

            int? m_Quality;
            public int Quality
            {
                get { return m_Quality ?? kDefaultQuality; }
                set
                {
                    m_Quality = UnityEngine.Mathf.Clamp(value, kMinQuality, kMaxQuality);
                    if (m_Quality != value)
                    {
                        OutputWindowScript.Error($"Video Quality of '{value}' not supported.",
                            $"Quality (CRF) must be between {kMinQuality} and {kMaxQuality}.\nQuality set to {m_Quality}.");
                    }
                }
            }

            string m_Preset;
            public string GetPreset(bool offline)
            {
                return m_Preset ?? (offline ? kDefaultOfflinePreset : kDefaultLivePreset);
            }
            public string Preset
            {
                get { return m_Preset; }
                set
                {
                    string lowered = value.ToLowerInvariant();
                    if (kSupportedPresets.Contains(lowered))
                    {
                        m_Preset = lowered;
                    }
                    else
                    {
                        m_Preset = null;
                        OutputWindowScript.Error(
                            $"Video Preset '{lowered}' not supported in {App.kConfigFileName}",
                            $"Supported: {string.Join(", ", kSupportedPresets)}.\n" +
                            $"Preset set to {kDefaultLivePreset} (live) / {kDefaultOfflinePreset} (offline).");
                    }
                }
            }

            string m_ContainerType;
            public string ContainerType
            {
                get { return m_ContainerType ?? kDefaultContainer; }
                set
                {
                    string lowered = value.ToLowerInvariant();
                    if (kSupportedContainers.Contains(lowered))
                    {
                        m_ContainerType = lowered;
                    }
                    else
                    {
                        m_ContainerType = null;
                        OutputWindowScript.Error(
                            $"ContainerType '{lowered}' not supported in {App.kConfigFileName}",
                            string.Format("Supported: {0}.\nContainer type set to {1}.",
                                string.Join(", ", kSupportedContainers.ToArray()), kDefaultContainer));
                    }
                }
            }

            float? m_CameraSmoothing;
            public bool CameraSmoothingValid { get { return m_CameraSmoothing != null; } }
            public float CameraSmoothing
            {
                get { return m_CameraSmoothing ?? kDefaultSmoothing; }
                set
                {
                    m_CameraSmoothing = UnityEngine.Mathf.Clamp01(value);
                    if (m_CameraSmoothing != value)
                    {
                        OutputWindowScript.Error(string.Format("Camera smoothing of '{0}' not supported.", value),
                            string.Format("Smoothing must be between 0 and 1.\nSmoothing set to {0}.",
                                m_CameraSmoothing));
                    }
                }
            }

            float? m_OdsPoleCollapsing;
            public float OdsPoleCollapsing
            {
                get { return m_OdsPoleCollapsing ?? kDefaultOdsPoleCollapsing; }
                set
                {
                    m_OdsPoleCollapsing = UnityEngine.Mathf.Clamp01(value);
                    if (m_OdsPoleCollapsing != value)
                    {
                        OutputWindowScript.Error(string.Format("Pole Collapsing of '{0}' not supported.", value),
                            string.Format("Smoothing must be between 0 and 1.\nPole Collapsing set to {0}.",
                                m_OdsPoleCollapsing));
                    }
                }
            }
        }

        public VideoConfig Video;

        // Settings for the QA testing panel.
        [Serializable]
        public struct TestingConfig
        {
            public Dictionary<Guid, Guid> BrushReplacementMap
            {
                get
                {
                    Dictionary<Guid, Guid> results = new Dictionary<Guid, Guid>();
                    if (string.IsNullOrEmpty(BrushReplacements))
                    {
                        return results;
                    }
                    var replacements = BrushReplacements.Split(',');
                    foreach (string replacement in replacements)
                    {
                        string[] pair = replacement.Split('=');
                        if (pair.Length == 2)
                        {
                            if (pair[0] == "*")
                            {
                                Guid guid = new Guid(pair[1]);
                                foreach (var brush in App.Instance.ManifestFull.Brushes)
                                {
                                    results.Add(brush.m_Guid, guid);
                                }
                            }
                            else
                            {
                                results.Add(new Guid(pair[0]), new Guid(pair[1]));
                            }
                        }
                        else
                        {
                            OutputWindowScript.Error("BrushReplacement should be of the form:\n" +
                                "brushguidA=brushguidB,brushguidC=brushguidD");
                        }
                    }
                    return results;
                }
            }

            public bool Enabled;
            public string InputFile;
            public string OutputFile;
            public bool ResetPromos;
            public bool FirstRun;
            public string BrushReplacements;
        }
        public TestingConfig Testing;

        // Profiling Settings
        [Serializable]
        public struct ProfilingConfig
        {
            public const int kDefaultScreenshotResolution = 1000;
            public string[] ProfilingFunctions { get; private set; }
            public ProfilingManager.Mode ProfilingMode { get; private set; }

            public string Mode
            {
                set
                {
                    try
                    {
                        ProfilingMode = (ProfilingManager.Mode)Enum.Parse(typeof(ProfilingManager.Mode), value);
                    }
                    catch (ArgumentException)
                    {
                        OutputWindowScript.Error(string.Format("'{0}' is not a valid profiling mode.", value));
                    }
                }
            }

            public string Functions
            {
                set { ProfilingFunctions = value.Split(','); }
            }

            public string ProfileName;
            public string ProfileFilename;
            public string SketchToLoad;
            public bool AutoProfile;
            public bool ShowControllers;

            public float Duration
            {
                get { return m_Duration.HasValue ? m_Duration.Value : 5f; }
                set { m_Duration = value; }
            }
            private float? m_Duration;

            public bool Csv;

            // Any invalid quality level is ignored.
            private int? m_QualityLevel;
            public int QualityLevel
            {
                get { return m_QualityLevel.HasValue ? m_QualityLevel.Value : -1; }
                set { m_QualityLevel = value; }
            }

            public float ViewportScaling { get; set; }
            // Automatic-quality timings are real seconds, independent of display refresh rate.
            private float? m_QualitySettlingSeconds;
            public float QualitySettlingSeconds
            {
                get { return m_QualitySettlingSeconds ?? 1f; }
                set { m_QualitySettlingSeconds = value; }
            }
            private float? m_QualityRecoverySeconds;
            public float QualityRecoverySeconds
            {
                get { return m_QualityRecoverySeconds ?? 10f; }
                set { m_QualityRecoverySeconds = value; }
            }
            private float? m_QualityRetrySeconds;
            public float QualityRetrySeconds
            {
                get { return m_QualityRetrySeconds ?? 30f; }
                set { m_QualityRetrySeconds = value; }
            }
            public float EyeTextureScaling { get; set; }
            public int GlobalMaximumLOD { get; set; }
            // Startup override. Runtime quality changes keep this sample count fixed.
            public int MsaaLevel { get; set; }
            public bool TakeScreenshot { get; set; }
            private int? m_screenshotResolution;

            public int ScreenshotResolution
            {
                get
                {
                    return m_screenshotResolution.HasValue ?
                        m_screenshotResolution.Value : kDefaultScreenshotResolution;
                }
                set { m_screenshotResolution = value; }
            }
            public bool PerfgateOutput { get; set; }

            private float? m_StrokeSimplification;

            public float StrokeSimplification
            {
                get { return m_StrokeSimplification.HasValue ? m_StrokeSimplification.Value : 0f; }
                set { m_StrokeSimplification = value; }
            }

            public bool HasStrokeSimplification
            {
                get { return m_StrokeSimplification.HasValue; }
            }
        }
        public ProfilingConfig Profiling;
    }

} // namespace TiltBrush
