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
using ImmPlayer.Authoring;
using ImmPlayer.Exporter;
using UnityEngine;

namespace TiltBrush.FrameAnimation
{
    // The canvas owns the editable widget. IMM receives immutable media for its drawing.
    internal sealed class ImmAnimationMedia
    {
        private readonly UnityEngine.Object m_Source;
        private readonly uint m_UpdateCount;
        internal readonly long Drawing;
        internal readonly GrabWidget Widget;
        internal readonly ImmAuthoringLayerProperties Properties;

        private ImmAnimationMedia(long drawing, GrabWidget widget, UnityEngine.Object source,
            ImmAuthoringLayerProperties properties)
        {
            Drawing = drawing;
            Widget = widget;
            m_Source = source;
            if (source is Texture2D texture) m_UpdateCount = texture.updateCount;
            Properties = properties;
        }

        internal static ImmLivePaintTrack.Layer CreateLayer(int id, ImmLivePaintTrack.Drawing[] drawings,
            long[] frames, List<ImmAnimationMedia> media)
        {
            if (media == null) return new ImmLivePaintTrack.Layer(id, drawings, frames);
            var entries = media.ConvertAll(p => (p.Drawing, p.Properties)).ToArray();
            return new ImmLivePaintTrack.Layer(id, drawings, frames, entries);
        }

        internal static bool TryAdd(long drawing, CanvasScript canvas, GrabWidget widget,
            List<ImmAnimationMedia> previous, List<ImmAnimationMedia> media)
        {
            if (!TryProject(drawing, canvas, widget, previous, media, null, out var entry)) return false;
            media.Add(entry);
            return true;
        }

        // Reuse the same compatibility rules for live edits. A changed source must take
        // the normal rebuild path, never decode a texture or PCM during a drag.
        internal bool TryRefresh(CanvasScript canvas, out ImmAnimationMedia entry) =>
            TryProject(Drawing, canvas, Widget, null, null, this, out entry);

        private static bool TryProject(long drawing, CanvasScript canvas, GrabWidget widget,
            List<ImmAnimationMedia> previous, List<ImmAnimationMedia> media,
            ImmAnimationMedia current, out ImmAnimationMedia entry)
        {
            entry = null;
            if (widget is SoundClipWidget sound)
                return TryProjectSound(drawing, canvas, sound, previous, media, current, out entry);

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

            if (current != null && (current.m_Source != texture || current.m_UpdateCount != texture.updateCount))
                return false;
            var properties = ImmAuthoringLayerProperties.Default(current?.Properties.Name ?? $"Image{media.Count}");
            properties.PictureType = ExportPictureType.Image2D;
            properties.Opacity = image.Opacity;
            // Inverse of Quill.CreateImageWidgetFromQuillLayer. An IMM quad has height
            // two and its width follows the source aspect. Reflect Z as for paint points.
            properties.Transform = ToImm(image.transform, image.GetSignedWidgetSize() * 0.5f);
            if (!properties.Transform.IsFinite()) return false;

            var cached = current ?? previous?.Find(p => p.m_Source == texture && p.m_UpdateCount == texture.updateCount);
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
            entry = new ImmAnimationMedia(drawing, image, texture, properties);
            return true;
        }

        private static ImmAuthoringTransform ToImm(Transform widget, float scale)
        {
            var position = widget.localPosition;
            var rotation = widget.localRotation;
            return new ImmAuthoringTransform
            {
                Position = new Vector3(position.x, position.y, -position.z),
                Rotation = new Quaternion(-rotation.x, -rotation.y, rotation.z, rotation.w),
                Scale = scale
            };
        }

        private static bool TryProjectSound(long drawing, CanvasScript canvas, SoundClipWidget widget,
            List<ImmAnimationMedia> previous, List<ImmAnimationMedia> media,
            ImmAnimationMedia current, out ImmAnimationMedia entry)
        {
            entry = null;
            var controller = widget.SoundClipController;
            if (widget.transform.parent != canvas.transform || controller == null || !controller.Initialized)
                return false;
            var source = controller.m_SoundClipAudioSource;
            // SoundClipController mutes as well as zeroing volume at the bottom of
            // its slider. This is still a playing clip with zero gain. An externally
            // muted source with stored nonzero volume needs the canvas mute state.
            if (source == null || source.clip == null || !source.enabled ||
                (source.mute && source.volume != 0f) || source.pitch != 1f ||
                source.panStereo != 0f || source.outputAudioMixerGroup != null)
                return false;

            // A paused or partially spatialized source cannot be reproduced by a playing
            // flat/positional layer. Preserve the complete canvas in those cases.
            var state = widget.GetAudioSaveState();
            bool positional = state.spatialBlend == 1f;
            if (state.paused || (!positional && state.spatialBlend != 0f) ||
                (positional && source.rolloffMode == AudioRolloffMode.Custom)) return false;
            // A slider can temporarily cross the other distance. Do not submit an invalid
            // sound layer, which would prevent the whole shared document from compiling.
            if (!float.IsFinite(state.volume) || !float.IsFinite(state.minDistance) ||
                !float.IsFinite(state.maxDistance) || state.minDistance < 0f ||
                state.maxDistance < state.minDistance) return false;
            var clip = source.clip;
            if (current != null && current.m_Source != clip) return false;
            var audio = current?.Properties.SoundAudio ?? previous?.Find(m => m.m_Source == clip)?.Properties.SoundAudio ??
                media.Find(m => m.m_Source == clip)?.Properties.SoundAudio ?? ReadClip(clip);
            if (audio == null) return false;

            var properties = ImmAuthoringLayerProperties.Default(current?.Properties.Name ?? $"Sound{media.Count}");
            // Speaker icon size is independent of its authored attenuation distances.
            properties.Transform = ToImm(widget.transform, 1);
            if (!properties.Transform.IsFinite()) return false;
            properties.SoundAudio = audio;
            properties.SoundSourceDuration = clip.length;
            properties.SoundInitiallyPlaying = true;
            properties.Sound = new ExportSoundProperties
            {
                SpatialType = positional ? ExportSoundSpatialType.Positional : ExportSoundSpatialType.Flat,
                Gain = state.volume,
                Loop = state.loop ? 1 : 0,
                Attenuation = !positional ? ExportSoundAttenuationType.None :
                    source.rolloffMode == AudioRolloffMode.Linear ? ExportSoundAttenuationType.Linear :
                    ExportSoundAttenuationType.Logarithmic,
                DistanceMin = state.minDistance,
                DistanceMax = state.maxDistance
            };
            entry = new ImmAnimationMedia(drawing, widget, clip, properties);
            return true;
        }

        private static ImmAuthoringAudio ReadClip(AudioClip clip)
        {
            if (clip.loadState != AudioDataLoadState.Loaded || clip.loadType != AudioClipLoadType.DecompressOnLoad ||
                (clip.channels != 1 && clip.channels != 2) || clip.samples <= 0 ||
                clip.samples > int.MaxValue / (2 * clip.channels)) return null;
            // GetData offsets are sample frames, while the buffer is interleaved.
            int channels = clip.channels;
            int block = Math.Min(8192, clip.samples);
            var samples = new float[block * channels];
            var pcm = new byte[clip.samples * channels * 2];
            int write = 0;
            for (int start = 0; start < clip.samples; start += block)
            {
                if (!clip.GetData(samples, start)) return null;
                int count = Math.Min(block, clip.samples - start) * channels;
                for (int i = 0; i < count; ++i)
                {
                    int value = Mathf.Clamp(Mathf.RoundToInt(samples[i] * 32768f), -32768, 32767);
                    pcm[write++] = (byte)value;
                    pcm[write++] = (byte)(value >> 8);
                }
            }
            var result = ImmAuthoringAudio.CreatePcm16(clip.frequency, channels, pcm);
            return result.Succeeded ? result.Value : null;
        }
    }
}
