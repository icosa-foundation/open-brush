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

using System;
using System.Collections.Generic;
using System.Reflection;
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using UnityEngine;

namespace TiltBrush.FrameAnimation
{
    // A picture is part of an exposure. The ImageWidget and its texture stay owned by Open Brush.
    internal sealed class ImmAnimationPicture
    {
        // The pinned paint-only package predates the picture constructor. Keep its canvas
        // fallback until the next package pin, then use the typed constructor directly.
        private static readonly ConstructorInfo s_CreateLayer = typeof(ImmLivePaintTrack.Layer).GetConstructor(
            new[] { typeof(int), typeof(ImmLivePaintTrack.Drawing[]), typeof(long[]),
                typeof((long, ImmAuthoringLayerProperties)[]) });
        internal static bool Supported => s_CreateLayer != null;
        private readonly Texture2D m_Texture;
        private readonly uint m_UpdateCount;
        internal readonly long Drawing;
        internal readonly ImmAuthoringLayerProperties Properties;

        private ImmAnimationPicture(long drawing, Texture2D texture,
            ImmAuthoringLayerProperties properties)
        {
            Drawing = drawing;
            m_Texture = texture;
            m_UpdateCount = texture.updateCount;
            Properties = properties;
        }

        internal static ImmLivePaintTrack.Layer CreateLayer(int id, ImmLivePaintTrack.Drawing[] drawings,
            long[] frames, List<ImmAnimationPicture> pictures)
        {
            if (pictures == null) return new ImmLivePaintTrack.Layer(id, drawings, frames);
            var entries = pictures.ConvertAll(p => (p.Drawing, p.Properties)).ToArray();
            return (ImmLivePaintTrack.Layer)s_CreateLayer.Invoke(new object[] { id, drawings, frames, entries });
        }

        internal static bool TryAdd(long drawing, CanvasScript canvas, GrabWidget widget,
            List<ImmAnimationPicture> previous, List<ImmAnimationPicture> pictures)
        {
            // IMM flat pictures are two-sided. Models have no rendered IMM equivalent yet.
            // A partial projection would hide the rest of the canvas, including audio.
            if (widget is not ImageWidget image || !image.IsImageValid() || image.transform.parent != canvas.transform ||
                !image.Showing || image.UseLegacyTint || !image.TwoSided || image.ExtrusionDepth != 0 ||
                image.ImageTexture is not Texture2D texture || !texture.isReadable ||
                texture != image.ReferenceImage.FullSize ||
                (texture.format != TextureFormat.RGBA32 && texture.format != TextureFormat.ARGB32 &&
                    texture.format != TextureFormat.RGB24) ||
                !Mathf.Approximately(image.ReferenceImage.ImageAspect, (float)texture.width / texture.height))
                return false;

            var properties = ImmAuthoringLayerProperties.Default($"Image{pictures.Count}");
            properties.PictureType = ExportPictureType.Image2D;
            properties.Opacity = image.Opacity;
            // Inverse of Quill.CreateImageWidgetFromQuillLayer. An IMM quad has height
            // two and its width follows the source aspect. Reflect Z as for paint points.
            var position = image.transform.localPosition;
            var rotation = image.transform.localRotation;
            properties.Transform = new ImmAuthoringTransform
            {
                Position = new Vector3(position.x, position.y, -position.z),
                Rotation = new Quaternion(-rotation.x, -rotation.y, rotation.z, rotation.w),
                Scale = image.GetSignedWidgetSize() * 0.5f
            };
            if (!properties.Transform.IsFinite()) return false;

            var cached = previous?.Find(p => p.m_Texture == texture && p.m_UpdateCount == texture.updateCount);
            if (cached != null)
                properties.PictureImage = cached.Properties.PictureImage;
            else
            {
                bool alpha = texture.format != TextureFormat.RGB24;
                // Cached reference images may be ARGB. Color32 always exposes RGBA bytes.
                var pixels = texture.format == TextureFormat.ARGB32
                    ? System.Runtime.InteropServices.MemoryMarshal.AsBytes(texture.GetPixels32().AsSpan()).ToArray()
                    : texture.GetPixelData<byte>(0).ToArray();
                var encoded = ImmAuthoringImage.Create(texture.width, texture.height, alpha ? 4 : 3,
                    alpha ? ImmAuthoringImageEncoding.Rgba8 : ImmAuthoringImageEncoding.Rgb8,
                    pixels);
                if (!encoded.Succeeded) return false;
                properties.PictureImage = encoded.Value;
            }
            pictures.Add(new ImmAnimationPicture(drawing, texture, properties));
            return true;
        }
    }
}
