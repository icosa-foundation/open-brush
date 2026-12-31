// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System.IO;
using NUnit.Framework;
using UnityEngine;
using UnityEditor;

namespace TiltBrush
{
    internal class TestMultiplaneThumbnail
    {
        [Test]
        public void AllLayersRoundTripThroughANonSeekableArchiveEntry()
        {
            byte[] pixels = new byte[MultiplaneThumbnail.ByteCount];
            new System.Random(71).NextBytes(pixels);
            var encoded = MultiplaneThumbnail.Encode(pixels);
            using var container = new MemoryStream();
            using (var zip = new System.IO.Compression.ZipArchive(container,
                System.IO.Compression.ZipArchiveMode.Create, true))
            {
                using var entry = zip.CreateEntry(TiltFile.FN_MULTIPLANE).Open();
                entry.Write(encoded, 0, encoded.Length);
            }
            container.Position = 0;
            using var archive = new System.IO.Compression.ZipArchive(container);
            using var source = archive.GetEntry(TiltFile.FN_MULTIPLANE).Open();
            CollectionAssert.AreEqual(pixels, MultiplaneThumbnail.Decode(source));
        }

        [Test]
        public void OptionalEntryRejectsMissingUnsupportedTruncatedAndOversizeInput()
        {
            Assert.IsNull(MultiplaneThumbnail.Decode(null));
            Assert.IsNull(MultiplaneThumbnail.Decode(new MemoryStream()));
            byte[] data = MultiplaneThumbnail.Encode(new byte[MultiplaneThumbnail.ByteCount]);
            Assert.IsNull(MultiplaneThumbnail.Decode(new MemoryStream(data, 0, data.Length - 1)));
            data[0] ^= 1;
            Assert.IsNull(MultiplaneThumbnail.Decode(new MemoryStream(data)));
            data[0] ^= 1;
            data[7] = 0x7f;
            Assert.IsNull(MultiplaneThumbnail.Decode(new MemoryStream(data)));
            Assert.Throws<System.ArgumentException>(() => MultiplaneThumbnail.Encode(new byte[4]));
        }

        [Test]
        public void ClipsCoverFrustumWithEqualInteriorDisparitySteps()
        {
            var z = MultiplaneThumbnail.ClipPlanes(0.1f, 100f, 2f, 10f);
            Assert.AreEqual(17, z.Length);
            Assert.AreEqual(0.1f, z[0]);
            Assert.AreEqual(100f, z[16]);
            for (int i = 1; i < z.Length; ++i)
            {
                Assert.Greater(z[i], z[i - 1]);
                if (i > 1 && i < 16)
                    Assert.AreEqual(0.025f, 1f / z[i - 1] - 1f / z[i], 1e-6f);
            }
            Assert.IsNull(MultiplaneThumbnail.ClipPlanes(0.1f, 100f, 100f, 0.1f));
        }

        [Test]
        public void OpacityIsIndependentOfBrushAlphaWrites()
        {
            var dark = new Color32(20, 40, 80, 0);
            Assert.AreEqual(255, MultiplaneThumbnail.Opacity(dark, dark));
            Assert.AreEqual(127, MultiplaneThumbnail.Opacity(dark, new Color32(148, 168, 208, 255)));
            // An additive red stroke transmits the whole green and blue background.
            Assert.AreEqual(0, MultiplaneThumbnail.Opacity(
                new Color32(160, 0, 0, 255), new Color32(255, 255, 255, 0)));
        }

        [Test]
        public void GalleryMaterialCanSwitchBackToFlatPreview()
        {
            var shader = Shader.Find("Custom/GalleryIcon");
            Assert.IsNotNull(shader);
            Assert.IsFalse(ShaderUtil.ShaderHasError(shader));
            var material = new Material(shader);
            try
            {
                Assert.IsTrue(material.HasProperty("_MpiLayers"));
                Assert.IsTrue(material.HasProperty("_MainTex"));
                Assert.IsFalse(material.IsKeywordEnabled("_MPI_THUMBNAIL"));
                material.EnableKeyword("_MPI_THUMBNAIL");
                Assert.IsTrue(material.IsKeywordEnabled("_MPI_THUMBNAIL"));
                material.DisableKeyword("_MPI_THUMBNAIL");
                Assert.IsFalse(material.IsKeywordEnabled("_MPI_THUMBNAIL"));
            }
            finally { Object.DestroyImmediate(material); }
        }
    }
}
