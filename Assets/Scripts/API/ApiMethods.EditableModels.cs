// Copyright 2022 The Open Brush Authors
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
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using UnityEngine;

namespace TiltBrush
{
    public static partial class ApiMethods
    {
        [ApiEndpoint(
            "model.webimport",
            "Imports a model given a url or a filename in Media Library\\Models (Models loaded from a url are saved locally first)",
            "Andy\\Andy.obj"
        )]
        [ApiEndpoint(
            "import.webmodel",
            "Same as model.webimport (backwards compatibility for poly.pizza)",
            "Andy\\Andy.obj"
        )]
        public static void ImportWebModel(string url)
        {
            Uri uri;
            try { uri = new Uri(url); }
            catch (UriFormatException)
            { return; }
            var ext = uri.Segments.Last().Split('.').Last();

            // Is it a valid 3d model extension?
            if (ext != "off" && ext != "obj" && ext != "gltf" && ext != "glb" && ext != "fbx" && ext != "svg")
            {
                return;
            }
            var destinationPath = Path.Combine("Models", uri.Host);
            string filename = _DownloadMediaFileFromUrl(uri, destinationPath);
            // Very basic workaround for dependent files like .bin and textures
            // TODO
            // 1. Handle GLB
            // 2. Handle other formats
            // 3. Handle zip files
            // 4. Create subdirectories for each model
            if (ext == "gltf")
            {
                // Split the url into a base uri and the filename
                var baseUri = new Uri(uri, ".");

                var fullLocalPath = Path.Combine(App.ModelLibraryPath(), uri.Host);

                var jsonString = File.ReadAllText(Path.Combine(fullLocalPath, filename));
                JObject jsonObject = JObject.Parse(jsonString);
                List<string> externalFiles = jsonObject["buffers"].Select(j => j["uri"].Value<string>()).ToList();
                externalFiles.AddRange(jsonObject["images"].Select(j => j["uri"].Value<string>()).ToList());
                foreach (var externalFile in externalFiles)
                {
                    var newUri = new Uri(baseUri, externalFile);
                    var subdir = Path.GetDirectoryName(externalFile);
                    string dependencyDirectory = string.IsNullOrEmpty(subdir)
                        ? fullLocalPath
                        : GetSafeRelativePathInDirectory(
                            fullLocalPath, subdir, "model dependency directory",
                            allowBaseDirectory: true);
                    _DownloadMediaFileFromUrlToDirectory(
                        newUri, dependencyDirectory, allowRedirects: true);
                }
            }
            ImportModel(Path.Combine(uri.Host, filename));
        }

        [ApiEndpoint(
            "model.icosaimport",
            "Imports a model from the Icosa Gallery given a model id",
            "9L2Lt-sxzdp"
        )]
        public static void ImportIcosaModel(string modelId)
        {
            ApiManager.Instance.LoadPolyModel(modelId);
        }

        [ApiEndpoint("model.blocks.extrude", "Pulls a native Blocks face outward. Arguments are model index, native mesh ID, native face ID and distance in model units.")]
        public static void ExtrudeBlocksFace(int index, int meshId, int faceId, float distance)
        {
            _GetActiveModel(index).ExtrudeBlocksFace(meshId, faceId, distance);
        }

        [ApiEndpoint("model.blocks.export", "Exports an active Blocks model by index to the Exports folder. The filename is optional. Returns the exported path.", "0,My model")]
        public static string ExportBlocksModel(int index, string filename = null)
        {
            var models = WidgetManager.m_Instance.ActiveModelWidgets;
            if (index < 0) index += models.Count;
            if (index < 0 || index >= models.Count) return "error: Invalid active model index.";

            var widget = models[index].WidgetScript;
            var document = widget.EditableBlocksDocument ?? widget.Model?.BlocksSource;
            if (document == null || !string.IsNullOrEmpty(widget.Subtree))
                return "error: Choose a whole native Blocks model.";

            document = document.ForStandaloneExport();
            if (document.meshes.Count == 0) return "error: No Blocks geometry to export.";

            string temporaryPath = null;
            try
            {
                filename ??= FileUtils.SanitizeFilename(widget.Model.HumanName);
                ValidateSafeFilename(filename, "Blocks export filename");
                if (filename.EndsWith(".blocks", StringComparison.OrdinalIgnoreCase))
                    filename = Path.GetFileNameWithoutExtension(filename);
                ValidateSafeFilename(filename, "Blocks export name");

                var directory = Path.GetFullPath(App.UserExportPath());
                Directory.CreateDirectory(directory);
                var path = FileUtils.GenerateNonexistentFilename(directory, filename, ".blocks");
                temporaryPath = Path.Combine(directory, $".{Guid.NewGuid():N}.tmp");
                File.WriteAllBytes(temporaryPath, BlocksModelImporter.Write(document));
                File.Move(temporaryPath, path);
                return path;
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException || ex is UnauthorizedAccessException)
            {
                return $"error: {ex.Message}";
            }
            finally
            {
                if (temporaryPath != null && File.Exists(temporaryPath))
                {
                    try { File.Delete(temporaryPath); }
                    catch (IOException ex) { Debug.LogWarning($"[BlocksExport] {ex.Message}"); }
                    catch (UnauthorizedAccessException ex) { Debug.LogWarning($"[BlocksExport] {ex.Message}"); }
                }
            }
        }

        private static async Task SetupWidgetAfterLoadAsync(Model model, ModelWidget widget, string subtree, CreateWidgetCommand cmd)
        {
            bool assignedToWidget = false;
            try
            {
                await model.LoadModelAsync();
                model.EnsureCollectorExists();

                // Now assign the model, which triggers LoadModel() in the widget
                // This must happen after the model is loaded (m_ModelParent is set)
                widget.Model = model;
                assignedToWidget = true;
                model.ReleaseFromCatalog();

                // Calculate proper size based on model bounds (same as normal model loading)
                float maxExtent = 2 * Mathf.Max(model.m_MeshBounds.extents.x,
                    Mathf.Max(model.m_MeshBounds.extents.y, model.m_MeshBounds.extents.z));
                float consistentSize;
                if (maxExtent == 0.0f)
                {
                    consistentSize = 1.0f;
                }
                else
                {
                    consistentSize = 0.25f * App.METERS_TO_UNITS / maxExtent;
                }

                widget.SetSignedWidgetSize(consistentSize);

                // Now enable preservation to prevent async overrides
                widget.SetPreserveCustomSize(true);
                widget.Subtree = subtree;
                widget.SyncHierarchyToSubtree();
                widget.AddSceneLightGizmos();
                cmd.SetWidgetCost(widget.GetTiltMeterCost());
            }
            finally
            {
                if (!assignedToWidget)
                {
                    model.ReleaseFromCatalog();
                }
            }
        }

        [ApiEndpoint(
            "model.import",
            "Imports a model given a filename in Media Library\\Models (Models loaded from a url are saved locally first)",
            "Andy.glb"
        )]
        public static ModelWidget ImportModel(string location)
        {
            // Normalize path slashes
            location = location.Replace(@"\\", "/");
            location = location.Replace(@"//", "/");
            location = location.Replace(@"\", "/");

            var parts = location.Split("#");

            // At this point we've got a relative path to a file in Models
            string relativePath = parts[0];
            GetSafeRelativePathInDirectory(
                App.ModelLibraryPath(), relativePath, "model path");
            string subtree = null;
            if (parts.Length > 1)
            {
                subtree = location.Substring(relativePath.Length + 1);
            }
            var model = new Model(relativePath);

            var cmd = new CreateWidgetCommand(WidgetManager.m_Instance.ModelWidgetPrefab, _CurrentBrushTransform(), forceTransform: true);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
            ModelWidget widget = cmd.Widget as ModelWidget;
            if (widget != null)
            {
                // Start async load and setup widget when complete (fire-and-forget)
                // Model assignment happens in SetupWidgetAfterLoadAsync after loading completes
                _ = SetupWidgetAfterLoadAsync(model, widget, subtree, cmd);

                widget.Show(true);
            }
            else
            {
                Debug.LogWarning("Failed to create EditableModelWidget");
                return null;
            }

            WidgetManager.m_Instance.WidgetsDormant = false;
            SketchControlsScript.m_Instance.EatGazeObjectInput();
            SelectionManager.m_Instance.RemoveFromSelection(false);

            return widget;
        }

        [ApiEndpoint(
            "model.breakapart",
            "Breaks apart a model",
            "0"
        )]
        public static void BreakApartModel(int index)
        {
            var model = _GetActiveModel(index);
            var voxelTool = SketchSurfacePanel.m_Instance.GetToolOfType(BaseTool.ToolType.VoxelTool) as VoxelTool;
            voxelTool?.FinishEditing();
            model.CommitVoxRegionSelection();
            var cmd = new BreakModelApartCommand(model);
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(cmd);
        }
    }
}
