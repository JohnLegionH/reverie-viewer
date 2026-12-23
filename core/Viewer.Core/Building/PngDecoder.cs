// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.IO.Compression;

namespace Viewer.Core.Building;

/// <summary>
/// A small PNG reader for the images a model file carries, so a model's textures can be checked and prepared without the engine:
/// grey, grey with alpha, RGB, RGBA and palette images at every bit depth the PNG specification allows them (16-bit samples are cut to
/// their high byte), interlaced or not (chapters 6-11). Anything else returns null and the caller's own decoder is tried.
/// </summary>
public static class PngDecoder
{
    /// <summary>The largest side read (larger images are refused as the upload refuses them).</summary>
    public const int MaxSide = UploadImageRules.MaxSourceDimension;

    public static bool IsPng(ReadOnlySpan<byte> b) =>
        b.Length >= 8 && b[0] == 0x89 && b[1] == 0x50 && b[2] == 0x4E && b[3] == 0x47 && b[4] == 0x0D && b[5] == 0x0A && b[6] == 0x1A && b[7] == 0x0A;

    /// <summary>The image as RGBA (8 bits each), or null when it is not a PNG this reader takes.</summary>
    public static (int Width, int Height, byte[] Rgba)? Decode(byte[] png)
    {
        try { return DecodeCore(png); }
        catch (Exception e) when (e is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException) { return null; }
    }

    private static (int, int, byte[])? DecodeCore(byte[] png)
    {
        if (!IsPng(png))
            return null;
        int at = 8, width = 0, height = 0, depth = 0, colour = 0, interlace = 0;
        byte[]? palette = null, paletteAlpha = null;
        using var idat = new MemoryStream();
        while (at + 8 <= png.Length)
        {
            int length = (png[at] << 24) | (png[at + 1] << 16) | (png[at + 2] << 8) | png[at + 3];
            if (length < 0 || at + 12 + length > png.Length)
                return null;
            string type = System.Text.Encoding.ASCII.GetString(png, at + 4, 4);
            int data = at + 8;
            switch (type)
            {
                case "IHDR":
                    width = (png[data] << 24) | (png[data + 1] << 16) | (png[data + 2] << 8) | png[data + 3];
                    height = (png[data + 4] << 24) | (png[data + 5] << 16) | (png[data + 6] << 8) | png[data + 7];
                    depth = png[data + 8]; colour = png[data + 9]; interlace = png[data + 12];
                    break;
                case "PLTE": palette = png[data..(data + length)]; break;
                case "tRNS": paletteAlpha = png[data..(data + length)]; break;
                case "IDAT": idat.Write(png, data, length); break;
                case "IEND": at = png.Length; continue;
            }
            at += 12 + length;
        }
        if (width <= 0 || height <= 0 || width > MaxSide || height > MaxSide || interlace > 1)
            return null;
        int channels = colour switch { 0 => 1, 2 => 3, 3 => 1, 4 => 2, 6 => 4, _ => 0 };
        bool depthOk = colour switch { 0 => depth is 1 or 2 or 4 or 8 or 16, 3 => depth is 1 or 2 or 4 or 8, _ => depth is 8 or 16 };
        if (channels == 0 || !depthOk || (colour == 3 && palette is null))
            return null;
        // the passes over the image: one, or the seven of Adam7 (first column and row, then the step between columns and between rows)
        (int X, int Y, int Dx, int Dy)[] passes = interlace == 0 ? [(0, 0, 1, 1)]
            : [(0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2)];
        int bpp = Math.Max(1, channels * depth / 8);   // the bytes back a filter looks
        // one byte a sample: a palette index or an 8-bit value
        var pixels = new byte[width * height * channels];
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        foreach (var (x0, y0, dx, dy) in passes)
        {
            int w = (width - x0 + dx - 1) / dx, h = (height - y0 + dy - 1) / dy;
            if (w <= 0 || h <= 0)
                continue;
            int stride = (w * channels * depth + 7) / 8;
            var line = new byte[stride];
            var above = new byte[stride];
            for (int y = 0; y < h; y++)
            {
                int filter = z.ReadByte();
                if (filter < 0 || z.ReadAtLeast(line, stride, throwOnEndOfStream: false) < stride)
                    return null;
                for (int x = 0; x < stride; x++)
                {
                    int a = x >= bpp ? line[x - bpp] : 0;
                    int b = above[x];
                    int c = x >= bpp ? above[x - bpp] : 0;
                    int v = line[x];
                    line[x] = (byte)(filter switch
                    {
                        0 => v,
                        1 => v + a,
                        2 => v + b,
                        3 => v + ((a + b) >> 1),
                        4 => v + Paeth(a, b, c),
                        _ => throw new InvalidDataException("filter"),
                    });
                }
                int row = (y0 + y * dy) * width;
                for (int x = 0; x < w; x++)
                    for (int k = 0; k < channels; k++)
                    {
                        int s = x * channels + k;
                        int v;
                        if (depth == 8) v = line[s];
                        else if (depth == 16) v = line[s * 2];
                        else
                        {
                            v = (line[s * depth / 8] >> (8 - depth - s * depth % 8)) & ((1 << depth) - 1);
                            if (colour == 0) v = v * 255 / ((1 << depth) - 1);
                        }
                        pixels[(row + x0 + x * dx) * channels + k] = (byte)v;
                    }
                (above, line) = (line, above);
            }
        }
        var rgba = new byte[width * height * 4];
        for (int i = 0; i < width * height; i++)
        {
            int o = i * 4;
            switch (colour)
            {
                case 0: rgba[o] = rgba[o + 1] = rgba[o + 2] = pixels[i]; rgba[o + 3] = 255; break;
                case 4: rgba[o] = rgba[o + 1] = rgba[o + 2] = pixels[i * 2]; rgba[o + 3] = pixels[i * 2 + 1]; break;
                case 2: rgba[o] = pixels[i * 3]; rgba[o + 1] = pixels[i * 3 + 1]; rgba[o + 2] = pixels[i * 3 + 2]; rgba[o + 3] = 255; break;
                case 6: Buffer.BlockCopy(pixels, o, rgba, o, 4); break;
                case 3:
                    int p = pixels[i];
                    if (p * 3 + 2 >= palette!.Length) return null;
                    rgba[o] = palette[p * 3]; rgba[o + 1] = palette[p * 3 + 1]; rgba[o + 2] = palette[p * 3 + 2];
                    rgba[o + 3] = paletteAlpha is not null && p < paletteAlpha.Length ? paletteAlpha[p] : (byte)255;
                    break;
            }
        }
        return (width, height, rgba);
    }

    private static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }
}
