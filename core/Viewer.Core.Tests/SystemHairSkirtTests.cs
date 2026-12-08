// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Avatars;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The system hair and skirt as parts of the drawn body, and how the official viewer draws them: the alpha pass's order, the
/// two- or three-pass draw of a transparent mesh (llviewerjoint.cpp:95-130), the plain eyelash draw with its depth write
/// (llviewerjoint.cpp:131-135), and when each part is drawn (llvoavatar.cpp:5383-5430).</summary>
public class SystemHairSkirtTests
{
    private static readonly Guid SomeBake = Guid.NewGuid();

    [Fact]
    public void The_default_body_has_a_hair_part_on_the_hair_bake_and_a_skirt_part_on_the_skirt_bake()
    {
        var parts = AvatarBody.DefaultParts;
        Assert.Contains(parts, p => p.Type == "hairMesh" && p.Bake == "hair" && p.RigidJoint is null);
        Assert.Contains(parts, p => p.Type == "skirtMesh" && p.Bake == "skirt" && p.RigidJoint is null);
    }

    [Fact]
    public void The_parts_are_listed_in_the_official_alpha_pass_order_skirt_then_eyelash_then_hair()
    {
        Assert.Equal(["skirtMesh", "eyelashMesh", "hairMesh"], TransparentMeshDraw.AlphaPassOrder);
        var types = AvatarBody.DefaultParts.Select(p => p.Type).ToList();
        Assert.True(types.IndexOf("skirtMesh") < types.IndexOf("eyelashMesh"));
        Assert.True(types.IndexOf("eyelashMesh") < types.IndexOf("hairMesh"));
    }

    [Theory]
    [InlineData("hairMesh", true)]
    [InlineData("skirtMesh", true)]
    [InlineData("eyelashMesh", false)]
    [InlineData("headMesh", false)]
    [InlineData("upperBodyMesh", false)]
    [InlineData("lowerBodyMesh", false)]
    [InlineData("eyeBallLeftMesh", false)]
    public void Only_hair_and_skirt_are_the_transparent_meshes(string type, bool transparent) =>
        Assert.Equal(transparent, TransparentMeshDraw.IsTransparent(type));

    [Fact]
    public void The_blend_cutoff_is_the_officials_0_2()
    {
        Assert.Equal(0.2f, BakeAlpha.Minimum);
        Assert.Equal(0.2f, TransparentMeshDraw.Cutoff);
    }

    [Theory]
    [InlineData("hairMesh")]
    [InlineData("skirtMesh")]
    public void A_transparent_mesh_big_on_screen_is_drawn_in_three_passes_with_culling_off(string type)
    {
        var passes = TransparentMeshDraw.Passes(type, TransparentMeshDraw.ThreePassMinPixelArea + 1);
        Assert.Equal(
        [
            new DrawPass(DrawCull.None, ColorWrite: true, DepthWrite: false),    // colour with no depth write
            new DrawPass(DrawCull.None, ColorWrite: false, DepthWrite: true),    // depth only
            new DrawPass(DrawCull.None, ColorWrite: true, DepthWrite: false),    // colour again, against the depth just written
        ], passes);
    }

    [Theory]
    [InlineData("hairMesh", 4096.0)]
    [InlineData("skirtMesh", 100.0)]
    [InlineData("hairMesh", 0.0)]
    public void A_transparent_mesh_at_or_below_64_by_64_pixels_is_drawn_back_faces_first_then_front_faces_with_depth(string type, double area)
    {
        Assert.Equal(64 * 64, TransparentMeshDraw.ThreePassMinPixelArea);
        Assert.Equal(
        [
            new DrawPass(DrawCull.Front, ColorWrite: true, DepthWrite: false),   // the inside, no depth write
            new DrawPass(DrawCull.Back, ColorWrite: true, DepthWrite: true),     // the outside, depth written
        ], TransparentMeshDraw.Passes(type, area));
    }

    [Theory]
    [InlineData(0.0)]
    [InlineData(5000.0)]
    public void The_eyelash_is_one_plain_pass_with_back_faces_culled_and_the_depth_written(double area)
    {
        var pass = Assert.Single(TransparentMeshDraw.Passes("eyelashMesh", area));
        Assert.Equal(new DrawPass(DrawCull.Back, ColorWrite: true, DepthWrite: true), pass);
    }

    [Fact]
    public void Hair_and_skirt_are_never_drawn_without_a_bake_even_for_the_wearers_own_avatar()
    {
        foreach (bool self in new[] { true, false })
            foreach (bool fallback in new[] { false, true })
                Assert.Equal(BodyPartDraw.Hidden, BaseBodyRule.Decide(new BodyPartState(self, null, false, false, false, false, fallback, BakeRequired: true)));
    }

    [Fact]
    public void The_skirt_shows_when_its_bake_is_defined_and_ready_and_not_otherwise()
    {
        Assert.Equal(BodyPartDraw.Bake, BaseBodyRule.Decide(new BodyPartState(false, SomeBake, false, false, true, false, BakeRequired: true)));
        Assert.Equal(BodyPartDraw.Hidden, BaseBodyRule.Decide(new BodyPartState(false, SomeBake, false, false, false, false, BakeRequired: true)));   // not loaded yet: nothing, not a skin coloured skirt
        Assert.Equal(BodyPartDraw.Hidden, BaseBodyRule.Decide(new BodyPartState(true, SomeBake, false, false, false, false, BakeRequired: true)));
        Assert.Equal(BodyPartDraw.LastGood, BaseBodyRule.Decide(new BodyPartState(false, SomeBake, false, false, false, true, BakeRequired: true)));
    }

    [Fact]
    public void The_invisible_texture_or_an_alpha_that_hides_everything_or_a_worn_mesh_hides_hair_and_skirt()
    {
        Assert.Equal(BodyPartDraw.Hidden, BaseBodyRule.Decide(new BodyPartState(false, BaseBodyRule.Invisible, false, false, true, false, BakeRequired: true)));
        Assert.Equal(BodyPartDraw.Hidden, BaseBodyRule.Decide(new BodyPartState(false, SomeBake, false, true, true, false, BakeRequired: true)));
        Assert.Equal(BodyPartDraw.Hidden, BaseBodyRule.Decide(new BodyPartState(false, SomeBake, true, false, true, false, BakeRequired: true)));
    }

    [Fact]
    public void A_body_part_that_needs_no_bake_keeps_its_old_rule()
    {
        Assert.Equal(BodyPartDraw.DefaultSkin, BaseBodyRule.Decide(new BodyPartState(true, null, false, false, false, false)));
        Assert.Equal(BodyPartDraw.Hidden, BaseBodyRule.Decide(new BodyPartState(false, null, false, false, false, false)));
    }

    [Theory]
    [InlineData("hair", true)]
    [InlineData("skirt", true)]
    [InlineData("head", false)]
    [InlineData("upper", false)]
    [InlineData("lower", false)]
    [InlineData("eyes", false)]
    public void The_slots_of_the_transparent_meshes_need_a_bake(string slot, bool needs) =>
        Assert.Equal(needs, TransparentMeshDraw.SlotNeedsBake(slot));

    [CharacterFact]
    public void The_real_character_folder_loads_with_a_hair_mesh_and_a_skirt_mesh_bound_to_the_skeleton()
    {
        var body = AvatarBody.Load(CharacterFactAttribute.Folder!);
        var hair = Assert.Single(body.Parts, p => p.Type == "hairMesh");
        var skirt = Assert.Single(body.Parts, p => p.Type == "skirtMesh");
        Assert.Equal("hair", hair.BakeSlot);
        Assert.Equal("skirt", skirt.BakeSlot);
        Assert.True(hair.Mesh.VertexCount > 100);
        Assert.True(skirt.Mesh.VertexCount > 100);
        Assert.Contains(body.Parts, p => p.Type == "eyelashMesh");
        // the six parts that were drawn before are still there
        foreach (var t in new[] { "headMesh", "upperBodyMesh", "lowerBodyMesh", "eyelashMesh", "eyeBallLeftMesh", "eyeBallRightMesh" })
            Assert.Contains(body.Parts, p => p.Type == t);
    }

    [CharacterFact]
    public void Adding_the_hair_and_the_skirt_does_not_change_the_bodys_height_or_where_its_soles_are()
    {
        var six = new[] { "headMesh", "upperBodyMesh", "lowerBodyMesh", "eyelashMesh", "eyeBallLeftMesh", "eyeBallRightMesh" };
        var withoutHairAndSkirt = AvatarBody.DefaultParts.Where(p => six.Contains(p.Type)).ToList();
        var before = AvatarBody.Load(CharacterFactAttribute.Folder!, withoutHairAndSkirt);
        var after = AvatarBody.Load(CharacterFactAttribute.Folder!);
        Assert.Equal(before.FootHeight, after.FootHeight);
        Assert.Equal(before.Height, after.Height);
    }

    [CharacterFact]
    public void Hair_and_skirt_take_the_shape_morphs_the_definition_names_for_them()
    {
        var body = AvatarBody.Load(CharacterFactAttribute.Folder!);
        var def = body.Shape!;
        var rig = new AvatarRig(body.Skeleton);
        foreach (var (type, morph) in new[] { ("hairMesh", def.Morphs.First(m => m.MeshType == "hairMesh")), ("skirtMesh", def.Morphs.First(m => m.MeshType == "skirtMesh")) })
        {
            int index = body.Parts.ToList().FindIndex(p => p.Type == type);
            Assert.True(index >= 0, type);
            var weights = new Dictionary<string, float> { [morph.Name] = morph.Max };
            var morphed = BodyMorph.Compute(body, def, AvatarShape.Neutral(rig), weights, onlyNamed: true);
            Assert.NotNull(morphed);
            var moved = morphed![index]!.Positions.Zip(body.Parts[index].Positions).Any(z => Vector3.Distance(z.First, z.Second) > 1e-5f);
            Assert.True(moved, $"{type}: morph {morph.Name} left every vertex where it was");
        }
    }
}
