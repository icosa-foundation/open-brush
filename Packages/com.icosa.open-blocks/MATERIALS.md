# Blocks material extension, revision 1

This document specifies the binary contract shared by standalone `.blocks` files and the Blocks payload embedded in a `.tilt` sketch. Update it in the same commit as any wire change. The reference reader and writer are in `Runtime/PeltzerFile.cs`, `Runtime/MMesh.cs`, `Runtime/SerializationConsts.cs` and `Runtime/PolySerializer.cs`. The Open Blocks baseline is open-blocks-unity6 at `12f2353b`.

## Compatibility

1. Keep file version 1. Leave the original material table in chunk 100 intact. Each entry has an int32 ID and a packed 0xRRGGBB base colour. IDs 0 through 23 retain the original palette order, 24 means Glass and 25 means Gem. Reserve 26 through 31. Allocate document-local custom IDs from 32, skipping IDs in use. Custom colours without a finish retain the pre-existing encoding.
2. For each material with a finish, write its real ID and RGB in the material table. In each corresponding mesh face in chunk 101, write the nearest ordinary palette index instead. Minimize squared Euclidean distance in 8-bit RGB with ties going to the lowest index. Use `PeltzerMaterial.PaletteRgb` or the original `MaterialRegistry.rawColors`. Do this only during serialization. The live face uses its real ID.
3. Write one optional chunk 104 after all mesh chunks, remix chunks and optional model rotation chunk 103. Omit 104 entirely when no material has a finish. Readers without this extension can stop after rotation. Original Open Blocks wraps unknown IDs by palette length, which is why extended faces carry a normal palette index. Re-saving through a legacy reader loses the finishes and their original face assignments.
4. Read the base document first. When the next label is 104, consume its header and revision. Skip unknown revisions to the chunk end, leaving the base faces intact. For revision 1, resolve the overrides before exposing or rendering the document. Fail invalid revision 1 input rather than applying partial material assignments.

## Wire layout

All scalars are little-endian. I32 is a signed 32-bit integer. F32 is IEEE 754 binary32. Count uses PolySerializer.WriteCount, an I32 marker 0xC0C0 followed by an I32 value. There is no padding.

| Order | Encoding | Meaning |
| --- | --- | --- |
| 1 | I32, I32, I32 | 0x1337, label 104, total byte size including this 12-byte header |
| 2 | I32 | Extension revision 1 |
| 3 | Count | Finish count, at most the number of distinct base material entries, maximum 1024 |
| 4 | Repeated per finish | I32 material ID, I32 flags, F32 metallic, F32 smoothness, F32 opacity |
| 5 | Count | Mesh count, exactly the base count, maximum 100000 |
| 6 | Repeated per mesh | Count of face assignments followed by that many pairs of I32 face ID and I32 material ID |
| 7 | Optional Count, then one byte per finish | Two-sided settings in the same order as the finish records in step 4. Use 0 for off and 1 for on. |

The optional tail preserves compatibility with revision 1 readers. After reading all face assignments, check the remaining bytes **within chunk 104**. If none remain, use the transparent flag as the two-sided setting for each finish. Otherwise read a Count equal to the finish count, then one PolySerializer boolean per finish. The order is independent of material IDs and face order. Older readers skip the tail when they finish the chunk. Leave the revision and flags unchanged.

New finishes default to single-sided. Keep the setting when transparency is switched off. Write the entire tail if any finish has a two-sided setting different from its transparent flag. For example, two transparent finishes with only the second set to two-sided require Count(2) followed by bytes `00 01`. Include sidedness when comparing or deduplicating finishes. Generate any additional interior triangles only for display when two-sided transparency is active and opacity is below one. Never save those triangles as faces.

Flags use bit 0 for unlit and bit 1 for transparent. All other bits must be zero. Each float must be finite and within [0,1]. Smoothness is 1 minus roughness. Preserve stored opacity when opaque and render opaque at alpha 1. Preserve metallic and smoothness in unlit mode. The base RGB lives exclusively in chunk 100. No texture data is included.

A finish must reference a unique existing custom ID of at least 32. Mesh records follow serialized mesh order, including zero counts for empty slots. Mesh IDs can be repaired on import, so never use them as array indices. Assignment count cannot exceed that mesh's face count, maximum 100000. Each referenced face must exist, still have a base ID in 0 through 23 and appear at most once per mesh. Its replacement must identify a declared finish. Retain its vertex loop, winding, normal and ID. Unmentioned faces are unchanged.

## Linked palettes (optional chunk 105, version 1)

1. The material table belongs to one model. Keep its order and unused entries on load, edit, undo and save. Start with the 24 implicit RGB swatches. Replace any customised defaults in place, then append all other IDs >= 32 in chunk 100 order. Glass and Gem keep separate controls. Never collapse identical entries on load. The ID, not the colour, identifies the material.
2. Editing a default for the first time allocates a fresh extended ID, replaces the default entry if present, and repaints all faces using its old ID. Subsequent edits replace the colour/finish at the same ID. A duplicate always appends a fresh ID, without remapping any faces. To import a native colour whose slot is overridden, give the incoming colour a separate material.
3. Write chunk 105 after chunk 104 (or immediately after the last preceding chunk when 104 is absent). Omit it when no default is replaced. Payload in PolySerializer order is int32 version 1, WriteCount of replacements (0–24), then two int32 values for each replacement, native slot followed by actual material ID. Every slot must be unique in 0–23. Every target must be unique, >= 32, and declared in chunk 100. No face can reference a replaced native slot after applying chunk 104. Skip unknown palette versions using the chunk boundary.
4. Example with native green 10 edited to metallic, then duplicated. Declare IDs 32 and 33 with their RGB in chunk 100 and finishes in 104. Map the original faces to 32 through 104. Chunk 105 contains version 1, count 1 and pair (10, 32). ID 33 appears as the first additional swatch even with no painted faces. A reader supporting only 104 still shows the correct geometry and finish but loses the tray position on re-save.
5. In Open Blocks, resolve the selection in the current model and invalidate affected render materials on value changes. Keep the original fixed colours as defaults and legacy fallbacks. Never change the global colour registry when editing an individual model.

## Porting to Open Blocks

1. Add the constant in `Assets/Scripts/serialization/SerializationConsts.cs`. Extend `model/export/PeltzerFile.cs` and `model/core/MMesh.cs` using the routines above. Account for 32 + 20 * finishCount + 8 * meshCount + 8 * assignmentCount additional bytes. Include rotation when estimating the base size.
2. Carry the material table into the live model and through undo, clone, remesh, CSG, paste and save. Remap document-local IDs by RGB and all five properties when combining models. Two equal colours can have different finishes. A plain colour and an explicit finish are distinct.
3. In `model/render/MaterialRegistry.cs` resolve extended IDs against the owning document before fixed-palette indexing. Cover normal, highlighted, preview and transparent rendering. Preserve Glass and Gem shaders. Update `model/controller/ChangeMaterialMenuItem.cs` and the paint and insertion tools to use the resolved material. The Open Brush equivalents are `EditableModelMaterialData` and `EditableModelMaterialRenderer`.
4. For an interoperability example, use five boxes with six faces each, IDs 32, 33, 24, 25 and 6. Give both custom entries RGB 0xF44336, metallic 0.23, smoothness 0.8 and opacity 0.34, with flags 1 and 2 respectively. Chunk 104 is 208 bytes with twelve overrides. Without it the material IDs on the faces are 8, 8, 24, 25 and 6. With it they are 32, 33, 24, 25 and 6. A recommended rotation of 23 survives both reads. This example was round-tripped in Open Brush with and without the extension. The original Open Blocks application has not been modified.

## Open Brush integration

1. The Materials tray shows the active layer's ordered palette, 24 swatches per page. Each layer starts on the white slot (21), including any saved replacement for that slot. The selected material is independent of the ordinary brush colour in both directions. Duplicate appends and selects an independent copy. The colour picker and finish controls edit that material across the layer, with undo per gesture. Glass and Gem keep their original IDs and have no extra properties. The Blocks eyedropper selects the face's ID in the owning model. For a foreign model it matches the complete material or copies it.
2. Paint, placement and Boolean operations use the selected ID even when other entries have the same values. Imports and colour-shifted symmetry copies can resolve colours separately. A targeted parametric shape receives a copy of the chosen material. Editing a procedural shape's own settings affects that shape. New shapes inherit the current paint.
3. `BlocksModelImporter.FillMesh` batches ordinary colours into renderer slot 0 and uses 1 and 2 for Glass and Gem. Each active extended ID gets its own slot key and uses white vertex colours. The renderer supplies base RGB, avoiding double tint. Submesh array indices are compact and distinct from the keys. `Model` owns the generated materials, keyed by RGB and finish. The same shader templates and property mapping serve the procedural Shapes renderer. Live PBR adjustments use a widget-local material so other instances of an imported asset keep their original finish. Renderer slot keys are never serialized as native IDs.
4. A layer with prepared swatches and no geometry stores a zero-mesh document at `blocks/layers/{index}.blocks` in the sketch. Layer metadata uses the optional `HasEmptyBlocksModel` flag to avoid probing the archive for ordinary layers. Once a model exists its widget payload contains the entire table. The ordinary Open Brush colour palette remains independent.
