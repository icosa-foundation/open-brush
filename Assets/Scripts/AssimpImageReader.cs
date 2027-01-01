// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
using System;
using System.IO;
using UnityEngine;

namespace TiltBrush
{
    // Runtime fallback for legacy model textures that Unity's PNG/JPEG loader cannot decode.
    internal static class AssimpImageReader
    {
        internal static bool TryLoad(Texture2D texture, byte[] data, string uri)
        {
            using (var stream = new MemoryStream(data, false))
            using (var reader = new BinaryReader(stream))
            {
                Color32[] pixels;
                int width, height;
                if (data.Length >= 2 && data[0] == 'B' && data[1] == 'M')
                    pixels = ReadBmp(reader, out width, out height);
                else if (Path.GetExtension(uri).Equals(".tga", StringComparison.OrdinalIgnoreCase) ||
                         data.Length >= 18 && data[1] <= 1 &&
                         (data[2] == 1 || data[2] == 2 || data[2] == 3 ||
                          data[2] == 9 || data[2] == 10 || data[2] == 11) &&
                         (data[16] == 8 || data[16] == 16 || data[16] == 24 || data[16] == 32))
                    pixels = ReadTga(reader, out width, out height);
                else
                    return false;

                // Resize the caller's RGBA32 texture without resetting its linear/sRGB setting.
                if (!texture.Reinitialize(width, height))
                    throw new InvalidDataException("Could not allocate decoded model texture");
                texture.SetPixels32(pixels);
                texture.Apply();
                return true;
            }
        }

        static int PixelCount(int width, int height)
        {
            if (width <= 0 || height <= 0 || width > SystemInfo.maxTextureSize ||
                height > SystemInfo.maxTextureSize || (long)width * height > int.MaxValue / 4)
                throw new InvalidDataException($"Unsupported image dimensions: {width}x{height}");
            return width * height;
        }

        static void RequireBytes(BinaryReader reader, long count)
        {
            if (count < 0 || reader.BaseStream.Position > reader.BaseStream.Length - count)
                throw new InvalidDataException("Truncated image data");
        }

        static Color32 ReadColor(BinaryReader reader, int bits, bool alpha)
        {
            if (bits == 15 || bits == 16)
            {
                int value = reader.ReadUInt16();
                return new Color32((byte)(((value >> 10) & 31) * 255 / 31),
                    (byte)(((value >> 5) & 31) * 255 / 31), (byte)((value & 31) * 255 / 31),
                    (byte)(alpha && (value & 0x8000) == 0 ? 0 : 255));
            }
            byte b = reader.ReadByte(), g = reader.ReadByte(), r = reader.ReadByte();
            byte a = bits == 32 ? reader.ReadByte() : (byte)255;
            return new Color32(r, g, b, alpha ? a : (byte)255);
        }

        static Color32[] ReadBmp(BinaryReader reader, out int width, out int height)
        {
            RequireBytes(reader, 54);
            reader.BaseStream.Position = 10;
            uint offset = reader.ReadUInt32(), headerSize = reader.ReadUInt32();
            width = reader.ReadInt32();
            int signedHeight = reader.ReadInt32();
            height = signedHeight == int.MinValue ? 0 : Math.Abs(signedHeight);
            int count = PixelCount(width, height);
            int planes = reader.ReadUInt16(), bits = reader.ReadUInt16();
            uint compression = reader.ReadUInt32();
            if (headerSize < 40 || 14L + headerSize > offset || offset > reader.BaseStream.Length ||
                planes != 1 || compression != 0 ||
                (bits != 1 && bits != 4 && bits != 8 && bits != 16 && bits != 24 && bits != 32))
                throw new InvalidDataException("Unsupported BMP header or compression");

            Color32[] palette = null;
            if (bits <= 8)
            {
                reader.BaseStream.Position = 46;
                uint used = reader.ReadUInt32();
                if (used > 1 << bits) throw new InvalidDataException("Invalid BMP palette size");
                int entries = used == 0 ? 1 << bits : (int)used;
                if (14L + headerSize + entries * 4L > offset)
                    throw new InvalidDataException("Truncated BMP palette");
                reader.BaseStream.Position = 14L + headerSize;
                palette = new Color32[entries];
                for (int i = 0; i < entries; ++i) palette[i] = ReadColor(reader, 32, false);
            }

            long stride = ((long)width * bits + 31) / 32 * 4;
            reader.BaseStream.Position = offset;
            RequireBytes(reader, stride * height);
            var pixels = new Color32[count];
            for (int row = 0; row < height; ++row)
            {
                reader.BaseStream.Position = offset + row * stride;
                int y = signedHeight < 0 ? height - 1 - row : row;
                int packed = 0;
                for (int x = 0; x < width; ++x)
                {
                    Color32 color;
                    if (palette != null)
                    {
                        int bit = x * bits;
                        if (bit % 8 == 0) packed = reader.ReadByte();
                        int index = (packed >> (8 - bits - bit % 8)) & ((1 << bits) - 1);
                        if (index >= palette.Length) throw new InvalidDataException("Invalid BMP palette index");
                        color = palette[index];
                    }
                    else color = ReadColor(reader, bits, false);
                    pixels[y * width + x] = color;
                }
            }
            return pixels;
        }

        static Color32[] ReadTga(BinaryReader reader, out int width, out int height)
        {
            RequireBytes(reader, 18);
            int idLength = reader.ReadByte(), colorMap = reader.ReadByte(), type = reader.ReadByte();
            int firstColor = reader.ReadUInt16(), colors = reader.ReadUInt16(), colorBits = reader.ReadByte();
            reader.BaseStream.Position = 12;
            width = reader.ReadUInt16(); height = reader.ReadUInt16();
            int bits = reader.ReadByte(), descriptor = reader.ReadByte();
            int count = PixelCount(width, height);
            bool rle = type == 9 || type == 10 || type == 11;
            bool indexed = type == 1 || type == 9, gray = type == 3 || type == 11;
            if ((type != 1 && type != 2 && type != 3 && !rle) || colorMap != (indexed ? 1 : 0) ||
                (descriptor & 0xc0) != 0 ||
                (indexed || gray ? bits != 8 && bits != 16 : bits != 16 && bits != 24 && bits != 32))
                throw new InvalidDataException("Unsupported TGA header or pixel format");
            RequireBytes(reader, idLength);
            reader.BaseStream.Position += idLength;
            Color32[] palette = null;
            if (indexed)
            {
                if (colors == 0 || (colorBits != 15 && colorBits != 16 && colorBits != 24 && colorBits != 32))
                    throw new InvalidDataException("Unsupported TGA palette");
                RequireBytes(reader, colors * ((colorBits + 7) / 8));
                palette = new Color32[colors];
                for (int i = 0; i < colors; ++i) palette[i] = ReadColor(reader, colorBits, colorBits == 16 || colorBits == 32);
            }
            int pixelBytes = (bits + 7) / 8;
            RequireBytes(reader, rle ? ((long)count + 127) / 128 * (pixelBytes + 1) : (long)count * pixelBytes);
            var pixels = new Color32[count];
            int written = 0;
            while (written < count)
            {
                int packet = rle ? reader.ReadByte() : 0;
                int length = rle ? (packet & 127) + 1 : count;
                if (length > count - written) throw new InvalidDataException("TGA packet exceeds image dimensions");
                Color32 color = default;
                for (int i = 0; i < length; ++i)
                {
                    if (i == 0 || (packet & 128) == 0)
                    {
                        if (indexed)
                        {
                            int index = (bits == 8 ? reader.ReadByte() : reader.ReadUInt16()) - firstColor;
                            if (index < 0 || index >= palette.Length) throw new InvalidDataException("Invalid TGA palette index");
                            color = palette[index];
                        }
                        else if (gray)
                        {
                            byte value = reader.ReadByte(), alpha = bits == 16 ? reader.ReadByte() : (byte)255;
                            color = new Color32(value, value, value, (descriptor & 15) != 0 ? alpha : (byte)255);
                        }
                        else color = ReadColor(reader, bits, (descriptor & 15) != 0);
                    }
                    int x = written % width, y = written / width;
                    if ((descriptor & 16) != 0) x = width - 1 - x;
                    if ((descriptor & 32) != 0) y = height - 1 - y;
                    pixels[y * width + x] = color;
                    ++written;
                }
            }
            return pixels;
        }
    }
}
