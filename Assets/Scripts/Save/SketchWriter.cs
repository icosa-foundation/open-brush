// Copyright 2020 The Tilt Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

/*
  Binary file format:

  int32 sentinel
  int32 version
  int32 reserved (must be 0)
  [ uint32 size + <size> bytes of additional header data ]

  int32 num_strokes
  num_strokes * {
    int32 brush_index
    float32x4 brush_color
    float32 brush_size
    uint32 stroke_extension_mask
    uint32 controlpoint_extension_mask
    [ int32/float32              for each set bit in stroke_extension_mask &  ffff ]
    [ uint32 size + <size> bytes for each set bit in stroke_extension_mask & ~ffff ]
    int32 num_control_points
    num_control_points * {
      float32x3 position
      float32x4 orientation (quat)
      [ int32/float32 for each set bit in controlpoint_extension_mask ]
    }
  }

 */

using UnityEngine;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using StrokeFlags = TiltBrush.SketchMemoryScript.StrokeFlags;
using ControlPoint = TiltBrush.PointerManager.ControlPoint;

namespace TiltBrush
{

    public static class SketchWriter
    {
        // Extensions-- we use this for stroke and control point extensibility.
        //
        // Each bit in the enum represents an extension ID in [0, 31].
        // At save, we write out the extension ID mask and, grouped at a certain place in the
        // stream, the corresponding blocks of data in ascending order of ID.
        //
        // At load, we iterate through set bits in the mask, consuming each block of data.
        //
        // Data blocks for ControlPointExtension IDs are 4 bytes.
        // Data blocks for StrokeExtension IDs in [0,15] are 4 bytes.
        // Data blocks for StrokeExtension IDs in [16,31] are uint32 length + <length> bytes.

        [Flags]
        public enum StrokeExtension : uint
        {
            MaskSingleWord = 0xffff,
            None = 0,
            Flags = 1 << 0, // uint32, bitfield
            Scale = 1 << 1, // float, 1.0 is nominal
            Group = 1 << 2, // uint32, a value of 0 corresponds to SketchGroupTag.None so in that case,
            // we don't save out the group.
            Seed = 1 << 3, // int32; if not found then you get a random int.
            Layer = 1 << 4, // uint32;
            // uint32, 1-based id of the stroke's symmetry group; 0 means none. The groups
            // and the shared settings of their mirrors are in the trailing symmetry table.
            SymmetryGroup = 1 << 5,
            SymmetryPointerIndex = 1 << 6, // int32, which of the symmetry's pointers drew this
            ControlPointColors = 1 << 16, // Variable-length: Color32[] + ColorControlMode; per-point colors
        }

        [Flags]
        public enum ControlPointExtension : uint
        {
            None = 0,
            Pressure = 1 << 0,  // float, 1.0 is nominal
            Timestamp = 1 << 1, // uint32, milliseconds
        }

        // Symmetry ------------------------------------------------------------------------- //
        //
        // Strokes drawn together by a symmetry mode carry 8 bytes each: the id of their symmetry
        // group and which pointer drew them. The groups reference shared mirrors, each of which
        // stores its settings once in a table after the last stroke. Older readers stop there
        // and ignore it, and skip the two stroke fields as unknown single-word extensions.

        private const uint SYMMETRY_TABLE_SENTINEL = 0x53594d54; // 'SYMT'
        private const int SYMMETRY_TABLE_VERSION = 3;
        private const uint kMaxSymmetrySettingsBytes = 1024 * 1024;
        private const int kMaxSymmetryMirrors = 64 * 1024;

        /// The linked mirrors to save and the settings each has, captured on the main thread
        /// with the stroke copies. A save writes on a background thread after the app has gone
        /// back to normal use, so reading the live mirrors there could pair old stroke positions
        /// with a mirror that has since moved. Settings snapshots are replaced, never changed in
        /// place, so holding references freezes them.
        public sealed class SymmetrySaveState
        {
            internal readonly List<SymmetryMirror> Mirrors = new List<SymmetryMirror>();
            internal readonly Dictionary<SymmetryMirror, SymmetrySettingsSnapshot> Settings =
                new Dictionary<SymmetryMirror, SymmetrySettingsSnapshot>();
            internal SymmetryMirror Active;
            // A whole-sketch save keeps every registered mirror, including ones with no strokes
            // (just created, or all their strokes deleted); a save of selected strokes keeps only
            // the mirrors those strokes use.
            internal bool IncludeUnreferenced;
            internal readonly List<SymmetryMirror> WidgetMirrors = new List<SymmetryMirror>();
            // Write no symmetry table at all: the strokes go out unlinked.
            internal bool Unlinked;

            /// For strokes sent over the network. Linked mirrors aren't supported in multiplayer
            /// (it runs in beginner mode), so remote strokes always arrive unlinked.
            public static SymmetrySaveState None() => new SymmetrySaveState { Unlinked = true };

            public static SymmetrySaveState Capture(bool includeUnreferenced = true)
            {
                var state = new SymmetrySaveState
                {
                    Active = SymmetryMirrors.Active,
                    IncludeUnreferenced = includeUnreferenced,
                };
                foreach (var mirror in SymmetryMirrors.All)
                {
                    state.Mirrors.Add(mirror);
                    state.Settings[mirror] = mirror.Settings;
                }
                return state;
            }
        }

        /// Assigns file-local ids to groups and their shared mirrors. Safe to build on the save
        /// thread: it reads group identity, mirror references and the captured settings, never
        /// mutable membership or live mirror state.
        private class SymmetryTable
        {
            private SymmetrySaveState m_State;
            // Groups by identity, in id order (a group's id is its index + 1).
            private readonly Dictionary<SymmetryStrokeGroup, uint> m_GroupIds =
                new Dictionary<SymmetryStrokeGroup, uint>();
            // Per group, the 1-based index of its mirror in m_Mirrors.
            private readonly List<uint> m_GroupMirrors = new List<uint>();
            // The mirrors the groups were drawn under, by identity, in id order.
            private readonly List<SymmetryMirror> m_Mirrors = new List<SymmetryMirror>();
            private readonly Dictionary<SymmetryMirror, uint> m_MirrorIds =
                new Dictionary<SymmetryMirror, uint>();
            private uint m_ActiveMirrorId;

            /// Returns null if there are no linked mirrors to save and none of the strokes were
            /// drawn with one, in which case nothing extra is written at all. 'state' is captured
            /// on the main thread with the strokes; null captures it now.
            public static SymmetryTable Build(IList<AdjustedMemoryBrushStroke> strokeCopies,
                SymmetrySaveState state)
            {
                state ??= SymmetrySaveState.Capture();
                if (state.Unlinked) { return null; }
                var table = new SymmetryTable { m_State = state };
                if (state.IncludeUnreferenced)
                {
                    foreach (var mirror in state.Mirrors) { table.AddMirror(mirror); }
                }
                foreach (var mirror in state.WidgetMirrors) { table.AddMirror(mirror); }
                foreach (var copy in strokeCopies)
                {
                    var group = copy.strokeData.m_SymmetryGroup;
                    if (group?.Mirror == null) { continue; }
                    table.AddGroup(group);
                }
                if (table.m_Mirrors.Count == 0) { return null; }
                if (state.Active != null)
                {
                    table.m_MirrorIds.TryGetValue(state.Active, out table.m_ActiveMirrorId);
                }
                return table;
            }

            private uint AddGroup(SymmetryStrokeGroup group)
            {
                if (m_GroupIds.TryGetValue(group, out uint id)) { return id; }
                id = (uint)m_GroupMirrors.Count + 1;
                m_GroupIds[group] = id;
                m_GroupMirrors.Add(AddMirror(group.Mirror));
                return id;
            }

            private uint AddMirror(SymmetryMirror mirror)
            {
                if (mirror == null) { return 0; }
                if (m_MirrorIds.TryGetValue(mirror, out uint id)) { return id; }
                id = (uint)m_Mirrors.Count + 1;
                m_MirrorIds[mirror] = id;
                m_Mirrors.Add(mirror);
                return id;
            }

            /// The stroke's group id, or 0 if it wasn't drawn with symmetry.
            public uint GetGroupId(StrokeData stroke)
            {
                var group = stroke.m_SymmetryGroup;
                if (group == null) { return 0; }
                m_GroupIds.TryGetValue(group, out uint id);
                return id;
            }

            public void WriteTable(SketchBinaryWriter writer)
            {
                writer.UInt32(SYMMETRY_TABLE_SENTINEL);
                writer.Int32(SYMMETRY_TABLE_VERSION);
                // Each mirror owns one settings record shared by all its groups.
                writer.Int32(m_Mirrors.Count);
                foreach (var mirror in m_Mirrors)
                {
                    writer.Guid(mirror.Id);
                    var settings = m_State.Settings.TryGetValue(mirror, out var captured)
                        ? captured
                        : mirror.Settings;
                    byte[] data = settings != null
                        ? settings.ToBytes()
                        : System.Array.Empty<byte>();
                    writer.UInt32((uint)data.Length);
                    if (data.Length > 0)
                    {
                        writer.BaseStream.Write(data, 0, data.Length);
                    }
                }
                writer.Int32(m_GroupMirrors.Count);
                foreach (uint mirrorId in m_GroupMirrors)
                {
                    writer.UInt32(mirrorId);
                }
                writer.UInt32(m_ActiveMirrorId);
            }
        }

        /// A stroke's symmetry fields, held until the table at the end of the stream says what
        /// group id 'groupId' refers to.
        private struct PendingSymmetry
        {
            public Stroke stroke;
            public uint groupId;
            public int pointerIndex;
        }

        /// Rebuilds the symmetry groups of freshly-read strokes from the table that follows them.
        /// The groups are new objects, so strokes merged into an existing sketch can't collide
        /// with the groups already in it.
        /// Read even when no stroke was linked: a sketch can hold linked mirrors with no strokes.
        /// An additive load (importing into an open sketch) gives every mirror a fresh identity - reusing an existing one would bind the imported
        /// groups to that mirror's canvas and settings - and leaves the active mirror alone.
        private static void ReadSymmetryTable(Stream stream, List<PendingSymmetry> pending,
            bool additive, IDictionary<Guid, SymmetryMirror> loadedMirrors = null)
        {
            var mirrors = new List<SymmetryMirror>();
            var groupMirrors = new List<uint>();
            uint activeMirrorId = 0;

            var buf = new byte[4];
            if (ReadExactly(stream, buf, 4) &&
                (uint)(buf[0] | buf[1] << 8 | buf[2] << 16 | buf[3] << 24) == SYMMETRY_TABLE_SENTINEL)
            {
                var reader = new SketchBinaryReader(stream);
                int version = reader.Int32();
                if (version == SYMMETRY_TABLE_VERSION)
                {
                    int numMirrors = reader.Int32();
                    if (numMirrors < 0 || numMirrors > kMaxSymmetryMirrors) { return; }
                    for (int i = 0; i < numMirrors; ++i)
                    {
                        Guid mirrorGuid = reader.ReadGuid();
                        uint size = reader.UInt32();
                        if (size == 0 || size > kMaxSymmetrySettingsBytes) { return; }
                        var data = new byte[size];
                        if (!ReadExactly(stream, data, (int)size)) { return; }
                        var mirrorSettings = SymmetrySettingsSnapshot.FromBytes(data);
                        if (mirrorSettings == null) { return; }
                        if (additive || SymmetryMirrors.Get(mirrorGuid) != null)
                        {
                            var fresh = new SymmetryMirror(Guid.NewGuid(), mirrorSettings);
                            if (!additive) { SymmetryMirrors.Register(fresh); }
                            mirrors.Add(fresh);
                        }
                        else
                        {
                            mirrors.Add(SymmetryMirrors.GetOrCreate(mirrorGuid, mirrorSettings));
                        }
                        if (loadedMirrors != null) { loadedMirrors[mirrorGuid] = mirrors[mirrors.Count - 1]; }
                    }
                    int numGroups = reader.Int32();
                    if (numGroups < 0 || numGroups > pending.Count) { return; }
                    for (int i = 0; i < numGroups; ++i)
                    {
                        groupMirrors.Add(reader.UInt32());
                    }
                    activeMirrorId = reader.UInt32();
                }
            }
            JoinPendingGroups(pending, mirrors, groupMirrors, additive);

            // Restore the mirror that was active when saved. None means the sketch was saved
            // with plain symmetry; an additive load keeps whatever is active already.
            if (!additive && SymmetryMirrors.Active == null &&
                activeMirrorId > 0 && activeMirrorId <= mirrors.Count)
            {
                SymmetryMirrors.Active = mirrors[(int)activeMirrorId - 1];
            }
        }

        private static void JoinPendingGroups(List<PendingSymmetry> pending,
            List<SymmetryMirror> mirrors, List<uint> groupMirrors, bool additive)
        {
            if (groupMirrors.Count == 0) { return; }

            uint maxGroupId = 0;
            foreach (var item in pending)
            {
                maxGroupId = Math.Max(maxGroupId, item.groupId);
            }
            if (maxGroupId > groupMirrors.Count)
            {
                Debug.LogWarning("Ignoring out-of-range symmetry group ids");
                return;
            }
            var groups = new SymmetryStrokeGroup[maxGroupId];
            for (uint i = 0; i < maxGroupId; ++i)
            {
                uint mirrorId = groupMirrors[(int)i];
                var groupMirror = (mirrorId > 0 && mirrorId <= mirrors.Count)
                    ? mirrors[(int)mirrorId - 1]
                    : null;
                if (groupMirror == null) { return; }
                groups[i] = new SymmetryStrokeGroup(groupMirror);
            }

            foreach (var item in pending)
            {
                if (item.groupId == 0 || item.groupId > groups.Length) { continue; }
                item.stroke.JoinSymmetryGroup(groups[item.groupId - 1], item.pointerIndex);
            }
            foreach (var group in groups)
            {
                group.CaptureInstances();
                // An imported mirror joins the sketch's list only if strokes came with it.
                if (additive && group.Count > 0) { SymmetryMirrors.Register(group.Mirror); }
            }
        }

        /// Fills buf with exactly count bytes; false if the stream ended first.
        private static bool ReadExactly(Stream stream, byte[] buf, int count)
        {
            int read = 0;
            while (read < count)
            {
                int n = stream.Read(buf, read, count - read);
                if (n <= 0) { return false; }
                read += n;
            }
            return true;
        }

        public struct AdjustedMemoryBrushStroke
        {
            public uint layerIndex;
            public StrokeData strokeData;
            public StrokeFlags adjustedStrokeFlags;

            // If the stroke was sculpted, its vertices and normals are stored here.
            // Empty by default.
            public SculptedGeometryData sculptedGeometryData;
        }

        private const int REQUIRED_SKETCH_VERSION_MIN = 5;
        private const int REQUIRED_SKETCH_VERSION_MAX = 6;
        private static readonly uint SKETCH_SENTINEL = 0xc576a5cd; // introduced at v5
        // 5: added sketch sentinel, explicit version
        // 6: added sculpted geometry after each stroke
        private static readonly int SKETCH_VERSION = 6;

        static public void RuntimeSelfCheck()
        {
            // Sanity-check ControlPoint's self-description; ReadMemory relies on it
            // being correct.
            unsafe
            {
                uint sizeofCP = (uint)sizeof(PointerManager.ControlPoint);
                uint extensionBytes = 4 * CountOnes(PointerManager.ControlPoint.EXTENSIONS);
                System.Diagnostics.Debug.Assert(
                    sizeofCP == sizeof(Vector3) + sizeof(Quaternion) + extensionBytes);
            }
        }

        static uint CountOnes(uint val)
        {
            uint n = 0;
            while (val != 0)
            {
                n += 1;
                val = val & (val - 1);
            }
            return n;
        }

        // Enumerate the active memory list strokes, and return snapshots of the strokes.
        // The snapshots include adjusted stroke flags which take into account the effect
        // of inactive items on grouping.
        public static IEnumerable<AdjustedMemoryBrushStroke> EnumerateAdjustedSnapshots(
            IEnumerable<Stroke> strokes)
        {
            // Example grouping adjustment cases (n = ID, "C"=ContinueGroup, "x" = erased object):
            //     |0  |1C |2C |  =>  |0  |1C |2C |
            //     |0 x|1C |2C |  =>  |1  |2C |
            //     |0  |1Cx|2C |  =>  |0  |2C |
            //     |0  |1Cx|2Cx|  =>  |0  |
            //     |0 x|1Cx|2C |  =>  |2  |
            bool resetGroupContinue = false;
            var canvases = App.Scene.LayerCanvases.ToArray();
            var canvasToIndexMap = new Dictionary<CanvasScript, uint>();
            for (uint index = 0; index < canvases.Length; index++)
            {
                var canvas = canvases[index];
                canvasToIndexMap[canvas] = index;
            }
            foreach (var stroke in strokes)
            {
                AdjustedMemoryBrushStroke snapshot = new AdjustedMemoryBrushStroke();
                snapshot.strokeData = stroke.GetCopyForSaveThread();
                snapshot.adjustedStrokeFlags = stroke.m_Flags;
                if (resetGroupContinue)
                {
                    snapshot.adjustedStrokeFlags &= ~StrokeFlags.IsGroupContinue;
                    resetGroupContinue = false;
                }
                if (stroke.IsGeometryEnabled && stroke.m_MeshIsEdited)
                {
                    int vertStartIndex = stroke.m_BatchSubset.m_StartVertIndex;
                    int vertCount = stroke.m_BatchSubset.m_VertLength;

                    try
                    {
                        stroke.m_BatchSubset.m_ParentBatch.Geometry.EnsureGeometryResident();
                        List<Vector3> vertices = stroke.m_BatchSubset.m_ParentBatch.Geometry
                            .m_Vertices.GetRange(vertStartIndex, vertCount);
                        List<Vector3> normals = stroke.m_BatchSubset.m_ParentBatch.Geometry
                            .m_Normals.GetRange(vertStartIndex, vertCount);
                        snapshot.sculptedGeometryData =
                            new SculptedGeometryData(vertices, normals);
                    }
                    catch
                    {
                        // Shouldn't happen anymore
                        Debug.LogWarning("Orphan batchsubset, skipping");
                    }
                }
                if (stroke.IsGeometryEnabled && stroke.Canvas == App.Scene.SelectionCanvas)
                {
                    if (canvasToIndexMap.ContainsKey(stroke.m_PreviousCanvas))
                    {
                        snapshot.layerIndex = canvasToIndexMap[stroke.m_PreviousCanvas];
                    }
                    else
                    {
                        // Previous canvas has been deleted?
                        snapshot.layerIndex = canvasToIndexMap[App.Scene.ActiveCanvas];
                    }
                    yield return snapshot;
                }
                else if (stroke.IsGeometryEnabled && canvasToIndexMap.ContainsKey(stroke.Canvas))
                {
                    // Don't use the method in SceneScript as they count deleted layers
                    snapshot.layerIndex = canvasToIndexMap[stroke.Canvas];
                    yield return snapshot;
                }
                else if (stroke.IsGeometryEnabled && !canvasToIndexMap.ContainsKey(stroke.Canvas))
                {
                    // This shouldn't happen
                    Debug.Log($"Skipping layerless stroke {stroke.m_BrushGuid}");
                    snapshot.layerIndex = canvasToIndexMap[App.Scene.MainCanvas];
                    yield return snapshot;
                }
                else
                {
                    // Effectively, if the lead stroke of group is inactive (erased), we promote
                    // subsequent strokes to lead until one such stroke is active.
                    resetGroupContinue = !snapshot.adjustedStrokeFlags.HasFlag(StrokeFlags.IsGroupContinue);
                }
            }
        }

        /// Write out sketch memory strokes ordered by initial control point timestamp.
        /// Leaves stream in indeterminate state; caller should Close() upon return.
        /// Output brushList provides mapping from .sketch brush index to GUID.
        /// While writing out the strokes we adjust the stroke flags to take into account the effect
        /// of inactive items on grouping.
        public static void WriteMemory(Stream stream, IList<AdjustedMemoryBrushStroke> strokeCopies,
                                       GroupIdMapping groupIdMapping, out List<Guid> brushList,
                                       SymmetrySaveState symmetryState = null)
        {
            bool allowFastPath = BitConverter.IsLittleEndian;
            var writer = new TiltBrush.SketchBinaryWriter(stream);

            writer.UInt32(SKETCH_SENTINEL);
            writer.Int32(SKETCH_VERSION);
            writer.Int32(0); // reserved for header: must be 0
            // Bump SKETCH_VERSION to >= 6 and remove this comment if non-zero data is written here
            writer.UInt32(0); // additional data size

            var brushMap = new Dictionary<Guid, int>(); // map from GUID to index
            brushList = new List<Guid>();               // GUID's by index

            var symmetryTable = SymmetryTable.Build(strokeCopies, symmetryState);

            // strokes
            writer.Int32(strokeCopies.Count);
            foreach (AdjustedMemoryBrushStroke copy in strokeCopies)
            {
                var stroke = copy.strokeData;
                int brushIndex;
                Guid brushGuid = stroke.m_BrushGuid;
                if (!brushMap.TryGetValue(brushGuid, out brushIndex))
                {
                    brushIndex = brushList.Count;
                    brushMap[brushGuid] = brushIndex;
                    brushList.Add(brushGuid);
                }

                writer.Int32(brushIndex);
                writer.Color(stroke.m_Color);
                writer.Float(stroke.m_BrushSize);
                // Bump SKETCH_VERSION to >= 6 and remove this comment if any
                // length-prefixed stroke extensions are added
                StrokeExtension strokeExtensionMask = StrokeExtension.Flags | StrokeExtension.Seed;
                if (stroke.m_BrushScale != 1) { strokeExtensionMask |= StrokeExtension.Scale; }
                if (stroke.Group != SketchGroupTag.None) { strokeExtensionMask |= StrokeExtension.Group; }
                strokeExtensionMask |= StrokeExtension.Layer;
                if (stroke.m_OverrideColors != null) { strokeExtensionMask |= StrokeExtension.ControlPointColors; }
                uint symmetryGroupId = symmetryTable?.GetGroupId(stroke) ?? 0;
                if (symmetryGroupId != 0)
                {
                    strokeExtensionMask |= StrokeExtension.SymmetryGroup;
                    strokeExtensionMask |= StrokeExtension.SymmetryPointerIndex;
                }

                writer.UInt32((uint)strokeExtensionMask);
                uint controlPointExtensionMask =
                    (uint)(ControlPointExtension.Pressure | ControlPointExtension.Timestamp);
                writer.UInt32(controlPointExtensionMask);

                // Stroke extension fields, in order of appearance in the mask
                writer.UInt32((uint)copy.adjustedStrokeFlags);
                if ((uint)(strokeExtensionMask & StrokeExtension.Scale) != 0)
                {
                    writer.Float(stroke.m_BrushScale);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.Group) != 0)
                {
                    writer.UInt32(groupIdMapping.GetId(stroke.Group));
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.Seed) != 0)
                {
                    writer.Int32(stroke.m_Seed);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.Layer) != 0)
                {
                    writer.UInt32(copy.layerIndex);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.SymmetryGroup) != 0)
                {
                    writer.UInt32(symmetryGroupId);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.SymmetryPointerIndex) != 0)
                {
                    writer.Int32(stroke.m_SymmetryPointerIndex);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.ControlPointColors) != 0)
                {
                    // Write length prefix for variable-length extension, then data
                    // Data: ColorControlMode (UInt32) + array length (Int32) + bitmask (bytes) + non-null Color32 array (UInt32 each)

                    int count = stroke.m_OverrideColors.Count;
                    int bitmaskBytes = (count + 7) / 8; // Round up to nearest byte

                    // Count non-null entries
                    int nonNullCount = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (stroke.m_OverrideColors[i].HasValue) nonNullCount++;
                    }

                    uint dataSize = (uint)(4 + 4 + bitmaskBytes + (nonNullCount * 4));
                    writer.UInt32(dataSize);

                    writer.UInt32((uint)stroke.m_ColorOverrideMode);
                    writer.Int32(count);

                    // Write bitmask (1 bit per entry, 1=non-null, 0=null)
                    byte[] bitmask = new byte[bitmaskBytes];
                    for (int i = 0; i < count; i++)
                    {
                        if (stroke.m_OverrideColors[i].HasValue)
                        {
                            int byteIndex = i / 8;
                            int bitIndex = i % 8;
                            bitmask[byteIndex] |= (byte)(1 << bitIndex);
                        }
                    }
                    writer.BaseStream.Write(bitmask, 0, bitmaskBytes);

                    // Write only non-null colors
                    for (int i = 0; i < count; i++)
                    {
                        if (stroke.m_OverrideColors[i].HasValue)
                        {
                            Color32 c = stroke.m_OverrideColors[i].Value;
                            uint packed = (uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24));
                            writer.UInt32(packed);
                        }
                    }
                }

                // Control points
                writer.Int32(stroke.m_ControlPoints.Length);
                if (allowFastPath && controlPointExtensionMask == ControlPoint.EXTENSIONS)
                {
                    // Fast path: write ControlPoint[] (semi-)directly into the file
                    unsafe
                    {
                        int size = sizeof(ControlPoint) * stroke.m_ControlPoints.Length;
                        fixed (ControlPoint* aPoints = stroke.m_ControlPoints)
                        {
                            writer.Write((IntPtr)aPoints, size);
                        }
                    }
                }
                else
                {
                    for (int j = 0; j < stroke.m_ControlPoints.Length; ++j)
                    {
                        var rControlPoint = stroke.m_ControlPoints[j];
                        writer.Vec3(rControlPoint.m_Pos);
                        writer.Quaternion(rControlPoint.m_Orient);
                        // Control point extension fields, in order of appearance in the mask
                        writer.Float(rControlPoint.m_Pressure);
                        writer.UInt32(rControlPoint.m_TimestampMs);
                    }
                }

                // Sculpted geometry
                if (copy.sculptedGeometryData.vertices != null &&
                    copy.sculptedGeometryData.vertices.Count > 0 &&
                    copy.sculptedGeometryData.normals != null &&
                    copy.sculptedGeometryData.vertices.Count == copy.sculptedGeometryData.normals.Count)
                {
                    // Write the length of the batch subset then save all the vertices.
                    writer.Int32(copy.sculptedGeometryData.vertices.Count);
                    foreach (Vector3 vertex in copy.sculptedGeometryData.vertices)
                    {
                        writer.Vec3(vertex);
                    }

                    writer.Int32(copy.sculptedGeometryData.normals.Count);
                    foreach (Vector3 normal in copy.sculptedGeometryData.normals)
                    {
                        writer.Vec3(normal);
                    }
                }
                else
                {
                    // Just leave a zero to tell the reader to ignore.
                    writer.Int32(0);
                }
            }

            symmetryTable?.WriteTable(writer);
        }

        /// Serializes brush GUIDs directly instead of maintaining an internal mapping or list.
        public static void WriteMemory(Stream stream, IList<AdjustedMemoryBrushStroke> strokeCopies,
                                       GroupIdMapping groupIdMapping,
                                       SymmetrySaveState symmetryState = null)
        {
            bool allowFastPath = BitConverter.IsLittleEndian;
            var writer = new TiltBrush.SketchBinaryWriter(stream);

            writer.UInt32(SKETCH_SENTINEL);
            writer.Int32(SKETCH_VERSION);
            writer.Int32(0); // reserved for header: must be 0
                             // Bump SKETCH_VERSION to >= 6 and remove this comment if non-zero data is written here
            writer.UInt32(0); // additional data size

            var symmetryTable = SymmetryTable.Build(strokeCopies, symmetryState);

            // strokes
            writer.Int32(strokeCopies.Count);
            foreach (AdjustedMemoryBrushStroke copy in strokeCopies)
            {
                var stroke = copy.strokeData;
                Guid brushGuid = stroke.m_BrushGuid;

                writer.Guid(brushGuid);
                writer.Color(stroke.m_Color);
                writer.Float(stroke.m_BrushSize);

                // Determine the stroke extension mask
                StrokeExtension strokeExtensionMask = StrokeExtension.Flags | StrokeExtension.Seed;
                if (stroke.m_BrushScale != 1) { strokeExtensionMask |= StrokeExtension.Scale; }
                if (stroke.Group != SketchGroupTag.None) { strokeExtensionMask |= StrokeExtension.Group; }
                strokeExtensionMask |= StrokeExtension.Layer;
                if (stroke.m_OverrideColors != null) { strokeExtensionMask |= StrokeExtension.ControlPointColors; }
                uint symmetryGroupId = symmetryTable?.GetGroupId(stroke) ?? 0;
                if (symmetryGroupId != 0)
                {
                    strokeExtensionMask |= StrokeExtension.SymmetryGroup;
                    strokeExtensionMask |= StrokeExtension.SymmetryPointerIndex;
                }

                writer.UInt32((uint)strokeExtensionMask);
                uint controlPointExtensionMask =
                    (uint)(ControlPointExtension.Pressure | ControlPointExtension.Timestamp);
                writer.UInt32(controlPointExtensionMask);

                // Stroke extension fields, in order of appearance in the mask
                writer.UInt32((uint)copy.adjustedStrokeFlags);
                if ((uint)(strokeExtensionMask & StrokeExtension.Scale) != 0)
                {
                    writer.Float(stroke.m_BrushScale);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.Group) != 0)
                {
                    writer.UInt32(groupIdMapping.GetId(stroke.Group));
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.Seed) != 0)
                {
                    writer.Int32(stroke.m_Seed);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.Layer) != 0)
                {
                    writer.UInt32(copy.layerIndex);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.SymmetryGroup) != 0)
                {
                    writer.UInt32(symmetryGroupId);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.SymmetryPointerIndex) != 0)
                {
                    writer.Int32(stroke.m_SymmetryPointerIndex);
                }
                if ((uint)(strokeExtensionMask & StrokeExtension.ControlPointColors) != 0)
                {
                    // Write length prefix for variable-length extension, then data
                    // Data: ColorControlMode (UInt32) + array length (Int32) + bitmask (bytes) + non-null Color32 array (UInt32 each)

                    int count = stroke.m_OverrideColors.Count;
                    int bitmaskBytes = (count + 7) / 8; // Round up to nearest byte

                    // Count non-null entries
                    int nonNullCount = 0;
                    for (int i = 0; i < count; i++)
                    {
                        if (stroke.m_OverrideColors[i].HasValue) nonNullCount++;
                    }

                    uint dataSize = (uint)(4 + 4 + bitmaskBytes + (nonNullCount * 4));
                    writer.UInt32(dataSize);

                    writer.UInt32((uint)stroke.m_ColorOverrideMode);
                    writer.Int32(count);

                    // Write bitmask (1 bit per entry, 1=non-null, 0=null)
                    byte[] bitmask = new byte[bitmaskBytes];
                    for (int i = 0; i < count; i++)
                    {
                        if (stroke.m_OverrideColors[i].HasValue)
                        {
                            int byteIndex = i / 8;
                            int bitIndex = i % 8;
                            bitmask[byteIndex] |= (byte)(1 << bitIndex);
                        }
                    }
                    writer.BaseStream.Write(bitmask, 0, bitmaskBytes);

                    // Write only non-null colors
                    for (int i = 0; i < count; i++)
                    {
                        if (stroke.m_OverrideColors[i].HasValue)
                        {
                            Color32 c = stroke.m_OverrideColors[i].Value;
                            uint packed = (uint)(c.r | (c.g << 8) | (c.b << 16) | (c.a << 24));
                            writer.UInt32(packed);
                        }
                    }
                }

                // Control points
                writer.Int32(stroke.m_ControlPoints.Length);
                if (allowFastPath && controlPointExtensionMask == ControlPoint.EXTENSIONS)
                {
                    // Fast path: write ControlPoint[] (semi-)directly into the file
                    unsafe
                    {
                        int size = sizeof(ControlPoint) * stroke.m_ControlPoints.Length;
                        fixed (ControlPoint* aPoints = stroke.m_ControlPoints)
                        {
                            writer.Write((IntPtr)aPoints, size);
                        }
                    }
                }
                else
                {
                    for (int j = 0; j < stroke.m_ControlPoints.Length; ++j)
                    {
                        var rControlPoint = stroke.m_ControlPoints[j];
                        writer.Vec3(rControlPoint.m_Pos);
                        writer.Quaternion(rControlPoint.m_Orient);
                        // Control point extension fields, in order of appearance in the mask
                        writer.Float(rControlPoint.m_Pressure);
                        writer.UInt32(rControlPoint.m_TimestampMs);
                    }
                }
            }

            symmetryTable?.WriteTable(writer);
        }

        /// Leaves stream in indeterminate state; caller should Close() upon return.
        public static bool ReadMemory(Stream stream, Guid[] brushList, bool bAdditive, int targetLayer,
            out bool isLegacy, out Dictionary<int, int> oldGroupToNewGroup, out List<Stroke> strokes,
            IDictionary<Guid, SymmetryMirror> loadedMirrors = null)
        {
            bool allowFastPath = BitConverter.IsLittleEndian;
            // Buffering speeds up fast path ~1.4x, slow path ~2.3x
            var bufferedStream = new BufferedStream(stream, 4096);

            isLegacy = false;
            SketchMemoryScript.m_Instance.ClearRedo();
            uint timestampOffset = 0;
            if (bAdditive)
            {
                // Get the current front brushstroke timestamp and use it as an offset
                try
                {
                    timestampOffset = (uint)(SketchMemoryScript.m_Instance.GetApproximateLatestTimestamp() * 1000);
                }
                catch (InvalidOperationException)
                {
                    timestampOffset = 0;
                }
            }

            if (!bAdditive)
            {
                //clean up old draw'ring
                SketchMemoryScript.m_Instance.ClearMemory();
            }

            // Previously was on in experimental builds only.
            // Maybe investigate making this a user setting?
            if (App.Config.m_ReplaceBrushesOnLoad)
            {
                brushList = brushList.Select(guid => App.Config.GetReplacementBrush(guid)).ToArray();
            }

            oldGroupToNewGroup = new Dictionary<int, int>();
            Queue<SculptedGeometryData> geometryData = new Queue<SculptedGeometryData>();
            // When loading additively we want all strokes on a single new layer;
            strokes = GetStrokes(bufferedStream, brushList, allowFastPath, targetLayer: targetLayer,
                timestampOffset, geometryData, additive: bAdditive, loadedMirrors: loadedMirrors);
            if (strokes == null) { return false; }
            if (geometryData.Count > 0)
            { // if any sculpting modifications have been made
                SketchMemoryScript.m_Instance.m_SavedSculptedGeometry = geometryData;
            }
            // Check that the strokes are in timestamp order.
            uint headMs = uint.MinValue;
            foreach (var stroke in strokes)
            {
                if (stroke.HeadTimestampMs < headMs)
                {
                    strokes.Sort((a, b) => a.HeadTimestampMs.CompareTo(b.HeadTimestampMs));
                    ControllerConsoleScript.m_Instance.AddNewLine("Bad timing data detected. Please re-save.");
                    Debug.LogAssertion("Unsorted timing data in sketch detected. Strokes re-sorted.");
                    break;
                }
                headMs = stroke.HeadTimestampMs;
            }

            QualityControls.m_Instance.AutoAdjustSimplifierLevel(strokes, brushList);
            foreach (var stroke in strokes)
            {
                // Deserialized strokes are expected in timestamp order, yielding aggregate complexity
                // of O(N) to populate the by-time linked list.
                SketchMemoryScript.m_Instance.MemoryListAdd(stroke);
            }

            if (bAdditive)
            {
                GroupManager.MoveStrokesToNewGroups(strokes, oldGroupToNewGroup);
            }
            return true;
        }

        /// Parses a binary file into List of MemoryBrushStroke.
        /// Returns null on parse error.
        public static List<Stroke> GetStrokes(
            Stream stream, Guid[] brushList, bool allowFastPath, int targetLayer, uint timestampOffset,
            Queue<SculptedGeometryData> geometryData, bool squashLayers = false,
            bool additive = false, IDictionary<Guid, SymmetryMirror> loadedMirrors = null)
        {
            var reader = new TiltBrush.SketchBinaryReader(stream);

            uint sentinel = reader.UInt32();
            if (sentinel != SKETCH_SENTINEL)
            {
                Debug.LogFormat("Invalid .tilt: bad sentinel");
                return null;
            }

            if (brushList == null)
            {
                Debug.Log("Invalid .tilt: no brush list");
                return null;
            }

            int version = reader.Int32();
            if (version < REQUIRED_SKETCH_VERSION_MIN ||
                version > REQUIRED_SKETCH_VERSION_MAX)
            {
                Debug.LogFormat("Invalid .tilt: unsupported version {0}", version);
                return null;
            }

            reader.Int32();                    // reserved for header: must be 0
            uint moreHeader = reader.UInt32(); // additional data size
            if (!reader.Skip(moreHeader)) { return null; }

            // strokes
            int iNumMemories = reader.Int32();
            var result = new List<Stroke>();
            var pendingSymmetry = new List<PendingSymmetry>();
            for (int i = 0; i < iNumMemories; ++i)
            {
                var stroke = new Stroke();

                var brushIndex = reader.Int32();
                stroke.m_BrushGuid = (brushIndex < brushList.Length) ?
                    brushList[brushIndex] : Guid.Empty;
                stroke.m_Color = reader.Color();
                stroke.m_BrushSize = reader.Float();
                stroke.m_BrushScale = 1f;
                stroke.m_Seed = 0;

                uint strokeExtensionMask = reader.UInt32();
                uint controlPointExtensionMask = reader.UInt32();
                uint symmetryGroupId = 0;
                int symmetryPointerIndex = -1;

                if ((strokeExtensionMask & (int)StrokeExtension.Seed) == 0)
                {
                    // Backfill for old files saved without seeds.
                    // This is arbitrary but should be determinstic.
                    unchecked
                    {
                        int seed = i;
                        seed = (seed * 397) ^ stroke.m_BrushGuid.GetHashCode();
                        seed = (seed * 397) ^ stroke.m_Color.GetHashCode();
                        seed = (seed * 397) ^ stroke.m_BrushSize.GetHashCode();
                        stroke.m_Seed = seed;
                    }
                }

                // stroke extension fields
                // Iterate through set bits of mask starting from LSB via bit tricks:
                //    isolate lowest set bit: x & ~(x-1)
                //    clear lowest set bit: x & (x-1)
                for (var fields = strokeExtensionMask; fields != 0; fields &= (fields - 1))
                {
                    uint bit = (fields & ~(fields - 1));
                    switch ((StrokeExtension)bit)
                    {
                        case StrokeExtension.None:
                            // cannot happen
                            Debug.Assert(false);
                            break;
                        case StrokeExtension.Flags:
                            stroke.m_Flags = (StrokeFlags)reader.UInt32();
                            break;
                        case StrokeExtension.Scale:
                            stroke.m_BrushScale = reader.Float();
                            break;
                        case StrokeExtension.Group:
                            {
                                UInt32 groupId = reader.UInt32();
                                stroke.Group = App.GroupManager.GetGroupFromId(groupId);
                                break;
                            }
                        case StrokeExtension.Layer:
                            UInt32 layerIndex = reader.UInt32();
                            if (targetLayer != -1)
                            {
                                layerIndex = (uint)targetLayer;
                            }
                            var canvas = App.Scene.GetOrCreateLayer((int)layerIndex);
                            stroke.m_IntendedCanvas = canvas;
                            break;
                        case StrokeExtension.ControlPointColors:
                            {
                                uint dataSize = reader.UInt32(); // Read length prefix for variable-length extension
                                stroke.m_ColorOverrideMode = (ColorOverrideMode)reader.UInt32();
                                int colorCount = reader.Int32();

                                // Read bitmask
                                int bitmaskBytes = (colorCount + 7) / 8;
                                byte[] bitmask = new byte[bitmaskBytes];
                                int bytesRead = reader.BaseStream.Read(bitmask, 0, bitmaskBytes);
                                if (bytesRead != bitmaskBytes) { return null; }

                                // Create list with nulls
                                stroke.m_OverrideColors = new List<Color32?>(new Color32?[colorCount]);

                                // Read non-null colors and place them according to bitmask
                                for (int cpIdx = 0; cpIdx < colorCount; cpIdx++)
                                {
                                    int byteIndex = cpIdx / 8;
                                    int bitIndex = cpIdx % 8;
                                    bool isNonNull = (bitmask[byteIndex] & (1 << bitIndex)) != 0;

                                    if (isNonNull)
                                    {
                                        // Unpack UInt32 into RGBA bytes
                                        uint packed = reader.UInt32();
                                        stroke.m_OverrideColors[cpIdx] = new Color32(
                                            (byte)(packed & 0xFF),
                                            (byte)((packed >> 8) & 0xFF),
                                            (byte)((packed >> 16) & 0xFF),
                                            (byte)((packed >> 24) & 0xFF)
                                        );
                                    }
                                }
                                break;
                            }
                        case StrokeExtension.Seed:
                            stroke.m_Seed = reader.Int32();
                            break;
                        case StrokeExtension.SymmetryGroup:
                            symmetryGroupId = reader.UInt32();
                            break;
                        case StrokeExtension.SymmetryPointerIndex:
                            symmetryPointerIndex = reader.Int32();
                            break;
                        default:
                            {
                                // Skip unknown extension.
                                if ((bit & (uint)StrokeExtension.MaskSingleWord) != 0)
                                {
                                    reader.UInt32();
                                }
                                else
                                {
                                    uint size = reader.UInt32();
                                    if (!reader.Skip(size)) { return null; }
                                }
                                break;
                            }
                    }
                }

                // control points
                int nControlPoints = reader.Int32();
                stroke.m_ControlPoints = new ControlPoint[nControlPoints];
                stroke.m_ControlPointsToDrop = new bool[nControlPoints];

                if (allowFastPath && controlPointExtensionMask == ControlPoint.EXTENSIONS)
                {
                    // Fast path: read (semi-)directly into the ControlPoint[]
                    unsafe
                    {
                        int size = sizeof(PointerManager.ControlPoint) * stroke.m_ControlPoints.Length;
                        fixed (PointerManager.ControlPoint* aPoints = stroke.m_ControlPoints)
                        {
                            if (!reader.ReadInto((IntPtr)aPoints, size))
                            {
                                return null;
                            }
                        }
                    }
                }
                else
                {
                    // Slow path: deserialize field-by-field.
                    for (int j = 0; j < nControlPoints; ++j)
                    {
                        PointerManager.ControlPoint rControlPoint;

                        rControlPoint.m_Pos = reader.Vec3();
                        rControlPoint.m_Orient = reader.Quaternion();

                        // known extension field defaults
                        rControlPoint.m_Pressure = 1.0f;
                        rControlPoint.m_TimestampMs = 0;

                        // control point extension fields
                        for (var fields = controlPointExtensionMask; fields != 0; fields &= (fields - 1))
                        {
                            switch ((ControlPointExtension)(fields & ~(fields - 1)))
                            {
                                case ControlPointExtension.None:
                                    // cannot happen
                                    Debug.Assert(false);
                                    break;
                                case ControlPointExtension.Pressure:
                                    rControlPoint.m_Pressure = reader.Float();
                                    break;
                                case ControlPointExtension.Timestamp:
                                    rControlPoint.m_TimestampMs = reader.UInt32() + timestampOffset;
                                    break;
                                default:
                                    // skip unknown extension
                                    reader.Int32();
                                    break;
                            }
                        }
                        stroke.m_ControlPoints[j] = rControlPoint;
                    }
                }

                // Sculpted geometry was added in sketch version 6.
                if (version >= 6 && geometryData != null)
                {
                    int modifiedVertLength = reader.Int32();

                    if (modifiedVertLength > 0)
                    {
                        stroke.m_MeshIsEdited = true;

                        List<Vector3> verts = new List<Vector3>();

                        for (int _ = 0; _ < modifiedVertLength; _++)
                        {
                            verts.Add(reader.Vec3());
                        }

                        int modifiedNormLength = reader.Int32();

                        List<Vector3> norms = new List<Vector3>();

                        for (int _ = 0; _ < modifiedNormLength; _++)
                        {
                            norms.Add(reader.Vec3());
                        }

                        geometryData.Enqueue(new SculptedGeometryData(verts, norms));
                    }
                }

                if (symmetryGroupId != 0)
                {
                    pendingSymmetry.Add(new PendingSymmetry
                    {
                        stroke = stroke,
                        groupId = symmetryGroupId,
                        pointerIndex = symmetryPointerIndex,
                    });
                }

                // Deserialized strokes are expected in timestamp order, yielding aggregate complexity
                // of O(N) to populate the by-time linked list.
                result.Add(stroke);
            }

            // Reconnect the strokes with the peers their symmetry mode created them alongside.
            ReadSymmetryTable(stream, pendingSymmetry, additive, loadedMirrors);

            return result;
        }

        // Parses a binary stream into List of MemoryBrushStroke the binary need strokes with encoded guids
        public static List<Stroke> GetStrokes(
            Stream stream, bool allowFastPath, bool squashLayers = false)
        {
            var reader = new SketchBinaryReader(stream);

            uint sentinel = reader.UInt32();
            if (sentinel != SKETCH_SENTINEL)
            {
                Debug.LogFormat("Invalid .tilt: bad sentinel");
                return null;
            }

            int version = reader.Int32();
            if (version < REQUIRED_SKETCH_VERSION_MIN ||
                version > REQUIRED_SKETCH_VERSION_MAX)
            {
                Debug.LogFormat("Invalid .tilt: unsupported version {0}", version);
                return null;
            }

            reader.Int32();                    // reserved for header: must be 0
            uint moreHeader = reader.UInt32(); // additional data size
            if (!reader.Skip(moreHeader)) { return null; }

            // strokes
            int iNumMemories = reader.Int32();
            var result = new List<Stroke>();
            var pendingSymmetry = new List<PendingSymmetry>();
            for (int i = 0; i < iNumMemories; ++i)
            {
                var stroke = new Stroke();

                // Read the brush GUID directly from the stream
                stroke.m_BrushGuid = reader.ReadGuid();
                stroke.m_Color = reader.Color();
                stroke.m_BrushSize = reader.Float();
                stroke.m_BrushScale = 1f;
                stroke.m_Seed = 0;

                uint strokeExtensionMask = reader.UInt32();
                uint controlPointExtensionMask = reader.UInt32();
                uint symmetryGroupId = 0;
                int symmetryPointerIndex = -1;

                if ((strokeExtensionMask & (int)StrokeExtension.Seed) == 0)
                {
                    // Backfill for old files saved without seeds.
                    // This is arbitrary but should be determinstic.
                    unchecked
                    {
                        int seed = i;
                        seed = (seed * 397) ^ stroke.m_BrushGuid.GetHashCode();
                        seed = (seed * 397) ^ stroke.m_Color.GetHashCode();
                        seed = (seed * 397) ^ stroke.m_BrushSize.GetHashCode();
                        stroke.m_Seed = seed;
                    }
                }

                // Process stroke extension fields...
                for (var fields = strokeExtensionMask; fields != 0; fields &= (fields - 1))
                {
                    uint bit = (fields & ~(fields - 1));
                    switch ((StrokeExtension)bit)
                    {
                        case StrokeExtension.None:
                            Debug.Assert(false);
                            break;
                        case StrokeExtension.Flags:
                            stroke.m_Flags = (StrokeFlags)reader.UInt32();
                            break;
                        case StrokeExtension.Scale:
                            stroke.m_BrushScale = reader.Float();
                            break;
                        case StrokeExtension.Group:
                            {
                                UInt32 groupId = reader.UInt32();
                                stroke.Group = App.GroupManager.GetGroupFromId(groupId);
                                break;
                            }
                        case StrokeExtension.Layer:
                            UInt32 layerIndex = reader.UInt32();
                            if (squashLayers)
                            {
                                layerIndex = 0;
                            }
                            var canvas = App.Scene.GetOrCreateLayer((int)layerIndex);
                            stroke.m_IntendedCanvas = canvas;
                            break;
                        case StrokeExtension.ControlPointColors:
                            {
                                uint dataSize = reader.UInt32(); // Read length prefix for variable-length extension
                                stroke.m_ColorOverrideMode = (ColorOverrideMode)reader.UInt32();
                                int colorCount = reader.Int32();

                                // Read bitmask
                                int bitmaskBytes = (colorCount + 7) / 8;
                                byte[] bitmask = new byte[bitmaskBytes];
                                int bytesRead = reader.BaseStream.Read(bitmask, 0, bitmaskBytes);
                                if (bytesRead != bitmaskBytes) { return null; }

                                // Create list with nulls
                                stroke.m_OverrideColors = new List<Color32?>(new Color32?[colorCount]);

                                // Read non-null colors and place them according to bitmask
                                for (int cpIdx = 0; cpIdx < colorCount; cpIdx++)
                                {
                                    int byteIndex = cpIdx / 8;
                                    int bitIndex = cpIdx % 8;
                                    bool isNonNull = (bitmask[byteIndex] & (1 << bitIndex)) != 0;

                                    if (isNonNull)
                                    {
                                        // Unpack UInt32 into RGBA bytes
                                        uint packed = reader.UInt32();
                                        stroke.m_OverrideColors[cpIdx] = new Color32(
                                            (byte)(packed & 0xFF),
                                            (byte)((packed >> 8) & 0xFF),
                                            (byte)((packed >> 16) & 0xFF),
                                            (byte)((packed >> 24) & 0xFF)
                                        );
                                    }
                                }
                                break;
                            }
                        case StrokeExtension.Seed:
                            stroke.m_Seed = reader.Int32();
                            break;
                        case StrokeExtension.SymmetryGroup:
                            symmetryGroupId = reader.UInt32();
                            break;
                        case StrokeExtension.SymmetryPointerIndex:
                            symmetryPointerIndex = reader.Int32();
                            break;
                        default:
                            {
                                // Skip unknown extension.
                                if ((bit & (uint)StrokeExtension.MaskSingleWord) != 0)
                                {
                                    reader.UInt32();
                                }
                                else
                                {
                                    uint size = reader.UInt32();
                                    if (!reader.Skip(size)) { return null; }
                                }
                                break;
                            }
                    }
                }

                // Process control points...
                int nControlPoints = reader.Int32();
                stroke.m_ControlPoints = new ControlPoint[nControlPoints];
                stroke.m_ControlPointsToDrop = new bool[nControlPoints];

                if (allowFastPath && controlPointExtensionMask == ControlPoint.EXTENSIONS)
                {
                    unsafe
                    {
                        int size = sizeof(ControlPoint) * stroke.m_ControlPoints.Length;
                        fixed (ControlPoint* aPoints = stroke.m_ControlPoints)
                        {
                            if (!reader.ReadInto((IntPtr)aPoints, size))
                            {
                                return null;
                            }
                        }
                    }
                }
                else
                {
                    for (int j = 0; j < nControlPoints; ++j)
                    {
                        PointerManager.ControlPoint rControlPoint;

                        rControlPoint.m_Pos = reader.Vec3();
                        rControlPoint.m_Orient = reader.Quaternion();

                        rControlPoint.m_Pressure = 1.0f;
                        rControlPoint.m_TimestampMs = 0;

                        for (var fields = controlPointExtensionMask; fields != 0; fields &= (fields - 1))
                        {
                            switch ((ControlPointExtension)(fields & ~(fields - 1)))
                            {
                                case ControlPointExtension.None:
                                    Debug.Assert(false);
                                    break;
                                case ControlPointExtension.Pressure:
                                    rControlPoint.m_Pressure = reader.Float();
                                    break;
                                case ControlPointExtension.Timestamp:
                                    rControlPoint.m_TimestampMs = reader.UInt32();
                                    break;
                                default:
                                    reader.Int32();
                                    break;
                            }
                        }
                        stroke.m_ControlPoints[j] = rControlPoint;
                    }
                }

                if (symmetryGroupId != 0)
                {
                    pendingSymmetry.Add(new PendingSymmetry
                    {
                        stroke = stroke,
                        groupId = symmetryGroupId,
                        pointerIndex = symmetryPointerIndex,
                    });
                }
                result.Add(stroke);
            }

            // Strokes arriving over the network stay unlinked: linked mirrors aren't supported in
            // multiplayer, and the network writer sends no table.
            return result;
        }

    }
}// namespace TiltBrush
