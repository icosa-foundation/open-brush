# Acknowledgements and asset licenses

The [Rig Lab asset register](ASSETS.md) lists the sample models, all 100 pose authors and file IDs, all 35 clip filenames, model sources and checksums. Each pose is attributed to its own contributor.

Rig Lab was originally developed by kudoalbus as a Windows modification of [Open Brush](https://github.com/icosa-foundation/open-brush/tree/5f91eda037266301ab6211b5e9f5fecaf8c93f01), a project led by the Icosa Foundation and its community. Open Brush grew out of [Tilt Brush](https://github.com/googlevr/tilt-brush), originally developed by Skillman & Hackett and released as open source by Google. Thank you to everyone who built and maintains those projects.

## Code and runtime

The Open Brush code and the new Rig Lab C# code are covered by the [Apache License 2.0](../../LICENSE), subject to the notices and licenses for individual components. See [AUTHORS](../../AUTHORS), [Rig Lab changes](README.md), [Tilt Brush brand guidelines](../../TILT_BRUSH_BRAND_GUIDELINES.md) and the [generated third-party notices](../../Support/ThirdParty/GeneratedThirdPartyNotices.txt). The Windows package includes LICENSE and NOTICE. Retain the notices and license files shipped with the third-party components, including those in Support.

Unity and other separately licensed components retain their own terms. See the [Unity Editor Software Terms](https://unity.com/legal/editor-terms-of-service/software). The project names and marks belong to their respective owners.

## Sample avatar

**[Low Poly Dummy](https://baldmonkeygames.itch.io/dummy)** by Bald Monkey. [CC0 1.0](https://creativecommons.org/publicdomain/zero/1.0/).

The distributed file is named `Dummy.glb`. It uses flat shading and a matte ivory material. The export retains the 20-bone armature, normalises skin weights with up to four influences per vertex and omits the source animation clips.

SHA-256 of the distributed GLB

`e8a570c556d2f12a9ea9e94b62649b0312bec4d95450b03ad36d6d0b1adbdfd2`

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
