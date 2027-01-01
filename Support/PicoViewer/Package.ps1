# Package a completed OPEN_BRUSH_VIEWER + OPEN_BRUSH_PICO_SPATIAL handheld build.
# Only the SDK and the empty two-node template come from the adapter test project.
param([Parameter(Mandatory)][string]$TemplateProject,
      [Parameter(Mandatory)][string]$AndroidPlayer,
      [switch]$ReusePlayer)
$ErrorActionPreference = 'Stop'
$src = $PSScriptRoot
$project = (Resolve-Path "$src/../..").Path
$dest = "$project/Builds/PicoViewerGradle"
$gradle = 'Library/Bee/Android/Prj/IL2CPP/Gradle'
$template = "$TemplateProject/$gradle/unityLibrary"
$aar = "$template/libs/SpatialAdapterBackend.aar"
if ((Get-FileHash $aar).Hash -ne '334C425683E95A22E7DCE3C8FF1DAC29F7B7680311C913042E53182873597CB9') {
    throw 'This local patch requires the 6.3 SpatialAdapterBackend'
}
$assets = "$template/src/main/assets/SpatialAdapterExport"
$scene = @(Get-ChildItem "$assets/Assets/Scenes" -Filter '*.unity.glb')
if ($scene.Count -ne 1 -or !(Test-Path "$assets/Assets/Scenes/Viewer.mat.glb")) {
    throw 'Expected a single adapter scene prepared with Viewer material'
}
$bytes = [IO.File]::ReadAllBytes($scene[0].FullName)
$nodes = ([Text.Encoding]::UTF8.GetString($bytes, 20, [BitConverter]::ToInt32($bytes, 12)) | ConvertFrom-Json).nodes
if ($nodes.Count -ne 2 -or $nodes[1].name -ne 'Ribbon target' -or $nodes[1].mesh -ne 0) {
    throw 'Unexpected scene layout for model UID 1'
}
$player = "$project/$gradle"
$id = 'foundation.icosa.openbrushviewer.picospatial'
if (!(Select-String -LiteralPath "$player/launcher/build.gradle" -SimpleMatch "applicationId `"$id`"")) {
    throw 'Expected the Open Brush handheld viewer with picoSpatial suffix'
}
if (!(Select-String -LiteralPath "$player/unityLibrary/src/main/AndroidManifest.xml" -SimpleMatch 'com.unity3d.player.UnityPlayerGameActivity')) {
    throw 'Expected Unity GameActivity'
}
if (!$ReusePlayer) {
    if (Test-Path $dest) { throw 'Archive the previous PicoViewerGradle directory first or use -ReusePlayer' }
    robocopy $player $dest /E /XJ /XD build .gradle /R:1 /W:1 /NFL /NDL /NJH /NJS | Out-Null
    if ($LASTEXITCODE -ge 8) { throw 'Could not copy the player' }
}
$main = "$dest/unityLibrary/src/main"
Copy-Item $aar "$dest/unityLibrary/libs/"
$build = "$dest/unityLibrary/build.gradle"
$text = [IO.File]::ReadAllText("$player/unityLibrary/build.gradle")
$text = $text.Replace('${unityProjectPath}/.utmp', '${unityProjectPath}/Builds/PicoViewerGradle/.utmp')
$needle = "implementation fileTree(dir: 'libs', include: ['*.jar'])"
if (!$text.Contains($needle)) { throw 'Missing dependencies section' }
[IO.File]::WriteAllText($build, $text.Replace($needle, "$needle`n    implementation(name: 'SpatialAdapterBackend', ext:'aar')"))
$scenes = "$main/assets/SpatialAdapterExport/Assets/Scenes"
New-Item -ItemType Directory -Force $scenes | Out-Null
# The SDK resolves the original scene path inside the compiled bundle.
$name = $scene[0].Name
if ($name -notmatch '^[a-zA-Z0-9_ -]+\.unity\.glb$') { throw 'Unsupported template name' }
Copy-Item $scene[0].FullName $scenes
[IO.File]::WriteAllText("$dest/ViewerScene.h", ('#define OB_VIEWER_SCENE "asset://SpatialAdapterExport/Assets/Scenes/{0}"' -f $name))
Copy-Item "$assets/Assets/Scenes/Viewer.mat.glb" $scenes
Copy-Item "$assets/SpatialAssetBundle.bundle" "$main/assets/SpatialAdapterExport"
Copy-Item "$src/SpatialAdapterPlayerActivity.java","$src/../PicoAdapterProbe/SecondVolumeActivity.java" "$main/java/com/unity3d/player/"
[xml]$doc = Get-Content "$player/unityLibrary/src/main/AndroidManifest.xml" -Raw
$ns = 'http://schemas.android.com/apk/res/android'
$app = $doc.manifest.application
$hostActivity = $app.activity | Where-Object name -eq 'com.unity3d.player.UnityPlayerGameActivity'
$null = $hostActivity.SetAttribute('name', $ns, 'com.unity3d.player.SpatialAdapterPlayerActivity')
function Add-ViewerMetadata($node, $key, $value) {
    $item = $doc.CreateElement('meta-data')
    $null = $item.SetAttribute('name', $ns, $key)
    $null = $item.SetAttribute('value', $ns, $value)
    $null = $node.AppendChild($item)
}
Add-ViewerMetadata $app 'pxr.sdk.generation' '4'
Add-ViewerMetadata $app 'pvr.sdk.version' 'Unity_Spatial_6.3.2'
$volume = $doc.CreateElement('activity')
$attrs = @{
    name='com.unity3d.player.SecondVolumeActivity'; exported='false'; taskAffinity="$id.sketch"
    theme='@style/Theme.Transparent'; launchMode='singleTask'; label='Open Brush Sketch'
    configChanges=$hostActivity.configChanges
}
foreach ($key in $attrs.Keys) { $null = $volume.SetAttribute($key, $ns, $attrs[$key]) }
$null = $app.AppendChild($volume)
foreach ($window in @($hostActivity, $volume)) {
    $isVolume = $window -eq $volume
    Add-ViewerMetadata $window 'pxr.spatial.MetaDataStart' '0'
    $settings = if ($isVolume) {
        [ordered]@{id='1';style='2';defaultsize='1000x1000x1000';minsize='250x250x250';maxsize='2500x2500x2500'}
    } else {
        [ordered]@{id='0';style='1';defaultsize='1080x720';minsize='540x360';maxsize='2160x1440'}
    }
    $settings.resizerestriction = '1'
    foreach ($key in $settings.Keys) {
        Add-ViewerMetadata $window "pico.spatial.windowcontainer.$key" $settings[$key]
    }
    Add-ViewerMetadata $window 'pxr.spatial.MetaDataEnd' '0'
    Add-ViewerMetadata $window 'pico.spatial.windowcontainer.worldscaletype' '2'
    Add-ViewerMetadata $window 'pico.spatial.windowcontainer.materialbackground' ([int](!$isVolume))
    if ($isVolume) {
        # Show the system base panel during interaction. Keep proportional resizing.
        Add-ViewerMetadata $window 'pico.spatial.windowcontainer.volumebasepanel' '0'
    }
}
$doc.Save("$main/AndroidManifest.xml")
$xr = 'unityLibrary/xrmanifest.androidlib/AndroidManifest.xml'
[IO.File]::WriteAllText("$dest/$xr", [IO.File]::ReadAllText("$player/$xr").Replace(
    'com.unity3d.player.UnityPlayerGameActivity', 'com.unity3d.player.SpatialAdapterPlayerActivity'))
$libs = "$TemplateProject/AdapterProbe/jni/arm64-v8a"
$output = "$main/jniLibs/arm64-v8a/libobribbon.so"
$compiler="$AndroidPlayer/NDK/toolchains/llvm/prebuilt/windows-x86_64/bin/clang++.exe"
& $compiler "-I$dest" --target=aarch64-linux-android29 -std=c++17 -shared -O3 -fPIC -fvisibility=hidden -fno-exceptions -fno-rtti -nostdlib++ '-Wl,-z,defs,-z,max-page-size=16384' "$src/Viewer.cpp" "-L$libs" -lspatialadapter_backend -lspatial_pack_loader -llog -o "$output"
if ($LASTEXITCODE) { throw 'Viewer native build failed' }
$env:JAVA_HOME = "$AndroidPlayer/OpenJDK"
$env:ANDROID_HOME = "$AndroidPlayer/SDK"
$env:ANDROID_SDK_ROOT = $env:ANDROID_HOME
$env:ANDROID_NDK_ROOT = "$AndroidPlayer/NDK"
$jar = Get-ChildItem "$AndroidPlayer/Tools/gradle/lib" -Filter 'gradle-launcher-*.jar' | Select-Object -First 1
& "$env:JAVA_HOME/bin/java.exe" -classpath $jar.FullName org.gradle.launcher.GradleMain -p $dest --offline '-Dorg.gradle.jvmargs=-Xmx4096m' :launcher:assembleRelease *> "$dest/viewer.log"
if ($LASTEXITCODE) { throw "Build failed. See $dest/viewer.log" }
Get-Item "$dest/launcher/build/outputs/apk/release/launcher-release.apk" | Select-Object -ExpandProperty FullName
