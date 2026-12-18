// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace TiltBrush
{
    internal static class MaquetteProjectLibrary
    {
        internal static string Root => Path.Combine(
            System.Environment.GetFolderPath(System.Environment.SpecialFolder.MyDocuments), "Maquette", "Projects");

        private static bool IsProjectFile(string path) =>
            path.EndsWith(".mqp", StringComparison.OrdinalIgnoreCase);

        internal static List<string> Projects(string models, string sketches)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string projects = Root;
            void AddRecent(string path)
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return;
                path = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if ((IsProjectFile(path) && File.Exists(path)) || File.Exists(Path.Combine(path, "manifest.json.mq")))
                    paths.Add(path);
            }

            // Generated model variants can include thousands of files, none of them projects.
            string generated = Path.GetFullPath(Path.Combine(models, "Native Imports"));
            void Scan(string folder)
            {
                try
                {
                    if (File.Exists(Path.Combine(folder, "manifest.json.mq")))
                    {
                        paths.Add(folder);
                        return;
                    }
                    foreach (var file in Directory.EnumerateFiles(folder))
                        if (IsProjectFile(file)) paths.Add(file);
                    foreach (var child in Directory.EnumerateDirectories(folder))
                        if (!string.Equals(child, generated, StringComparison.OrdinalIgnoreCase) &&
                            (File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) Scan(child);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    UnityEngine.Debug.LogWarning($"[MaquetteLibrary] Cannot scan {folder}: {e.Message}");
                }
            }

            foreach (string root in new[] { projects, models, sketches })
                if (Directory.Exists(root)) Scan(Path.GetFullPath(root));
            string recents = Path.Combine(projects, "Recents.json");
            if (File.Exists(recents))
            {
                try
                {
                    if (JObject.Parse(File.ReadAllText(recents))["documents"] is JArray documents)
                    {
                        foreach (var entry in documents.OfType<JObject>())
                        {
                            if (entry["path"]?.Type != JTokenType.String) continue;
                            try { AddRecent((string)entry["path"]); }
                            catch (Exception e) when (e is ArgumentException || e is IOException || e is NotSupportedException)
                            {
                                UnityEngine.Debug.LogWarning($"[MaquetteLibrary] Invalid recent project: {e.Message}");
                            }
                        }
                    }
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException || e is JsonException)
                {
                    UnityEngine.Debug.LogWarning($"[MaquetteLibrary] Cannot read {recents}: {e.Message}");
                }
            }
            return paths.OrderBy(path => Path.GetFileName(path), StringComparer.OrdinalIgnoreCase).ToList();
        }
    }
}
