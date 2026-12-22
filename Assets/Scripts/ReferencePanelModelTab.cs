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
using TMPro;
using UnityEngine;

namespace TiltBrush
{
    public class ReferencePanelModelTab : ReferencePanelTab
    {

        public class ModelIcon : ReferenceIcon
        {
            public ModelButton ModelButton
            {
                get { return Button as ModelButton; }
            }
            public override void Refresh(int iCatalog)
            {
                var model = ModelCatalog.m_Instance.GetModelAtIndex(iCatalog);
                ModelButton.SetPreset(model, iCatalog);
            }
        }

        [SerializeField] private GameObject m_ModelControls;
        [SerializeField] private BoxCollider m_ModelControlsCollider;
        [SerializeField] private ModelPositionSlider m_Scrubber;
        [SerializeField] private ActionToggleButton m_LoopToggle;
        [SerializeField] private ActionToggleButton m_SpatialBlendToggle;
        [SerializeField] private OpenListPickerPopupButton m_AnimationSelector;
        [SerializeField] private TextMeshPro m_PlaybackTime;
        [SerializeField] private GameObject m_ChapterControls;
        [SerializeField] private TextMeshPro m_ChapterLabel;
        [SerializeField] private GameObject m_ViewpointControls;
        [SerializeField] private TextMeshPro m_ViewpointLabel;
        [SerializeField] private ActionButton m_ConvertToEditable;
        [SerializeField] private ActionButton m_ImportSkydome;
        [SerializeField] private ModelPathLabel m_ModelPath;
        [SerializeField] private GameObject m_PlaybackButtonsRoot;
        [SerializeField] private BaseButton m_PlayPauseButton;
        [SerializeField] private Texture2D m_PlayTexture;
        [SerializeField] private Texture2D m_PauseTexture;
        [SerializeField] private FloatPropertySlider m_VolumeSlider;
        [SerializeField] private float m_ModelSkipTime = 10f;

        private ModelWidget m_SelectedModelWidget;
        private bool m_FlyoutActive;
        private BaseButton[] m_PlaybackButtons = new BaseButton[0];
        private float? m_PendingVolume;
        [SerializeField] private GameObject m_RigControls;
        [SerializeField] private GameObject m_PoseLibrary;
        [SerializeField] private GameObject m_BoneControls;
        [SerializeField] private GameObject m_FrameSteps;
        [SerializeField] private GameObject m_SkinControls;

        internal enum Mode { None, Poses, Bones, Skin, Audio }
        private RigCardButton[] m_ModeButtons;
        private bool m_LibraryPending;
        internal Mode CurrentMode { get; private set; }
        private string[] m_ClipIds;
        private string m_ListedMotion;
        private bool m_BrowseMotions;
        private UnityEngine.Localization.Locale m_ClipLocale;
        private bool m_RigLayout;
        private readonly Dictionary<Transform, Vector3> m_DefaultPositions = new Dictionary<Transform, Vector3>();
        private bool m_ConvertingImm;
        private bool? m_PlaybackIconShowingPause;
        private ModelPlaybackController SelectedPlayback => m_SelectedModelWidget != null &&
            m_SelectedModelWidget.gameObject.activeInHierarchy ? m_SelectedModelWidget.Playback : null;

        [System.Reflection.Obfuscation(Exclude = true)]
        public bool SelectedModelIsPlaying
        {
            get => SelectedPlayback != null && SelectedPlayback.Playing;
            set
            {
                var playback = SelectedPlayback;
                if (playback == null || !playback.Initialized || playback.IsRestoring) return;
                if (value) playback.Play(); else playback.Pause();
            }
        }

        [System.Reflection.Obfuscation(Exclude = true)]
        public float SelectedModelVolume
        {
            get => m_PendingVolume ?? SelectedPlayback?.Volume ?? 0;
            set
            {
                var playback = SelectedPlayback;
                if (playback == null || !playback.Initialized || !playback.HasAudio) return;
                m_PendingVolume = Mathf.Clamp01(value);
                ApplyPendingVolume();
            }
        }

        public override void InitTab()
        {
            base.InitTab();
            if (m_ModelControls != null)
                m_PlaybackButtons = Array.FindAll(m_ModelControls.GetComponentsInChildren<BaseButton>(true),
                    button => button != m_AnimationSelector &&
                        (!m_RigControls || !button.transform.IsChildOf(m_RigControls.transform)));
            HideFlyout();
        }

        public void OnModelWidgetActivated(ModelWidget widget)
        {
            var lab = RigLab.Instance;
            bool returning = m_SelectedModelWidget == widget;
            if (returning && m_FlyoutActive) return;
            m_FlyoutActive = true;
            if (lab) lab.ActivateModel(widget);
            if (!returning) CurrentMode = Mode.None;
            m_SelectedModelWidget = widget;
            m_PendingVolume = null;
            m_ClipIds = null;
            if (m_Scrubber != null) m_Scrubber.ModelWidget = widget;
            RefreshModelControls();
        }

        internal void ShowPoses(bool motions)
        {
            if (!RigLab.Instance || !RigLab.Instance.IsActiveRig(m_SelectedModelWidget) ||
                !RigLab.Instance.CanRetarget) return;
            CurrentMode = Mode.Poses;
            m_LibraryPending = false;
            RigLab.Instance.BrowseLibrary(motions);
            RefreshModelControls();
        }

        internal void SetMode(Mode mode)
        {
            if (mode == Mode.Poses) { ShowPoses(false); return; }
            CurrentMode = mode;
            RefreshModelControls();
        }

        internal override void HideFlyout()
        {
            m_FlyoutActive = false;
            if (m_ModelControls) m_ModelControls.SetActive(false);
        }

        internal override void UpdateFlyout()
        {
            ApplyPendingVolume();
            RefreshModelControls();
        }

        private void ApplyPendingVolume()
        {
            var playback = SelectedPlayback;
            if (!m_PendingVolume.HasValue || playback == null || !playback.Initialized || playback.IsRestoring) return;
            float volume = m_PendingVolume.Value;
            m_PendingVolume = null;
            playback.SetVolume(volume);
        }

        private void RefreshModelControls()
        {
            var playback = SelectedPlayback;
            var lab = RigLab.Instance;
            bool rigged = m_RigControls && lab && lab.IsActiveRig(m_SelectedModelWidget);
            bool poses = rigged && lab.CanRetarget;
            bool audio = playback != null && playback.HasAudio;
            if (CurrentMode == Mode.None || (CurrentMode == Mode.Poses && !poses) ||
                ((CurrentMode == Mode.Bones || CurrentMode == Mode.Skin) && !rigged) || (CurrentMode == Mode.Audio && !audio))
            {
                CurrentMode = poses ? Mode.Poses : rigged ? Mode.Bones : audio ? Mode.Audio : Mode.None;
                m_LibraryPending = CurrentMode == Mode.Poses;
            }
            bool supported = playback != null && playback.Initialized &&
                (playback.Document != null || playback.Length > 0);
            if (m_RigControls)
            {
                if (rigged) RefreshModeButtons(poses, audio);
                m_RigControls.SetActive(rigged);
                m_PoseLibrary.SetActive(rigged && CurrentMode == Mode.Poses);
                m_BoneControls.SetActive(rigged && CurrentMode == Mode.Bones);
                m_SkinControls.SetActive(rigged && CurrentMode == Mode.Skin);
                m_FrameSteps.SetActive(rigged && supported);
                SetRigLayout(rigged);
            }
            bool available = supported && !playback.IsRestoring;
            bool brokenApart = m_SelectedModelWidget != null && m_SelectedModelWidget.gameObject.activeInHierarchy &&
                m_SelectedModelWidget.Model != null && !string.IsNullOrEmpty(m_SelectedModelWidget.Subtree);
            if (m_ModelControls != null) m_ModelControls.SetActive(m_FlyoutActive && (supported || brokenApart || rigged));
            // Hover may select a character before the Media Library is open.
            if (m_LibraryPending && poses && m_PoseLibrary.activeInHierarchy)
            {
                m_LibraryPending = false;
                lab.BrowseLibrary(false);
            }
            if (m_Scrubber != null) m_Scrubber.gameObject.SetActive(supported);
            if (m_PlaybackButtonsRoot != null) m_PlaybackButtonsRoot.SetActive(supported);
            if (m_PlayPauseButton != null && m_PlayPauseButton.gameObject.activeInHierarchy)
            {
                bool playing = supported && playback.Playing;
                if (m_PlaybackIconShowingPause != playing)
                {
                    m_PlayPauseButton.SetButtonTexture(playing ? m_PauseTexture : m_PlayTexture);
                    m_PlaybackIconShowingPause = playing;
                }
            }
            if (m_ModelPath != null)
            {
                m_ModelPath.gameObject.SetActive(brokenApart);
                if (brokenApart) m_ModelPath.SetModel(m_SelectedModelWidget.Model, m_SelectedModelWidget.Subtree);
            }
            foreach (var button in m_PlaybackButtons)
                if (button != null) button.SetButtonAvailable(available);
            RefreshImmNavigation(playback, supported, available);
            RefreshAnimationSelector(playback, supported || rigged, poses);
            RefreshPlaybackTime(playback, supported);
            bool showAudio = CurrentMode == Mode.Audio && audio && playback.Initialized;
            if (m_VolumeSlider != null) m_VolumeSlider.gameObject.SetActive(showAudio);
            if (m_SpatialBlendToggle != null)
            {
                m_SpatialBlendToggle.gameObject.SetActive(showAudio && playback.CanSpatializeAudio);
                if (showAudio && playback.CanSpatializeAudio &&
                    m_SpatialBlendToggle.ToggleState != (playback.SpatialBlend > 0))
                    m_SpatialBlendToggle.ToggleState = playback.SpatialBlend > 0;
            }
            if (m_LoopToggle != null)
            {
                m_LoopToggle.gameObject.SetActive(supported && playback.CanLoop);
                if (supported && playback.CanLoop && m_LoopToggle.ToggleState != playback.Loop)
                    m_LoopToggle.ToggleState = playback.Loop;
            }
        }

        private void RefreshImmNavigation(ModelPlaybackController playback, bool supported, bool available)
        {
            bool native = supported && playback.Document != null;
            if (m_ConvertToEditable != null)
            {
                m_ConvertToEditable.gameObject.SetActive(native);
                m_ConvertToEditable.SetButtonAvailable(native && available && !m_ConvertingImm);
            }
            if (m_ImportSkydome != null)
            {
                m_ImportSkydome.gameObject.SetActive(native);
                m_ImportSkydome.SetButtonAvailable(native && available);
            }
            if (m_ChapterControls != null) m_ChapterControls.SetActive(native && playback.ChapterCount > 1);
            if (native && m_ChapterLabel != null)
            {
                string label = NativeImmStrings.Chapter(playback.Chapter + 1, playback.ChapterCount);
                if (m_ChapterLabel.text != label) m_ChapterLabel.text = label;
            }
            int index = -1;
            int count = 0;
            if (native) playback.GetViewpointNavigationState(out index, out count);
            if (m_ViewpointControls != null) m_ViewpointControls.SetActive(native && count > 0);
            if (native && m_ViewpointLabel != null)
            {
                string label = NativeImmStrings.Viewpoint(index, count);
                if (m_ViewpointLabel.text != label) m_ViewpointLabel.text = label;
            }
            foreach (var button in m_PlaybackButtons)
                if (button is ModelImmNavigationButton navigation && navigation.IsViewpoint)
                    button.SetButtonAvailable(available && count > 0 && (!navigation.MovesToViewpoint || index >= 0));
        }

        public void CycleChapter(int direction)
        {
            var playback = SelectedPlayback;
            if (playback == null || !playback.Initialized || playback.IsRestoring || playback.ChapterCount < 2) return;
            playback.SetChapter((playback.Chapter + direction + playback.ChapterCount) % playback.ChapterCount);
        }

        public void CycleViewpoint(int direction)
        {
            var playback = SelectedPlayback;
            if (playback == null || !playback.Initialized || playback.IsRestoring || playback.Document == null) return;
            playback.CycleViewpoint(direction);
            RefreshModelControls();
        }

        public void MoveToSelectedViewpoint()
        {
            var playback = SelectedPlayback;
            if (playback == null || !playback.Initialized || playback.IsRestoring || playback.Document == null) return;
            playback.GetViewpointNavigationState(out int index, out _);
            if (index < 0) return;
            try { playback.NavigateToSelectedViewpoint(); }
            catch (InvalidOperationException error) { OutputWindowScript.Error(error.Message); }
            RefreshModelControls();
        }

        public void ConvertSelectedImmToEditable()
        {
            var playback = SelectedPlayback;
            if (m_ConvertingImm || playback == null || playback.Document == null || playback.IsRestoring) return;
            var widget = m_SelectedModelWidget;
            var native = widget.GetComponentInChildren<NativeImmReference>();
            if (native == null) return;
            m_ConvertingImm = true;
            if (m_ConvertToEditable != null) m_ConvertToEditable.SetButtonAvailable(false);
            // The overlay owns the coroutine so closing the media panel cannot
            // interrupt its fade or leave the conversion's busy state behind.
            OverlayManager.m_Instance.StartCoroutine(ConvertImmInCompositor(widget, native.SourcePath));
        }

        private System.Collections.IEnumerator ConvertImmInCompositor(ModelWidget widget, string sourcePath)
        {
            try
            {
                yield return OverlayManager.m_Instance.RunInCompositor(
                    OverlayType.LoadGeneric, () =>
                    {
                        // The selection can change during the fade; convert only
                        // the model whose button was pressed, if it is still ready.
                        if (widget == null || !widget.gameObject.activeInHierarchy ||
                            widget.Playback.Document == null || widget.Playback.IsRestoring) return;
                        try
                        {
                            Quill.Load(sourcePath, replaceNativeWidget: widget);
                        }
                        catch (Exception error)
                        {
                            Debug.LogError($"[OB_IMM_EDITABLE_COMPOSITOR_20261113] Conversion failed: {error}");
                            OutputWindowScript.Error(NativeImmStrings.Get("CONVERT_FAILED", "Could not convert the current IMM frame to editable strokes."));
                        }
                    }, fadeDuration: 0.25f);
            }
            finally
            {
                m_ConvertingImm = false;
                if (this != null) RefreshModelControls();
            }
        }

        public void ImportSelectedImmSkydome()
        {
            var playback = SelectedPlayback;
            if (playback == null || playback.Document == null || playback.IsRestoring) return;
            try
            {
                if (!Quill.ImportNativeImmSkydome(m_SelectedModelWidget))
                    OutputWindowScript.m_Instance.AddNewLine(NativeImmStrings.Get("NO_SKYDOME", "No visible skydome at the current IMM frame."));
            }
            catch (Exception error)
            {
                Debug.LogError($"[OB_IMM_SKYDOME_20261111] Import failed: {error}");
                OutputWindowScript.Error(NativeImmStrings.Get("SKYDOME_FAILED", "Could not import the IMM skydome."));
            }
        }

        private void RefreshPlaybackTime(ModelPlaybackController playback, bool supported)
        {
            if (m_PlaybackTime == null) return;
            m_PlaybackTime.gameObject.SetActive(supported);
            if (!supported) return;
            double length = playback.Length;
            double time = Math.Max(0, Math.Min(m_Scrubber != null ? m_Scrubber.TargetTime : playback.TargetTime, length));
            string label = $"{FormatPlaybackTime(time)} / {FormatPlaybackTime(length)}";
            if (m_PlaybackTime.text != label) m_PlaybackTime.text = label;
        }

        private static string FormatPlaybackTime(double seconds)
        {
            var time = TimeSpan.FromSeconds(Math.Max(0, seconds));
            return time.TotalHours >= 1
                ? $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}.{time.Milliseconds / 100}"
                : $"{(int)time.TotalMinutes}:{time.Seconds:00}.{time.Milliseconds / 100}";
        }

        private void RefreshModeButtons(bool poses, bool audio)
        {
            if (m_ModeButtons == null)
            {
                m_ModeButtons = Array.FindAll(m_RigControls.GetComponentsInChildren<RigCardButton>(true),
                    button => button.Mode != Mode.None);
                Array.Sort(m_ModeButtons, (a, b) => a.Mode.CompareTo(b.Mode));
            }

            // Skinned models always have Bones and Skin.
            int count = 2 + (poses ? 1 : 0) + (audio ? 1 : 0);
            int index = 0;
            foreach (var button in m_ModeButtons)
            {
                bool visible = button.Mode == Mode.Bones || button.Mode == Mode.Skin ||
                    (button.Mode == Mode.Poses && poses) || (button.Mode == Mode.Audio && audio);
                button.gameObject.SetActive(visible);
                if (!visible) continue;
                var position = button.transform.localPosition;
                float spacing = count == 4 ? .335f : .445f;
                var scale = button.transform.localScale;
                scale.x = spacing - .025f;
                if (button.transform.localScale != scale) button.transform.localScale = scale;
                float x = spacing * (index++ - (count - 1) * .5f);
                if (position.x != x) button.transform.localPosition = new Vector3(x, position.y, position.z);
            }
        }

        private void SetRigLayout(bool rigged)
        {
            if (m_RigLayout == rigged) return;
            m_RigLayout = rigged;
            void Position(Transform target, float x, float y)
            {
                if (!target) return;
                if (!m_DefaultPositions.ContainsKey(target)) m_DefaultPositions.Add(target, target.localPosition);
                var original = m_DefaultPositions[target];
                target.localPosition = rigged ? new Vector3(x, y, original.z) : original;
            }
            Position(m_AnimationSelector.transform, 0, -.33f);
            Position(m_Scrubber.transform, 0, -.55f);
            Position(m_PlaybackButtonsRoot.transform, 0, -.78f);
            Position(m_PlaybackTime.transform, 0, -.14f);
            Position(m_LoopToggle.transform, .55f, -.78f);
            Position(m_VolumeSlider.transform, 0, .15f);
            Position(m_SpatialBlendToggle.transform, 0, .43f);
        }

        private void RefreshAnimationSelector(ModelPlaybackController playback, bool supported, bool browse)
        {
            if (!m_AnimationSelector) return;
            if (!supported)
            {
                m_ClipIds = null;
                m_AnimationSelector.gameObject.SetActive(false);
                return;
            }
            if (m_ClipIds == null || m_ListedMotion != playback.RigMotionId || m_BrowseMotions != browse ||
                (browse && m_ClipLocale != RigText.Locale))
            {
                if (browse) m_ClipLocale = RigText.Locale;
                m_ListedMotion = playback.RigMotionId;
                m_BrowseMotions = browse;
                m_ClipIds = playback.Clips;
                // The controller appends the active library item after embedded clips.
                // Keep static poses in the pose browser.
                bool external = m_ListedMotion != null && playback.RigMotion?.Length > 0;
                if (m_ListedMotion != null && !external)
                    Array.Resize(ref m_ClipIds, m_ClipIds.Length - 1);
                var labels = new List<string>(m_ClipIds);
                if (external && RigLab.Instance)
                    labels[labels.Count - 1] = RigLab.Instance.MotionLabel(m_ListedMotion);
                if (browse) labels.Add($"{RigText.Get("RIGLAB_MOTIONS")}…");
                m_AnimationSelector.m_Items = labels;
            }
            bool visible = browse || m_ClipIds.Length > 1 || (m_ListedMotion != null && m_ClipIds.Length > 0);
            m_AnimationSelector.gameObject.SetActive(visible);
            if (!visible) return;
            m_AnimationSelector.SetButtonAvailable(!playback.IsRestoring);
            int index = Array.IndexOf(m_ClipIds, playback.ClipName);
            m_AnimationSelector.ItemIndex = index;
            var label = index < 0 ? RigText.Get("RIGLAB_MOTIONS") : m_AnimationSelector.m_Items[index];
            if (m_AnimationSelector.ButtonLabel != label) m_AnimationSelector.ButtonLabel = label;
        }

        public void HandleAnimationSelected(OpenListPickerPopupButton button)
        {
            var playback = SelectedPlayback;
            if (playback == null || playback.IsRestoring || m_ClipIds == null || button.ItemIndex < 0) return;
            if (m_BrowseMotions && button.ItemIndex == m_ClipIds.Length)
            {
                ShowPoses(true);
                return;
            }
            if (button.ItemIndex >= m_ClipIds.Length) return;
            playback.SelectClip(m_ClipIds[button.ItemIndex]);
            RefreshModelControls();
        }

        public override bool RaycastAgainstMeshCollider(Ray ray, out RaycastHit hitInfo, float dist)
        {
            if (base.RaycastAgainstMeshCollider(ray, out hitInfo, dist)) return true;
            return m_ModelControls != null && m_ModelControls.activeInHierarchy &&
                m_ModelControlsCollider != null && m_ModelControlsCollider.Raycast(ray, out hitInfo, dist);
        }

        [System.Reflection.Obfuscation(Exclude = true)]
        public void SkipBack() => Skip(-m_ModelSkipTime);

        [System.Reflection.Obfuscation(Exclude = true)]
        public void SkipForward() => Skip(m_ModelSkipTime);

        private void Skip(float seconds)
        {
            var playback = SelectedPlayback;
            if (playback == null || !playback.Initialized || playback.IsRestoring || m_Scrubber == null) return;
            m_Scrubber.RequestSeek(m_Scrubber.TargetTime + seconds);
        }

        public void HandleLoopToggle(ActionToggleButton button)
        {
            var playback = SelectedPlayback;
            if (playback != null && playback.Initialized && playback.CanLoop && !playback.IsRestoring)
                playback.SetLoop(button.ToggleState);
        }

        public void HandleSpatialBlendToggle(ActionToggleButton button)
        {
            var playback = SelectedPlayback;
            if (playback != null && playback.Initialized && playback.CanSpatializeAudio && !playback.IsRestoring)
                playback.SetSpatialBlend(button.ToggleState ? 1f : 0f);
        }

        private int m_LastPageIndexForLoad = -1;
        private string m_LastDirectoryForLoad;

        public override IReferenceItemCatalog Catalog
        {
            get { return ModelCatalog.m_Instance; }
        }
        public override ReferenceButton.Type ReferenceButtonType
        {
            get { return ReferenceButton.Type.Models; }
        }

        protected override Type ButtonType
        {
            get { return typeof(ModelButton); }
        }
        protected override Type IconType
        {
            get { return typeof(ModelIcon); }
        }

        public override void RefreshTab(bool selected)
        {
            base.RefreshTab(selected);
            if (selected)
            {
                // Destroy previews so only the thumbnail is visible.
                // Only do this when the page changes, to avoid thrashing the game state.
                var currentDir = Catalog.GetCurrentDirectory();
                if (m_LastPageIndexForLoad != PageIndex || m_LastDirectoryForLoad != currentDir)
                {
                    m_LastPageIndexForLoad = PageIndex;
                    m_LastDirectoryForLoad = currentDir;
                    for (int i = 0; i < m_Icons.Length; i++)
                    {
                        (m_Icons[i].Button as ModelButton).DestroyModelPreview();
                    }
                }
            }
        }
    }
} // namespace TiltBrush
