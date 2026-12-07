// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Numerics;
using Viewer.Core.World;

namespace Viewer.Core.Protocol;

/// <summary>What a compressed update says about its object's particle system (see <see cref="ParticleBlock.ReadCompressed"/>).</summary>
/// <param name="System">The system after the update's blocks are applied in order; null: the object has none (or its block was invalid).</param>
public readonly record struct CompressedParticles(uint LocalId, Guid FullId, Guid OwnerId, byte PCode, ParticleSystemData? System);

/// <summary>
/// Decodes the particle system an object update carries, following the official viewer's unpack rules (this is a port in behaviour, written from
/// reading the official source, of llmessage/llpartdata.cpp LLPartSysData and LLPartData, with the fixed-point rule of llmessage/lldatapacker.cpp
/// LLDataPacker::unpackFixed). Three places carry it:
/// <list type="bullet">
/// <item>a full ObjectUpdate's PSBlock field, which is empty, the 86-byte legacy block, or a sized block of 94 to 98 bytes
/// (<see cref="FromFullUpdate"/>; llviewerobject.cpp:1553, llpartdata.cpp:327-397);</item>
/// <item>a compressed update with the special-code flag 0x08: the 86-byte legacy block, after the text and the media URL
/// (<see cref="FromCompressedLegacy"/>; llviewerobject.cpp:1888-1890);</item>
/// <item>a compressed update of a prim with the flag 0x400: a sized block at the very end of the data
/// (<see cref="FromCompressedNew"/>; llvovolume.cpp:520-523).</item>
/// </list>
/// A result of null means "no system": the caller removes any system the object had, as the official viewer's unpack does (an existing source whose
/// block is null or fails to unpack is set dead, llviewerobject.cpp:6411-6506). Where the official reader meets a block cut short it carries on with
/// stale values; this decoder treats it as invalid instead.
/// </summary>
public static class ParticleBlock
{
    /// <summary>The object kind a compressed update's particle block of the new kind belongs to (LL_PCODE_VOLUME, a prim).</summary>
    public const byte PrimPCode = 9;

    private const int SystemSize = 68;                   // PS_SYS_DATA_BLOCK_SIZE (llpartdata.cpp:43)
    private const int LegacyPartSize = 18;               // PS_LEGACY_PART_DATA_BLOCK_SIZE (llpartdata.cpp:42)
    private const int LegacyBlockSize = SystemSize + LegacyPartSize;   // PS_LEGACY_DATA_BLOCK_SIZE (llpartdata.cpp:50)
    private const int MaxBlockSize = SystemSize + LegacyPartSize + 2 + 2 + 8;   // PS_MAX_DATA_BLOCK_SIZE (llpartdata.cpp:44-48)
    private const int GlowSize = 2;                      // PS_PART_DATA_GLOW_SIZE
    private const int BlendSize = 2;                     // PS_PART_DATA_BLEND_SIZE
    private const float MinBurstRate = 0.01f;            // llpartdata.cpp:253
    private const float ByteToUnit = 1f / 255f;          // LLColor4::setVec(const LLColor4U&), v4color.cpp:190

    /// <summary>
    /// The system in a full ObjectUpdate's PSBlock, or null when it has none: an empty block, one over 98 bytes, a sized block whose system size is over
    /// 68, or a zero crc (LLPartSysData::isNullPS, llpartdata.cpp:327-369), or a block that does not unpack (LLPartSysData::unpackBlock, 372-397).
    /// </summary>
    public static ParticleSystemData? FromFullUpdate(ReadOnlySpan<byte> psBlock)
    {
        int size = psBlock.Length;
        if (size == 0 || size > MaxBlockSize)
            return null;
        var peek = new Reader(psBlock);
        if (size > LegacyBlockSize && peek.S32() > SystemSize)
            return null;   // a sized block names a system this viewer does not know
        if (peek.U32() == 0 || !peek.Ok)
            return null;   // crc 0: no system (a block under four bytes cannot hold one)
        var r = new Reader(psBlock);
        return size == LegacyBlockSize ? ReadLegacy(ref r) : ReadSized(ref r);
    }

    /// <summary>The legacy block at <paramref name="at"/> in a compressed update's data (its flag 0x08), or null when the data ends inside it. No crc test: the official reader makes the source from it as it stands.</summary>
    public static ParticleSystemData? FromCompressedLegacy(ReadOnlySpan<byte> data, int at)
    {
        if (at < 0 || at > data.Length)
            return null;
        var r = new Reader(data[at..]);
        return ReadLegacy(ref r);
    }

    /// <summary>The sized block at <paramref name="at"/> in a compressed update's data (its flag 0x400), or null when it does not unpack. No crc test, as for the legacy block.</summary>
    public static ParticleSystemData? FromCompressedNew(ReadOnlySpan<byte> data, int at)
    {
        if (at < 0 || at > data.Length)
            return null;
        var r = new Reader(data[at..]);
        return ReadSized(ref r);
    }

    /// <summary>
    /// What a compressed update of any object says about its particle system, applying its blocks in the order the official viewer does
    /// (llviewerobject.cpp:1888-1895 then llvovolume.cpp:520-523): the legacy block when the flag 0x08 is set, else nothing at all when the flag 0x400 is not set
    /// either (the system is removed), then, for a prim with the flag 0x400, the new block over whatever the legacy one made. False when the data is too short
    /// to read or the update says nothing (the flag 0x400 on another kind of object, which the official viewer does not read).
    /// </summary>
    public static bool ReadCompressed(ReadOnlySpan<byte> data, out CompressedParticles result)
    {
        result = default;
        if (!ExtraParams.CompressedLayout(data, out var p))
            return false;
        bool legacy = (p.Flags & 0x08) != 0, fresh = (p.Flags & 0x400) != 0, prim = p.PCode == PrimPCode;
        ParticleSystemData? system = null;
        if (legacy)
            system = FromCompressedLegacy(data, p.LegacyParticlesAt);
        else if (fresh && !prim)
            return false;
        if (fresh && prim)
            system = FromCompressedNew(data, p.NewParticlesAt);
        result = new CompressedParticles(p.LocalId, p.FullId, p.OwnerId, p.PCode, system);
        return true;
    }

    // ---------------- reading ----------------

    /// <summary>The system's own fields, read before its particle block (the official LLPartSysData::unpackSystem, llpartdata.cpp:243-270).</summary>
    private readonly record struct SystemFields(
        uint Crc, uint Flags, byte Pattern, float MaxAge, float StartAge, float Inner, float Outer, float BurstRate, float Radius,
        float SpeedMin, float SpeedMax, byte Count, Vector3 Angular, Vector3 Accel, Guid Image, Guid Target)
    {
        public ParticleSystemData With(ParticleData part) => new(Crc, Flags, Pattern, MaxAge, StartAge, Inner, Outer, BurstRate, Radius, SpeedMin, SpeedMax, Count, Angular, Accel, Image, Target, part);
    }

    private static SystemFields ReadSystem(ref Reader r)
    {
        uint crc = r.U32();
        uint flags = r.U32();
        byte pattern = r.U8();
        float maxAge = r.Fixed(false, 8, 8);
        float startAge = r.Fixed(false, 8, 8);
        float inner = r.Fixed(false, 3, 5);
        float outer = r.Fixed(false, 3, 5);
        float burstRate = Math.Max(MinBurstRate, r.Fixed(false, 8, 8));
        float radius = r.Fixed(false, 8, 8);
        float speedMin = r.Fixed(false, 8, 8);
        float speedMax = r.Fixed(false, 8, 8);
        byte count = r.U8();
        var angular = new Vector3(r.Fixed(true, 8, 7), r.Fixed(true, 8, 7), r.Fixed(true, 8, 7));
        var accel = new Vector3(r.Fixed(true, 8, 7), r.Fixed(true, 8, 7), r.Fixed(true, 8, 7));
        var image = r.Id();
        var target = r.Id();
        return new SystemFields(crc, flags, pattern, maxAge, startAge, inner, outer, burstRate, radius, speedMin, speedMax, count, angular, accel, image, target);
    }

    /// <summary>The legacy particle block: flags, age, two colours, two scales (LLPartData::unpackLegacy, llpartdata.cpp:74-96). Glow and blend are not in it and take their defaults.</summary>
    private static ParticleData ReadPartLegacy(ref Reader r)
    {
        uint flags = r.U32();
        float maxAge = r.Fixed(false, 8, 8);
        var start = r.Color();
        var end = r.Color();
        var startScale = new Vector2(r.Fixed(false, 3, 5), r.Fixed(false, 3, 5));
        var endScale = new Vector2(r.Fixed(false, 3, 5), r.Fixed(false, 3, 5));
        return new ParticleData(flags, maxAge, start, end, startScale, endScale, 0f, 0f, ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha);
    }

    /// <summary>The 86-byte block: the system and the legacy particle block with no size fields (LLPartSysData::unpackLegacy, llpartdata.cpp:272-277).</summary>
    private static ParticleSystemData? ReadLegacy(ref Reader r)
    {
        var fields = ReadSystem(ref r);
        var part = ReadPartLegacy(ref r);
        return r.Ok ? fields.With(part) : null;
    }

    /// <summary>
    /// The sized block: a system size that must be 68, the system, a particle block size, the legacy particle block, then glow (two bytes, over 255) when
    /// the particle flag 0x10000 is set and a blend pair (two bytes) when 0x20000 is. Bytes the size names beyond those reject the system
    /// (LLPartSysData::unpack, llpartdata.cpp:279-308; LLPartData::unpack, 98-152).
    /// </summary>
    private static ParticleSystemData? ReadSized(ref Reader r)
    {
        int systemSize = r.S32();
        if (!r.Ok || systemSize != SystemSize)
            return null;   // an unknown system layout is skipped by the official reader and the system rejected
        var fields = ReadSystem(ref r);
        int partSize = r.S32();
        var part = ReadPartLegacy(ref r);
        int left = partSize - LegacyPartSize;
        if ((part.Flags & ParticleFlags.DataGlow) != 0)
        {
            if (left < GlowSize) return null;
            part = part with { StartGlow = r.U8() / 255f, EndGlow = r.U8() / 255f };
            left -= GlowSize;
        }
        if ((part.Flags & ParticleFlags.DataBlend) != 0)
        {
            if (left < BlendSize) return null;
            part = part with { BlendSource = r.U8(), BlendDest = r.U8() };
            left -= BlendSize;
        }
        if (left > 0 || !r.Ok)
            return null;   // "this particle system won't display properly, better to not show anything"
        return fields.With(part);
    }

    /// <summary>A little-endian reader over a span that notes when a read runs past the end instead of throwing.</summary>
    private ref struct Reader
    {
        private readonly ReadOnlySpan<byte> _d;
        public int Pos;
        public bool Ok;

        public Reader(ReadOnlySpan<byte> d) { _d = d; Pos = 0; Ok = true; }

        private bool Take(int n)
        {
            if (Pos < 0 || n > _d.Length - Pos) { Ok = false; Pos += n; return false; }
            return true;
        }

        public byte U8()
        {
            if (!Take(1)) return 0;
            return _d[Pos++];
        }

        public ushort U16()
        {
            if (!Take(2)) return 0;
            var v = BinaryPrimitives.ReadUInt16LittleEndian(_d[Pos..]);
            Pos += 2;
            return v;
        }

        public uint U32()
        {
            if (!Take(4)) return 0;
            var v = BinaryPrimitives.ReadUInt32LittleEndian(_d[Pos..]);
            Pos += 4;
            return v;
        }

        public int S32() => (int)U32();

        /// <summary>A fixed-point number: the raw unsigned value over 2^frac, less 2^int when signed (LLDataPacker::unpackFixed, lldatapacker.cpp:116-171). Eight bits or fewer are one byte, up to 16 two.</summary>
        public float Fixed(bool signed, int intBits, int fracBits)
        {
            int total = intBits + fracBits + (signed ? 1 : 0);
            float v = total <= 8 ? U8() : total <= 16 ? U16() : U32();
            v /= 1 << fracBits;
            if (signed) v -= 1 << intBits;
            return v;
        }

        /// <summary>Four bytes (red, green, blue, alpha) as 0 to 1 each (LLDataPacker::unpackColor4U with LLColor4::setVec, v4color.cpp:190-197).</summary>
        public Vector4 Color() => new(U8() * ByteToUnit, U8() * ByteToUnit, U8() * ByteToUnit, U8() * ByteToUnit);

        public Guid Id()
        {
            if (!Take(16)) return Guid.Empty;
            var g = ExtraParams.UuidFromBytes(_d.Slice(Pos, 16));
            Pos += 16;
            return g;
        }
    }
}
