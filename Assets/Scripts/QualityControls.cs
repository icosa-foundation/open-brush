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
using System.Linq;
using JetBrains.Annotations;
using UnityEngine;

namespace TiltBrush
{

    using BloomMode = AppQualitySettingLevels.BloomMode;

    public class QualityControls : MonoBehaviour
    {
        static public QualityControls m_Instance;
        private const string kAutoSimplificationEnabled = "Autosimplification Enabled";

        private List<Camera> m_Cameras;

        public event Action<int> OnQualityLevelChange;

        public RdpStrokeSimplifier StrokeSimplifier { get; private set; }
        public RdpStrokeSimplifier UserStrokeSimplifier { get; private set; }

        /// Non-active cameras need to be explicitly registered by the user.
        /// These special case cameras are ignored on mobile hardware.
        [SerializeField] private List<Camera> m_OptInCamerasForPC;

        /// Cameras can explicitly opt out of this manipulation.
        /// These are ignored on mobile hardware.
        [SerializeField] private List<Camera> m_OptOutCamerasForPC;

        [SerializeField] private bool m_enableHdr = true;
        [SerializeField] private int m_msaaLevel = 1;

        [SerializeField] private AppQualitySettingLevels m_QualityLevels;
        [UsedImplicitly] // on Android
        [SerializeField] private AppQualitySettingLevels m_MobileQualityLevels;

        /// Used to track when quality level actually changes.
        private int m_lastQualityLevel = -1;

        private int m_targetMaxControlPoints = 500000;
        private float m_maxLoadingSimplification = 150f;

        private Queue<double> m_FrameTimeStamps;
        private double m_TimeSinceStart;
        private int m_FramesInLastSecond;

        private readonly AutomaticQualityPolicy m_AutomaticQualityPolicy = new AutomaticQualityPolicy();
        private readonly Dictionary<int, int> m_RuntimeFoveationOverrides = new Dictionary<int, int>();
        private float? m_RuntimeLowerFps;
        private float? m_RuntimeHigherFps;
        private int? m_RuntimeLowerFrames;
        private int? m_RuntimeHigherFrames;
        private bool m_SessionRenderingPrepared;
        private bool m_AutomaticQualityEnabled = true;
        private bool m_ApplicationPaused;
        private bool m_HadMeasurementFocus;
        private int? m_DesktopRenderLevel;
        public int RenderLevel => m_DesktopRenderLevel ?? QualityLevel;

        private bool DesktopXr
        {
            get
            {
#if UNITY_STANDALONE || UNITY_EDITOR
                return !App.Config.IsMobileHardware && App.Config.m_SdkMode == SdkMode.UnityXR &&
                    !App.Config.OfflineRender &&
                    UnityEngine.XR.Management.XRGeneralSettings.Instance?.Manager?.activeLoader != null;
#else
                return false;
#endif
            }
        }

        public bool SupportsAutomaticQuality => App.Config.IsMobileHardware || DesktopXr;

        // Temporary Steam Frame/Lepton compatibility policy.
        // Frame reproduces corruption only when reduced viewports and foveation
        // are combined. Aura retains its separate full-viewport workaround.
        internal static bool RequiresUnfoveatedReducedViewport
        {
            get
            {
#if UNITY_ANDROID && !UNITY_EDITOR
                // ARCore-only and no-headset builds may omit the native OpenXR plugin.
                return UnityEngine.XR.Management.XRGeneralSettings.Instance?.Manager?.activeLoader
                    is UnityEngine.XR.OpenXR.OpenXRLoader &&
                    string.Equals(UnityEngine.XR.OpenXR.OpenXRRuntime.name, "SteamVR/OpenXR",
                        StringComparison.Ordinal);
#else
                return false;
#endif
            }
        }

        public bool AutomaticQualityEnabled
        {
            get => SupportsAutomaticQuality && m_AutomaticQualityEnabled;
            set
            {
                if (value && !SupportsAutomaticQuality)
                    throw new InvalidOperationException("Automatic quality is available on mobile hardware or desktop XR.");
                m_AutomaticQualityEnabled = value;
                if (!value) RestoreDesktopRendering();
                m_AutomaticQualityPolicy.Reset(m_TimeSinceStart);
            }
        }

        public void ConfigureQualityLevel(int level, int msaa, int foveation)
        {
            if (level < 0 || level >= AppQualityLevels.Length)
                throw new ArgumentOutOfRangeException(nameof(level));
            if (msaa != 1 && msaa != 2 && msaa != 4 && msaa != 8)
                throw new ArgumentOutOfRangeException(nameof(msaa));
            if (foveation < 0 || foveation > 3)
                throw new ArgumentOutOfRangeException(nameof(foveation));
            if (msaa != MSAALevel)
                throw new InvalidOperationException($"Session MSAA is fixed at {MSAALevel}x; set Profiling.MsaaLevel and restart to change it.");
            m_RuntimeFoveationOverrides[level] = foveation;
            if (level == QualityLevel) SetQualityLevel(level);
        }

        public void ConfigureQualityThresholds(float lowerFps, float higherFps,
            int lowerFrames, int higherFrames)
        {
            if (float.IsNaN(lowerFps) || float.IsInfinity(lowerFps) || lowerFps <= 0 ||
                float.IsNaN(higherFps) || float.IsInfinity(higherFps) || higherFps <= lowerFps ||
                lowerFrames < 1 || higherFrames < 1)
                throw new ArgumentException("Use positive FPS thresholds with higher > lower, and frame counts >= 1.");
            m_RuntimeLowerFps = lowerFps;
            m_RuntimeHigherFps = higherFps;
            m_RuntimeLowerFrames = lowerFrames;
            m_RuntimeHigherFrames = higherFrames;
            m_AutomaticQualityPolicy.Reset(m_TimeSinceStart);
        }

        /// Index into the active platform's quality ladder, from lowest to highest.
        public int QualityLevel
        {
            get { return QualitySettings.GetQualityLevel(); }
            set { SetQualityLevel(value); }
        }

        public static bool AutosimplifyEnabled
        {
            get { return PlayerPrefs.GetInt(kAutoSimplificationEnabled, 1) == 1; }
            set { PlayerPrefs.SetInt(kAutoSimplificationEnabled, value ? 1 : 0); }
        }

        public float SimplificationLevel
        {
            get { return (StrokeSimplifier == null) ? 0.0f : StrokeSimplifier.Level; }
            set
            {
                SetSimplificationLevel(value, AppQualityLevels[QualityLevel].MaxSimplificationUserStrokes);
            }
        }

        private void SetSimplificationLevel(float level, float maxUserStrokeLevel)
        {
            if (App.UserConfig.Profiling.HasStrokeSimplification)
            {
                level = App.UserConfig.Profiling.StrokeSimplification;
            }
            StrokeSimplifier = new RdpStrokeSimplifier(level);
            UserStrokeSimplifier = new RdpStrokeSimplifier(Mathf.Min(level, maxUserStrokeLevel));
        }

        public int MSAALevel
        {
            get { return UrpPostProcessingController.Instance?.SessionMsaaLevel ?? m_msaaLevel; }
        }

        public bool SessionHdr => m_enableHdr;

        public int FramesInLastSecond => m_FramesInLastSecond;

        public RenderTextureFormat FramebufferFormat
        {
            get
            {
                return m_enableHdr ? RenderTextureFormat.DefaultHDR
                    : RenderTextureFormat.ARGB32;
            }
        }
        public AppQualitySettingLevels AppQualityLevels
        {
            get
            {
#if UNITY_ANDROID || UNITY_IOS
                return m_MobileQualityLevels;
#else
                return m_QualityLevels;
#endif
            }
        }

        public AppQualitySettingLevels.AppQualitySettings AppQualitySettings
        {
            get { return AppQualityLevels[QualityLevel]; }
        }

        public int InitialQualityLevel
        {
            get
            {
                int defaultLevel = App.Config.IsMobileHardware ? AppQualityLevels.Length - 1 : 2;
                int configuredLevel = App.UserConfig.Profiling.QualityLevel;
                return configuredLevel >= 0 && configuredLevel < AppQualityLevels.Length
                    ? configuredLevel : defaultLevel;
            }
        }

        public void PrepareSessionRendering()
        {
            if (m_SessionRenderingPrepared) return;
            m_SessionRenderingPrepared = true;
            m_enableHdr = AppQualityLevels.Hdr;
            m_msaaLevel = App.UserConfig.Profiling.MsaaLevel > 0
                ? App.UserConfig.Profiling.MsaaLevel : AppQualityLevels.MsaaLevel;
            float eyeScale = App.UserConfig.Profiling.EyeTextureScaling > 0
                ? App.UserConfig.Profiling.EyeTextureScaling : AppQualityLevels.EyeTextureScale;
            UnityEngine.XR.XRSettings.eyeTextureResolutionScale = eyeScale;
        }

        void Awake()
        {
            m_Instance = this;

            m_Cameras = new List<Camera>();

            // Apply the quality level.
            PrepareSessionRendering();
            QualityLevel = InitialQualityLevel;
            SimplificationLevel = 0.0f;
        }

        /// Should be called after correct cameras are enabled
        public void Init()
        {
            var cameras = new HashSet<Camera>(
                FindObjectsOfType<Camera>(), new ReferenceComparer<Camera>());
            if (!App.Config.IsMobileHardware)
            {
                cameras.UnionWith(m_OptInCamerasForPC);
                cameras.ExceptWith(m_OptOutCamerasForPC);
            }
            m_Cameras = cameras.Where(x => x.tag != "Ignore").ToList();

            DisableLegacyPostProcessing();

            m_FrameTimeStamps = new Queue<double>();

            // Push current level to camera settings.
            SetQualityLevel(QualityLevel);
        }

        public void ResetFrameMeasurement()
        {
            m_HadMeasurementFocus = false;
            m_FrameTimeStamps?.Clear();
            m_FramesInLastSecond = 0;
            m_AutomaticQualityPolicy.ResetMeasurement(m_TimeSinceStart);
        }

        void OnApplicationPause(bool paused)
        {
            m_ApplicationPaused = paused;
            if (paused) m_HadMeasurementFocus = false;
        }

        void OnApplicationFocus(bool focused)
        {
            if (!focused) m_HadMeasurementFocus = false;
        }

        // Desktop keeps Unity's selected tier as the ceiling. Switching the tier itself
        // would also affect stroke simplification, shader LOD and other scene settings.
        private void SetDesktopRendering(int level)
        {
            var settings = AppQualityLevels[level];
            m_DesktopRenderLevel = level == QualityLevel ? (int?)null : level;
            float scale = App.UserConfig.Profiling.ViewportScaling;
            UnityEngine.XR.XRSettings.renderViewportScale = scale > 0 ? scale : settings.ViewportScale;
            UrpPostProcessingController.Instance?.SetRuntimeBloom(settings.Bloom);
        }

        private void RestoreDesktopRendering()
        {
            if (m_DesktopRenderLevel.HasValue) SetDesktopRendering(QualityLevel);
        }

        private double m_NextRefreshCheck;
        private int m_DesktopLowerFps;
        private int m_DesktopHigherFps;

        private bool HasDesktopRefreshRate()
        {
            var display = UnityEngine.XR.Management.XRGeneralSettings.Instance?.Manager?.activeLoader
                ?.GetLoadedSubsystem<UnityEngine.XR.XRDisplaySubsystem>();
            if (display == null || !display.running)
            {
                m_NextRefreshCheck = 0;
                return false;
            }

            // Avoid querying the native runtime every frame. Recheck after a mode change.
            double now = Time.realtimeSinceStartupAsDouble;
            if (now >= m_NextRefreshCheck)
            {
                m_NextRefreshCheck = now + 1;
                float hz = display.TryGetDisplayRefreshRate(out float reported) ? reported : 0;
                int previous = m_DesktopHigherFps;
                if (!AutomaticQualityPolicy.TryDesktopThresholds(hz,
                        out m_DesktopLowerFps, out m_DesktopHigherFps))
                    m_DesktopHigherFps = 0;
                if (previous != m_DesktopHigherFps) ResetFrameMeasurement();
            }
            return m_DesktopHigherFps > 0;
        }

        void Update()
        {
            if (m_FrameTimeStamps == null) return;
            bool desktop = DesktopXr;
            if (!desktop && !App.Config.IsMobileHardware)
            {
                RestoreDesktopRendering();
                return;
            }
            // Startup, sketch loading and capture are not representative of interactive XR.
            if (desktop && (App.CurrentState != App.AppState.Standard ||
                            VideoRecorderUtils.IsCapturing || !HasDesktopRefreshRate()))
            {
                m_HadMeasurementFocus = false;
                RestoreDesktopRendering();
                return;
            }

            m_TimeSinceStart += Time.unscaledDeltaTime;
            bool focusBlocked = App.Config.m_SdkMode == SdkMode.UnityXR &&
                App.VrSdk != null && App.VrSdk.IsAppFocusBlocked();
            bool compositorBlocked = OverlayManager.m_Instance != null &&
                OverlayManager.m_Instance.BlocksQualityMeasurement;
            if (m_ApplicationPaused || !Application.isFocused || focusBlocked || compositorBlocked)
            {
                m_HadMeasurementFocus = false;
                m_FrameTimeStamps.Clear();
                m_FramesInLastSecond = 0;
                return;
            }
            if (!m_HadMeasurementFocus)
            {
                // Compositor/pause timing is not a measurement of our rendering cost.
                m_FrameTimeStamps.Clear();
                m_FramesInLastSecond = 0;
                m_AutomaticQualityPolicy.ResetMeasurement(m_TimeSinceStart);
                m_HadMeasurementFocus = true;
            }

            // Count actual foreground frames in the last second.
            m_FrameTimeStamps.Enqueue(m_TimeSinceStart);
            m_FramesInLastSecond++;
            double oneSecondAgo = m_TimeSinceStart - 1;
            while (m_FrameTimeStamps.Peek() <= oneSecondAgo)
            {
                m_FrameTimeStamps.Dequeue();
                m_FramesInLastSecond--;
            }

            if (!AutomaticQualityEnabled || SelectionQualityOverrideActive)
            {
                m_AutomaticQualityPolicy.Reset(m_TimeSinceStart);
                return;
            }

            var profiling = App.UserConfig.Profiling;
            m_AutomaticQualityPolicy.SettlingSeconds = profiling.QualitySettlingSeconds;
            m_AutomaticQualityPolicy.RecoverySeconds = profiling.QualityRecoverySeconds;
            m_AutomaticQualityPolicy.RetrySeconds = profiling.QualityRetrySeconds;
            int current = desktop ? RenderLevel : QualityLevel;
            int ceiling = desktop ? QualityLevel : AppQualityLevels.Length - 1;
            float lowerFps = m_RuntimeLowerFps ??
                (desktop ? m_DesktopLowerFps : AppQualityLevels.LowerQualityFpsTrigger);
            float higherFps = m_RuntimeHigherFps ??
                (desktop ? m_DesktopHigherFps : AppQualityLevels.HigherQualityFpsTrigger);
            int nextLevel = m_AutomaticQualityPolicy.Evaluate(m_TimeSinceStart, current,
                ceiling, m_FramesInLastSecond, lowerFps, higherFps,
                m_RuntimeLowerFrames ?? AppQualityLevels.FramesForLowerQuality,
                m_RuntimeHigherFrames ?? AppQualityLevels.FramesForHigherQuality);
            if (nextLevel == current) return;
            if (!desktop)
            {
                QualityLevel = nextLevel;
                return;
            }

            SetDesktopRendering(nextLevel);
            string reason = nextLevel < current ? $"low FPS <= {lowerFps}" : $"recovered FPS >= {higherFps}";
            Debug.Log($"[Desktop XR] Render level {current} -> {nextLevel} (ceiling {ceiling}), " +
                $"{m_FramesInLastSecond} FPS, {reason}, bloom {AppQualityLevels[nextLevel].Bloom}, " +
                $"viewport {UnityEngine.XR.XRSettings.renderViewportScale}");
        }

        private static bool SelectionQualityOverrideActive
        {
            get
            {
                if (UrpSelectionRendererFeature.MobileSelectionQualityOverrideActive)
                {
                    return true;
                }

                return SelectionManager.m_Instance != null &&
                    SelectionManager.m_Instance.HasSelection &&
                    !SelectionEffect.DisableSelectionEffects;
            }
        }

        void SetQualityLevel(int value)
        {
            if (value != QualityLevel) m_AutomaticQualityPolicy.ResetMeasurement(m_TimeSinceStart);
            AppQualitySettingLevels settingLevels = AppQualityLevels;
            if (settingLevels != null && (value < 0 || value >= settingLevels.Length))
                throw new ArgumentOutOfRangeException(nameof(value));
            var settings = new AppQualitySettingLevels.AppQualitySettings();
            if (settingLevels == null)
            {
                Debug.LogError("Main -> App -> QualityControl -> QualityLevels object not set.");
            }
            else
            {
                settings = settingLevels[value];
            }

            if (DesktopXr)
            {
                m_DesktopRenderLevel = null;
                m_AutomaticQualityPolicy.Reset(m_TimeSinceStart);
            }
            SetBloomMode(settings.Bloom);
            EnableHDR(SessionHdr);
            EnableFxaa(settings.Fxaa);
            Shader.globalMaximumLOD = settings.MaxLod;
            QualitySettings.anisotropicFiltering = settings.Anisotropic;
            SetSimplificationLevel(settings.StrokeSimplification, settings.MaxSimplificationUserStrokes);
            m_targetMaxControlPoints = settings.TargetMaxControlPoints;
            m_maxLoadingSimplification = settings.MaxSimplification;

#if OPEN_BRUSH_ANDROID_XR
            // Aura's band and vertical shifts reproduce even with foveation off.
            // Keep its full-viewport workaround separate from the Frame restriction.
            float viewportScale = 1f;
#else
            float viewportScale = App.UserConfig.Profiling.ViewportScaling > 0 ?
                App.UserConfig.Profiling.ViewportScaling :
                settings.ViewportScale;
#endif

            if (App.UserConfig.Profiling.GlobalMaximumLOD > 0)
            {
                Shader.globalMaximumLOD = App.UserConfig.Profiling.GlobalMaximumLOD;
            }

            int foveation = settings.FixedFoveationLevel;
            if (m_RuntimeFoveationOverrides.TryGetValue(value, out var runtimeFoveation))
                foveation = runtimeFoveation;

            // Preserve resolution scaling while avoiding the unsupported combination
            // of reduced URP intermediate-texture viewports and fixed foveation.
            if (viewportScale < 1f && foveation > 0 && RequiresUnfoveatedReducedViewport)
            {
                Debug.Log($"[OB_XR_VIEWPORT] Disabling foveation at viewport scale {viewportScale}, quality {value}.");
                foveation = 0;
            }

            UnityEngine.XR.XRSettings.renderViewportScale = viewportScale;

            if (value != m_lastQualityLevel && Debug.isDebugBuild && App.UserConfig.Profiling.AutoProfile)
            {
                Debug.Log($"Profile: Quality Level: {value} renderViewportScale: {viewportScale} " +
                    $"MSAA: {MSAALevel} GlobalMaximumLOD: {Shader.globalMaximumLOD}");
                m_lastQualityLevel = value;
            }

            App.VrSdk.SetGpuClockLevel(settings.GpuLevel);
            App.VrSdk.SetFixedFoveation(foveation);

            // Render-buffer settings belong to the session, not Unity's quality presets.
            UrpPostProcessingController.Instance?.PrepareQualityLevelChange(value);
            QualitySettings.SetQualityLevel(value, applyExpensiveChanges: false);
            if (UrpPostProcessingController.Instance?.SessionMsaaLevel != null)
                QualitySettings.antiAliasing = MSAALevel;

            if (OnQualityLevelChange != null)
            {
                OnQualityLevelChange(value);
            }
        }

        void SetBloomMode(BloomMode rMode)
        {
            // URP bloom is owned by UrpPostProcessingController during the migration.
        }

        void EnableFxaa(bool bEnable)
        {
            // Legacy FXAA is disabled during the URP migration. URP camera/post settings own AA.
        }

        void DisableLegacyPostProcessing()
        {
            if (UrpPostProcessingController.Instance != null)
            {
                UrpPostProcessingController.Instance.DisableLegacyPostProcessing();
                return;
            }

            DisableAll<SENaturalBloomAndDirtyLens>();
            DisableAll<FXAA>();
            DisableAll<MobileBloom>();
            DisableAll<TiltShift>();
            DisableAll<Kino.Vignette>();
            DisableAll<PostEffectsToggle>();
        }

        void DisableAll<T>() where T : MonoBehaviour
        {
            foreach (T component in FindObjectsOfType<T>(includeInactive: true))
            {
                if (component.enabled)
                {
                    component.enabled = false;
                }
            }
        }

        void EnableHDR(bool bEnable)
        {
            m_enableHdr = bEnable;
            if (UrpPostProcessingController.Instance != null)
            {
                return;
            }

            foreach (var camera in m_Cameras)
            {
                if (camera.gameObject.activeSelf)
                {
                    camera.allowHDR = bEnable;
                }
            }

            App.VrSdk.GetVrCamera().allowHDR = bEnable;
        }

        public void ResetAutoQuality()
        {
            if (!DesktopXr) return;
            RestoreDesktopRendering();
            ResetFrameMeasurement();
            m_AutomaticQualityPolicy.Reset(m_TimeSinceStart);
        }

        /// Counts the number of control points in a sketch and estimates a simplification level in an
        /// attempt to keep the framerate high.
        public void AutoAdjustSimplifierLevel(List<Stroke> strokes, Guid[] brushes)
        {
            if (App.UserConfig.Profiling.HasStrokeSimplification)
            {
                return;
            }

            Dictionary<Guid, int> controlPointCount = brushes.Distinct().ToDictionary(x => x, x => 0);
            foreach (var stroke in strokes)
            {
                controlPointCount[stroke.m_BrushGuid] += stroke.m_ControlPoints.Length;
            }
            float total = 0;
            foreach (var pair in controlPointCount)
            {
                total += pair.Value * AppQualityLevels.GetWeightForBrush(pair.Key);
            }
            if (total < m_targetMaxControlPoints)
            {
                return;
            }
            float reduction = m_targetMaxControlPoints / total;
            float level = Mathf.Max(Mathf.Min(RdpStrokeSimplifier.CalculateLevelForReduction(reduction),
                m_maxLoadingSimplification), StrokeSimplifier.Level);
            if (AutosimplifyEnabled)
            {
                SimplificationLevel = level;
            }
        }
    }
} // namespace TiltBrush
