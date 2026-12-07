// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Numerics;
using Viewer.Core.Protocol;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The particle system bytes of an object update, decoded the way the official viewer unpacks them (llmessage/llpartdata.cpp, with the
/// fixed-point rule of llmessage/lldatapacker.cpp LLDataPacker::unpackFixed): the full update's PSBlock (the legacy 86-byte block and the
/// newer sized block), and the compressed update's legacy (flag 0x08) and new (flag 0x400) blocks. Blocks are built here field by field
/// from the wire layout, with the expected numbers written out, and seven captured compressed updates stand beside them.
/// </summary>
public class ParticleBlockTests
{
    // ---------------- building blocks from values (the inverse of the unpack) ----------------

    internal sealed record Sys(
        uint Crc = 1, uint Flags = 0, byte Pattern = 2, float MaxAge = 0, float StartAge = 0, float Inner = 0, float Outer = 0,
        float BurstRate = 0.5f, float Radius = 0, float SpeedMin = 1, float SpeedMax = 1, byte Count = 1,
        Vector3 Ang = default, Vector3 Accel = default, Guid Image = default, Guid Target = default);

    internal sealed record Part(
        uint Flags = 0, float MaxAge = 1, byte[]? StartColor = null, byte[]? EndColor = null,
        float SX0 = 1, float SY0 = 1, float SX1 = 1, float SY1 = 1);

    private static void U16(List<byte> b, int v) { b.Add((byte)v); b.Add((byte)(v >> 8)); }
    private static void U32(List<byte> b, uint v) { U16(b, (int)(v & 0xFFFF)); U16(b, (int)(v >> 16)); }
    private static void S32(List<byte> b, int v) => U32(b, (uint)v);
    /// <summary>A fixed-point number as the wire holds it: its value times 2^frac, plus 2^(int + frac) when signed.</summary>
    private static int Raw(float v, int intBits, int fracBits, bool signed) => (int)(v * (1 << fracBits)) + (signed ? 1 << (intBits + fracBits) : 0);
    private static void Fx(List<byte> b, float v, int i, int f, bool signed)
    {
        if (i + f + (signed ? 1 : 0) <= 8) b.Add((byte)Raw(v, i, f, signed)); else U16(b, Raw(v, i, f, signed));
    }
    private static void Id(List<byte> b, Guid g) => b.AddRange(g.ToByteArray(bigEndian: true));

    internal static byte[] System68(Sys s)
    {
        var b = new List<byte>();
        U32(b, s.Crc); U32(b, s.Flags); b.Add(s.Pattern);
        Fx(b, s.MaxAge, 8, 8, false); Fx(b, s.StartAge, 8, 8, false);
        Fx(b, s.Inner, 3, 5, false); Fx(b, s.Outer, 3, 5, false);
        Fx(b, s.BurstRate, 8, 8, false); Fx(b, s.Radius, 8, 8, false); Fx(b, s.SpeedMin, 8, 8, false); Fx(b, s.SpeedMax, 8, 8, false);
        b.Add(s.Count);
        Fx(b, s.Ang.X, 8, 7, true); Fx(b, s.Ang.Y, 8, 7, true); Fx(b, s.Ang.Z, 8, 7, true);
        Fx(b, s.Accel.X, 8, 7, true); Fx(b, s.Accel.Y, 8, 7, true); Fx(b, s.Accel.Z, 8, 7, true);
        Id(b, s.Image); Id(b, s.Target);
        Assert.Equal(68, b.Count);
        return b.ToArray();
    }

    internal static byte[] Part18(Part p)
    {
        var b = new List<byte>();
        U32(b, p.Flags); Fx(b, p.MaxAge, 8, 8, false);
        b.AddRange(p.StartColor ?? [255, 255, 255, 255]); b.AddRange(p.EndColor ?? [255, 255, 255, 255]);
        Fx(b, p.SX0, 3, 5, false); Fx(b, p.SY0, 3, 5, false); Fx(b, p.SX1, 3, 5, false); Fx(b, p.SY1, 3, 5, false);
        Assert.Equal(18, b.Count);
        return b.ToArray();
    }

    /// <summary>The 86-byte legacy block: the system, then the particle block, with no size fields.</summary>
    internal static byte[] Legacy86(Sys s, Part p) => [.. System68(s), .. Part18(p)];

    /// <summary>The sized block: a system size, the system, a particle block size, the particle block, then glow and blend bytes as given.</summary>
    internal static byte[] Sized(Sys s, Part p, byte[]? glow = null, byte[]? blend = null, int? sysSize = null, int? partSize = null, byte[]? extra = null)
    {
        var b = new List<byte>();
        S32(b, sysSize ?? 68);
        b.AddRange(System68(s));
        S32(b, partSize ?? 18 + (glow?.Length ?? 0) + (blend?.Length ?? 0));
        b.AddRange(Part18(p));
        if (glow is not null) b.AddRange(glow);
        if (blend is not null) b.AddRange(blend);
        if (extra is not null) b.AddRange(extra);
        return b.ToArray();
    }

    private static readonly Guid Image = Guid.Parse("b3e84d17-52a0-4c96-8f1b-7a2d9e603c45");
    private static readonly Guid Target = Guid.Parse("0d9a7f62-c4e1-4b38-a5d7-2f81b6e90a14");
    private const float Byte = 1f / 255f;

    /// <summary>Every field given a different, exactly representable value.</summary>
    internal static readonly Sys Full = new(
        Crc: 0xA1B2C3D4, Flags: 0x3, Pattern: 0x08, MaxAge: 12.5f, StartAge: 3.25f, Inner: 0.5f, Outer: 1.5625f,
        BurstRate: 0.75f, Radius: 2.5f, SpeedMin: 0.5f, SpeedMax: 7.25f, Count: 17,
        Ang: new Vector3(-1.5f, 0.25f, 3f), Accel: new Vector3(0f, -9.8125f, 100.5f), Image: Image, Target: Target);

    internal static readonly Part FullPart = new(
        Flags: ParticleFlags.InterpColor | ParticleFlags.InterpScale | ParticleFlags.Wind | ParticleFlags.Emissive, MaxAge: 6.5f,
        StartColor: [255, 128, 64, 32], EndColor: [0, 10, 20, 30], SX0: 0.5f, SY0: 1.25f, SX1: 3.75f, SY1: 4f);

    private static void AssertFull(ParticleSystemData d, uint crc = 0xA1B2C3D4)
    {
        Assert.Equal(crc, d.Crc);
        Assert.Equal(3u, d.Flags);
        Assert.Equal((byte)0x08, d.Pattern);
        Assert.Equal(12.5f, d.MaxAge);
        Assert.Equal(3.25f, d.StartAge);
        Assert.Equal(0.5f, d.InnerAngle);
        Assert.Equal(1.5625f, d.OuterAngle);
        Assert.Equal(0.75f, d.BurstRate);
        Assert.Equal(2.5f, d.BurstRadius);
        Assert.Equal(0.5f, d.BurstSpeedMin);
        Assert.Equal(7.25f, d.BurstSpeedMax);
        Assert.Equal((byte)17, d.BurstPartCount);
        Assert.Equal(new Vector3(-1.5f, 0.25f, 3f), d.AngularVelocity);
        Assert.Equal(new Vector3(0f, -9.8125f, 100.5f), d.PartAccel);
        Assert.Equal(Image, d.PartImageId);
        Assert.Equal(Target, d.TargetId);
        var p = d.Part;
        Assert.Equal(6.5f, p.MaxAge);
        Assert.Equal(new Vector4(255 * Byte, 128 * Byte, 64 * Byte, 32 * Byte), p.StartColor);
        Assert.Equal(new Vector4(0 * Byte, 10 * Byte, 20 * Byte, 30 * Byte), p.EndColor);
        Assert.Equal(new Vector2(0.5f, 1.25f), p.StartScale);
        Assert.Equal(new Vector2(3.75f, 4f), p.EndScale);
    }

    // ---------------- the full update's block ----------------

    [Fact]
    public void A_legacy_86_byte_block_in_a_full_update_decodes_every_field()
    {
        var d = ParticleBlock.FromFullUpdate(Legacy86(Full, FullPart));
        Assert.NotNull(d);
        AssertFull(d);
        Assert.Equal(FullPart.Flags, d.Part.Flags);
        // a legacy block carries no glow and no blend pair: the official defaults (llpartdata.cpp:90-93)
        Assert.Equal(0f, d.Part.StartGlow);
        Assert.Equal(0f, d.Part.EndGlow);
        Assert.Equal(ParticleFlags.BlendSourceAlpha, d.Part.BlendSource);
        Assert.Equal(ParticleFlags.BlendOneMinusSourceAlpha, d.Part.BlendDest);
    }

    [Fact]
    public void A_sized_94_byte_block_decodes_like_the_legacy_one_with_the_defaults()
    {
        var block = Sized(Full, FullPart);
        Assert.Equal(94, block.Length);
        var d = ParticleBlock.FromFullUpdate(block);
        Assert.NotNull(d);
        AssertFull(d);
        Assert.Equal(0f, d.Part.StartGlow);
        Assert.Equal(ParticleFlags.BlendSourceAlpha, d.Part.BlendSource);
        Assert.Equal(ParticleFlags.BlendOneMinusSourceAlpha, d.Part.BlendDest);
    }

    [Fact]
    public void A_sized_block_with_glow_reads_start_and_end_glow_over_255()
    {
        var block = Sized(Full, FullPart with { Flags = FullPart.Flags | ParticleFlags.DataGlow }, glow: [255, 51]);
        Assert.Equal(96, block.Length);
        var d = ParticleBlock.FromFullUpdate(block)!;
        Assert.Equal(255 / 255f, d.Part.StartGlow);
        Assert.Equal(51 / 255f, d.Part.EndGlow);
        Assert.Equal(ParticleFlags.BlendSourceAlpha, d.Part.BlendSource);   // no blend bytes: the default pair
    }

    [Fact]
    public void A_sized_block_with_a_blend_pair_reads_both_factors()
    {
        var block = Sized(Full, FullPart with { Flags = FullPart.Flags | ParticleFlags.DataBlend }, blend: [7, 1]);
        Assert.Equal(96, block.Length);
        var d = ParticleBlock.FromFullUpdate(block)!;
        Assert.Equal((byte)7, d.Part.BlendSource);
        Assert.Equal((byte)1, d.Part.BlendDest);
        Assert.Equal(0f, d.Part.StartGlow);
        Assert.Equal(0f, d.Part.EndGlow);
    }

    [Fact]
    public void A_sized_block_with_glow_and_blend_is_98_bytes_and_reads_both()
    {
        var block = Sized(Full, FullPart with { Flags = FullPart.Flags | ParticleFlags.DataGlow | ParticleFlags.DataBlend }, glow: [10, 20], blend: [0, 0]);
        Assert.Equal(98, block.Length);
        var d = ParticleBlock.FromFullUpdate(block)!;
        Assert.Equal(10 / 255f, d.Part.StartGlow);
        Assert.Equal(20 / 255f, d.Part.EndGlow);
        Assert.Equal((byte)0, d.Part.BlendSource);   // 0 is a valid factor (one); only the missing pair defaults
        Assert.Equal((byte)0, d.Part.BlendDest);
        AssertFull(d);
    }

    [Fact]
    public void The_particle_flags_are_kept_as_sent_including_the_glow_and_blend_markers()
    {
        uint flags = FullPart.Flags | ParticleFlags.DataGlow | ParticleFlags.DataBlend | ParticleFlags.Ribbon;
        var d = ParticleBlock.FromFullUpdate(Sized(Full, FullPart with { Flags = flags }, glow: [1, 2], blend: [7, 9]))!;
        Assert.Equal(flags, d.Part.Flags);
    }

    [Fact]
    public void Burst_rate_zero_reads_as_0_01_and_smaller_than_that_is_raised_to_it_too()
    {
        var zero = ParticleBlock.FromFullUpdate(Legacy86(Full with { BurstRate = 0f }, FullPart))!;
        Assert.Equal(0.01f, zero.BurstRate);   // llpartdata.cpp:253, llmax(0.01f, mBurstRate)
        var tiny = ParticleBlock.FromFullUpdate(Legacy86(Full with { BurstRate = 1f / 256f }, FullPart))!;   // wire value 1 = 0.00390625
        Assert.Equal(0.01f, tiny.BurstRate);
        var under = ParticleBlock.FromFullUpdate(Legacy86(Full with { BurstRate = 2f / 256f }, FullPart))!;   // wire value 2 = 0.0078125, still under
        Assert.Equal(0.01f, under.BurstRate);
        var one = ParticleBlock.FromFullUpdate(Legacy86(Full with { BurstRate = 3f / 256f }, FullPart))!;   // wire value 3 = 0.01171875, above the floor
        Assert.Equal(3f / 256f, one.BurstRate);
    }

    [Fact]
    public void Fixed_point_numbers_follow_the_official_rule_at_their_extremes()
    {
        // signed 8.7 (16 bits): value = raw / 128 - 256; unsigned 8.8: raw / 256; unsigned 3.5 (8 bits): raw / 32 (lldatapacker.cpp:116-171)
        var b = Legacy86(Full, FullPart);
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(24), 0);         // angular velocity x: the minimum
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(26), 0x8000);    // y: zero
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(28), 0xFFFF);    // z: the maximum
        BinaryPrimitives.WriteUInt16LittleEndian(b.AsSpan(9), 0xFFFF);     // max age: 255.99609375
        b[13] = 0xFF;                                                      // inner angle: 7.96875
        b[14] = 0x01;                                                      // outer angle: 0.03125
        var d = ParticleBlock.FromFullUpdate(b)!;
        Assert.Equal(new Vector3(-256f, 0f, 65535f / 128f - 256f), d.AngularVelocity);
        Assert.Equal(65535f / 256f, d.MaxAge);
        Assert.Equal(255f / 32f, d.InnerAngle);
        Assert.Equal(1f / 32f, d.OuterAngle);
    }

    [Fact]
    public void A_ids_bytes_are_in_reading_order()
    {
        var d = ParticleBlock.FromFullUpdate(Legacy86(Full, FullPart))!;
        Assert.Equal("b3e84d17-52a0-4c96-8f1b-7a2d9e603c45", d.PartImageId.ToString());
        Assert.Equal(ExtraParams.UuidFromBytes(Legacy86(Full, FullPart).AsSpan(36)), d.PartImageId);
    }

    [Fact]
    public void An_empty_block_is_no_system()
    {
        Assert.Null(ParticleBlock.FromFullUpdate([]));   // isNullPS: size 0 (llpartdata.cpp:336-339)
    }

    [Fact]
    public void A_block_over_98_bytes_is_no_system()
    {
        var big = Sized(Full, FullPart, glow: [1, 2], blend: [7, 9], extra: [0]);
        Assert.Equal(99, big.Length);
        Assert.Null(ParticleBlock.FromFullUpdate(big));   // isNullPS: newer than this viewer knows (llpartdata.cpp:341-346)
    }

    [Fact]
    public void A_zero_crc_in_a_full_update_is_no_system()
    {
        Assert.Null(ParticleBlock.FromFullUpdate(Legacy86(Full with { Crc = 0 }, FullPart)));   // llpartdata.cpp:364-367
        Assert.Null(ParticleBlock.FromFullUpdate(Sized(Full with { Crc = 0 }, FullPart)));
    }

    [Theory]
    [InlineData(69)]   // larger than the known system: isNullPS treats it as null (llpartdata.cpp:354-359)
    [InlineData(200)]
    [InlineData(67)]   // smaller: unpack skips it and reports failure (llpartdata.cpp:286-304)
    [InlineData(0)]
    public void A_system_size_other_than_68_is_rejected(int size)
    {
        Assert.Null(ParticleBlock.FromFullUpdate(Sized(Full, FullPart, sysSize: size)));
    }

    [Fact]
    public void Leftover_bytes_in_the_particle_block_reject_the_system()
    {
        // 4 bytes the particle size names that no flag explains: "won't display properly, better to not show anything" (llpartdata.cpp:138-148)
        var block = Sized(Full, FullPart, partSize: 22, extra: [1, 2, 3, 4]);
        Assert.Equal(98, block.Length);
        Assert.Null(ParticleBlock.FromFullUpdate(block));
    }

    [Fact]
    public void A_glow_flag_without_room_for_glow_rejects_the_system()
    {
        Assert.Null(ParticleBlock.FromFullUpdate(Sized(Full, FullPart with { Flags = ParticleFlags.DataGlow }, partSize: 18)));   // llpartdata.cpp:108
        Assert.Null(ParticleBlock.FromFullUpdate(Sized(Full, FullPart with { Flags = ParticleFlags.DataBlend }, partSize: 18)));   // llpartdata.cpp:126
    }

    [Fact]
    public void A_block_cut_short_is_no_system()
    {
        // not an official case (its reader carries on with stale values); a cut-short block here is rejected, so a damaged update clears nothing wrongly kept
        var whole = Sized(Full, FullPart);
        Assert.Null(ParticleBlock.FromFullUpdate(whole.AsSpan(0, 90)));
        Assert.Null(ParticleBlock.FromFullUpdate(Legacy86(Full, FullPart).AsSpan(0, 80)));
    }

    [Fact]
    public void Every_system_field_and_flag_value_survives_a_round_trip_of_patterns_and_flags()
    {
        foreach (byte pattern in new byte[] { 0x01, 0x02, 0x04, 0x08, 0x10, 0x00, 0xFF })
            foreach (uint flags in new uint[] { 0, 1, 2, 3 })
            {
                var d = ParticleBlock.FromFullUpdate(Legacy86(Full with { Pattern = pattern, Flags = flags }, FullPart))!;
                Assert.Equal(pattern, d.Pattern);   // an unknown pattern is carried as sent; the emitter decides what it does
                Assert.Equal(flags, d.Flags);
            }
    }

    // ---------------- compressed updates ----------------

    internal static readonly Guid FullIdOfObject = Guid.Parse("4a8d2e61-7c05-4f93-b1e8-0a6d3f92c5b7");
    internal static readonly Guid OwnerOfObject = Guid.Parse("6f1c2a9e-3b57-4d08-9a64-1e0d7c5b8f23");

    /// <summary>
    /// A compressed update's data in the order the official reader takes it (llviewerobject.cpp:1770-1990 and llvovolume.cpp:480-523): the fixed part,
    /// then by flag the angular velocity, parent id, scratch pad or tree species, text, media URL, legacy particles, then the extra parameters,
    /// sound, name values, volume parameters, texture entry, texture animation and the new particle block.
    /// </summary>
    internal static byte[] Compressed(uint local, byte pcode, uint flags, byte[]? legacy = null, byte[]? extra = null, byte[]? newBlock = null,
        string? text = null, string? media = null, string? nameValues = null, byte[]? scratch = null, byte[]? te = null, byte[]? ta = null,
        uint parent = 0, Guid? full = null, Guid? owner = null)
    {
        var b = new List<byte>();
        Id(b, full ?? FullIdOfObject);
        U32(b, local); b.Add(pcode); b.Add(0); U32(b, 0xC0FFEE); b.Add(3); b.Add(0);
        for (int k = 0; k < 9; k++) U32(b, BitConverter.SingleToUInt32Bits(k + 1));   // scale, position, rotation
        U32(b, flags);
        Id(b, owner ?? OwnerOfObject);
        Assert.Equal(84, b.Count);
        if ((flags & 0x80) != 0) b.AddRange(new byte[12]);
        if ((flags & 0x20) != 0) U32(b, parent);
        if ((flags & 0x02) != 0) b.Add(7);
        else if ((flags & 0x01) != 0) { b.Add((byte)(scratch?.Length ?? 0)); b.AddRange(scratch ?? []); }
        if ((flags & 0x04) != 0) { b.AddRange(System.Text.Encoding.UTF8.GetBytes(text ?? "")); b.Add(0); b.AddRange(new byte[] { 1, 2, 3, 4 }); }
        if ((flags & 0x200) != 0) { b.AddRange(System.Text.Encoding.UTF8.GetBytes(media ?? "")); b.Add(0); }
        if ((flags & 0x08) != 0) b.AddRange(legacy ?? new byte[86]);
        b.AddRange(extra ?? [0]);
        if ((flags & 0x10) != 0) b.AddRange(new byte[25]);
        if ((flags & 0x100) != 0) { b.AddRange(System.Text.Encoding.UTF8.GetBytes(nameValues ?? "")); b.Add(0); }
        if (pcode == 9)
        {
            b.AddRange(new byte[23]);                                  // path and profile
            S32(b, te?.Length ?? 0); b.AddRange(te ?? []);            // texture entry
            if ((flags & 0x40) != 0) { S32(b, ta?.Length ?? 0); b.AddRange(ta ?? []); }   // texture animation
            if ((flags & 0x400) != 0) b.AddRange(newBlock ?? []);
        }
        return b.ToArray();
    }

    [Fact]
    public void The_legacy_block_of_a_compressed_update_decodes_without_a_crc_check_or_size_fields()
    {
        var d = Compressed(5, 9, 0x08, legacy: Legacy86(Full with { Crc = 0 }, FullPart));
        var sys = ParticleBlock.FromCompressedLegacy(d, 84);
        Assert.NotNull(sys);   // the official compressed path does not test the crc (llviewerobject.cpp:1888-1890 calls unpackLegacy straight)
        AssertFull(sys, crc: 0);
        Assert.Equal(ParticleFlags.BlendSourceAlpha, sys.Part.BlendSource);
    }

    [Fact]
    public void The_new_block_of_a_compressed_update_decodes_with_glow_and_blend()
    {
        var blk = Sized(Full, FullPart with { Flags = FullPart.Flags | ParticleFlags.DataGlow | ParticleFlags.DataBlend }, glow: [255, 0], blend: [7, 1]);
        var d = Compressed(5, 9, 0x400, newBlock: blk);
        var parts = ExtraParams.CompressedLayout(d, out var layout);
        Assert.True(parts);
        var sys = ParticleBlock.FromCompressedNew(d, layout.NewParticlesAt);
        Assert.NotNull(sys);
        AssertFull(sys);
        Assert.Equal(1f, sys.Part.StartGlow);
        Assert.Equal((byte)1, sys.Part.BlendDest);
    }

    [Fact]
    public void A_new_block_with_the_wrong_system_size_in_a_compressed_update_is_rejected()
    {
        Assert.Null(ParticleBlock.FromCompressedNew(Sized(Full, FullPart, sysSize: 70), 0));   // llpartdata.cpp:286-304
    }

    [Fact]
    public void A_compressed_update_with_the_legacy_flag_reports_that_system_and_the_owner()
    {
        var d = Compressed(5, 9, 0x08 | 0x20, legacy: Legacy86(Full, FullPart), parent: 4);
        Assert.True(ParticleBlock.ReadCompressed(d, out var r));
        Assert.Equal(5u, r.LocalId);
        Assert.Equal(FullIdOfObject, r.FullId);
        Assert.Equal(OwnerOfObject, r.OwnerId);
        Assert.NotNull(r.System);
        AssertFull(r.System);
    }

    [Fact]
    public void A_compressed_update_with_neither_flag_reports_no_system()
    {
        var d = Compressed(5, 9, 0x20, parent: 4);
        Assert.True(ParticleBlock.ReadCompressed(d, out var r));
        Assert.Null(r.System);   // llviewerobject.cpp:1892-1895: neither 0x08 nor 0x400 deletes the source
        Assert.Equal(5u, r.LocalId);
    }

    [Fact]
    public void A_compressed_update_with_the_new_flag_reports_that_system()
    {
        var blk = Sized(Full, FullPart);
        var d = Compressed(5, 9, 0x400 | 0x40, newBlock: blk, te: new byte[40], ta: new byte[16]);
        Assert.True(ParticleBlock.ReadCompressed(d, out var r));
        Assert.NotNull(r.System);
        AssertFull(r.System);
    }

    [Fact]
    public void With_both_flags_the_new_block_is_applied_after_the_legacy_one()
    {
        var legacy = Legacy86(Full with { Count = 3 }, FullPart);
        var blk = Sized(Full with { Count = 9 }, FullPart);
        var d = Compressed(5, 9, 0x08 | 0x400, legacy: legacy, newBlock: blk);
        Assert.True(ParticleBlock.ReadCompressed(d, out var r));
        Assert.Equal((byte)9, r.System!.BurstPartCount);   // llvovolume.cpp:520-523 unpacks again over the source the legacy block made
    }

    [Fact]
    public void An_invalid_new_block_after_a_legacy_one_removes_the_system()
    {
        var d = Compressed(5, 9, 0x08 | 0x400, legacy: Legacy86(Full, FullPart), newBlock: Sized(Full, FullPart, sysSize: 12));
        Assert.True(ParticleBlock.ReadCompressed(d, out var r));
        Assert.Null(r.System);   // unpackParticleSource: a failed unpack of an existing source sets it dead (llviewerobject.cpp:6467-6471)
    }

    [Fact]
    public void The_new_flag_is_only_read_on_a_prim_and_on_another_kind_it_leaves_the_source_as_it_was()
    {
        // 0x400 is read by LLVOVolume only (llvovolume.cpp:520); another object kind reads the legacy block, and with neither 0x08 nor 0x400
        // clear deletes the source (llviewerobject.cpp:1888-1895); with 0x400 set and no 0x08 it does nothing, so the update says nothing
        var d = Compressed(5, 47, 0x400);
        Assert.False(ParticleBlock.ReadCompressed(d, out _));
        var withLegacy = Compressed(5, 47, 0x400 | 0x08, legacy: Legacy86(Full, FullPart));
        Assert.True(ParticleBlock.ReadCompressed(withLegacy, out var r));
        AssertFull(r.System!);
    }

    [Fact]
    public void A_compressed_update_cut_short_in_its_particles_is_not_read()
    {
        var d = Compressed(5, 9, 0x08, legacy: Legacy86(Full, FullPart));
        Assert.False(ParticleBlock.ReadCompressed(d.AsSpan(0, 100), out _));
        Assert.False(ParticleBlock.ReadCompressed(d.AsSpan(0, 40), out _));
    }

    [Fact]
    public void A_compressed_update_with_a_new_block_cut_short_clears_the_system()
    {
        var blk = Sized(Full, FullPart);
        var d = Compressed(5, 9, 0x400, newBlock: blk);
        Assert.True(ParticleBlock.ReadCompressed(d.AsSpan(0, d.Length - 10), out var r));
        Assert.Null(r.System);
    }

    // ---------------- the compressed layout ----------------

    [Fact]
    public void The_layout_finds_the_legacy_block_after_the_text_and_the_media_url()
    {
        var d = Compressed(8, 9, 0x80 | 0x20 | 0x04 | 0x200 | 0x08, legacy: Legacy86(Full, FullPart), text: "smoke", media: "http://example.org/m", parent: 3);
        Assert.True(ExtraParams.CompressedLayout(d, out var p));
        int expected = 84 + 12 + 4 + ("smoke".Length + 1 + 4) + ("http://example.org/m".Length + 1);
        Assert.Equal(expected, p.LegacyParticlesAt);
        Assert.Equal(expected + 86, p.ExtraParamsAt);
        Assert.Equal(0x80u | 0x20 | 0x04 | 0x200 | 0x08, p.Flags);
        Assert.Equal(8u, p.LocalId);
        Assert.Equal(FullIdOfObject, p.FullId);
        Assert.Equal(OwnerOfObject, p.OwnerId);
        Assert.Equal((byte)9, p.PCode);
    }

    [Fact]
    public void The_layout_has_no_legacy_position_without_the_flag()
    {
        Assert.True(ExtraParams.CompressedLayout(Compressed(8, 9, 0x20, parent: 3), out var p));
        Assert.Equal(-1, p.LegacyParticlesAt);
        Assert.Equal(84 + 4, p.ExtraParamsAt);
    }

    [Fact]
    public void The_layout_finds_the_new_block_after_the_extra_parameters_sound_names_volume_texture_entry_and_animation()
    {
        var extra = new byte[] { 1, 0x30, 0, 17, 0, 0, 0 }.Concat(new byte[17]).ToArray();   // one parameter: type 0x30, 17 bytes
        var te = new byte[37];
        var ta = new byte[16];
        var blk = Sized(Full, FullPart);
        var d = Compressed(8, 9, 0x400 | 0x40 | 0x10 | 0x100 | 0x08, legacy: Legacy86(Full, FullPart), extra: extra, nameValues: "Name STRING RW SV Value", te: te, ta: ta, newBlock: blk);
        Assert.True(ExtraParams.CompressedLayout(d, out var p));
        Assert.Equal(84, p.LegacyParticlesAt);
        Assert.Equal(84 + 86, p.ExtraParamsAt);
        int expected = 84 + 86 + extra.Length + 25 + ("Name STRING RW SV Value".Length + 1) + 23 + (4 + te.Length) + (4 + ta.Length);
        Assert.Equal(expected, p.NewParticlesAt);
        Assert.Equal(d.Length - blk.Length, p.NewParticlesAt);
    }

    [Fact]
    public void The_layout_skips_the_texture_animation_only_with_its_flag()
    {
        var blk = Sized(Full, FullPart);
        var withTa = Compressed(8, 9, 0x400 | 0x40, te: new byte[8], ta: new byte[16], newBlock: blk);
        var withoutTa = Compressed(8, 9, 0x400, te: new byte[8], newBlock: blk);
        Assert.True(ExtraParams.CompressedLayout(withTa, out var a));
        Assert.True(ExtraParams.CompressedLayout(withoutTa, out var b));
        Assert.Equal(withTa.Length - blk.Length, a.NewParticlesAt);
        Assert.Equal(withoutTa.Length - blk.Length, b.NewParticlesAt);
        Assert.Equal(a.NewParticlesAt - 20, b.NewParticlesAt);
    }

    [Fact]
    public void The_new_block_position_is_unknown_when_the_data_is_too_short_to_walk_to_it()
    {
        var d = Compressed(8, 9, 0x400, te: new byte[40], newBlock: Sized(Full, FullPart));
        Assert.True(ExtraParams.CompressedLayout(d.AsSpan(0, 100), out var p));   // the extra parameters are reached, the rest is cut
        Assert.Equal(-1, p.NewParticlesAt);
    }

    [Fact]
    public void The_layout_without_particles_still_agrees_with_the_older_overload()
    {
        foreach (uint flags in new uint[] { 0, 0x20, 0x80 | 0x20 | 0x04 | 0x200 | 0x08, 0x02 | 0x04 })
        {
            var d = Compressed(4242, 9, flags, legacy: Legacy86(Full, FullPart), extra: [0, 9]);
            Assert.True(ExtraParams.CompressedLayout(d, out uint local, out byte pcode, out int at));
            Assert.True(ExtraParams.CompressedLayout(d, out var p));
            Assert.Equal((local, pcode, at), (p.LocalId, p.PCode, p.ExtraParamsAt));
        }
    }

    // ---------------- captured updates ----------------

    [Fact]
    public void Seven_captured_compressed_updates_decode_to_the_independently_worked_values()
    {
        Assert.Equal(7, ParticleFixtures.CompressedLegacy.Length);
        foreach (var c in ParticleFixtures.CompressedLegacy)
        {
            var d = Convert.FromHexString(c.Hex);
            Assert.True(ExtraParams.CompressedLayout(d, out var p), $"local {c.LocalId}");
            Assert.Equal(c.LocalId, p.LocalId);
            Assert.Equal(c.SpecialFlags, p.Flags);
            Assert.Equal(c.ParticlesAt, p.LegacyParticlesAt);
            Assert.Equal(c.ParticlesAt + 86, p.ExtraParamsAt);
            Assert.Equal(d.Length, p.NewParticlesAt);   // the walk through the volume, texture entry and animation ends exactly at the end of the data
            Assert.Equal(Guid.Parse(ParticleFixtures.Owner), p.OwnerId);

            Assert.True(ParticleBlock.ReadCompressed(d, out var r));
            var s = r.System;
            Assert.NotNull(s);
            var e = c.Expect;
            Assert.Equal(e.Crc, s.Crc);
            Assert.Equal(e.Flags, s.Flags);
            Assert.Equal(e.Pattern, s.Pattern);
            Assert.Equal(e.MaxAge, s.MaxAge);
            Assert.Equal(e.StartAge, s.StartAge);
            Assert.Equal(e.InnerAngle, s.InnerAngle);
            Assert.Equal(e.OuterAngle, s.OuterAngle);
            Assert.Equal(e.BurstRate, s.BurstRate);
            Assert.Equal(e.BurstRadius, s.BurstRadius);
            Assert.Equal(e.BurstSpeedMin, s.BurstSpeedMin);
            Assert.Equal(e.BurstSpeedMax, s.BurstSpeedMax);
            Assert.Equal(e.BurstPartCount, s.BurstPartCount);
            Assert.Equal(new Vector3(e.AngularVelocity[0], e.AngularVelocity[1], e.AngularVelocity[2]), s.AngularVelocity);
            Assert.Equal(new Vector3(e.PartAccel[0], e.PartAccel[1], e.PartAccel[2]), s.PartAccel);
            Assert.Equal(Guid.Parse(e.Image), s.PartImageId);
            Assert.Equal(Guid.Parse(e.Target), s.TargetId);
            Assert.Equal(e.PartFlags, s.Part.Flags);
            Assert.Equal(e.PartMaxAge, s.Part.MaxAge);
            Assert.Equal(new Vector4(e.StartColor[0], e.StartColor[1], e.StartColor[2], e.StartColor[3]), s.Part.StartColor);
            Assert.Equal(new Vector4(e.EndColor[0], e.EndColor[1], e.EndColor[2], e.EndColor[3]), s.Part.EndColor);
            Assert.Equal(new Vector2(e.StartScale[0], e.StartScale[1]), s.Part.StartScale);
            Assert.Equal(new Vector2(e.EndScale[0], e.EndScale[1]), s.Part.EndScale);
            Assert.Equal(0f, s.Part.StartGlow);   // a legacy block: no glow, the default blend pair
            Assert.Equal((ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha), (s.Part.BlendSource, s.Part.BlendDest));
        }
    }

    [Fact]
    public void The_captured_updates_cover_the_layouts_the_decoder_must_walk()
    {
        var flags = ParticleFixtures.CompressedLegacy.Select(c => c.SpecialFlags).ToHashSet();
        Assert.Contains(0x28u, flags);   // particles and a parent
        Assert.Contains(0x68u, flags);   // plus a texture animation
        Assert.Contains(0xA8u, flags);   // plus an angular velocity
        Assert.Contains(ParticleFixtures.CompressedLegacy, c => c.ExtraParamsEnd - (c.ParticlesAt + 86) > 1);   // an update with an extra parameter
    }
}
