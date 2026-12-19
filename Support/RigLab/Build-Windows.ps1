# SPDX-License-Identifier: Apache-2.0
# Run from a clean checkout using PowerShell 7. Unity must be activated.
[CmdletBinding()]
param(
    [string]$Unity = 'C:\Program Files\Unity\Hub\Editor\6000.6.0f1\Editor\Unity.exe',
    [switch]$Development
)

$ErrorActionPreference = 'Stop'
$project = (Resolve-Path -LiteralPath "$PSScriptRoot\..\..").Path
$target = if ($Development) { 'RigLab-Dev' } else { 'RigLab-v0.2.0-alpha' }
$buildDir = Join-Path $project "build\$target"
$logs = Join-Path $project 'Logs'
New-Item -ItemType Directory -Force -Path $logs | Out-Null
$log = Join-Path $logs "$target-build.log"
if (!(Test-Path -LiteralPath $Unity)) { throw "Editor missing at $Unity. Pass -Unity with the correct path." }
if (Test-Path -LiteralPath "$project\Temp\UnityLockfile") { throw 'Close this project in Unity before building.' }
if (Test-Path -LiteralPath $buildDir) { throw "Move the previous output out of $buildDir before rebuilding." }
foreach ($model in 'HairSample.glb', 'Fox.glb', 'Library.bytes', 'BookLabels.bytes') {
    if (!(Test-Path -LiteralPath "$project\Assets\StreamingAssets\RigLab\$model")) { throw "Missing sample $model" }
}

# Keep the Open Brush build method in charge of XR, scene and asset configuration.
$arguments = @(
    '-batchmode', '-quit', '-accept-apiupdate',
    '-projectPath', ('"' + $project + '"'), '-buildTarget', 'Win64',
    '-logFile', ('"' + $log + '"'), '-executeMethod', 'BuildTiltBrush.CommandLine',
    '-btb-target', 'StandaloneWindows64', '-btb-display', 'OpenXR',
    '-btb-stamp', 'riglab-v0.2.0-alpha', '-btb-out', "build/$target/RigLab.exe"
)
if ($Development) { $arguments += @('-btb-bopt', 'Development') }
$editor = Start-Process -FilePath $Unity -ArgumentList $arguments -WorkingDirectory $project -WindowStyle Hidden -PassThru
$editor.WaitForExit()
if ($editor.ExitCode -ne 0) {
    throw "Unity failed with code $($editor.ExitCode). See $log"
}
foreach ($item in 'RigLab.exe','UnityPlayer.dll','NOTICE','RigLab_Data\Managed\Assembly-CSharp.dll',
         'RigLab_Data\StreamingAssets\RigLab\HairSample.glb','RigLab_Data\StreamingAssets\RigLab\Fox.glb',
         'RigLab_Data\StreamingAssets\RigLab\Library.bytes','RigLab_Data\StreamingAssets\RigLab\BookLabels.bytes') {
    if (!(Test-Path -LiteralPath (Join-Path $buildDir $item))) { throw "Missing build output $item. See $log" }
}
foreach ($notice in 'LICENSE','THIRD_PARTY_NOTICES.md','RIGLAB-CHANGES.md','RIGLAB-ASSETS.md') {
    Copy-Item -LiteralPath (Join-Path $project $notice) -Destination $buildDir
}
Copy-Item -LiteralPath "$PSScriptRoot\Desktop.cmd","$PSScriptRoot\PoseDemo.cmd","$PSScriptRoot\START-HERE.md" -Destination $buildDir
& "$PSScriptRoot/Photo/Build-Photo.ps1" -Destination "$buildDir/Support/RigPhoto"
Write-Output "Rig Lab built in $buildDir"
