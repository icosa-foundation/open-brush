# Rig Lab in Open Brush

Rig Lab adds character posing to Open Brush. In VR, open Models in the Media Library and activate a rigged model in the sketch. On desktop, press F8. The original implementation was contributed by kudoalbus.

## Importing models and poses

1. Add skinned GLB or VRM models to the Open Brush model library. In VR, use **Poses** on compatible humanoids to browse poses and motions. **Bones** provides the controller posing tool and simulation settings. **Audio** appears for models with sound. If only one view applies, its controls appear without tabs. On desktop, use **Import** to choose a model. Windows also supports browsing outside the library.
2. Opening the pose library for the first time adds the bundled poses and clips to `Media Library/Rig Poses`. Open Brush remembers which samples it has installed, so deleting a sample removes it from the library. Place BVH, VRMA, VPD or animated GLB files in the `Rig Poses` folder under the media library. Open the pose library and choose Imports to refresh the list. If Shift-JIS is unavailable, convert VPD files to UTF-8 first.
3. Open Brush adds Fox and HairSample to the model library alongside the other sample models.

## Pose library

The F8 window and the Media Library model flyout share a humanoid pose library. It reads BVH, VPD, binary VRMA and animated GLB files, provides region and mirror controls, and can capture individual frames. At startup, Open Brush seeds CC0 samples from `Resources/RigLab/Library.bytes` into the Media Library’s `Rig Poses` folder and puts bundled thumbnails in its `Previews` subfolder. The Open Brush Strings table supplies the pose names and interface text, including the TextMeshPro labels in VR. See THIRD_PARTY_NOTICES.md for attribution.

## Selecting and resetting bones in VR

In **Bones**, turn on **Pose tool**. Pull the trigger over a joint or hold it and sweep across several joints. The tab shows the joint name for one selected bone or a count for several. **Reset selected** pauses playback and restores the highlighted joints’ local position, rotation and scale. The selection stays active. Unselected children still follow their parents, so resetting a shoulder can move the hand without changing its own joint angles. The curved arrow resets the entire pose.

## Dragging hands and feet in VR

In **Bones**, enable the posing tool. Select a single wrist or ankle with the trigger, then hold the grip. Move the controller to bend the arm or leg and rotate it to turn the hand or foot. The shoulder or hip stays fixed. Release the grip to finish the edit. Other joints, multi-joint selections and limbs without a complete mapping keep their rotation controls.

## Painting on a character

1. Load a skinned model such as HairSample. Open **Skin** in the model flyout or the F8 desktop menu. For **Surface** (the default) or **Bones**, choose **Rest pose**. This stops playback and wind.
2. Paint close to the surface with any brush that produces mesh geometry. Select the strokes and choose **Bind selected strokes**. Binding ignores selected models, other widgets and unsupported strokes. For a first test, draw a sleeve across an elbow.
3. Bend the arm or play a motion. Turn off **Show character** to see the strokes on their own. The sketch saves the binding and visibility for this model instance.
4. Choose **Unbind one**. In VR, touch the stroke with the selection orb and pull the trigger. On desktop, click the stroke. You can pick it in the current pose. The stroke returns to its original editable position, and the other strokes stay attached. Choose **Unbind one** again to cancel, or squeeze the grip in VR.
5. **Unbind all** restores every stroke attached to this character. Binding and both unbind actions support undo and redo.

Duplicating a painted character gives the copy its own strokes. Unbinding or deleting the copy leaves the original intact. Bound paint follows the character between layers. Undoing the original bind returns the selected strokes to their previous layers. Unbinding restores the stored stroke coordinates on the character’s current layer, so moving the character does not bake its current pose into the strokes.

Use the arrows above the binding controls to switch to **Rigid** for accessories. In VR, select the strokes first, then choose **Pick bone** in **Skin**. Move the selection sphere over the skeleton and pull the trigger to confirm the highlighted joint. Squeeze the grip or press **Pick bone** again to cancel. The strokes stay selected. Check the highlighted target and press **Bind**. On desktop, choose the joint in the bone list before binding. A sword attached to a hand follows it as one piece. You can bind in the current pose and mix methods on one character. The selector only affects new bindings.

Choose **Bones** to bind by distance to the skeleton. Each brush vertex follows up to four nearby bones. Lower **Falloff** towards 0 for a sharper bend or raise it towards 100 for a softer transition across a joint. For example, draw a stripe along the outside of the arm across the elbow, bind it, then bend the elbow. To try another falloff, undo the bend and binding, adjust the slider and bind again.

With **Surface**, each brush vertex takes its bone weights from the nearest point on the character mesh. Nearby surfaces can give unexpected results, especially between fingers or where clothing overlaps the body. The strokes follow the skeleton, including during playback. They do not inherit cloth simulation or facial blend shapes.

## Simulation

Select one or more joints with the Pose tool, then open **Bones → Dynamics**. **Make dynamic** enables spring motion for each selected joint and its descendants. **Clear chain** removes it from those same chains. **Auto-detect** restores the original dynamic chains for the entire character, including joints outside the selection.

Drag the globe to aim the wind or press **Reverse wind** to flip its direction. **Wind strength** controls the force. **Stiffness** controls how strongly the chains spring back towards their pose.

New rigs start with simulation off. Enable wind to activate spring motion and the temporary garment corrections. The collision toggle controls body collisions while simulation is active. Disabling wind restores the original garment meshes and joint parents.

## Files and behavior

- `Assets/Scripts/RigLab/` contains the new controller and desktop tools, character posing, wind simulation and optional pose presets. Rig Lab uses the existing model library, widgets, scene hierarchy and Media Library panel.
- `App.cs`, `Model.cs` and `ModelCatalog.cs` connect the feature to startup and local VRM discovery.
- The input, panel and widget hooks reserve the drawing hand while posing. A swept selection acts on one model at a time. Only the highest selected joint on a chain receives the wrist rotation. Each selected root rotates about its own pivot by the controller’s change in world-space orientation since grip began. For a single mapped hand or foot, translation also bends the limb using two-bone inverse kinematics. The solver writes the resulting rotations into the pose and stops on release.
- The model adapter temporarily uses a hip reference frame for recognized skirt chains. Some supported garment meshes get a separate copy with corrected weights during posing. The source model remains unchanged.
- `SketchMetadata.cs`, `MetadataUtils.cs` and `ModelWidget.cs` integrate the optional model-instance pose data described below.
- See [sample credits and terms](THIRD_PARTY_NOTICES.md).

## Sketch compatibility

Each model record can carry a `RigLabPoses` array in the sketch's `metadata.json`. Slots have exactly the same order as `RawTransforms`, even when multiple instances use the same media. A slot can be null. Unedited models can omit the field. This alpha keeps the original Open Brush file extension.

A full pose stores ordered joint names, parent indices, local positions, bind and sampled rotations, editable angle offsets, dynamic flags, wind and collision settings, and optional spring motion. The loader validates the joint layout and numeric data before applying a pose. A missing field follows the normal Open Brush load path. Changed rigs can be incompatible. The original media is still required.

Version 2 keeps joint scales, the sampled pose, body region, mirroring and grounding in `RigLabPoses`. The matching `PlaybackStates` slot stores the source, cursor, loop and play state. The desktop controls, model flyout and API share the same playback controller for each instance.

Opening Poses leaves embedded animation running. Editing a joint holds the current frame and pauses the model’s audio. A library motion resumes at its saved time if it was playing. If its file is missing, the saved pose remains editable. Version 1 poses still load as held frames.

Native sketch save and autosave share the same capture path. Desktop pose presets are independent files. Pose edits, including **Reset selected**, use Open Brush’s undo and redo history. Opening and resaving in another edition may lose the additional fields. Keep a backup.

## AI-assisted development

OpenAI Codex assisted with C# implementation, integration, debugging, localization, test automation, packaging and documentation. kudoalbus supplied the design direction, evaluated VR behavior and reported interaction issues. Automated input checks do not certify every controller, skeleton or hardware configuration. Please include reproduction steps when reporting a problem.
