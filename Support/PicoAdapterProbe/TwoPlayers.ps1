# Windows only. Build from a completed isolated Viewer build. No install or project edits.
param(
    [Parameter(Mandatory)][string]$Project,
    [Parameter(Mandatory)][string]$AndroidPlayer
)
$ErrorActionPreference = 'Stop'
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
$dest = Join-Path $Project "TwoPlayers-$([guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $dest | Out-Null
Write-Output "Diagnostic Gradle project $dest"
robocopy $gradle $dest /E /XJ /XD build .gradle /R:1 /W:1 /NFL /NDL /NJH /NJS | Out-Null
if ($LASTEXITCODE -ge 8) { throw 'Could not copy the viewer Gradle project' }

# A distinct diagnostic package leaves the original viewer installed as a control.
$launcher = "$dest/launcher/build.gradle"
$source = [IO.File]::ReadAllText($launcher)
$original = 'applicationId "com.openbrush.unitymeshbench"'
if (!$source.Contains($original)) { throw 'Unexpected viewer application ID' }
[IO.File]::WriteAllText($launcher, $source.Replace($original, 'applicationId "com.openbrush.spatialtwotest"'))

$main = "$dest/unityLibrary/src/main"
$manifest = "$main/AndroidManifest.xml"
[xml]$doc = Get-Content -Raw $manifest
$ns = 'http://schemas.android.com/apk/res/android'
$first = $doc.manifest.application.activity[0]
if ($first.name -ne 'com.unity3d.player.SpatialAdapterPlayerActivity' -or $first.launchMode -ne 'singleTask') {
    throw 'Unexpected spatial activity'
}
# Each entry retains Unity singleTask and gets its own task, process and PICO window ID.
$second = $first.CloneNode($true)
$null = $second.SetAttribute('name', $ns, 'com.unity3d.player.SecondViewerActivity')
$null = $second.SetAttribute('process', $ns, ':second')
$null = $second.SetAttribute('taskAffinity', $ns, 'com.openbrush.spatialtwotest.second')
$null = $second.SetAttribute('label', $ns, 'OB Viewer B')
$null = $first.SetAttribute('label', $ns, 'OB Viewer A')
$window = @($second.'meta-data' | Where-Object name -eq 'pico.spatial.windowcontainer.id')
if ($window.Count -ne 1 -or $window[0].value -ne '0') { throw 'Unexpected PICO window ID' }
$null = $window[0].SetAttribute('value', $ns, '1')
$null = $doc.manifest.application.AppendChild($second)
$doc.Save($manifest)
[IO.File]::WriteAllText("$main/java/com/unity3d/player/SecondViewerActivity.java", @'
package com.unity3d.player;

public class SecondViewerActivity extends SpatialAdapterPlayerActivity {
    @Override protected void onCreate(android.os.Bundle state) {
        android.util.Log.i("OBTwoPlayers", "Starting second Unity player");
        super.onCreate(state);
    }
}
'@)

$env:JAVA_HOME = "$AndroidPlayer/OpenJDK"
$env:ANDROID_HOME = "$AndroidPlayer/SDK"
$env:ANDROID_SDK_ROOT = $env:ANDROID_HOME
$env:ANDROID_NDK_ROOT = "$AndroidPlayer/NDK"
$jar = Get-ChildItem "$AndroidPlayer/Tools/gradle/lib" -Filter 'gradle-launcher-*.jar' | Select-Object -First 1
if (!$jar) { throw 'Missing Unity Gradle launcher' }
& "$env:JAVA_HOME/bin/java.exe" -classpath $jar.FullName org.gradle.launcher.GradleMain -p $dest --offline '-Dorg.gradle.jvmargs=-Xmx4096m' :launcher:assembleRelease *> "$dest/diagnostic.log"
if ($LASTEXITCODE) { throw "Build failed. See $dest/diagnostic.log" }
Get-Item "$dest/launcher/build/outputs/apk/release/launcher-release.apk" | Select-Object -ExpandProperty FullName
