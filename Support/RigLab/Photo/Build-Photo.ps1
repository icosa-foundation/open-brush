# SPDX-License-Identifier: Apache-2.0
# Download only at build time. The shipped worker uses local model files.
param(
    [Parameter(Mandatory)][string]$Destination,
    [string]$Cache=(Join-Path $PSScriptRoot '../../../build/RigPhotoCache')
)
$ErrorActionPreference='Stop'
$out=(New-Item -ItemType Directory -Path $Destination -Force).FullName
$cacheDir=(New-Item -ItemType Directory -Path $Cache -Force).FullName
function Confirm-PhotoAsset([string]$name,[string]$sha,[string]$url) {
    $path=Join-Path $cacheDir $name
    if(!(Test-Path -LiteralPath $path)){
        if(!$url){
            $release=Invoke-RestMethod 'https://pypi.org/pypi/mediapipe/0.10.30/json'
            $url=($release.urls|Where-Object filename -eq 'mediapipe-0.10.30-py3-none-win_amd64.whl').url
        }
        Invoke-WebRequest -Uri $url -OutFile $path
    }
    if((Get-FileHash -LiteralPath $path).Hash -ne $sha){throw "Invalid SHA256 for $name"}
    return $path
}
$prefix='https://storage.googleapis.com/mediapipe-models'
$pose=Confirm-PhotoAsset 'pose_landmarker_full.task' '5134A3AAD27A58B93DA0088D431F366DA362B44E3CCFBE3462B3827A839011B1' "$prefix/pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task"
$hand=Confirm-PhotoAsset 'hand_landmarker.task' 'FBC2A30080C3C557093B5DDFC334698132EB341044CCEE322CCF8BCF3607CDE1' "$prefix/hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task"
$wheel=Confirm-PhotoAsset '0.10.30.whl' '1B6B67D32B6C15DE7080DEBB58E33FB4B431643EC5A5C06C7D4DE9D86BB18D02' ''
Copy-Item -LiteralPath $pose,$hand -Destination $out -Force
$zip=[IO.Compression.ZipFile]::OpenRead($wheel)
try{
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('mediapipe/tasks/c/libmediapipe.dll'),"$out/libmediapipe.dll",$true)
    [IO.Compression.ZipFileExtensions]::ExtractToFile($zip.GetEntry('mediapipe-0.10.30.dist-info/licenses/LICENSE'),"$out/MediaPipe-LICENSE.txt",$true)
}finally{$zip.Dispose()}
& "$env:windir/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /optimize+ /target:exe /platform:x64 /r:System.Drawing.dll /r:System.Web.Extensions.dll "/out:$out\RigPhotoReader.exe" "$PSScriptRoot\RigPhotoReader.cs"
if($LASTEXITCODE -ne 0){throw 'Could not compile RigPhotoReader'}
