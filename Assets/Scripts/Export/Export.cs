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
using UnityEngine;
using UnityEngine.Localization.Settings;
using UnityGLTF;

namespace TiltBrush
{

    public static class Export
    {
        public enum GlbExportMode
        {
            OpenBrush,
            Static,
        }

        public static GlbExportMode CurrentGlbExportMode { get; private set; } =
            GlbExportMode.OpenBrush;

        private sealed class GlbExportModeScope : IDisposable
        {
            private readonly GlbExportMode m_PreviousMode;

            public GlbExportModeScope(GlbExportMode mode)
            {
                m_PreviousMode = CurrentGlbExportMode;
                CurrentGlbExportMode = mode;
            }

            public void Dispose()
            {
                CurrentGlbExportMode = m_PreviousMode;
            }
        }

        const string kExportDocumentationUrl = "https://docs.google.com/document/d/11ZsHozYn9FnWG7y3s3WAyKIACfbfwb4PbaS8cZ_xjvo#heading=h.im5f33smiavy";
#if UNITY_ANDROID || UNITY_IOS
  const string kExportReadmeName = "README.txt";
  const string kExportReadmeBody = "Please see " + kExportDocumentationUrl;
#else
        const string kExportReadmeName = "README.url";
        const string kExportReadmeBody = @"[InternetShortcut]
URL=" + kExportDocumentationUrl;
#endif
        const string kExportSuccess = "EXPORT_SUCCESS";

        // Returns a writable name for the export file, creating any directories as necessary;
        // or null on failure.
        private static string MakeExportPath(string parent, string basename, string ext)
        {
            string child = FileUtils.GenerateNonexistentFilename(parent, basename: ext, extension: "");
            if (!FileUtils.InitializeDirectoryWithUserError(
                    child, "Failed to create export directory for " + ext))
            {
                return null;
            }

            return Path.Combine(child, string.Format("{0}.{1}", basename, ext));
        }

        // A helper for managing our progress bar
        class Progress
        {
            private Dictionary<string, float> m_workAmount = new Dictionary<string, float>();
            private float m_totalWork = 0.001f; // avoids divide-by-zero
            private float m_completedWork = 0;

            public Progress()
            {
                OverlayManager.m_Instance.UpdateProgress(0);
            }

            // If you call SetWork with a non-zero value, you shoud also eventually call CompleteWork
            public void SetWork(string name, float effort = 1)
            {
                if (!m_workAmount.ContainsKey(name))
                {
                    m_workAmount[name] = effort;
                    m_totalWork += effort;
                }
                else
                {
                    Debug.LogErrorFormat("Added {0} twice", name);
                }
            }

            // It's ok to call CompleteWork with a name you haven't yet set; it's a no-op.
            public void CompleteWork(string name)
            {
                float work;
                m_workAmount.TryGetValue(name, out work);
                m_completedWork += work;
                OverlayManager.m_Instance.UpdateProgress(m_completedWork / m_totalWork);
            }
        }


        static bool IsExportEnabled(string format)
        {
            // I couldn't figure out how to get the default value from the config file for a dictionary with a getter/setter
            // so I'm handling defaults here.
            var formats = App.UserConfig.Export.Formats;
            if (formats == null)
            {
                formats = new Dictionary<string, bool>
                {
                    { "fbx", true },
                    { "glb", true },
                    { "newglb", true },
                    { "static-glb", true },
                    { "json", false },
                    { "latk", false },
                    { "obj", true },
                    { "stl", false },
                    { "usd", false },
                    { "vox", false },
                    { "wrl", false },
                };
            }
            if (formats.TryGetValue(format, out bool enabled))
            {
                return enabled;
            }
            return format == "static-glb";
        }

        public static void ExportScene()
        {
            var current = SaveLoadScript.m_Instance.SceneFile;
            string validHumanName = FileUtils.GetValidFilename(current.HumanName);
            if (string.IsNullOrEmpty(validHumanName))
            {
                validHumanName = FileUtils.GetValidFilename("Untitled");
            }
            string basename = validHumanName;

            string parent = FileUtils.GenerateNonexistentFilename(App.UserExportPath(), basename, "");
            if (!FileUtils.InitializeDirectoryWithUserError(
                    parent, "Failed to create export directory")) return;

            // Set up progress bar.
            var progress = new Progress();
            if (App.PlatformConfig.EnableExportJson && IsExportEnabled("json"))
            {
                progress.SetWork("json");
            }
#if FBX_SUPPORTED
            if (App.PlatformConfig.EnableExportFbx && IsExportEnabled("fbx"))
            {
                progress.SetWork("fbx");
            }
            if (IsExportEnabled("obj"))
            {
                progress.SetWork("obj");
            }
#endif

#if USD_SUPPORTED
            if (App.PlatformConfig.EnableExportUsd && IsExportEnabled("usd"))
            {
                progress.SetWork("usd");
            }
#endif

            if (IsExportEnabled("latk"))
            {
                progress.SetWork("latk");
            }

            if (IsExportEnabled("wrl"))
            {
                progress.SetWork("wrl");
            }

            if (IsExportEnabled("stl"))
            {
                progress.SetWork("stl");
            }

            if (IsExportEnabled("vox"))
            {
                progress.SetWork("vox");
            }

            if (App.PlatformConfig.EnableExportGlb)
            {
                if (IsExportEnabled("glb")) { progress.SetWork("glb"); }
                if (IsExportEnabled("newglb")) { progress.SetWork("newglb"); }
                if (IsExportEnabled("static-glb")) { progress.SetWork("static-glb"); }
            }

            // Isolate the entire format operation, including path creation and cleanup.
            void RunExport(string format, Action export)
            {
                try
                {
                    export();
                }
                catch (Exception e)
                {
                    Debug.LogError($"[ExportFormatIsolation] {format} export failed: {e}");
                    OutputWindowScript.Error($"{format} export failed", e.Message);
                }
                finally
                {
                    progress.CompleteWork(format);
                }
            }

            string filename;

            RunExport("json", () =>
            {
                if (App.PlatformConfig.EnableExportJson && IsExportEnabled("json") &&
                    (filename = MakeExportPath(parent, basename, "json")) != null)
                {
                    OverlayManager.m_Instance.UpdateProgress(0.1f);
                    ExportRaw.Export(filename);

                    // Also write the metadata that would normally go in the .tilt file
                    SketchSnapshot.ExportMetadata(filename.Replace(".json", ".metadata.json"));
                }
            });

#if FBX_SUPPORTED
            RunExport("fbx", () =>
            {
                if (App.PlatformConfig.EnableExportFbx && IsExportEnabled("fbx") &&
                    (filename = MakeExportPath(parent, basename, "fbx")) != null)
                {
                    OverlayManager.m_Instance.UpdateProgress(0.3f);
                    ExportFbx.Export(filename,
                        App.UserConfig.Export.ExportBinaryFbx ? ExportFbx.kFbxBinary : ExportFbx.kFbxAscii,
                        App.UserConfig.Export.ExportFbxVersion);
                    OverlayManager.m_Instance.UpdateProgress(0.5f);
                }
            });

            RunExport("obj", () =>
            {
                if (IsExportEnabled("obj") && App.PlatformConfig.EnableExportFbx &&
                    (filename = MakeExportPath(parent, basename, "obj")) != null)
                {
                    // This has never been tested with the new fbx export style and may not work
                    ExportFbx.Export(filename, ExportFbx.kObj);
                }
            });
#endif

#if USD_SUPPORTED
            RunExport("usd", () =>
            {
                if (App.PlatformConfig.EnableExportUsd && IsExportEnabled("usd") &&
                    (filename = MakeExportPath(parent, basename, "usd")) != null)
                {
                    ExportUsd.ExportPayload(filename);
                }
            });
#endif

            RunExport("latk", () =>
            {
                if (IsExportEnabled("latk") &&
                    (filename = MakeExportPath(parent, basename, "latk")) != null)
                {
                    ExportLatk.Export(filename);
                }
            });

            RunExport("wrl", () =>
            {
                if (IsExportEnabled("wrl") &&
                    (filename = MakeExportPath(parent, basename, "wrl")) != null)
                {
                    ExportVrml.Export(filename);
                }
            });

            RunExport("stl", () =>
            {
                if (IsExportEnabled("stl") &&
                    (filename = MakeExportPath(parent, basename, "stl")) != null)
                {
                    ExportStl.Export(filename);
                }
            });

            RunExport("vox", () =>
            {
                if (IsExportEnabled("vox"))
                {
                    ExportEditableVoxWidgets(Path.Combine(parent, "vox"));
                }
            });

            RunExport("glb", () =>
            {
                if (App.PlatformConfig.EnableExportGlb && IsExportEnabled("glb"))
                {
                    // Legacy GLTF export
                    string extension = App.Config.m_EnableGlbVersion2 ? "glb" : "glb1";
                    int gltfVersion = App.Config.m_EnableGlbVersion2 ? 2 : 1;
                    filename = MakeExportPath(parent, basename, extension);
                    if (filename != null)
                    {
                        OverlayManager.m_Instance.UpdateProgress(0.6f);

                        // TBT doesn't need (or want) brush textures in the output because it replaces all
                        // the materials, so it's fine to keep those http:. However, Sketchfab doesn't support
                        // http textures so if uploaded, this glb will have missing textures.
                        var exporter = new ExportGlTF();
                        exporter.ExportBrushStrokes(
                            filename, AxisConvention.kGltf2, binary: true, doExtras: true,
                            includeLocalMediaContent: true,
                            gltfVersion: gltfVersion,
                            selfContained: true
                        );
                    }
                }
            });

            RunExport("newglb", () =>
            {
                if (App.PlatformConfig.EnableExportGlb && IsExportEnabled("newglb"))
                {
                    OverlayManager.m_Instance.UpdateProgress(0.7f);
                    ExportNewGlb(Path.Combine(parent, $"newglb"), basename, App.UserConfig.Export.ExportEnvironment);
                }
            });

            RunExport("static-glb", () =>
            {
                if (!App.PlatformConfig.EnableExportGlb || !IsExportEnabled("static-glb")) return;
                OverlayManager.m_Instance.UpdateProgress(0.8f);
                ExportStaticGlb(
                    Path.Combine(parent, "static-glb"), basename,
                    App.UserConfig.Export.ExportEnvironment);
            });

            OutputWindowScript.m_Instance.CreateInfoCardAtController(
                InputManager.ControllerName.Brush, basename +
                $" {LocalizationSettings.StringDatabase.GetLocalizedString(kExportSuccess)}");
            ControllerConsoleScript.m_Instance.AddNewLine("Located in " + App.UserExportPath());

            string readmeFilename = Path.Combine(App.UserExportPath(), kExportReadmeName);
            if (!File.Exists(readmeFilename) && !Directory.Exists(readmeFilename))
            {
                File.WriteAllText(readmeFilename, kExportReadmeBody);
            }
        }

        private static void ExportEditableVoxWidgets(string destinationDirectory)
        {
            var widgets = WidgetManager.m_Instance.ActiveModelWidgets
                .Select(widgetData => widgetData.WidgetScript)
                .Where(widget => widget.EditableVoxDocument != null)
                .ToList();
            if (widgets.Count == 0)
            {
                return;
            }

            if (!FileUtils.InitializeDirectoryWithUserError(
                    destinationDirectory, "Failed to create export directory for vox"))
            {
                return;
            }

            var usedNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (ModelWidget widget in widgets)
            {
                string basename = GetVoxExportName(widget);
                string uniqueBasename = basename;
                int suffix = 2;
                while (!usedNames.Add(uniqueBasename))
                {
                    uniqueBasename = $"{basename}_{suffix}";
                    ++suffix;
                }

                string filename = Path.Combine(destinationDirectory, $"{uniqueBasename}.vox");
                File.WriteAllBytes(filename, widget.EditableVoxDocument.ToVoxBytes());
            }
        }

        private static string GetVoxExportName(ModelWidget widget)
        {
            string basename = FileUtils.GetValidFilename(widget.GetExportName());
            if (string.IsNullOrEmpty(basename) || basename == "Unknown")
            {
                basename = FileUtils.GetValidFilename(
                    widget.EditableVoxDocument.Models.FirstOrDefault()?.Name);
            }

            return string.IsNullOrEmpty(basename) ? "VoxelModel" : basename;
        }

        public static int ExportNewGlb(string destinationPath, string fileBaseName, bool exportEnvironment)
        {
            return ExportUnityGlb(
                destinationPath, fileBaseName, exportEnvironment, GlbExportMode.OpenBrush);
        }

        public static int ExportStaticGlb(
            string destinationPath, string fileBaseName, bool exportEnvironment)
        {
            return ExportUnityGlb(
                destinationPath, fileBaseName, exportEnvironment, GlbExportMode.Static);
        }

        private static int ExportUnityGlb(
            string destinationPath, string fileBaseName, bool exportEnvironment,
            GlbExportMode exportMode)
        {
            using (new GlbExportModeScope(exportMode))
            {
                // UnityGLTF export. The Open Brush plugin reads the scoped mode to select its
                // Open Brush-aware or static processing contract.
                var settings = App.Config.m_UnityGLTFSettings;
                var context = new ExportContext(settings);

                // Beware the two meanings of "layer" in the following code - Unity layers and Open Brush layers
                var layerCanvases = App.Scene.LayerCanvases.Select(x => x.transform).ToList();
                var layerMask = LayerMask.GetMask("MainCanvas");
                if (exportEnvironment)
                {
                    layerCanvases.Add(App.Instance.m_EnvironmentTransform);
                    layerMask |= LayerMask.GetMask("Environment");
                }
                context.ExportLayers = layerMask;

                var voxelGeometry = new List<IDisposable>();
                try
                {
                    foreach (var widget in layerCanvases.SelectMany(root => root.GetComponentsInChildren<ModelWidget>()).ToArray())
                    {
                        var geometry = widget.CreateVoxExportGeometry();
                        if (geometry != null) voxelGeometry.Add(geometry);
                    }
                    // Count the same finalized geometry that UnityGLTF will export.
                    int triangleCount = CountTrianglesInLayers(layerCanvases, layerMask);
                    var unityGltfexporter = new GLTFSceneExporter(layerCanvases.ToArray(), context);
                    try
                    {
                        unityGltfexporter.SaveGLB(destinationPath, $"{fileBaseName}.glb");
                    }
                    finally
                    {
                        foreach (var plugin in unityGltfexporter.Plugins.OfType<OpenBrushExportPluginConfig>())
                        {
                            plugin.RestoreSceneAfterExport();
                        }
                    }

                    return triangleCount;
                }
                finally
                {
                    foreach (var geometry in voxelGeometry) geometry.Dispose();
                }
            }
        }

        private static int CountTrianglesInLayers(List<Transform> layerRoots, LayerMask layerMask)
        {
            int totalTriangles = 0;

            foreach (var root in layerRoots)
            {
                var meshFilters = root.GetComponentsInChildren<MeshFilter>(includeInactive: false);
                foreach (var meshFilter in meshFilters)
                {
                    if (meshFilter.gameObject == null || meshFilter.sharedMesh == null) continue;

                    if ((layerMask & (1 << meshFilter.gameObject.layer)) != 0)
                    {
                        totalTriangles += meshFilter.sharedMesh.triangles.Length / 3;
                    }
                }

                var skinnedMeshRenderers =
                    root.GetComponentsInChildren<SkinnedMeshRenderer>(includeInactive: false);
                foreach (var skinnedMeshRenderer in skinnedMeshRenderers)
                {
                    if (skinnedMeshRenderer.gameObject == null ||
                        skinnedMeshRenderer.sharedMesh == null) continue;

                    if ((layerMask & (1 << skinnedMeshRenderer.gameObject.layer)) != 0)
                    {
                        totalTriangles += skinnedMeshRenderer.sharedMesh.triangles.Length / 3;
                    }
                }
            }

            return totalTriangles;
        }
    }
} // namespace TiltBrush
