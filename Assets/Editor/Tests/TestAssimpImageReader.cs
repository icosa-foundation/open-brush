// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using System.Reflection;
using NUnit.Framework;
using UnityEngine;

namespace TiltBrush
{
    internal class TestAssimpImageReader
    {
        static readonly Color32 Red = new Color32(255, 0, 0, 255);
        static readonly Color32 Green = new Color32(0, 255, 0, 255);
        static readonly Color32 Blue = new Color32(0, 0, 255, 255);
        static readonly Color32 White = new Color32(255, 255, 255, 255);

        static bool Load(Texture2D texture, byte[] data, string uri)
        {
            var type = typeof(Model).Assembly.GetType("TiltBrush.AssimpImageReader", true);
            try
            {
                return (bool)type.GetMethod("TryLoad", BindingFlags.Static | BindingFlags.NonPublic)
                    .Invoke(null, new object[] { texture, data, uri });
            }
            catch (TargetInvocationException ex)
            {
                System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
                throw;
            }
        }

        static byte[] Bmp(bool topDown, int bits = 24)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((ushort)0x4d42); writer.Write(70); writer.Write(0); writer.Write(54);
                writer.Write(40); writer.Write(2); writer.Write(topDown ? -2 : 2);
                writer.Write((ushort)1); writer.Write((ushort)bits); writer.Write(new byte[24]);
                var colors = topDown ? new[] { Blue, White, Red, Green } : new[] { Red, Green, Blue, White };
                for (int i = 0; i < colors.Length; ++i)
                {
                    writer.Write(colors[i].b); writer.Write(colors[i].g); writer.Write(colors[i].r);
                    if (bits == 32) writer.Write((byte)0); // BI_RGB's unused byte is not alpha.
                    else if (i % 2 == 1) writer.Write((ushort)0); // DWORD row alignment.
                }
                return stream.ToArray();
            }
        }

        static byte[] Tga(int type, int bits, int descriptor, params byte[] payload)
        {
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                writer.Write((byte)0); writer.Write((byte)0); writer.Write((byte)type);
                writer.Write(new byte[9]); writer.Write((ushort)2); writer.Write((ushort)2);
                writer.Write((byte)bits); writer.Write((byte)descriptor); writer.Write(payload);
                return stream.ToArray();
            }
        }

        static void AssertPixels(byte[] data, string uri, bool linear, params Color32[] colors)
        {
            var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear);
            try
            {
                Assert.IsTrue(Load(texture, data, uri));
                Assert.AreEqual(2, texture.width); Assert.AreEqual(2, texture.height);
                CollectionAssert.AreEqual(colors, texture.GetPixels32());
                Assert.AreEqual(!linear, texture.isDataSRGB);
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }

        [Test]
        public void BmpPreservesRowsPaddingAndColorSpace()
        {
            foreach (bool topDown in new[] { false, true })
                foreach (bool linear in new[] { false, true })
                    AssertPixels(Bmp(topDown), "image.bmp", linear, Red, Green, Blue, White);
        }

        [Test]
        public void BmpUnusedHighByteRemainsOpaque()
        {
            AssertPixels(Bmp(false, 32), "image.bmp", false, Red, Green, Blue, White);
        }

        [Test]
        public void TgaPreservesTopRightOriginAndAlpha()
        {
            var translucent = new Color32(0, 255, 0, 128);
            AssertPixels(Tga(2, 32, 0x38, 255, 255, 255, 255, 255, 0, 0, 255,
                0, 255, 0, 128, 0, 0, 255, 255), "image.tga", true, Red, translucent, Blue, White);
        }

        [Test]
        public void TgaDecodesRunAndRawPacketsWithoutFilenameExtension()
        {
            AssertPixels(Tga(10, 24, 0, 0x81, 0, 0, 255, 1, 0, 255, 0, 255, 0, 0),
                "*0", false, Red, Red, Green, Blue);
        }

        [Test]
        public void RejectsTruncatedImagesAndOversizedPackets()
        {
            var texture = new Texture2D(2, 2);
            try
            {
                byte[] bmp = Bmp(false);
                Array.Resize(ref bmp, bmp.Length - 1);
                Assert.Throws<InvalidDataException>(() => Load(texture, bmp, "image.bmp"));
                Assert.Throws<InvalidDataException>(() => Load(texture,
                    Tga(10, 24, 0, 0x84, 0, 0, 255), "image.tga"));
                Assert.IsFalse(Load(texture, new byte[] { 1, 2, 3, 4 }, "image.png"));
            }
            finally { UnityEngine.Object.DestroyImmediate(texture); }
        }
    }
}
