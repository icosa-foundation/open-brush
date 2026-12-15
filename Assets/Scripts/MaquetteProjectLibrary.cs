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

        internal static bool IsRoot(string path) => string.Equals(path, Root, StringComparison.OrdinalIgnoreCase);

        internal static bool IsProjectFile(string path) =>
            path.EndsWith(".mqp", StringComparison.OrdinalIgnoreCase);

        // Maquette keeps a recent-project index here even when the actual projects
        // live elsewhere. Never promote a local Open Brush file into this view.
        internal static List<string> ExternalProjects(string projects, string openBrushRoot)
        {
            var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var local = Path.GetFullPath(openBrushRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            bool IsLocal(string path) => path.Equals(local, StringComparison.OrdinalIgnoreCase) ||
                path.StartsWith($"{local}{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

            void AddRecent(string path)
            {
                if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path)) return;
                path = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (IsLocal(path)) return;
                if ((IsProjectFile(path) && File.Exists(path)) || File.Exists(Path.Combine(path, "manifest.json.mq")))
                    paths.Add(path);
            }

            void Scan(string folder)
            {
                if (IsLocal(folder)) return;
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
                        if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) == 0) Scan(child);
                }
                catch (Exception e) when (e is IOException || e is UnauthorizedAccessException)
                {
                    UnityEngine.Debug.LogWarning($"[MaquetteLibrary] Cannot scan {folder}: {e.Message}");
                }
            }

            if (!Directory.Exists(projects)) return new List<string>();
            Scan(Path.GetFullPath(projects));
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
