// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Net;
using LibreMetaverse;
using LibreMetaverse.Packets;
using Viewer.Core.Diagnostics;
using Viewer.Core.Net;
using Viewer.Core.Protocol;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The capture tool's texture entry reader: the bytes of a full object update come out unchanged as hex, and the fields come
/// out as the update stored them (rotation and offsets as the signed 16-bit values, no library normalisation).
/// The packets here are built by a writer written for these tests from the wire layout, not by the code under test.
/// </summary>
public class TextureEntryDumpTests
{
    private static readonly Guid TexA = Guid.Parse("89556747-24cb-43ed-920b-47caed15465f");
    private static readonly Guid TexB = Guid.Parse("5748decc-f629-461c-9a36-a35a221fe21f");
    private static readonly Guid Mat = Guid.Parse("0b2f6a44-8e1c-4b7d-a3f2-6d1e9c0a5b02");

    // ---- a test-side writer of the wire layout: per field a default, then (face bits, value) pairs, then a zero bit field ----

    private static byte[] Bits(uint bits)
    {
        var groups = new List<byte>();
        do { groups.Insert(0, (byte)(bits & 0x7F)); bits >>= 7; } while (bits != 0);
        for (int i = 0; i < groups.Count - 1; i++) groups[i] |= 0x80;
        return groups.ToArray();
    }

    private static byte[] Section(byte[] def, params (uint Faces, byte[] Value)[] pairs)
    {
        var o = new List<byte>(def);
        foreach (var (f, v) in pairs) { o.AddRange(Bits(f)); o.AddRange(v); }
        o.Add(0);
        return o.ToArray();
    }

    private static byte[] Short(short v) { var b = new byte[2]; BinaryPrimitives.WriteInt16LittleEndian(b, v); return b; }
    private static byte[] Float(float v) { var b = new byte[4]; BinaryPrimitives.WriteSingleLittleEndian(b, v); return b; }
    private static byte[] Uuid(Guid g) => new UUID(g).GetBytes();
    private static byte[] Col(byte r, byte g, byte b, byte a) => [(byte)~r, (byte)~g, (byte)~b, (byte)~a];

    /// <summary>A six-face box entry: default texture TexA, face 1 TexB; face 1 has rotation short 24576, face 0 glow 128.</summary>
    private static byte[] BoxEntry(byte glow0 = 128, bool withMaterial = true)
    {
        var o = new List<byte>();
        o.AddRange(Section(Uuid(TexA), (0b000010, Uuid(TexB))));
        o.AddRange(Section(Col(255, 255, 255, 255), (0b000010, Col(10, 20, 30, 255))));
        o.AddRange(Section(Float(1f), (0b000010, Float(0.25f))));
        o.AddRange(Section(Float(1f), (0b000010, Float(4f))));
        o.AddRange(Section(Short(0), (0b000010, Short(-12000))));
        o.AddRange(Section(Short(0), (0b000010, Short(8191))));
        o.AddRange(Section(Short(0), (0b000010, Short(24576))));
        o.AddRange(Section([0], (0b000100, [0x20 | 0x40 | 3])));   // face 2: bump 3, fullbright, shiny 1
        o.AddRange(Section([0], (0b001000, [0x01 | 0x04])));       // face 3: media on, tex-gen 2
        o.AddRange(Section([0], (0b000001, [glow0])));
        if (withMaterial) o.AddRange(Section(Uuid(Guid.Empty), (0b100000, Uuid(Mat))));
        return o.ToArray();
    }

    [Fact]
    public void The_hex_is_the_bytes_unchanged()
    {
        var b = BoxEntry();
        var hex = TextureEntryDump.Hex(b);
        Assert.Equal(b.Length * 2, hex.Length);
        Assert.Equal(b, TextureEntryDump.FromHex(hex));
        Assert.Equal(hex.ToLowerInvariant(), hex);
    }

    [Fact]
    public void A_face_with_rotation_short_24576_reads_back_as_24576_and_270_degrees()
    {
        var e = TextureEntryDump.Decode(BoxEntry());
        Assert.Null(e.Problem);
        Assert.Equal((short)24576, e.Face(1).RotationShort);   // not -8192: the entry is not normalised
        Assert.Equal(270.0, e.Face(1).RotationDegrees, 6);
        Assert.Equal((short)0, e.Face(0).RotationShort);
        Assert.Equal((short)0, e.Default.RotationShort);
    }

    [Fact]
    public void Every_field_of_every_face_reads_as_written()
    {
        var e = TextureEntryDump.Decode(BoxEntry());
        Assert.Null(e.Problem);
        Assert.True(e.HasMaterialSection);
        Assert.Equal(TexA, e.Default.TextureId);
        Assert.Equal(TexA, e.Face(0).TextureId);
        Assert.Equal(TexB, e.Face(1).TextureId);
        Assert.Equal((10, 20, 30, 255), (e.Face(1).R, e.Face(1).G, e.Face(1).B, e.Face(1).A));
        Assert.Equal((255, 255, 255, 255), (e.Face(0).R, e.Face(0).G, e.Face(0).B, e.Face(0).A));
        Assert.Equal((0.25f, 4f), (e.Face(1).RepeatU, e.Face(1).RepeatV));
        Assert.Equal((1f, 1f), (e.Face(0).RepeatU, e.Face(0).RepeatV));
        Assert.Equal(((short)-12000, (short)8191), (e.Face(1).OffsetUShort, e.Face(1).OffsetVShort));
        Assert.Equal(8191 / 32767.0, e.Face(1).OffsetV, 9);
        Assert.Equal((3, 1, 1), (e.Face(2).Bump, e.Face(2).Shiny, e.Face(2).Fullbright));
        Assert.Equal((1, 2), (e.Face(3).MediaFlags, e.Face(3).TexGen));
        Assert.Equal((byte)128, e.Face(0).Glow);
        Assert.Equal((byte)0, e.Face(1).Glow);
        Assert.Equal(Mat, e.Face(5).MaterialId);
        Assert.Equal(Guid.Empty, e.Face(4).MaterialId);
        Assert.Equal(6, e.NamedFaceCount);
    }

    [Fact]
    public void An_entry_without_the_material_section_decodes_and_says_so()
    {
        var e = TextureEntryDump.Decode(BoxEntry(withMaterial: false));
        Assert.Null(e.Problem);
        Assert.False(e.HasMaterialSection);
        Assert.Equal(Guid.Empty, e.Face(5).MaterialId);
        Assert.Equal((short)24576, e.Face(1).RotationShort);
    }

    [Fact]
    public void A_two_byte_face_bit_field_names_faces_above_six()
    {
        // face 9 only: bits 1<<9 = 0x200 -> groups 0x04, 0x00 -> bytes 0x84 0x00? 0x200 >> 7 = 4, low 7 bits 0.
        Assert.Equal([0x84, 0x00], Bits(0x200));
        var o = new List<byte>();
        o.AddRange(Section(Uuid(TexA), (0x200, Uuid(TexB))));
        o.AddRange(Section(Col(255, 255, 255, 255)));
        o.AddRange(Section(Float(1f)));
        o.AddRange(Section(Float(1f)));
        o.AddRange(Section(Short(0)));
        o.AddRange(Section(Short(0)));
        o.AddRange(Section(Short(0)));
        o.AddRange(Section([0]));
        o.AddRange(Section([0]));
        o.AddRange(Section([0]));
        var e = TextureEntryDump.Decode(o.ToArray());
        Assert.Null(e.Problem);
        Assert.Equal(TexB, e.Face(9).TextureId);
        Assert.Equal(TexA, e.Face(8).TextureId);
        Assert.Equal(10, e.NamedFaceCount);
    }

    [Fact]
    public void A_cut_short_entry_reports_a_problem_and_does_not_throw()
    {
        var b = BoxEntry();
        var e = TextureEntryDump.Decode(b.AsSpan(0, 30));
        Assert.NotNull(e.Problem);
        Assert.Contains("TE-PROBLEM", TextureEntryDump.Format(b.AsSpan(0, 30)));
    }

    [Fact]
    public void The_text_form_has_the_hex_then_the_default_then_each_face()
    {
        var b = BoxEntry();
        var lines = TextureEntryDump.Format(b, faceCount: 6).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("TE-HEX " + TextureEntryDump.Hex(b), lines[0]);
        Assert.Equal($"TE-BYTES {b.Length}", lines[1]);
        Assert.StartsWith("TE-DEFAULT ", lines[2]);
        Assert.Equal(6, lines.Count(l => l.StartsWith("TE-FACE ")));
        Assert.Contains("rotationShort=24576", lines.Single(l => l.StartsWith("TE-FACE 1 own ")));
        Assert.Contains("glowByte=128", lines.Single(l => l.StartsWith("TE-FACE 0 own ")));
        Assert.Contains("TE-FACE 4 default ", lines.Single(l => l.StartsWith("TE-FACE 4 ")));
    }

    // ---------------- through the adapter: the update packet's own bytes ----------------

    private static (LmvTransport T, Simulator Sim, List<RawTextureEntry> Seen) Adapter()
    {
        var t = new LmvTransport(new OutboundPolicy(new OutboundOptions()), new CoreLog(new ListSink(), "test"));
        var sim = new Simulator(t.Client, new IPEndPoint(IPAddress.Parse("192.0.2.10"), 9000), 256000UL << 32 | 256000UL, 256, 256);
        var seen = new List<RawTextureEntry>();
        t.RawTextureEntrySeen += e => { lock (seen) seen.Add(e); };
        return (t, sim, seen);
    }

    private static PacketReceivedEventArgs Update(Simulator sim, params (uint Local, Guid Full, byte[]? Te)[] blocks) =>
        new(new ObjectUpdatePacket
        {
            ObjectData = blocks.Select(b => new ObjectUpdatePacket.ObjectDataBlock { ID = b.Local, FullID = new UUID(b.Full), PCode = (byte)PCode.Prim, TextureEntry = b.Te ?? [] }).ToArray(),
        }, sim);

    [Fact]
    public void A_full_update_hands_over_its_texture_entry_bytes_untouched()
    {
        var (t, sim, seen) = Adapter();
        using (t)
        {
            var id = Guid.Parse("c0ffee00-1111-4222-8333-444455556666");
            var bytes = BoxEntry();
            t.OnObjectUpdatePacket(null, Update(sim, (77, id, bytes)));
            var r = Assert.Single(seen);
            Assert.Equal(id, r.FullId);
            Assert.Equal(77u, r.LocalId);
            Assert.Equal(bytes, r.Bytes);
            Assert.Equal((short)24576, TextureEntryDump.Decode(r.Bytes).Face(1).RotationShort);
        }
    }

    [Fact]
    public void An_update_with_no_texture_entry_raises_nothing_and_each_block_is_reported_once()
    {
        var (t, sim, seen) = Adapter();
        using (t)
        {
            var a = Guid.NewGuid();
            var b = Guid.NewGuid();
            t.OnObjectUpdatePacket(null, Update(sim, (1, a, null), (2, b, BoxEntry(glow0: 0))));
            var r = Assert.Single(seen);
            Assert.Equal(b, r.FullId);
            t.OnObjectUpdatePacket(null, Update(sim, (2, b, BoxEntry(glow0: 255))));
            Assert.Equal(2, seen.Count);
            Assert.Equal((byte)255, TextureEntryDump.Decode(seen[1].Bytes).Face(0).Glow);
        }
    }
}
