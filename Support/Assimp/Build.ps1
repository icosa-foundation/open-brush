param(
    [Parameter(Mandatory = $true)][string]$AssimpSource,
    [ValidateSet('Windows', 'Android')][string]$Platform = 'Windows',
    [string]$AndroidNdk,
    [string]$BuildDirectory
)
$ErrorActionPreference = 'Stop'
$projectRoot = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '../..')).Path
if (-not $BuildDirectory) { $BuildDirectory = Join-Path $PSScriptRoot "build/$Platform" }
$sourceRoot = (Resolve-Path -LiteralPath $AssimpSource).Path
$configure = @('-S', $PSScriptRoot, '-B', $BuildDirectory, "-DASSIMP_SOURCE=$sourceRoot")
if ($Platform -eq 'Windows') {
    $configure += @('-G', 'Visual Studio 17 2022', '-A', 'x64')
    $destination = Join-Path $projectRoot 'Assets/Plugins/Assimp/Windows/x86_64'
    $library = Join-Path $BuildDirectory 'Release/OpenBrushAssimp.dll'
} else {
    if (-not $AndroidNdk) { throw 'Specify AndroidNdk for an Android build.' }
    $configure += @('-G', 'Ninja', "-DCMAKE_TOOLCHAIN_FILE=$AndroidNdk/build/cmake/android.toolchain.cmake",
        '-DANDROID_ABI=arm64-v8a', '-DANDROID_PLATFORM=android-29', '-DCMAKE_BUILD_TYPE=Release',
        '-DASSIMP_WARNINGS_AS_ERRORS=OFF')
    $destination = Join-Path $projectRoot 'Assets/Plugins/Assimp/Android/arm64-v8a'
    $library = Join-Path $BuildDirectory 'libOpenBrushAssimp.so'
}
& cmake @configure
if ($LASTEXITCODE -ne 0) { throw 'Assimp bridge configuration failed.' }
& cmake --build $BuildDirectory --config Release --parallel 2
if ($LASTEXITCODE -ne 0) { throw 'Assimp bridge build failed.' }
New-Item -ItemType Directory -Force -Path $destination | Out-Null
Copy-Item -LiteralPath $library -Destination $destination
if ($Platform -eq 'Android') {
    $strip = Join-Path $AndroidNdk 'toolchains/llvm/prebuilt/windows-x86_64/bin/llvm-strip.exe'
    & $strip --strip-unneeded (Join-Path $destination 'libOpenBrushAssimp.so')
    if ($LASTEXITCODE -ne 0) { throw 'Stripping the Android bridge failed.' }
}
Write-Output "Built FBX bridge: $destination"
