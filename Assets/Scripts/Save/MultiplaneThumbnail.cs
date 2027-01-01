// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using UnityEngine;
using UnityEngine.Playables;

namespace TiltBrush
{
    // 16 near-to-far layers, bottom row first, premultiplied RGBA8.
    // RGB includes emission and can exceed alpha. No file-controlled allocation sizes.
    public static class MultiplaneThumbnail
    {
        // The gallery uses the central 86%, leaving 275 pixels across the large tile.
        public const int Size = 320;
        private const int LegacySize = 128;
        public const int Layers = 16;
        private const int LayerBytes = Size * Size * 4;
        public const int ByteCount = LayerBytes * Layers;
        private const int LegacyMagic = 0x3149504d; // MPI1, fixed at 128
        private const int Magic = 0x3249504d; // MPI2, includes layer width

        public static bool IsSupported => SystemInfo.supports2DArrayTextures;

        // Only the managed codec and the archive reader run on worker threads.
        public static byte[] Encode(byte[] pixels)
        {
            if (pixels == null || pixels.Length != ByteCount)
                throw new ArgumentException(nameof(pixels));
            using var result = new MemoryStream();
            using var writer = new BinaryWriter(result);
            writer.Write(Magic);
            writer.Write(0);
            writer.Write(Size);
            using (var gzip = new GZipStream(result, System.IO.Compression.CompressionLevel.Fastest, true))
                gzip.Write(pixels, 0, pixels.Length);
            result.Position = 4;
            writer.Write(checked((int)result.Length - 12));
            return result.ToArray();
        }

        public static byte[] Decode(Stream source)
        {
            if (source == null) return null;
            try
            {
                using var reader = new BinaryReader(source, System.Text.Encoding.UTF8, true);
                int magic = reader.ReadInt32();
                if (magic != Magic && magic != LegacyMagic) return null;
                int length = reader.ReadInt32();
                int size = magic == LegacyMagic ? LegacySize : reader.ReadInt32();
                if (size != LegacySize && size != Size) return null;
                int byteCount = size * size * 4 * Layers;
                if (length < 18 || length > byteCount + 4096) return null;
                var compressed = reader.ReadBytes(length);
                if (compressed.Length != length || source.ReadByte() != -1) return null;
                using var gzip = new GZipStream(new MemoryStream(compressed), CompressionMode.Decompress);
                var pixels = new byte[byteCount];
                for (int offset = 0; offset < pixels.Length;)
                {
                    int read = gzip.Read(pixels, offset, pixels.Length - offset);
                    if (read == 0) return null;
                    offset += read;
                }
                return gzip.ReadByte() == -1 ? pixels : null;
            }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
        }

        internal static byte[] Read(DiskSceneFileInfo info)
        {
            try
            {
                using var stream = info.GetReadStream(TiltFile.FN_MULTIPLANE);
                var pixels = Decode(stream);
                if (pixels != null) ExtendSurfaceEdges(pixels);
                return pixels;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"Skipping optional thumbnail: {ex.Message}");
                return null;
            }
        }

        // A continuous surface can split across two slices. At an angle the shader
        // pulls them apart. Extend matching colours underneath the opaque side of
        // the split before mip generation, leaving the straight-on composite intact.
        static void ExtendSurfaceEdges(byte[] pixels)
        {
            int size = pixels.Length == ByteCount ? Size : LegacySize;
            int row = size * 4;
            int layer = size * row;
            // GalleryIcon clamps the total UV displacement to +/-0.069.
            // Include a texel for bilinear filtering at the maximum adjacent shift.
            int padding = 1 + (int)Math.Ceiling(0.138 * size / (Layers - 1));

            // Process far to near so padding never propagates into another slice.
            for (int slice = Layers - 2; slice >= 0; --slice)
            {
                int p = slice * layer;
                for (int y = 0; y < size; ++y)
                    for (int x = 0; x < size; ++x, p += 4)
                    {
                        if (pixels[p + 3] != 255) continue;
                        if (x > 0 && pixels[p - 4 + 3] == 0) Extend(p, 4, size - x);
                        if (x + 1 < size && pixels[p + 4 + 3] == 0) Extend(p, -4, x + 1);
                        if (y > 0 && pixels[p - row + 3] == 0) Extend(p, row, size - y);
                        if (y + 1 < size && pixels[p + row + 3] == 0) Extend(p, -row, y + 1);
                    }
            }

            void Extend(int p, int step, int available)
            {
                int adjacent = p - step + layer;
                if (pixels[adjacent + 3] != 255) return;
                // Avoid bridging unrelated silhouettes or painting over transparency.
                const int tolerance = 24;
                int count = Math.Min(padding, available);
                for (int j = 0; j < count; ++j, p += step)
                {
                    if (pixels[p + 3] != 255 ||
                        Math.Abs(pixels[p] - pixels[adjacent]) > tolerance ||
                        Math.Abs(pixels[p + 1] - pixels[adjacent + 1]) > tolerance ||
                        Math.Abs(pixels[p + 2] - pixels[adjacent + 2]) > tolerance) break;
                    Buffer.BlockCopy(pixels, p, pixels, p + layer, 4);
                }
            }
        }

        internal static Texture2DArray Upload(byte[] pixels)
        {
            if (pixels == null) return null;
            Texture2DArray texture = null;
            try
            {
                int size = pixels.Length == ByteCount ? Size : LegacySize;
                int layerBytes = size * size * 4;
                texture = new Texture2DArray(size, size, Layers, TextureFormat.RGBA32, true, true)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear
                };
                for (int i = 0; i < Layers; ++i)
                    texture.SetPixelData(pixels, 0, i, i * layerBytes);
                texture.Apply(true, true);
                return texture;
            }
            catch (Exception ex)
            {
                UnityEngine.Object.Destroy(texture);
                Debug.LogWarning($"Skipping optional thumbnail: {ex.Message}");
                return null;
            }
        }

        // Keep equal steps in disparity across the artwork. The two end slices
        // also collect everything between the artwork and the camera clip planes.
        public static float[] ClipPlanes(float near, float far, float first, float last)
        {
            float[] clips = new float[Layers + 1];
            clips[0] = near;
            clips[Layers] = far;
            last = Mathf.Clamp(last, near, far);
            first = Mathf.Clamp(first, Mathf.Max(near, last / 8f), last);
            if (!(last > first * 1.001f)) return null;
            for (int i = 1; i < Layers; ++i)
                clips[i] = 1f / Mathf.Lerp(1f / first, 1f / last, (float)i / Layers);
            return clips;
        }

        static float[] FindPlanes(Camera camera)
        {
            var frustum = GeometryUtility.CalculateFrustumPlanes(camera);
            var forward = camera.transform.forward;
            var extentAxis = new Vector3(Mathf.Abs(forward.x), Mathf.Abs(forward.y), Mathf.Abs(forward.z));
            float first = camera.farClipPlane, last = camera.nearClipPlane;
            foreach (var canvas in App.Scene.LayerCanvases)
            {
                if (canvas == null || !canvas.gameObject.activeInHierarchy) continue;
                foreach (var renderer in canvas.GetComponentsInChildren<Renderer>())
                {
                    if (!renderer.enabled || (camera.cullingMask & (1 << renderer.gameObject.layer)) == 0)
                        continue;
                    var bounds = renderer.bounds;
                    if (!GeometryUtility.TestPlanesAABB(frustum, bounds)) continue;
                    float centre = Vector3.Dot(forward, bounds.center - camera.transform.position);
                    float radius = Vector3.Dot(extentAxis, bounds.extents);
                    first = Mathf.Min(first, centre - radius);
                    last = Mathf.Max(last, centre + radius);
                }
            }
            return ClipPlanes(camera.nearClipPlane, camera.farClipPlane, first, last);
        }

        // The brush shaders don't all write meaningful alpha. Rendering against
        // black gives premultiplied colour. White minus black gives transmission.
        // Use the least clipped channel when an additive brush saturates a channel.
        public static byte Opacity(Color32 black, Color32 white)
        {
            int transmission = Math.Max(white.r - black.r, Math.Max(white.g - black.g, white.b - black.b));
            return (byte)(255 - Math.Max(0, transmission));
        }

        public sealed class Capture : IDisposable
        {
            readonly byte[] m_Pixels = new byte[ByteCount];
            readonly List<Action> m_RestorePlayback = new List<Action>();
            readonly Dictionary<Texture, RenderTexture> m_VideoFrames = new Dictionary<Texture, RenderTexture>();
            readonly List<(VideoWidget widget, Texture live, RenderTexture frame)> m_VideoBindings =
                new List<(VideoWidget, Texture, RenderTexture)>();
            float[] m_Clips;
            Texture2D m_Readback;
            public byte[] Pixels { get; private set; }
            public byte[] FlatThumbnail { get; private set; }

            // Freeze only active model instances. Changing speed preserves the current
            // sample time, clip selection and loop state without restarting playback.
            void HoldModelPose(ModelWidget model)
            {
                foreach (var animation in model.GetComponentsInChildren<Animation>())
                {
                    if (!animation.isActiveAndEnabled || !animation.isPlaying) continue;
                    foreach (AnimationState state in animation)
                    {
                        if (!state.enabled || state.speed == 0) continue;
                        float speed = state.speed;
                        m_RestorePlayback.Add(() => { if (state != null) state.speed = speed; });
                        state.speed = 0;
                    }
                }
                foreach (var animator in model.GetComponentsInChildren<Animator>())
                {
                    if (!animator.isActiveAndEnabled || animator.speed == 0 ||
                        animator.runtimeAnimatorController == null) continue;
                    float speed = animator.speed;
                    m_RestorePlayback.Add(() => { if (animator != null) animator.speed = speed; });
                    animator.speed = 0;
                }
                foreach (var player in model.GetComponentsInChildren<PlayGltfAnimationClip>())
                {
                    var graph = player.PlaybackGraph;
                    if (!graph.IsValid() || !graph.IsPlaying()) continue;
                    var root = graph.GetRootPlayable(0);
                    double speed = root.GetSpeed();
                    if (speed == 0) continue;
                    m_RestorePlayback.Add(() => { if (root.IsValid()) root.SetSpeed(speed); });
                    root.SetSpeed(0);
                }
            }

            void SnapshotVideo(VideoWidget widget)
            {
                var live = widget.ImageTexture;
                if (live == null) return;

                // Several widgets can share the same player. Copy its pixels once,
                // without changing the player's clock, audio or playback state.
                if (!m_VideoFrames.TryGetValue(live, out var frame))
                {
                    frame = RenderTexture.GetTemporary(live.width, live.height, 0, RenderTextureFormat.ARGB32);
                    m_VideoFrames.Add(live, frame);
                    frame.wrapMode = live.wrapMode;
                    frame.filterMode = live.filterMode;
                    Graphics.Blit(live, frame);
                }
                m_VideoBindings.Add((widget, live, frame));
            }

            void BindVideoFrames(bool capture)
            {
                foreach (var (widget, live, frame) in m_VideoBindings)
                {
                    // Don't overwrite a replacement texture if the widget was reinitialized.
                    if (widget != null && widget.m_ImageQuad != null &&
                        widget.ImageTexture == (capture ? live : frame))
                    {
                        widget.ImageTexture = capture ? frame : live;
                    }
                }
            }

            public void Dispose()
            {
                foreach (var frame in m_VideoFrames.Values) RenderTexture.ReleaseTemporary(frame);
                m_VideoFrames.Clear();
                m_VideoBindings.Clear();
                foreach (var restore in m_RestorePlayback) restore();
                m_RestorePlayback.Clear();
                if (m_Readback != null) UnityEngine.Object.Destroy(m_Readback);
            }

            // Camera state is per slice. The model pose stays fixed until disposal.
            public bool TrySlice(SaveIconTool tool, SaveIconTool.CameraRigState pose, int index,
                                 RenderTexture saveIconTexture)
            {
                try
                {
                    var previousPose = tool.CurrentCameraRigState;
                    var rig = tool.CameraRig.gameObject;
                    bool active = rig.activeSelf;
                    bool selection = SelectionEffect.DisableSelectionEffects;
                    var previousTarget = RenderTexture.active;
                    try
                    {
                        rig.SetActive(true);
                        tool.CurrentCameraRigState = pose;
                        SelectionEffect.DisableSelectionEffects = true;
                        if (index == 0)
                        {
                            foreach (var model in WidgetManager.m_Instance.ModelWidgets)
                            {
                                if (model.gameObject.activeInHierarchy) HoldModelPose(model);
                            }
                            foreach (var video in WidgetManager.m_Instance.VideoWidgets)
                            {
                                if (video.gameObject.activeInHierarchy && video.VideoController?.Playing == true)
                                    SnapshotVideo(video);
                            }
                        }
                        // Only the thumbnail camera should see the frozen frame.
                        BindVideoFrames(true);
                        if (index == 0 && (m_RestorePlayback.Count != 0 || m_VideoBindings.Count != 0))
                        {
                            tool.RenderSaveIcon(saveIconTexture);
                            FlatThumbnail = ScreenshotManager.SaveToMemory(saveIconTexture, true);
                        }
                        return RenderSlice(tool.ScreenshotManager, index);
                    }
                    finally
                    {
                        BindVideoFrames(false);
                        RenderTexture.active = previousTarget;
                        SelectionEffect.DisableSelectionEffects = selection;
                        tool.CurrentCameraRigState = previousPose;
                        rig.SetActive(active);
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"Keeping flat thumbnail: {ex.Message}");
                    return false;
                }
            }

            bool RenderSlice(ScreenshotManager manager, int index)
            {
                var camera = manager.LeftEye;
                if (index == 0)
                {
                    m_Clips = FindPlanes(camera);
                    if (camera.orthographic || m_Clips == null) return false;
                    m_Readback = new Texture2D(Size, Size, TextureFormat.RGBA32, false, true);
                }
                var near = camera.nearClipPlane;
                var far = camera.farClipPlane;
                var fov = camera.fieldOfView;
                var clear = camera.clearFlags;
                var background = camera.backgroundColor;
                var target = RenderTexture.GetTemporary(Size, Size, 0, RenderTextureFormat.ARGB32,
                    RenderTextureReadWrite.Linear);
                try
                {
                    // Match GalleryIcon's central 86% crop and leave room to look around edges.
                    float halfAngle = fov * Mathf.Deg2Rad * 0.5f;
                    camera.fieldOfView = 2f * Mathf.Rad2Deg * Mathf.Atan(Mathf.Tan(halfAngle) / 0.86f);
                    camera.nearClipPlane = m_Clips[index];
                    camera.farClipPlane = m_Clips[index + 1];
                    bool backdrop = index == Layers - 1;
                    if (!backdrop)
                    {
                        camera.clearFlags = CameraClearFlags.SolidColor;
                        camera.backgroundColor = Color.black;
                    }
                    var black = Render(manager, target);
                    Color32[] white = null;
                    if (!backdrop)
                    {
                        camera.backgroundColor = Color.white;
                        white = Render(manager, target);
                    }
                    int offset = index * LayerBytes;
                    for (int i = 0; i < black.Length; ++i)
                    {
                        var c = black[i];
                        m_Pixels[offset++] = c.r;
                        m_Pixels[offset++] = c.g;
                        m_Pixels[offset++] = c.b;
                        m_Pixels[offset++] = backdrop ? (byte)255 : Opacity(c, white[i]);
                    }
                    if (backdrop) Pixels = m_Pixels;
                    return true;
                }
                finally
                {
                    camera.fieldOfView = fov;
                    camera.nearClipPlane = near;
                    camera.farClipPlane = far;
                    camera.clearFlags = clear;
                    camera.backgroundColor = background;
                    RenderTexture.ReleaseTemporary(target);
                }
            }

            Color32[] Render(ScreenshotManager manager, RenderTexture target)
            {
                var previous = RenderTexture.active;
                try
                {
                    // Resolve each ray in just one depth slice. Resolving MSAA separately
                    // makes complementary half-covered slices composite to only 75% opacity.
                    manager.RenderToTexture(target, includePostProcessing: false, requestedSamples: 1);
                    RenderTexture.active = target;
                    m_Readback.ReadPixels(new Rect(0, 0, Size, Size), 0, 0, false);
                    return m_Readback.GetPixels32();
                }
                finally
                {
                    RenderTexture.active = previous;
                }
            }
        }
    }
}
