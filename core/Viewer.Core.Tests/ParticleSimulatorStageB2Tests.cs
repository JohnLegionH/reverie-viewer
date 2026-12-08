// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The second half of the particle simulation: the per-particle motion rules (follow the source, wind, flying to a target, bounce), the adaptive
/// rates every 16 frames, the keep-or-skip rule near the limit, the range check when a particle is put into a group, the groups and the hidden-group
/// update, and region shift and cleanup. Expected values are worked out by hand from the official viewer's llviewerpartsim.cpp (line numbers at each
/// test), with powers of two wherever a boundary matters.
/// </summary>
public class ParticleSimulatorStageB2Tests
{
    private const float Tol = 1e-5f;

    private sealed class SettableRandom : IParticleRandom
    {
        public float Value;
        public int Draws;
        public float NextUnit() { Draws++; return Value; }
    }

    private sealed class Scene : IParticleScene
    {
        public readonly Dictionary<uint, ParticleSourceFrame> Frames = new();
        public readonly Dictionary<Guid, Vector3> Objects = new();
        public Func<ulong, Vector3, Vector3> Wind = (_, _) => Vector3.Zero;
        public Func<Vector3, ulong> Region = _ => 0;
        public Func<Vector3, float, bool> Visible = (_, _) => true;
        public readonly List<ulong> WindRegions = new();
        public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame) => Frames.TryGetValue(localId, out frame);
        public bool TryGetObjectPosition(Guid id, out Vector3 position) => Objects.TryGetValue(id, out position);
        public Vector3 GetWind(ulong regionKey, Vector3 positionAgent) { WindRegions.Add(regionKey); return Wind(regionKey, positionAgent); }
        public ulong GetRegionAt(Vector3 positionAgent) => Region(positionAgent);
        public bool IsGroupVisible(Vector3 center, float radius) => Visible(center, radius);
    }

    private static readonly ParticleCamera Cam = new(Vector3.Zero, 1000f);

    private static ParticleSystemData Sys(
        byte pattern = ParticleFlags.PatternDrop, float rate = 200f, byte count = 1, float speed = 0f, Vector3? accel = null, Guid? target = null,
        uint partFlags = 0, float partMaxAge = 10f, Vector2? scale = null)
        => new(1, ParticleFlags.SystemUseNewAngle, pattern, 0f, 0f, 0f, 0f, rate, 0f, speed, speed, count,
            Vector3.Zero, accel ?? Vector3.Zero, Guid.Empty, target ?? Guid.Empty,
            new ParticleData(partFlags, partMaxAge, new Vector4(1, 1, 1, 1), new Vector4(1, 1, 1, 1),
                scale ?? new Vector2(1, 1), scale ?? new Vector2(1, 1), 0f, 0f,
                ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha));

    private static ParticleSource Src(uint local, ParticleSystemData sys) => new(local, Guid.NewGuid(), Guid.NewGuid(), sys);

    /// <summary>A simulator whose keep-or-skip rule never fires (burst factor 1) over a scripted random source, and a scene with source 1 at the origin.</summary>
    private static (ParticleSimulator Sim, Scene Scene, SettableRandom Rng) Rig(Vector3? at = null, float random = 0f)
    {
        var rng = new SettableRandom { Value = random };
        var sim = new ParticleSimulator(rng) { BurstRate = 1f };
        var scene = new Scene();
        scene.Frames[1] = new ParticleSourceFrame(at ?? Vector3.Zero, Quaternion.Identity, false);
        return (sim, scene, rng);
    }

    private static void Near(Vector3 expected, Vector3 actual, float tol = Tol)
        => Assert.True(Vector3.Distance(expected, actual) <= tol, $"expected {expected} but was {actual}");

    private const float Step = 0.0625f;   // exact in binary; a frame is at most 0.1 s

    // ---- per-particle motion (llviewerpartsim.cpp:276-371) ---------------------------------------------------------------------------

    [Fact]
    public void A_follow_source_particle_keeps_its_offset_from_the_source_as_the_source_moves()
    {
        // 300-304, 367-371: position = source position + stored offset; then the offset is reset to position - source position after the move.
        // Frame 1: made at the source (0,0,0), speed 2 up, dt 1/16: z = 0.125, offset (0,0,0.125). The object then moves to (10,0,0).
        // Frame 2: position = (10,0,0) + (0,0,0.125), then moved by velocity 2: z = 0.25.
        var (sim, scene, _) = Rig();
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, speed: 2f, partFlags: ParticleFlags.FollowSource)));
        sim.Update(Step, Cam, scene);
        Near(new Vector3(0, 0, 0.125f), Assert.Single(sim.Particles).Position);
        scene.Frames[1] = new ParticleSourceFrame(new Vector3(10, 0, 0), Quaternion.Identity, false);
        sim.Update(Step, Cam, scene);
        Near(new Vector3(10, 0, 0.25f), Assert.Single(sim.Particles).Position);
    }

    [Fact]
    public void A_particle_without_the_follow_flag_stays_where_it_was_when_the_source_moves()
    {
        var (sim, scene, _) = Rig();
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, speed: 2f)));
        sim.Update(Step, Cam, scene);
        scene.Frames[1] = new ParticleSourceFrame(new Vector3(10, 0, 0), Quaternion.Identity, false);
        sim.Update(Step, Cam, scene);
        Near(new Vector3(0, 0, 0.25f), Assert.Single(sim.Particles).Position);
    }

    [Fact]
    public void Wind_damps_the_velocity_by_a_tenth_per_second_and_adds_a_tenth_of_the_wind_before_the_move()
    {
        // 312-316: v *= 1 - 0.1*dt; v += 0.1*dt*wind. Speed 2 up, wind (0,10,0), dt 1/16: v = (0, 0.0625, 1.9875), then moved by that.
        var (sim, scene, _) = Rig();
        scene.Wind = (_, _) => new Vector3(0, 10, 0);
        scene.Region = _ => 7;
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, speed: 2f, partFlags: ParticleFlags.Wind)));
        sim.Update(Step, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(0, 0.0625f, 1.9875f), p.Velocity);
        Near(new Vector3(0, 0.0625f * Step, 1.9875f * Step), p.Position);
        Assert.Equal(new ulong[] { 7 }, scene.WindRegions);   // asked of the region the particle's group is in
    }

    [Fact]
    public void A_particle_without_the_wind_flag_does_not_ask_for_the_wind()
    {
        var (sim, scene, _) = Rig();
        scene.Wind = (_, _) => new Vector3(0, 10, 0);
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, speed: 2f)));
        sim.Update(Step, Cam, scene);
        Assert.Empty(scene.WindRegions);
        Near(new Vector3(0, 0, 2f), Assert.Single(sim.Particles).Velocity);
    }

    [Fact]
    public void A_target_position_particle_turns_its_velocity_towards_the_target()
    {
        // 319-334: remaining = maxAge - age = 10; step = clamp(dt/remaining, 0, 0.1) * 5 = 0.00625*5 = 0.03125; delta = (target - position)/remaining = (1,0,0);
        // v = v*(1-step) + step*delta = (0.03125, 0, 0); then moved: x = 0.03125 * 1/16.
        var (sim, scene, _) = Rig();
        var target = Guid.NewGuid();
        scene.Objects[target] = new Vector3(10, 0, 0);
        sim.SetSource(Src(1, Sys(partFlags: ParticleFlags.TargetPosition, target: target)));
        sim.Update(Step, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(0.03125f, 0, 0), p.Velocity);
        Near(new Vector3(0.03125f * Step, 0, 0), p.Position);
    }

    [Fact]
    public void The_target_position_step_is_at_most_a_tenth_before_the_factor_of_five()
    {
        // remaining 0.25 and dt 1/16 give 0.25 > 0.1, clamped to 0.1, times 5 = 0.5. delta = (4,0,0)/0.25 = (16,0,0) (target 4 away); v = 0.5 * (16,0,0) = (8,0,0).
        var (sim, scene, _) = Rig();
        var target = Guid.NewGuid();
        scene.Objects[target] = new Vector3(4, 0, 0);
        sim.SetSource(Src(1, Sys(partFlags: ParticleFlags.TargetPosition, target: target, partMaxAge: 0.25f)));
        sim.Update(Step, Cam, scene);
        Near(new Vector3(8, 0, 0), Assert.Single(sim.Particles).Velocity);
    }

    [Fact]
    public void A_target_linear_particle_is_placed_by_the_fraction_of_its_life_between_source_and_target_and_ignores_acceleration()
    {
        // 337-343: position = source position + frac * (target - source); velocity = (target - source). Max age 1: frac 1/16 then 2/16.
        var (sim, scene, _) = Rig();
        var target = Guid.NewGuid();
        scene.Objects[target] = new Vector3(16, 0, 0);
        sim.SetSource(Src(1, Sys(partFlags: ParticleFlags.TargetLinear, target: target, partMaxAge: 1f, accel: new Vector3(0, 0, -1))));
        sim.Update(Step, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(1, 0, 0), p.Position);
        Near(new Vector3(16, 0, 0), p.Velocity);
        sim.Update(Step, Cam, scene);
        Near(new Vector3(2, 0, 0), p.Position);
        Near(new Vector3(16, 0, 0), p.Velocity);
    }

    [Fact]
    public void A_target_linear_particle_follows_a_source_that_moves()
    {
        var (sim, scene, _) = Rig();
        var target = Guid.NewGuid();
        scene.Objects[target] = new Vector3(16, 0, 0);
        sim.SetSource(Src(1, Sys(partFlags: ParticleFlags.TargetLinear, target: target, partMaxAge: 1f)));
        sim.Update(Step, Cam, scene);
        scene.Frames[1] = new ParticleSourceFrame(new Vector3(0, 8, 0), Quaternion.Identity, false);
        sim.Update(Step, Cam, scene);
        // source (0,8,0), target (16,0,0): delta (16,-8,0); frac 2/16: (2, 8 - 1, 0)
        Near(new Vector3(2, 7, 0), Assert.Single(sim.Particles).Position);
    }

    [Fact]
    public void A_bouncing_particle_below_the_sources_height_is_mirrored_up_and_loses_a_quarter_of_its_speed()
    {
        // 353-363: source at z 10; the particle falls with acceleration -100: z = 10 - 0.5*dt*dt*100 = 10 - 0.1953125, below the source by 0.1953125.
        // z += -2*dz gives 10.1953125; vz = (0 + -100*dt) * -0.75 = -6.25 * -0.75 = 4.6875.
        var (sim, scene, _) = Rig(at: new Vector3(0, 0, 10));
        sim.SetSource(Src(1, Sys(partFlags: ParticleFlags.Bounce, accel: new Vector3(0, 0, -100))));
        sim.Update(Step, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(0, 0, 10.1953125f), p.Position);
        Near(new Vector3(0, 0, 4.6875f), p.Velocity);
    }

    [Fact]
    public void A_bouncing_particle_above_the_sources_height_does_not_bounce()
    {
        var (sim, scene, _) = Rig(at: new Vector3(0, 0, 10));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, speed: 2f, partFlags: ParticleFlags.Bounce)));
        sim.Update(Step, Cam, scene);
        Near(new Vector3(0, 0, 2f), Assert.Single(sim.Particles).Velocity);
    }

    // ---- the adaptive rates every 16 frames (llviewerpartsim.cpp:787-838) -----------------------------------------------------------

    private static ParticleSimulator WithParticles(int count, int limit, out Scene scene, float burstFactor = 1f)
    {
        var rng = new SettableRandom { Value = 0.99f };
        var sim = new ParticleSimulator(rng) { BurstRate = burstFactor, MaxParticleCount = limit };
        scene = new Scene();
        scene.Frames[1] = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
        sim.SetSource(Src(1, Sys(count: (byte)count)));
        return sim;
    }

    [Fact]
    public void The_reference_rate_doubles_every_16th_frame_while_over_seven_eighths_of_the_limit()
    {
        // 787-795: count 9 > 10 * 0.875 and rate 0.0625 < 2: rate *= 2.
        var sim = WithParticles(9, 10, out var scene);
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(9, sim.ParticleCount);
        Assert.Equal(0.125f, sim.RefRate);
    }

    [Fact]
    public void The_reference_rate_halves_every_16th_frame_while_under_half_the_limit_and_above_its_floor()
    {
        // 796-800: count 1 < 100 * 0.5 and rate 0.0625 > 0.03125: rate /= 2.
        var sim = WithParticles(1, 100, out var scene);
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(0.03125f, sim.RefRate);
        sim.Frame = 32;
        sim.Update(Step, Cam, scene);
        Assert.Equal(0.03125f, sim.RefRate);   // at its floor
    }

    [Fact]
    public void The_reference_rate_stops_doubling_at_two_and_does_not_change_between_the_16th_frames()
    {
        var sim = WithParticles(9, 10, out var scene);
        sim.RefRate = 2f;
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(2f, sim.RefRate);
        sim.RefRate = 0.0625f;
        sim.Frame = 17;
        sim.Update(Step, Cam, scene);
        Assert.Equal(0.0625f, sim.RefRate);
    }

    [Fact]
    public void The_frame_counter_advances_by_one_each_frame()
    {
        var sim = WithParticles(1, 100, out var scene);
        sim.Frame = 5;
        sim.Update(Step, Cam, scene);
        Assert.Equal(6u, sim.Frame);
    }

    [Fact]
    public void With_no_particles_the_burst_factor_grows_by_0_00125_every_16th_frame()
    {
        // 833-836
        var sim = new ParticleSimulator(new SettableRandom { Value = 0.99f }) { BurstRate = 0.5f };
        var scene = new Scene();
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(0.5f + 0.00125f, sim.BurstRate);
        sim.Update(Step, Cam, scene);   // frame 17
        Assert.Equal(0.5f + 0.00125f, sim.BurstRate);
    }

    [Fact]
    public void The_burst_factor_moves_half_of_a_step_limited_to_a_tenth_towards_what_fits_the_limit()
    {
        // 817-827: 10 particles, factor 0.5: estimated total 20; new rate = clamp(0.9*100/20, 0, 1) = 1; threshold = min(0.1*max(1, 0.5), 0.1) = 0.1;
        // delta = clamp(1 - 0.5, -0.1, 0.1) = 0.1; factor = 0.5 + 0.5*0.1 = 0.55.
        var sim = WithParticles(10, 100, out var scene, burstFactor: 0.5f);
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(10, sim.ParticleCount);
        Assert.Equal(0.55f, sim.BurstRate, 5);
    }

    [Fact]
    public void The_burst_factor_falls_when_the_count_is_over_the_limit()
    {
        // 200 particles against a limit of 100 and factor 0.5: total 400, new rate 0.9*100/400 = 0.225; threshold = min(0.1*0.5, 0.1) = 0.05;
        // delta = clamp(0.225 - 0.5, -0.05, 0.05) = -0.05; factor = 0.5 - 0.025 = 0.475.
        var sim = WithParticles(200, 1000, out var scene, burstFactor: 0.5f);
        sim.Update(Step, Cam, scene);   // frame 1: emits 200 (draw 0.99 is over the 0.5 skip line)
        Assert.Equal(200, sim.ParticleCount);
        sim.MaxParticleCount = 100;
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(0.475f, sim.BurstRate, 5);
    }

    [Fact]
    public void The_burst_factor_is_zero_at_the_hard_limit_of_8192_particles()
    {
        // 813-816
        var rng = new SettableRandom { Value = 0.99f };
        var sim = new ParticleSimulator(rng) { BurstRate = 1f, MaxParticleCount = 8192 };
        var scene = new Scene();
        for (uint i = 1; i <= 33; i++)
        {
            scene.Frames[i] = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
            sim.SetSource(Src(i, Sys(count: 255)));
        }
        sim.Update(Step, Cam, scene);
        Assert.Equal(8192, sim.ParticleCount);   // 33 * 255 = 8415, stopped at the hard limit
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(0f, sim.BurstRate);
    }

    [Fact]
    public void A_factor_of_zero_with_particles_alive_creeps_up_by_a_ten_millionth()
    {
        // 828-831
        var sim = WithParticles(3, 100, out var scene);
        sim.Update(Step, Cam, scene);
        Assert.Equal(3, sim.ParticleCount);
        sim.BurstRate = 0f;
        sim.Frame = 16;
        sim.Update(Step, Cam, scene);
        Assert.Equal(0.0000001f, sim.BurstRate);
    }

    // ---- shouldAddPart (llviewerpartsim.cpp:528-555) ---------------------------------------------------------------------------------

    [Fact]
    public void A_particle_may_be_added_while_the_count_is_at_or_under_nine_tenths_of_the_limit_and_the_frame_rate_is_fine()
    {
        var sim = WithParticles(9, 10, out var scene);
        sim.Update(Step, Cam, scene);
        Assert.Equal(9, sim.ParticleCount);
        Assert.True(sim.ShouldAddPart());   // 9 is not over 0.9 * 10, no draw needed
    }

    [Fact]
    public void Over_nine_tenths_of_the_limit_a_draw_under_the_scaled_fraction_refuses()
    {
        // count 10 of 10: frac = (1 - 0.9) * (0.9 / (1 - 0.9)) = 0.9. A draw under that refuses, one over it allows.
        var rng = new SettableRandom { Value = 0.99f };
        var sim = new ParticleSimulator(rng) { BurstRate = 1f, MaxParticleCount = 10 };
        var scene = new Scene();
        scene.Frames[1] = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
        sim.SetSource(Src(1, Sys(count: 10)));
        sim.Update(Step, Cam, scene);
        Assert.Equal(10, sim.ParticleCount);
        rng.Value = 0.5f;
        Assert.False(sim.ShouldAddPart());
        rng.Value = 0.95f;
        Assert.True(sim.ShouldAddPart());
    }

    [Fact]
    public void A_particle_is_refused_at_the_hard_limit_without_a_draw_and_under_four_frames_a_second()
    {
        var rng = new SettableRandom { Value = 0.99f };
        var sim = new ParticleSimulator(rng) { BurstRate = 1f, MaxParticleCount = 8192 };
        var scene = new Scene();
        for (uint i = 1; i <= 33; i++)
        {
            scene.Frames[i] = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
            sim.SetSource(Src(i, Sys(count: 255)));
        }
        sim.Update(Step, Cam, scene);
        int draws = rng.Draws;
        Assert.False(sim.ShouldAddPart());
        Assert.Equal(draws, rng.Draws);

        var sim2 = WithParticles(1, 100, out var scene2);
        sim2.Update(Step, Cam, scene2);
        sim2.FpsClamped = 3.99f;
        Assert.False(sim2.ShouldAddPart());
        sim2.FpsClamped = 4f;
        Assert.True(sim2.ShouldAddPart());
    }

    // ---- put: the range check and the groups (llviewerpartsim.cpp:572-627, 223-273) ---------------------------------------------------

    private static ParticleCamera FarCam(Vector3 at) => new(at, 1000f);

    [Fact]
    public void A_particle_further_than_a_million_metres_from_the_origin_is_dropped_and_one_at_a_million_is_kept()
    {
        // 574-582: dropped when the squared length is over 1e6*1e6.
        var (sim, scene, _) = Rig(at: new Vector3(1000001f, 0, 0));
        sim.SetSource(Src(1, Sys()));
        sim.Update(Step, FarCam(new Vector3(1000001f, 0, 0)), scene);
        Assert.Equal(0, sim.ParticleCount);
        Assert.Empty(sim.Particles);

        var (sim2, scene2, _) = Rig(at: new Vector3(1000000f, 0, 0));
        sim2.SetSource(Src(1, Sys()));
        sim2.Update(Step, FarCam(new Vector3(1000000f, 0, 0)), scene2);
        Assert.Equal(1, sim2.ParticleCount);
    }

    [Fact]
    public void A_particle_that_is_not_finite_is_dropped()
    {
        var (sim, scene, _) = Rig(at: new Vector3(float.NaN, 0, 0));
        sim.SetSource(Src(1, Sys(count: 3)));
        sim.Update(Step, Cam, scene);
        Assert.Equal(0, sim.ParticleCount);
    }

    [Fact]
    public void A_ribbon_particle_dropped_by_the_range_check_leaves_no_link_behind()
    {
        // the dropped particle's destructor runs (88-110): the next ribbon particle has no child to chain to
        var (sim, scene, _) = Rig(at: new Vector3(2e6f, 0, 0));
        sim.SetSource(Src(1, Sys(partFlags: ParticleFlags.Ribbon, count: 2)));
        sim.Update(Step, FarCam(new Vector3(2e6f, 0, 0)), scene);
        Assert.Empty(sim.Particles);
        Assert.Equal(0, sim.ParticleCount);
    }

    [Fact]
    public void Particles_near_each_other_share_a_group_and_a_far_one_makes_a_new_group()
    {
        // 586, 68-73, 223-247: camera at the origin, sources 100 m away: desired size = 100/4 = 25, box radius = sqrt(3) * 25 * 0.5 = 21.65.
        var rng = new SettableRandom();
        var sim = new ParticleSimulator(rng) { BurstRate = 1f };
        var scene = new Scene();
        foreach (var (id, x) in new[] { (1u, 0f), (2u, 10f), (3u, 50f) })
        {
            scene.Frames[id] = new ParticleSourceFrame(new Vector3(x, 0, 100), Quaternion.Identity, false);
            sim.SetSource(Src(id, Sys()));
        }
        sim.Update(Step, Cam, scene);
        Assert.Equal(3, sim.ParticleCount);
        Assert.Equal(2, sim.GroupCount);
    }

    [Fact]
    public void A_hud_particle_does_not_go_into_a_group_that_is_not_a_hud_group()
    {
        // 252-255
        var rng = new SettableRandom();
        var sim = new ParticleSimulator(rng) { BurstRate = 1f };
        var scene = new Scene();
        scene.Frames[1] = new ParticleSourceFrame(new Vector3(0, 0, 100), Quaternion.Identity, false);
        scene.Frames[2] = new ParticleSourceFrame(new Vector3(0, 0, 100), Quaternion.Identity, true);
        sim.SetSource(Src(1, Sys()));
        sim.SetSource(Src(2, Sys()));
        sim.Update(Step, Cam, scene);
        Assert.Equal(2, sim.ParticleCount);
        Assert.Equal(2, sim.GroupCount);
    }

    [Fact]
    public void Particles_with_unequal_sides_or_that_turn_to_their_velocity_do_not_share_a_group_with_uniform_ones()
    {
        // 257-262
        var rng = new SettableRandom();
        var sim = new ParticleSimulator(rng) { BurstRate = 1f };
        var scene = new Scene();
        for (uint i = 1; i <= 3; i++)
            scene.Frames[i] = new ParticleSourceFrame(new Vector3(0, 0, 100), Quaternion.Identity, false);
        sim.SetSource(Src(1, Sys()));
        sim.SetSource(Src(2, Sys(scale: new Vector2(1, 2))));
        sim.SetSource(Src(3, Sys(partFlags: ParticleFlags.FollowVelocity)));
        sim.Update(Step, Cam, scene);
        Assert.Equal(3, sim.ParticleCount);
        Assert.Equal(2, sim.GroupCount);   // the uniform one alone, and the two that are not uniform together
    }

    [Fact]
    public void A_group_with_no_particles_left_is_removed()
    {
        // 773-779
        var (sim, scene, _) = Rig();
        sim.SetSource(Src(1, Sys(partMaxAge: 0.0625f)));
        sim.Update(Step, Cam, scene);   // made and stepped: age 1/16, not over 1/16
        Assert.Equal(1, sim.GroupCount);
        sim.RemoveSource(1);
        sim.Update(Step, Cam, scene);   // age 2/16 > 1/16: dies
        Assert.Equal(0, sim.ParticleCount);
        Assert.Equal(0, sim.GroupCount);
    }

    [Fact]
    public void A_particle_that_leaves_its_groups_box_moves_to_another_group_and_the_count_stays()
    {
        // 408-417: speed 100 up; the box is a few metres across (camera 3 m away: desired size 0.75 -> radius 0.65), so the first step leaves it.
        var (sim, scene, _) = Rig(at: new Vector3(0, 0, 3));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, speed: 100f)));
        sim.Update(Step, Cam, scene);
        Assert.Equal(1, sim.ParticleCount);
        Assert.Equal(1, sim.GroupCount);
        Near(new Vector3(0, 0, 3 + 100 * Step), Assert.Single(sim.Particles).Position);
    }

    // ---- hidden groups (llviewerpartsim.cpp:750-786, 292) ---------------------------------------------------------------------------

    [Fact]
    public void A_group_that_is_not_visible_is_stepped_every_eighth_frame_with_eight_times_the_step_plus_the_time_it_skipped()
    {
        // group id 1; visirate 8; stepped when (frame + 1) % 8 == 0, so at frame 7. Frames 1..6 skip: skipped time = 6/16 = 0.375.
        // The step is lastdt = 8 * 1/16 = 0.5 plus the skipped 0.375 minus the particle's skip offset (0 for a particle made at the first frame): 0.875.
        var (sim, scene, _) = Rig();
        scene.Visible = (_, _) => false;
        sim.SetSource(Src(1, Sys()));
        for (int f = 1; f <= 6; f++)
        {
            sim.Update(Step, Cam, scene);
            Assert.Equal(0f, Assert.Single(sim.Particles).Age);
        }
        sim.Update(Step, Cam, scene);
        Assert.Equal(0.875f, Assert.Single(sim.Particles).Age);
        sim.Update(Step, Cam, scene);   // frame 8: skipped again
        Assert.Equal(0.875f, Assert.Single(sim.Particles).Age);
    }

    [Fact]
    public void A_visible_group_is_stepped_every_frame()
    {
        var (sim, scene, _) = Rig();
        sim.SetSource(Src(1, Sys()));
        for (int f = 1; f <= 3; f++)
            sim.Update(Step, Cam, scene);
        Assert.Equal(3 * Step, Assert.Single(sim.Particles).Age);
    }

    // ---- region shift and cleanup (llviewerpartsim.cpp:639-657, 856-868) -------------------------------------------------------------

    [Fact]
    public void A_region_shift_moves_every_source_target_and_particle_by_the_offset()
    {
        var (sim, scene, _) = Rig(at: new Vector3(1, 2, 3));
        sim.SetSource(Src(1, Sys()));
        sim.Update(Step, Cam, scene);
        var p = Assert.Single(sim.Particles);
        var s = Assert.Single(sim.Sources);
        sim.Shift(new Vector3(100, 0, -5));
        Near(new Vector3(101, 2, -2), p.Position);
        Near(new Vector3(101, 2, -2), s.Position);
        Near(new Vector3(101, 2, -2), s.TargetPosition);   // no target: the source's own place
        Assert.Equal(1, sim.ParticleCount);
        Assert.Equal(1, sim.GroupCount);
    }

    [Fact]
    public void Cleaning_up_a_region_removes_the_particles_in_its_groups_and_no_others()
    {
        var rng = new SettableRandom();
        var sim = new ParticleSimulator(rng) { BurstRate = 1f };
        var scene = new Scene { Region = pos => pos.X < 1000 ? 1ul : 2ul };
        var wide = new ParticleCamera(Vector3.Zero, 1e6f);
        scene.Frames[1] = new ParticleSourceFrame(new Vector3(0, 0, 0), Quaternion.Identity, false);
        scene.Frames[2] = new ParticleSourceFrame(new Vector3(5000, 0, 0), Quaternion.Identity, false);
        sim.SetSource(Src(1, Sys(count: 2)));
        sim.SetSource(Src(2, Sys(count: 3)));
        sim.Update(Step, wide, scene);
        Assert.Equal(5, sim.ParticleCount);
        Assert.Equal(2, sim.GroupCount);
        sim.CleanupRegion(2);
        Assert.Equal(2, sim.ParticleCount);
        Assert.Equal(1, sim.GroupCount);
        Assert.All(sim.Particles, p => Assert.Equal(1u, p.SourceLocalId));
        Assert.Equal(2, sim.SourceCount);   // sources are not touched
    }
}
