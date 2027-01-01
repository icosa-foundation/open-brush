// Copyright 2026 The Open Brush Authors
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

using UnityEngine;
using System.Linq;
using System.Collections.Generic;
using UnityEngine.Networking;

namespace TiltBrush
{
    internal readonly struct TriggerHand
    {
        private const float HitSpeedMetersPerSecond = 1f;
        public readonly Vector3? Position;
        public readonly bool Pressed;
        private readonly Ray m_Swing;
        private readonly float m_Length;

        public TriggerHand(Vector3? position, bool pressed, Vector3? previous, float seconds)
        {
            Position = position;
            Pressed = pressed;
            m_Swing = default;
            m_Length = 0;
            if (!previous.HasValue || !position.HasValue || seconds <= 0) return;
            var delta = position.Value - previous.Value;
            float distance = delta.magnitude;
            if (distance * App.UNITS_TO_METERS < seconds * HitSpeedMetersPerSecond) return;
            m_Swing = new Ray(previous.Value, delta);
            m_Length = distance;
        }

        // Catch a swing that passes right through a thin volume between samples.
        public bool Strikes(Collider collider, bool inside) =>
            m_Length > 0 && (inside || collider.Raycast(m_Swing, out _, m_Length));
    }

    public abstract class TriggerWidgetBase : ShapeWidget
    {
        private string m_Destination;
        private Color m_LoadingColor = new Color(0.1f, 0.85f, 1.0f, 1.0f);
        private float m_LoadingFillDuration = 0.2f;
        private float m_LoadingMinFill = 0.6f;
        private float m_LoadingPulseAmplitude = 0.15f;
        private float m_LoadingPulseFrequency = 2.0f;

        private Texture m_DefaultThumbnail;
        private IcosaSketchSet[] m_ObservedSketchSets;
        private Coroutine m_ThumbnailFetchCoroutine;
        private string m_ThumbnailFetchAssetId;
        private Texture2D m_OwnedThumbnail;
        private Color m_DefaultColor = Color.white;
        private Color m_DefaultEmissionColor = Color.black;
        private bool m_IsShowingLoadingVisual;
        private float m_LoadingVisualStartTime;
        private float? m_LoadingProgress;
        private Coroutine m_WaitForPreloadThenLoadCoroutine;
        private string m_WaitForPreloadDestination;

        public abstract StencilType PortalShapeType { get; }

        public TriggerSettings Settings { get; private set; }
        public int SettingsRevision { get; private set; }
        public string Destination
        {
            get => m_Destination;
            set => Configure(TriggerSettings.ForSketch(value));
        }

        public CanvasScript OwnerLayer => Canvas == App.Scene.SelectionCanvas ? m_PreviousCanvas : Canvas;

        public void Configure(TriggerSettings settings)
        {
            ResetContact();
            Settings = settings;
            ++SettingsRevision;
            UpdateAppearance();
            if (m_Destination != settings.Destination)
            {
                StopThumbnailFetch();
                StopWaitingForPreload();
                UnsubscribeFromSketchSets();
                m_Destination = settings.Destination;
                RefreshDestinationThumbnail();
            }
        }

        public new TrTransform GetSaveTransform()
        {
            var xf = TrTransform.FromLocalTransform(transform);
            xf.scale = GetSignedWidgetSize();
            return xf;
        }

        // Shared initialization logic for static FromTiltPortal factory methods in subclasses.
        protected static void InitFromTiltPortal(TriggerWidgetBase widget, TiltPortal tiltPortal)
        {
            widget.m_SkipIntroAnim = true;
            // The saved transform is local to the owning layer. SetCanvas preserves world
            // space, so restore the local transform only after assigning that layer.
            widget.transform.parent = App.Scene.GetOrCreateLayer(tiltPortal.LayerId).transform;
            widget.transform.localScale = Vector3.one;
            widget.SetSignedWidgetSize(tiltPortal.Transform.scale);
            widget.Show(bShow: true, bPlayAudio: false);
            widget.transform.localPosition = tiltPortal.Transform.translation;
            widget.transform.localRotation = tiltPortal.Transform.rotation;
            if (tiltPortal.Pinned)
            {
                widget.PinFromSave();
            }
            widget.Group = App.GroupManager.GetGroupFromId(tiltPortal.GroupId);
            CanvasScript ResolveLayer(int? id) => id is int index && index >= 0
                ? App.Scene.LayerCanvases.ElementAtOrDefault(index) : null;

            Dictionary<string, CanvasScript> ResolveParameters(Dictionary<string, int> ids)
            {
                if (ids == null) { return null; }
                var parameters = new Dictionary<string, CanvasScript>();
                foreach (var pair in ids)
                {
                    var layer = ResolveLayer(pair.Value);
                    if (layer != null) { parameters.Add(pair.Key, layer); }
                }
                return parameters.Count == 0 ? null : parameters;
            }

            Dictionary<string, CanvasScript[]> ResolveLists(Dictionary<string, int[]> lists) =>
                lists?.ToDictionary(pair => pair.Key, pair => (pair.Value ?? System.Array.Empty<int>())
                    .Select(index => ResolveLayer(index)).Where(layer => layer != null).Distinct().ToArray());

            var settings = new TriggerSettings
            {
                Action = tiltPortal.Action,
                Appearance = tiltPortal.Appearance,
                Gesture = tiltPortal.Gesture,
                Destination = tiltPortal.Destination,
                ScriptLayerLists = tiltPortal.Action == TriggerAction.RunScript
                    ? ResolveLists(tiltPortal.ScriptLayerLists) : null,
                ScriptLayerParameters = tiltPortal.Action == TriggerAction.RunScript
                    ? ResolveParameters(tiltPortal.ScriptLayerParameters) : null,
                ScriptParameters = tiltPortal.Action == TriggerAction.RunScript ? tiltPortal.ScriptParameters : null,
                Script = tiltPortal.Script,
                Target = tiltPortal.Action == TriggerAction.RunScript ? null : ResolveLayer(tiltPortal.TargetLayerId)
            };
            if (settings.Action != TriggerAction.LoadSketch && tiltPortal.AdditionalActions != null)
            {
                foreach (var entry in tiltPortal.AdditionalActions)
                {
                    if (entry == null || entry.Action == TriggerAction.LoadSketch) { continue; }
                    var layer = entry.Action == TriggerAction.RunScript ? null : ResolveLayer(entry.TargetLayerId);
                    if (layer != null && settings.ContainsTarget(layer)) { continue; }
                    settings = settings.WithAction(settings.Count, entry.Action, layer, entry.Script,
                        entry.ScriptParameters, ResolveParameters(entry.ScriptLayerParameters),
                        ResolveLists(entry.ScriptLayerLists));
                }
            }
            widget.Configure(settings);
            tiltPortal.WidgetLink?.Attach(widget);
            widget.UpdateScale();
        }

        protected override void Awake()
        {
            base.Awake();
            RestoreStencilWidgetLayers();
            Renderer thumbnailRenderer = GetThumbnailRenderer();
            if (thumbnailRenderer != null)
            {
                Material material = thumbnailRenderer.material;
                m_DefaultThumbnail = material.mainTexture;
                if (material.HasProperty("_Color"))
                {
                    m_DefaultColor = material.color;
                }
                if (material.HasProperty("_EmissionColor"))
                {
                    m_DefaultEmissionColor = material.GetColor("_EmissionColor");
                }
                thumbnailRenderer.enabled = true;
            }
        }

        protected virtual void OnEnable()
        {
            UpdateAppearance();
            RefreshDestinationThumbnail();
        }

        protected override void OnDestroy()
        {
            UnsubscribeFromSketchSets();
            StopThumbnailFetch();
            StopWaitingForPreload();
            StopLoadingVisuals();
            ReleaseOwnedThumbnail();
            base.OnDestroy();
        }

        public override void RestoreGameObjectLayer(int layer)
        {
            HierarchyUtils.RecursivelySetLayer(transform, layer);
            RestoreStencilWidgetLayers();
        }

        protected override void InitPin()
        {
            base.InitPin();
            RestoreStencilWidgetLayers();
        }

        protected override void OnUpdate()
        {
            base.OnUpdate();
            UpdateLoadingVisuals();
        }

        public static TriggerWidgetBase LastTouched { get; private set; }

        public override void Activate(bool active)
        {
            base.Activate(active);
            if (active && !SketchControlsScript.m_Instance.IsViewOnly) { LastTouched = this; }
        }

        public void SelectForEditing() => LastTouched = this;

        private Renderer m_Outline;

        public void UpdateAppearance()
        {
            var image = GetThumbnailRenderer();
            bool thumbnail = Settings.Appearance == TriggerAppearance.Thumbnail;
            if (image != null) { image.forceRenderingOff = !thumbnail; }

            bool outline = !thumbnail && (Settings.Appearance == TriggerAppearance.Visible ||
                !SketchControlsScript.m_Instance.IsViewOnly);
            if (outline && m_Outline == null)
            {
                m_Outline = TriggerOutline.Create(transform, PortalShapeType == StencilType.Sphere);
            }
            if (m_Outline != null)
            {
                m_Outline.gameObject.layer = gameObject.layer;
                m_Outline.enabled = outline;
            }
        }

        private void RefreshDestinationThumbnail()
        {
            if (!Application.isPlaying || !isActiveAndEnabled || string.IsNullOrWhiteSpace(m_Destination))
            {
                return;
            }

            if (TryApplyIcosaThumbnail())
            {
                TryPreloadDestinationSketch();
                return;
            }

            ApplyThumbnailTexture(m_DefaultThumbnail);
            SubscribeToSketchSets();
            EnsureThumbnailFetchStarted();
            TryPreloadDestinationSketch();
        }

        private bool TryApplyIcosaThumbnail()
        {
            if (string.IsNullOrWhiteSpace(m_Destination) || SketchCatalog.m_Instance == null)
            {
                return false;
            }

            foreach (var setType in new[]
                     {
                         SketchSetType.Curated,
                         SketchSetType.Liked,
                         SketchSetType.User,
                     })
            {
                var icosaSet = SketchCatalog.m_Instance.GetSet(setType) as IcosaSketchSet;
                if (icosaSet == null)
                {
                    continue;
                }

                if (!icosaSet.IsReadyForAccess)
                {
                    continue;
                }

                if (!icosaSet.TryGetIconForAssetId(m_Destination, out var icon))
                {
                    continue;
                }

                ApplyThumbnailTexture(icon);
                UnsubscribeFromSketchSets();
                return true;
            }

            return false;
        }

        private void SubscribeToSketchSets()
        {
            if (SketchCatalog.m_Instance == null || m_ObservedSketchSets != null)
            {
                return;
            }

            m_ObservedSketchSets = new[]
            {
                SketchCatalog.m_Instance.GetSet(SketchSetType.Curated) as IcosaSketchSet,
                SketchCatalog.m_Instance.GetSet(SketchSetType.Liked) as IcosaSketchSet,
                SketchCatalog.m_Instance.GetSet(SketchSetType.User) as IcosaSketchSet,
            }.Where(x => x != null).ToArray();

            foreach (var set in m_ObservedSketchSets)
            {
                set.OnChanged += OnSketchSetChanged;
                set.RequestRefresh();
            }
        }

        private void UnsubscribeFromSketchSets()
        {
            if (m_ObservedSketchSets == null)
            {
                return;
            }

            foreach (var set in m_ObservedSketchSets)
            {
                set.OnChanged -= OnSketchSetChanged;
            }

            m_ObservedSketchSets = null;
        }

        private void OnSketchSetChanged()
        {
            TryApplyIcosaThumbnail();
            TryPreloadDestinationSketch();
        }

        private void EnsureThumbnailFetchStarted()
        {
            if (!Application.isPlaying || string.IsNullOrWhiteSpace(m_Destination))
            {
                return;
            }

            if (m_ThumbnailFetchCoroutine != null && m_ThumbnailFetchAssetId == m_Destination)
            {
                return;
            }

            StopThumbnailFetch();
            m_ThumbnailFetchAssetId = m_Destination;
            m_ThumbnailFetchCoroutine = StartCoroutine(FetchThumbnailForAssetIdCoroutine(m_Destination));
        }

        private void StopThumbnailFetch()
        {
            if (m_ThumbnailFetchCoroutine != null)
            {
                StopCoroutine(m_ThumbnailFetchCoroutine);
                m_ThumbnailFetchCoroutine = null;
            }
            m_ThumbnailFetchAssetId = null;
        }

        private void StopWaitingForPreload()
        {
            if (m_WaitForPreloadThenLoadCoroutine != null)
            {
                StopCoroutine(m_WaitForPreloadThenLoadCoroutine);
                m_WaitForPreloadThenLoadCoroutine = null;
            }

            m_WaitForPreloadDestination = null;
        }

        private System.Collections.IEnumerator FetchThumbnailForAssetIdCoroutine(string assetId)
        {
            IcosaSceneFileInfo sceneFileInfo = null;
            yield return VrAssetService.m_Instance.GetSketchInfo(
                assetId,
                info => sceneFileInfo = info,
                () => sceneFileInfo = null);

            if (sceneFileInfo == null || string.IsNullOrWhiteSpace(sceneFileInfo.IconUrl))
            {
                Debug.LogWarning($"Failed to fetch thumbnail metadata for '{assetId}' on {name}");
                m_ThumbnailFetchCoroutine = null;
                m_ThumbnailFetchAssetId = null;
                yield break;
            }

            using (UnityWebRequest request = UnityWebRequestTexture.GetTexture(sceneFileInfo.IconUrl))
            {
                yield return request.SendWebRequest();
                if (request.isNetworkError || request.responseCode >= 400 || !string.IsNullOrEmpty(request.error))
                {
                    Debug.LogWarning($"Failed to download thumbnail for '{assetId}' on {name}: {request.error}");
                    m_ThumbnailFetchCoroutine = null;
                    m_ThumbnailFetchAssetId = null;
                    yield break;
                }

                if (m_Destination == assetId)
                {
                    ApplyThumbnailTexture(DownloadHandlerTexture.GetContent(request));
                }
            }

            m_ThumbnailFetchCoroutine = null;
            m_ThumbnailFetchAssetId = null;
        }

        private void ApplyThumbnailTexture(Texture texture)
        {
            Renderer thumbnailRenderer = GetThumbnailRenderer();
            if (thumbnailRenderer == null)
            {
                Debug.LogWarning($"Cannot apply thumbnail for '{m_Destination}' on {name}: thumbnail renderer is null");
                return;
            }

            Texture textureToApply = PrepareTextureForPortal(texture);
            Material[] rendererMaterials = thumbnailRenderer.materials;
            Material primaryMaterial = rendererMaterials.FirstOrDefault();
            if (primaryMaterial == null)
            {
                Debug.LogWarning($"Cannot apply thumbnail for '{m_Destination}' on {name}: material is null on renderer {thumbnailRenderer.name}");
                return;
            }

            ApplyThumbnailToMaterials(rendererMaterials, textureToApply);
            thumbnailRenderer.materials = rendererMaterials;
            SyncTrackedMaterialCopies(thumbnailRenderer, textureToApply);
        }

        private void ApplyThumbnailToMaterials(Material[] materials, Texture texture)
        {
            if (materials == null)
            {
                return;
            }

            foreach (Material material in materials)
            {
                if (material == null)
                {
                    continue;
                }

                material.mainTexture = texture;
                if (material.HasProperty("_MainTex"))
                {
                    material.SetTextureScale("_MainTex", Vector2.one);
                    material.SetTextureOffset("_MainTex", Vector2.zero);
                }
            }
        }

        private void ApplyLoadingVisualToMaterials(Material[] materials, float fill)
        {
            if (materials == null)
            {
                return;
            }

            Color color = Color.Lerp(m_DefaultColor, m_LoadingColor, fill);
            Color emission = Color.Lerp(m_DefaultEmissionColor, m_LoadingColor * 0.35f, fill);
            foreach (Material material in materials)
            {
                if (material == null)
                {
                    continue;
                }

                if (material.HasProperty("_Color"))
                {
                    material.color = color;
                }
                if (material.HasProperty("_EmissionColor"))
                {
                    material.SetColor("_EmissionColor", emission);
                }
            }
        }

        private void SyncTrackedMaterialCopies(Renderer thumbnailRenderer, Texture texture)
        {
            if (m_InitialMaterials == null || m_NewMaterials == null || thumbnailRenderer == null)
            {
                return;
            }

            if (m_InitialMaterials.TryGetValue(thumbnailRenderer, out var initialMaterials))
            {
                ApplyThumbnailToMaterials(initialMaterials, texture);
                m_InitialMaterials[thumbnailRenderer] = initialMaterials;
            }

            if (m_NewMaterials.TryGetValue(thumbnailRenderer, out var newMaterials))
            {
                ApplyThumbnailToMaterials(newMaterials, texture);
                m_NewMaterials[thumbnailRenderer] = newMaterials;
            }
        }

        private void SyncTrackedLoadingVisualCopies(Renderer thumbnailRenderer, float fill)
        {
            if (m_InitialMaterials == null || m_NewMaterials == null || thumbnailRenderer == null)
            {
                return;
            }

            if (m_InitialMaterials.TryGetValue(thumbnailRenderer, out var initialMaterials))
            {
                ApplyLoadingVisualToMaterials(initialMaterials, fill);
                m_InitialMaterials[thumbnailRenderer] = initialMaterials;
            }

            if (m_NewMaterials.TryGetValue(thumbnailRenderer, out var newMaterials))
            {
                ApplyLoadingVisualToMaterials(newMaterials, fill);
                m_NewMaterials[thumbnailRenderer] = newMaterials;
            }
        }

        private Texture PrepareTextureForPortal(Texture texture)
        {
            if (texture == null || texture == m_DefaultThumbnail)
            {
                ReleaseOwnedThumbnail();
                return texture;
            }

            if (texture is not Texture2D texture2D)
            {
                ReleaseOwnedThumbnail();
                return texture;
            }

            if (ReferenceEquals(texture2D, m_OwnedThumbnail))
            {
                return m_OwnedThumbnail;
            }

            ReleaseOwnedThumbnail();
            m_OwnedThumbnail = Object.Instantiate(texture2D);
            m_OwnedThumbnail.name = string.IsNullOrWhiteSpace(texture2D.name)
                ? $"PortalThumb_{m_Destination}"
                : $"{texture2D.name}_PortalCopy";
            return m_OwnedThumbnail;
        }

        private void ReleaseOwnedThumbnail()
        {
            if (m_OwnedThumbnail == null)
            {
                return;
            }

            Object.Destroy(m_OwnedThumbnail);
            m_OwnedThumbnail = null;
        }

        private void StartLoadingVisuals()
        {
            m_IsShowingLoadingVisual = true;
            m_LoadingVisualStartTime = Time.realtimeSinceStartup;
            m_LoadingProgress = 0.0f;
            ApplyLoadingVisual(m_LoadingMinFill);
        }

        private void StopLoadingVisuals()
        {
            if (!m_IsShowingLoadingVisual)
            {
                return;
            }

            m_IsShowingLoadingVisual = false;
            m_LoadingProgress = null;
            ApplyLoadingVisual(0.0f, restoreDefaults: true);
        }

        private void UpdateLoadingVisuals()
        {
            if (!m_IsShowingLoadingVisual)
            {
                return;
            }

            float elapsed = Time.realtimeSinceStartup - m_LoadingVisualStartTime;
            float fill;
            if (m_LoadingProgress is float progress)
            {
                fill = Mathf.Lerp(m_LoadingMinFill, 1.0f, Mathf.Clamp01(progress));
            }
            else if (elapsed < m_LoadingFillDuration)
            {
                fill = Mathf.Lerp(
                    m_LoadingMinFill,
                    m_LoadingMinFill,
                    elapsed / Mathf.Max(m_LoadingFillDuration, 0.0001f));
            }
            else
            {
                float pulse = 0.5f + 0.5f * Mathf.Sin(
                    (elapsed - m_LoadingFillDuration) * m_LoadingPulseFrequency * Mathf.PI * 2.0f);
                fill = m_LoadingMinFill + pulse * m_LoadingPulseAmplitude;
            }

            ApplyLoadingVisual(fill);
        }

        private void UpdateLoadingProgress(float progress)
        {
            if (!m_IsShowingLoadingVisual)
            {
                StartLoadingVisuals();
            }

            m_LoadingProgress = Mathf.Clamp01(progress);
            ApplyLoadingVisual(Mathf.Lerp(m_LoadingMinFill, 1.0f, m_LoadingProgress.Value));
        }

        private void ApplyLoadingVisual(float fill, bool restoreDefaults = false)
        {
            Renderer thumbnailRenderer = GetThumbnailRenderer();
            if (thumbnailRenderer == null)
            {
                return;
            }

            Material[] materials = thumbnailRenderer.materials;
            ApplyLoadingVisualToMaterials(materials, restoreDefaults ? 0.0f : fill);
            thumbnailRenderer.materials = materials;
            SyncTrackedLoadingVisualCopies(thumbnailRenderer, restoreDefaults ? 0.0f : fill);
        }

        private Renderer GetThumbnailRenderer()
        {
            return m_Mesh != null ? m_Mesh.GetComponent<Renderer>() : null;
        }

        private void TryPreloadDestinationSketch()
        {
            if (string.IsNullOrWhiteSpace(m_Destination) || SketchCatalog.m_Instance == null)
            {
                return;
            }

            foreach (var setType in new[]
                     {
                         SketchSetType.Curated,
                         SketchSetType.Liked,
                         SketchSetType.User,
                     })
            {
                var icosaSet = SketchCatalog.m_Instance.GetSet(setType) as IcosaSketchSet;
                if (icosaSet == null)
                {
                    continue;
                }

                if (!icosaSet.IsReadyForAccess)
                {
                    icosaSet.RequestRefresh();
                    continue;
                }

                if (!icosaSet.TryPreloadSketchForAssetId(m_Destination))
                {
                    continue;
                }

                return;
            }
        }

        private bool TryGetDestinationSketchInfo(
            out SketchSetType setType,
            out IcosaSketchSet icosaSet,
            out int sketchIndex,
            out SceneFileInfo sceneFileInfo)
        {
            setType = default;
            icosaSet = null;
            sketchIndex = -1;
            sceneFileInfo = null;

            if (string.IsNullOrWhiteSpace(m_Destination) || SketchCatalog.m_Instance == null)
            {
                return false;
            }

            foreach (var candidateSetType in new[]
                     {
                         SketchSetType.Curated,
                         SketchSetType.Liked,
                         SketchSetType.User,
                     })
            {
                var candidateSet = SketchCatalog.m_Instance.GetSet(candidateSetType) as IcosaSketchSet;
                if (candidateSet == null || !candidateSet.IsReadyForAccess)
                {
                    continue;
                }

                if (!candidateSet.TryGetSketchIndexForAssetId(m_Destination, out var candidateIndex))
                {
                    continue;
                }

                var candidateSceneFileInfo = candidateSet.GetSketchSceneFileInfo(candidateIndex);
                if (candidateSceneFileInfo == null)
                {
                    Debug.LogWarning(
                        $"Resolved destination '{m_Destination}' via {candidateSetType} set index {candidateIndex}, but SceneFileInfo was null on {name}");
                    return false;
                }

                setType = candidateSetType;
                icosaSet = candidateSet;
                sketchIndex = candidateIndex;
                sceneFileInfo = candidateSceneFileInfo;
                return true;
            }

            return false;
        }

        private void WaitForPreloadThenLoad(IcosaSketchSet icosaSet)
        {
            if (icosaSet == null || string.IsNullOrWhiteSpace(m_Destination))
            {
                return;
            }

            if (m_WaitForPreloadThenLoadCoroutine != null && m_WaitForPreloadDestination == m_Destination)
            {
                return;
            }

            StopWaitingForPreload();
            m_WaitForPreloadDestination = m_Destination;
            m_WaitForPreloadThenLoadCoroutine =
                StartCoroutine(WaitForPreloadThenLoadCoroutine(m_Destination, icosaSet));
        }

        private System.Collections.IEnumerator WaitForPreloadThenLoadCoroutine(
            string assetId,
            IcosaSketchSet icosaSet)
        {
            while (m_Destination == assetId && icosaSet != null && icosaSet.IsPreloadingSketchForAssetId(assetId))
            {
                yield return null;
            }

            m_WaitForPreloadThenLoadCoroutine = null;
            m_WaitForPreloadDestination = null;

            if (m_Destination != assetId)
            {
                yield break;
            }

            TryLoadDestinationSketch();
        }

        private bool m_BrushInside, m_WandInside, m_HeadInside, m_Focused;
        internal bool BrushInside => m_BrushInside;

        internal void ResetContact() => m_BrushInside = m_WandInside = m_HeadInside = m_Focused = false;

        private bool CheckHand(in TriggerHand hand, ref bool inside)
        {
            bool wasInside = inside;
            inside = false;
            // Losing tracking is not a release gesture.
            if (!hand.Position.HasValue) return false;
            var point = hand.Position.Value;
            inside = m_Collider.ClosestPoint(point) == point;
            return Settings.Gesture switch
            {
                TriggerGesture.Touch => inside && !wasInside,
                TriggerGesture.TouchEnd => !inside && wasInside,
                TriggerGesture.Grab => inside && hand.Pressed,
                TriggerGesture.Hit => !wasInside && hand.Strikes(m_Collider, inside),
                _ => false
            };
        }

        internal bool UpdateGesture(in TriggerHand brush, in TriggerHand wand, Vector3 head, bool focused)
        {
            if (m_Collider == null || !m_Collider.enabled) return false;
            switch (Settings.Gesture)
            {
                case TriggerGesture.LookAt:
                case TriggerGesture.Point:
                    bool started = focused && !m_Focused;
                    m_Focused = focused;
                    return started;
                case TriggerGesture.Enter:
                case TriggerGesture.Exit:
                    bool wasInside = m_HeadInside;
                    m_HeadInside = m_Collider.ClosestPoint(head) == head;
                    return wasInside != m_HeadInside && m_HeadInside == (Settings.Gesture == TriggerGesture.Enter);
                default:
                    // Update both hands even if the first one fires.
                    return CheckHand(brush, ref m_BrushInside) | CheckHand(wand, ref m_WandInside);
            }
        }

        public bool ActivateFromPointing() =>
            Settings.Gesture == TriggerGesture.PointAndClick && FireTrigger();

        internal bool FireTrigger()
        {
            if (!isActiveAndEnabled || !SketchControlsScript.m_Instance.IsViewOnly ||
                App.Instance.IsLoading() || !SaveLoadScript.m_Instance.IsSavingAllowed()) { return false; }

            if (Settings.Action == TriggerAction.LoadSketch)
            {
                if (string.IsNullOrEmpty(Destination)) { return false; }
                AudioManager.m_Instance?.PlayPopUpSound(transform.position);
                if (!SketchMemoryScript.m_Instance.IsMemoryDirty()) { return TryLoadDestinationSketch(); }
                var panel = PanelManager.m_Instance.GetActivePanelByType(
                    BasePanel.PanelType.AdminPanelViewOnly) as AdminPanel;
                return panel != null && panel.ConfirmTravel(this);
            }

            bool applied = false;
            var settings = Settings;
            for (int i = 0; i < settings.Count; ++i)
            {
                var entry = settings[i];
                if (entry.Action == TriggerAction.RunScript)
                {
                    if (entry.Script != null) { applied |= entry.Script.Run(entry); }
                    if (this == null || !SketchControlsScript.m_Instance.IsViewOnly || App.Instance.IsLoading())
                    {
                        return applied;
                    }
                    continue;
                }
                var target = entry.Target;
                if (target == null) { continue; }
                switch (entry.Action)
                {
                    case TriggerAction.ShowLayer: App.Scene.ShowLayer(target); break;
                    case TriggerAction.HideLayer: App.Scene.HideLayer(target); break;
                    case TriggerAction.ToggleLayer: App.Scene.ToggleLayerVisibility(target); break;
                    default: continue;
                }
                applied = true;
            }
            if (!applied) { return false; }
            AudioManager.m_Instance?.PlayPopUpSound(transform.position);
            return true;
        }

        public override bool DistanceToCollider(Ray ray, out float fDistance)
        {
            fDistance = 0.0f;
            if ((Settings.Gesture != TriggerGesture.PointAndClick && Settings.Gesture != TriggerGesture.Point) ||
                m_Collider == null ||
                !m_Collider.Raycast(ray, out RaycastHit hitInfo, 100.0f))
            {
                return false;
            }

            fDistance = hitInfo.distance;
            return true;
        }

        internal bool LookHit(Ray ray, out RaycastHit hit)
        {
            hit = default;
            return m_Collider != null && m_Collider.Raycast(ray, out hit, 100f);
        }

        internal void ContinueTravel(bool save)
        {
            if (!isActiveAndEnabled || !SketchControlsScript.m_Instance.IsViewOnly) { return; }
            if (save) { SketchControlsScript.m_Instance.StartCoroutine(SaveBeforeTravel()); }
            else { TryLoadDestinationSketch(); }
        }

        private System.Collections.IEnumerator SaveBeforeTravel()
        {
            var saves = SaveLoadScript.m_Instance;
            if (!saves.IsSavingAllowed() || !FileUtils.CheckDiskSpaceWithError(App.UserSketchPath()))
            {
                yield break;
            }
            SketchControlsScript.m_Instance.GenerateBestGuessSaveIcon();
            if (saves.SceneFile.Valid && saves.CanOverwriteSource)
            {
                yield return saves.SaveOverwrite();
            }
            else
            {
                yield return saves.SaveNewName();
            }
            if (this != null && saves.LastWriteSnapshotError == null &&
                !SketchMemoryScript.m_Instance.IsMemoryDirty())
            {
                ContinueTravel(false);
            }
        }

        private System.Collections.IEnumerator DownloadDestination()
        {
            yield return VrAssetService.m_Instance.LoadTiltFile(m_Destination, UpdateLoadingProgress);
            if (this != null) { StopLoadingVisuals(); }
        }

        private bool TryLoadDestinationSketch()
        {
            if (!SketchControlsScript.m_Instance.IsViewOnly) { return false; }
            if (string.IsNullOrWhiteSpace(m_Destination) || SketchCatalog.m_Instance == null)
            {
                Debug.LogWarning($"Cannot load destination. Destination empty or SketchCatalog unavailable on {name}");
                return false;
            }

            if (TryGetDestinationSketchInfo(out var setType, out var icosaSet, out var sketchIndex, out var sceneFileInfo))
            {
                if (!sceneFileInfo.Available)
                {
                    if (icosaSet.IsPreloadingSketchForAssetId(m_Destination))
                    {
                        StartLoadingVisuals();
                        WaitForPreloadThenLoad(icosaSet);
                        return true;
                    }

                    StartLoadingVisuals();
                    StartCoroutine(DownloadDestination());
                    return true;
                }

                StartLoadingVisuals();
                SketchControlsScript.m_Instance.IssueGlobalCommand(
                    SketchControlsScript.GlobalCommands.LoadWaitOnDownload,
                    sketchIndex,
                    (int)setType);
                return true;
            }

            Debug.LogWarning($"Portal destination '{m_Destination}' not found in Curated/Liked/User sketch sets. Using direct Icosa fetch on {name}");
            StartLoadingVisuals();
            StartCoroutine(DownloadDestination());
            return true;
        }
    }
} // namespace TiltBrush
