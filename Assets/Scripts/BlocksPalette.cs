// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using System.IO;
using com.google.apps.peltzer.client.model.core;
using com.google.apps.peltzer.client.model.export;
using com.google.apps.peltzer.client.serialization;
using OpenBrush.Multiplayer;
using UnityEngine;

namespace TiltBrush
{
    // The layer owns selection and, before the first shape, an empty Blocks document.
    // Once geometry exists, its material table is the only editable palette.
    internal sealed class BlocksPalette
    {
        private readonly CanvasScript m_Canvas;
        private ModelWidget m_Owner;
        private int m_Frame = -1;
        private List<PeltzerMaterial> m_Table;
        private readonly List<PeltzerMaterial> m_Swatches = new();
        // Open Blocks starts on white. Keep this slot selected even if the user
        // has since customised its colour or finish.
        private static readonly int s_DefaultKey = PeltzerMaterial.PaletteId(0xffffff);
        private static readonly PeltzerMaterial s_Glass = new(PeltzerMaterial.PaletteSize, 0xffffff);
        private static readonly PeltzerMaterial s_Gem = new(PeltzerMaterial.PaletteSize + 1, 0xffffff);
        private int m_Key = s_DefaultKey;
        private PeltzerMaterial m_Selected;
        internal PeltzerFile Draft { get; set; }
        internal BlocksMaterialChoice Choice { get; private set; }
        // Previews cache a single revision across layer switches.
        private static int s_NextRevision;
        private int m_Revision;
        internal int Revision
        {
            get { Refresh(); return m_Revision; }
        }
        internal Color CurrentColor => ColorOf(Selected);

        internal BlocksPalette(CanvasScript canvas) => m_Canvas = canvas;
        internal static BlocksPalette Active => App.Scene.ActiveCanvas.BlocksPalette;

        private void Refresh()
        {
            if (m_Frame != Time.frameCount)
            {
                m_Frame = Time.frameCount;
                if (WidgetManager.m_Instance != null && (m_Owner == null || !m_Owner.OwnsBlocksPalette(m_Canvas)))
                    m_Owner = ModelWidget.LayerBlocksModel(m_Canvas);
            }
            var table = (m_Owner != null ? m_Owner.EditableBlocksDocument : Draft)?.materials;
            if (m_Table == table && m_Swatches.Count != 0) return;
            m_Table = table;
            m_Swatches.Clear();
            m_Swatches.AddRange(s_Defaults);
            if (table != null)
            {
                foreach (var entry in table)
                {
                    if (entry.replacesSwatch is int index) m_Swatches[index] = entry;
                    else if (entry.materialId >= 32) m_Swatches.Add(entry);
                }
            }
            SetKey(m_Key);
        }

        private static readonly PeltzerMaterial[] s_Defaults = Enumerable.Range(0, PeltzerMaterial.PaletteSize)
            .Select(i => new PeltzerMaterial(i, PeltzerMaterial.PaletteRgb(i))).ToArray();

        internal IReadOnlyList<PeltzerMaterial> Swatches
        {
            get { Refresh(); return m_Swatches; }
        }

        internal PeltzerMaterial Selected
        {
            get
            {
                if (Choice == BlocksMaterialChoice.Glass) return s_Glass;
                if (Choice == BlocksMaterialChoice.Gem) return s_Gem;
                Refresh();
                return m_Selected;
            }
        }

        private void SetKey(int key)
        {
            // An undo can remove the selected duplicate. Fall back to the layer's
            // white slot instead of creating a material from the ordinary brush.
            m_Selected = m_Swatches.Find(m => (m.replacesSwatch ?? m.materialId) == key)
                ?? m_Swatches[s_DefaultKey];
            m_Key = m_Selected.replacesSwatch ?? m_Selected.materialId;
            m_Revision = ++s_NextRevision;
        }

        internal void Toggle(BlocksMaterialChoice choice)
        {
            Choice = Choice == choice ? BlocksMaterialChoice.Color : choice;
            m_Revision = ++s_NextRevision;
        }

        internal void Sample(PeltzerFile document, Face face)
        {
            int id = face.properties.materialId;
            if (id == PeltzerMaterial.PaletteSize || id == PeltzerMaterial.PaletteSize + 1)
            {
                Choice = id == PeltzerMaterial.PaletteSize ? BlocksMaterialChoice.Glass : BlocksMaterialChoice.Gem;
                m_Revision = ++s_NextRevision;
                return;
            }
            Refresh();
            var sampled = document.materials.Find(m => m.materialId == id);
            var color = BlocksModelImporter.FaceColor(document, face);
            int rgb = (color.r << 16) | (color.g << 8) | color.b;
            // IDs only have meaning inside their owning document. For an unadopted
            // import, match the full finish or copy it to a fresh layer swatch.
            var entry = document == m_Owner?.EditableBlocksDocument
                ? m_Swatches.Find(m => m.materialId == id) : null;
            entry ??= m_Swatches.Find(m => m.color == rgb && m.finish.Equals(sampled?.finish));
            if (entry != null) Select(entry);
            else Edit(color, sampled?.finish, null, duplicate: true);
        }

        internal void Select(PeltzerMaterial entry)
        {
            Choice = BlocksMaterialChoice.Color;
            SetKey(entry.replacesSwatch ?? entry.materialId);
        }

        internal static Color32 ColorOf(PeltzerMaterial entry) =>
            new((byte)(entry.color >> 16), (byte)(entry.color >> 8), (byte)entry.color, 255);

        internal static string EmptyPath(int layer) => $"blocks/layers/{layer}.blocks";

        internal static void LoadEmpty(CanvasScript canvas, SceneFileInfo file, int layer)
        {
            try
            {
                using var stream = file.GetReadStream(EmptyPath(layer));
                if (stream == null) return;
                using var buffer = new MemoryStream();
                stream.CopyTo(buffer);
                var document = BlocksModelImporter.Read(buffer.ToArray());
                if (document.meshes.Count == 0) canvas.BlocksPalette.Draft = document;
            }
            catch (System.Exception ex)
            {
                Debug.LogWarning($"[BlocksPalette] Cannot load layer {layer} palette. {ex.Message}");
            }
        }

        internal static PeltzerFile Empty(PeltzerFile draft = null) =>
            new(new Metadata("", "", ""), 1, draft == null ? new List<PeltzerMaterial>() :
                new List<PeltzerMaterial>(draft.materials), new List<MMesh>());

        // A native .blocks import can become the first editable model on a
        // layer without going through placement or Convert. Keep its native frame.
        internal static PeltzerFile Adopt(PeltzerFile draft, PeltzerFile source)
        {
            var result = new PeltzerFile(source.metadata, source.zoomFactor,
                new List<PeltzerMaterial>(draft.materials), new List<MMesh>(source.meshes));
            var map = BlocksModelImporter.MaterialMap(source, result,
                new HashSet<int>(draft.materials.Select(m => m.materialId)));
            for (int i = 0; i < result.meshes.Count; ++i)
            {
                var mesh = result.meshes[i];
                Dictionary<int, int> changes = null;
                foreach (var face in mesh.GetFaces())
                {
                    int id = map(face);
                    if (id != face.properties.materialId)
                        (changes ??= new Dictionary<int, int>()).Add(face.id, id);
                }
                if (changes != null) result.meshes[i] = mesh.PaintFaces(changes);
            }
            return result;
        }

        internal void Edit(Color32 color, PeltzerFinish? finish, object gesture, bool duplicate = false)
        {
            if (m_Canvas == null || App.Scene.ActiveCanvas != m_Canvas ||
                (!duplicate && Choice != BlocksMaterialChoice.Color)) return;
            m_Frame = -1;
            Refresh();
            if (MultiplayerManager.m_Instance?.State == ConnectionState.IN_ROOM ||
                (m_Owner != null && !m_Owner.CanExtendBlocksModel(m_Canvas))) return;
            var before = m_Owner != null ? m_Owner.EditableBlocksDocument : Draft;
            int rgb = (color.r << 16) | (color.g << 8) | color.b;
            var entry = duplicate ? null : Selected;
            if (entry != null && entry.color == rgb && entry.finish.Equals(finish)) return;
            var after = WithMaterial(before ?? Empty(), entry, rgb, finish, out var updated);
            if (after.materials.Count > SerializationConsts.MAX_MATERIALS_PER_FILE)
            {
                OutputWindowScript.Error(after.SerializationLimitError());
                return;
            }
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new EditPaletteCommand(
                this, m_Owner, before, after, m_Key, updated.replacesSwatch ?? updated.materialId, gesture));
        }

        // Only the first edit of a built-in colour changes face IDs. Subsequent
        // changes share all topology and replace just one immutable table entry.
        internal static PeltzerFile WithMaterial(PeltzerFile source, PeltzerMaterial entry, int rgb,
            PeltzerFinish? finish, out PeltzerMaterial updated)
        {
            var materials = new List<PeltzerMaterial>(source.materials);
            var meshes = source.meshes;
            int id = entry?.materialId ?? -1;
            int index = entry == null ? -1 : materials.FindIndex(m => m.materialId == id);
            int? replaces = entry?.replacesSwatch;
            if (id < 32)
            {
                if (entry != null) replaces = id;
                id = BlocksModelImporter.NextMaterialId(BlocksModelImporter.ReservedMaterialIds(source));
            }
            if (entry != null && entry.materialId != id)
            {
                meshes = new List<MMesh>(source.meshes);
                for (int i = 0; i < meshes.Count; ++i)
                {
                    var faces = meshes[i].GetFaces().Where(f => f.properties.materialId == entry.materialId)
                        .ToDictionary(f => f.id, _ => id);
                    if (faces.Count != 0) meshes[i] = meshes[i].PaintFaces(faces);
                }
            }
            else if (entry != null && !entry.finish.HasValue)
            {
                meshes = new List<MMesh>(source.meshes);
                for (int i = 0; i < meshes.Count; ++i)
                    if (meshes[i].GetFaces().Any(f => f.properties.materialId == id))
                        meshes[i] = meshes[i].WithUpdatedMaterial();
            }
            updated = new PeltzerMaterial(id, rgb, finish) { replacesSwatch = replaces };
            if (index < 0) materials.Add(updated);
            else materials[index] = updated;
            return new PeltzerFile(source.metadata, source.zoomFactor, materials, meshes);
        }

        private sealed class EditPaletteCommand : BaseCommand
        {
            private readonly BlocksPalette m_Palette;
            private readonly ModelWidget m_Widget;
            private readonly PeltzerFile m_Before;
            private readonly int m_OldKey;
            private readonly int m_NewKey;
            private readonly object m_Gesture;
            private PeltzerFile m_After;

            internal EditPaletteCommand(BlocksPalette palette, ModelWidget widget, PeltzerFile before,
                PeltzerFile after, int oldKey, int newKey, object gesture)
            {
                m_Palette = palette;
                m_Widget = widget;
                m_Before = before;
                m_After = after;
                m_OldKey = oldKey;
                m_NewKey = newKey;
                m_Gesture = gesture;
            }

            public override bool NeedsSave => true;
            public override bool IsAvailable => m_Palette.m_Canvas != null &&
                (ReferenceEquals(m_Widget, null) || m_Widget != null);

            public override bool Merge(BaseCommand other)
            {
                if (m_Gesture == null || other is not EditPaletteCommand next || next.m_Gesture != m_Gesture ||
                    next.m_Palette != m_Palette || next.m_Widget != m_Widget || next.m_NewKey != m_NewKey ||
                    next.m_Before != m_After) return base.Merge(other);
                m_After = next.m_After;
                return true;
            }

            protected override void OnRedo() => Apply(m_After, m_NewKey);
            protected override void OnUndo() => Apply(m_Before, m_OldKey);

            private void Apply(PeltzerFile document, int key)
            {
                if (m_Widget != null) m_Widget.SetBlocksDocument(document);
                else m_Palette.Draft = document;
                m_Palette.Choice = BlocksMaterialChoice.Color;
                m_Palette.m_Key = key;
                m_Palette.m_Frame = -1;
                m_Palette.Refresh();
            }
        }
    }
}
