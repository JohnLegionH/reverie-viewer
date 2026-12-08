// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Diagnostics;
using Viewer.Core.Session;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>What the particle simulation can ask of a world: where a source's object is, where a target is, and the wind.</summary>
public class WorldParticleSceneTests
{
    private static readonly SimRef Sim = new(256000UL << 32 | 256000UL, "Here");
    private static readonly RegionInfo Region256 = new("Here", 1000, 1000, 256, 256, false);

    private static Guid G(uint n) => new((int)n, 0, 0, new byte[8]);

    private static WorldState NewWorld()
    {
        var w = new WorldState(new CoreLog(new ListSink(), "test"));
        w.BeginRegion(Sim, Region256);
        return w;
    }

    private static PrimData Prim(uint local, uint parent, Vector3 at, Quaternion rot, int point = 0)
        => new(local, G(local), parent, point, at, rot, Vector3.One);

    private static void Near(Vector3 want, Vector3 got) => Assert.True(Vector3.Distance(want, got) < 1e-4f, $"wanted {want} got {got}");

    [Fact]
    public void A_root_prim_is_where_the_world_has_it()
    {
        var w = NewWorld();
        var rot = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        w.ApplyObject(Sim, Prim(7, 0, new Vector3(10, 20, 30), rot));
        Assert.True(new WorldParticleScene(w).TryGetSourceFrame(7, out var f));
        Near(new Vector3(10, 20, 30), f.Position);
        Assert.True(Quaternion.Dot(rot, f.Rotation) > 0.9999f);
        Assert.False(f.IsHud);
    }

    [Fact]
    public void A_linked_child_is_placed_from_its_root()
    {
        // root at (100,100,50) turned a quarter turn about z; the child is 2 m along the root's x, so it is 2 m along the world's y from the root
        var w = NewWorld();
        var quarter = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2);
        w.ApplyObject(Sim, Prim(7, 0, new Vector3(100, 100, 50), quarter));
        w.ApplyObject(Sim, Prim(8, 7, new Vector3(2, 0, 0), Quaternion.Identity));
        Assert.True(new WorldParticleScene(w).TryGetSourceFrame(8, out var f));
        Near(new Vector3(100, 102, 50), f.Position);
        Assert.True(Quaternion.Dot(quarter, f.Rotation) > 0.9999f);
    }

    [Fact]
    public void An_attachment_and_an_unknown_object_have_no_place_yet()
    {
        var w = NewWorld();
        w.ApplyAvatar(Sim, new AvatarData(40, G(9040), "Test User", new Vector3(5, 6, 7), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f)));
        w.ApplyObject(Sim, Prim(9, 40, new Vector3(1, 2, 3), Quaternion.Identity, point: 5), eventIsAttachment: true);
        Assert.NotNull(w.Object(new ObjectId(w.Epoch, 9))!.AttachmentPoint);
        var scene = new WorldParticleScene(w);
        Assert.False(scene.TryGetSourceFrame(9, out _));
        Assert.False(scene.TryGetSourceFrame(12345, out _));
    }

    [Fact]
    public void A_target_is_found_by_its_full_id_whether_an_object_or_an_avatar()
    {
        var w = NewWorld();
        w.ApplyObject(Sim, Prim(7, 0, new Vector3(10, 20, 30), Quaternion.Identity));
        w.ApplyAvatar(Sim, new AvatarData(40, G(9040), "Test User", new Vector3(5, 6, 7), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f)));
        var scene = new WorldParticleScene(w);
        Assert.True(scene.TryGetObjectPosition(G(7), out var p));
        Near(new Vector3(10, 20, 30), p);
        Assert.True(scene.TryGetObjectPosition(G(9040), out var a));
        Near(new Vector3(5, 6, 7), a);
        Assert.False(scene.TryGetObjectPosition(Guid.NewGuid(), out _));
    }

    [Fact]
    public void The_wind_is_the_regions_cell_at_the_place_and_none_before_one_arrives()
    {
        var w = NewWorld();
        var scene = new WorldParticleScene(w);
        Assert.Equal(Vector3.Zero, scene.GetWind(0, new Vector3(40, 40, 20)));
        var x = new float[RegionWind.Cells * RegionWind.Cells];
        var y = new float[RegionWind.Cells * RegionWind.Cells];
        Array.Fill(x, 3f);
        Array.Fill(y, -2f);
        w.Wind = new RegionWind(x, y);
        Near(new Vector3(3, -2, 0), scene.GetWind(0, new Vector3(40, 40, 20)));
    }

    [Fact]
    public void A_group_is_visible_unless_the_host_says_otherwise()
    {
        var scene = new WorldParticleScene(NewWorld());
        Assert.True(scene.IsGroupVisible(Vector3.Zero, 5f));
        scene.GroupVisible = (c, r) => c.X > 100f;
        Assert.False(scene.IsGroupVisible(Vector3.Zero, 5f));
        Assert.True(scene.IsGroupVisible(new Vector3(200, 0, 0), 5f));
    }

    // ---- worn objects ----------------------------------------------------------------------------------------------------------

    /// <summary>A world with a wearer (local 40) and an object (local 9) worn on point 5 at the given offset in the point's frame.</summary>
    private static WorldState WithWornObject(Vector3 offset)
    {
        var w = NewWorld();
        w.ApplyAvatar(Sim, new AvatarData(40, G(9040), "Test User", new Vector3(5, 6, 7), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f)));
        w.ApplyObject(Sim, Prim(9, 40, offset, Quaternion.Identity, point: 5), eventIsAttachment: true);
        return w;
    }

    /// <summary>The point's frame: a quarter turn about z, at (100, 100, 50) (row vectors, so the translation is in the last row).</summary>
    private static Matrix4x4 QuarterTurnAt100()
    {
        var m = Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
        m.Translation = new Vector3(100, 100, 50);
        return m;
    }

    [Fact]
    public void A_worn_object_is_where_its_attachment_point_puts_it()
    {
        // 0.5 m along the point's x, and the point is turned a quarter turn about z: half a metre north of the point
        var w = WithWornObject(new Vector3(0.5f, 0, 0));
        uint askedWearer = 0; int askedPoint = -1;
        var scene = new WorldParticleScene(w)
        {
            AttachmentPoints = (uint wearer, int point, out Matrix4x4 world) => { askedWearer = wearer; askedPoint = point; world = QuarterTurnAt100(); return true; },
        };
        Assert.True(scene.TryGetSourceFrame(9, out var f));
        Assert.Equal((40u, 5), (askedWearer, askedPoint));
        Near(new Vector3(100, 100.5f, 50), f.Position);
        Assert.True(Quaternion.Dot(Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2), f.Rotation) > 0.9999f);
        Assert.False(f.IsHud);
    }

    [Fact]
    public void A_child_of_a_worn_object_is_placed_from_the_worn_root_in_the_points_frame()
    {
        // the root is 1 m along the point's x; the child is 2 m along the root's y: (1, 2, 0) in the point's frame, which the quarter turn makes (-2, 1, 0) from the point
        var w = WithWornObject(new Vector3(1, 0, 0));
        w.ApplyObject(Sim, Prim(10, 9, new Vector3(0, 2, 0), Quaternion.Identity, point: 5), eventIsAttachment: true);
        var scene = new WorldParticleScene(w) { AttachmentPoints = (uint _, int _, out Matrix4x4 world) => { world = QuarterTurnAt100(); return true; } };
        Assert.True(scene.TryGetSourceFrame(10, out var f));
        Near(new Vector3(98, 101, 50), f.Position);
    }

    [Fact]
    public void A_worn_object_waits_while_its_wearer_is_not_drawn_or_the_host_has_no_points()
    {
        var w = WithWornObject(new Vector3(0.5f, 0, 0));
        Assert.False(new WorldParticleScene(w).TryGetSourceFrame(9, out _));
        var notDrawn = new WorldParticleScene(w) { AttachmentPoints = (uint _, int _, out Matrix4x4 world) => { world = default; return false; } };
        Assert.False(notDrawn.TryGetSourceFrame(9, out _));
    }

    [Fact]
    public void A_target_worn_on_an_avatar_is_found_where_its_point_puts_it()
    {
        var w = WithWornObject(new Vector3(0.5f, 0, 0));
        var scene = new WorldParticleScene(w) { AttachmentPoints = (uint _, int _, out Matrix4x4 world) => { world = QuarterTurnAt100(); return true; } };
        Assert.True(scene.TryGetObjectPosition(G(9), out var p));
        Near(new Vector3(100, 100.5f, 50), p);
    }
}
