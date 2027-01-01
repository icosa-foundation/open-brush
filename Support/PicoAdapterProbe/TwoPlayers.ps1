# Windows only. Build from a completed isolated Viewer build. No install or project edits.
param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$AndroidPlayer,
    [switch]$SharedPlayer,
    [switch]$Sketchbook
)
$ErrorActionPreference = 'Stop'
if ($Sketchbook) { $SharedPlayer = $true }
$Project = (Resolve-Path $Project).Path
$AndroidPlayer = (Resolve-Path $AndroidPlayer).Path
$gradle = "$Project/Library/Bee/Android/Prj/IL2CPP/Gradle"
if (!(Test-Path "$Project/Assets/Editor/OBMeshBuild.cs") -or
    !(Test-Path "$gradle/unityLibrary/src/main/assets/SpatialAdapterExport/SpatialAssetBundle.bundle")) {
    throw 'Build the isolated spatial viewer first'
}
if (Get-CimInstance Win32_Process -Filter "name='Unity.exe'" | Where-Object { $_.CommandLine -like "*$Project*" }) {
    throw 'Close the isolated probe Editor first'
}
$variant = if ($Sketchbook) { 'Sketchbook' } elseif ($SharedPlayer) { 'TwoVolumes' } else { 'TwoPlayers' }
$dest = Join-Path $Project "$variant-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $dest | Out-Null
Write-Output "Diagnostic Gradle project $dest"
robocopy $gradle $dest /E /XJ /XD build .gradle /R:1 /W:1 /NFL /NDL /NJH /NJS | Out-Null
if ($LASTEXITCODE -ge 8) { throw 'Could not copy the viewer Gradle project' }

# A distinct diagnostic package leaves the original viewer installed as a control.
$launcher = "$dest/launcher/build.gradle"
$source = [IO.File]::ReadAllText($launcher)
$original = 'applicationId "com.openbrush.unitymeshbench"'
if (!$source.Contains($original)) { throw 'Unexpected viewer application ID' }
$package = if ($SharedPlayer) { 'com.openbrush.spatialvolumes' } else { 'com.openbrush.spatialtwotest' }
[IO.File]::WriteAllText($launcher, $source.Replace($original, ('applicationId "{0}"' -f $package)))

$main = "$dest/unityLibrary/src/main"
$manifest = "$main/AndroidManifest.xml"
[xml]$doc = Get-Content -Raw $manifest
$ns = 'http://schemas.android.com/apk/res/android'
$first = $doc.manifest.application.activity[0]
if ($first.name -ne 'com.unity3d.player.SpatialAdapterPlayerActivity' -or $first.launchMode -ne 'singleTask') {
    throw 'Unexpected spatial activity'
}
# Both variants use separate Android tasks and PICO window IDs.
$entry = if ($SharedPlayer) { 'SecondVolumeActivity' } else { 'SecondViewerActivity' }
$label = if ($SharedPlayer) { 'OB Volume' } else { 'OB Viewer' }
$second = $first.CloneNode($true)
$null = $second.SetAttribute('name', $ns, "com.unity3d.player.$entry")
if (!$SharedPlayer) { $null = $second.SetAttribute('process', $ns, ':second') }
$null = $second.SetAttribute('taskAffinity', $ns, "$package.second")
$null = $second.SetAttribute('label', $ns, "$label B")
$null = $first.SetAttribute('label', $ns, "$label A")
$window = @($second.'meta-data' | Where-Object name -eq 'pico.spatial.windowcontainer.id')
if ($window.Count -ne 1 -or $window[0].value -ne '0') { throw 'Unexpected PICO window ID' }
$null = $window[0].SetAttribute('value', $ns, '1')
$null = $doc.manifest.application.AppendChild($second)
if ($Sketchbook) {
    $null = $first.SetAttribute('label', $ns, 'Open Brush Sketchbook')
    $null = $second.SetAttribute('label', $ns, 'Wire')
    $null = $second.SetAttribute('exported', $ns, 'false')
    foreach ($filter in @($second.SelectNodes('intent-filter'))) { $null = $second.RemoveChild($filter) }
    $settings = @{
        'style' = '1'
        'defaultsize' = '560x640'
        'minsize' = '420x480'
        'maxsize' = '1120x1280'
        'materialbackground' = '1'
    }
    foreach ($item in $first.'meta-data') {
        $key = $item.name -replace '^pico\.spatial\.windowcontainer\.', ''
        if ($settings.ContainsKey($key)) { $null = $item.SetAttribute('value', $ns, $settings[$key]) }
    }
    $res = "$main/res"
    New-Item -ItemType Directory -Force "$res/layout","$res/drawable-nodpi" | Out-Null
    Copy-Item "$PSScriptRoot/Sketchbook/SpatialAdapterPlayerActivity.java" "$main/java/com/unity3d/player/"
    Copy-Item "$PSScriptRoot/Sketchbook/ob_sketchbook.xml" "$res/layout/"
    # .tilt has a custom header before the ZIP payload.
    python -c "import pathlib,sys,zipfile; pathlib.Path(sys.argv[2]).write_bytes(zipfile.ZipFile(sys.argv[1]).read('thumbnail.png'))" `
        "$PSScriptRoot/../Sketches/PerfTest/Wire.tilt" "$res/drawable-nodpi/ob_wire.png"
    if ($LASTEXITCODE) { throw 'Failed to extract the sketch thumbnail' }
}
$doc.Save($manifest)
if ($SharedPlayer) {
    Copy-Item "$PSScriptRoot/SecondVolumeActivity.java" "$main/java/com/unity3d/player/"
    $libs = "$Project/AdapterProbe/jni/arm64-v8a"
    $output = "$main/jniLibs/arm64-v8a/libobribbon.so"
    $compiler = "$AndroidPlayer/NDK/toolchains/llvm/prebuilt/windows-x86_64/bin/clang++.exe"
    $flags = @()
    if ($Sketchbook) { $flags += '-DOB_SKETCHBOOK' }
    & $compiler @flags --target=aarch64-linux-android29 -DOB_PROBE_UV -DOB_TWO_VOLUMES -std=c++17 `
        -shared -O3 -fPIC -fvisibility=hidden -fno-exceptions -fno-rtti -nostdlib++ `
        '-Wl,-z,defs,-z,max-page-size=16384' "$PSScriptRoot/Ribbon.cpp" "-L$libs" `
        -lspatialadapter_backend -lspatial_pack_loader -llog -o $output
    if ($LASTEXITCODE) { throw 'Failed to compile the two-volume diagnostic' }
} else {
    [IO.File]::WriteAllText("$main/java/com/unity3d/player/SecondViewerActivity.java", @'
package com.unity3d.player;

public class SecondViewerActivity extends SpatialAdapterPlayerActivity {
    @Override protected void onCreate(android.os.Bundle state) {
        android.util.Log.i("OBTwoPlayers", "Starting second Unity player");
        super.onCreate(state);
    }
}
'@)
}

$env:JAVA_HOME = "$AndroidPlayer/OpenJDK"
$env:ANDROID_HOME = "$AndroidPlayer/SDK"
$env:ANDROID_SDK_ROOT = $env:ANDROID_HOME
$env:ANDROID_NDK_ROOT = "$AndroidPlayer/NDK"
$jar = Get-ChildItem "$AndroidPlayer/Tools/gradle/lib" -Filter 'gradle-launcher-*.jar' | Select-Object -First 1
if (!$jar) { throw 'Missing Unity Gradle launcher' }
& "$env:JAVA_HOME/bin/java.exe" -classpath $jar.FullName org.gradle.launcher.GradleMain -p $dest --offline '-Dorg.gradle.jvmargs=-Xmx4096m' :launcher:assembleRelease *> "$dest/diagnostic.log"
if ($LASTEXITCODE) { throw "Build failed. See $dest/diagnostic.log" }
Get-Item "$dest/launcher/build/outputs/apk/release/launcher-release.apk" | Select-Object -ExpandProperty FullName
