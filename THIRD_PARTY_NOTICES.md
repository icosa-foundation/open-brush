# Acknowledgements and asset licenses

The [Rig Lab asset register](RIGLAB-ASSETS.md) lists the sample models, all 100 pose authors and file IDs, all 35 clip filenames, model sources and checksums. Each pose is attributed to its own contributor.

Rig Lab is an independent Windows modification of [Open Brush](https://github.com/icosa-foundation/open-brush/tree/5f91eda037266301ab6211b5e9f5fecaf8c93f01), a project led by the Icosa Foundation and its community. Open Brush grew out of [Tilt Brush](https://github.com/googlevr/tilt-brush), originally developed by Skillman & Hackett and released as open source by Google. Thank you to everyone who built and maintains those projects.

## Code and runtime

The Open Brush code and the new Rig Lab C# code are covered by the [Apache License 2.0](LICENSE), subject to the notices and licenses for individual components. See [AUTHORS](AUTHORS), [Rig Lab changes](RIGLAB-CHANGES.md), [Tilt Brush brand guidelines](TILT_BRUSH_BRAND_GUIDELINES.md) and the [generated third-party notices](Support/ThirdParty/GeneratedThirdPartyNotices.txt). The Windows package includes LICENSE and NOTICE. Retain the notices and license files shipped with the third-party components, including those in Support.

Unity and other separately licensed components retain their own terms. The Windows package incorporates the Unity Runtime as part of the application. See the [Unity Editor Software Terms](https://unity.com/legal/editor-terms-of-service/software). The project names and marks belong to their respective owners. This release has no official affiliation or endorsement.

## Sample avatar

**HairSample_Female** by pixiv, from VRoid Studio (beta). [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). See the [VRoid sample license list](https://vroid.pixiv.help/hc/en-us/articles/4402614652569-Do-VRoid-Studio-s-sample-models-come-with-conditions-of-use) and [source VRM](https://github.com/madjin/vrm-samples/blob/master/vroid/beta/HairSample_Female.vrm).

The distributed file is named `HairSample.glb`. Its binary glTF container retains the VRM data. Certain unlit transparent materials use alpha testing with a 0.34 cutoff for this renderer. Rig Lab can adjust skirt skin weights on an in-memory mesh instance during posing. The avatar was created by a third party.

SHA-256 of the distributed GLB

`3b26e5fbb1cd201e1a681c32b7896fcc16b50fe7b7437f50df7ca9548b6125a2`

## Sample fox

**Fox** from the [Khronos glTF Sample Assets collection](https://github.com/KhronosGroup/glTF-Sample-Assets/tree/main/Models/Fox). [Source GLB](https://github.com/KhronosGroup/glTF-Sample-Assets/blob/main/Models/Fox/glTF-Binary/Fox.glb).

- Mesh © 2014 PixelMannen, [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/).
- Rigging and animation © 2014 tomkranis, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
- Conversion © 2017 @AsoboStudio and @scurest, [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).

The GLB is distributed unchanged. Screenshots and example poses show the rig repositioned in Rig Lab.

SHA-256 of the distributed GLB

`d97044e701822bac5a62696459b27d7b375aada5de8574ed4362edbba94771f7`

## Rig Lab pose library

The built-in library contains 100 single-frame BVH poses and thumbnails from MakeHuman Community. We used only the CC0 editions of [seated](https://files.makehumancommunity.org/asset_packs/poses01/poses01_cc0.zip), [sports](https://files.makehumancommunity.org/asset_packs/poses02/poses02_cc0.zip), [standing](https://files.makehumancommunity.org/asset_packs/poses03/poses03_cc0.zip), [dramatic](https://files.makehumancommunity.org/asset_packs/poses04/poses04_cc0.zip) and [combat](https://files.makehumancommunity.org/asset_packs/poses05/poses05_cc0.zip) packs. Repeated samples were reduced to a single frame. The catalog preserves the original asset IDs and authors and adds Chinese labels.

Thanks to Anrico, blindsaypatten, callharvey3d, culturalibre, DredNicolson, Elvaerwyn, gpedroso, gschabau, Henny, jjones, joachip, milkman, Mindfront, punkduck, sohh, spreadcore, sweetan008, wolgade and xhado84.

The 35 GLB motion clips come from the [KinemIQ Free Animation Pack](https://github.com/Kinemiq/free-game-animations/releases/tag/v1.0), based on the Universal Animation Library by [Quaternius](https://quaternius.com/). KinemIQ retargeted, cleaned and exported the animations. Rig Lab generates preview silhouettes at runtime.

These collections are released under [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/). Models and files added by users retain their own terms.

## Local photo pose reader

RigPhotoReader uses the Windows x64 C API from [MediaPipe 0.10.30](https://pypi.org/project/mediapipe/0.10.30/), © The MediaPipe Authors. The package's Apache License 2.0 is included in Support/RigPhoto/MediaPipe-LICENSE.txt. The reader uses Google's [Pose Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/pose_landmarker) and [Hand Landmarker](https://ai.google.dev/edge/mediapipe/solutions/vision/hand_landmarker). Model bundles are unmodified [Pose Full float16 v1](https://storage.googleapis.com/mediapipe-models/pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task) and [Hand float16 v1](https://storage.googleapis.com/mediapipe-models/hand_landmarker/hand_landmarker/float16/1/hand_landmarker.task). See the providers' model cards and terms. Source versions and SHA-256 checksums are pinned in Support/RigLab/Photo/Build-Photo.ps1.
