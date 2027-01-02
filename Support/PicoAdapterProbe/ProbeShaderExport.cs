// Copy into the isolated adapter probe project's Assets/Editor directory.
// Exercise the actual adapter converter without the separate bundle compiler.
using System;
using System.IO;
using System.Linq;
using ByteDance.PICO.SpatialAdapter.Exporter.Editor.ShaderGraph;
using UnityEditor;
using UnityEngine;

public static class ProbeShaderExport
{
    private const string Root = "Packages/com.icosa.open-brush-unity-tools/Runtime/Shaders";

    public static void Run()
    {
        var output = Path.GetFullPath("ShaderProbeOutput");
        Directory.CreateDirectory(output);
        var graphs = Directory.GetFiles(Root, "*.shadergraph", SearchOption.AllDirectories)
            .Concat(Directory.Exists("Assets/ProbeVariants")
                ? Directory.GetFiles("Assets/ProbeVariants", "*.shadergraph")
                : Array.Empty<string>())
            .Select(path => path.Replace('\\', '/')).OrderBy(path => path).ToArray();
        if (graphs.Length == 0) throw new InvalidOperationException("[OBGraphProbe] No graphs found");
        using var summary = new StreamWriter(Path.Combine(output, "results.tsv"));
        summary.WriteLine("graph\timport\texport\tgeometry\treason");
        int exported = 0;
        foreach (var graph in graphs)
        {
            string name = Path.GetFileNameWithoutExtension(graph);
            string file = Path.Combine(output, $"{name}.usda");
            string reason = "";
            bool ok = false, geometry = false;
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(graph);
            bool imported = shader && !ShaderUtil.ShaderHasError(shader);
            try
            {
                if (File.Exists(file)) File.Delete(file);
                ok = ShaderGraphExporter.ExportShaderGraph(graph, file, output, out reason);
                if (ok)
                {
                    var usd = File.ReadAllText(file);
                    ok = usd.Contains("outputs:mtlx:surface.connect");
                    geometry = usd.Contains("outputs:realitykit:vertex.connect");
                    if (!ok) reason = "Missing surface output";
                }
            }
            catch (Exception ex) { reason = $"{ex.GetType().Name} {ex.Message}"; }
            if (ok) ++exported;
            reason = (reason ?? "").Replace('\t', ' ').Replace('\r', ' ').Replace('\n', ' ');
            summary.WriteLine($"{name}\t{imported}\t{ok}\t{geometry}\t{reason}");
            Debug.Log($"[OBGraphProbe] {name} import={imported} export={ok} geometry={geometry}");
        }
        Debug.Log($"[OBGraphProbe] COMPLETE exported={exported}/{graphs.Length}");
    }
}