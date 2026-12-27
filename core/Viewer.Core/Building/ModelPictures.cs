// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using Viewer.Core.Protocol;

namespace Viewer.Core.Building;

/// <summary>
/// The pictures of the model files one upload window shows. A file may name one picture many times and each picture may be large, so a picture is
/// opened only when asked for (a material in use asks, through <see cref="ModelTextures.CheckWith"/>), the same bytes are opened once, only a
/// small copy is kept for the preview, and the pictures opened add up to no more than <see cref="MaxTotalBytes"/> at full size. The upload
/// reads the full picture again when it encodes it, and keeps only the encoded result. <see cref="Problem"/> and <see cref="Small"/> belong
/// to one thread; <see cref="Encode"/> may be called from any.
/// </summary>
public sealed class ModelPictures(Func<byte[], (int Width, int Height, byte[] Rgba)?>? decode, long limit = ModelPictures.MaxTotalBytes)
{
    /// <summary>The most picture memory, at full size and 4 bytes a pixel, that one window opens: 16 pictures of 4096 x 4096.</summary>
    public const long MaxTotalBytes = 1L << 30;

    /// <summary>The longest side of the copy kept for the preview.</summary>
    public const int PreviewSide = 512;

    private sealed record Opened(string? Problem, (int Width, int Height, byte[] Rgba)? Small);

    private readonly ConditionalWeakTable<byte[], string> _keys = new();
    private readonly ConcurrentDictionary<string, Opened> _opened = new();
    private readonly ConcurrentDictionary<string, Lazy<byte[]?>> _encoded = new();
    private long _total;

    /// <summary>How many pictures have been decoded to look at them.</summary>
    public int Decodes { get; private set; }

    /// <summary>Why the picture cannot be used, or null; opens it the first time its bytes are asked about.</summary>
    public string? Problem(ModelImage image) => image.Problem ?? Open(image).Problem;

    /// <summary>The preview's copy of the picture, or null when it cannot be used.</summary>
    public (int Width, int Height, byte[] Rgba)? Small(ModelImage image) => image.Problem is null ? Open(image).Small : null;

    /// <summary>The picture as the upload sends it, encoded once from the full picture; null when it cannot be used. <paramref name="full"/>
    /// reads what the core's PNG reader does not.</summary>
    public byte[]? Encode(ModelImage image, Func<byte[], (int Width, int Height, byte[] Rgba)?>? full)
    {
        if (image.Problem is not null || image.Encoded.Length == 0)
            return null;
        string key = Key(image.Encoded);
        if (_opened.TryGetValue(key, out var seen) && seen.Problem is not null)
            return null;
        return _encoded.GetOrAdd(key, _ => new Lazy<byte[]?>(() => LmvModelUpload.EncodeTexture(image, full))).Value;
    }

    private string Key(byte[] bytes) => _keys.GetValue(bytes, b => Convert.ToHexString(SHA256.HashData(b)));

    private Opened Open(ModelImage image)
    {
        if (image.Encoded.Length == 0)
            return new Opened(TextureReasons.Unreadable, null);
        return _opened.GetOrAdd(Key(image.Encoded), _ => Read(image.Encoded));
    }

    private Opened Read(byte[] bytes)
    {
        static bool Over(int w, int h) => w > UploadImageRules.MaxSourceDimension || h > UploadImageRules.MaxSourceDimension;
        bool Fits(long w, long h) => w * h * 4 <= limit - _total;
        static Opened Not(string reason) => new(reason, null);
        // the size the picture's header states decides before anything is decoded
        var stated = StatedSize(bytes);
        if (stated is { } s)
        {
            if (Over(s.Width, s.Height)) return Not(TextureReasons.TooBig);
            if (!Fits(s.Width, s.Height)) return Not(TextureReasons.OverTotal);
        }
        Decodes++;
        if ((PngDecoder.Decode(bytes) ?? decode?.Invoke(bytes)) is not { Width: > 0, Height: > 0 } px)
            return Not(TextureReasons.Unreadable);
        if (Over(px.Width, px.Height)) return Not(TextureReasons.TooBig);
        if (!Fits(px.Width, px.Height)) return Not(TextureReasons.OverTotal);
        _total += (long)px.Width * px.Height * 4;
        int longest = Math.Max(px.Width, px.Height);
        if (longest <= PreviewSide)
            return new Opened(null, px);
        int w = Math.Max(1, (int)((long)px.Width * PreviewSide / longest)), h = Math.Max(1, (int)((long)px.Height * PreviewSide / longest));
        return new Opened(null, (w, h, UploadChecks.Scale(px.Rgba, px.Width, px.Height, w, h)));
    }

    /// <summary>The width and height a PNG, JPEG or WebP states in its header, or null when it states none that is found.</summary>
    private static (int Width, int Height)? StatedSize(ReadOnlySpan<byte> b)
    {
        static (int, int)? Positive(int w, int h) => w > 0 && h > 0 ? (w, h) : null;
        if (PngDecoder.IsPng(b))
            return b.Length >= 24 ? Positive(BinaryPrimitives.ReadInt32BigEndian(b[16..]), BinaryPrimitives.ReadInt32BigEndian(b[20..])) : null;
        if (b.Length >= 4 && b[0] == 0xFF && b[1] == 0xD8)
        {
            int at = 2;
            while (at + 4 <= b.Length)
            {
                if (b[at] != 0xFF) { at++; continue; }
                byte marker = b[at + 1];
                if (marker == 0xFF) { at++; continue; }
                if (marker is 0x01 or (>= 0xD0 and <= 0xD9)) { at += 2; continue; }
                int length = BinaryPrimitives.ReadUInt16BigEndian(b[(at + 2)..]);
                // a start of frame: C0 to CF, but not the tables and the arithmetic conditioning that share the range
                if (marker is >= 0xC0 and <= 0xCF and not (0xC4 or 0xC8 or 0xCC))
                    return at + 9 <= b.Length ? Positive(BinaryPrimitives.ReadUInt16BigEndian(b[(at + 7)..]), BinaryPrimitives.ReadUInt16BigEndian(b[(at + 5)..])) : null;
                at += 2 + length;
            }
            return null;
        }
        if (b.Length >= 30 && b[..4].SequenceEqual("RIFF"u8) && b.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            var chunk = b.Slice(12, 4);
            if (chunk.SequenceEqual("VP8X"u8))
                return Positive(1 + (b[24] | b[25] << 8 | b[26] << 16), 1 + (b[27] | b[28] << 8 | b[29] << 16));
            if (chunk.SequenceEqual("VP8 "u8))
                return Positive(BinaryPrimitives.ReadUInt16LittleEndian(b[26..]) & 0x3FFF, BinaryPrimitives.ReadUInt16LittleEndian(b[28..]) & 0x3FFF);
            if (chunk.SequenceEqual("VP8L"u8))
            {
                uint bits = BinaryPrimitives.ReadUInt32LittleEndian(b[21..]);
                return Positive(1 + (int)(bits & 0x3FFF), 1 + (int)(bits >> 14 & 0x3FFF));
            }
        }
        return null;
    }
}
