// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    public sealed partial class RigLab
    {
        internal event Action SkinChanged;
        internal bool HasSkinSurface => rig != null && !rig.standalone;
        internal bool BoneBinding => rig != null && (rig.strokeSkin != null
            ? rig.strokeSkin.NextMethod == RigStrokeSkin.Method.Bones : rig.standalone != null);
        internal float BoneFalloff
        {
            get => rig?.strokeSkin?.Falloff ?? .5f;
            set { if (rig != null) rig.StrokeSkin.Falloff = Mathf.Clamp01(value); }
        }
        internal bool RigidBinding => rig?.strokeSkin?.NextMethod == RigStrokeSkin.Method.Rigid;
        internal string TargetBone => rig?.Current.label;
        internal int BoundStrokeCount => rig?.strokeSkin?.Count ?? 0;
        internal bool CharacterVisible => rig?.strokeSkin?.Hidden != true;
        internal bool BonesVisible => rig?.ShowBones == true;

        internal void SetBonesVisible(bool visible)
        {
            if (rig == null || rig.ShowBones == visible) return;
            rig.ShowBones = visible;
            NotifySkinChanged();
        }

        internal void NotifySkinChanged()
        {
            SkinChanged?.Invoke();
        }

        internal bool PickingBone { get; private set; }
        bool showBindingTarget;
        int candidateBone = -1;

        internal void ToggleBonePick()
        {
            if (PickingBone) { EndBonePick(); return; }
            if (!RigidBinding || !rig.Live) return;
            CancelStrokePick();
            // Reuse the active selection sphere. Disabling SelectionTool ends its selection.
            var tools = SketchSurfacePanel.m_Instance;
            tools.EnableSpecificTool(BaseTool.ToolType.SelectionTool);
            if (tools.ActiveToolType != BaseTool.ToolType.SelectionTool) return;
            tools.EatToolsInput();
            PickingBone = true;
            NotifySkinChanged();
        }

        internal void UpdateBonePick(Vector3 center, float size, bool confirm)
        {
            if (!RigidBinding || !rig.Live) { EndBonePick(); return; }
            candidateBone = size > 0 ? NearestBone(center, center, size) : -1;
            if (!confirm || candidateBone < 0) return;
            int joint = candidateBone;
            PickingBone = false;
            candidateBone = -1;
            showBindingTarget = true;
            SelectJoint(joint);
        }

        internal void EndBonePick()
        {
            if (!PickingBone && !showBindingTarget) return;
            PickingBone = showBindingTarget = false;
            candidateBone = -1;
            NotifySkinChanged();
        }

        internal void ChangeBindingMethod(int direction)
        {
            if (rig == null || !rig.Live) return;
            EndBonePick();
            var skin = rig.StrokeSkin;
            int count = Enum.GetValues(typeof(RigStrokeSkin.Method)).Length;
            do
            {
                skin.NextMethod = (RigStrokeSkin.Method)(((int)skin.NextMethod + direction + count) % count);
            } while (!HasSkinSurface && skin.NextMethod == RigStrokeSkin.Method.Surface);
            NotifySkinChanged();
        }

        internal void UseRestPose() => RunSkinAction(skin => skin.RestPose());
        internal void BindSelectedStrokes() => RunSkinAction(skin =>
        {
            skin.BindSelection();
            EndBonePick();
        });
        internal void UnbindStrokes()
        {
            CancelStrokePick();
            RunSkinAction(skin => skin.UnbindAll());
        }

        internal void SetCharacterVisible(bool visible)
        {
            if (visible != CharacterVisible) RunSkinAction(skin => skin.ToggleModel());
        }

        void RunSkinAction(Action<RigStrokeSkin> action)
        {
            if (rig == null || !rig.Live) return;
            try
            {
                CheckPoseEdits();
                action(rig.StrokeSkin);
                CheckPoseEdits();
            }
            catch (Exception e)
            {
                BookNotice(e.Message);
                Debug.LogWarning($"[RigStrokeSkin] {e}");
            }
        }
    }

    internal sealed partial class RigModel
    {
        internal RigStrokeSkin strokeSkin;
        internal RigStrokeSkin StrokeSkin => strokeSkin ??= new RigStrokeSkin(this);
    }

    internal sealed partial class RigStrokeSkin
    {
        internal enum Method { Surface, Rigid, Bones }
        internal float Falloff { get; set; } = .5f;
        internal Method NextMethod { get; set; }

        readonly RigModel rig;
        HashSet<Transform> deformingBones;
        Transform Root => rig.widget.ExportModelRoot;
        readonly List<Binding> bindings = new List<Binding>();
        readonly List<Renderer> hiddenRenderers = new List<Renderer>();
        bool pending;
        internal bool Hidden { get; private set; }
        internal int Count => bindings.Sum(b => b.strokes?.Length ?? 0);
        internal bool HasState => Hidden || bindings.Count != 0;

        // One bind operation can contain several brush batches on the same canvas.
        sealed class Binding
        {
            public SketchGroupTag id;
            public TrTransform modelFromCanvas;
            public float? boneFalloff;
            public int joint = -1;
            public Matrix4x4 boneFromModel;
            public Stroke[] strokes;
            public readonly List<BoundBatch> batches = new List<BoundBatch>();

            public Binding WithStrokes(SketchGroupTag newId, Stroke[] sources) => new Binding
            {
                id = newId, strokes = sources, modelFromCanvas = modelFromCanvas,
                joint = joint, boneFromModel = boneFromModel, boneFalloff = boneFalloff
            };
        }

        internal RigStrokeSkin(RigModel rig)
        {
            this.rig = rig;
            if (rig.standalone) NextMethod = Method.Bones;
            rig.widget.BoundPaint = this;
        }

        internal void MoveToLayer(CanvasScript canvas)
        {
            // Selection is temporary. The hidden geometry must not become selected
            // or receive the selection transform a second time.
            if (!canvas || canvas == App.Scene.SelectionCanvas || pending) return;
            foreach (var group in bindings)
                foreach (var stroke in group.strokes)
                {
                    if (stroke.Canvas == canvas) continue;
                    // Keep the numeric coordinates used by modelFromCanvas. SetParent
                    // copies batch indices, so make the source readable during the move.
                    HideSource(stroke, false);
                    try { stroke.SetParent(canvas); }
                    finally { HideSource(stroke, true); }
                }
        }

        void Changed()
        {
            if (RigLab.Instance) RigLab.Instance.NotifySkinChanged();
        }

        void SetHidden(bool hide)
        {
            if (hide == Hidden) return;
            if (hide)
            {
                foreach (var renderer in rig.skins.Cast<Renderer>().Concat(Root.GetComponentsInChildren<MeshRenderer>(true)))
                {
                    if (!renderer || renderer.forceRenderingOff) continue;
                    hiddenRenderers.Add(renderer);
                    renderer.forceRenderingOff = true;
                }
            }
            else
            {
                foreach (var renderer in hiddenRenderers)
                    if (renderer) renderer.forceRenderingOff = false;
                hiddenRenderers.Clear();
            }
            Hidden = hide;
            Changed();
        }

        sealed class VisibilityCommand : BaseCommand
        {
            readonly RigStrokeSkin skin;
            readonly bool hide;
            public VisibilityCommand(RigStrokeSkin skin) { this.skin = skin; hide = !skin.Hidden; }
            public override bool NeedsSave => true;
            protected override void OnRedo() => skin.SetHidden(hide);
            protected override void OnUndo() => skin.SetHidden(!hide);
        }

        internal void ToggleModel() =>
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new VisibilityCommand(this));

        // Reconstruct the authored rest transforms even when discovery happened mid-animation.
        // A renderer can list the entire skeleton, including helpers that never deform
        // a vertex. Bone indices are local to each renderer, so combine by transform.
        static HashSet<Transform> FindDeformingBones(SkinnedMeshRenderer[] skins)
        {
            var result = new HashSet<Transform>();
            foreach (var skin in skins)
            {
                if (!skin || !skin.sharedMesh || !skin.sharedMesh.isReadable) continue;
                var palette = skin.bones;
                var used = new bool[palette.Length];
                foreach (var weight in skin.sharedMesh.GetAllBoneWeights())
                {
                    if (weight.weight > 0 && (uint)weight.boneIndex < (uint)used.Length)
                        used[weight.boneIndex] = true;
                }
                for (int i = 0; i < used.Length; ++i)
                    if (used[i] && palette[i]) result.Add(palette[i]);
            }
            return result;
        }

        // Keep the bind pose in model space. Extracting rotations from world
        // matrices loses the distinction between a mirrored widget and a rotated bone.
        Dictionary<Transform, Matrix4x4> RestTransforms()
        {
            var rest = new Dictionary<Transform, Matrix4x4>();
            if (rig.standalone)
            {
                rig.standalone.GetRestTransforms(rest);
                return rest;
            }
            foreach (var skin in rig.skins)
            {
                if (!skin || !skin.sharedMesh || !skin.sharedMesh.isReadable) continue;
                var bones = skin.bones;
                var bind = skin.sharedMesh.bindposes;
                var modelFromMesh = RigSkinSurface.ModelFromMesh(Root, skin);
                for (int i = 0; i < Mathf.Min(bones.Length, bind.Length); ++i)
                    if (bones[i]) rest.TryAdd(bones[i], modelFromMesh * bind[i].inverse);
            }
            if (rest.Count == 0) throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_NO_SURFACE"));
            return rest;
        }

        internal void RestPose()
        {
            var rest = RestTransforms();
            rig.Playback.HoldPose();
            rig.WindOn = false;
            rig.ResetAll();
            foreach (var joint in rig.joints)
                if (rest.TryGetValue(joint.bone, out var matrix))
                    joint.bone.SetPositionAndRotation(Root.TransformPoint(matrix.GetColumn(3)),
                        Root.rotation * matrix.rotation);
            rig.FreezeNative();
            rig.ResetMotion();
            Changed();
        }

        static bool Supported(Stroke stroke)
        {
            if (!stroke.IsGeometryEnabled) return false;
            if (stroke.m_Type == Stroke.Type.BatchedBrushStroke)
                return stroke.m_BatchSubset.m_VertLength > 0 && stroke.m_BatchSubset.m_nTriIndex > 0;

            var mesh = stroke.m_Object.GetComponent<MeshFilter>()?.sharedMesh;
            return mesh && mesh.isReadable && mesh.vertexCount > 0 && mesh.subMeshCount == 1 &&
                mesh.GetTopology(0) == MeshTopology.Triangles && mesh.GetIndexCount(0) > 0 &&
                stroke.m_Object.GetComponent<MeshRenderer>();
        }

        void HideSource(Stroke stroke, bool hide)
        {
            var subset = stroke.m_BatchSubset;
            if (subset != null && subset.m_ParentBatch)
            {
                if (hide) subset.m_ParentBatch.DisableSubset(subset);
                else subset.m_ParentBatch.EnableSubset(subset);
            }
            else if (stroke.m_Object)
            {
                stroke.m_Object.GetComponent<BaseBrushScript>().HideBrush(hide);
            }
            stroke.SkinOwner = hide ? rig.widget : null;
        }

        internal void BindSelection()
        {
            var selection = SelectionManager.m_Instance;
            var strokes = selection.SelectedStrokes.Where(Supported).ToArray();
            if (strokes.Length == 0)
                throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_SELECT"));
            if (NextMethod != Method.Rigid)
            {
                var rest = RestTransforms();
                if (rig.Running || rig.WindOn || rest.Any(pair =>
                    (Root.InverseTransformPoint(pair.Key.position) - (Vector3)pair.Value.GetColumn(3)).sqrMagnitude > 1e-6f ||
                    Quaternion.Angle(pair.Key.rotation, Root.rotation * pair.Value.rotation) > .25f))
                    throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_REST_FIRST"));
            }

            // End selection before copying geometry so its transform is baked into the source canvas.
            var command = new BindCommand(this, strokes, selection.CreateEndSelectionCommand());
            command.Redo();
            SketchMemoryScript.m_Instance.RecordCommand(command);
        }

        internal void CopyTo(RigStrokeSkin target)
        {
            var memory = SketchMemoryScript.m_Instance;
            var copies = new List<Stroke>();
            var groups = new Dictionary<SketchGroupTag, SketchGroupTag>();
            Stroke DuplicateSource(Stroke source)
            {
                // Disabled batch subsets have zeroed triangle indices. Restore them only
                // for the synchronous geometry copy, even if duplication throws.
                HideSource(source, false);
                Stroke copy;
                try { copy = memory.DuplicateStroke(source, source.Canvas, null); }
                finally { HideSource(source, true); }
                copies.Add(copy);
                if (source.Group != SketchGroupTag.None)
                {
                    if (!groups.TryGetValue(source.Group, out var id))
                        groups[source.Group] = id = App.GroupManager.NewUnusedGroup();
                    copy.Group = id;
                }
                return copy;
            }

            try
            {
                target.SetHidden(Hidden);
                var cloned = bindings.Select(group => group.WithStrokes(
                    App.GroupManager.NewUnusedGroup(), group.strokes.Select(DuplicateSource).ToArray()));
                target.Add(cloned.ToArray());
            }
            catch
            {
                foreach (var copy in copies)
                {
                    if (copy.Group != SketchGroupTag.None) copy.Group = SketchGroupTag.None;
                    memory.RemoveMemoryObject(copy);
                    copy.DestroyStroke();
                }
                throw;
            }
        }

        internal void UnbindAll()
        {
            if (bindings.Count == 0 || pending) return;
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new BindCommand(this));
        }

        sealed class BindCommand : BaseCommand
        {
            readonly RigStrokeSkin skin;
            readonly BaseCommand deselect;
            readonly Stroke[] selection;
            CanvasScript[] sourceLayers;
            Binding[] groups;
            public override bool NeedsSave => true;

            public BindCommand(RigStrokeSkin skin, Stroke[] strokes, BaseCommand deselect)
            {
                this.skin = skin;
                selection = strokes;
                this.deselect = deselect;
            }

            public BindCommand(RigStrokeSkin skin)
            {
                this.skin = skin;
                groups = skin.bindings.ToArray();
            }

            protected override void OnRedo()
            {
                if (deselect == null) { skin.Remove(groups); return; }
                deselect.Redo();
                try
                {
                    int joint = skin.NextMethod == Method.Rigid ? skin.rig.Selected : -1;
                    groups ??= selection.GroupBy(s => s.Canvas).Select(group => new Binding
                    {
                        id = App.GroupManager.NewUnusedGroup(),
                        modelFromCanvas = TrTransform.FromMatrix4x4(
                            skin.Root.worldToLocalMatrix * group.Key.transform.localToWorldMatrix),
                        joint = joint,
                        boneFalloff = skin.NextMethod == Method.Bones ? skin.Falloff : (float?)null,
                        boneFromModel = joint < 0 ? Matrix4x4.identity :
                            skin.rig.joints[joint].bone.worldToLocalMatrix * skin.Root.localToWorldMatrix,
                        strokes = group.ToArray()
                    }).ToArray();
                    sourceLayers ??= groups.Select(group => group.strokes[0].Canvas).ToArray();
                    skin.Add(groups);
                }
                catch
                {
                    deselect.Undo();
                    throw;
                }
            }

            protected override void OnUndo()
            {
                if (deselect == null) { skin.Add(groups); return; }
                skin.Remove(groups);
                for (int i = 0; i < groups.Length; ++i)
                    foreach (var stroke in groups[i].strokes)
                        stroke.SetParent(sourceLayers[i]);
                deselect.Undo();
            }

            protected override void OnDispose() => deselect?.Dispose();
        }

        void Add(Binding[] groups)
        {
            RigSkinSurface surface = null;
            RigBoneWeights proximity = null;
            try
            {
                foreach (var group in groups)
                {
                    if (group.strokes.Any(s => !Supported(s)))
                        throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_SELECT"));
                    if (group.boneFalloff.HasValue)
                    {
                        if (!rig.standalone) deformingBones ??= FindDeformingBones(rig.skins);
                        proximity ??= new RigBoneWeights(rig.joints, RestTransforms(), deformingBones);
                    }
                    else if (group.joint < 0)
                        surface ??= new RigSkinSurface(Root, rig.skins);
                    foreach (var source in group.strokes.GroupBy(s => s.m_Object ?? s.m_BatchSubset.m_ParentBatch.gameObject))
                        BuildBatch(group, source.Key, source, surface, proximity);
                }
            }
            catch
            {
                foreach (var group in groups) ClearMeshes(group);
                throw;
            }
            // Preserve the coordinates used by modelFromCanvas. The source travels
            // on the character's layer even if it was drawn on another layer.
            var layer = rig.widget.Canvas;
            if (layer == App.Scene.SelectionCanvas) layer = rig.widget.m_PreviousCanvas;
            foreach (var group in groups)
            {
                foreach (var stroke in group.strokes)
                {
                    if (layer && stroke.Canvas != layer) stroke.SetParent(layer);
                    HideSource(stroke, true);
                    stroke.SkinBinding = group.id;
                    stroke.InvalidateCopy();
                }
                bindings.Add(group);
            }
            Changed();
        }

        void BuildBatch(Binding group, GameObject source, IEnumerable<Stroke> strokes,
            RigSkinSurface surface, RigBoneWeights proximity)
        {
            var pool = GeometryPool.Allocate();
            var first = strokes.First();
            var brush = BrushCatalog.m_Instance.GetBrush(first.m_BrushGuid);
            var mesh = new Mesh { name = $"Bound {brush.m_DurableName}" };
            var go = new GameObject(mesh.name) { layer = Root.gameObject.layer };
            go.transform.SetParent(Root, false);
            var renderer = go.AddComponent<SkinnedMeshRenderer>();
            var garment = go.AddComponent<RigGarmentMesh>();
            garment.owned = mesh;
            garment.brush = brush;
            var batch = new BoundBatch(renderer);
            group.batches.Add(batch);
            try
            {
                pool.Layout = first.m_BatchSubset?.m_ParentBatch.Geometry.Layout ?? brush.VertexLayout;
                foreach (var stroke in strokes)
                {
                    if (!pool.Append(stroke))
                        throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_SELECT"));
                    batch.ranges.Add((pool.NumTriIndices, stroke));
                }
                pool.ApplyTransform(group.modelFromCanvas, 0, pool.NumVerts);
                pool.CopyToMesh(mesh);
                var weights = new BoneWeight[pool.m_Vertices.Count];
                Transform[] bones;
                if (group.joint >= 0)
                {
                    bones = new[] { rig.joints[group.joint].bone };
                    mesh.bindposes = new[] { group.boneFromModel };
                    Array.Fill(weights, new BoneWeight { weight0 = 1 });
                }
                else if (group.boneFalloff is float falloff)
                {
                    bones = proximity.bones;
                    mesh.bindposes = proximity.bindposes;
                    for (int i = 0; i < weights.Length; ++i)
                        weights[i] = proximity.Sample(pool.m_Vertices[i], falloff);
                }
                else
                {
                    bones = surface.bones;
                    mesh.bindposes = surface.bindposes;
                    for (int i = 0; i < weights.Length; ++i)
                        weights[i] = surface.Sample(pool.m_Vertices[i]);
                }
                mesh.boneWeights = weights;
                mesh.RecalculateBounds();
                renderer.sharedMesh = mesh;
                renderer.bones = bones;
                renderer.rootBone = Root;
                renderer.sharedMaterials = source.GetComponent<MeshRenderer>().sharedMaterials;
                var bounds = mesh.bounds;
                foreach (var bone in bones)
                    if (bone) bounds.Encapsulate(Root.InverseTransformPoint(bone.position));
                bounds.Expand(bounds.size.magnitude);
                renderer.localBounds = bounds;
            }
            finally { GeometryPool.Free(pool); }
        }

        static void ClearMeshes(Binding group)
        {
            foreach (var batch in group.batches)
            {
                var renderer = batch.renderer;
                if (!renderer) continue;
                renderer.enabled = false;
                Object.Destroy(renderer.gameObject);
            }
            group.batches.Clear();
        }

        void Remove(Binding[] groups)
        {
            foreach (var group in groups)
            {
                ClearMeshes(group);
                if (group.strokes != null)
                    foreach (var stroke in group.strokes)
                    {
                        if (stroke.SkinOwner) HideSource(stroke, false);
                        stroke.SkinBinding = SketchGroupTag.None;
                        stroke.InvalidateCopy();
                    }
                bindings.Remove(group);
            }
            Changed();
        }

        internal void Detach()
        {
            if (rig.widget && rig.widget.BoundPaint == this) rig.widget.BoundPaint = null;
            SetHidden(false);
            Remove(bindings.ToArray());
        }

        internal JObject Save(GroupIdMapping groups)
        {
            var list = new JArray();
            foreach (var group in bindings)
            {
                var xf = group.modelFromCanvas;
                var t = xf.translation;
                var q = xf.rotation;
                var item = new JObject
                {
                    ["id"] = groups.GetId(group.id),
                    ["transform"] = new JArray(t.x, t.y, t.z, q.x, q.y, q.z, q.w, xf.scale)
                };
                if (group.joint >= 0)
                {
                    item["joint"] = group.joint;
                    item["bone"] = rig.joints[group.joint].bone.name;
                    item["boneFromModel"] = new JArray(Enumerable.Range(0, 16).Select(i => group.boneFromModel[i]));
                }
                if (group.boneFalloff is float falloff) item["boneFalloff"] = falloff;
                list.Add(item);
            }
            return new JObject { ["hidden"] = Hidden, ["bindings"] = list };
        }

        internal void Restore(JObject data)
        {
            var seen = new HashSet<SketchGroupTag>();
            foreach (var item in (JArray)data["bindings"])
            {
                var id = App.GroupManager.GetGroupFromId((uint)item["id"]);
                var v = item["transform"].ToObject<float[]>();
                if (id == SketchGroupTag.None || !seen.Add(id) || v.Length != 8 ||
                    v.Any(x => float.IsNaN(x) || float.IsInfinity(x)) || v[7] == 0) continue;
                var group = new Binding
                {
                    id = id, modelFromCanvas = TrTransform.TRS(
                    new Vector3(v[0], v[1], v[2]), new Quaternion(v[3], v[4], v[5], v[6]), v[7])
                };
                if (item["joint"] != null)
                {
                    int joint = (int)item["joint"];
                    var matrix = item["boneFromModel"]?.ToObject<float[]>();
                    if (joint < 0 || joint >= rig.joints.Count ||
                        rig.joints[joint].bone.name != (string)item["bone"] ||
                        matrix == null || matrix.Length != 16 ||
                        matrix.Any(x => float.IsNaN(x) || float.IsInfinity(x))) continue;
                    group.joint = joint;
                    for (int i = 0; i < 16; ++i) group.boneFromModel[i] = matrix[i];
                }
                else if (item["boneFalloff"] != null)
                {
                    float falloff = (float)item["boneFalloff"];
                    if (!(falloff >= 0 && falloff <= 1)) continue;
                    group.boneFalloff = falloff;
                }
                bindings.Add(group);
            }
            pending = bindings.Count > 0;
            SetHidden((bool)data["hidden"]);
        }

        // Model widgets may finish loading before stroke playback has built the batches.
        internal void RestoreWhenReady()
        {
            if (!pending) return;
            var byId = SketchMemoryScript.AllStrokes().Where(s => s.SkinBinding != SketchGroupTag.None)
                .ToLookup(s => s.SkinBinding);
            foreach (var group in bindings)
                group.strokes = byId[group.id].ToArray();
            var ready = bindings.Where(b => b.strokes.Length > 0).ToArray();
            bindings.Clear();
            pending = false;
            if (ready.Length == 0) return;
            try { Add(ready); }
            catch (Exception e)
            {
                SetHidden(false);
                Debug.LogWarning($"[RigStrokeSkin] Keeping original strokes: {e.Message}");
            }
        }
    }
}
