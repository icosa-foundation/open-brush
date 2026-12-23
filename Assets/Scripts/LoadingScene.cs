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

using System.Collections;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.Localization;
using UnityEngine.XR.Management;

#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace TiltBrush
{

    public class LoadingScene : MonoBehaviour
    {
        [SerializeField] private GvrOverlay m_Overlay;
        [SerializeField] private Camera m_VrCamera;
        [SerializeField] private float m_MaximumLoadingTime;
        // Amount of the progress bar taken up by the scene load
        [SerializeField] private float m_SceneLoadRatio;

        [SerializeField] private LocalizedString m_LoadingText;
        [SerializeField] private LocalizedString m_RequestAndroidFolderPermissions;

        // We have a slightly faked loading position that will always increase
        // The fake loading rate is the minimum amount it will increase in one second, the reciprocal of
        // m_MaximumLoadingTime
        private float m_FakeLoadingRate;
        private float m_CurrentLoadingPosition;
#if UNITY_ANDROID && OPEN_BRUSH_SCOPED_STORAGE && !OPEN_BRUSH_VIEWER
        private bool m_OpenedFolderPicker;
        private XRManagerSettings m_StartupXr;
#endif
#if UNITY_ANDROID && !OPEN_BRUSH_SCOPED_STORAGE && !OPEN_BRUSH_VIEWER
        private bool m_WaitingForStorageSettings;
        private bool m_UseLegacyStorage;
#endif

        private IEnumerator Start()
        {
            m_FakeLoadingRate = 1f / m_MaximumLoadingTime;
            m_CurrentLoadingPosition = 0;

            // Position screen overlay in front of the camera.
            m_Overlay.transform.parent = m_VrCamera.transform;
            m_Overlay.transform.localPosition = Vector3.zero;
            m_Overlay.transform.localRotation = Quaternion.identity;
            float scale = 0.5f * m_VrCamera.farClipPlane / m_VrCamera.transform.lossyScale.z;
            m_Overlay.transform.localScale = Vector3.one * scale;

            // Reparent the overlay so that it doesn't move with the headset.
            m_Overlay.transform.parent = transform;

            // Reset the rotation so that it's level and centered on the horizon.
            Vector3 eulerAngles = m_Overlay.transform.localRotation.eulerAngles;
            m_Overlay.transform.localRotation = Quaternion.Euler(new Vector3(0, eulerAngles.y, 0));

            m_Overlay.gameObject.SetActive(true);

            UpdateProgress(0, 0, 0);

            DontDestroyOnLoad(gameObject);

#if UNITY_ANDROID && OPEN_BRUSH_SCOPED_STORAGE && !OPEN_BRUSH_VIEWER
            if (Application.platform == RuntimePlatform.Android)
            {
                m_Overlay.MessageStatus = m_RequestAndroidFolderPermissions.GetLocalizedStringAsync().Result;
                yield return AndroidDirectStorage.Initialize(App.kAppFolderName, ShowFolderExplanation);
                if (AndroidDirectStorage.StartupCanceled) yield break;
                m_Overlay.MessageStatus = m_LoadingText.GetLocalizedStringAsync().Result;
                if (m_OpenedFolderPicker) RestoreStartupXr();
            }
#endif

#if UNITY_ANDROID && !OPEN_BRUSH_SCOPED_STORAGE && !OPEN_BRUSH_VIEWER
            if (Application.platform == RuntimePlatform.Android)
            {
                yield return WaitForStoragePermission();
            }
#endif

            AsyncOperation asyncLoad = SceneManager.LoadSceneAsync("Main");
#if UNITY_ANDROID && OPEN_BRUSH_SCOPED_STORAGE && !OPEN_BRUSH_VIEWER
            if (m_StartupXr != null)
            {
                // Keep rendering the loading scene until Main is ready, but do not carry
                // its temporary XR session into VrSdk.Awake's render-buffer setup.
                asyncLoad.allowSceneActivation = false;
                while (asyncLoad.progress < 0.9f)
                {
                    UpdateProgress(0, m_SceneLoadRatio, asyncLoad.progress);
                    yield return null;
                }
                yield return new WaitForEndOfFrame();
                if (m_StartupXr.isInitializationComplete) m_StartupXr.DeinitializeLoader();
                m_StartupXr = null;
                asyncLoad.allowSceneActivation = true;
            }
#endif
            while (!asyncLoad.isDone)
            {
                UpdateProgress(0, m_SceneLoadRatio, asyncLoad.progress);
                yield return null;
            }

            // Skip a frame to allow app to get out of Standard and in to LoadingBrushesAndLighting state.
            yield return null;

            // We can't check against app state until main scene loading is done.
            while (App.CurrentState == App.AppState.LoadingBrushesAndLighting)
            {
                UpdateProgress(m_SceneLoadRatio, 1f - m_SceneLoadRatio, ShaderWarmup.Instance.Progress);
                yield return null;
            }

            yield return null;

            Destroy(gameObject);
        }

#if UNITY_ANDROID && OPEN_BRUSH_SCOPED_STORAGE && !OPEN_BRUSH_VIEWER
        private IEnumerator ShowFolderExplanation(bool retry)
        {
            bool accepted = false;
            yield return StartupFolderDialog.Show(m_VrCamera, m_Overlay, App.kAppFolderName,
                retry, result => accepted = result);
            if (accepted)
            {
                m_OpenedFolderPicker = true;
                AndroidDirectStorage.OpenFolderPicker();
            }
            else AndroidDirectStorage.CancelStartup();
        }

        private void RestoreStartupXr()
        {
            var manager = XRGeneralSettings.Instance?.Manager;
            if (manager == null || manager.activeLoader != null) return;
            try
            {
                m_StartupXr = manager;
                if (manager.activeLoader == null) manager.InitializeLoaderSync();
                if (manager.activeLoader != null) manager.StartSubsystems();
            }
            catch (System.Exception error)
            {
                Debug.LogError($"OBDS_STARTUP XR resume failed: {error}");
            }
        }
#endif

        // Updates the progress bar. Will always increment a little bit to ensure the user is always
        // told that things are progressing.
        // start and scale determine which part of the progress bar we are updating
        // progress should be from 0 - 1 for that section.
        private void UpdateProgress(float start, float scale, float progress)
        {
            m_CurrentLoadingPosition += Time.deltaTime * m_FakeLoadingRate;
            float position = start + scale * progress;
            m_CurrentLoadingPosition = Mathf.Max(m_CurrentLoadingPosition, position);
            m_Overlay.Progress = m_CurrentLoadingPosition;
        }

#if UNITY_ANDROID && !OPEN_BRUSH_SCOPED_STORAGE && !OPEN_BRUSH_VIEWER
        private IEnumerator WaitForStoragePermission()
        {
            using (var version = new AndroidJavaClass("android.os.Build$VERSION"))
            {
                m_UseLegacyStorage = version.GetStatic<int>("SDK_INT") < 30;
            }
            if (HasStoragePermission()) yield break;

            m_Overlay.MessageStatus = m_RequestAndroidFolderPermissions.GetLocalizedStringAsync().Result;
            if (m_UseLegacyStorage)
            {
                // Android 10 has no all-files settings screen. Ask for the Storage group first.
                bool denied = false;
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionDenied += _ => denied = true;
                callbacks.PermissionRequestDismissed += _ => denied = true;
                Permission.RequestUserPermissions(new[] { Permission.ExternalStorageRead,
                    Permission.ExternalStorageWrite }, callbacks);
                while (!denied && !HasStoragePermission()) yield return null;
            }

            // App settings also allow recovery when Android suppresses repeated permission prompts.
            if (!HasStoragePermission())
            {
                m_WaitingForStorageSettings = true;
                OpenStorageSettings();
                while (!HasStoragePermission()) yield return null;
                m_WaitingForStorageSettings = false;
            }
            m_Overlay.MessageStatus = m_LoadingText.GetLocalizedStringAsync().Result;
        }

        private bool HasStoragePermission()
        {
            if (m_UseLegacyStorage)
            {
                return Permission.HasUserAuthorizedPermission(Permission.ExternalStorageRead) &&
                    Permission.HasUserAuthorizedPermission(Permission.ExternalStorageWrite);
            }

            using var environment = new AndroidJavaClass("android.os.Environment");
            return environment.CallStatic<bool>("isExternalStorageManager");
        }

        private void OpenStorageSettings()
        {
            try
            {
                using var unityClass = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using AndroidJavaObject currentActivityObject = unityClass.GetStatic<AndroidJavaObject>("currentActivity");
                string packageName = currentActivityObject.Call<string>("getPackageName");
                using var uriClass = new AndroidJavaClass("android.net.Uri");
                using AndroidJavaObject uriObject = uriClass.CallStatic<AndroidJavaObject>("fromParts", "package", packageName, null);
                string action = m_UseLegacyStorage
                    ? "android.settings.APPLICATION_DETAILS_SETTINGS"
                    : "android.settings.MANAGE_APP_ALL_FILES_ACCESS_PERMISSION";
                using var intentObject = new AndroidJavaObject("android.content.Intent", action, uriObject);
                intentObject.Call<AndroidJavaObject>("addCategory", "android.intent.category.DEFAULT");
                currentActivityObject.Call("startActivity", intentObject);
            }
            catch (AndroidJavaException e)
            {
                Debug.LogError($"[OB-StoragePermission] Could not open storage settings: {e.Message}");
            }
        }

        private void OnApplicationFocus(bool hasFocus)
        {
            if (hasFocus && m_WaitingForStorageSettings && !HasStoragePermission())
            {
                // User returned to app without granting permission - show dialog again
                OpenStorageSettings();
            }
        }
#endif
    }
} // namespace TiltBrush
