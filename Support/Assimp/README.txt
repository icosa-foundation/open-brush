Assimp runtime model dependencies

Imports use AssimpNetter's managed scenes and the standard Assimp C API.
AssimpImportScene converts that data for the existing Unity mesh, material and
animation builders. No OpenBrushAssimp entry points are used for model import.
The existing OpenBrushAssimp plugin is still needed for FBX export.

Pinned native and binding source revisions are recorded in
Assets/Plugins/Assimp/BuildInfo.txt. The binding DLL is built from the pinned
AssimpNetter source after applying AssimpNetter-platform.patch in that checkout:
  git apply --ignore-whitespace <open-brush>/Support/Assimp/AssimpNetter-platform.patch
Then build the binding with:
  dotnet build AssimpNet/AssimpNet.csproj -c Release -f netstandard2.1 -p:GeneratePackageOnBuild=false
Copy AssimpNet/bin/Release/netstandard2.1/AssimpNetter.dll into
Assets/Plugins/Assimp. Unity 6000.6 supplies System.Runtime.CompilerServices.Unsafe;
do not package a second copy. The small binding patch allows Android hosts to
select the Linux/libdl loader explicitly when Unity IL2CPP reports an unknown
OS name through RuntimeInformation. It adds no native code. link.xml retains the dynamic C API delegates and
scene marshalling for IL2CPP.

Build standard Assimp in its own checkout, with an out-of-source build directory:
  cmake -S <assimp-checkout> -B <native-build> -DBUILD_SHARED_LIBS=ON -DASSIMP_BUILD_TESTS=OFF -DASSIMP_BUILD_ASSIMP_TOOLS=OFF -DASSIMP_BUILD_SAMPLES=OFF -DASSIMP_BUILD_ALL_IMPORTERS_BY_DEFAULT=OFF -DASSIMP_BUILD_FBX_IMPORTER=ON -DASSIMP_BUILD_3DS_IMPORTER=ON -DASSIMP_BUILD_STL_IMPORTER=ON -DASSIMP_BUILD_ALL_EXPORTERS_BY_DEFAULT=OFF -DASSIMP_BUILD_FBX_EXPORTER=ON -DASSIMP_BUILD_ZLIB=ON -DASSIMP_INSTALL=OFF
  cmake --build <native-build> --config Release
For Windows x64, configure with the Visual Studio 2022 generator and -A x64,
then copy bin/Release/assimp-vc143-mt.dll to the existing Windows/x86_64 folder.
For Android, use Ninja with -DCMAKE_BUILD_TYPE=Release,
-DCMAKE_TOOLCHAIN_FILE=<ndk>/build/cmake/android.toolchain.cmake,
-DANDROID_ABI=arm64-v8a and -DANDROID_PLATFORM=android-29. Strip bin/libassimp.so
with the NDK llvm-strip and copy it to the existing Android/arm64-v8a folder.
The packaged Android build uses NDK 28.1.13356709 and 16 KiB ELF load alignment.
Preserve the plugin .meta files when replacing binaries.

The import adapter has passed the existing Assimp Editor tests and an isolated
Windows IL2CPP model import/deformation check with OpenBrushAssimp.dll omitted
from the test player. Android runtime validation remains outstanding.

Legacy export bridge

Build from the maintained Assimp checkout at the revision recorded in
Assets/Plugins/Assimp/BuildInfo.txt. The bridge statically links FBX/3DS/STL Assimp
and bundled zlib into one native plugin. Bridge.h is the versioned export C ABI;
AssimpNative.cs owns writable scene handles. Its legacy read entry points remain
available for compatibility checks but are not the production import path.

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

Current scope includes animated FBX plus static 3DS and STL geometry/material import. FBX 7.x import
and binary/ASCII 7.5 export use the same engine. Static ASCII 6.1 imports use a
native normalization module which does not provide animation import.
Its single constant Default Take metadata is accepted with animated loading
enabled, so static Blender 6.1 exports remain loadable. Moving, non-default and
multiple legacy takes still require explicit static loading or a modern FBX file.
Legacy binary, legacy animation, skinning and blend shapes are not covered by
that module. Eight 2D UV sets are packed into four mesh channels. Primary
vertex RGBA uses the existing Color32 path, with expected quantization. Imported
materials display with the dedicated imported-model PBR shader; original brush shader visual
parity, full PBR extensions and additional vertex-colour sets are not promised.

Windows x64 Editor and isolated Windows IL2CPP import checks have run locally.
The Android ARM64 libraries and Android-specific managed import branch compile;
the native libraries have 16 KiB ELF load alignment. Android IL2CPP/device
validation remains outstanding. macOS, Linux and iOS native packaging remain to be implemented and
validated. An unavailable native plugin preserves the existing SDK path where
compiled. Explicit FBX version overrides also retain the SDK path.

Material bridge ABI 6 exposes base colour, normal, emission, metallic, roughness,
occlusion, opacity, specular and shininess maps, including UV source/transform,
wrap mode, flags, blend operation, layer count and material-property presence.
The Resources/Assimp/ImportedModel shader samples each map independently;
there is no CPU map packing or requirement that maps share UV coordinates.
All eight Assimp 2D UV sets are retained in four Vector4 channels. The extra
channels also survive the imported-model FBX export path.
FBX brush-name/layout decoding remains FBX-specific.

Display supports centred Assimp UV rotation, nonuniform scale and translation;
repeat, clamp, mirror and decal wrapping; inversion, alpha flags, texture strength
and the six Assimp texture blend operations. Opacity samples its own UVs and
multiplies coverage independently of colour-layer operations. Normal-map tangent
frames follow the normal texture's UV set and transform. Materials use URP PBR,
with an optional specular workflow for legacy materials, specular strength,
coloured specular maps and per-pixel Phong-exponent-to-roughness conversion.
Phong-to-PBR conversion is an approximation, not a reproduction of a Phong shader.
The shader has forward, shadow, depth and depth-normal passes with XR instancing.
Transparent materials do not write depth or cast opaque shadows.

Original map references and settings remain in the export description; display
changes do not bake or rewrite source images. The first texture of each supported
type is imported. Multiple texture layers, non-UV/procedural mappings and UV sets
beyond the eight-channel bridge are reported as unsupported; these are bridge
boundaries, not Assimp limitations. Missing image files retain import warnings.
The shader supports the mapped core material properties, not arbitrary source
shader graphs or every advanced PBR extension.

The FBX writer does not serialize numeric PBR roughness/metallic factors. It
retains the source Phong shininess; reimport may derive a different roughness
(e.g. shininess 30 maps to 0.25 on 3DS import and about 0.452 on FBX reimport).
This is inherited Assimp FBX coverage, not a failed 3DS import conversion.
The FBX writer consumes legacy diffuse/normal/emission/specular/opacity/gloss
keys; its existing coverage limits PBR-only texture and material metadata export.

Focused native material checks (optional, no Unity required):
  cmake -S Support/Assimp -B <build> -DASSIMP_SOURCE=<checkout> -DOB_ASSIMP_TESTS=ON
  cmake --build <build> --config Release
  ctest --test-dir <build> -C Release --output-on-failure

Static formats:
3DS (.3ds) retains Assimp's root master-scale and Z-up conversion; the adapter
uses one metre per resulting Assimp unit, without applying FBX centimetres.
STL (.stl, ASCII/binary) has no declared units/axes: Open Brush defaults to
millimetres and Z-up, preserving the binary facet colours Assimp supplies.
These are import defaults, not guarantees about an author's intended size.
The reference widget remains resizable. 3DS is not the .max format.
All formats pack eight 2D UV sets into four Vector4 channels; the display shader
selects each map's original UV set. FBX retains its brush-specific layout decoding.
The catalogue and download API expose new formats only when the native plugin
reports them available. OBJ and USD routes are unchanged.

Unity Editor integration check (no player build or headset required):
TiltBrush.AssimpFbxDiagnostics.BatchStaticSmoke
  -obAssimpFixtures <absolute Support/Assimp/TestModels path>
  -obAssimpOutput <absolute output directory>
This checks adapter import/FBX export, world size/axes, material texture binding,
roughness, UVs and STL colours. It does not check rendered appearance or the
reference-panel UI. The existing BatchSmoke still covers FBX roundtripping.

ABI 6 also exposes material-property availability flags, specular strength, texture
blend operations and texture-layer counts. Assimp remains unchanged.

Material rendering regression entry point (Editor, graphics enabled):
TiltBrush.AssimpMaterialDiagnostics.Batch
  -force-d3d11
  -obAssimpFixtures <absolute Support/Assimp/TestModels path>
  -obAssimpOutput <absolute output directory>
  -obFbxInput <optional existing FBX regression fixture>
Do not pass -nographics: the diagnostic performs 24 GPU pixel readbacks for
rotation, independent UVs, opacity, flags, wrapping, texture blend operations,
legacy specular/gloss, normal tangent frames, zero-strength normals, alpha masks
and the real forward emission pass. It also checks the nonuniform UV matrix and
compiles 32 selected D3D/GLES3/Vulkan programs, including stereo variants, without
switching the project's build target or making a player build. It then runs the
static import/FBX adapter checks. Device performance remains unmeasured.
When scheduled through a resident Editor, AssimpMaterialDiagnostics.LastResult
reports Running, PASS or FAIL, avoiding a synchronous CLI request timeout.

ABI 6 additionally exposes height maps, bump scale, projection axes and indexed
texture-layer access. Height maps perturb the surface gradient and compose with
normal maps. The native regression checks cover indexed layer access and all
eight UV channels; 30 GPU readbacks cover the original maps plus projections,
bump gradients and UV channel eight. A native/Unity/FBX roundtrip retains UV8.

Layer storage uses two texture arrays (sRGB and linear data) and an indexed float
metadata texture, avoiding a fixed bridge layer-count limit or one sampler per
layer. Array dimensions match the largest layer in each colour-space group;
smaller layers are resampled. This can increase memory for mixed-resolution
stacks. GPU texture-size/array-slice limits still apply and are reported.
Source references and all layer settings are retained for re-export. The existing
Assimp FBX writer may not reproduce source layered-texture composition exactly;
that exporter limitation is separate from the bridge's layer preservation.
Thirty-nine GPU checks include a 13-layer material and independent layer UVs,
wrapping, opacity and normal frames, plus the earlier maps/projections/UV8 tests.

ABI 7 maps clearcoat (including its normal map), sheen, transmission, volume
thickness/attenuation, IOR, anisotropy, specular weight/colour, and unlit shading.
Factors and texture metadata survive in the imported material for re-export;
the stock Assimp FBX writer still determines which properties reach an FBX file.
The URP shader uses approximate sheen and anisotropic direct lighting; indirect
anisotropic reflections use URP's ordinary isotropic environment lighting.
This is a mapping of Assimp material data, not a source application shader graph.

Open Brush's shared renderer enables UnityGLTF's existing Rough Refraction
feature. It copies opaque scene colour after the skybox and generates mipmaps
per Game/Scene View camera while enabled, even without transmissive materials.
Both UnityGLTF and Assimp materials use that buffer. Transparent objects are not
part of this captured background. Assimp transmission uses roughness-dependent
mip sampling, IOR refraction and volume absorption; it falls back to transparent
coverage when no scene-colour buffer is available. Headset image quality and
memory/frame-time costs have not been measured.

The material diagnostic additionally checks advanced channel factors, specular
weight, volume attenuation, unlit forward shading, and scene-colour refraction
with volume absorption. D3D readbacks and GLES3/Vulkan shader compilation are
separate from Android player/IL2CPP or stereo headset validation.
The current suite passes 47 GPU readbacks and 32 selected platform shader checks.
An isolated URP single-camera render also verified tinted transmission of the
camera background through the enabled UnityGLTF feature. This reads the final
camera target: RenderGraph can reset global textures after completing a frame.

Animation bridge ABI 8
----------------------
ob_fbx_load_animated opts into animated FBX loading, including the maintained
importer's legacy-animation diagnostics. The original ob_fbx_load still uses
READ_ANIMATIONS=false. Assimp v6.0.6 nevertheless converts animation stacks for
modern FBX files in that path; callers must not assume it returns zero clips.
The Unity adapter selects animated construction when ABI 10 stable bindings
are available; earlier compatible ABIs retain the static path during rollout.

Animated loading enables the maintained importer's opt-in
IMPORT_FBX_REQUIRE_LINEAR_ANIMATION check. Multi-key curves must explicitly use
linear interpolation. Constant/stepped, cubic and unspecified interpolation are
rejected before Assimp can discard their source semantics. Static loading keeps
the existing permissive behavior. Single-key curves do not interpolate. The
bridge regression mutates generated ASCII curves to verify stepped/cubic input
fails with an explicit diagnostic and still loads through the static API.

Animated loading also enables IMPORT_FBX_REQUIRE_SUPPORTED_DEFORMATION. Only
linear skins with normalized cluster weights and a single animation layer per
stack are retained. Dual-quaternion/blended skins, other cluster modes and
layered blending are rejected explicitly instead of being reduced to different
deformation. Missing skin-type/cluster-mode fields retain their format defaults.
The native regression checks these limitations and unchanged static loading.

AnimationBridge.inl exposes clips, indexed transform keys with interpolation and
pre/post behavior, bone-node identities, inverse bind matrices, vertex weights,
and morph targets/defaults/weight curves. Times use source ticks; zero ticks per
second remains unspecified. Morph attributes are absolute replacement values,
not Unity blend-shape deltas. Morph channel names can bind a group of meshes
created by material splitting. Missing or ambiguous node bindings are errors.
All native pointers are borrowed until scene release. AssimpNativeAnimation.cs
copies retained animation, skin and morph data into managed arrays. Vertex-cache
animation is explicitly rejected by the managed copier rather than discarded.
These APIs preserve source-space data; coordinate conversion belongs to the
Unity builder. AssimpModelAnimation constructs skins and additive blend shapes;
AssimpAnimationClips constructs legacy clips and retains source curves in
AssimpAnimationSource for runtime export. The Unity curve builder can represent
linear and stepped vector curves, but native FBX input currently requires linear
curves as described above; quaternion slerp is sampled at 60 Hz for Unity's component curves.
Unsupported interpolation, extrapolation, morph methods and ambiguous binding
paths produce explicit errors. The shared player supplies clip selection,
looping and clone initialization. Global Unity skin-weight limits still apply;
the importer warns when they would truncate a model's retained influences.
Editor fixture import, sampled deformation and clone checks do not establish
built-player behavior, full lifecycle fidelity or animated FBX export support.

With OB_ASSIMP_TESTS enabled, AssimpAnimationBridgeTests checks source timing,
quaternion layout, interpolation, skinning, absolute morph/default values,
negative morph curves, invalid requests and ambiguous/missing node bindings.

Animation writer ABI 9
----------------------
Writable scenes now accept clips, indexed node channels, bone bindings/weights,
absolute morph targets/defaults, and morph-weight curves. Input arrays are copied
before each call returns and owned by the scene. AnimationWriter.inl validates
indices, finite values, time order, unique bindings and flattened morph-buffer
offsets. The managed writer methods require ABI 9. Static operations remain
compatible with ABI 7/8 during rollout; current animated import requires ABI 10.

The native regression constructs two clips with translation, rotation, animated
scale, linear skinning, a default morph weight and negative animated morph
weights, writes binary and ASCII FBX, then reimports both. These are bridge and
Assimp round-trip checks, not application-level or independent-reader fidelity.
The maintained FBX writer currently emits linear curves; stepped/cubic curves
and repeat/linear extrapolation are rejected rather than silently changed.

Stable morph bindings and hierarchy export (ABI 10)
-------------------------------------------------
Animated import now requires ABI 10, which resolves mesh-name groups and FBX
node-name*mesh-slot morph bindings to stable scene mesh indices. The copied
indices survive source scene disposal and template cloning. Static operations
continue to accept ABI 7 through 10. Writer APIs remain the ABI 9 interfaces.

The FBX exporter opts into live model hierarchy payloads for animated/skinned
models. It retains transform nodes, bones, inverse bind matrices, all vertex
influences, every imported clip, morph shapes/default weights and weight curves.
Material splits retain the full vertex mapping used by skin/morph arrays.
Selection/highlight material replacements are resolved to model export materials.
Authored morph defaults and names are retained separately from playback pose.

The maintained Assimp source must include commits 15ac05b1 (near-gimbal quaternion
precision and Euler singularity adjustment) and 59143072 (morph-name preservation). Its focused native
suite and this bridge's near-gimbal and coincident-deformation regressions guard
against orientation loss and merging vertices with distinct deformation data.
Unity axis conversion maps quaternion axial components directly instead of
round-tripping through a matrix.

Imported FBX source curves are available at runtime. Models with animation but
without retained source curves currently produce an explicit unsupported error
instead of silently exporting a static pose; shared glTF/runtime and authored
animation export support remains to be completed. Runtime/device execution and
full model lifecycle validation are still required.

Imported resource ownership
---------------------------
AssimpModelResources shares a serialized AssimpModelAssetCache between template,
widget and preview instances. It owns only objects created by the Assimp reader:
meshes (including skinned meshes), imported materials/textures and animation
clips. Activated clones remain registered while hidden. Reloading/unloading a
template retains assets still used by another instance; destroying the final
borrower releases all owned assets. The component also runs in EditMode so
Editor-side imports and validation do not leak resources. Model.UnloadModel
leaves those assets to this owner rather than destroying shared meshes early.
