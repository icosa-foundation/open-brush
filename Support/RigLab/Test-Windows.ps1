# SPDX-License-Identifier: Apache-2.0
# Run from PowerShell 7 with a visible desktop.
[CmdletBinding()]
param([string]$Player = "$PSScriptRoot\..\..\build\RigLab-Dev\RigLab.exe")
$ErrorActionPreference = 'Stop'
$exe = (Resolve-Path -LiteralPath $Player).Path
$logRoot = Join-Path ([IO.Path]::GetTempPath()) ('RigLab-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $logRoot | Out-Null
Write-Output "Checks and screenshots in $logRoot"
$cases = @(
    @('vr', '--rig-vr-test', '--rig-en', 'Native VR checks complete'),
    @('desktop', '--rig-test', '--rig-en', 'test complete'),
    @('chinese', '--rig-test', '--rig-zh', 'test complete'),
    @('book', '--rig-book-test', '--rig-zh', 'pose library complete'),
    @('reload', '--rig-reload-test', '--rig-en', 'frame reload complete'),
    @('save', '--rig-save-test', '--rig-zh', '--rig-save-test complete'),
    @('read', '--rig-read-test', '--rig-en', '--rig-read-test complete'),
    @('repeat', '--rig-repeat-test', '--rig-zh', '--rig-repeat-test complete'),
    @('legacy', '--rig-legacy-test', '--rig-en', '--rig-legacy-test complete')
)
foreach ($case in $cases) {
    $name, $flag, $locale, $done = $case
    $log = Join-Path $logRoot $name
    $arguments = "$flag $locale -screen-fullscreen 0 -screen-width 1440 -screen-height 900 -logFile " +
        ('"' + $log + '"')
    $p = Start-Process -FilePath $exe -WorkingDirectory $logRoot -ArgumentList $arguments -PassThru
    if (!$p.WaitForExit(180000)) {
        $null = $p.CloseMainWindow()
        throw "Timed out in $name. Check the development build and log at $log"
    }
    $lines = Get-Content -LiteralPath $log
    $count = @($lines -match '\[RigLab\] PASS ').Count
    if ($p.ExitCode -ne 0 -or !$count -or ($lines -match '\[RigLab\] FAIL |Exception:') -or
        !($lines -match [Regex]::Escape("[RigLab] $done"))) { throw "Check failed in $name. See $log" }
    Write-Output "$name passed $count assertions"
}

function Read-JointReport([string]$file) {
    Get-Content -Raw -LiteralPath (Join-Path $logRoot $file) | ConvertFrom-Json
}
$before = @(Read-JointReport 'rigBefore.json')
$after = @(Read-JointReport 'rigAfter.json')
$again = @(Read-JointReport 'rigRepeat.json')
if ($before.Count -ne 238 -or $after.Count -ne $before.Count -or $again.Count -ne $before.Count) {
    throw 'Unexpected demo joint count'
}
function Test-SameJoint($a, $b) {
    if ($a.name -ne $b.name) { return $false }
    for ($axis = 0; $axis -lt 3; $axis++) {
        if ([Math]::Abs($a.v[$axis] - $b.v[$axis]) -gt 1e-5) { return $false }
    }
    # Unit quaternions q and -q encode the same orientation.
    $direct = 0.0
    $opposite = 0.0
    for ($axis = 3; $axis -lt 7; $axis++) {
        $direct += [Math]::Pow($a.v[$axis] - $b.v[$axis], 2)
        $opposite += [Math]::Pow($a.v[$axis] + $b.v[$axis], 2)
    }
    return [Math]::Min($direct, $opposite) -lt 1e-8
}
$changed = 0
for ($i = 0; $i -lt $before.Count; $i++) {
    if (!(Test-SameJoint $before[$i] $after[$i])) { throw "Joint $i changed on load" }
    if (!(Test-SameJoint $after[$i] $again[$i])) {
        if ($i -lt 119) { throw "Editing the second avatar also changed joint $i on the first" }
        $changed++
    }
}
if (!$changed) { throw 'Second pose edit was lost' }
Write-Output "Matched all 238 avatar joints. Editing the right avatar moved $changed joints on that avatar alone."
