# Apply only to the disposable 6.3 adapter copy created by Prepare.ps1.
param([Parameter(Mandatory)][string]$Project)
$ErrorActionPreference = 'Stop'
if (!(Test-Path "$Project/Assets/Editor/OBMeshBuild.cs")) { throw 'Expected isolated probe project' }
$sg="$Project/AdapterProbe/SpatialAdapter/Exporter/Editor/ShaderGraph"
$file = (Get-ChildItem $sg -Recurse -Filter ConverterUtil.cs | Where-Object {
    Select-String -LiteralPath $_.FullName -SimpleMatch 'AddUnaryOperatorNode(' -Quiet
}).FullName
$src = [IO.File]::ReadAllText($file)
$old = 'var inputDataType = outputTypeOverride ?? TypeUtil.GetMaterialXDataType(outputSlot);'
$new = 'var inputDataType = nodeType == MaterialXNodeType.Magnitude ? TypeUtil.GetMaterialXDataType(inputSlot) : outputTypeOverride ?? TypeUtil.GetMaterialXDataType(outputSlot);'
if (!$src.Contains($old) -and !$src.Contains($new)) { throw 'Unexpected unary converter version' }
[IO.File]::WriteAllText($file,$src.Replace($old,$new))
$file = "$sg/SharedShaderGraphExporter.cs"
$src = [IO.File]::ReadAllText($file)
$old = 'return "SHADERGRAPH." + record.graph;'
$new = @'
if (assetPath.EndsWith("/Probe_Fire.shadergraph", StringComparison.Ordinal))
            {
                // The probe binds one material per graph. Use the serializer's existing
                // material override API while the Android loader only supports paths.
                var usd = MaterialXGraphSerializer.Serialize(graph, material);
                foreach (var input in record.inputs)
                {
                    if (string.IsNullOrEmpty(input.sourceTexture)) continue;
                    usd = usd.Replace($"/{input.sourceTexture}@", $"/{input.texture}@");
                }
                File.WriteAllText(Path.Combine(root, assetPath + ".usda"), usd);
            }
            return "SHADERGRAPH." + record.graph;
'@
if (!$src.Contains($old)) { throw 'Enable graph path placeholders first' }
if (!$src.Contains('MaterialXGraphSerializer.Serialize(graph, material)')) {
    [IO.File]::WriteAllText($file,$src.Replace($old,$new))
}
