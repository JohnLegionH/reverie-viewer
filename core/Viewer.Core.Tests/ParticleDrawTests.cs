// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// What the particle drawing makes of the simulator's particles: the square each one is (facing the camera's position, from the official
/// llvopartgroup.cpp:503-551), what is dropped (tiny particles, a group over its budget, HUD and ribbon particles), and which particles share a batch. Expected
/// values are worked out by hand from the official formulas with axis-aligned numbers.
/// </summary>
public class ParticleDrawTests
{
    private const float Tol = 1e-5f;

    private sealed class FixedRandom(float value = 0f) : IParticleRandom { public float NextUnit() => value; }

    private sealed class FakeScene : IParticleScene
    {
        public readonly Dictionary<uint, ParticleSourceFrame> Frames = new();
        public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame) => Frames.TryGetValue(localId, out frame);
        public bool TryGetObjectPosition(Guid id, out Vector3 position) { position = default; return false; }
    }

    private static readonly ParticleCamera Cam = new(Vector3.Zero, 1000f);

    private static ParticleSystemData Sys(Guid? texture = null, uint flags = 0, Vector2? scale = null, Vector4? colour = null, float glow = 0f, byte bs = ParticleFlags.BlendSourceAlpha, byte bd = ParticleFlags.BlendOneMinusSourceAlpha, Vector3? accel = null)
        => new(1, 0, ParticleFlags.PatternDrop, 0f, 0f, 0f, 0f, 1000f, 0f, 0f, 0f, 1, Vector3.Zero, accel ?? Vector3.Zero, texture ?? Guid.Empty, Guid.Empty,
            new ParticleData(flags, 10f, colour ?? Vector4.One, colour ?? Vector4.One, scale ?? Vector2.One, scale ?? Vector2.One, glow, glow, bs, bd));

    /// <summary>One particle per source, each at its place, none moving. Group stepping is not run: the particles stand where they were born.</summary>
    private static ParticleSimulator Sim(params (Vector3 At, ParticleSystemData Sys)[] sources) => SimWith(0f, sources);

    // a random value of 0 skips a particle whose distance throttle is above zero, so a far tiny particle needs a high one
    private static ParticleSimulator SimWith(float random, params (Vector3 At, ParticleSystemData Sys)[] sources)
    {
        var sim = new ParticleSimulator(new FixedRandom(random)) { BurstRate = 1f };
        var scene = new FakeScene();
        uint id = 1;
        foreach (var (at, sys) in sources)
        {
            scene.Frames[id] = new ParticleSourceFrame(at, Quaternion.Identity, false);
            sim.SetSource(new ParticleSource(id, Guid.NewGuid(), Guid.NewGuid(), sys));
            id++;
        }
        sim.StepSources(0.01f, Cam, scene);
        return sim;
    }

    private static ParticleBatch Batch(ParticleDrawFrame f) => Assert.Single(f.Batches);

    private static ParticleQuad Quad(ParticleDrawFrame f) => Assert.Single(Batch(f).Quads);

    private static void Near(Vector3 want, Vector3 got) => Assert.True(Vector3.Distance(want, got) <= Tol, $"wanted {want} got {got}");

    [Fact]
    public void A_particle_faces_the_camera_with_its_up_edge_up()
    {
        // camera at the origin, particle 10 m east: at = (10,0,0); right = (at x z) normalised = (0,-1,0); up = (right x at) normalised = (0,0,1). Size 2 x 4: half edges 1 and 2.
        var sim = Sim((new Vector3(10, 0, 0), Sys(scale: new Vector2(2, 4))));
        var f = ParticleDraw.Build(sim, Vector3.Zero);
        var q = Quad(f);
        Near(new Vector3(0, -1, 0), q.Right);
        Near(new Vector3(0, 0, 2), q.Up);
        Near(new Vector3(10, 0, 0), q.Position);
    }

    [Fact]
    public void A_particle_north_of_the_camera_faces_it_from_the_other_side()
    {
        // at = (0,10,0): right = (0,10,0) x (0,0,1) = (10,0,0) -> (1,0,0); up = (1,0,0) x (0,10,0) = (0,0,10) -> (0,0,1)
        var sim = Sim((new Vector3(0, 10, 0), Sys(scale: new Vector2(2, 2))));
        var q = Quad(ParticleDraw.Build(sim, Vector3.Zero));
        Near(new Vector3(1, 0, 0), q.Right);
        Near(new Vector3(0, 0, 1), q.Up);
    }

    [Fact]
    public void A_particle_that_follows_its_velocity_turns_its_up_edge_towards_the_velocity()
    {
        // particle 10 m east, moving north (+y): as seen from the camera, right is (0,-1,0) and up (0,0,1); the velocity's parts are (-1, 0), so the up edge becomes (0,1,0) and right (0,0,1)
        var origin = Orientation(new Vector3(10, 0, 0), ParticleFlags.FollowVelocity, new Vector3(0, 3, 0), new Vector2(2, 4));
        Near(new Vector3(0, 1, 0) * 2f, origin.Up);
        Near(new Vector3(0, 0, 1), origin.Right);
        // without the flag, or with no velocity, the square stays upright
        var plain = Orientation(new Vector3(10, 0, 0), 0, new Vector3(0, 3, 0), new Vector2(2, 4));
        Near(new Vector3(0, 0, 2), plain.Up);
        var still = Orientation(new Vector3(10, 0, 0), ParticleFlags.FollowVelocity, Vector3.Zero, new Vector2(2, 4));
        Near(new Vector3(0, 0, 2), still.Up);
    }

    private static (Vector3 Right, Vector3 Up) Orientation(Vector3 at, uint flags, Vector3 v, Vector2 scale) => ParticleDraw.Orientation(at, flags, v, scale);

    [Fact]
    public void A_velocity_straight_at_the_camera_leaves_the_square_upright()
    {
        // the velocity has no part along right or up: the official normalise of a zero pair is undefined; the square is left as it was
        var o = Orientation(new Vector3(10, 0, 0), ParticleFlags.FollowVelocity, new Vector3(5, 0, 0), new Vector2(2, 2));
        Near(new Vector3(0, 0, 1), o.Up);
        Near(new Vector3(0, -1, 0), o.Right);
    }

    [Fact]
    public void A_particle_straight_above_the_camera_still_gets_a_square()
    {
        var o = Orientation(new Vector3(0, 0, 10), 0, Vector3.Zero, new Vector2(2, 2));
        Assert.True(float.IsFinite(o.Right.X + o.Right.Y + o.Right.Z + o.Up.X + o.Up.Y + o.Up.Z));
        Assert.True(o.Right.Length() > 0.5f && o.Up.Length() > 0.5f);
    }

    [Fact]
    public void A_far_particle_under_five_millimetres_square_at_one_metre_is_dropped_a_near_one_is_not()
    {
        // 0.004 x 0.004 is 1.6e-5; at 10 m (distance squared 100) its area is 1.6e-7, under 2.5e-5, and it is over 5 m away: dropped. At 4 m it is nearer than 5 m: kept.
        var tiny = new Vector2(0.004f, 0.004f);
        var far = ParticleDraw.Build(SimWith(0.99f, (new Vector3(10, 0, 0), Sys(scale: tiny))), Vector3.Zero);
        Assert.Equal(0, far.Drawn);
        Assert.Equal(1, far.TooSmall);
        var near = ParticleDraw.Build(SimWith(0.99f, (new Vector3(4, 0, 0), Sys(scale: tiny))), Vector3.Zero);
        Assert.Equal(1, near.Drawn);
        Assert.Equal(0, near.TooSmall);
    }

    [Fact]
    public void A_particle_a_little_over_the_size_limit_is_kept()
    {
        // 0.0505 x 0.0505 at 10 m: area 2.55e-5 / ... = 0.00255 / 100 = 2.55e-5, over the limit of 2.5e-5
        var f = ParticleDraw.Build(Sim((new Vector3(10, 0, 0), Sys(scale: new Vector2(0.0505f, 0.0505f)))), Vector3.Zero);
        Assert.Equal(1, f.Drawn);
    }

    [Fact]
    public void A_group_stops_at_the_first_particle_that_covers_more_than_its_budget_and_leaves_the_rest_out()
    {
        // limit 10 gives a budget of 0.2. All three are 8 m away, so they share a group. The first (size 1, area 1/64) is drawn; the second (size 4, area 16/64 = 0.25) is over, and so is the third behind it.
        var sim = Sim((new Vector3(8, 0, 0), Sys()), (new Vector3(8, 0.5f, 0), Sys(scale: new Vector2(4, 4))), (new Vector3(8, 1, 0), Sys()));
        sim.MaxParticleCount = 10;
        Assert.Equal(1, sim.GroupCount);
        var f = ParticleDraw.Build(sim, Vector3.Zero);
        Assert.Equal(1, f.Drawn);
        Assert.Equal(2, f.OverBudget);
    }

    [Fact]
    public void A_group_with_nothing_over_its_budget_draws_every_particle()
    {
        var sim = Sim((new Vector3(8, 0, 0), Sys()), (new Vector3(8, 0.5f, 0), Sys(scale: new Vector2(4, 4))), (new Vector3(8, 1, 0), Sys()));
        Assert.Equal(1, sim.GroupCount);
        var f = ParticleDraw.Build(sim, Vector3.Zero);   // limit 4096: budget 81.9
        Assert.Equal(3, f.Drawn);
        Assert.Equal(0, f.OverBudget);
    }

    [Fact]
    public void Particles_that_share_texture_blend_emissive_and_glow_share_a_batch()
    {
        var tex = Guid.NewGuid();
        var sim = Sim(
            (new Vector3(5, 0, 0), Sys(tex)), (new Vector3(6, 0, 0), Sys(tex)),
            (new Vector3(7, 0, 0), Sys(Guid.NewGuid())),                                               // another texture
            (new Vector3(8, 0, 0), Sys(tex, bs: ParticleBlend.SourceAlpha, bd: ParticleBlend.One)),    // another pair
            (new Vector3(9, 0, 0), Sys(tex, ParticleFlags.Emissive)),                                  // fullbright
            (new Vector3(5, 5, 0), Sys(tex, glow: 0.5f)));                                             // glows
        var f = ParticleDraw.Build(sim, Vector3.Zero);
        Assert.Equal(5, f.Batches.Count);
        Assert.Equal(6, f.Drawn);
        Assert.Equal(2, f.Batches.Single(b => b.Key == new ParticleBatchKey(tex, 7, 9, false, false)).Quads.Count);
        Assert.Single(f.Batches.Single(b => b.Key == new ParticleBatchKey(tex, 7, 0, false, false)).Quads);
        Assert.Single(f.Batches.Single(b => b.Key == new ParticleBatchKey(tex, 7, 9, true, false)).Quads);
        Assert.Single(f.Batches.Single(b => b.Key == new ParticleBatchKey(tex, 7, 9, false, true)).Quads);
    }

    [Fact]
    public void A_particle_with_no_texture_is_in_the_batch_of_the_empty_id()
    {
        var f = ParticleDraw.Build(Sim((new Vector3(5, 0, 0), Sys())), Vector3.Zero);
        Assert.Equal(Guid.Empty, Batch(f).Key.Texture);
    }

    [Fact]
    public void A_batch_is_sorted_far_to_near()
    {
        var sim = Sim((new Vector3(5, 0, 0), Sys()), (new Vector3(20, 0, 0), Sys()), (new Vector3(10, 0, 0), Sys()), (new Vector3(0, 15, 0), Sys()));
        var q = Batch(ParticleDraw.Build(sim, Vector3.Zero)).Quads;
        Assert.Equal(new[] { 400f, 225f, 100f, 25f }, q.Select(x => x.DistanceSquared).ToArray());
    }

    [Fact]
    public void The_colour_and_glow_come_from_the_particle()
    {
        var f = ParticleDraw.Build(Sim((new Vector3(5, 0, 0), Sys(colour: new Vector4(0.25f, 0.5f, 0.75f, 0.5f), glow: 1f))), Vector3.Zero);
        var q = Quad(f);
        Assert.Equal(new Vector4(0.25f, 0.5f, 0.75f, 0.5f), q.Color);
        Assert.Equal(1f, q.Glow, 3);
    }

    [Fact]
    public void The_batch_box_holds_every_square()
    {
        var f = ParticleDraw.Build(Sim((new Vector3(5, 0, 0), Sys(scale: new Vector2(2, 2))), (new Vector3(5, 8, 3), Sys(scale: new Vector2(2, 2)))), Vector3.Zero);
        var b = Batch(f);
        foreach (var q in b.Quads)
        {
            var corner1 = q.Position + q.Right + q.Up; var corner2 = q.Position - q.Right - q.Up;
            Assert.True(corner1.X <= b.Max.X + Tol && corner1.Y <= b.Max.Y + Tol && corner1.Z <= b.Max.Z + Tol);
            Assert.True(corner2.X >= b.Min.X - Tol && corner2.Y >= b.Min.Y - Tol && corner2.Z >= b.Min.Z - Tol);
        }
    }

    [Fact]
    public void Ribbon_and_hud_particles_are_counted_and_not_drawn_here()
    {
        var f = ParticleDraw.Build(Sim((new Vector3(5, 0, 0), Sys(flags: ParticleFlags.Ribbon)), (new Vector3(6, 0, 0), Sys())), Vector3.Zero);
        Assert.Equal(1, f.Drawn);
        Assert.Equal(1, f.Ribbons);
    }

    [Fact]
    public void Nothing_is_drawn_when_there_are_no_particles()
    {
        var f = ParticleDraw.Build(new ParticleSimulator(new FixedRandom()), Vector3.Zero);
        Assert.Empty(f.Batches);
        Assert.Equal(0, f.Drawn);
    }
}
