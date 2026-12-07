// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using Viewer.Core.Avatars;
using Viewer.Core.Protocol;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The morph masks of an avatar's bakes: the official viewer scales the seven masked morphs (Displace_Hair_Facial on the head bake, two upper-body and four
/// lower-body clothing morphs) per vertex by the fifth component of the matching bake, and applies none of them until that mask has loaded
/// (llpolymorph.cpp:546, :584-593 and :785-828, llvoavatar.cpp:10348 and :11323-11384, llavatarappearance.cpp:989-998 and :2177, and the avatar definition file's morph_masks block). Here: the fifth component is decoded, a masked
/// morph is weighted by it as the official rule does, and a morph whose mask is missing is off. The numbers of the head case are the ones of a real head bake:
/// the mask is 1 of 255 everywhere and the morph's weight 0.745, so it moves 0.003 of what it would unmasked. Synthetic content throughout. Pure, parallel.
/// </summary>
public class FaceMaskTests
{
    private const string SkeletonXml = """
        <linden_skeleton version="2.0">
          <bone name="mPelvis" pos="0 0 1" rot="0 0 0" scale="1 1 1" support="base">
            <bone name="mTorso" pos="0 0 0.1" rot="0 0 0" scale="1 1 1" support="base">
              <bone name="mHead" pos="0 0 0.3" rot="0 0 0" scale="1 1 1" support="base"/>
            </bone>
            <bone name="mHipRight" pos="0 -0.1 0" rot="0 0 0" scale="1 1 1" support="base"/>
          </bone>
        </linden_skeleton>
        """;

    private const string DefinitionXml = """
        <linden_avatar>
          <mesh type="headMesh" lod="0" file_name="h.llm" min_pixel_width="320">
            <param id="400" group="1" name="Displace_Hair_Facial" value_min="0" value_max="2"><param_morph/></param>
            <param id="401" group="1" name="Lift" value_min="0" value_max="1"><param_morph/></param>
            <param id="402" group="1" name="Inverted" value_min="0" value_max="1"><param_morph/></param>
          </mesh>
          <mesh type="upperBodyMesh" lod="0" file_name="u.llm" min_pixel_width="320">
            <param id="410" group="1" name="Displace_Loose_Upperbody" value_min="0" value_max="1"><param_morph/></param>
            <param id="411" group="1" name="Shirtsleeve_flair" value_min="0" value_max="1"><param_morph/></param>
          </mesh>
          <mesh type="lowerBodyMesh" lod="0" file_name="l.llm" min_pixel_width="320">
            <param id="420" group="1" name="Displace_Loose_Lowerbody" value_min="0" value_max="1"><param_morph/></param>
            <param id="421" group="1" name="Leg_Pantflair" value_min="0" value_max="1"><param_morph/></param>
            <param id="422" group="1" name="Low_Crotch" value_min="0" value_max="1"><param_morph/></param>
            <param id="423" group="1" name="Leg_Longcuffs" value_min="0" value_max="1"><param_morph/></param>
          </mesh>
          <param id="80" group="0" name="male" value_min="0" value_max="1"/>
          <morph_masks>
            <mask morph_name="Displace_Hair_Facial" body_region="head" layer="facialhair" />
            <mask morph_name="Inverted" body_region="head" layer="facialhair" invert="true" />
            <mask morph_name="Displace_Loose_Upperbody" body_region="upper_body" layer="upper_clothes" />
            <mask morph_name="Shirtsleeve_flair" body_region="upper_body" layer="upper_clothes" />
            <mask morph_name="Displace_Loose_Lowerbody" body_region="lower_body" layer="lower_pants" />
            <mask morph_name="Leg_Pantflair" body_region="lower_body" layer="lower_pants" />
            <mask morph_name="Low_Crotch" body_region="lower_body" layer="lower_pants" />
            <mask morph_name="Leg_Longcuffs" body_region="lower_body" layer="lower_pants" />
          </morph_masks>
        </linden_avatar>
        """;

    // three vertices with the helper's uvs: (0, 0), (0.5, 0.25), (1, 0.5)
    private static readonly Vector3[] Base = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)];
    private static readonly Vector3[] Offsets = [new(0, 0, 1), new(0, 0, 2), new(0, 0, 3)];

    private static LlmMesh Mesh(params string[] morphs) => LlmMesh.Parse(AvatarTests.Llm(Base, [0, 1, 2], null, [], detail: false,
        [.. morphs.Select(m => (m, new[] { 0, 1, 2 }, Offsets, new Vector3[3], new Vector2[3]))]));

    private static (AvatarBody Body, ShapeDefinition Def, AvatarRig Rig) Setup()
    {
        var lad = Encoding.UTF8.GetBytes(DefinitionXml);
        var skeleton = CharacterSkeleton.Parse(Encoding.UTF8.GetBytes(SkeletonXml), lad);
        var body = AvatarBody.Build(skeleton,
        [
            ("headMesh", "head", "mHead", Mesh("Displace_Hair_Facial", "Lift", "Inverted")),
            ("upperBodyMesh", "upper", "mTorso", Mesh("Displace_Loose_Upperbody", "Shirtsleeve_flair")),
            ("lowerBodyMesh", "lower", "mPelvis", Mesh("Displace_Loose_Lowerbody", "Leg_Pantflair", "Low_Crotch", "Leg_Longcuffs")),
        ]);
        return (body, ShapeDefinition.Parse(lad), new AvatarRig(skeleton));
    }

    private static AvatarShape Shape(AvatarRig rig, ShapeDefinition def, params (int Id, byte Value)[] values) =>
        AvatarShape.From(rig, def, new VisualParamSet(values.Select(v => v.Value), [.. values.Select(v => v.Id)]));

    /// <summary>A mask of one value everywhere.</summary>
    private static MorphMask Flat(byte value, int size = 8) => new(Enumerable.Repeat(value, size * size).ToArray(), size, size);

    /// <summary>How far a morph moved a vertex up: the morphed part's position against the body part's own (the body's parts are moved to their joints, so the mesh's raw positions are not the reference).</summary>
    private static float Dz(MorphedPart part, AvatarBody body, int partIndex, int vertex) => part.Positions[vertex].Z - body.Parts[partIndex].Positions[vertex].Z;

    /// <summary>The part as the computation gave it, or the body's own when it moved nothing (the result is null then).</summary>
    private static MorphedPart Part(MorphedPart[]? all, AvatarBody body, int i) => all?[i] ?? new MorphedPart(body.Parts[i].Positions, body.Parts[i].Normals, body.Parts[i].Mesh.Uvs);

    // ---- (a) the fifth component of a five-component bake ----

    private static byte[] Planes5(int size, Func<int, int, byte> mask, int count = 5)
    {
        var planes = new List<byte[]>();
        for (int c = 0; c < count; c++)
        {
            var p = new byte[size * size];
            for (int y = 0; y < size; y++)
                for (int x = 0; x < size; x++) p[y * size + x] = c == 4 ? mask(x, y) : (byte)(60 + 30 * c + (x + y) % 7);
            planes.Add(p);
        }
        return LmvTexture.EncodePlanes(size, size, planes);
    }

    [Fact]
    public void A_five_component_bake_decodes_its_fifth_component_as_the_morph_mask()
    {
        var cs = Planes5(256, (x, y) => 1);
        var r = LmvTexture.Decode(cs);
        Assert.True(r.Ok, r.Refusal);
        var mask = r.Texture!.Mask;
        Assert.NotNull(mask);
        Assert.Equal(256 * 256, mask!.Length);
        // the lossy test encoder returns a flat plane of 1 as a flat plane of 1 or 2; what matters is that it is the fifth plane, flat and near 1
        Assert.True(mask.All(v => v is 1 or 2), "a mask of 1 decodes to 1 or 2");
        Assert.Single(mask.Distinct());
    }

    [Fact]
    public void The_decoded_mask_follows_the_fifth_plane_and_not_the_colour_planes()
    {
        var cs = Planes5(256, (x, y) => (byte)(x < 128 ? 20 : 220));
        var mask = LmvTexture.Decode(cs).Texture!.Mask!;
        Assert.InRange(mask[10 * 256 + 5], 15, 25);     // top row, left half
        Assert.InRange(mask[10 * 256 + 250], 215, 225); // top row, right half
        Assert.InRange(mask[250 * 256 + 5], 15, 25);    // bottom row, left half
    }

    [Fact]
    public void A_reduced_level_of_a_five_component_bake_carries_the_mask_at_its_own_size()
    {
        var cs = Planes5(256, (x, y) => (byte)(x < 128 ? 20 : 220));
        var level = LmvTexture.DecodeLevel(cs, 2);
        Assert.True(level.Ok, level.Refusal);
        var t = level.Texture!;
        Assert.Equal(64, t.Width);
        Assert.NotNull(t.Mask);
        Assert.Equal(t.Width * t.Height, t.Mask!.Length);
        Assert.InRange(t.Mask[5 * 64 + 3], 10, 40);
        Assert.InRange(t.Mask[5 * 64 + 60], 200, 235);
    }

    [Fact]
    public void A_four_component_bake_has_no_mask()
    {
        var cs = Planes5(256, (x, y) => 1, count: 4);
        var r = LmvTexture.Decode(cs);
        Assert.True(r.Ok, r.Refusal);
        Assert.Null(r.Texture!.Mask);
    }

    [Fact]
    public void A_bake_with_four_components_leaves_the_masked_head_morph_off_and_one_with_five_applies_it()
    {
        // Official viewer: a bake with no fifth component gives no auxiliary image, so its morph mask never loads and the masked morph stays
        // pending, which means it is not applied (llvoavatar.cpp:11337, llpolymorph.cpp:546). The head's unmasked morph (Lift) is unaffected.
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (400, 255), (401, 255), (410, 255), (420, 255));
        IReadOnlyDictionary<string, MorphMask>? MasksOf(byte[] codestream)
        {
            var t = LmvTexture.Decode(codestream).Texture!;
            return t.Mask is { } m ? new Dictionary<string, MorphMask> { ["head"] = new MorphMask(m, t.Width, t.Height) } : null;
        }
        var four = MasksOf(Planes5(256, (x, y) => 255, count: 4));
        Assert.Null(four);
        float lift = Dz(BodyMorph.Compute(body, def, shape, four)![0], body, 0, 2);
        Assert.InRange(lift, 3f - 1e-4f, 3f + 1e-4f);
        var five = MasksOf(Planes5(256, (x, y) => 255));
        Assert.NotNull(five);
        Assert.True(Dz(BodyMorph.Compute(body, def, shape, five)![0], body, 0, 2) > lift + 0.5f, "a five-component bake's mask applies the masked morph");
    }

    // ---- (b) a masked morph weighted by its mask, as the official viewer does ----

    [Fact]
    public void The_head_bake_values_of_the_real_head_move_the_morph_by_one_two_hundred_fifty_fifth_of_its_weight()
    {
        // Displace_Hair_Facial 0.745 (byte 95 of a 0 to 2 range), mask 1 of 255 at every texel: 0.745 x 1/255 = 0.00292 of the morph's offsets
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (400, 95));
        float weight = shape.Weights[400];
        Assert.InRange(weight, 0.74f, 0.75f);
        var masked = BodyMorph.Compute(body, def, shape, new Dictionary<string, MorphMask> { ["head"] = Flat(1) });
        Assert.NotNull(masked);
        float scale = weight * (1f / 255f);
        for (int v = 0; v < 3; v++)
            Assert.InRange(Dz(Part(masked, body, 0), body, 0, v), Offsets[v].Z * scale - 1e-5f, Offsets[v].Z * scale + 1e-5f);
        Assert.InRange(scale, 0.0029f, 0.0030f);
    }

    [Fact]
    public void A_mask_of_255_applies_the_whole_morph_and_a_mask_of_0_none_of_it()
    {
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (400, 95));
        float weight = shape.Weights[400];
        var full = BodyMorph.Compute(body, def, shape, new Dictionary<string, MorphMask> { ["head"] = Flat(255) });
        for (int v = 0; v < 3; v++) Assert.InRange(Dz(Part(full, body, 0), body, 0, v), Offsets[v].Z * weight - 1e-4f, Offsets[v].Z * weight + 1e-4f);
        var none = BodyMorph.Compute(body, def, shape, new Dictionary<string, MorphMask> { ["head"] = Flat(0) });
        for (int v = 0; v < 3; v++) Assert.Equal(0f, Dz(Part(none, body, 0), body, 0, v));
    }

    [Fact]
    public void A_gradient_gives_each_vertex_the_mask_value_at_its_texture_coordinate_read_from_the_bottom_row_up()
    {
        // 5 x 5 mask, texel = 10 x row + column with row 0 the top row. The official image has its bottom row first: texel (s, t) of the
        // mask is s = u (w-1), t = v (h-1) counted from the bottom (llpolymorph.cpp:814-817 over llimagej2coj.cpp:917).
        // vertex 0: uv (0, 0) -> s 0, t 0 -> top row 4: 40;  vertex 1: uv (0.5, 0.25) -> s 2, t 1 -> top row 3: 32;  vertex 2: uv (1, 0.5) -> s 4, t 2 -> top row 2: 24
        var data = new byte[25];
        for (int row = 0; row < 5; row++) for (int col = 0; col < 5; col++) data[row * 5 + col] = (byte)(10 * row + col);
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (400, 95));
        float weight = shape.Weights[400];
        var part = Part(BodyMorph.Compute(body, def, shape, new Dictionary<string, MorphMask> { ["head"] = new(data, 5, 5) }), body, 0);
        float[] expected = [40, 32, 24];
        for (int v = 0; v < 3; v++) Assert.InRange(Dz(part, body, 0, v), Offsets[v].Z * weight * expected[v] / 255f - 1e-4f, Offsets[v].Z * weight * expected[v] / 255f + 1e-4f);
    }

    [Fact]
    public void An_inverted_mask_weights_by_one_minus_the_mask()
    {
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (402, 255));
        float weight = shape.Weights[402];
        var part = Part(BodyMorph.Compute(body, def, shape, new Dictionary<string, MorphMask> { ["head"] = Flat(51) }), body, 0);
        for (int v = 0; v < 3; v++) Assert.InRange(Dz(part, body, 0, v), Offsets[v].Z * weight * (1f - 51f / 255f) - 1e-4f, Offsets[v].Z * weight * (1f - 51f / 255f) + 1e-4f);
    }

    [Fact]
    public void The_mask_of_a_texture_coordinate_outside_the_picture_is_the_nearest_texel()
    {
        var data = new byte[] { 10, 20, 30, 40 };   // 2 x 2, top row 10 20, bottom row 30 40
        var m = new MorphMask(data, 2, 2);
        Assert.Equal(30f / 255f, m.Weight(new Vector2(-1f, -1f)), 5);   // bottom left
        Assert.Equal(40f / 255f, m.Weight(new Vector2(5f, 0f)), 5);     // bottom right
        Assert.Equal(20f / 255f, m.Weight(new Vector2(1f, 9f)), 5);     // top right
    }

    [Fact]
    public void A_vertex_on_a_seam_reads_the_texture_coordinate_of_the_vertex_the_file_shares_it_with()
    {
        // remap: vertex 1 shares vertex 0's coordinate (llpolymesh.cpp:683-702 reads the pairs, llpolymorph.cpp:803-811 reads the shared vertex's uv)
        var lad = Encoding.UTF8.GetBytes(DefinitionXml);
        var skeleton = CharacterSkeleton.Parse(Encoding.UTF8.GetBytes(SkeletonXml), lad);
        var mesh = LlmMesh.Parse(AvatarTests.Llm(Base, [0, 1, 2], null, [], detail: false,
            [("Displace_Hair_Facial", new[] { 0, 1, 2 }, Offsets, new Vector3[3], new Vector2[3])], remaps: [(1, 0)]));
        Assert.Equal(0, mesh.SharedVertices[1]);
        var body = AvatarBody.Build(skeleton, [("headMesh", "head", "mHead", mesh)]);
        var def = ShapeDefinition.Parse(lad);
        var shape = Shape(new AvatarRig(skeleton), def, (80, 255), (400, 95));
        var data = new byte[25];
        for (int row = 0; row < 5; row++) for (int col = 0; col < 5; col++) data[row * 5 + col] = (byte)(10 * row + col);
        var part = Part(BodyMorph.Compute(body, def, shape, new Dictionary<string, MorphMask> { ["head"] = new(data, 5, 5) }), body, 0);
        float w = shape.Weights[400];
        // vertex 1 takes vertex 0's texel (40), not its own (32)
        Assert.InRange(part.Positions[1].Z - body.Parts[0].Positions[1].Z, Offsets[1].Z * w * 40f / 255f - 1e-4f, Offsets[1].Z * w * 40f / 255f + 1e-4f);
    }

    [Fact]
    public void The_morphs_of_the_upper_and_lower_bakes_take_their_own_bake_masks()
    {
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (410, 255), (411, 255), (420, 255), (421, 255), (422, 255), (423, 255));
        var masks = new Dictionary<string, MorphMask> { ["head"] = Flat(255), ["upper"] = Flat(51), ["lower"] = Flat(102) };
        var all = BodyMorph.Compute(body, def, shape, masks)!;
        // each morph is the same offset at weight 1; upper morphs at 51/255 = 0.2 (two of them), lower ones at 102/255 = 0.4 (four of them)
        Assert.InRange(Dz(all[1], body, 1, 2), 3f * 2 * 0.2f - 1e-4f, 3f * 2 * 0.2f + 1e-4f);
        Assert.InRange(Dz(all[2], body, 2, 2), 3f * 4 * 0.4f - 1e-4f, 3f * 4 * 0.4f + 1e-4f);
    }

    // ---- (c) before the mask has loaded ----

    [Fact]
    public void A_masked_morph_is_off_while_its_bakes_mask_has_not_loaded_and_an_unmasked_morph_is_not()
    {
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (400, 255), (401, 255), (410, 255), (420, 255));
        // no masks at all, and masks of other bakes only: the head's masked morph is not applied, the head's unmasked morph (Lift) is
        foreach (var masks in new IReadOnlyDictionary<string, MorphMask>?[] { null, new Dictionary<string, MorphMask>(), new Dictionary<string, MorphMask> { ["upper"] = Flat(255) } })
        {
            var all = BodyMorph.Compute(body, def, shape, masks)!;
            Assert.NotNull(all);
            // Lift is not masked: it moves the head by its three-unit offset at weight 1, and the masked morph adds nothing to that
            Assert.InRange(Dz(all[0], body, 0, 2), 3f - 1e-4f, 3f + 1e-4f);
            Assert.Equal(0f, Dz(all[2], body, 2, 2));   // the lower bake's mask is missing too
        }
        var withUpper = BodyMorph.Compute(body, def, shape, new Dictionary<string, MorphMask> { ["upper"] = Flat(255) })!;
        Assert.InRange(Dz(withUpper[1], body, 1, 2), 3f - 1e-4f, 3f + 1e-4f);   // the upper bake's mask is there: its masked morph applies in full
    }

    [Fact]
    public void The_three_argument_compute_applies_no_masked_morph()
    {
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (400, 255), (410, 255), (420, 255));
        var all = BodyMorph.Compute(body, def, shape);
        Assert.True(all is null || all.Select((p, i) => p.Positions.SequenceEqual(body.Parts[i].Positions)).All(same => same));
    }

    [Fact]
    public void The_face_parts_compute_takes_the_masks_too()
    {
        var (body, def, rig) = Setup();
        var shape = Shape(rig, def, (80, 255), (400, 95));
        var types = new HashSet<string> { "headMesh" };
        var pending = BodyMorph.ComputeParts(body, def, shape, null, false, types, null)!;
        Assert.Equal(0f, Dz(pending[0]!, body, 0, 2));
        var loaded = BodyMorph.ComputeParts(body, def, shape, null, false, types, new Dictionary<string, MorphMask> { ["head"] = Flat(255) })!;
        Assert.True(Dz(loaded[0]!, body, 0, 2) > 2f);
    }

    [Fact]
    public void The_masked_morphs_are_the_seven_the_avatar_definition_names_with_their_bake_slots()
    {
        var def = ShapeDefinition.Parse(Encoding.UTF8.GetBytes(DefinitionXml));
        Assert.Equal("head", def.MaskedMorphs["Displace_Hair_Facial"].BakeSlot);
        Assert.False(def.MaskedMorphs["Displace_Hair_Facial"].Invert);
        Assert.True(def.MaskedMorphs["Inverted"].Invert);
        Assert.Equal("upper", def.MaskedMorphs["Shirtsleeve_flair"].BakeSlot);
        Assert.Equal("lower", def.MaskedMorphs["Leg_Longcuffs"].BakeSlot);
        Assert.Equal(8, def.MaskedMorphs.Count);
    }

    // ---- when a new level of a bake replaces the mask in use ----

    [Theory]
    [InlineData(null, 5, true)]    // the first mask, at any level
    [InlineData(5, 4, false)]      // one level finer: not yet
    [InlineData(5, 3, false)]      // two finer: not yet
    [InlineData(5, 2, true)]       // three finer: yes
    [InlineData(5, 0, true)]       // the full picture
    [InlineData(1, 0, true)]       // the full picture, one level finer
    [InlineData(0, 0, false)]      // the same full picture again
    [InlineData(3, 5, false)]      // a coarser level never replaces it
    public void A_finer_level_replaces_the_mask_as_the_official_viewer_does(int? last, int level, bool expected) =>
        Assert.Equal(expected, MorphMaskPolicy.ShouldApply(last, level));

    // ---- the real avatar definition and body files (local input, skipped without NV_CHARACTER_DIR) ----

    [CharacterFact]
    public void The_real_definition_names_the_seven_masked_morphs_and_with_no_mask_the_head_upper_and_lower_bodies_lose_them()
    {
        var body = AvatarBody.Load(CharacterFactAttribute.Folder!);
        var def = body.Shape!;
        Assert.Equal(["Displace_Hair_Facial", "Displace_Loose_Lowerbody", "Displace_Loose_Upperbody", "Leg_Longcuffs", "Leg_Pantflair", "Low_Crotch", "Shirtsleeve_flair"],
            def.MaskedMorphs.Keys.Order(StringComparer.Ordinal).ToArray());
        Assert.Equal("head", def.MaskedMorphs["Displace_Hair_Facial"].BakeSlot);
        Assert.All(new[] { "Displace_Loose_Upperbody", "Shirtsleeve_flair" }, n => Assert.Equal("upper", def.MaskedMorphs[n].BakeSlot));
        Assert.All(new[] { "Displace_Loose_Lowerbody", "Leg_Pantflair", "Low_Crotch", "Leg_Longcuffs" }, n => Assert.Equal("lower", def.MaskedMorphs[n].BakeSlot));
        // each masked morph at its largest weight, on a male shape (Displace_Hair_Facial is male only)
        var rig = new AvatarRig(body.Skeleton);
        var ids = new[] { 80 }.Concat(def.Morphs.Where(m => def.MaskedMorphs.ContainsKey(m.Name)).Select(m => m.Id)).Distinct().OrderBy(i => i).ToArray();
        var shape = AvatarShape.From(rig, def, new VisualParamSet(ids.Select(_ => (byte)255), [.. ids]));
        var none = BodyMorph.Compute(body, def, shape, (IReadOnlyDictionary<string, MorphMask>?)null);
        var full = BodyMorph.Compute(body, def, shape, BodyMorphTests.FullMasks)!;
        Assert.NotNull(full);
        foreach (var type in new[] { "headMesh", "upperBodyMesh", "lowerBodyMesh" })
        {
            int i = body.Parts.ToList().FindIndex(p => p.Type == type);
            var without = none?[i].Positions ?? body.Parts[i].Positions;
            Assert.Contains(Enumerable.Range(0, without.Length), v => (full[i].Positions[v] - without[v]).Length() > 1e-5f);
        }
    }
}
