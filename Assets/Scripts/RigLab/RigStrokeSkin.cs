// SPDX-License-Identifier: Apache-2.0
using System;
using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;
using UnityEngine;
using Object = UnityEngine.Object;

namespace TiltBrush
{
    internal sealed partial class RigModel
    {
        internal RigStrokeSkin strokeSkin;
        internal RigStrokeSkin StrokeSkin => strokeSkin ??= new RigStrokeSkin(this);
    }

    internal sealed class RigStrokeSkin
    {
        readonly RigModel rig;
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
            public Stroke[] strokes;
            public readonly List<SkinnedMeshRenderer> renderers = new List<SkinnedMeshRenderer>();
        }

        internal RigStrokeSkin(RigModel rig) { this.rig = rig; }

        void Changed()
        {
            if (RigLab.Instance) RigLab.Instance.revision++;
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
        Dictionary<Transform, Matrix4x4> RestTransforms()
        {
            var rest = new Dictionary<Transform, Matrix4x4>();
            foreach (var skin in rig.skins)
            {
                if (!skin || !skin.sharedMesh || !skin.sharedMesh.isReadable) continue;
                var bones = skin.bones;
                var bind = skin.sharedMesh.bindposes;
                for (int i = 0; i < Mathf.Min(bones.Length, bind.Length); ++i)
                    if (bones[i]) rest.TryAdd(bones[i], skin.transform.localToWorldMatrix * bind[i].inverse);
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
                    joint.bone.SetPositionAndRotation(matrix.GetColumn(3), matrix.rotation);
            rig.FreezeNative();
            rig.ResetMotion();
            Changed();
        }

        static bool Supported(Stroke stroke)
        {
            var subset = stroke.m_BatchSubset;
            return subset != null && subset.m_Active && subset.m_VertLength > 0 && subset.m_nTriIndex > 0 &&
                subset.m_ParentBatch.Brush.m_DurableName is "Marker" or "Ink" or "OilPaint";
        }

        internal void BindSelection()
        {
            var selection = SelectionManager.m_Instance;
            var strokes = selection.SelectedStrokes.ToArray();
            if (strokes.Length == 0 || selection.SelectedWidgets.Any() || strokes.Any(s => !Supported(s)))
                throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_SELECT"));
            var rest = RestTransforms();
            if (rig.Running || rig.WindOn || rest.Any(pair =>
                (Root.InverseTransformVector(pair.Key.position - (Vector3)pair.Value.GetColumn(3))).sqrMagnitude > 1e-6f ||
                Quaternion.Angle(pair.Key.rotation, pair.Value.rotation) > .25f))
                throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_REST_FIRST"));

            // End selection before copying geometry so its transform is baked into the source canvas.
            var command = new BindCommand(this, strokes, selection.CreateEndSelectionCommand());
            command.Redo();
            SketchMemoryScript.m_Instance.RecordCommand(command);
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
                    groups ??= selection.GroupBy(s => s.Canvas).Select(group => new Binding
                    {
                        id = App.GroupManager.NewUnusedGroup(),
                        modelFromCanvas = TrTransform.FromMatrix4x4(
                            skin.Root.worldToLocalMatrix * group.Key.transform.localToWorldMatrix),
                        strokes = group.ToArray()
                    }).ToArray();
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
                deselect.Undo();
            }

            protected override void OnDispose() => deselect?.Dispose();
        }

        void Add(Binding[] groups)
        {
            var surface = new RigSkinSurface(Root, rig.skins);
            try
            {
                foreach (var group in groups)
                {
                    if (group.strokes.Any(s => !Supported(s)))
                        throw new InvalidOperationException(RigText.Get("RIGLAB_SKIN_SELECT"));
                    foreach (var batch in group.strokes.GroupBy(s => s.m_BatchSubset.m_ParentBatch))
                        BuildBatch(group, batch.Key, batch, surface);
                }
            }
            catch
            {
                foreach (var group in groups) ClearMeshes(group);
                throw;
            }
            foreach (var group in groups)
            {
                foreach (var stroke in group.strokes)
                {
                    var subset = stroke.m_BatchSubset;
                    subset.m_ParentBatch.DisableSubset(subset);
                    subset.SkinHidden = true;
                    stroke.SkinBinding = group.id;
                    stroke.InvalidateCopy();
                }
                bindings.Add(group);
            }
            Changed();
        }

        void BuildBatch(Binding group, Batch batch, IEnumerable<Stroke> strokes, RigSkinSurface surface)
        {
            var pool = GeometryPool.Allocate();
            var mesh = new Mesh { name = $"Bound {batch.Brush.m_DurableName}" };
            var go = new GameObject(mesh.name) { layer = Root.gameObject.layer };
            go.transform.SetParent(Root, false);
            var renderer = go.AddComponent<SkinnedMeshRenderer>();
            go.AddComponent<RigGarmentMesh>().owned = mesh;
            group.renderers.Add(renderer);
            try
            {
                pool.Layout = batch.Geometry.Layout;
                foreach (var stroke in strokes)
                {
                    var subset = stroke.m_BatchSubset;
                    pool.Append(batch.Geometry, subset.m_StartVertIndex, subset.m_VertLength,
                        subset.m_iTriIndex, subset.m_nTriIndex, group.modelFromCanvas);
                }
                pool.CopyToMesh(mesh);
                var weights = new BoneWeight[pool.m_Vertices.Count];
                for (int i = 0; i < weights.Length; ++i)
                    weights[i] = surface.Sample(pool.m_Vertices[i]);
                mesh.bindposes = surface.bindposes;
                mesh.boneWeights = weights;
                mesh.RecalculateBounds();
                renderer.sharedMesh = mesh;
                renderer.bones = surface.bones;
                renderer.rootBone = Root;
                renderer.sharedMaterials = batch.GetComponent<MeshRenderer>().sharedMaterials;
                var bounds = mesh.bounds;
                foreach (var bone in surface.bones)
                    if (bone) bounds.Encapsulate(Root.InverseTransformPoint(bone.position));
                bounds.Expand(bounds.size.magnitude);
                renderer.localBounds = bounds;
            }
            finally { GeometryPool.Free(pool); }
        }

        static void ClearMeshes(Binding group)
        {
            foreach (var renderer in group.renderers)
            {
                if (!renderer) continue;
                renderer.enabled = false;
                Object.Destroy(renderer.gameObject);
            }
            group.renderers.Clear();
        }

        void Remove(Binding[] groups)
        {
            foreach (var group in groups)
            {
                ClearMeshes(group);
                if (group.strokes != null)
                    foreach (var stroke in group.strokes)
                    {
                        var subset = stroke.m_BatchSubset;
                        if (subset != null && subset.SkinHidden && subset.m_ParentBatch)
                        {
                            subset.SkinHidden = false;
                            subset.m_ParentBatch.EnableSubset(subset);
                        }
                        stroke.SkinBinding = SketchGroupTag.None;
                        stroke.InvalidateCopy();
                    }
                bindings.Remove(group);
            }
            Changed();
        }

        internal void Detach()
        {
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
                list.Add(new JObject {
                    ["id"] = groups.GetId(group.id),
                    ["transform"] = new JArray(t.x, t.y, t.z, q.x, q.y, q.z, q.w, xf.scale)
                });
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
                bindings.Add(new Binding { id = id, modelFromCanvas = TrTransform.TRS(
                    new Vector3(v[0], v[1], v[2]), new Quaternion(v[3], v[4], v[5], v[6]), v[7]) });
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
