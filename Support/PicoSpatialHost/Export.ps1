# After running TiltBrush.PicoStrokeCapture.Run with OB_SPATIAL_BRUSH=Paper,
# export an isolated Android library without changing the Open Brush project.
param([string]$Editor)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path "$PSScriptRoot/../..").Path
$project = "$root/Builds/UnityHostProbe"
$settings = "$root/ProjectSettings/ProjectVersion.txt"
if (!$Editor) {
    $version = (Get-Content $settings -First 1).Split(' ')[1]
    $Editor = "$env:ProgramFiles/Unity/Hub/Editor/$version/Editor/Unity.exe"
}
$android = "$(Split-Path $Editor)/Data/PlaybackEngines/AndroidPlayer"
if (Get-CimInstance Win32_Process -Filter "Name='Unity.exe'" |
    Where-Object { $_.CommandLine -like '*UnityHostProbe*' }) { throw 'UnityHostProbe in use' }
foreach ($folder in 'Logs','Packages','ProjectSettings','Assets/Resources','Assets/Editor') {
    New-Item -ItemType Directory -Force "$project/$folder" | Out-Null
}
Copy-Item "$root/Builds/Paper.obmesh" "$project/Assets/Resources/Paper.bytes"
Copy-Item "$PSScriptRoot/SpatialHostProbe.cs" "$project/Assets/"
Copy-Item "$PSScriptRoot/BuildSpatialHost.cs" "$project/Assets/Editor/"
Copy-Item $settings "$project/ProjectSettings/"
Set-Content "$project/Packages/manifest.json" '{"dependencies":{"com.unity.modules.androidjni":"1.0.0"}}' -Encoding ascii
$log = "$project/Logs/HostExport.log"
$process = Start-Process $Editor -WindowStyle Hidden -Wait -PassThru -ArgumentList @(
    '-batchmode','-nographics','-quit','-projectPath',"`"$project`"","-buildTarget","Android",
    '-executeMethod','BuildSpatialHost.Export','-logFile',"`"$log`"")
if ($process.ExitCode) { throw "Unity export failed. See $log" }
$launcher = Get-Item "$android/Tools/gradle/lib/gradle-launcher-*.jar"
& "$android/OpenJDK/bin/java.exe" -classpath $launcher.FullName org.gradle.launcher.GradleMain -p "$project/AndroidHost" :unityLibrary:assembleRelease
if ($LASTEXITCODE) { throw 'Unity Android library build failed' }
Write-Output "Pass -PunityHost=$project to the mesh benchmark build."