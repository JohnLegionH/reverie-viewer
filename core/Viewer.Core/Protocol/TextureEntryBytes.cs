// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Protocol;

/// <summary>
/// Rewrites the rotation section of a serialised texture entry. The library packs a rotation with a remainder (a signed turn, so
/// 270 degrees becomes -8192); the official viewer packs it with fmod and keeps 24576 (llprimitive.cpp, packTEMessage), so a rotation
/// the person edited is written here, and nothing else in the entry is touched. Layout (the wire format of message_template.msg's
/// TextureEntry): per field, a default value, then groups of a face bit mask (7 bits a byte, the high bit says more follow, the most
/// significant group first, face 0 the lowest bit) and a value, ended by a zero byte. The fields in order: texture id (16 bytes),
/// colour (4), repeat U (4), repeat V (4), offset U (2), offset V (2), rotation (2).
/// </summary>
internal static class TextureEntryBytes
{
    private const int Faces = 32;

    /// <summary>The rotation short the official viewer packs for <paramref name="radians"/>: fmod by a turn, scaled to 0x8000 a turn,
    /// rounded half up (ll_round), cast to a signed 16 bit value.</summary>
    public static short OfficialRotationShort(float radians)
    {
        const float turn = 6.2831853f;
        float r = radians % turn;
        return unchecked((short)(int)MathF.Floor(r / turn * 32768f + 0.5f));
    }

    /// <summary>The rotation short a library face holds: its getter returns the stored short times a fixed scale, so this gives the
    /// short back, sign and all.</summary>
    public static short StoredRotationShort(float rotation) => unchecked((short)(int)MathF.Round(rotation / (6.2831853f / 32768f)));

    /// <summary>The entry with each listed face's rotation set to the given short (and the default rotation, when given); every other
    /// byte, face and field stays as it was. An entry that cannot be walked is returned as it is.</summary>
    public static byte[] WithRotations(byte[] entry, IReadOnlyDictionary<int, short> rotations, short? defaultRotation = null)
    {
        if (rotations.Count == 0 && defaultRotation is null)
            return entry;
        int pos = 0;
        foreach (int size in (ReadOnlySpan<int>)[16, 4, 4, 4, 2, 2])
        {
            pos += size;
            if (pos > entry.Length)
                return entry;
            while (ReadMask(entry, ref pos, out _))
                pos += size;
            if (pos > entry.Length)
                return entry;
        }
        int start = pos;
        if (pos + 2 > entry.Length)
            return entry;
        short def = defaultRotation ?? BitConverter.ToInt16(entry, pos);
        pos += 2;
        var perFace = new short[Faces];
        Array.Fill(perFace, def);
        while (ReadMask(entry, ref pos, out ulong mask))
        {
            if (pos + 2 > entry.Length)
                return entry;
            short v = BitConverter.ToInt16(entry, pos);
            pos += 2;
            for (int f = 0; f < Faces; f++)
                if ((mask & (1UL << f)) != 0)
                    perFace[f] = v;
        }
        int end = pos;
        foreach (var (face, value) in rotations)
            if (face >= 0 && face < Faces)
                perFace[face] = value;

        using var ms = new MemoryStream();
        ms.Write(entry, 0, start);
        ms.Write(BitConverter.GetBytes(def));
        var done = new HashSet<short>();
        for (int f = 0; f < Faces; f++)
        {
            short v = perFace[f];
            if (v == def || !done.Add(v))
                continue;
            ulong mask = 0;
            for (int g = f; g < Faces; g++)
                if (perFace[g] == v)
                    mask |= 1UL << g;
            WriteMask(ms, mask);
            ms.Write(BitConverter.GetBytes(v));
        }
        ms.WriteByte(0);
        ms.Write(entry, end, entry.Length - end);
        return ms.ToArray();
    }

    private static bool ReadMask(byte[] data, ref int pos, out ulong mask)
    {
        mask = 0;
        if (pos >= data.Length)
            return false;
        byte b = data[pos++];
        if (b == 0)
            return false;
        mask = (ulong)(uint)(b & 0x7F);
        while ((b & 0x80) != 0 && pos < data.Length)
        {
            b = data[pos++];
            mask = (mask << 7) | (ulong)(uint)(b & 0x7F);
        }
        return true;
    }

    private static void WriteMask(MemoryStream ms, ulong mask)
    {
        int groups = 1;
        while (groups < 10 && (mask >> (7 * groups)) != 0)
            groups++;
        for (int g = groups - 1; g >= 0; g--)
        {
            byte b = (byte)((mask >> (7 * g)) & 0x7F);
            if (g > 0)
                b |= 0x80;
            ms.WriteByte(b);
        }
    }
}
