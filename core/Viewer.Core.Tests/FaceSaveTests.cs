// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using LibreMetaverse;
using Viewer.Core.Building;
using Viewer.Core.Protocol;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A Texture tab save sends the faces as the region holds them and changes only what was edited: nothing is sent when the
/// prim's own texture data is not known, a field that was not edited keeps its stored bytes (rotation included), and a rotation that
/// was edited is packed as the official viewer packs it (llprimitive.cpp packTEMessage: fmod, not a remainder). No grid; the class
/// runs in parallel.</summary>
public class FaceSaveTests
{
    private static readonly Guid Wood = Guid.Parse("8955f4e3-71f0-4b39-9c1e-3f2a6b1d0c11");
    private const float RotationUnit = 6.2831853f / 32768.0f;

    private static float OffsetFloat(short s) => Helpers.TEOffsetFloat([(byte)(s & 0xFF), (byte)((s >> 8) & 0xFF)], 0);

    private static Primitive.TextureEntry Stored(Action<Primitive.TextureEntryFace> face, int index = 1)
    {
        var te = new Primitive.TextureEntry(new UUID(Wood));
        face(te.CreateFace((uint)index));
        var bytes = te.GetBytes();
        return new Primitive.TextureEntry(bytes, 0, bytes.Length);
    }

    /// <summary>The face as the panel would show it: the decoded floats, the way the world holds them.</summary>
    private static FaceSettings Shown(Primitive.TextureEntry te, int face)
    {
        var f = te.GetFace((uint)face);
        return new FaceSettings(f.TextureID.Guid, new Rgba(f.RGBA.R, f.RGBA.G, f.RGBA.B, f.RGBA.A), f.RepeatU, f.RepeatV, f.OffsetU, f.OffsetV,
            f.Rotation, f.TexMapType == MappingType.Planar ? TexGen.Planar : TexGen.Default, f.Fullbright, f.Glow);
    }

    private static byte[] Sent(Primitive.TextureEntry current, int face, FaceSettings settings) =>
        LmvEdit.Image(UUID.Random(), UUID.Random(), 5, current, [new FaceEdit(face, settings)])!.ObjectData[0].TextureEntry;

    private static short RotationShort(byte[] entry, int face)
    {
        var te = new Primitive.TextureEntry(entry, 0, entry.Length);
        return unchecked((short)(int)Math.Round(te.GetFace((uint)face).Rotation / RotationUnit));
    }

    private static Primitive.TextureEntry WithRotationShort(short s, int face = 1)
    {
        var te = new Primitive.TextureEntry(new UUID(Wood));
        te.CreateFace((uint)face).Glow = 0.2f;
        var bytes = TextureEntryBytes.WithRotations(te.GetBytes(), new Dictionary<int, short> { [face] = s });
        return new Primitive.TextureEntry(bytes, 0, bytes.Length);
    }

    // ---- the prim's own face data is missing ----

    [Fact]
    public void A_save_for_a_prim_with_no_texture_data_builds_no_message()
    {
        var settings = new FaceSettings(Wood, Rgba.White, 1, 1, 0, 0, 0, TexGen.Default, false, 0.4f);
        Assert.Null(LmvEdit.Image(UUID.Random(), UUID.Random(), 5, null, [new FaceEdit(0, settings)]));
    }

    // ---- only what changed is written ----

    [Fact]
    public void An_edit_of_glow_leaves_every_other_field_and_face_as_stored()
    {
        var te = new Primitive.TextureEntry(new UUID(Wood));
        var a = te.CreateFace(1); a.RepeatU = 0.025f; a.OffsetU = 0.1f; a.OffsetV = 0.6f; a.RepeatV = 3.3f;
        var b = te.CreateFace(2); b.RepeatU = 7.77f; b.OffsetU = -0.333f; b.Glow = 0.5f;
        var bytes = te.GetBytes();
        var current = new Primitive.TextureEntry(bytes, 0, bytes.Length);
        var edit = Shown(current, 1) with { Glow = 0.3f };
        var sent = Sent(current, 1, edit);
        var want = new Primitive.TextureEntry(bytes, 0, bytes.Length);
        want.CreateFace(1).Glow = 0.3f;
        Assert.Equal(want.GetBytes(), sent);
    }

    [Fact]
    public void An_edit_of_one_field_with_a_stored_rotation_above_a_half_turn_keeps_the_stored_short()
    {
        var current = WithRotationShort(24576);
        Assert.Equal(24576, TextureEntryBytes.StoredRotationShort(current.GetFace(1).Rotation));   // held as the region sent it (the library's own GetBytes would write -8192)
        var sent = Sent(current, 1, Shown(current, 1) with { OffsetU = 0.25f });
        Assert.Equal(24576, RotationShort(sent, 1));
    }

    [Fact]
    public void An_edited_rotation_is_packed_as_the_official_viewer_packs_it()
    {
        var current = Stored(f => f.Glow = 0.1f);
        float deg270 = 270f * MathF.PI / 180f;
        Assert.Equal(24576, RotationShort(Sent(current, 1, Shown(current, 1) with { Rotation = deg270 }), 1));   // fmod keeps 270 degrees
        Assert.Equal(-8192, RotationShort(Sent(current, 1, Shown(current, 1) with { Rotation = -90f * MathF.PI / 180f }), 1));   // and a negative stays negative
        Assert.Equal(8192, RotationShort(Sent(current, 1, Shown(current, 1) with { Rotation = 450f * MathF.PI / 180f }), 1));   // 450 degrees is 90
    }

    // ---- round trips ----

    [Fact]
    public void A_face_with_small_repeats_and_offsets_changes_only_its_glow_byte_when_only_glow_is_edited()
    {
        var current = Stored(f => { f.RepeatU = 0.025f; f.OffsetU = 0.1f; f.OffsetV = 0.6f; f.Rotation = 0f; });
        var before = current.GetBytes();
        var sent = Sent(current, 1, Shown(current, 1) with { Glow = 0.5f });
        var after = new Primitive.TextureEntry(sent, 0, sent.Length).GetFace(1);
        var was = new Primitive.TextureEntry(before, 0, before.Length).GetFace(1);
        Assert.Equal(BitConverter.SingleToInt32Bits(was.RepeatU), BitConverter.SingleToInt32Bits(after.RepeatU));
        Assert.Equal(was.OffsetU, after.OffsetU);
        Assert.Equal(was.OffsetV, after.OffsetV);
        Assert.Equal(was.Rotation, after.Rotation);
        Assert.Equal(was.RepeatV, after.RepeatV);
        var want = new Primitive.TextureEntry(before, 0, before.Length);
        want.CreateFace(1).Glow = 0.5f;
        Assert.Equal(want.GetBytes(), sent);
    }

    [Fact]
    public void Every_stored_offset_and_rotation_short_goes_through_decode_display_and_encode_unchanged()
    {
        // one glow edit on a face holding each short in turn: the offsets and rotation shorts come back as stored
        var bad = new List<string>();
        for (int s = -32767; s <= 32767; s += 1)
        {
            var te = new Primitive.TextureEntry(new UUID(Wood));
            var f = te.CreateFace(1);
            f.OffsetU = OffsetFloat((short)s);
            f.OffsetV = OffsetFloat((short)-s);
            var bytes = TextureEntryBytes.WithRotations(te.GetBytes(), new Dictionary<int, short> { [1] = (short)s });
            var current = new Primitive.TextureEntry(bytes, 0, bytes.Length);
            var sent = Sent(current, 1, Shown(current, 1) with { Glow = 0.5f });
            var back = new Primitive.TextureEntry(sent, 0, sent.Length).GetFace(1);
            if (Helpers.TEOffsetShort(back.OffsetU) != s || Helpers.TEOffsetShort(back.OffsetV) != -s || RotationShort(sent, 1) != s)
            {
                bad.Add($"{s}(offU {Helpers.TEOffsetShort(back.OffsetU)}, offV {Helpers.TEOffsetShort(back.OffsetV)}, rot {RotationShort(sent, 1)}, in-rot {RotationShort(bytes, 1)})");
                if (bad.Count > 5) break;
            }
        }
        Assert.True(bad.Count == 0, "changed shorts: " + string.Join(",", bad));
    }

    [Fact]
    public void Rotation_24576_survives_an_edit_to_another_field()
    {
        var current = WithRotationShort(24576);
        var sent = Sent(current, 1, Shown(current, 1) with { Fullbright = true, RepeatU = 2.5f });
        Assert.Equal(24576, RotationShort(sent, 1));
    }

    // ---- the rotation section writer itself ----

    [Fact]
    public void The_rotation_writer_changes_the_named_faces_and_nothing_else()
    {
        var te = new Primitive.TextureEntry(new UUID(Wood));
        te.CreateFace(0).Rotation = 1.0f;
        te.CreateFace(3).Rotation = 1.0f;
        te.CreateFace(5).Glow = 0.5f;
        var bytes = te.GetBytes();
        var patched = TextureEntryBytes.WithRotations(bytes, new Dictionary<int, short> { [3] = 24576, [5] = -12000 });
        var back = new Primitive.TextureEntry(patched, 0, patched.Length);
        Assert.Equal(24576, RotationShort(patched, 3));
        Assert.Equal(-12000, RotationShort(patched, 5));
        Assert.Equal(RotationShort(bytes, 0), RotationShort(patched, 0));
        Assert.Equal(0.5f, back.GetFace(5).Glow, 2);
    }

    // ---- what the panel shows ----

    [Fact]
    public void The_panel_shows_offsets_to_4_decimals_repeats_to_5_and_rotation_to_2_and_snaps_nothing_coarser()
    {
        Assert.Equal(4, TexturePanelSpecs.OffsetDecimals);
        Assert.Equal(5, TexturePanelSpecs.RepeatDecimals);
        Assert.Equal(2, TexturePanelSpecs.RotationDecimals);
        Assert.Equal(0.0001, TexturePanelSpecs.StepFor(TexturePanelSpecs.OffsetDecimals), 12);
        Assert.Equal(0.00001, TexturePanelSpecs.StepFor(TexturePanelSpecs.RepeatDecimals), 12);
        Assert.Equal(0.01, TexturePanelSpecs.StepFor(TexturePanelSpecs.RotationDecimals), 12);
        // the arrows may stay coarse
        Assert.True(TexturePanelSpecs.OffsetArrowStep >= 0.001 && TexturePanelSpecs.RepeatArrowStep >= 0.01 && TexturePanelSpecs.RotationArrowStep >= 0.1);
    }

    [Fact]
    public void The_texture_tab_takes_its_steps_from_the_specs_and_never_snaps_a_shown_value_to_a_coarse_step()
    {
        string root = FindRoot();
        string tab = File.ReadAllText(Path.Combine(root, "host", "Viewer.Godot", "EditTextureTab.cs"));
        foreach (string name in new[] { "scale_u", "scale_v", "texture_rotation", "offset_u", "offset_v" })
        {
            var line = tab.Split('\n').Single(l => l.Contains("\"" + name + "\"") && l.Contains("Spin(textures"));
            Assert.Contains("TexturePanelSpecs", line);
        }
        Assert.Contains("CustomArrowStep", tab);
    }

    private static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Viewer.sln")))
            d = d.Parent;
        return d?.FullName ?? throw new InvalidOperationException("no repository root");
    }
}
