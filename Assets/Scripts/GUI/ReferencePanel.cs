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

using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using TMPro;

namespace TiltBrush
{
    public class ReferencePanel : ModalPanel
    {
        [Header("Reference Panel")]
        [SerializeField] private TextMeshPro m_PanelText;
        [SerializeField] private GameObject m_NoData;
        [SerializeField] private GameObject m_NoSavedStrokes;
        [SerializeField] private Texture2D m_UnknownImageTexture;
        [SerializeField] private ReferencePanelTab[] m_Tabs;
        [SerializeField] private MeshRenderer[] m_ExtraBorders;
        [SerializeField] private GameObject m_RefreshingSpinner;
        [SerializeField] private TextOptionButton m_DirectoryChooserPopupButton;
        [SerializeField] private ActionButton m_DirectoryHomeButton;
        [SerializeField] private ActionButton m_DirectoryUpButton;
        [SerializeField] private TextMeshPro m_InfoText;
        [SerializeField] private GameObject m_AddMediaButton;
        private ReferencePanelTab m_CurrentTab;
        private ReferencePanelTab m_FlyoutTab;
        private BaseSlider[] m_Sliders;
        private int m_EnabledCount = 0;
        private string[] m_CurrentSubdirectories;
        private string m_CurrentDirectory;
        private bool m_HasDirectoryTree;
        // Keyed by catalog home directory so each tab remembers its own expanded folders.
        private readonly Dictionary<string, ReferenceDirectoryTree> m_DirectoryTrees =
            new Dictionary<string, ReferenceDirectoryTree>(System.StringComparer.OrdinalIgnoreCase);
        private bool m_FolderNavButtonsNeedUpdate;
        private bool m_CatalogRefreshPending;
        private bool m_WasPaused;

        public string[] CurrentSubdirectories => m_CurrentSubdirectories;

        public Texture2D UnknownImageTexture
        {
            get { return m_UnknownImageTexture; }
        }

        protected override int PageIndex
        {
            get { return m_CurrentTab.PageIndex; }
            set { m_CurrentTab.PageIndex = value; }
        }

        protected override List<BaseButton> Icons
        {
            get
            {
                return m_CurrentTab.Buttons;
            }
        }
        public ReferencePanelTab CurrentTab => m_CurrentTab;

        public override bool IsInButtonMode(ModeButton button)
        {
            ReferenceButton refButton = button as ReferenceButton;
            return refButton && (m_CurrentTab != null) &&
                refButton.m_ButtonType == m_CurrentTab.ReferenceButtonType;
        }

        enum Mode
        {
            Images,
            Models,
        }

        override protected void OnEnablePanel()
        {
            base.OnEnablePanel();
            // Opening the panel already scans its current catalog.
            m_CatalogRefreshPending = false;
            m_CurrentPageFlipState = PageFlipState.TransitionIn;

            switch (m_EnabledCount)
            {
                case 0:
                    // The panel is created at app start. We do not want to trigger any heavy work at this point
                    // Current tab is set, but not enabled.
                    m_CurrentTab = m_Tabs[0];
                    break;
                case 1:
                    // The panel has been enabled for the first time. Enable the first tab.
                    SwitchTab(m_Tabs[0]);
                    break;
                default:
                    // If we have no filewatcher, we need to check if any files have changed since the user
                    // last had the panel open.
                    if (!App.PlatformConfig.UseFileSystemWatcher)
                    {
                        m_CurrentTab.Catalog.ForceCatalogScan();
                        RefreshPage();
                    }
                    break;
            }

            m_EnabledCount++;
        }

        void Update()
        {
            BaseUpdate();
            PageFlipUpdate();
            RefreshCatalogIfRequested();

            m_CurrentTab.UpdateTab();
            m_FlyoutTab?.UpdateFlyout();
            if (m_RefreshingSpinner != null)
            {
                m_RefreshingSpinner.SetActive(m_CurrentTab != null && m_CurrentTab.Catalog.IsScanning);
            }

            if (m_FolderNavButtonsNeedUpdate)
            {
                UpdateNavButtonState();
                m_FolderNavButtonsNeedUpdate = false;
            }
        }

        public override void OnWidgetHide()
        {
            // Reset all overlays for a clean slate on the panel respawn
            m_NoData.SetActive(false);
            m_NoSavedStrokes.SetActive(false);
        }

        private void OnApplicationPause(bool paused)
        {
            bool resumed = m_WasPaused && !paused;
            m_WasPaused = paused;
            // SAF must finish adopting/indexing the workspace before the catalog is rescanned.
            if (resumed && !AndroidDirectStorage.IsActive)
                RequestCatalogRefresh();
        }

        private void OnStorageRefreshed()
        {
            RequestCatalogRefresh();
        }

        private void RequestCatalogRefresh()
        {
            // Closed/unopened panels already scan on opening. Watcher-backed builds retain
            // their existing notifications; only the visible tab needs this fallback.
            if (m_EnabledCount > 1 && isActiveAndEnabled && !App.PlatformConfig.UseFileSystemWatcher)
                m_CatalogRefreshPending = true;
        }

        private void RefreshCatalogIfRequested()
        {
            if (!m_CatalogRefreshPending || AndroidDirectStorage.IsRefreshing ||
                m_CurrentTab == null || m_CurrentTab.Catalog.IsScanning)
                return;
            // A scan can reject a second request while busy, so keep the request until idle.
            m_CatalogRefreshPending = false;
            m_CurrentTab.Catalog.ForceCatalogScan();
            RefreshPage();
        }

        protected override void Awake()
        {
            base.Awake();
            AndroidDirectStorage.Refreshed += OnStorageRefreshed;
            m_Sliders = GetComponentsInChildren<BaseSlider>(true);
            App.Switchboard.ImageWidgetActivated += OnMediaActivated;
            App.Switchboard.VideoWidgetActivated += OnMediaActivated;
            App.Switchboard.SoundClipWidgetActivated += OnMediaActivated;
            App.Switchboard.ModelWidgetActivated += OnMediaActivated;
            foreach (var tab in m_Tabs)
            {
                tab.InitTab();
                tab.Catalog.CatalogChanged += OnCatalogChanged;
            }
#if UNITY_IOS || UNITY_ANDROID
            m_AddMediaButton.SetActive(false);
#endif
            m_CurrentPageFlipState = PageFlipState.Standard;
        }

        protected void OnDestroy()
        {
            AndroidDirectStorage.Refreshed -= OnStorageRefreshed;
            if (App.Switchboard != null)
            {
                App.Switchboard.ImageWidgetActivated -= OnMediaActivated;
                App.Switchboard.VideoWidgetActivated -= OnMediaActivated;
                App.Switchboard.SoundClipWidgetActivated -= OnMediaActivated;
                App.Switchboard.ModelWidgetActivated -= OnMediaActivated;
            }
            foreach (var tab in m_Tabs)
            {
                tab.Catalog.CatalogChanged -= OnCatalogChanged;
            }
        }

        private void OnMediaActivated(MediaWidget widget)
        {
            if (RigLab.Instance && RigLab.Instance.EditingModel) return;
            foreach (var slider in m_Sliders)
                if (slider && slider.IsDragging) return;

            ReferencePanelTab target = widget switch
            {
                ModelWidget => System.Array.Find(m_Tabs, tab => tab is ReferencePanelModelTab),
                VideoWidget => System.Array.Find(m_Tabs, tab => tab is ReferencePanelVideoTab),
                SoundClipWidget => System.Array.Find(m_Tabs, tab => tab is ReferencePanelSoundClipTab),
                _ => null // Images have no playback controls.
            };
            if (target != m_FlyoutTab)
            {
                m_FlyoutTab?.HideFlyout();
                m_FlyoutTab = target;
            }

            switch (target)
            {
                case ReferencePanelModelTab models: models.OnModelWidgetActivated((ModelWidget)widget); break;
                case ReferencePanelVideoTab videos: videos.OnVideoWidgetActivated((VideoWidget)widget); break;
                case ReferencePanelSoundClipTab sounds: sounds.OnSoundClipWidgetActivated((SoundClipWidget)widget); break;
            }
        }

        protected override void OnStart()
        {
            RefreshPage();
        }

        public override void InitPanel()
        {
            base.InitPanel();
            foreach (var renderer in m_ExtraBorders)
            {
                renderer.material = m_BorderMaterial;
            }
        }

        public void ButtonPressed(ReferenceButton.Type rType)
        {
            if (rType == ReferenceButton.Type.AddAssets)
            {
                App.InitMediaLibraryPath();
                string dirName = App.MediaLibraryPath();
                System.Diagnostics.Process.Start(dirName);
                OutputWindowScript.m_Instance.CreateInfoCardAtController(
                    InputManager.ControllerName.Brush, SketchControlsScript.kRemoveHeadsetFyi,
                    fPopScalar: 0.5f);
                return;
            }

            var newTab = m_Tabs.FirstOrDefault(x => x.ReferenceButtonType == rType);
            if (newTab == null || newTab == m_CurrentTab)
            {
                return;
            }

            SwitchTab(newTab);
        }

        public void SwitchTab(ReferencePanelTab newTab)
        {
            m_CurrentTab.OnTabDisable();
            m_CurrentTab = newTab;
            m_CurrentTab.OnTabEnable();

            m_PanelText.text = m_CurrentTab.PanelName;

            m_NumPages = m_CurrentTab.PageCount;

            GotoPage(m_CurrentTab.PageIndex);
            foreach (var button in m_CurrentTab.Buttons)
            {
                button.ResetScale();
            }
            RefreshPage();
        }

        override public void GotoPage(int iIndex)
        {
            m_RequestedPageIndex = iIndex;
            m_IndexOffset = m_RequestedPageIndex * m_CurrentTab.IconCount;
        }

        override public void AdvancePage(int iAmount)
        {
            m_RequestedPageIndex = PageIndex + iAmount;
        }

        protected override void RefreshPage()
        {
            foreach (var tab in m_Tabs)
            {
                tab.RefreshTab(tab == m_CurrentTab);
            }
            m_NumPages = m_CurrentTab.PageCount;

            string currentDir = m_CurrentTab.ReferenceButtonType switch
            {
                ReferenceButton.Type.Images => ReferenceImageCatalog.m_Instance.CurrentImagesDirectory,
                ReferenceButton.Type.BackgroundImages => BackgroundImageCatalog.m_Instance.CurrentBackgroundImagesDirectory,
                ReferenceButton.Type.Models => ModelCatalog.m_Instance.CurrentModelsDirectory,
                ReferenceButton.Type.Videos => VideoCatalog.Instance.CurrentVideoDirectory,
                ReferenceButton.Type.SavedStrokes => SavedStrokesCatalog.Instance.CurrentSavedStrokesDirectory,
                ReferenceButton.Type.SoundClips => SoundClipCatalog.Instance.CurrentSoundClipDirectory,
                _ => throw new System.InvalidOperationException(
                    $"Unsupported reference tab type: {m_CurrentTab.ReferenceButtonType}")
            };

            string displayPath;
            if (m_CurrentTab.ReferenceButtonType == ReferenceButton.Type.Models)
            {
                // Show "Models" for the root directory
                if (currentDir.Equals(App.ModelLibraryPath(), System.StringComparison.OrdinalIgnoreCase))
                {
                    displayPath = "Models";
                }
                else if (!string.IsNullOrEmpty(App.BlocksModelLibraryPath()) &&
                         currentDir.Equals(App.BlocksModelLibraryPath(), System.StringComparison.OrdinalIgnoreCase))
                {
                    displayPath = "Open Blocks";
                }
                else if (currentDir.Equals(App.QuillMediaLibraryPath(), System.StringComparison.OrdinalIgnoreCase))
                {
                    displayPath = "Quill";
                }
                else if (currentDir.StartsWith(App.MediaLibraryPath()))
                {
                    displayPath = currentDir.Substring(App.MediaLibraryPath().Length);
                }
                else
                {
                    displayPath = new DirectoryInfo(currentDir).Name;
                }
            }
            else
            {
                displayPath = currentDir?.Substring(App.MediaLibraryPath().Length);
            }

            m_CurrentDirectory = currentDir;

            if (m_DirectoryChooserPopupButton != null)
            {
                // TMP parses backslash escapes (e.g. the \v in \vox) as control
                // characters. Escape path separators so directory names stay literal.
                m_DirectoryChooserPopupButton.ButtonLabel = (displayPath ?? string.Empty).Replace("\\", "\\\\");
                m_CurrentSubdirectories = AndroidDirectStorage.GetDirectories(currentDir);

                if (m_CurrentTab.ReferenceButtonType == ReferenceButton.Type.Models)
                {
                    var mainModelsPath = App.ModelLibraryPath();
                    var blocksPath = App.BlocksModelLibraryPath();
                    bool isMainRoot = currentDir.Equals(mainModelsPath, System.StringComparison.OrdinalIgnoreCase);
                    bool isBlocksRoot = !string.IsNullOrEmpty(blocksPath) &&
                                       currentDir.Equals(blocksPath, System.StringComparison.OrdinalIgnoreCase);

                    // At main root: show real subdirectories and the other model libraries
                    if (isMainRoot)
                    {
                        var subdirList = new System.Collections.Generic.List<string>(m_CurrentSubdirectories);

                        // Add Open Blocks as a virtual subdirectory
                        if (!string.IsNullOrEmpty(blocksPath) && Directory.Exists(blocksPath))
                        {
                            subdirList.Add(blocksPath);
                        }

                        var quillPath = App.QuillMediaLibraryPath();
                        if (Directory.Exists(quillPath))
                        {
                            subdirList.Add(quillPath);
                        }

                        m_CurrentSubdirectories = subdirList.ToArray();
                    }
                    // At Blocks root: hide subdirectories (flat hierarchy)
                    else if (isBlocksRoot)
                    {
                        m_CurrentSubdirectories = new string[0];
                    }
                }

                // The tree is worth opening if there is anywhere else to go from here.
                // (At the tree root, its children are exactly m_CurrentSubdirectories.)
                m_HasDirectoryTree = m_CurrentSubdirectories.Length > 0 ||
                    !ReferenceDirectoryTree.PathsEqual(
                        GetDirectoryTreeRoot(), ReferenceDirectoryTree.Normalize(currentDir));
            }

            base.RefreshPage();
            m_FolderNavButtonsNeedUpdate = m_DirectoryChooserPopupButton != null;
            UpdateInfoText();
        }

        private void UpdateNavButtonState()
        {
            if (m_CurrentTab.Catalog.IsSubDirectoryOfHome() && !m_CurrentTab.Catalog.IsHomeDirectory())
            {
                m_DirectoryHomeButton.SetButtonAvailable(true);
                m_DirectoryUpButton.SetButtonAvailable(true);

                m_DirectoryHomeButton.SetDescriptionUnavailable(false);
                m_DirectoryUpButton.SetDescriptionUnavailable(false);
            }
            else
            {
                m_DirectoryHomeButton.SetButtonAvailable(false);
                m_DirectoryUpButton.SetButtonAvailable(false);

                m_DirectoryHomeButton.SetDescriptionUnavailable(true);
                m_DirectoryUpButton.SetDescriptionUnavailable(true);
            }

            if (!m_HasDirectoryTree)
            {
                m_DirectoryChooserPopupButton.SetButtonAvailable(false);
                m_DirectoryChooserPopupButton.SetDescriptionUnavailable(true);
            }
            else
            {
                m_DirectoryChooserPopupButton.SetButtonAvailable(true);
                m_DirectoryChooserPopupButton.SetDescriptionUnavailable(false);
            }

            m_NoData.gameObject.SetActive(false);
            m_NoSavedStrokes.gameObject.SetActive(false);
            // Only show for truly empty home directories
            if (m_CurrentTab.ReferenceButtonType == ReferenceButton.Type.SavedStrokes)
            {
                m_NoSavedStrokes.gameObject.SetActive(
                    m_CurrentTab.Catalog.IsHomeDirectory() &&
                    m_CurrentTab.Catalog.ItemCount == 0 &&
                    m_CurrentSubdirectories.Length == 0
                );
            }
            else
            {
                m_NoData.gameObject.SetActive(
                    m_CurrentTab.Catalog.IsHomeDirectory() &&
                    m_CurrentTab.Catalog.ItemCount == 0 &&
                    m_CurrentSubdirectories.Length == 0
                );
            }
        }

        void OnCatalogChanged()
        {
            RefreshPage();
        }

        protected override void OnUpdateGazeBehavior(Color rPanelColor)
        {
            base.OnUpdateGazeBehavior(rPanelColor);
            if (m_CurrentTab != null)
            {
                m_CurrentTab.OnUpdateGazeBehavior(rPanelColor, m_GazeActive,
                    m_CurrentState == PanelState.Available);
            }
        }

        protected override void UpdateButtonTransitionScale(float fScale)
        {
            m_CurrentTab.UpdateButtonTransitionScale(fScale);
        }

        public override bool RaycastAgainstMeshCollider(Ray ray, out RaycastHit hitInfo, float dist)
        {
            if (base.RaycastAgainstMeshCollider(ray, out hitInfo, dist))
            {
                return true;
            }
            return m_FlyoutTab != null &&
                m_FlyoutTab.RaycastAgainstMeshCollider(ray, out hitInfo, dist);
        }

        // Returns the directory tree for the current tab, rebuilt from disk.
        // revealCurrent expands the path down to the current directory.
        public ReferenceDirectoryTree GetDirectoryTree(bool revealCurrent)
        {
            string home = m_CurrentTab.Catalog.HomeDirectory;
            if (!m_DirectoryTrees.TryGetValue(home, out var tree))
            {
                tree = new ReferenceDirectoryTree(GetDirectoryTreeChildren, GetDirectoryLabel);
                m_DirectoryTrees[home] = tree;
            }
            tree.Rebuild(GetDirectoryTreeRoot(), m_CurrentDirectory, revealCurrent);
            return tree;
        }

        private string GetDirectoryTreeRoot()
        {
            string home = ReferenceDirectoryTree.Normalize(m_CurrentTab.Catalog.HomeDirectory);
            string current = ReferenceDirectoryTree.Normalize(m_CurrentDirectory);
            if (string.IsNullOrEmpty(current) ||
                ReferenceDirectoryTree.PathsEqual(home, current) ||
                ReferenceDirectoryTree.IsPathWithin(home, current))
            {
                return home;
            }
            // Open Blocks is presented as a virtual subdirectory of the Models home.
            if (m_CurrentTab.ReferenceButtonType == ReferenceButton.Type.Models &&
                IsBlocksRoot(current))
            {
                return home;
            }
            // Somewhere outside home: show the tree from where we are.
            return current;
        }

        private static bool IsBlocksRoot(string path)
        {
            string blocksPath = App.BlocksModelLibraryPath();
            return !string.IsNullOrEmpty(blocksPath) && ReferenceDirectoryTree.PathsEqual(
                ReferenceDirectoryTree.Normalize(blocksPath), ReferenceDirectoryTree.Normalize(path));
        }

        private string[] GetDirectoryTreeChildren(string path)
        {
            bool isModels = m_CurrentTab.ReferenceButtonType == ReferenceButton.Type.Models;
            // Open Blocks is kept flat.
            if (isModels && IsBlocksRoot(path))
            {
                return new string[0];
            }

            List<string> children;
            try
            {
                children = AndroidDirectStorage.GetDirectories(path)
                    .OrderBy(p => Path.GetFileName(p), System.StringComparer.OrdinalIgnoreCase)
                    .ToList();
            }
            catch (System.Exception e) when (
                e is IOException || e is System.UnauthorizedAccessException ||
                e is System.Security.SecurityException)
            {
                return new string[0];
            }

            if (isModels && ReferenceDirectoryTree.PathsEqual(
                    ReferenceDirectoryTree.Normalize(path),
                    ReferenceDirectoryTree.Normalize(App.ModelLibraryPath())))
            {
                string blocksPath = App.BlocksModelLibraryPath();
                if (!string.IsNullOrEmpty(blocksPath) && Directory.Exists(blocksPath) &&
                    !children.Any(c => IsBlocksRoot(c)))
                {
                    children.Add(blocksPath);
                }
            }
            return children.ToArray();
        }

        public string GetDirectoryLabel(string path)
        {
            if (IsBlocksRoot(path))
            {
                return "Open Blocks";
            }
            if (m_CurrentTab.ReferenceButtonType == ReferenceButton.Type.Models &&
                ReferenceDirectoryTree.PathsEqual(
                    ReferenceDirectoryTree.Normalize(path),
                    ReferenceDirectoryTree.Normalize(App.ModelLibraryPath())))
            {
                return "Models";
            }
            string name = Path.GetFileName(ReferenceDirectoryTree.Normalize(path));
            return string.IsNullOrEmpty(name) ? path : name;
        }

        public void ChangeDirectoryForCurrentTab(string path)
        {
            m_CurrentTab.PageIndex = 0;
            GotoPage(m_CurrentTab.PageIndex);
            m_CurrentTab.Catalog.ChangeDirectory(path);
        }

        private void UpdateInfoText()
        {
            if (m_InfoText != null)
            {
                // TODO localize
                m_InfoText.text = $"{m_CurrentTab.Catalog.ItemCount} Files {m_CurrentSubdirectories.Length} Subfolders";
            }
        }

        public void ChangeRelativeFolderForCurrentTab(string relativePath)
        {
            var path = Path.Join(m_CurrentTab.Catalog.HomeDirectory, relativePath);
            ChangeDirectoryForCurrentTab(path);
        }

        public void HomeFolderForCurrentTab(string path)
        {
            ChangeDirectoryForCurrentTab(m_CurrentTab.Catalog.HomeDirectory);
        }

        public void NavigateUpForCurrentTab()
        {
            if (m_CurrentTab.Catalog.IsSubDirectoryOfHome() && !m_CurrentTab.Catalog.IsHomeDirectory())
            {
                var currentDir = new DirectoryInfo(m_CurrentTab.Catalog.GetCurrentDirectory());
                var parentPath = currentDir.Parent?.FullName;

                if (m_CurrentTab.ReferenceButtonType == ReferenceButton.Type.Models && parentPath != null)
                {
                    var homeDir = m_CurrentTab.Catalog.HomeDirectory;
                    var catalog = (ModelCatalog)m_CurrentTab.Catalog;
                    ChangeDirectoryForCurrentTab(catalog.IsLibraryDirectory(parentPath) ? parentPath : homeDir);
                }
                else if (parentPath != null)
                {
                    ChangeDirectoryForCurrentTab(parentPath);
                }
            }
        }
    }
} // namespace TiltBrush
