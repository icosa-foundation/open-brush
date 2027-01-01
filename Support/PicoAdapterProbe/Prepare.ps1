# Run against the isolated Mesh63 benchmark only. Never redistribute the output.
param([Parameter(Mandatory)][string]$Project, [Parameter(Mandatory)][string]$Adapter,
      [Parameter(Mandatory)][string]$Ndk, [switch]$VertexColorProbe, [switch]$PackedUVProbe, [switch]$GraphPathProbe, [switch]$FireProbe, [switch]$WireProbe, [switch]$ViewerProbe)
$ErrorActionPreference = 'Stop'
$Project = (Resolve-Path $Project).Path
$Adapter = (Resolve-Path $Adapter).Path
if (!(Test-Path "$Project/Assets/Editor/OBMeshBuild.cs")) { throw 'Expected the isolated OBMeshBuild project' }
if (Get-CimInstance Win32_Process -Filter "name='Unity.exe'" | Where-Object { $_.CommandLine -like "*$Project*" }) {
    throw 'Close the benchmark Editor before preparing the SDK copy'
}
$work = "$Project/AdapterProbe"
$copy = "$work/SpatialAdapter"
if ($Adapter.StartsWith($work, [StringComparison]::OrdinalIgnoreCase)) { throw 'Supply the unmodified SDK' }
New-Item -ItemType Directory -Force $work | Out-Null
function Assert-ProbeHash($Path, $Expected) {
    if ((Get-FileHash -LiteralPath $Path).Hash -ne $Expected) { throw "Unsupported PICO ABI in $Path" }
}
$aar = "$Adapter/Plugins/Android/SpatialAdapterBackend.aar"
tar -xf $aar -C $work jni/arm64-v8a/libspatialadapter_backend.so jni/arm64-v8a/libspatial_pack_loader.so
if ($LASTEXITCODE) { throw 'Backend extraction failed' }
$libs = "$work/jni/arm64-v8a"
Assert-ProbeHash "$libs/libspatialadapter_backend.so" '8E7102C382A60E9C7F30776D5FC77EC7613AD5D28D02FDF91F3D149DCBCFA7C9'
Assert-ProbeHash "$libs/libspatial_pack_loader.so" '0BBDB63859A6583F79D319934D841286F97719048C4C8F8C5F92F048558D8E0B'
$compiler = "$Ndk/toolchains/llvm/prebuilt/windows-x86_64/bin/clang++.exe"
if ($FireProbe) {
    $PackedUVProbe = $true
    $GraphPathProbe = $true
    Copy-Item "$PSScriptRoot/../../Builds/Fire.obmesh" "$Project/Assets/Resources/ProbeFire.bytes"
}
if ($WireProbe) {
    Copy-Item "$PSScriptRoot/../../Builds/Wire.obmesh" "$Project/Assets/Resources/ProbeWire.bytes"
}
if ($ViewerProbe) {
    $WireProbe = $true
    Copy-Item "$PSScriptRoot/../../Builds/Viewer.obmesh" "$Project/Assets/Resources/ProbeViewer.bytes"
}
$defines = @()
if ($VertexColorProbe -or $PackedUVProbe) { $defines += '-DOB_PROBE_COLOR' }
if ($PackedUVProbe -or $WireProbe) { $defines += '-DOB_PROBE_UV' }
& $compiler @defines --target=aarch64-linux-android29 -std=c++17 -shared -O3 -fPIC -fvisibility=hidden -fno-exceptions -fno-rtti -nostdlib++ `
    '-Wl,-z,defs,-z,max-page-size=16384' "$PSScriptRoot/Ribbon.cpp" "-L$libs" -lspatialadapter_backend -lspatial_pack_loader -llog -o "$work/libobribbon.so"
if ($LASTEXITCODE) { throw 'Native probe link failed' }

$cecil = Get-Item "$Project/Library/PackageCache/com.unity.nuget.mono-cecil@*/Mono.Cecil.dll"
Add-Type -Path $cecil.FullName
New-Item -ItemType Directory -Force $copy | Out-Null
Copy-Item "$Adapter/*" $copy -Recurse -Force
$hashes = @{
    Android = '0BE3F7E0A0D1FB3AB2368832988A640F2C0F00AF5E73B2ECB9F336A8517E21DB'
    Standalone = 'CBFCB38943B29CADA2807217C7B9EBB35A8F0A0202B6A6D1B1BE108F7C46D813'
}
foreach ($target in $hashes.Keys) {
    $relative = "Scripts/$target/ByteDance.PICO.SpatialAdapter.Runtime.dll"
    Assert-ProbeHash "$Adapter/$relative" $hashes[$target]
    $module = [Mono.Cecil.ModuleDefinition]::ReadModule("$Adapter/$relative")
    try {
        $queue = $module.GetType('ByteDance.PICO.SpatialAdapter.SpatialAdapterRuntime').Fields |
            Where-Object Name -eq '_backendCallerQueue'
        $caller = $module.GetType('ByteDance.PICO.SpatialAdapter.Util.IFunctionCaller`1')
        if (!$queue.IsPrivate -or !$caller.IsNotPublic) { throw 'Unexpected adapter queue' }
        # Reuse the adapter's exact Queue<T> reference inside its assembly.
        # Player and Editor target different .NET reference assemblies.
        $runtime = $queue.DeclaringType
        $sync = $runtime.Methods | Where-Object Name -eq 'SyncMesh'
        $enqueue = $sync.Body.Instructions.Operand | Where-Object Name -eq 'Enqueue'
        $entry = [Mono.Cecil.MethodDefinition]::new('EnqueueRibbon', [Mono.Cecil.MethodAttributes]::Public, $module.TypeSystem.Void)
        $entry.Parameters.Add([Mono.Cecil.ParameterDefinition]::new($queue.FieldType.GenericArguments[0]))
        $runtime.Methods.Add($entry)
        $il = $entry.Body.GetILProcessor()
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_0)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldfld, $queue)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ldarg_1)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Callvirt, $enqueue)
        $il.Emit([Mono.Cecil.Cil.OpCodes]::Ret)
        $caller.IsPublic = $true
        $module.Write("$copy/$relative")
    } finally { $module.Dispose() }
}
$tool = "$copy/Exporter/Editor/BundleToolExportManager.cs"
[IO.File]::WriteAllText($tool, [IO.File]::ReadAllText($tool).Replace('GetCurrentFileDir());','Path.GetFullPath(GetCurrentFileDir()));'))
if (Select-String -Path "$Project/ProjectSettings/ProjectVersion.txt" -Pattern '6000\.6\.' -Quiet) {
    # Only these editor-only legacy identifier calls are used by the fixture exporter.
    foreach ($path in 'Exporter/SpatialAdapterPrefabExporter.cs','Exporter/SpatialAdapterShaderGraphExporter.cs','Settings/SpatialAdapterRuntimeSettings.cs') {
        $file = "$copy/Exporter/Editor/$path"
        $text = [IO.File]::ReadAllText($file).Replace('GetInstanceID()', 'GetEntityId().GetHashCode()')
        $text = $text.Replace('objectReferenceInstanceIDValue != 0','objectReferenceEntityIdValue != default')
        $text = $text.Replace('objectReferenceInstanceIDValue = 0','objectReferenceEntityIdValue = default')
        [IO.File]::WriteAllText($file, $text)
    }
}
if ($PackedUVProbe) {
    # The 6.3 bundle compiler rejects UsdPrimvarReader in the vertex stage.
    $dir="$Project/AdapterProbe/SpatialAdapter/Exporter/Editor/ShaderGraph"
    $file=(Get-ChildItem $dir -Recurse -Filter ConverterUtil.cs | Where-Object {
        Select-String -LiteralPath $_.FullName -SimpleMatch 'AddUVNode(' -Quiet
    }).FullName
    $src=[IO.File]::ReadAllText($file)
    $old='if (uvIndex == 0)'
    $new='if (uvIndex >= 0 && uvIndex <= 2)'
    if (!$src.Contains($old) -and !$src.Contains($new)) { throw 'Unexpected UV converter version' }
    [IO.File]::WriteAllText($file,$src.Replace($old,$new))
}
if ($GraphPathProbe) {
    # 6.3 Android reads a bundle path after SHADERGRAPH. and ignores V2 material IDs.
    # Only graph defaults are represented. Per-material overrides need separate testing.
    $file="$Project/AdapterProbe/SpatialAdapter/Exporter/Editor/ShaderGraph/SharedShaderGraphExporter.cs"
    $source=[IO.File]::ReadAllText($file)
    $before='return PlaceholderPrefix + record.id;'
    $after='return "SHADERGRAPH." + record.graph;'
    if (!$source.Contains($before) -and !$source.Contains($after)) { throw 'Unexpected shared graph exporter' }
    [IO.File]::WriteAllText($file,$source.Replace($before,$after))
}
if ($FireProbe) {
    & "$PSScriptRoot/PrepareFire.ps1" -Project $Project
}
$assets = "$Project/Assets/Experiments/PicoSpatial"
$source = "$PSScriptRoot/../../Assets/Experiments/PicoSpatial"
Copy-Item "$source/SpatialMeshBenchmark.cs" $assets
Copy-Item "$PSScriptRoot/RawRibbon.cs" $assets
Copy-Item "$PSScriptRoot/PaperGrowth.cs" $assets
Copy-Item "$PSScriptRoot/../../Builds/Paper.obmesh" "$Project/Assets/Resources/ProbePaper.bytes"
Copy-Item "$work/libobribbon.so" "$Project/Assets/Plugins/Android/"
$manifest = "$Project/Packages/manifest.json"
$json = Get-Content $manifest -Raw
$pattern = '("com.bytedance.pico.spatialadapter"\s*:\s*")[^"]+"'
if ($json -notmatch $pattern) { throw 'Missing adapter dependency' }
[IO.File]::WriteAllText($manifest, ($json -replace $pattern, '$1file:../AdapterProbe/SpatialAdapter"'))
$settings = "$Project/ProjectSettings/ProjectSettings.asset"
$text = Get-Content $settings -Raw
if (!$text.Contains('OB_RAW_RIBBON')) {
    $text = $text -replace '(?m)(^    Android: [^\r\n]*PICO_MS_SDK[^\r\n]*)', '$1;OB_RAW_RIBBON'
    if (!$text.Contains('OB_RAW_RIBBON')) { throw 'Missing Android PICO defines' }
    [IO.File]::WriteAllText($settings, $text)
}