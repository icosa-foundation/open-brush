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
using UnityEngine.Serialization;

namespace TiltBrush
{

    /// Used to store per-platform configuration data and constants.
    /// As with Config, despite being public, all this data should be considered read-only.
    /// TODO: .net 4.6 allows us to have serialized read-only fields
    [CreateAssetMenu(fileName = "PlatformConfig", menuName = "Per Platform Config", order = 1)]
    public class PlatformConfig : ScriptableObject
    {
        // Bounds the number of input verts we can send to the hull generator.
        // Empirically, numVerts <= .6 * numKnots.
        public int HullBrushMaxVertInputs;

        // Bounds the number of knots to allow when generating geometry.
        // The bulk of CPU time is in hull generation, so this isn't as useful as the above.
        public int HullBrushMaxKnots;

        [System.Serializable]
        public sealed class BooleanPreviewLimits
        {
            [Min(1)] public int MaxFaces;
            [Min(1)] public int MaxVertices;
            [Tooltip("Sum of faces and vertices across potentially overlapping inputs.")]
            [Min(1)] public int MaxTotalFacesAndVertices;
            [Tooltip("Sum of the products of the two face counts for each potential Boolean.")]
            [Min(1)] public int MaxFacePairs;
            [Min(1)] public int MaxActiveCutters;
            [Tooltip("Switch to cutter shapes when a live Boolean preview takes longer than this.")]
            [Min(0)] public float MaxMilliseconds;
        }

        [Tooltip("Limits on live Blocks Boolean previews. Applying the operation always uses the full geometry.")]
        public BooleanPreviewLimits BlocksBooleanPreview = new();

        // If a Reference Image file is beyond this size, we won't attempt to load it.
        public int ReferenceImagesMaxFileSize;

        // If a Reference Image's dimensions are beyond this size, we won't attempt to load it.
        public int ReferenceImagesMaxDimension;

        // If a Reference Image's dimensions are beyond this size but less than the max dimension, we
        // will attempt to load it but resize it to a more manageable size.
        public int ReferenceImagesResizeDimension;

        // If the cache for a given sketch set (e.g., curated, liked) exceeds
        // this size in bytes, prune it back down.
        public long SketchSetMaxCacheSize;

        public int MemoryWarningVertCount;

        public int GetMemoryWarningVertCount(int userOverride = 0)
        {
            if (userOverride > 0)
            {
                return userOverride;
            }
            if (userOverride < 0)
            {
                Debug.LogWarning($"[MOBILE_VERTEX_LIMITS] Ignoring negative user config " +
                    $"MemoryWarningVertCount={userOverride}; using automatic device selection");
            }
#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var build = new AndroidJavaClass("android.os.Build");
                string manufacturer = build.GetStatic<string>("MANUFACTURER");
                string model = build.GetStatic<string>("MODEL");
                string device = build.GetStatic<string>("DEVICE");
                string product = build.GetStatic<string>("PRODUCT");
                bool isSteamFrame = SteamManager.IsSteamFrame;
                int limit = MobileVertexLimits.GetMemoryWarningVertCount(
                    manufacturer, model, device, product, MemoryWarningVertCount, isSteamFrame);
                return limit;
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[MOBILE_VERTEX_LIMITS] Device detection failed: {ex.Message}; " +
                    $"using warningVertices={MemoryWarningVertCount}");
            }
#endif
            return MemoryWarningVertCount;
        }

        // On some platforms (eg Android) the C# FileSystemWatcher API does not seem to work.
        // In that case we need to use some manual workarounds. This can be used to test those
        // workarounds even on Windows.
        public bool UseFileSystemWatcher;

        // Autosave is currently disabled on Quest.
        // Maybe we should tune the interval instead, or kNanoSecondsPerSnapshotSlice, or both?
        public bool EnableAutosave;

        [Header("Loading")]
        public float QuickLoadMaxDistancePerFrame;

        // Intro sketch shown in the non-first run
        public GameObject IntroSketchPrefab;

        [Header("Poly")]
        [Tooltip("Preload Poly models while browsing, without requiring the user to click")]
        [FormerlySerializedAs("EnablePolyPreload")]
        public bool EnableIcosaPreload;
        [Tooltip("Workaround for b/150868218, but the workaround requires lots of memory")]
        public bool AvoidUploadHandlerFile;

        [Header("Export")]
        // Fbx export will crash if the fbx library isn't available
        public bool EnableExportFbx;
        // This should be okay to enable on both platforms.
        public bool EnableExportGlb;
        // Json export generates a ton of garbage and is not very useful any more
        public bool EnableExportJson;
        // Usd export will crash if the usd libraries aren't available
        public bool EnableExportUsd;
        // Trade off increased disk-space and export time for reduced memory
        public bool EnableExportMemoryOptimization;

        [Header("Multicam")]
        // preview image shown in multicam. Otherwise the picture is taken through the viewfinder.
        public bool EnableMulticamPreview;
        // Multicam styles available to use.
        public MultiCamStyle[] EnabledMulticamStyles;
        // The maximum size of a snapshot allowed in either dimension.
        public int MaxSnapshotDimension;
        // A mapping between the framerate and the frame gap between multicam previews.
        // (Leave empty to not have any gaps)
        public AnimationCurve FrameRateToPreviewRenderGap;
    }
} // namespace TiltBrush
