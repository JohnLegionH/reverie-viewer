// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using Viewer.Core.World;

namespace Viewer.Core.Protocol;

/// <summary>
/// Reads the PBR material ids from an object update's extra parameters, which LibreMetaverse 3.1.6 skips. The extra
/// parameter block is a count byte, then per parameter a 16-bit type, a 32-bit length and that many bytes (little
/// endian). The render material parameter (type 0x80) holds a count byte, then per entry a face index byte and a
/// 16-byte material id; a face's PBR material is the id of its entry, and a face with no entry has none. Every read is
/// bounds-checked; a block that runs past its data gives null.
/// </summary>
public static class ExtraParams
{
    public const ushort RenderMaterialType = 0x80;

    /// <summary>
    /// The render material entries in the extra parameter block at <paramref name="pos"/>: null when the block has no
    /// render material parameter or is malformed, else its entries (possibly none).
    /// </summary>
    public static IReadOnlyList<RenderMaterialEntry>? RenderMaterials(ReadOnlySpan<byte> data, int pos)
    {
        if (pos < 0 || pos >= data.Length)
            return null;
        int count = data[pos++];
        for (int k = 0; k < count; k++)
        {
            if (pos + 6 > data.Length)
                return null;
            ushort type = BinaryPrimitives.ReadUInt16LittleEndian(data[pos..]);
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(data[(pos + 2)..]);
            pos += 6;
            if (length > (uint)(data.Length - pos))
                return null;
            if (type == RenderMaterialType)
                return Entries(data.Slice(pos, (int)length));
            pos += (int)length;
        }
        return null;
    }

    private static IReadOnlyList<RenderMaterialEntry>? Entries(ReadOnlySpan<byte> p)
    {
        if (p.Length < 1)
            return null;
        int n = p[0];
        if (p.Length < 1 + n * 17)
            return null;
        var list = new List<RenderMaterialEntry>(n);
        for (int e = 0; e < n; e++)
        {
            var at = p.Slice(1 + e * 17, 17);
            list.Add(new RenderMaterialEntry(at[0], UuidFromBytes(at[1..])));
        }
        return list;
    }

    /// <summary>A UUID as it is sent on the wire (its 16 bytes in reading order, big endian).</summary>
    public static Guid UuidFromBytes(ReadOnlySpan<byte> b) => new(b[..16], bigEndian: true);

    /// <summary>
    /// For a compressed object update's data: its local id, its object kind (pcode) and where its extra parameter block
    /// starts; false when the data is too short or malformed. The compressed layout: full id (16), local id (4), pcode (1),
    /// state (1), CRC (4), material (1), click action (1), scale, position and rotation (12 each), flags (4), owner id
    /// (16); then, by flag, angular velocity (0x80, 12 bytes), parent id (0x20, 4), tree species (0x02, 1) or a
    /// scratch pad (0x01, a size byte and that many), floating text and its colour (0x04, a NUL-terminated string and 4),
    /// a media URL (0x200, NUL-terminated), particles (0x08, 86); then the extra parameter block.
    /// </summary>
    public static bool CompressedLayout(ReadOnlySpan<byte> d, out uint localId, out byte pcode, out int extraParamsAt)
    {
        localId = 0;
        pcode = 0;
        extraParamsAt = -1;
        const int fixedPart = 16 + 4 + 1 + 1 + 4 + 1 + 1 + 12 + 12 + 12 + 4 + 16;
        if (d.Length < fixedPart)
            return false;
        localId = BinaryPrimitives.ReadUInt32LittleEndian(d[16..]);
        pcode = d[20];
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(d[(fixedPart - 20)..]);
        int i = fixedPart;
        if ((flags & 0x80) != 0) i += 12;
        if ((flags & 0x20) != 0) i += 4;
        if ((flags & 0x02) != 0) i += 1;
        else if ((flags & 0x01) != 0)
        {
            if (i >= d.Length) return false;
            i += 1 + d[i];
        }
        if ((flags & 0x04) != 0)
        {
            if (!SkipNul(d, ref i)) return false;
            i += 4;
        }
        if ((flags & 0x200) != 0 && !SkipNul(d, ref i))
            return false;
        if ((flags & 0x08) != 0) i += 86;
        if (i >= d.Length)
            return false;
        extraParamsAt = i;
        return true;
    }

    /// <summary>Where the parts of a compressed update's data sit; an offset is -1 when the update has no such part or the data is too short to find it.</summary>
    /// <param name="LegacyParticlesAt">The 86-byte legacy particle block (flag 0x08).</param>
    /// <param name="ExtraParamsAt">The extra parameter block.</param>
    /// <param name="NewParticlesAt">Where the new particle block of a prim starts if it has one (flag 0x400): the end of the texture animation, which is the end of the data when the update carries no such block.</param>
    public readonly record struct CompressedParts(uint LocalId, byte PCode, Guid FullId, Guid OwnerId, uint Flags, int LegacyParticlesAt, int ExtraParamsAt, int NewParticlesAt);

    /// <summary>
    /// <see cref="CompressedLayout(ReadOnlySpan{byte}, out uint, out byte, out int)"/> with the rest of what is needed to read an update's particle systems: the ids,
    /// the flags, the legacy block's offset and, for a prim, the offset after everything that precedes the new block. After the extra parameters the official
    /// order is (llviewerobject.cpp:1905-1940, llvovolume.cpp:446-523): sound (flag 0x10: id 16, gain 4, flags 1, radius 4), name values (0x100, NUL-terminated),
    /// path and profile (23 bytes), the texture entry (a 32-bit size and that many bytes), the texture animation (flag 0x40, the same), the new particle block (0x400).
    /// </summary>
    public static bool CompressedLayout(ReadOnlySpan<byte> d, out CompressedParts parts)
    {
        parts = default;
        if (!CompressedLayout(d, out uint localId, out byte pcode, out int extraAt))
            return false;
        uint flags = BinaryPrimitives.ReadUInt32LittleEndian(d[64..]);
        int newAt = pcode == 9 ? WalkToNewParticles(d, extraAt, flags) : -1;
        parts = new CompressedParts(localId, pcode, UuidFromBytes(d), UuidFromBytes(d[68..]), flags,
            (flags & 0x08) != 0 ? extraAt - 86 : -1, extraAt, newAt);
        return true;
    }

    private static int WalkToNewParticles(ReadOnlySpan<byte> d, int i, uint flags)
    {
        int count = d[i++];
        for (int k = 0; k < count; k++)
        {
            if (i + 6 > d.Length) return -1;
            uint length = BinaryPrimitives.ReadUInt32LittleEndian(d[(i + 2)..]);
            i += 6;
            if (length > (uint)(d.Length - i)) return -1;
            i += (int)length;
        }
        if ((flags & 0x10) != 0) i += 16 + 4 + 1 + 4;
        if ((flags & 0x100) != 0 && !SkipNul(d, ref i)) return -1;
        i += 23;
        if (!SkipSized(d, ref i)) return -1;
        if ((flags & 0x40) != 0 && !SkipSized(d, ref i)) return -1;
        return i <= d.Length ? i : -1;
    }

    private static bool SkipSized(ReadOnlySpan<byte> d, ref int i)
    {
        if (i < 0 || i + 4 > d.Length) return false;
        int size = BinaryPrimitives.ReadInt32LittleEndian(d[i..]);
        if (size < 0 || size > d.Length - i - 4) return false;
        i += 4 + size;
        return true;
    }

    private static bool SkipNul(ReadOnlySpan<byte> d, ref int i)
    {
        if (i >= d.Length) return false;
        int n = d[i..].IndexOf((byte)0);
        if (n < 0) return false;
        i += n + 1;
        return true;
    }
}
