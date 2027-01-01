param([switch]$Raw, [switch]$Pair, [switch]$StopOnSuccess, [ValidateRange(0,2)][int]$Trial = 0, [int]$Hz = 0)
$ErrorActionPreference = 'Stop'
$pkg = 'com.openbrush.unitymeshbench'
if ($Pair) {
    foreach ($rawFirst in @($Raw.IsPresent, !$Raw.IsPresent)) {
        & $PSCommandPath -Trial $Trial -Hz $Hz -Raw:$rawFirst -StopOnSuccess
    }
    return
}
if (adb shell pidof $pkg) { throw 'Stop the previous benchmark before starting another trial' }
$mode = if ($Raw) { 'RAW' } else { 'UNITY' }
$stamp = Get-Date -Format yyyyMMdd-HHmmss
$folder = "$PSScriptRoot/../../Builds/PicoAdapterTrials"
New-Item -ItemType Directory -Force $folder | Out-Null
$log = "$folder/$mode-$stamp.log"
adb shell input keyevent KEYCODE_WAKEUP
adb shell am start -n "$pkg/com.unity3d.player.SpatialAdapterPlayerActivity" --ez ob_raw ($Raw.IsPresent.ToString().ToLowerInvariant()) --ei ob_trial $Trial --ei ob_hz $Hz | Out-Null
Start-Sleep -Milliseconds 750
$processId = adb shell pidof $pkg
if (!$processId -or $processId -notmatch '^\d+$') { throw 'Failed to launch the probe' }
$deadline = (Get-Date).AddSeconds(50)
do {
    Start-Sleep -Milliseconds 800
    $lines = adb logcat -d --pid=$processId -v threadtime Unity:I OBAdapter:I AndroidRuntime:E libc:F '*:S'
    if ($lines -match 'OBMeshBench\] (DONE|FAILED)|OBAdapter\] FAILED|Fatal signal|FATAL EXCEPTION') {break}
    if ((adb shell pidof $pkg) -ne $processId) {break}
    if (adb shell dumpsys power | Select-String 'mWakefulness=Asleep') {adb shell input keyevent KEYCODE_WAKEUP}
} while ((Get-Date) -lt $deadline)
$lines | Set-Content $log
Write-Output "$log pid=$processId"
$lines | Select-String 'OBMeshBench\] (END|DONE|FAILED|RAW|BEGIN)|OBAdapter|Fatal signal|Exception:' | Select-Object -Last 7 | ForEach-Object {$_.Line.Substring(0,[Math]::Min(175,$_.Line.Length))}
if ($lines -match 'OBMeshBench\] FAILED|OBAdapter\] FAILED|Fatal signal|FATAL EXCEPTION') { throw 'Benchmark failure' }
if (!($lines -match 'OBMeshBench\] DONE')) { throw 'Incomplete benchmark' }
if ($Raw -and !($lines -match 'OBAdapter: Verified attached buffer uid=\d+ vertices=9984 indices=29640')) {
    throw 'No native attachment verification'
}
if ($Raw -and !($lines -match 'RAW completed=49\b')) { throw 'Missing callbacks' }
$frames = @($lines | ForEach-Object {
    if ($_ -match "OBMeshBench\] FRAME,$Trial,$mode,(\d+),(\d+),(-?\d+),(\d+)") {
        [PSCustomObject]@{ Frame=[int]$Matches[1]; SubmitUs=[long]$Matches[2]/1e3; IntervalMs=[long]$Matches[4]/1e6 }
    }
})
if ($frames.Count -ne 36) {throw "Expected 36 frames, got $($frames.Count)"}
for ($i=0; $i -lt 36; $i++) {if ($frames[$i].Frame -ne $i) {throw 'Frame sequence mismatch'}}
$times = $frames.IntervalMs | Sort-Object
"Interval median=$(($times[17]+$times[18])/2) ms p95=$($times[34]) ms"

if ($StopOnSuccess -and (adb shell pidof $pkg) -eq $processId) {
    adb shell am force-stop $pkg
}