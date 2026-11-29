Assimp FBX runtime bridge

Build from the maintained Assimp checkout at the revision recorded in
Assets/Plugins/Assimp/BuildInfo.txt. The bridge statically links FBX-only Assimp
and bundled zlib into one native plugin. No Assimp managed binding package is
required. Bridge.h is the versioned C ABI; AssimpNative.cs owns scene handles.

Windows x64 (Visual Studio 2022 C++ tools and CMake):
  pwsh Support/Assimp/Build.ps1 -AssimpSource <checkout> -Platform Windows

Android ARM64 (CMake, Ninja and Android NDK):
  pwsh Support/Assimp/Build.ps1 -AssimpSource <checkout> -Platform Android -AndroidNdk <ndk>

Build.ps1 copies the plugin into Assets/Plugins/Assimp. Android uses API 29 and
is stripped after linking. The plugin .meta files restrict Unity imports to
Windows x64 and Android ARM64 respectively. Rebuild both after native changes;
when changing the C ABI, increment both ob_fbx_abi and the managed ABI check.
Update BuildInfo.txt with the dependency revision used for the packaged files.
The Assimp fixes are maintained in its separate repository, not package cache.

The Editor-only AssimpFbxDiagnostics.BatchSmoke entry point accepts
-obFbxInput <file> -obFbxOutput <file> and imports/exports temporary objects
without saving a scene. A successful check writes <output>.report.json.
It covers the adapter, not the full application UI or rendered brush parity.

Current scope is static triangle geometry/material interchange. FBX 7.x import
and binary/ASCII 7.5 export use the same engine. Static ASCII 6.1 imports use a
native normalization module; Open Brush explicitly disables animation import.
Legacy binary, legacy animation, skinning and blend shapes are not covered by
that module. Four 2D UV sets are packed into Open Brush's two channels. Primary
vertex RGBA uses the existing Color32 path, with expected quantization. Imported
materials display with UnityGLTF/PBRGraph; original brush shader visual
parity, full PBR extensions and additional vertex-colour sets are not promised.

Only Windows x64 Editor/managed interop has run locally. The Android ARM64
plugin compiles and has 16 KiB ELF load alignment, but needs IL2CPP/device
validation. macOS, Linux and iOS native packaging remain to be implemented and
validated. An unavailable native plugin preserves the existing SDK path where
compiled. Explicit FBX version overrides also retain the SDK path.

Material bridge ABI 3 exposes base colour, normal, emission, metallic, roughness,
occlusion, opacity, specular and shininess maps, including UV source/transform,
wrap mode and blending metadata. Separate metallic/roughness maps are packed
into G/B for the glTF shader; compatible opacity maps multiply base alpha.
Legacy shininess converts to roughness when no PBR roughness is supplied.
Original map references and settings are retained in the export description.
The FBX writer consumes legacy diffuse/normal/emission/specular/opacity/gloss
keys; its existing coverage limits PBR-only texture and material metadata export.
Display uses UV0 for FBX's packed brush layout. Texture rotation, texture-stack
blending, inversion/decal flags and legacy specular/gloss maps are retained but
not rendered; affected materials produce import warnings. Separate maps that
need packing must share their UV transforms and wrap modes.

Focused native material checks (optional, no Unity required):
  cmake -S Support/Assimp -B <build> -DASSIMP_SOURCE=<checkout> -DOB_ASSIMP_TESTS=ON
  cmake --build <build> --config Release
  ctest --test-dir <build> -C Release --output-on-failure
