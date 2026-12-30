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

using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Experimental.Rendering;
using System;
using System.Collections.Generic;

namespace TiltBrush
{

    // A class for managing GPU intersection requests.
    //
    // This class accepts intersection requests, processes them on the GPU, and provides access to those
    // results once they are ready. The caller is responsible for managing multiple concurrent requests
    // and ensuring those requests do not degrade the user experience.
    //
    // Use: Request an intersection, hold the FutureResult until IsReady is true, then process the
    // results.
    //
    // Future work: add a mechanism to pipeline requests and ensure never more than one texture is read
    // back from the GPU on any given frame.
    //
    public class GpuIntersector : MonoBehaviour
    {
        public delegate bool ResultReader();

        public struct BatchResult
        {
            // The widget in which the triangle exists.
            // This is mutually exclusive with subset.
            public GrabWidget widget;
            // The batch in which the triangle exists.
            // This is mutually exclusive with widget.
            public BatchSubset subset;
        }

        public struct ModelResult
        {
            // The widget in which the intersected model exists.
            public GrabWidget widget;
        }

        // The size of the square texture used to read back results from the GPU.
        // We read the full hi-res RT directly (no downsample blit) - on URP+Vulkan
        // Graphics.Blit corrupts channel data (forces R==G), so we skip it.
        private const int kTexSize = 64;

        // Batch Id is 16 bits long. Given that our batches have ~10,000 triangles each, this gives us
        // enough space for ~65,000,000,000 triangles in a scene. That should be enough.
        static private ushort sm_BatchIdCounter = 1;

        // It would be possible to eventually wrap around the batch ids, and in the case where the
        // batch id is zero, one triangle on that stroke will not be able to be selected, but otherwise
        // it is fine.
        public static ushort GetNextBatchId()
        {
            return sm_BatchIdCounter++;
        }

        [SerializeField] private Shader m_IntersectionShader;
        [SerializeField] private Shader m_IntersectionShaderFallback;
        [SerializeField] private Shader m_DownsampleShader;
        [SerializeField] private ComputeShader m_ComputeCopyShader;

        private Material m_DownsampleMat;
        private RenderTextureDescriptor m_ResultTextureDescriptor;
        private readonly HashSet<RenderTexture> m_ActiveResultTextures = new();
        private Camera m_IntersectionCamera;
        private List<ResultReader> m_activeResults = new List<ResultReader>();

        // Material wrapping the chosen intersection shader (geom vs fallback decided once at Awake).
        // Used by the CommandBuffer-based render path that replaces Camera.RenderWithShader, which
        // does not reliably substitute shaders under URP on Android/Vulkan.
        private Material m_IntersectionMaterial;
        private CommandBuffer m_IntersectionCB;

        // Speculative URP fallback: cache the main VR camera so the
        // beginCameraRendering callback can filter to it.
        private Camera m_MainVrCamera;
        private int m_LastDispatchFrame = -1;

        private void Start()
        {
            m_MainVrCamera = App.VrSdk.GetVrCamera();
            m_MainVrCamera.gameObject
                .GetComponent<RenderWrapper>().ReadBackTextures += ReadResultsDispatchCallback;

            // Speculative fix for Android URP: RenderWrapper.OnPreCull may not fire
            // (or may fire too late) under URP on Android. Subscribe to URP's own
            // per-camera-rendering event as a parallel readback trigger. Guarded so
            // we never dispatch more than once per frame across all paths.
            RenderPipelineManager.beginCameraRendering += OnUrpBeginCameraRendering;

            // Compute kernel (blit tex -> buffer) setup.
            int pixelCount = kTexSize * kTexSize;
            int kPixelBytes = System.Runtime.InteropServices.Marshal.SizeOf(typeof(Color));
            int kernel = m_ComputeCopyShader.FindKernel("CopyToBuffer");
            FutureResult.sm_ReadbackBuffer = new ComputeBuffer(pixelCount, kPixelBytes, ComputeBufferType.Default);
            FutureResult.sm_ReadbackBufferStorage = new uint[pixelCount];
            FutureResult.sm_ReadbackBuffer.SetData(FutureResult.sm_ReadbackBufferStorage);
            FutureResult.sm_ComputeCopyShader = m_ComputeCopyShader;
            FutureResult.sm_CopyKernel = kernel;
            FutureResult.sm_ComputeCopyShader = m_ComputeCopyShader;
            m_ComputeCopyShader.SetBuffer(kernel, "OutputBuffer", FutureResult.sm_ReadbackBuffer);

            // Shutdown hook to fix a warning in-editor.
            App.Instance.AppExit += OnGuaranteedAppQuit;
        }

        private void OnGuaranteedAppQuit()
        {
            // Technically we never need to do this, since it only happens before App quit, however it's
            // needed to keep the in-editor state clean; without this warnings will be spewed.
            FutureResult.sm_ReadbackBuffer.Dispose();
        }

        private void OnDestroy()
        {
            RenderPipelineManager.beginCameraRendering -= OnUrpBeginCameraRendering;
            if (m_MainVrCamera != null)
            {
                var renderWrapper = m_MainVrCamera.GetComponent<RenderWrapper>();
                if (renderWrapper != null)
                {
                    renderWrapper.ReadBackTextures -= ReadResultsDispatchCallback;
                }
            }
            foreach (RenderTexture texture in m_ActiveResultTextures)
            {
                RenderTexture.ReleaseTemporary(texture);
            }
            m_ActiveResultTextures.Clear();
            if (m_IntersectionCB != null) { m_IntersectionCB.Release(); m_IntersectionCB = null; }
            if (m_IntersectionMaterial != null) { Destroy(m_IntersectionMaterial); m_IntersectionMaterial = null; }
        }

        private void OnUrpBeginCameraRendering(ScriptableRenderContext ctx, Camera cam)
        {
            // Filter to the main VR camera only; the intersection camera itself also
            // raises this event and would cause recursion.
            if (cam != m_MainVrCamera) return;

            ReadResultsDispatchCallback();
        }

        // This method only exists to avoid adding and removing callbacks for every intersection request,
        // which generates garbage. In practice this saves ~0.7k of garbage for every request.
        private void ReadResultsDispatchCallback()
        {
            // Guard: never dispatch more than once per frame across all trigger paths
            // (RenderWrapper.OnPreCull, URP beginCameraRendering).
            if (m_LastDispatchFrame == Time.frameCount) return;
            m_LastDispatchFrame = Time.frameCount;

            for (int i = 0; i < m_activeResults.Count; i++)
            {
                if (m_activeResults[i]())
                {
                    m_activeResults.RemoveAt(i);
                    i--;
                }
            }
        }

        // -------------------------------------------------------------------------------------------- //
        // Intersection Public API
        // -------------------------------------------------------------------------------------------- //

        // Detects intersections, but does not return the exact batches or triangles which were
        // intersected.
        public FutureBatchResult RequestBatchIntersection(Vector3 vDetectionCenter_GS,
                                                          float radius_GS,
                                                          int renderCullingMask)
        {
            if (!enabled)
            {
                return null;
            }
            UnityEngine.Profiling.Profiler.BeginSample("RenderIntersection");
            RenderTexture tex = RenderIntersection(vDetectionCenter_GS, radius_GS, renderCullingMask);
            UnityEngine.Profiling.Profiler.EndSample();
            ResultReader resultReader;
            var ret = new FutureBatchResult(
                tex, null, maxResults: 1, ReleaseResultTexture, resultReader: out resultReader);
            m_activeResults.Add(resultReader);
            return ret;
        }

        // Detects intersections and outputs the exact batches and triangles intersected into the given
        // output buffer.
        public FutureBatchResult RequestBatchIntersections(Vector3 vDetectionCenter_GS,
                                                           float radius_GS,
                                                           List<BatchResult> resultsOut,
                                                           byte maxResults,
                                                           int renderCullingMask)
        {
            if (!enabled)
            {
                return null;
            }
            UnityEngine.Profiling.Profiler.BeginSample("RenderIntersection");
            RenderTexture tex = RenderIntersection(vDetectionCenter_GS, radius_GS, renderCullingMask);
            UnityEngine.Profiling.Profiler.EndSample();
            ResultReader resultReader;
            var ret = new FutureBatchResult(
                tex, resultsOut, maxResults, ReleaseResultTexture, out resultReader);
            m_activeResults.Add(resultReader);
            return ret;
        }

        // Detects intersections, but does not return the exact models or triangles which were
        // intersected.
        public FutureModelResult RequestModelIntersections(Vector3 vDetectionCenter_GS,
                                                           float radius_GS,
                                                           List<ModelResult> resultsOut,
                                                           byte maxResults,
                                                           int renderCullingMask)
        {
            if (!enabled)
            {
                return null;
            }
            UnityEngine.Profiling.Profiler.BeginSample("RenderIntersection");
            RenderTexture tex = RenderIntersection(vDetectionCenter_GS, radius_GS, renderCullingMask);
            UnityEngine.Profiling.Profiler.EndSample();
            ResultReader resultReader;
            var ret = new FutureModelResult(
                tex, resultsOut, maxResults, ReleaseResultTexture, out resultReader);
            m_activeResults.Add(resultReader);
            return ret;
        }

        // TODO: Implement RequestModelIntersections() that returns the exact model and triangles
        // intersected.

        // -------------------------------------------------------------------------------------------- //
        // Private lifecycle methods
        // -------------------------------------------------------------------------------------------- //
        void Awake()
        {
            m_IntersectionCamera = GetComponent<Camera>();
            // Don't let URP include this camera in its render loop. We only use it
            // for its projection-matrix setup; the actual draws go through a CommandBuffer.
            m_IntersectionCamera.enabled = false;

            // WARNING: All textures must be LINEAR and sample filter modes should be POINT, to avoid
            //          interpolating or remapping the output batch and triangle IDs.
            m_DownsampleMat = new Material(m_DownsampleShader);

            // Pick the intersection shader once per session (the geom-vs-fallback decision
            // is per-platform, not per-frame) and wrap in a Material for CommandBuffer.DrawRenderer.
            m_IntersectionMaterial = new Material(
                App.Config.GeometryShaderSuppported
                    ? m_IntersectionShader
                    : m_IntersectionShaderFallback);
            m_IntersectionCB = new CommandBuffer { name = "GpuIntersector" };

            // Note: This was previously 512, but I could not detect any difference between
            // 512 and 64. The 64x64 texture uses 1/64th of the memory bandwidth, which is important on
            // mobile.
            int size = 64;
            // Use an explicit linear UNorm format so platforms (notably URP on Android) cannot
            // reinterpret the texture as sRGB, which would corrupt the packed-int byte contents.
            m_ResultTextureDescriptor = new RenderTextureDescriptor(size, size,
                GraphicsFormat.R8G8B8A8_UNorm, depthBufferBits: 16)
            {
                sRGB = false,
                msaaSamples = 1,
                useMipMap = false,
                autoGenerateMips = false,
            };
        }

        private void ReleaseResultTexture(RenderTexture texture)
        {
            if (texture != null && m_ActiveResultTextures.Remove(texture))
            {
                RenderTexture.ReleaseTemporary(texture);
            }
        }


        // -------------------------------------------------------------------------------------------- //
        // Private Internals
        // -------------------------------------------------------------------------------------------- //

        // Performs stroke intersection on the GPU, but does not immediately read back the result.
        private RenderTexture RenderIntersection(
            Vector3 vDetectionCenter_GS, float radius_GS, int renderCullingMask)
        {
            // Global uniforms read by the intersection shader's SphereInTriangle test.
            Shader.SetGlobalVector("vSphereCenter", vDetectionCenter_GS);
            Shader.SetGlobalFloat("fSphereRad", radius_GS);
            float radiusSquared = radius_GS * radius_GS;

            // Set up the camera's orthographic frustum centered on the detection sphere.
            // The camera itself never renders (it's disabled) - we only use its matrices.
            m_IntersectionCamera.transform.position = vDetectionCenter_GS;
            m_IntersectionCamera.transform.rotation = ViewpointScript.Head.rotation;
            m_IntersectionCamera.nearClipPlane = -radius_GS;
            m_IntersectionCamera.farClipPlane = radius_GS;
            m_IntersectionCamera.orthographicSize = radius_GS;

            RenderTexture resultTexture =
                RenderTexture.GetTemporary(m_ResultTextureDescriptor);
            resultTexture.filterMode = FilterMode.Point;
            m_ActiveResultTextures.Add(resultTexture);

            // CommandBuffer-driven render. Replaces Camera.RenderWithShader, which does not
            // reliably substitute shaders under URP on Android/Vulkan.
            m_IntersectionCB.Clear();
            m_IntersectionCB.SetViewProjectionMatrices(
                m_IntersectionCamera.worldToCameraMatrix,
                GL.GetGPUProjectionMatrix(m_IntersectionCamera.projectionMatrix, true));
            m_IntersectionCB.SetRenderTarget(resultTexture);
            m_IntersectionCB.ClearRenderTarget(true, true, Color.clear);

            // Brush strokes. Iterate ALL canvases (main + selection + layers), not just the
            // active one, because selection-tool grip detection asks for intersections on the
            // SelectionCanvas layer specifically, and selected strokes live there. The per-renderer
            // layer-mask check below mirrors the original Camera.cullingMask semantics.
            foreach (var canvas in App.Scene.AllCanvases)
            {
                if (canvas == null || !canvas.gameObject.activeInHierarchy) continue;
                foreach (var batch in canvas.BatchManager.AllBatches())
                {
                    var r = batch.GetComponent<MeshRenderer>();
                    if (r == null || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                    DrawIntersectionCandidate(r, renderCullingMask, vDetectionCenter_GS, radiusSquared);
                }
            }

            // Widgets (models / images / stencils / lights / video). Each widget's child
            // renderers share the widget's _BatchID via HierarchyUtils.RecursivelySetMaterialBatchID.
            if (WidgetManager.m_Instance != null)
            {
                foreach (var w in WidgetManager.m_Instance.ActiveGrabWidgets)
                {
                    if (w == null || w.m_WidgetScript == null) continue;
                    var renderers = w.m_WidgetScript.GetComponentsInChildren<Renderer>(false);
                    for (int i = 0; i < renderers.Length; i++)
                    {
                        DrawIntersectionCandidate(renderers[i], renderCullingMask, vDetectionCenter_GS, radiusSquared);
                    }
                }
            }

            Graphics.ExecuteCommandBuffer(m_IntersectionCB);

            // We bypass the legacy downsample blit (which corrupts channels on URP+Vulkan)
            // and return the hi-res RT directly. The compute-shader readback handles the full
            // 64x64 tex (4096 texels) - still trivial bandwidth.
            return resultTexture;
        }

        private void DrawIntersectionCandidate(Renderer renderer, int layerMask, Vector3 center, float radiusSquared)
        {
            if (((1 << renderer.gameObject.layer) & layerMask) == 0) return;

            // DrawRenderer bypasses camera culling. Keep tangential hits for the shader's triangle test.
            if (renderer.bounds.SqrDistance(center) > radiusSquared) return;

            int subMeshCount = 1;
            if (renderer is SkinnedMeshRenderer skinnedMeshRenderer &&
                skinnedMeshRenderer.sharedMesh != null)
            {
                subMeshCount = skinnedMeshRenderer.sharedMesh.subMeshCount;
            }
            else if (renderer is MeshRenderer &&
                renderer.TryGetComponent(out MeshFilter meshFilter) &&
                meshFilter.sharedMesh != null)
            {
                subMeshCount = meshFilter.sharedMesh.subMeshCount;
            }

            for (int subMesh = 0; subMesh < subMeshCount; subMesh++)
            {
                m_IntersectionCB.DrawRenderer(
                    renderer, m_IntersectionMaterial, subMesh, 0);
            }
        }

        // ------------------------------------------------------------------------------------------ //
        // FutureResult Classes
        // ------------------------------------------------------------------------------------------ //

        // A handle which clients hold while the intersection request is being processed.
        public abstract class FutureResult
        {
            protected RenderTexture m_ResultTex;
            protected int m_ResultCount;
            protected byte m_MaxResults;
            protected int m_StartFrame;
            private Action<RenderTexture> m_ReleaseTexture;

            // Not thread safe, but we can never have multiple threads reading from the GPU anyway.
            internal static int sm_CopyKernel;
            internal static uint[] sm_ReadbackBufferStorage;
            internal static ComputeBuffer sm_ReadbackBuffer;
            internal static ComputeShader sm_ComputeCopyShader;

            // A pool of size one
            internal static HashSet<object> sm_pool = null;

            protected static HashSet<object> AllocateHashSet()
            {
                var ret = System.Threading.Interlocked.Exchange(ref sm_pool, null);
                if (ret == null)
                {
                    ret = new HashSet<object>(new ReferenceComparer<object>());
                }
                return ret;
            }

            protected static void DeallocateHashSet(HashSet<object> obj)
            {
                obj.Clear();
                sm_pool = obj;
            }


            public FutureResult(
                RenderTexture texture, byte maxResults, Action<RenderTexture> releaseTexture,
                out ResultReader resultReader)
            {
                m_ResultTex = texture;
                m_MaxResults = maxResults;
                m_ResultCount = -1;
                m_StartFrame = Time.frameCount;
                m_ReleaseTexture = releaseTexture;

                int pixelCount = m_ResultTex.width * m_ResultTex.height;
                Debug.Assert(sm_ReadbackBufferStorage.Length == pixelCount);

                // Schedule the texture to be read back at an optimal point that causes the least GPU
                // disruption. In particulary, we don't want to read the texture while the GPU is full, which
                // requires the CPU to wait while the GPU drains.
                resultReader = ReadResultsCallback;
            }

            // Returns true when results are ready to be queried, indicating that it is safe to call
            // GetResults() and HasAnyIntersections().
            public bool IsReady
            {
                get
                {
                    return m_ResultCount >= 0;
                }
            }

            public int StartFrame
            {
                get
                {
                    return m_StartFrame;
                }
            }

            // Returns true if any intersections occured.
            // This method may not be called until IsReady == true.
            public bool HasAnyIntersections()
            {
                if (!IsReady)
                {
                    throw new System.Exception("This function may not be called while IsReady == false");
                }
                return m_ResultCount > 0;
            }

            private bool ReadResultsCallback()
            {
                // Add a one frame delay to avoid thrashing the GPU.
                if (m_StartFrame == Time.frameCount)
                {
                    return false;
                }

                // Readback the actual results.
                UnityEngine.Profiling.Profiler.BeginSample("Intersection: ReadResults");
                OnReadResults();
                UnityEngine.Profiling.Profiler.EndSample();

                // returning true indicates the result has been read, removing this callback from the queue.
                return true;
            }

            //
            // Copy the texture back to the CPU.
            // WARNING: The array returned from this method is shared & not thread safe.
            //
            protected uint[] GetTextureColors()
            {
                UnityEngine.Profiling.Profiler.BeginSample("Intersection: Readback Texture");

                // Only set the InputTexture, since the OutputBuffer never changes.
                sm_ComputeCopyShader.SetTexture(sm_CopyKernel, "InputTexture", m_ResultTex);
                // Dispatch kTexSize/4 groups in each dimension - the compute shader uses
                // [numthreads(4,4,1)], so 16x16 groups covers a 64x64 texture.
                int groups = kTexSize / 4;
                sm_ComputeCopyShader.Dispatch(sm_CopyKernel, groups, groups, 1);

                // Read data without allocating new memory.
                sm_ReadbackBuffer.GetData(sm_ReadbackBufferStorage);
                uint[] resultColors = sm_ReadbackBufferStorage;

                m_ReleaseTexture(m_ResultTex);
                m_ResultTex = null;
                m_ReleaseTexture = null;

                UnityEngine.Profiling.Profiler.EndSample();

                return resultColors;
            }

            abstract protected void OnReadResults();
        }

        // ------------------------------------------------------------------------------------------ //
        // FutureBatchResult
        // ------------------------------------------------------------------------------------------ //

        // Handle specifically for returning stroke batch intersections.
        public class FutureBatchResult : FutureResult
        {
            private List<BatchResult> m_ResultList;

            // Sets up a FutureBatchResult to be read from texture with maxResults stored in results.
            // Note that when results is null or maxResults < 1, exact triangle intersections will not be
            // captured, as a performance optimization.
            // Pass:
            //   results - if non-null, will be cleared and refilled by the time IsReady=true
            public FutureBatchResult(
                RenderTexture texture, List<BatchResult> results, byte maxResults,
                Action<RenderTexture> releaseTexture, out ResultReader resultReader) :
                base(texture, maxResults, releaseTexture, out resultReader)
            {
                m_ResultList = results;
            }

            // Returns the exact batches and triangles intersected.
            // This method may not be called until IsReady == true.
            public List<BatchResult> GetResults()
            {
                if (!IsReady)
                {
                    throw new System.Exception("This function may not be called while IsReady == false");
                }
                if (m_ResultList == null)
                {
                    throw new System.Exception("Results were not included in this request");
                }
                return m_ResultList;
            }

            // ------------------------------------------------------------------------------------------ //
            // Private Internals
            // ------------------------------------------------------------------------------------------ //

            override protected void OnReadResults()
            {
                // Mark results as ready.
                m_ResultCount = 0;
                if (m_ResultList != null)
                {
                    m_ResultList.Clear();
                }

                uint[] resultColors = GetTextureColors();

                //
                // Process the color buffer into result objects, if requested.
                //
                UnityEngine.Profiling.Profiler.BeginSample("Intersection: Process Results");
                HashSet<object> seen = AllocateHashSet();

                uint c;

                for (int i = 0; i < resultColors.Length; i++)
                {
                    if (m_ResultCount == m_MaxResults)
                    {
                        break;
                    }

                    c = resultColors[i];

                    if (c > 0)
                    {
                        // Don't bother looking up the batch if the exact result set wasn't requested.
                        if (m_ResultList == null)
                        {
                            m_ResultCount++;
                            continue;
                        }

                        // TODO: the Color32 -> object lookup is deterministic and O(n), so 'seen'
                        // should store the Color32, not the object.

                        int triIndex = (int)(c & 0xffff) * 3;
                        ushort batchId = (ushort)((c & 0xffff0000) >> 16);
                        GrabWidget widget = null;
                        Batch batch = null;
                        BatchSubset subset = null;

                        // See if this batch refers to a brush stroke.
                        batch = App.ActiveCanvas.BatchManager.GetBatch(batchId);
                        if (batch != null)
                        {
                            // TODO: move this into Batch, so can do binary search if necessary
                            for (int j = 0; j < batch.m_Groups.Count; j++)
                            {
                                BatchSubset bs = batch.m_Groups[j];
                                if (triIndex >= bs.m_iTriIndex && triIndex < bs.m_iTriIndex + bs.m_nTriIndex)
                                {
                                    subset = bs;
                                    break;
                                }
                            }

                            // A stroke may be deleted by the time this executes. This is due to the delay between
                            // sending an intersection request and processing the results.
                            if (subset == null)
                            {
                                // This actually happens in practice!
                                // TODO: investigate if it's okay
                                // Debug.LogWarningFormat(
                                //     "Unexpected: Nonexistent subset for c = {0:x} {1:x}",
                                //     (ushort)(c >> 16),
                                //     (ushort)(c & 0xffff));
                                continue;
                            }

                            if (!seen.Add(subset))
                            {
                                continue;
                            }
                        }
                        else
                        {
                            // Not a brush stroke?  See if this is a widget.
                            widget = WidgetManager.m_Instance.GetBatch(batchId);

                            // A widget may be deleted by the time this executes. This is due to the delay between
                            // sending an intersection request and processing the results.
                            if (widget == null)
                            {
                                continue;
                            }

                            if (!seen.Add(widget))
                            {
                                continue;
                            }
                        }

                        // A batch should never be null, but in the future that may change. This is possible due
                        // to the delay between sending an intersection request and processing the results.
                        if (batch == null && widget == null)
                        {
                            Debug.LogWarningFormat(
                                "Unexpected: Null batch {0} and widget {1}",
                                ReferenceEquals(batch, null), ReferenceEquals(widget, null));
                            continue;
                        }

                        // These cannot both be valid.
                        Debug.Assert(subset == null || widget == null);
                        m_ResultList.Add(
                            new BatchResult { widget = widget, subset = subset });
                        m_ResultCount++;
                    }
                }

                DeallocateHashSet(seen);
                UnityEngine.Profiling.Profiler.EndSample();
            }
        }

        // ------------------------------------------------------------------------------------------ //
        // FutureModelResult
        // ------------------------------------------------------------------------------------------ //

        // Handle specifically for returning model intersections.
        public class FutureModelResult : FutureResult
        {
            private List<ModelResult> m_ResultList;

            // Sets up a FutureModelResult to be read from texture with maxResults stored in results.
            // Note that when results is null or maxResults < 1, exact triangle intersections will not be
            // captured, as a performance optimization.
            public FutureModelResult(
                RenderTexture texture, List<ModelResult> results, byte maxResults,
                Action<RenderTexture> releaseTexture, out ResultReader resultReader) :
                base(texture, maxResults, releaseTexture, out resultReader)
            {
                m_ResultList = results;
            }

            // This method may not be called until IsReady == true.
            // TODO: Implement triangle lookup in ReadResults() to populate this data correctly.
            public List<ModelResult> GetResults()
            {
                throw new System.NotImplementedException();
            }

            // ------------------------------------------------------------------------------------------ //
            // Private Internals
            // ------------------------------------------------------------------------------------------ //

            override protected void OnReadResults()
            {
                // Mark results as ready.
                m_ResultCount = 0;
                if (m_ResultList != null)
                {
                    m_ResultList.Clear();
                }

                uint[] resultColors = GetTextureColors();

                //
                // Process the color buffer into result objects, if requested.
                //
                UnityEngine.Profiling.Profiler.BeginSample("Intersection: Process Model Results");
                HashSet<object> seen = AllocateHashSet();
                uint c;

                for (int i = 0; i < resultColors.Length; i++)
                {
                    if (m_ResultCount == m_MaxResults)
                    {
                        break;
                    }

                    c = resultColors[i];

                    if (c > 0)
                    {
                        // Don't bother looking up the batch if the exact result set wasn't requested.
                        if (m_ResultList == null)
                        {
                            m_ResultCount++;
                            continue;
                        }

                        ushort batchId = (ushort)((c & 0xffff0000) >> 16);
                        GrabWidget widget = WidgetManager.m_Instance.GetBatch(batchId);
                        if (widget == null)
                        {
                            continue;
                        }

                        if (!seen.Add(widget))
                        {
                            continue;
                        }

                        m_ResultList.Add(new ModelResult { widget = widget });
                        m_ResultCount++;
                    }
                }

                DeallocateHashSet(seen);
                UnityEngine.Profiling.Profiler.EndSample();
            }
        }

    }
} // namespace TiltBrush
