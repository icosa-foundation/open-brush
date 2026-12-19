# Rig Lab v0.2.0-alpha

Independent Windows changes by kudoalbus, based on the [Open Brush 2.32.65 source](https://github.com/icosa-foundation/open-brush/commit/5f91eda037266301ab6211b5e9f5fecaf8c93f01). The `riglab` branch has its own release tags. The PICO branch is maintained separately.

## Pose library and local photo posing

The **Photo** button opens a local image picker. A separate Windows process reads an image and returns body and hand landmarks. The pose solver maps these to the selected rig, estimates two-link limb bends and keeps the result editable. Photos and landmark arrays are excluded from the sketch. See the [asset register](RIGLAB-ASSETS.md) for individual credits and sources.

The F8 window and a detachable VR panel share a humanoid pose library. It reads BVH, VPD, binary VRMA and animated GLB files, provides region and mirror controls, and can capture individual frames. The two binary resources in StreamingAssets/RigLab contain the CC0 collection and the localized panel labels. See THIRD_PARTY_NOTICES.md for attribution.

## Files and behavior

- `Assets/Scripts/RigLab/` contains the new controller and desktop tools, character posing, wind simulation, optional pose presets and regression checks. Rig Lab uses the existing model library, widgets, scene hierarchy and Labs panel.
- `App.cs`, `VrSdk.cs`, `Model.cs` and `ModelCatalog.cs` connect startup, the Windows data directory, desktop mode and local VRM discovery. The independent documents directory remains **OB Rig Lab** to preserve access to previous local test sketches.
- The input, panel and widget hooks reserve the drawing hand while posing. A swept selection acts on one model at a time. Only the highest selected joint on a chain receives the wrist rotation. A grip calibrates the controller against actual bone directions. Near vertical segments retain direct rotation in world space.
- The model adapter temporarily uses a hip reference frame for recognized skirt chains. Some supported garment meshes get a separate copy with corrected weights during posing. The source model remains unchanged.
- `SketchMetadata.cs`, `MetadataUtils.cs` and `ModelWidget.cs` integrate the optional model-instance pose data described below.
- `Assets/Editor/BuildTiltBrush.cs`, `Assets/Textures/RigLabIcon.png` and `ProjectSettings/ProjectSettings.asset` give the Windows build its own icon, product ID, vendor display and application ID. The Unity project GUID and standalone identifier differ from upstream.
- The branch README replaces the upstream landing page. The unmodified [upstream README](https://github.com/icosa-foundation/open-brush/blob/5f91eda037266301ab6211b5e9f5fecaf8c93f01/README.md) has project history, official store links and credits. The sample assets and their terms are listed in [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).

## Sketch compatibility

Each model record can carry a `RigLabPoses` array in the sketch's `metadata.json`. Slots have exactly the same order as `RawTransforms`, even when multiple instances use the same media. A slot can be null. Unedited models can omit the field. This alpha keeps the original Open Brush file extension.

Version 1 stores ordered joint names, parent indices, local positions, bind and sampled rotations, editable angle offsets, dynamic flags, wind and collision settings, and optional spring motion. The loader validates the joint layout and numeric data before applying a pose. A missing field follows the normal Open Brush load path. Changed rigs can be incompatible. The original media is still required.

Optional fields record scales, a frozen frame, the library item ID, playback time, selected region, mirroring, grounding and looping. Clips are sampled at the time the sketch snapshot is made. On reopening, the resulting transforms remain editable with playback and wind stopped. The original motion file is only needed to resume playback. Other sketches with active wind continue their spring simulation as before.

Native sketch save and autosave share the same capture path. Desktop pose presets are independent files. Pose changes mark the document dirty without adding native undo commands. Use the desktop pose controls for pose undo and redo. Opening and resaving in another edition may lose the additional fields. Keep a backup.

## AI-assisted development

OpenAI Codex assisted with C# implementation, integration, debugging, localization, test automation, packaging and documentation. kudoalbus supplied the design direction, evaluated VR behavior and reported interaction issues. Automated input checks do not certify every controller, skeleton or hardware configuration. Please include reproduction steps when reporting a problem.
