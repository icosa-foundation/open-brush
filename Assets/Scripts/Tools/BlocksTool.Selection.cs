// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System.Collections.Generic;
using System.Linq;
using com.google.apps.peltzer.client.model.core;
using UnityEngine;
using UnityEngine.InputSystem;
using Handle = TiltBrush.TransformHandles.Handle;

namespace TiltBrush
{
    public partial class BlocksTool
    {
        private readonly List<FaceHit> m_Selection = new();
        private bool m_Sweeping;
        // A controller sweep is provisional until trigger release. Keep its pick
        // history out of the sketch command stack, including redo after removing a group.
        private readonly List<(int index, List<FaceHit> picks)> m_SweepSteps = new();
        private int m_SweepCursor;
        private readonly List<FaceHit> m_SuppressedPicks = new();
        // A sweep is confined to one widget. Keep its order in m_Selection,
        // but don't rescan every previous patch when the tip reaches a new one.
        private readonly HashSet<(ModelWidget, (MMesh, Element, int, int))> m_SweptElements = new();

        private readonly List<(Vector3 point, float time)> m_SweepTrail = new();
        private readonly List<Vector3> m_TrailVertices = new();
        private readonly List<int> m_TrailIndices = new();
        private Mesh m_TrailMesh;

        private void DrawSweepTrail(Vector3 tip)
        {
            // Match Open Blocks Selector spacing and lifetime in room coordinates.
            // All dots share one dynamic mesh and the existing target tint material.
            const float spacing = 0.01f * App.METERS_TO_UNITS;
            const float radius = 0.00625f * App.METERS_TO_UNITS;
            const float lifetime = 1f / 1.5f;
            float now = Time.unscaledTime;
            int expired = 0;
            while (expired < m_SweepTrail.Count && now - m_SweepTrail[expired].time >= lifetime) expired++;
            if (expired > 0) m_SweepTrail.RemoveRange(0, expired);
            if (m_SweepTrail.Count == 0 ||
                (tip - m_SweepTrail[m_SweepTrail.Count - 1].point).sqrMagnitude > spacing * spacing)
                m_SweepTrail.Add((tip, now));

            if (m_TrailMesh == null)
            {
                m_TrailMesh = new Mesh { name = "Blocks selection trail" };
                m_TrailMesh.MarkDynamic();
            }
            var camera = App.VrSdk.GetVrCamera().transform;
            var right = camera.right * radius;
            var up = camera.up * radius;
            m_TrailVertices.Clear();
            m_TrailIndices.Clear();
            foreach (var (point, time) in m_SweepTrail)
            {
                float age = (now - time) / lifetime;
                float size = Mathf.Min(age / 0.075f, (1f - age) / 0.925f);
                int i = m_TrailVertices.Count;
                m_TrailVertices.Add(point + up * size);
                m_TrailVertices.Add(point + right * size);
                m_TrailVertices.Add(point - up * size);
                m_TrailVertices.Add(point - right * size);
                m_TrailIndices.Add(i);
                m_TrailIndices.Add(i + 1);
                m_TrailIndices.Add(i + 2);
                m_TrailIndices.Add(i);
                m_TrailIndices.Add(i + 2);
                m_TrailIndices.Add(i + 3);
            }
            m_TrailMesh.Clear();
            m_TrailMesh.SetVertices(m_TrailVertices);
            m_TrailMesh.SetTriangles(m_TrailIndices, 0);
            var tint = new Color(0.1f, 0.9f, 1f, 0.75f);
            m_SurfaceTarget.DrawMesh(m_TrailMesh, Matrix4x4.identity, gameObject.layer, tint);
        }

        private void EndSweep()
        {
            m_SweepTrail.Clear();
            m_Sweeping = false;
            m_SweepSteps.Clear();
            m_SuppressedPicks.Clear();
            m_SweptElements.Clear();
            m_SweepCursor = 0;
        }

        private void RecordSweepStep(int index, int count)
        {
            if (count == 0) return;
            if (m_SweepCursor < m_SweepSteps.Count)
                m_SweepSteps.RemoveRange(m_SweepCursor, m_SweepSteps.Count - m_SweepCursor);
            m_SweepSteps.Add((index, m_Selection.GetRange(index, count)));
            m_SweepCursor++;
        }

        private bool HandleSweepHistory()
        {
            var wand = InputManager.Wand;
            bool undo = wand.IsTrackedObjectValid && wand.GetCommandDown(InputManager.SketchCommands.Undo);
            bool redo = wand.IsTrackedObjectValid && wand.GetCommandDown(InputManager.SketchCommands.Redo);
            if (undo || redo)
            {
                // Releasing the sweep before the wand button must not transfer
                // the held action from selection history to sketch history.
                SketchControlsScript.m_Instance.ConsumeUndoRedoHold(undo, redo);
                if (undo ? m_SweepCursor == 0 : m_SweepCursor == m_SweepSteps.Count) return true;
                InvalidateElementSelection();
                var step = m_SweepSteps[undo ? --m_SweepCursor : m_SweepCursor++];
                if (!undo)
                {
                    if (!AllCurrent(step.picks)) { CancelGesture(); return true; }
                    m_Selection.InsertRange(step.index, step.picks);
                    if (!MeshMode)
                        foreach (var pick in step.picks) m_SweptElements.Add((pick.Widget, ElementKey(pick)));
                }
                else
                {
                    m_Selection.RemoveRange(step.index, step.picks.Count);
                    if (!MeshMode)
                        foreach (var pick in step.picks) m_SweptElements.Remove((pick.Widget, ElementKey(pick)));
                }
                // Only suppress targets from the undone sample that are still
                // under a pointer. Other tips can continue the same sweep.
                if (undo)
                {
                    foreach (var hit in m_SpatialHits)
                    {
                        if (Suppressed(hit)) continue;
                        foreach (var pick in step.picks)
                        {
                            if (!SamePickTarget(hit, pick)) continue;
                            m_SuppressedPicks.Add(hit);
                            break;
                        }
                    }
                }
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Wand, 0.05f);
                return true;
            }

            for (int i = m_SuppressedPicks.Count - 1; i >= 0; --i)
            {
                bool touching = false;
                foreach (var hit in m_SpatialHits)
                    if (SameSweepPick(hit, m_SuppressedPicks[i])) { touching = true; break; }
                if (!touching) m_SuppressedPicks.RemoveAt(i);
            }
            if (m_SuppressedPicks.Count > 0) m_SpatialHits.RemoveAll(Suppressed);
            return m_SpatialHits.Count == 0;
        }

        private bool Suppressed(FaceHit hit)
        {
            foreach (var previous in m_SuppressedPicks)
                if (SameSweepPick(hit, previous)) return true;
            return false;
        }

        private bool SameSweepPick(FaceHit hover, FaceHit previous)
        {
            if (MeshMode) return SameMeshGroup(hover, previous);
            if (SameElement(hover, previous)) return true;
            // A connected pick spans multiple faces. Crossing one of its internal
            // edges after undo must not immediately reselect the patch.
            return m_SelectCoplanar && hover.Kind == Element.Face && previous.Kind == Element.Face &&
                hover.Widget == previous.Widget && hover.Mesh == previous.Mesh &&
                ConnectedRegion(hover).Contains(previous.Face.id);
        }

        private readonly struct VertexContact
        {
            public readonly MMesh Mesh;
            public readonly Element Kind;
            public readonly int Id, End;
            public readonly Vector3 Point, Local;

            public VertexContact(MMesh source, MMesh mesh, Element kind, int id, int end,
                Vector3 point, Vector3 destination)
            {
                Mesh = mesh;
                Kind = kind;
                Id = id;
                End = end;
                Point = point;
                Local = source == mesh ? destination :
                    source.ModelCoordsToMeshCoords(mesh.MeshCoordsToModelCoords(destination));
            }

            public bool SameFeature(MMesh mesh, Element kind, int id, int end) =>
                Mesh == mesh && Kind == kind && Id == id && End == end;
        }

        private VertexContact? m_VertexContact;

        // Vertex IDs are local to a mesh. A contact on another part only aligns the grab.
        private int? WeldVertexId => m_VertexContact is { Kind: Element.Vertex } contact &&
            contact.Mesh == m_Target.Mesh ? contact.Id : (int?)null;
        private bool m_SelectCoplanar;
        private MMesh m_RegionMesh;
        private Face m_RegionSeed;
        private readonly HashSet<int> m_RegionFaces = new();

        private void ToggleCoplanarSelection()
        {
            m_SelectCoplanar = !m_SelectCoplanar;
            if (!m_SelectCoplanar) return;
            InvalidateElementSelection();
            foreach (var item in m_Selection)
                if (item.Kind == Element.Face) m_SweptElements.Add((item.Widget, ElementKey(item)));
            // Expand only the original seeds. Newly appended faces may have slightly different planes.
            int count = m_Selection.Count;
            ModelWidget expandedOn = null;
            for (int i = 0; i < count; i++)
            {
                var hit = m_Selection[i];
                if (hit.Kind != Element.Face || (expandedOn == hit.Widget && CanReuseRegion(hit))) continue;
                ExpandConnected(hit);
                expandedOn = hit.Widget;
            }
            m_SweptElements.Clear();
        }

        private void AddElements()
        {
            foreach (var candidate in m_SpatialHits) Add(candidate);
            if (!m_Sweeping) m_SweptElements.Clear();

            void Add(FaceHit candidate)
            {
                // Keep the first driver, including when multiple tips touch a
                // shared edge or an already expanded coplanar patch.
                if (!m_SweptElements.Add((candidate.Widget, ElementKey(candidate)))) return;
                InvalidateElementSelection();
                m_Selection.Add(candidate);
                if (m_SelectCoplanar && candidate.Kind == Element.Face) ExpandConnected(candidate);
            }
        }

        private void ExpandConnected(FaceHit hit)
        {
            foreach (int id in ConnectedRegion(hit))
            {
                if (!m_SweptElements.Add((hit.Widget, (hit.Mesh, Element.Face, id, id)))) continue;
                var neighbor = hit;
                neighbor.Face = hit.Mesh.GetFace(id);
                m_Selection.Add(neighbor);
            }
        }

        private bool CanReuseRegion(FaceHit hit) =>
            m_RegionMesh == hit.Mesh && (m_RegionSeed == hit.Face ||
                (m_RegionFaces.Contains(hit.Face.id) && MeshMath.SameSelectionPlane(hit.Mesh, m_RegionSeed, hit.Face)));

        private HashSet<int> ConnectedRegion(FaceHit hit)
        {
            if (CanReuseRegion(hit)) return m_RegionFaces;
            m_RegionMesh = hit.Mesh;
            m_RegionSeed = hit.Face;
            MeshMath.FindCoplanarFaces(hit.Mesh, hit.Face, m_RegionFaces);
            return m_RegionFaces;
        }

        private static IEnumerable<int> ElementIds(FaceHit hit)
        {
            var ids = hit.Face.vertexIds;
            if (hit.Kind == Element.Face) return ids;
            int a = ids[hit.Index];
            return hit.Kind == Element.Vertex ? new[] { a } : new[] { a, ids[(hit.Index + 1) % ids.Count] };
        }

        private static (MMesh, Element, int, int) ElementKey(FaceHit hit)
        {
            if (hit.Kind == Element.Face) return (hit.Mesh, hit.Kind, hit.Face.id, hit.Face.id);
            var ids = hit.Face.vertexIds;
            int a = ids[hit.Index];
            int b = hit.Kind == Element.Vertex ? a : ids[(hit.Index + 1) % ids.Count];
            return a <= b ? (hit.Mesh, hit.Kind, a, b) : (hit.Mesh, hit.Kind, b, a);
        }

        private static bool SameElement(FaceHit a, FaceHit b) =>
            a.Widget == b.Widget && a.Face != null && b.Face != null && ElementKey(a) == ElementKey(b);

        private static bool Current(FaceHit hit) => Current(hit, sample: false);

        private static bool Current(FaceHit hit, bool sample)
        {
            if (hit.Part == null || !hit.Part.gameObject.activeInHierarchy ||
                !CanTarget(hit.Widget, App.Scene.ActiveCanvas, sample)) return false;
            var doc = hit.Widget is EditableModelWidget shape ? shape.GetBlocksTopology() :
                hit.Widget.EditableBlocksDocument ?? hit.Widget.Model?.BlocksSource;
            return hit.Matches(doc);
        }

        private static bool SamePartRevision(in FaceHit a, in FaceHit b) =>
            ReferenceEquals(a.Part, b.Part) && ReferenceEquals(a.Widget, b.Widget) &&
            a.Mesh == b.Mesh && a.DocumentIndex == b.DocumentIndex;

        private static bool AllCurrent(List<FaceHit> picks)
        {
            FaceHit previous = default;
            for (int i = 0; i < picks.Count; i++)
            {
                var hit = picks[i];
                if (i > 0 && SamePartRevision(previous, hit)) continue;
                if (!Current(hit)) return false;
                previous = hit;
            }
            return true;
        }

        // A sweep can outlive a world or widget grab. Rebase cached hit points before
        // the next gesture, keeping the original frame fixed once dragging starts.
        private bool RefreshSelectionFrames()
        {
            // Connected picks are contiguous. Check the revision and read the
            // transform once per run, even for a patch of thousands of faces.
            FaceHit previous = default;
            Matrix4x4 frame = default, oldInverse = default;
            bool current = false;
            bool haveInverse = false;
            bool moved = false;
            int kept = 0;
            for (int i = 0; i < m_Selection.Count; i++)
            {
                var hit = m_Selection[i];
                if (i == 0 || !SamePartRevision(previous, hit))
                {
                    haveInverse = false;
                    previous = hit;
                    current = Current(hit);
                    if (current) frame = hit.CurrentFrame;
                }
                if (!current) continue;
                if (!frame.Equals(hit.LocalToWorld))
                {
                    moved = true;
                    if (!haveInverse || !previous.LocalToWorld.Equals(hit.LocalToWorld))
                    {
                        oldInverse = hit.LocalToWorld.inverse;
                        previous = hit;
                        haveInverse = true;
                    }
                    hit.Point = frame.MultiplyPoint3x4(oldInverse.MultiplyPoint3x4(hit.Point));
                    hit.LocalToWorld = frame;
                    m_Selection[kept] = hit;
                }
                else if (kept != i) m_Selection[kept] = hit;
                kept++;
            }
            if (moved || kept != m_Selection.Count) InvalidateElementSelection();
            if (kept == m_Selection.Count) return true;
            m_Selection.RemoveRange(kept, m_Selection.Count - kept);
            return false;
        }

        private readonly List<FaceHit> m_RemovalHits = new();

        private bool SamePickTarget(FaceHit a, FaceHit b) =>
            MeshMode ? SameMeshGroup(a, b) : SameElement(a, b);

        private bool RemoveReleasedPicks(bool desktop, FaceHit hover)
        {
            if (desktop)
            {
                if (hover.Face == null || Keyboard.current?.semicolonKey.wasPressedThisFrame != true) return false;
                m_RemovalHits.Clear();
                m_RemovalHits.Add(hover);
            }
            else
            {
                // The wand trigger also requests snap. Keep only contacts held by
                // the same pointer throughout the press. Starting a drag clears them.
                var wand = InputManager.Wand;
                const InputManager.SketchCommands command = InputManager.SketchCommands.AltActivate;
                if (hover.Face == null || !wand.IsTrackedObjectValid || m_Selection.Count == 0)
                {
                    m_RemovalHits.Clear();
                    return false;
                }
                if (wand.GetCommandDown(command))
                {
                    m_RemovalHits.Clear();
                    m_RemovalHits.AddRange(m_SpatialHits);
                }
                if (m_RemovalHits.Count == 0) return false;
                for (int i = m_RemovalHits.Count - 1; i >= 0; --i)
                {
                    var contact = m_RemovalHits[i];
                    bool held = false;
                    foreach (var hit in m_SpatialHits)
                        if (hit.Pointer == contact.Pointer && SamePickTarget(contact, hit)) { held = true; break; }
                    if (!held) m_RemovalHits.RemoveAt(i);
                }
                if (!wand.GetCommandUp(command))
                {
                    if (!wand.GetCommand(command)) m_RemovalHits.Clear();
                    return false;
                }
            }
            bool changed = m_Selection.RemoveAll(SelectedForRemoval) > 0;
            m_RemovalHits.Clear();
            if (changed)
            {
                if (MeshMode) m_MeshPivotLocal = null;
                else InvalidateElementSelection();
            }
            return changed;

            bool SelectedForRemoval(FaceHit item)
            {
                foreach (var contact in m_RemovalHits)
                    if (SamePickTarget(item, contact)) return true;
                return false;
            }
        }

        private bool PrepareElementGrab(ref FaceHit hit, Vector3 tip, bool desktop)
        {
            bool found = hit.Face != null;
            if (found)
            {
                // An unrelated primary hit must not hide a selected mirror hit.
                foreach (var candidate in m_SpatialHits)
                    foreach (var item in m_Selection)
                    {
                        if (!SameElement(item, candidate)) continue;
                        hit = candidate;
                        return true;
                    }
            }
            if (!desktop && m_Selection.Count > 0)
            {
                if (SelectionContainsTip(tip))
                {
                    // Reshape moves the existing mixed selection. Only Extrude needs a
                    // reference face to choose the direction of a snapped pull.
                    hit = Mode == EditMode.Extrude ? NearestSelectedFace(tip) : m_Selection[0];
                    return true;
                }
                if (found)
                {
                    // A distant hit dismisses the selection without starting a drag.
                    m_Selection.Clear();
                    return false;
                }
            }
            m_Selection.Clear();
            if (!found)
            {
                m_Sweeping = true;
                return false;
            }
            AddElements();
            return true;
        }

        private FaceHit NearestSelectedFace(Vector3 tip)
        {
            var nearest = m_Selection[0];
            float best = float.PositiveInfinity;
            foreach (var item in m_Selection)
            {
                var frame = item.NativeMeshToWorld;
                var point = frame.inverse.MultiplyPoint3x4(tip);
                var face = item.Face;
                var origin = item.Mesh.VertexPositionInMeshCoords(face.vertexIds[0]);
                var projection = point - Vector3.Dot(point - origin, face.normal) * face.normal;
                if (!FaceSubdivision.ContainsPoint(item.Mesh, face, projection))
                    projection = ClosestBoundaryPoint(item.Mesh, face, point);
                var world = frame.MultiplyPoint3x4(projection);
                float distance = (tip - world).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                nearest = item;
                nearest.Point = world;
            }
            return nearest;
        }

        private Bounds? m_ElementBounds;
        private PreviewBatch m_ElementSnapBatch;

        private void InvalidateElementSelection()
        {
            m_ElementBounds = null;
            m_PreviewBatch?.ForgetSelection();
        }

        // Cache in native model space so moving the canvas need not move every
        // selected vertex just to draw the handles.
        private Bounds ElementBounds()
        {
            if (m_ElementBounds.HasValue) return m_ElementBounds.Value;
            var first = m_Selection[0];
            int seed = first.Face.vertexIds[first.Kind == Element.Face ? 0 : first.Index];
            var bounds = new Bounds(first.Mesh.VertexPositionInModelCoords(seed), Vector3.zero);
            // A native import can have a different pose, handedness and size.
            // Measure every selected vertex in the first model's coordinates.
            var worldToFirst = first.NativeModelToWorld.inverse;
            foreach (var item in m_Selection)
                foreach (int id in ElementIds(item))
                    bounds.Encapsulate(item.Widget == first.Widget
                        ? item.Mesh.VertexPositionInModelCoords(id)
                        : worldToFirst.MultiplyPoint3x4(item.Vertex(id)));
            m_ElementBounds = bounds;
            return bounds;
        }

        private bool SelectionContainsTip(Vector3 tip)
        {
            var frame = m_Selection[0].NativeModelToWorld;
            var bounds = ElementBounds();
            // Match Open Blocks' scale-dependent padding in model coordinates.
            float worldScale = frame.MultiplyVector(Vector3.right).magnitude / App.METERS_TO_UNITS;
            bounds.size *= 1f + 0.1f * worldScale;
            // Coplanar selections can have zero thickness. Allow the brush tip to
            // touch the box without requiring the controller to be exactly on it.
            var local = frame.inverse.MultiplyPoint3x4(tip);
            var gap = frame.MultiplyVector(local - bounds.ClosestPoint(local));
            return gap.sqrMagnitude <= TipRadius * TipRadius;
        }

        private void UpdateElements(Ray ray, Quaternion rotation, bool down, bool held, bool desktop, Vector2 delta)
        {
            if (Dragging)
            {
                // BeginSurfacePreview groups the selection by immutable mesh revision.
                foreach (var part in m_PreviewParts)
                {
                    if (Current(part.Hit) && part.SourceRenderer != null) continue;
                    CancelGesture();
                    return;
                }
                UpdateElementDrag(ray, rotation, held, desktop, delta);
                return;
            }
            if (!RefreshSelectionFrames() && m_Sweeping)
            {
                CancelGesture();
                return;
            }
            // Freeze the pointer frames once a drag begins, including handle grabs.
            CollectSymmetry(desktop);
            // Handles only appear after a sweep. A new direct grab still uses the
            // normal element picker, including its vertex weld and face snap rules.
            var handle = Mode == EditMode.Reshape && !desktop && !m_Sweeping && m_Selection.Count > 0
                ? UpdateHandleHover(ray.origin, down,
                    m_Selection[0].NativeModelToWorld.MultiplyPoint3x4(ElementBounds().center))
                : Handle.None;
            if (handle != Handle.None)
            {
                if (down) BeginElementDrag(m_Selection[0], ray.origin, rotation);
                if (m_Outline != null) m_Outline.enabled = false;
                DrawSelected(false);
                return;
            }
            bool found = FindElementTargets(ray, desktop, out var hit);
            if (!down && !held && !m_Sweeping) RemoveReleasedPicks(desktop, found ? hit : default);
            var grab = hit;
            bool direct = m_Selection.Count == 0;
            bool startDrag = down && !m_Sweeping && PrepareElementGrab(ref grab, ray.origin, desktop);
            if (m_Sweeping)
            {
                if (!held) EndSweep();
                else if ((desktop || !HandleSweepHistory()) && found)
                {
                    int first = m_Selection.Count;
                    AddElements();
                    if (!desktop) RecordSweepStep(first, m_Selection.Count - first);
                }
            }
            else if (startDrag) BeginElementDrag(grab, ray.origin, rotation, direct);

            bool overlay = DrawNearbyTopology(ray, desktop, hit);
            if (found && overlay)
            {
                // The selection and invalid-drag previews share the outline material.
                if (m_Outline == null) BeginOutline(0, false);
                m_Outline.enabled = false;
            }
            else if (found) ShowElement(hit, Matrix4x4.identity);
            else if (!desktop) ShowPoint(ray.origin);
            else if (m_Outline != null) m_Outline.enabled = false;
            DrawSelected(false);
            DrawReflectedHits();
        }

        private void BeginElementDrag(FaceHit grab, Vector3 position, Quaternion rotation, bool direct = false)
        {
            if (direct && Mode == EditMode.Reshape && m_Selection.Count > 1 && m_Selection.All(h => h.Kind == Element.Vertex))
                foreach (var hit in m_Selection)
                    m_MirroredContacts.Add((hit.Widget, hit.Mesh, hit.Face.vertexIds[hit.Index]), null);
            m_Target = grab;
            m_StartPosition = position;
            m_StartRotation = rotation;
            m_ProjectFaces = m_GridStep = false;
            m_NormalPull = null;
            BeginSurfacePreview();
        }

        private void DrawElementSnap(Matrix4x4 motion)
        {
            m_ElementSnapBatch ??= new PreviewBatch();
            if (!m_ElementSnapBatch.Begin()) return;
            foreach (var hit in m_Selection)
            {
                var proposed = hit;
                proposed.LocalToWorld = motion * hit.LocalToWorld;
                m_ElementSnapBatch.AddSelection(proposed);
            }
            m_ElementSnapBatch.Flush(gameObject.layer, false);
        }

        private static bool SnapHeld(bool desktop) => desktop
            ? Keyboard.current?.shiftKey.isPressed == true
            : InputManager.Wand.IsTrackedObjectValid &&
                InputManager.Wand.GetCommand(InputManager.SketchCommands.Activate);

        // One step per deflection, re-armed on return to the centre.
        private static Vector2 ReadStick()
        {
            var stick = InputManager.Brush.GetThumbStickValue();
            return stick.sqrMagnitude < 0.09f ? InputManager.Brush.GetPadValue() : stick;
        }

        private Vector2 StickStep(bool desktop)
        {
            if (desktop)
            {
                var keyboard = Keyboard.current;
                if (MeshMode && keyboard != null)
                {
                    if (keyboard.leftBracketKey.wasPressedThisFrame) return Vector2.left;
                    if (keyboard.rightBracketKey.wasPressedThisFrame) return Vector2.right;
                }
                float scroll = Mouse.current?.scroll.ReadValue().y ?? 0;
                return scroll == 0 ? Vector2.zero : Vector2.up * Mathf.Sign(scroll);
            }
            if (m_StickLatched) return Vector2.zero;
            var value = ReadStick();
            if (value.sqrMagnitude < 0.36f) return Vector2.zero;
            m_StickLatched = true;
            return Mathf.Abs(value.y) >= Mathf.Abs(value.x) ? Vector2.up * Mathf.Sign(value.y) :
                Vector2.right * Mathf.Sign(value.x);
        }

        // A held contact gets a slightly larger release radius. An exact hit on
        // another feature still wins, even on very densely spaced vertices.
        private static float ContactScore(float squaredDistance, in VertexContact? retained,
            MMesh mesh, Element kind, int id, int end) =>
            retained.HasValue && retained.Value.SameFeature(mesh, kind, id, end)
                ? squaredDistance / (BlocksSnapPose.ContactRetention * BlocksSnapPose.ContactRetention) : squaredDistance;

        private void FindSurfaceContact(MMesh mesh, List<Face> nearby, FaceHit target, Matrix4x4 frame,
            ref VertexContact? contact,
            Vector3 tip, Vector3 localTip, in VertexContact? retained, ref float edgeDistance, ref float faceDistance)
        {
            var warped = BlocksSnapGeometry.WarpedFaces(mesh);
            var all = mesh.GetFaces().GetEnumerator();
            int next = 0;
            while (nearby == null ? all.MoveNext() : next < nearby.Count)
            {
                var polygon = nearby == null ? all.Current : nearby[next++];
                var ids = polygon.vertexIds;
                if (ids.Count < 3) continue;
                bool incident = false;
                int a = ids[^1];
                for (int i = 0; i < ids.Count; i++)
                {
                    int b = ids[i];
                    if (IsMovingCorner(mesh, a, target) || IsMovingCorner(mesh, b, target)) incident = true;
                    else if (a != b)
                    {
                        // Canonical direction keeps a shared edge stable across both faces.
                        int first = Mathf.Min(a, b), last = Mathf.Max(a, b);
                        var local = ClosestOnEdge(mesh.VertexPositionInMeshCoords(first),
                            mesh.VertexPositionInMeshCoords(last), localTip);
                        var point = frame.MultiplyPoint3x4(local);
                        float distance = ContactScore((point - tip).sqrMagnitude, retained,
                            mesh, Element.Edge, first, last);
                        if (distance < edgeDistance)
                        {
                            edgeDistance = distance;
                            contact = new VertexContact(target.Mesh, mesh,
                                Element.Edge, first, last, point, local);
                        }
                    }
                    a = b;
                }
                if (incident || contact?.Kind == Element.Edge) continue;
                // Only the polygon boundary is an edge. Project onto the actual
                // render triangles for a warped face, never onto its average plane.
                Face[] triangles = null;
                if (warped.Count != 0) warped.TryGetValue(polygon.id, out triangles);
                for (int i = 0; i < (triangles?.Length ?? 1); i++)
                {
                    var face = triangles == null ? polygon : triangles[i];
                    if (face.normal == Vector3.zero) continue;
                    var first = mesh.VertexPositionInMeshCoords(face.vertexIds[0]);
                    var local = localTip - Vector3.Dot(localTip - first, face.normal) * face.normal;
                    var point = frame.MultiplyPoint3x4(local);
                    float distance = ContactScore((point - tip).sqrMagnitude, retained,
                        mesh, Element.Face, polygon.id, polygon.id);
                    if (distance >= faceDistance || !FaceSubdivision.ContainsPoint(mesh, face, local)) continue;
                    faceDistance = distance;
                    contact = new VertexContact(target.Mesh, mesh,
                        Element.Face, polygon.id, polygon.id, point, local);
                }
            }
        }

        private VertexContact? FindVertexContact(FaceHit target, Matrix4x4 modelToWorld, Vector3 translation,
            bool surfaces, VertexContact? retained)
        {
            VertexContact? contact = null;
            int moving = target.Face.vertexIds[target.Index];
            var origin = target.Vertex(moving);
            var tip = origin + translation;
            var inverse = modelToWorld.inverse;
            var modelTip = inverse.MultiplyPoint3x4(tip);
            float reach = retained?.Kind == Element.Vertex ? PickRadius * BlocksSnapPose.ContactRetention : PickRadius;
            var region = TipRegion(modelTip, inverse, reach);
            var document = target.Widget.EditableBlocksDocument ?? target.Widget.Model.BlocksSource;
            float best = PickRadius * PickRadius;
            // Progressively narrower capture regions keep grid snapping accessible.
            const float faceRadius = 0.003f * App.METERS_TO_UNITS;
            float edgeDistance = TipRadius * TipRadius;
            float faceDistance = faceRadius * faceRadius;
            foreach (var mesh in document.meshes)
            {
                if (mesh.faceCount == 0 || !mesh.bounds.Intersects(region)) continue;
                var frame = modelToWorld * mesh.GetTransform();
                var localTip = mesh.ModelCoordsToMeshCoords(modelTip);
                var nearby = NearbyFaces(m_SnapGeometry, mesh, localTip, frame.inverse, reach);
                if (nearby == null)
                {
                    foreach (var vertex in mesh.GetVertices()) Consider(vertex.id, vertex.loc);
                }
                else
                {
                    foreach (var face in nearby)
                    {
                        var ids = face.vertexIds;
                        for (int i = 0; i < ids.Count; i++)
                            Consider(ids[i], mesh.VertexPositionInMeshCoords(ids[i]));
                    }
                }

                if (surfaces && nearby?.Count != 0 && contact?.Kind != Element.Vertex)
                    FindSurfaceContact(mesh, nearby, target, frame, ref contact, tip, localTip,
                        retained, ref edgeDistance, ref faceDistance);

                void Consider(int id, Vector3 position)
                {
                    if (IsMovingCorner(mesh, id, target)) return;
                    var candidate = frame.MultiplyPoint3x4(position);
                    float distance = ContactScore((candidate - tip).sqrMagnitude, retained, mesh, Element.Vertex, id, id);
                    if (distance >= best)
                    {
                        // A coincident point on an earlier part must not mask a
                        // weld on the grabbed mesh. Never weld across parts.
                        if (distance != best || mesh != target.Mesh ||
                            contact is not { Kind: Element.Vertex } previous || previous.Mesh == mesh ||
                            !previous.Point.Equals(candidate)) return;
                    }
                    // Indexed hits come from a face. Avoid materializing a full
                    // reverse table on a dense part just to confirm membership.
                    if (nearby == null && (!mesh.reverseTable.TryGetValue(id, out var faces) || faces.Count == 0)) return;
                    best = distance;
                    contact = new VertexContact(target.Mesh, mesh,
                        Element.Vertex, id, id, candidate, position);
                }
            }
            return contact;
        }

        private Matrix4x4 DragMotion(Ray ray, Quaternion rotation, bool desktop, Vector2 delta, out Quaternion turn)
        {
            Vector3 translation = ray.origin - m_StartPosition;
            turn = rotation.Equals(m_StartRotation) ? Quaternion.identity : rotation * Quaternion.Inverse(m_StartRotation);
            if (desktop)
            {
                var camera = App.VrSdk.GetVrCamera();
                var screen = camera.WorldToScreenPoint(m_Target.Point);
                var step = camera.ScreenToWorldPoint(screen + (Vector3)delta) - camera.ScreenToWorldPoint(screen);
                if (Mode == EditMode.Extrude)
                {
                    m_Pull += delta.y * (camera.ScreenToWorldPoint(screen + Vector3.up) -
                        camera.ScreenToWorldPoint(screen)).magnitude;
                    m_MouseDrag += Vector3.Project(step, camera.transform.right);
                    translation = m_Target.PullVector.normalized * m_Pull + m_MouseDrag;
                }
                else { m_MouseDrag += step; translation = m_MouseDrag; }
                turn = Quaternion.identity;
            }
            m_NormalPull = null;
            var retained = !desktop && m_PreviewValid ? m_VertexContact : null;
            m_VertexContact = null;
            bool snapping = !MeshMode && SnapHeld(desktop);
            m_ProjectFaces = Mode == EditMode.Reshape && snapping;
            float grid = snapping ? WorldGridSize : 0;
            m_GridStep = grid > 0;
            if (snapping)
            {
                turn = Quaternion.identity;
                if (Mode == EditMode.Extrude)
                {
                    // Project before rounding. Rounding XYZ independently can move
                    // an angled face even when the controller slides along it.
                    var normal = m_Target.PullVector.normalized;
                    // A reflected tip can be the only hit. Measure its pull in
                    // its own frame before applying the common normal distance.
                    bool mirrored = m_SymmetryMatrices.Count > 1;
                    if (mirrored && m_Target.Pointer < m_SymmetryMatrices.Count)
                        translation = m_SymmetryMatrices[m_Target.Pointer].MultiplyVector(translation);
                    float distance = MeshReshape.NormalDistance(translation, normal, grid);
                    translation = normal * distance;
                    if (mirrored || m_Selection.Count > 1) m_NormalPull = distance;
                }
                else
                {
                    m_ProjectionChanged = false;
                    bool loose = false;
                    foreach (var part in m_PreviewParts)
                    {
                        m_ProjectionChanged |= part.ProjectFaces(translation, grid);
                        loose |= part.FaceNormals.Count < part.Vertices.Length;
                    }
                    if (loose)
                    {
                        var frame = m_Target.NativeModelToWorld;
                        var axes = BlocksSnapPose.PartAxes(frame);
                        var snapped = axes * BlocksSnapPose.RoundPoint(Quaternion.Inverse(axes) * translation, grid);
                        if (m_Selection.Count == 1 && m_Target.Kind == Element.Vertex)
                        {
                            var symmetry = m_PreviewParts[0].Symmetry;
                            var pointer = symmetry != null && m_Target.Pointer < m_SymmetryMatrices.Count
                                ? m_SymmetryMatrices[m_Target.Pointer] : Matrix4x4.identity;
                            m_VertexContact = FindVertexContact(m_Target, frame, pointer.MultiplyVector(translation),
                                !desktop, retained);
                            if (symmetry != null && m_VertexContact is { } contact && !symmetry.AcceptsSnap(contact.Local))
                                m_VertexContact = null;
                            int id = m_Target.Face.vertexIds[m_Target.Index];
                            translation = m_VertexContact.HasValue
                                ? pointer.inverse.MultiplyVector(m_VertexContact.Value.Point - m_Target.Vertex(id)) : snapped;
                        }
                        else
                        {
                            if (m_MirroredContacts.Count > 0)
                                m_ProjectionChanged |= SnapMirroredVertices(translation);
                            translation = snapped;
                        }
                    }
                    else translation = Vector3.zero;
                }
            }
            // Adding a small delta to a distant controller pivot and subtracting
            // it again loses precision when there is no rotation.
            if (turn.Equals(Quaternion.identity)) return Matrix4x4.Translate(translation);
            Vector3 pivot = desktop ? m_Target.Point : m_StartPosition;
            return Matrix4x4.TRS(pivot + translation, turn, Vector3.one) * Matrix4x4.Translate(-pivot);
        }

        private void UpdateElementDrag(Ray ray, Quaternion rotation, bool held, bool desktop, Vector2 delta)
        {
            // Trigger-up may also drop the snap modifier or move the controller.
            // Commit the last accepted surface the user saw, including its weld.
            if (!held && m_HasHeldSurface)
            {
                CommitSurfacePreview();
                return;
            }
            bool wasValid = m_PreviewValid;
            var previous = wasValid ? m_VertexContact : null;
            var singleVertex = !desktop && held && Mode == EditMode.Reshape &&
                m_Selection.Count == 1 && m_Target.Kind == Element.Vertex ? m_PreviewParts[0] : null;
            bool wasAutoWeld = wasValid && singleVertex != null && singleVertex.AutoWelded;
            Matrix4x4 motion;
            if (m_MeshHandles.Active > Handle.Center)
            {
                motion = ConstrainedHandleMotion(ray.origin, MoveSnapPressure(desktop), !held, out _);
            }
            else
            {
                motion = DragMotion(ray, rotation, desktop, delta, out var turn);
                if (m_MeshHandles.Active == Handle.Center)
                    m_MeshHandleDisplay.Draw(motion.MultiplyPoint3x4(m_MeshHandles.Pivot), turn * m_MeshAxes,
                        MeshScaleAxes, Handle.Center, Handle.None, m_MeshRingNormal, translationOnly: TranslationOnly);
            }
            int previousTaperSteps = m_TaperSteps;
            float taper = 1;
            if (Mode == EditMode.Extrude)
            {
                taper = StepScale(ref m_TaperSteps, StickStep(desktop).y, allowCollapse: true);
                if (taper != 1 && m_SymmetryMatrices.Count <= 1)
                    motion *= ScaleAroundPivot(m_TaperCenter, taper);
            }
            UpdateSurfacePreview(motion, taper, held, desktop ? motion.MultiplyPoint3x4(m_Target.Point) : ray.origin);
            // Signal the transition only. The last accepted pose is still the
            // one that will be committed if the controller releases here.
            if (!desktop && held && wasValid && !m_PreviewValid) SignalRejectedEdit();
            if (!desktop && held && m_PreviewValid && m_TaperSteps != previousTaperSteps)
            {
                // Distinguish a point and a straight extrusion from intermediate taper steps.
                float duration = taper == 0 || taper == 1 ? 0.05f : 0.025f;
                InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, duration);
            }
            if (!desktop && held && m_PreviewValid && m_VertexContact is { } contact)
            {
                ShowPoint(contact.Point, weld: WeldVertexId.HasValue);
                if (!previous.HasValue || !previous.Value.SameFeature(contact.Mesh, contact.Kind, contact.Id, contact.End))
                    InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.025f);
            }
            else if (m_PreviewValid && singleVertex != null && singleVertex.AutoWelded)
            {
                ShowPoint(singleVertex.MovedVertex(singleVertex.Vertices[0]), weld: true);
                if (!wasAutoWeld && !previous.HasValue)
                    InputManager.m_Instance.TriggerHaptics(InputManager.ControllerName.Brush, 0.025f);
            }
        }

        private static bool IsExtrudedCap(MMesh original, Face face)
        {
            // A split cap can acquire new face IDs. Every cap corner is new,
            // while even a triangulated side wall retains a base vertex.
            var ids = face.vertexIds;
            for (int i = 0; i < ids.Count; i++)
                if (original.HasVertex(ids[i])) return false;
            return true;
        }

        private void DrawSelected(bool dragging, bool covered = false)
        {
            if (m_Selection.Count == 0)
            {
                InvalidateElementSelection();
                PreparePreviewLines(0, false);
                return;
            }
            m_PreviewBatch ??= new PreviewBatch();
            if (!dragging && m_PreviewBatch.DrawSelection(m_Selection, gameObject.layer))
            {
                PreparePreviewLines(0, false);
                return;
            }
            bool gpu = dragging && m_PreviewBatch.Begin();
            int index = 0;
            if (dragging && m_PreviewValid && m_VertexContact is { } contact && contact.Kind != Element.Vertex)
            {
                // The contact belongs to the stationary reference. Follow its original
                // loop, including when the moving part's preview has split other faces.
                var frame = m_Target.NativeModelToWorld * contact.Mesh.GetTransform();
                if (contact.Kind == Element.Edge)
                {
                    Segment(frame.MultiplyPoint3x4(contact.Mesh.VertexPositionInMeshCoords(contact.Id)),
                        frame.MultiplyPoint3x4(contact.Mesh.VertexPositionInMeshCoords(contact.End)));
                }
                else
                {
                    var face = contact.Mesh.GetFace(contact.Id);
                    if (gpu) m_PreviewBatch.AddFace(contact.Mesh, face, frame);
                    else Draw(face.vertexIds.Select(id =>
                        frame.MultiplyPoint3x4(contact.Mesh.VertexPositionInMeshCoords(id))), true);
                }
            }
            if (dragging && !covered)
            {
                foreach (var part in m_PreviewParts)
                {
                    if (part.WasHidden) continue;
                    var hit = part.Hit;
                    if (!m_PreviewValid && Mode == EditMode.Extrude)
                    {
                        foreach (int id in part.Faces)
                        {
                            var face = hit.Mesh.GetFace(id);
                            var ids = face.vertexIds;
                            var previous = part.CapPoint(face, ids[ids.Count - 1]);
                            foreach (int vertex in ids)
                            {
                                var point = part.CapPoint(face, vertex);
                                Segment(previous, point);
                                Segment(hit.Vertex(vertex), point);
                                previous = point;
                            }
                        }
                        continue;
                    }
                    if (!m_PreviewValid)
                    {
                        foreach (int id in part.OriginalFaces)
                        {
                            var face = hit.Mesh.GetFace(id);
                            if (gpu) m_PreviewBatch.AddFace(hit.Mesh, face, part.Frame, part);
                            else Draw(face.vertexIds.Select(part.RejectedVertex), true);
                        }
                        continue;
                    }
                    // Resolve split faces and surviving caps against the same revision as the fill.
                    hit.Mesh = part.Accepted ?? hit.Mesh;
                    hit.Kind = Element.Face;
                    if (part.Accepted != null && part.CollapsedCaps != null)
                    {
                        foreach (var (start, end) in part.CollapsedCaps)
                        {
                            if (start == end) Dot(hit.Vertex(start));
                            else Segment(hit.Vertex(start), hit.Vertex(end));
                        }
                    }
                    bool repairedCaps = Mode == EditMode.Extrude && part.Accepted != null && !m_PreviewAllowNoncoplanar;
                    IReadOnlyCollection<int> faces = Mode == EditMode.Extrude && !repairedCaps ? part.Faces :
                        part.Accepted == null ? part.OriginalFaces : part.AffectedFaces;
                    foreach (int id in faces)
                    {
                        if (!hit.Mesh.TryGetFace(id, out hit.Face)) continue;
                        if (repairedCaps && !IsExtrudedCap(part.Hit.Mesh, hit.Face)) continue;
                        if (gpu) m_PreviewBatch.AddSelection(hit);
                        else Draw(hit.Face.vertexIds.Select(hit.Vertex), true);
                    }
                }
            }
            else if (!dragging) foreach (var item in m_Selection)
            {
                var ids = ElementIds(item);
                if (item.Kind == Element.Vertex) Dot(item.Vertex(ids.First()));
                else Draw(ids.Select(item.Vertex), item.Kind == Element.Face);
            }
            if (gpu) m_PreviewBatch.Flush(gameObject.layer, dragging && !m_PreviewValid);
            for (int i = index; i < m_PreviewLines.Count; i++) m_PreviewLines[i].enabled = false;

            void Dot(Vector3 point)
            {
                if (gpu) m_PreviewBatch.AddDot(point);
                else
                {
                    var right = App.VrSdk.GetVrCamera().transform.right * TipRadius;
                    Segment(point - right, point + right);
                }
            }

            void Segment(Vector3 start, Vector3 end)
            {
                if (gpu) m_PreviewBatch.AddSegment(start, end);
                else Draw(new[] { start, end }, false);
            }

            void Draw(IEnumerable<Vector3> points, bool loop)
            {
                if (index >= m_PreviewLines.Count) GrowPreviewLines(index + 1);
                var line = m_PreviewLines[index++];
                var positions = points.ToArray();
                line.enabled = true;
                line.loop = loop;
                line.positionCount = positions.Length;
                line.SetPositions(positions);
            }
        }
    }
}
