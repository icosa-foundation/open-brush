// Copyright 2026 The Open Brush Authors
// SPDX-License-Identifier: Apache-2.0

using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using AOT;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.NativeTypes;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.XR.OpenXR.Features;
#endif

namespace TiltBrush
{
#if UNITY_EDITOR
    [OpenXRFeature(UiName = "Open Brush: Depth Submission Scale",
        BuildTargetGroups = new[] { BuildTargetGroup.Standalone, BuildTargetGroup.Android },
        Company = "Open Brush",
        Desc = "Converts submitted depth clip distances from camera units to metres.",
        Version = "0.1.0",
        FeatureId = FeatureId)]
#endif
    public unsafe class OpenXRDepthSubmissionFeature : OpenXRFeature
    {
        public const string FeatureId = "org.openbrush.openxr.depthsubmissionscale";
        private const uint kDepthInfoType = 1000010000; // XR_TYPE_COMPOSITION_LAYER_DEPTH_INFO_KHR

        private delegate XrResult EndFrameDelegate(ulong session, XrFrameEndInfo* frameEndInfo);

        // Native code retains these function pointers, so root the delegates for its lifetime.
        private static readonly del_xrGetInstanceProcAddr s_GetProcCallback = GetInstanceProcAddr;
        private static readonly EndFrameDelegate s_EndFrameCallback = EndFrame;
        private static del_xrGetInstanceProcAddr s_GetProc;
        private static EndFrameDelegate s_EndFrame;
        private static volatile float s_UnitsToMetres = 1f;

        // EndFrame runs on the rendering thread. Reuse storage after the first frame.
        [ThreadStatic] private static List<DepthCorrection> s_Corrections;

        [StructLayout(LayoutKind.Sequential)]
        private struct NextHeader
        {
            public uint type;
            public NextHeader* next;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct DepthInfo
        {
            public uint type;
            public NextHeader* next;
            public XrSwapchainSubImage subImage;
            public float minDepth;
            public float maxDepth;
            public float nearZ;
            public float farZ;
        }

        private struct DepthCorrection
        {
            public DepthInfo* depth;
            public float nearZ;
            public float farZ;
        }

        protected override IntPtr HookGetInstanceProcAddr(IntPtr function)
        {
            // Rebind on each loader lifetime, including Play with domain reload disabled.
            s_GetProc = Marshal.GetDelegateForFunctionPointer<del_xrGetInstanceProcAddr>(function);
            s_EndFrame = null;
            s_UnitsToMetres = 1f;
            return Marshal.GetFunctionPointerForDelegate(s_GetProcCallback);
        }

        protected override bool OnInstanceCreate(ulong instance)
        {
            RenderPipelineManager.beginCameraRendering += BeginCameraRendering;
            return true;
        }

        protected override void OnInstanceDestroy(ulong instance)
        {
            RenderPipelineManager.beginCameraRendering -= BeginCameraRendering;
            s_UnitsToMetres = 1f;
            s_GetProc = null;
            s_EndFrame = null;
        }

        protected override void OnSessionDestroy(ulong session)
        {
            s_UnitsToMetres = 1f;
        }

        private static void BeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (!camera.stereoEnabled || camera.targetTexture != null) return;

            // Open Brush uses a uniformly scaled XR rig (10 camera units per metre).
            // Read Unity objects here, before rendering, rather than in the native callback.
            float scale = Mathf.Abs(camera.transform.lossyScale.z);
            s_UnitsToMetres = scale > 0f && !float.IsInfinity(scale) ? 1f / scale : 1f;
        }

        [MonoPInvokeCallback(typeof(del_xrGetInstanceProcAddr))]
        private static XrResult GetInstanceProcAddr(ulong instance, string name, ref IntPtr function)
        {
            XrResult result = s_GetProc(instance, name, ref function);
            if (result == XrResult.Success && name == "xrEndFrame" && function != IntPtr.Zero)
            {
                IntPtr callback = Marshal.GetFunctionPointerForDelegate(s_EndFrameCallback);
                if (function != callback)
                {
                    s_EndFrame = Marshal.GetDelegateForFunctionPointer<EndFrameDelegate>(function);
                    function = callback;
                }
            }
            return result;
        }

        [MonoPInvokeCallback(typeof(EndFrameDelegate))]
        private static XrResult EndFrame(ulong session, XrFrameEndInfo* frameEndInfo)
        {
            float unitsToMetres = s_UnitsToMetres;
            if (unitsToMetres == 1f || frameEndInfo == null)
                return s_EndFrame(session, frameEndInfo);

            var corrections = s_Corrections ??= new List<DepthCorrection>(4);
            try
            {
                for (uint layerIndex = 0; layerIndex < frameEndInfo->layerCount; layerIndex++)
                {
                    var layer = frameEndInfo->layers[layerIndex];
                    if (layer->Type != (uint)XrStructureType.CompositionLayerProjection) continue;

                    var projection = (XrCompositionLayerProjection*)layer;
                    for (uint viewIndex = 0; viewIndex < projection->ViewCount; viewIndex++)
                    {
                        var header = (NextHeader*)projection->Views[viewIndex].Next;
                        for (; header != null; header = header->next)
                        {
                            if (header->type == kDepthInfoType)
                                CorrectDepth((DepthInfo*)header, unitsToMetres, corrections);
                        }
                    }
                }

                return s_EndFrame(session, frameEndInfo);
            }
            finally
            {
                // Unity owns this memory and may reuse it. Restore exact original values
                // after submission, preventing accumulated scaling on subsequent frames.
                foreach (var correction in corrections)
                {
                    correction.depth->nearZ = correction.nearZ;
                    correction.depth->farZ = correction.farZ;
                }
                corrections.Clear();
            }
        }

        private static void CorrectDepth(DepthInfo* depth, float unitsToMetres,
            List<DepthCorrection> corrections)
        {
            // Views can reference the same extension structure. Convert it only once.
            foreach (var correction in corrections)
            {
                if (correction.depth == depth) return;
            }
            corrections.Add(new DepthCorrection
            {
                depth = depth, nearZ = depth->nearZ, farZ = depth->farZ
            });
            // Scaling both values preserves reversed Z and an infinite far plane.
            depth->nearZ *= unitsToMetres;
            depth->farZ *= unitsToMetres;
        }
    }
}
