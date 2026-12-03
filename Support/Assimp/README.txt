Assimp runtime model import

Open Brush imports FBX, 3DS and STL using AssimpNetter and the standard Assimp
C API. AssimpImportScene supplies managed data to the existing Unity mesh,
material and animation builders. There is no custom native bridge or native
build target in Open Brush. FBX export uses the existing SDK path on supported
platforms; there is no Assimp export route.

Pinned native and binding source revisions are recorded in
Assets/Plugins/Assimp/BuildInfo.txt. Build dependencies in their own checkouts
and copy the resulting libraries into Assets/Plugins/Assimp, preserving .meta
files when replacing binaries.

Apply the binding's Unity Android platform-selection patch in its checkout:
  git apply --ignore-whitespace <open-brush>/Support/Assimp/AssimpNetter-platform.patch
  dotnet build AssimpNet/AssimpNet.csproj -c Release -f netstandard2.1 -p:GeneratePackageOnBuild=false
Copy AssimpNet/bin/Release/netstandard2.1/AssimpNetter.dll into
Assets/Plugins/Assimp. Unity 6000.6 supplies System.Runtime.CompilerServices.Unsafe;
do not package a second copy. link.xml retains the C API delegates and scene
marshalling for IL2CPP. The patch selects the Linux/libdl loader for Android
when Unity IL2CPP reports an unknown OS name through RuntimeInformation.

The packaged standard Assimp libraries were built with:
  cmake -S <assimp-checkout> -B <native-build> -DBUILD_SHARED_LIBS=ON -DASSIMP_BUILD_TESTS=OFF -DASSIMP_BUILD_ASSIMP_TOOLS=OFF -DASSIMP_BUILD_SAMPLES=OFF -DASSIMP_BUILD_ALL_IMPORTERS_BY_DEFAULT=OFF -DASSIMP_BUILD_FBX_IMPORTER=ON -DASSIMP_BUILD_3DS_IMPORTER=ON -DASSIMP_BUILD_STL_IMPORTER=ON -DASSIMP_BUILD_ALL_EXPORTERS_BY_DEFAULT=OFF -DASSIMP_BUILD_FBX_EXPORTER=ON -DASSIMP_BUILD_ZLIB=ON -DASSIMP_INSTALL=OFF
  cmake --build <native-build> --config Release
The generic library's FBX export capability is not used by Open Brush.
For Windows x64, configure with the Visual Studio 2022 generator and -A x64,
then copy bin/Release/assimp-vc143-mt.dll to Windows/x86_64.
For Android, use Ninja with -DCMAKE_BUILD_TYPE=Release,
-DCMAKE_TOOLCHAIN_FILE=<ndk>/build/cmake/android.toolchain.cmake,
-DANDROID_ABI=arm64-v8a and -DANDROID_PLATFORM=android-29. Strip bin/libassimp.so
with the NDK llvm-strip and copy it to Android/arm64-v8a. The packaged Android
build uses NDK 28.1.13356709 and 16 KiB ELF load alignment.

The importer supports transform, skin and morph animation in modern FBX files.
It rejects interpolation and deformation modes that it cannot preserve.
Static FBX 6.1 default takes remain loadable; moving legacy takes require a
modern FBX file. Static 3DS and STL imports retain format-specific axes/units.
Eight 2D UV sets are packed into four mesh channels. Imported models use the
imported-model PBR shader, including independently sampled texture layers and
UV transforms. Original brush shader parity is not promised.

Existing TestAssimp Editor tests cover import axes, colours, deformation,
curve construction and resource ownership. The standard C API import path
has also passed isolated Windows IL2CPP import/deformation checks. Android
native and managed code compile; device validation remains outstanding.
macOS, Linux and iOS native packaging remain unavailable, retaining the
existing SDK fallback where compiled.

Material display and resource ownership
---------------------------------------

Imported materials include base colour, normal, emission, metallic, roughness,
occlusion, opacity, specular and shininess maps, including UV source/transform,
wrap mode, flags, blend operation, layer count and material-property presence.
The Resources/Assimp/ImportedModel shader samples each map independently;
there is no CPU map packing or requirement that maps share UV coordinates.
All eight Assimp 2D UV sets are retained in four Vector4 channels. FBX brush-name/layout decoding remains FBX-specific.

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

Imported materials map clearcoat (including its normal map), sheen, transmission, volume
thickness/attenuation, IOR, anisotropy, specular weight/colour, and unlit shading.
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


Material rendering regression entry point (Editor, graphics enabled):
  TiltBrush.AssimpMaterialDiagnostics.Batch
  -force-d3d11
  -obAssimpOutput <absolute output directory>
Do not pass -nographics: this diagnostic performs GPU readbacks. Static-import
checks run separately in the TestAssimp Editor tests.
