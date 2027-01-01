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

using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.Profiling;
using TiltBrush.FrameAnimation;

namespace TiltBrush
{

    // TODO: Allow light count to be reduced.  Having to deal with inactive
    // lights is a burden for the restLayerCanvasesUpdate of the codebase, and can be error prone
    // (e.g. component enabled vs. game object active).
    public class SceneScript : MonoBehaviour
    {

        public delegate void PoseChangedEventHandler(TrTransform prev, TrTransform current);
        public event PoseChangedEventHandler PoseChanged;

        public delegate void ActiveCanvasChangedEventHandler(CanvasScript prev, CanvasScript current);
        public event ActiveCanvasChangedEventHandler ActiveCanvasChanged;

        public delegate void LayerCanvasesUpdateEventHandler();
        public event LayerCanvasesUpdateEventHandler LayerCanvasesUpdate;

        [SerializeField] public CanvasScript m_MainCanvas;
        [SerializeField] private CanvasScript m_SelectionCanvas;
        [SerializeField] private Transform m_CanvasTransformPrefab;

        public AnimationUI_Manager animationUI_manager;

        public GameObject captureRig;

        private bool m_bInitialized;
        private Light[] m_Lights;
        private HashSet<int> m_DeletedLayers;

        public CanvasScript m_ActiveCanvas;
        public List<CanvasScript> m_LayerCanvases;

        /// Helper for getting and setting transforms on Transform components.
        /// Transform natively allows you to access parent-relative ("local")
        /// and root-relative ("global") views of position, rotation, and scale.
        ///
        /// This helper gives you a scene-relative view of the transform.
        /// The syntax is a slight abuse of C#:
        ///
        ///   TrTranform xf_SS = App.Scene.AsScene[gameobj.transform];
        ///   App.Scene.AsScene[gameobj.transform] = xf_SS;
        ///
        /// Safe to use during Awake()
        ///
        // Constructed in Awake; runtime-only helper.
        [NonSerialized] public TransformExtensions.RelativeAccessor AsScene;

        [NonSerialized]
        public bool disableTiltProtection;

        /// The global pose of this scene. All scene modifications must go through this.
        /// On assignment, range of local scale is limited (log10) to +/-4.
        /// Emits SceneScript.PoseChanged, CanvasScript.PoseChanged.
        public TrTransform Pose
        {
            get
            {
                return Coords.AsGlobal[transform];
            }
            set
            {
                var prevScene = Coords.AsGlobal[transform];
                value = SanitizePose(value);

                Coords.AsGlobal[transform] = value;

                // hasChanged is used in development builds to detect unsanctioned
                // changes to the transform. Set to false so we don't trip the detection!
                transform.hasChanged = false;
                if (PoseChanged != null)
                {
                    PoseChanged(prevScene, value);
                }
                using (var canvases = AllCanvases.GetEnumerator())
                {
                    while (canvases.MoveNext())
                    {
                        canvases.Current.OnScenePoseChanged(prevScene, value);
                    }
                }
            }
        }

        public TrTransform SanitizePose(TrTransform pose)
        {
            pose = SketchControlsScript.MakeValidScenePose(pose,
                SceneSettings.m_Instance.HardBoundsRadiusMeters_SS);

            // Clamp scale, and prevent tilt. These are last-ditch sanity checks
            // and are not the proper way to impose UX constraints.
            pose.scale = Mathf.Clamp(Mathf.Abs(pose.scale), 1e-4f, 1e4f);
            if (!disableTiltProtection)
            {
                var restoreUp = Quaternion.FromToRotation(
                    pose.rotation * Vector3.up, Vector3.up);
                pose = TrTransform.R(restoreUp) * pose;
            }
            return pose;
        }

        /// Safe to use any time after initialization
        public CanvasScript ActiveCanvas
        {
            get
            {
                Debug.Assert(m_bInitialized);
                return m_ActiveCanvas;
            }
            set
            {
                Debug.Assert(m_bInitialized);
                if (value != m_ActiveCanvas)
                {
                    var prev = m_ActiveCanvas;
                    m_ActiveCanvas = value;
                    if (ActiveCanvasChanged != null)
                    {
                        ActiveCanvasChanged?.Invoke(prev, m_ActiveCanvas);
                        // This will be incredibly irritating, but until we have some other feedback...
                        // TODO:Mikesky - replace this popup (console?)
                        // OutputWindowScript.m_Instance.CreateInfoCardAtController(
                        //     InputManager.ControllerName.Brush,
                        //     string.Format("Canvas is now {0}", ActiveCanvas.gameObject.name),
                        //     fPopScalar: 0.5f, false);
                    }
                }
            }
        }

        /// The initial start-up canvas; guaranteed to always exist
        public CanvasScript MainCanvas { get { return m_MainCanvas; } }
        private CanvasScript m_CurrentMainCanvas;
        public CanvasScript CurrentMainCanvas
        {
            get => m_CurrentMainCanvas != null ? m_CurrentMainCanvas : MainCanvas;
            set => m_CurrentMainCanvas = value;
        }
        public CanvasScript SelectionCanvas { get { return m_SelectionCanvas; } }
        public Transform CanvasTransformPrefab { get { return m_CanvasTransformPrefab; } }

        public void SetMainCanvasVisibility(bool visible)
        {
            CanvasScript canvas = CurrentMainCanvas;
            if (canvas == null) return;
            if (animationUI_manager != null && animationUI_manager.Timeline?.Count > 0)
            {
                visible &= animationUI_manager.IsCanvasVisibleAtCurrentFrame(canvas);
            }
            SetCanvasVisibility(canvas, visible);
        }

        public IEnumerable<CanvasScript> AllCanvases
        {
            get
            {
                yield return MainCanvas;
                if (CurrentMainCanvas != MainCanvas) yield return CurrentMainCanvas;
                if (SelectionCanvas != null)
                {
                    yield return SelectionCanvas;
                }

                if (m_LayerCanvases != null)
                {
                    for (int i = 0; i < m_LayerCanvases.Count; ++i)
                    {
                        yield return m_LayerCanvases[i];
                    }
                }
            }
        }

        // Includes off-playhead and undo-retained drawings whose geometry remains allocated.
        public IEnumerable<CanvasScript> ResidentCanvases => AllCanvases
            .Concat(animationUI_manager != null
                ? animationUI_manager.ResidentDrawingCanvases
                : Enumerable.Empty<CanvasScript>())
            .Where(canvas => canvas != null).Distinct();

        // Same as AllCanvases except it ignores the selection canvas and excludes "deleted" layers
        public IEnumerable<CanvasScript> LayerCanvases
        {
            get
            {
                yield return CurrentMainCanvas;

                if (m_LayerCanvases != null)
                {
                    for (int i = 0; i < m_LayerCanvases.Count; ++i)
                    {
                        // A stored drawing has no canvas yet, so i may not be its track index.
                        CanvasScript layer = m_LayerCanvases[i];
                        if (m_DeletedLayers.Count == 0 || !IsLayerDeleted(layer)) yield return layer;
                    }
                }
            }
        }

        public void ResetLayers(bool notify = false)
        {

            if (m_LayerCanvases != null)
            {
                foreach (var canvas in m_LayerCanvases.ToArray())
                {
                    DestroyLayer(canvas);
                }
            }
            m_LayerCanvases = new List<CanvasScript>();
            m_DeletedLayers = new HashSet<int>();
            m_CurrentMainCanvas = MainCanvas;
            m_ActiveCanvas = MainCanvas;
            if (notify) NotifyLayerCanvasesUpdate();
        }


        // Init unless already initialized. Safe to call zero or multiple times.
        public void Init()
        {
            if (m_bInitialized) return;
            m_bInitialized = true;
            ResetLayers();
            AsScene = new TransformExtensions.RelativeAccessor(transform);
            m_ActiveCanvas = m_MainCanvas;
            foreach (var c in AllCanvases)
            {
                c.Init();
            }
        }

        void Awake()
        {
            Init();
            m_Lights = new Light[(int)LightMode.NumLights];
            for (int i = 0; i < m_Lights.Length; ++i)
            {
                GameObject go = new GameObject(string.Format("SceneLight {0}", i));
                Transform t = go.transform;
                t.parent = App.Instance.m_EnvironmentTransform;
                t.localPosition = Vector3.zero;
                t.localRotation = Quaternion.identity;
                t.localScale = Vector3.one;
                Light newLight = go.AddComponent<Light>();
                m_Lights[i] = newLight;
            }

            m_Lights[(int)LightMode.Shadow].shadows = LightShadows.Hard;
            m_Lights[(int)LightMode.Shadow].renderMode = LightRenderMode.ForcePixel;
            m_Lights[(int)LightMode.NoShadow].shadows = LightShadows.None;
            m_Lights[(int)LightMode.NoShadow].renderMode = LightRenderMode.ForceVertex;
        }

        public CanvasScript AddLayerNow()
        {
            var go = new GameObject(string.Format("Layer {0}", LayerCanvases.Count()));
            go.transform.parent = transform;
            Coords.AsLocal[go.transform] = TrTransform.identity;
            go.transform.hasChanged = false;

            // Rather misleadingly the Unity layer "MainCanvas" is actually used for all non-selection canvases
            // Otherwise GPU intersection filters them out
            HierarchyUtils.RecursivelySetLayer(go.transform, App.Scene.MainCanvas.gameObject.layer);
            var layer = go.AddComponent<CanvasScript>();
            m_LayerCanvases.Add(layer);
            App.Scene.ActiveCanvas = layer;
            // AddLayerRefresh notifies the panel after the new track exists.
            return animationUI_manager.AddLayerRefresh(layer);
        }

        public CanvasScript AddCanvas()
        {
            var go = new GameObject("new");
            go.transform.parent = transform;
            Coords.AsLocal[go.transform] = TrTransform.identity;
            go.transform.hasChanged = false;
            HierarchyUtils.RecursivelySetLayer(go.transform, App.Scene.MainCanvas.gameObject.layer);
            var frame = go.AddComponent<CanvasScript>();
            return frame;
        }

        public void DestroyCanvas(CanvasScript layer, IEnumerable<Stroke> ownedStrokes = null)
        {
            animationUI_manager?.NotifyCanvasWillBeDestroyed(layer);
            AnimationPerformanceStats.RecordGlobalStrokeScan();
            List<Stroke> strokes = SketchMemoryScript.m_Instance.GetMemoryList
                .Where(stroke => stroke.Canvas == layer).ToList();
            if (ownedStrokes != null)
            {
                strokes.AddRange(ownedStrokes.Where(stroke => !strokes.Contains(stroke)));
            }
            DestroyCanvasContents(layer, strokes);
        }

        internal void DestroyCanvases(HashSet<CanvasScript> layers)
        {
            if (layers.Count == 0) return;
            if (layers.Count == 1)
            {
                DestroyCanvas(layers.First());
                return;
            }

            // Dropping Redo after an animation import can release hundreds of drawings.
            // Snapshot their strokes in one pass before removal mutates the memory list.
            foreach (var layer in layers) animationUI_manager?.NotifyCanvasWillBeDestroyed(layer);
            AnimationPerformanceStats.RecordGlobalStrokeScan();
            var byCanvas = SketchMemoryScript.m_Instance.GetMemoryList
                .Where(stroke => layers.Contains(stroke.Canvas)).ToLookup(stroke => stroke.Canvas);
            foreach (var layer in layers) DestroyCanvasContents(layer, byCanvas[layer]);
        }

        private void DestroyCanvasContents(CanvasScript layer, IEnumerable<Stroke> strokes)
        {
            foreach (Stroke stroke in strokes)
            {
                if (stroke.m_Type != Stroke.Type.NotCreated && stroke.IsGeometryEnabled)
                {
                    TiltMeterScript.m_Instance.AdjustMeter(stroke, up: false);
                }
                stroke.Group = SketchGroupTag.None;
                SketchMemoryScript.m_Instance.RemoveMemoryObject(stroke);
                stroke.DestroyStroke();
            }

            foreach (GrabWidget widget in layer.GetComponentsInChildren<GrabWidget>(true))
            {
                if (widget.gameObject.activeSelf)
                {
                    TiltMeterScript.m_Instance.AdjustMeterWithWidget(widget.GetTiltMeterCost(), up: false);
                }
                WidgetManager.m_Instance.UnregisterGrabWidget(widget.gameObject);
            }

            foreach (Batch b in layer.BatchManager.AllBatches())
                b.Destroy();
            Destroy(layer.gameObject);
        }

        // Destructive delete - no undo possible
        public void DestroyLayer(CanvasScript layer)
        {
            if (layer == MainCanvas || layer == CurrentMainCanvas) return;
            m_LayerCanvases.Remove(layer);
            DestroyCanvas(layer);
        }

        public bool IsLayerDeleted(CanvasScript layer)
        {
            var layerIndex = GetIndexOfCanvas(layer) - 1;
            return IsLayerDeleted(layerIndex);
        }

        public int GetIndexOfCanvas(CanvasScript canvas) => GetLayerAndFrameOfCanvas(canvas).layer;

        public (int layer, int frame) GetLayerAndFrameOfCanvas(CanvasScript canvas)
        {
            if (App.Scene.animationUI_manager == null || App.Scene.animationUI_manager.GetTimelineLength() == 0)
            {
                int index = m_LayerCanvases.IndexOf(canvas);
                return (index + 1, 0);
            }
            return App.Scene.animationUI_manager.GetCanvasLocation(canvas);
        }

        public CanvasScript GetSerializableCanvas(GrabWidget widget)
        {
            CanvasScript canvas = widget.Canvas;
            return canvas == SelectionCanvas ? widget.m_PreviousCanvas : canvas;
        }

        public TrTransform GetSerializableTransform(GrabWidget widget, TrTransform canvasLocalTransform)
        {
            CanvasScript savedCanvas = GetSerializableCanvas(widget);
            CanvasScript currentCanvas = widget.Canvas;
            return savedCanvas != null && savedCanvas != currentCanvas
                ? savedCanvas.Pose.inverse * currentCanvas.Pose * canvasLocalTransform
                : canvasLocalTransform;
        }

        public (int, int) GetSerializableIndexOfCanvas(GrabWidget widget)
        {
            return GetSerializableIndexOfCanvas(GetSerializableCanvas(widget));
        }

        public (int, int) GetSerializableIndexOfCanvas(CanvasScript canvas)
        {
            if (animationUI_manager == null || animationUI_manager.GetTimelineLength() == 0)
            {
                return GetLayerAndFrameOfCanvas(canvas);
            }
            return animationUI_manager.GetSerializableCanvasLocation(canvas);
        }

        public int GetLayerNumFromCanvas(CanvasScript canvas)
        {
            if (animationUI_manager != null && animationUI_manager.GetTimelineLength() > 0)
                return animationUI_manager.GetSerializableCanvasLocation(canvas).Item1;
            int index = 0;
            foreach (CanvasScript layer in LayerCanvases)
            {
                if (layer.Equals(canvas)) { break; }
                index++;
            }
            return index;
        }

        public CanvasScript GetCanvasFromLayerNum(int num)
        {
            // Hidden drawings can have no canvas yet. Their layer numbers must
            // still match the panel, saved sketch and animation.frame API.
            if (animationUI_manager != null && animationUI_manager.GetTimelineLength() > 0)
            {
                var tracks = animationUI_manager.ActiveTrackIndexes();
                return num >= 0 && num < tracks.Count
                    ? animationUI_manager.GetTimelineCanvas(tracks[num], animationUI_manager.FrameOn)
                    : null;
            }
            int index = 0;
            foreach (CanvasScript layer in LayerCanvases)
            {
                if (num == index)
                {
                    return layer;
                }
                index++;
            }
            return null;
        }

        public bool IsLayerDeleted(int layerIndex)
        {
            return m_DeletedLayers.Contains(layerIndex);
        }

        public int GetNumLights()
        {
            return m_Lights.Length;
        }

        public Light GetLight(int index)
        {
            return m_Lights[index];
        }

        public void ToggleLayerVisibility(int canvasIndex)
        {
            ToggleLayerVisibility(GetCanvasByLayerIndex(canvasIndex));
        }

        public void ToggleLayerVisibility(CanvasScript canvas)
        {
            SetCanvasVisibility(canvas, !IsLayerVisible(canvas));
            animationUI_manager.UpdateLayerVisibilityRefresh(canvas);
        }

        public void TriggerLayersUpdate()
        {
            NotifyLayerCanvasesUpdate();
        }

        private void NotifyLayerCanvasesUpdate()
        {
            AnimationPerformanceStats.RecordLayerEvent();
            Profiler.BeginSample("OB_ANIM_SCALE.LayerCanvasesUpdate");
            try
            {
                LayerCanvasesUpdate?.Invoke();
            }
            finally
            {
                Profiler.EndSample();
            }
        }

        public void ShowLayer(int canvasIndex) { ShowLayer(GetCanvasByLayerIndex(canvasIndex)); }
        public void ShowLayer(CanvasScript canvas)
        {
            canvas.gameObject.SetActive(true);
            animationUI_manager?.UpdateLayerVisibilityRefresh(canvas);
            NotifyLayerCanvasesUpdate();
        }

        public void ShowCanvas(CanvasScript canvas)
        {
            canvas.gameObject.SetActive(true);
        }

        public void HideLayer(int canvasIndex) { HideLayer(GetCanvasByLayerIndex(canvasIndex)); }
        public void HideLayer(CanvasScript canvas)
        {
            SetCanvasVisibility(canvas, false);
            animationUI_manager?.UpdateLayerVisibilityRefresh(canvas);
            NotifyLayerCanvasesUpdate();
        }

        public void HideCanvas(CanvasScript canvas)
        {
            SetCanvasVisibility(canvas, false);
        }

        internal void SetCanvasVisibility(CanvasScript canvas, bool visible)
        {
            if (canvas == null || canvas.gameObject.activeSelf == visible) return;
            if (!visible) animationUI_manager?.SuspendCanvasSounds(canvas);
            canvas.gameObject.SetActive(visible);
        }

        public CanvasScript GetOrCreateLayer(int layerIndex, int frameIndex)
        {
            if (layerIndex < animationUI_manager.Timeline.Count && frameIndex < animationUI_manager.GetTimelineLength())
            {
                return animationUI_manager.GetOrCreateContentCanvas(layerIndex, frameIndex);
            }
            return GetOrCreateLayer(layerIndex);
        }

        public CanvasScript GetOrCreateLayer(int layerIndex)
        {
            // Layers are numbered 0=Main then 1, 2, 3
            if (layerIndex == 0)
                return CurrentMainCanvas;

            for (var i = m_LayerCanvases.Count; i < layerIndex; ++i)
                AddLayerNow();

            // Subtract one to use it as index into m_LayerCanvases, which only stores extra layers
            return m_LayerCanvases[layerIndex - 1];
        }

        public void ClearLayerContents(CanvasScript canvas)
        {
            SketchMemoryScript.m_Instance.PerformAndRecordCommand(new ClearLayerCommand(canvas));
            NotifyLayerCanvasesUpdate();
        }

        public bool IsLayerVisible(CanvasScript layer)
        {
            // During IMM playback the native layer replaces its canvas. A user toggling
            // that layer still expects the first click to hide it.
            return layer.gameObject.activeSelf ||
                (animationUI_manager != null && animationUI_manager.IsPresentedByImm(layer));
        }

        public void MarkLayerAsDeleted(CanvasScript layer)
        {
            if (layer == MainCanvas || layer == CurrentMainCanvas) return;
            m_DeletedLayers.Add(GetIndexOfCanvas(layer) - 1);
            animationUI_manager.MarkLayerAsDeleteRefresh(layer);
        }

        public void RenameLayer(CanvasScript layer, string newName)
        {
            if (layer == MainCanvas || layer == CurrentMainCanvas) return;
            int layerIndex = GetIndexOfCanvas(layer);
            if (animationUI_manager != null && animationUI_manager.GetTimelineLength() > 0 && layerIndex >= 0)
            {
                animationUI_manager.SetTrackName(layerIndex, newName);
            }
            else layer.gameObject.name = newName;
            NotifyLayerCanvasesUpdate();
        }

        /// <summary>
        /// Translates the provided strokes so that the center of their
        /// bounding box is positioned at the given world space location.
        /// </summary>
        /// <param name="strokes">Collection of strokes to move.</param>
        /// <param name="worldPosition">Target world-space position for the centroid.</param>
        /// <returns>The world-space translation applied to the strokes.</returns>
        public Vector3 MoveStrokesCentroidTo(IEnumerable<Stroke> strokes, Vector3 worldPosition)
        {
            if (strokes == null) { throw new ArgumentNullException(nameof(strokes)); }

            var strokeList = strokes as IList<Stroke> ?? strokes.ToList();
            if (strokeList.Count == 0) { return Vector3.zero; }

            CanvasScript canvas = strokeList[0].Canvas;
            Bounds bounds = new Bounds();
            bool initialized = false;

            foreach (var stroke in strokeList)
            {
                Bounds strokeBounds;

                if (stroke.m_BatchSubset != null)
                {
                    // Convert canvas-local bounds to world space
                    Bounds localBounds = stroke.m_BatchSubset.m_Bounds;
                    Vector3 worldMin = canvas.transform.TransformPoint(localBounds.min);
                    Vector3 worldMax = canvas.transform.TransformPoint(localBounds.max);
                    strokeBounds = new Bounds((worldMin + worldMax) * 0.5f, worldMax - worldMin);
                }
                else if (stroke.m_Object != null)
                {
                    var renderer = stroke.m_Object.GetComponent<Renderer>();
                    if (renderer == null) { continue; }
                    strokeBounds = renderer.bounds; // Already in world space
                }
                else
                {
                    continue;
                }

                if (!initialized)
                {
                    bounds = strokeBounds;
                    initialized = true;
                }
                else
                {
                    bounds.Encapsulate(strokeBounds);
                }
            }

            if (!initialized) { return Vector3.zero; }

            Vector3 currentCenter = bounds.center; // Already in world space
            Vector3 worldOffset = worldPosition - currentCenter;

            if (worldOffset == Vector3.zero) { return Vector3.zero; }

            // Convert world-space offset to canvas-local space for Recreate
            Vector3 localOffset = canvas.transform.InverseTransformVector(worldOffset);

            // Apply translation by recreating strokes with local-space offset transform
            foreach (var stroke in strokeList)
            {
                stroke.Recreate(TrTransform.T(localOffset));
            }
            return worldOffset;
        }

        public void MarkLayerAsNotDeleted(CanvasScript layer)
        {
            m_DeletedLayers.Remove(GetIndexOfCanvas(layer) - 1);
            animationUI_manager.MarkLayerAsNotDeleteRefresh(layer);
        }

        public void BroadcastCanvasUpdate()
        {
            NotifyLayerCanvasesUpdate();
        }

        public CanvasScript GetCanvasByLayerIndex(int layerIndex)
        {
            return GetCanvasFromLayerNum(layerIndex) ?? throw new IndexOutOfRangeException();
        }

        public LayerMetadata[] LayerCanvasesSerialized()
        {
            if (animationUI_manager != null && animationUI_manager.GetTimelineLength() > 0)
                return animationUI_manager.ActiveTrackIndexes()
                    .Select(animationUI_manager.GetTrackLayerSerialized).ToArray();

            var layers = LayerCanvases.ToArray();
            var meta = new LayerMetadata[layers.Length];
            for (var i = 0; i < layers.Length; i++)
            {
                var layer = layers[i];
                meta[i] = new LayerMetadata
                {
                    Visible = layer.gameObject.activeSelf,
                    Name = layer.name,
                    Transform = animationUI_manager != null
                        ? animationUI_manager.GetCanvasBasePose(layer) : layer.LocalPose
                };
            }
            return meta;
        }

        public AnimationMetadata AnimationTracksSerialized()
        {
            var meta = new AnimationMetadata { Version = AnimationMetadata.CurrentVersion };
            List<int> activeTrackIndexes = animationUI_manager.ActiveTrackIndexes();
            meta.Tracks = new AnimationTrackMetadata[activeTrackIndexes.Count];
            for (var i = 0; i < activeTrackIndexes.Count; i++)
            {
                int track = activeTrackIndexes[i];
                var layer = animationUI_manager.GetTrackLayerSerialized(track);
                meta.Tracks[i] = new AnimationTrackMetadata
                {
                    Visible = layer.Visible,
                    Name = layer.Name,
                    Spans = animationUI_manager.GetTrackSpansSerialized(track)
                };
            }

            meta.numFrames = activeTrackIndexes.Count;
            return meta;
        }
    }

} // namespace TiltBrush
