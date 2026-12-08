// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The particle simulator: when a source emits, what each pattern emits, how long sources and particles live, and the part of the per-particle
/// step this stage covers. Expected values are worked out by hand from the official viewer's formulas (llviewerpartsource.cpp
/// LLViewerPartSourceScript::update 130-442, llviewerpartsim.cpp updateParticles 276-442 and updateSimulation 661-807), with numbers chosen to
/// be exact in binary floating point (powers of two) wherever a boundary matters. A scripted random source feeds the exact draws the official
/// code would make, in its order.
/// </summary>
public class ParticleSimulatorTests
{
    private const float Tol = 1e-5f;

    // ---- helpers -------------------------------------------------------------------------------------------------------------------

    /// <summary>Returns the scripted values in order, then the fallback; with no fallback an overrun is a test error.</summary>
    private sealed class ScriptedRandom(float? fallback, params float[] values) : IParticleRandom
    {
        private readonly Queue<float> _q = new(values);
        public int Consumed { get; private set; }
        public int Remaining => _q.Count;
        public float NextUnit()
        {
            Consumed++;
            if (_q.Count > 0) return _q.Dequeue();
            return fallback ?? throw new InvalidOperationException("the scripted random source ran out");
        }
    }

    private sealed class FakeScene : IParticleScene
    {
        public readonly Dictionary<uint, ParticleSourceFrame> Frames = new();
        public readonly Dictionary<Guid, Vector3> Objects = new();
        public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame) => Frames.TryGetValue(localId, out frame);
        public bool TryGetObjectPosition(Guid id, out Vector3 position) => Objects.TryGetValue(id, out position);
    }

    private sealed class RecordingGate : IParticleGate
    {
        public readonly List<uint> Updated = new();
        public bool Create = true, Update = true;
        public bool MayCreate(ParticleSource source) => Create;
        public bool MayUpdate(ParticleSource source) { Updated.Add(source.LocalId); return Update; }
    }

    private static readonly ParticleCamera Cam = new(Vector3.Zero, 1000f);

    private static ParticleSystemData Sys(
        byte pattern = ParticleFlags.PatternDrop, float rate = 0.25f, byte count = 1, float maxAge = 0f, float startAge = 0f,
        float inner = 0f, float outer = 0f, float radius = 0f, float speedMin = 0f, float speedMax = 0f, uint sysFlags = 0,
        Vector3? angVel = null, Vector3? accel = null, Guid? target = null,
        uint partFlags = 0, float partMaxAge = 10f, Vector4? startColor = null, Vector4? endColor = null,
        Vector2? startScale = null, Vector2? endScale = null, float startGlow = 0f, float endGlow = 0f)
        => new(1, sysFlags, pattern, maxAge, startAge, inner, outer, rate, radius, speedMin, speedMax, count,
            angVel ?? Vector3.Zero, accel ?? Vector3.Zero, Guid.Empty, target ?? Guid.Empty,
            new ParticleData(partFlags, partMaxAge, startColor ?? new Vector4(1, 1, 1, 1), endColor ?? new Vector4(1, 1, 1, 1),
                startScale ?? new Vector2(1, 1), endScale ?? new Vector2(1, 1), startGlow, endGlow,
                ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha));

    private static ParticleSource Src(uint local, ParticleSystemData sys, Guid? owner = null)
        => new(local, Guid.NewGuid(), owner ?? Guid.NewGuid(), sys);

    /// <summary>A simulator whose per-particle skip rule never fires (the burst rate factor 1 gives a threshold of 0), a scene with the source at the origin.</summary>
    private static (ParticleSimulator Sim, FakeScene Scene) Rig(IParticleRandom rng, uint local = 1, Vector3? at = null, Quaternion? rot = null, bool hud = false)
    {
        var sim = new ParticleSimulator(rng) { BurstRate = 1f };
        var scene = new FakeScene();
        scene.Frames[local] = new ParticleSourceFrame(at ?? Vector3.Zero, rot ?? Quaternion.Identity, hud);
        return (sim, scene);
    }

    private static void Near(Vector3 expected, Vector3 actual, float tol = Tol)
        => Assert.True(Vector3.Distance(expected, actual) <= tol, $"expected {expected} but was {actual}");

    private static void Near(Vector4 expected, Vector4 actual, float tol = Tol)
        => Assert.True((expected - actual).Length() <= tol, $"expected {expected} but was {actual}");

    // ---- emission timing and burst count -------------------------------------------------------------------------------------------

    [Fact]
    public void The_first_update_emits_one_burst_even_when_less_time_than_the_burst_rate_has_passed()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 1f, count: 3)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(3, sim.ParticleCount);
        sim.StepSources(0.25f, Cam, scene);   // 0.25 s since that burst is under the 1 s rate
        Assert.Equal(3, sim.ParticleCount);
    }

    [Fact]
    public void Time_since_the_last_burst_adds_up_until_it_passes_the_burst_rate()
    {
        // rate 0.25, frames of 0.1 s: a burst on the first frame, then when 0.3 s have gone by (frame 4), then again at frame 7.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.25f)));
        var counts = new List<int>();
        for (int i = 0; i < 7; i++) { sim.Update(0.1f, Cam, scene); counts.Add(sim.ParticleCount); }
        Assert.Equal(new[] { 1, 1, 1, 2, 2, 2, 3 }, counts);
    }

    [Fact]
    public void A_burst_needs_strictly_more_than_the_burst_rate_to_have_passed()
    {
        // rate 0.125, frames of 0.125 s (exact): frame 1 is the first run, frame 2 has exactly 0.125 s behind it (no burst), frame 3 has 0.25.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.125f)));
        var counts = new List<int>();
        for (int i = 0; i < 3; i++) { sim.StepSources(0.125f, Cam, scene); counts.Add(sim.ParticleCount); }
        Assert.Equal(new[] { 1, 1, 2 }, counts);
    }

    [Fact]
    public void A_long_update_runs_several_bursts_and_no_more_than_ten_burst_rates_or_one_second_of_them()
    {
        // rate 0.25: the cap is max(1, 10*0.25) = 2.5 s. After the first burst a 5 s update has 5.0 s behind it, cut to 2.5: bursts while the
        // remainder is over 0.25: 2.5, 2.25 ... 0.5, which is 9 bursts.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.25f)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.ParticleCount);
        sim.StepSources(5f, Cam, scene);
        Assert.Equal(1 + 9, sim.ParticleCount);
    }

    [Fact]
    public void A_burst_rate_under_a_tenth_of_a_second_keeps_the_one_second_floor_of_the_cap()
    {
        // rate 0.0625: max(1, 0.625) = 1 s. After the first burst a 3 s update is cut to 1 s: remainders 1, 0.9375 ... down to over 0.0625: 15 bursts.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.0625f)));
        sim.StepSources(0.0625f, Cam, scene);
        sim.StepSources(3f, Cam, scene);
        Assert.Equal(1 + 15, sim.ParticleCount);
    }

    [Fact]
    public void Each_burst_emits_the_systems_part_count()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(count: 7)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(7, sim.ParticleCount);
        Assert.All(sim.Particles, p => Assert.Equal(1u, p.SourceLocalId));
    }

    [Fact]
    public void A_frame_longer_than_a_tenth_of_a_second_steps_a_tenth()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys()));
        sim.Update(1f, Cam, scene);
        Assert.Equal(0.1f, Assert.Single(sim.Particles).Age);
        Assert.Equal(0.1f, Assert.Single(sim.Sources).LastUpdateTime);
    }

    // ---- source lifetime -------------------------------------------------------------------------------------------------------------

    [Fact]
    public void A_source_dies_when_its_start_age_plus_its_clock_plus_the_time_since_its_last_burst_passes_its_max_age()
    {
        // MaxAge 1, rate 0.25, frames of 0.25: frame 1 (first run): 0+0.25+0.25 = 0.5, burst. Frame 2: 0.5+0.25 = 0.75, no burst.
        // Frame 3: 0.75 + 0.5 = 1.25 > 1: dead, with no burst. The check counts the pending time a second time, so it dies at 0.75 s, not 1 s.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.25f, maxAge: 1f)));
        sim.StepSources(0.25f, Cam, scene);
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.SourceCount);
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(0, sim.SourceCount);
        Assert.Equal(1, sim.ParticleCount);   // the particles it made stay until their own age is up
    }

    [Fact]
    public void The_start_age_counts_towards_the_sources_max_age()
    {
        // StartAge 0.5, MaxAge 1: frame 1: 0.5+0.25+0.25 = 1.0, not over 1, burst. Frame 2: 0.5+0.5+0.25 = 1.25: dead.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.25f, maxAge: 1f, startAge: 0.5f)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.ParticleCount);
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(0, sim.SourceCount);
    }

    [Fact]
    public void A_source_with_max_age_zero_never_dies_of_age()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.25f, maxAge: 0f, startAge: 200f)));
        for (int i = 0; i < 100; i++) sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.SourceCount);
    }

    [Fact]
    public void A_changed_max_age_or_start_age_restarts_the_clock_but_an_identical_update_or_a_zero_max_age_does_not()
    {
        var a = Sys(rate: 0.25f, maxAge: 2f);
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, a));
        sim.StepSources(0.25f, Cam, scene);       // first run: burst
        sim.SetSource(Src(1, a with { Crc = 9 }));  // same ages: no restart
        sim.StepSources(0.25f, Cam, scene);       // 0.25 s since the burst, not over the rate: no burst
        Assert.Equal(1, sim.ParticleCount);
        sim.SetSource(Src(1, a with { MaxAge = 3f }));   // max age changed: clocks restart
        Assert.Equal(0f, sim.Sources[0].LastUpdateTime);
        sim.StepSources(0.25f, Cam, scene);       // first run again: burst
        Assert.Equal(2, sim.ParticleCount);
        sim.SetSource(Src(1, a with { MaxAge = 3f, StartAge = 1f }));   // start age changed (max age not zero): restart
        Assert.Equal(0f, sim.Sources[0].LastUpdateTime);
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(3, sim.ParticleCount);

        // with a max age of zero a changed start age restarts nothing
        var (sim2, scene2) = Rig(new ScriptedRandom(0f));
        sim2.SetSource(Src(1, Sys(rate: 0.25f, maxAge: 0f)));
        sim2.StepSources(0.25f, Cam, scene2);
        sim2.SetSource(Src(1, Sys(rate: 0.25f, maxAge: 0f, startAge: 1f)));
        sim2.StepSources(0.25f, Cam, scene2);
        Assert.Equal(1, sim2.ParticleCount);
    }

    [Fact]
    public void A_removed_source_stops_emitting_and_its_particles_stay()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.25f, count: 2)));
        sim.StepSources(0.25f, Cam, scene);
        sim.RemoveSource(1);
        sim.StepSources(0.5f, Cam, scene);
        Assert.Equal(0, sim.SourceCount);
        Assert.Equal(2, sim.ParticleCount);
    }

    [Fact]
    public void A_removed_source_that_comes_back_starts_from_a_new_clock()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 0.25f)));
        sim.StepSources(0.25f, Cam, scene);
        sim.RemoveSource(1);
        sim.SetSource(Src(1, Sys(rate: 0.25f)));
        sim.StepSources(0.25f, Cam, scene);   // the dead source is taken out of the list; the pass is as long as the list was, so the new one is not reached
        Assert.Equal(1, sim.ParticleCount);   // (llviewerpartsim.cpp:737-747: the source after an erased one waits a frame)
        sim.StepSources(0.25f, Cam, scene);   // a new source's first run
        Assert.Equal(2, sim.ParticleCount);
    }

    // ---- patterns ------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Drop_emits_at_the_source_with_no_velocity_whatever_the_speed_and_radius()
    {
        var rng = new ScriptedRandom(null, 0.9f);
        var (sim, scene) = Rig(rng, at: new Vector3(1, 2, 3));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternDrop, radius: 3f, speedMin: 5f, speedMax: 5f)));
        sim.StepSources(0.25f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(1, 2, 3), p.Position);
        Near(Vector3.Zero, p.Velocity);
        Assert.Equal(0, rng.Remaining);
        Assert.Equal(1, rng.Consumed);   // only the keep-or-skip draw
    }

    [Fact]
    public void A_pattern_with_the_drop_bit_is_a_drop_even_when_another_bit_is_set()
    {
        var rng = new ScriptedRandom(null, 0.9f);
        var (sim, scene) = Rig(rng);
        sim.SetSource(Src(1, Sys((byte)(ParticleFlags.PatternDrop | ParticleFlags.PatternExplode), radius: 2f, speedMin: 1f, speedMax: 3f)));
        sim.StepSources(0.25f, Cam, scene);
        Near(Vector3.Zero, Assert.Single(sim.Particles).Velocity);
        Assert.Equal(1, rng.Consumed);
    }

    [Fact]
    public void Explode_puts_the_particle_on_the_burst_radius_along_a_random_direction_with_a_speed_in_range()
    {
        // draws: keep 0.9; x = 2*0.75-1 = 0.5, y = 2*0.5-1 = 0, z = 0: length squared 0.25 is in [0.01, 1]; direction (1,0,0);
        // speed = 1 + 0.25*(3-1) = 1.5; position = source + 2 * direction.
        var rng = new ScriptedRandom(null, 0.9f, 0.75f, 0.5f, 0.5f, 0.25f);
        var (sim, scene) = Rig(rng, at: new Vector3(1, 2, 3));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternExplode, radius: 2f, speedMin: 1f, speedMax: 3f)));
        sim.StepSources(0.25f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(3, 2, 3), p.Position);
        Near(new Vector3(1.5f, 0, 0), p.Velocity);
        Assert.Equal(0, rng.Remaining);
    }

    [Fact]
    public void Explode_draws_again_when_the_direction_is_outside_the_unit_ball_or_too_short()
    {
        // first triple (0.98, 0.98, 0.98): length squared 2.88 > 1, drawn again; second (0, 0, 0): under 0.01, drawn again; third (0, 0, 0.5):
        // length squared 0.25, taken. Direction (0, 0, 1), speed 2 + 0*(4-2) = 2, position source + 1 * direction.
        var rng = new ScriptedRandom(null, 0.9f, 0.99f, 0.99f, 0.99f, 0.5f, 0.5f, 0.5f, 0.5f, 0.5f, 0.75f, 0f);
        var (sim, scene) = Rig(rng);
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternExplode, radius: 1f, speedMin: 2f, speedMax: 4f)));
        sim.StepSources(0.25f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(0f, 0f, 1f), p.Position, 1e-4f);
        Near(new Vector3(0f, 0f, 2f), p.Velocity, 1e-4f);
        Assert.Equal(0, rng.Remaining);
    }

    [Fact]
    public void Angle_emits_in_a_flat_fan_in_the_sources_y_z_plane_between_the_inner_and_outer_angle()
    {
        // new angle maths so the deprecated extra turn is off. Every direction has x = 0, and its angle from +Z is within [inner, outer].
        var (sim, scene) = Rig(new SeededParticleRandom(7));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, rate: 0.25f, count: 100, inner: 0.25f, outer: 1f, speedMin: 1f, speedMax: 1f,
            sysFlags: ParticleFlags.SystemUseNewAngle)));
        for (int i = 0; i < 5; i++) sim.StepSources(0.5f, Cam, scene);
        Assert.Equal(500, sim.ParticleCount);
        bool leftSeen = false, rightSeen = false;
        foreach (var p in sim.Particles)
        {
            Assert.Equal(0f, p.Velocity.X);
            float angle = MathF.Atan2(p.Velocity.Y, p.Velocity.Z);
            Assert.InRange(MathF.Abs(angle), 0.25f - 1e-4f, 1f + 1e-4f);
            leftSeen |= p.Velocity.Y > 0; rightSeen |= p.Velocity.Y < 0;
            Assert.Equal(1f, p.Velocity.Length(), 4);
        }
        Assert.True(leftSeen && rightSeen, "both sides of the fan are used");
    }

    [Fact]
    public void Angle_with_the_new_angle_flag_points_along_the_rotated_axis_and_without_it_turns_a_further_outer_angle()
    {
        // draws: keep 0.9, angle 0*(outer-inner)=0 so angle = inner = pi/2, side 0.25 (< 0.5: negative), speed 0. Rotated about X by -pi/2:
        // (0,0,1) -> (0, 1, 0). Source rotated 90 degrees about Z: (0,1,0) -> (-1, 0, 0).
        float half = MathF.PI / 2;
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, half);
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.9f, 0f, 0.25f, 0f), rot: turned);
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, inner: half, outer: half, speedMin: 1f, speedMax: 1f, sysFlags: ParticleFlags.SystemUseNewAngle)));
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(-1, 0, 0), Assert.Single(sim.Particles).Velocity);

        // deprecated maths: a further turn about X by the outer angle (pi/2): (0,1,0) -> (0,0,1), which the source's Z turn leaves alone.
        var (sim2, scene2) = Rig(new ScriptedRandom(null, 0.9f, 0f, 0.25f, 0f), rot: turned);
        sim2.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, inner: half, outer: half, speedMin: 1f, speedMax: 1f)));
        sim2.StepSources(0.25f, Cam, scene2);
        Near(new Vector3(0, 0, 1), Assert.Single(sim2.Particles).Velocity);
    }

    [Fact]
    public void Angle_cone_turns_the_fan_about_the_z_axis_by_a_random_angle()
    {
        // draws: keep 0.9, angle 0 (inner = outer = 0.5), side 0.75 (positive), cone 0.125*4pi = pi/2, speed 0.
        // X turn by +0.5: (0, -sin 0.5, cos 0.5); Z turn by pi/2 sends (x, y) to (-y, x): (sin 0.5, 0, cos 0.5).
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.9f, 0f, 0.75f, 0.125f, 0f));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngleCone, inner: 0.5f, outer: 0.5f, speedMin: 1f, speedMax: 1f, sysFlags: ParticleFlags.SystemUseNewAngle)));
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(MathF.Sin(0.5f), 0f, MathF.Cos(0.5f)), Assert.Single(sim.Particles).Velocity);
    }

    [Fact]
    public void Angle_cone_leaves_the_cone_not_the_flat_fan_and_keeps_the_polar_angle_in_range()
    {
        var (sim, scene) = Rig(new SeededParticleRandom(11));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngleCone, rate: 0.25f, count: 100, inner: 0.25f, outer: 1f, speedMin: 1f, speedMax: 1f,
            sysFlags: ParticleFlags.SystemUseNewAngle)));
        for (int i = 0; i < 5; i++) sim.StepSources(0.5f, Cam, scene);
        Assert.Contains(sim.Particles, p => MathF.Abs(p.Velocity.X) > 0.1f);
        foreach (var p in sim.Particles)
            Assert.InRange(MathF.Acos(Math.Clamp(p.Velocity.Z, -1f, 1f)), 0.25f - 1e-3f, 1f + 1e-3f);
    }

    [Fact]
    public void Angle_cone_empty_has_no_branch_of_its_own_so_it_drops_at_the_source_with_no_velocity()
    {
        var rng = new ScriptedRandom(null, 0.9f);
        var (sim, scene) = Rig(rng, at: new Vector3(4, 5, 6));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngleConeEmpty, radius: 2f, inner: 0.25f, outer: 1f, speedMin: 3f, speedMax: 3f)));
        sim.StepSources(0.25f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(4, 5, 6), p.Position);
        Near(Vector3.Zero, p.Velocity);
        Assert.Equal(0, rng.Remaining);
    }

    [Fact]
    public void An_unknown_pattern_drops_at_the_source_too()
    {
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.9f), at: new Vector3(1, 1, 1));
        sim.SetSource(Src(1, Sys(0x40, radius: 2f, speedMin: 3f, speedMax: 3f)));
        sim.StepSources(0.25f, Cam, scene);
        Near(Vector3.Zero, Assert.Single(sim.Particles).Velocity);
    }

    [Fact]
    public void The_angular_velocity_turns_the_emission_by_the_frame_time_times_its_length_each_burst_and_zero_resets_it()
    {
        // pattern angle (inner = outer = 0, new angle): direction (0,0,1), speed 2. Every draw is 0. Angular velocity (1,0,0) with frames of
        // 0.25 s: the emission turns 0.25 rad about X per burst: (0,0,1) -> (0, -sin t, cos t).
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        var s = Sys(ParticleFlags.PatternAngle, rate: 0.125f, speedMin: 2f, speedMax: 2f, sysFlags: ParticleFlags.SystemUseNewAngle, angVel: new Vector3(1, 0, 0));
        sim.SetSource(Src(1, s));
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(0, -2 * MathF.Sin(0.25f), 2 * MathF.Cos(0.25f)), sim.Particles[0].Velocity);
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(0, -2 * MathF.Sin(0.5f), 2 * MathF.Cos(0.5f)), sim.Particles[1].Velocity);
        // the angular velocity goes: the rotation is reset to none and emission goes straight again
        sim.SetSource(Src(1, s with { AngularVelocity = Vector3.Zero }));
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(0, 0, 2), sim.Particles[2].Velocity);
        Assert.Equal(Quaternion.Identity, sim.Sources[0].Rotation);
    }

    [Fact]
    public void The_angle_turned_is_the_frame_time_times_the_length_of_the_angular_velocity_about_its_own_axis()
    {
        // angular velocity (0, 2, 0), frame 0.25: 0.5 rad about Y: (0,0,1) -> (sin 0.5, 0, cos 0.5), speed 2.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, rate: 0.125f, speedMin: 2f, speedMax: 2f, sysFlags: ParticleFlags.SystemUseNewAngle, angVel: new Vector3(0, 2, 0))));
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(2 * MathF.Sin(0.5f), 0, 2 * MathF.Cos(0.5f)), Assert.Single(sim.Particles).Velocity);
    }

    [Fact]
    public void The_sources_own_rotation_is_applied_before_the_angular_velocity_turn()
    {
        // direction (0,1,0) after the angle turn (as in the test above), the source's Z quarter turn gives (-1,0,0), then the angular
        // velocity (0,1,0) turn of 0.25 rad about Y: x' = x cos t + z sin t = -cos t, z' = -x sin t + z cos t = sin t.
        float half = MathF.PI / 2;
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.9f, 0f, 0.25f, 0f), rot: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, half));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, inner: half, outer: half, speedMin: 1f, speedMax: 1f, sysFlags: ParticleFlags.SystemUseNewAngle,
            angVel: new Vector3(0, 1, 0))));
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(-MathF.Cos(0.25f), 0, MathF.Sin(0.25f)), Assert.Single(sim.Particles).Velocity);
    }

    [Fact]
    public void Follow_source_and_linear_target_set_the_burst_radius_to_zero_after_the_first_particle()
    {
        // ANGLE, direction (0,0,1), radius 2: the first particle is at (0,0,2), then the stored radius is zero for the rest (and for later bursts).
        foreach (uint flag in new[] { ParticleFlags.FollowSource, ParticleFlags.TargetLinear })
        {
            var (sim, scene) = Rig(new ScriptedRandom(0f));
            sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, rate: 0.125f, count: 3, radius: 2f, sysFlags: ParticleFlags.SystemUseNewAngle, partFlags: flag)));
            sim.StepSources(0.25f, Cam, scene);
            Near(new Vector3(0, 0, 2), sim.Particles[0].Position);
            Near(Vector3.Zero, sim.Particles[1].Position);
            Near(Vector3.Zero, sim.Particles[2].Position);
            Assert.Equal(0f, sim.Sources[0].System.BurstRadius);
            sim.StepSources(0.25f, Cam, scene);
            Near(Vector3.Zero, sim.Particles[3].Position);
        }
        // without those flags the radius stays
        var (plain, plainScene) = Rig(new ScriptedRandom(0f));
        plain.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, count: 3, radius: 2f, sysFlags: ParticleFlags.SystemUseNewAngle)));
        plain.StepSources(0.25f, Cam, plainScene);
        Assert.All(plain.Particles, p => Near(new Vector3(0, 0, 2), p.Position));
        Assert.Equal(2f, plain.Sources[0].System.BurstRadius);
    }

    [Fact]
    public void A_source_that_arrives_again_gets_its_burst_radius_back_from_the_new_block()
    {
        var s = Sys(ParticleFlags.PatternAngle, count: 2, radius: 2f, sysFlags: ParticleFlags.SystemUseNewAngle, partFlags: ParticleFlags.FollowSource);
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, s));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(0f, sim.Sources[0].System.BurstRadius);
        sim.SetSource(Src(1, s with { Crc = 5 }));
        Assert.Equal(2f, sim.Sources[0].System.BurstRadius);
    }

    // ---- what a particle is made with --------------------------------------------------------------------------------------------------

    [Fact]
    public void A_new_particle_copies_the_systems_particle_template()
    {
        var accel = new Vector3(0, 0, -1);
        var sys = Sys(ParticleFlags.PatternDrop, accel: accel, partFlags: ParticleFlags.InterpColor | ParticleFlags.Emissive, partMaxAge: 7f,
            startColor: new Vector4(1, 0, 0, 1), endColor: new Vector4(0, 0, 1, 0), startScale: new Vector2(2, 4), endScale: new Vector2(4, 8),
            startGlow: 0.2f, endGlow: 1f);
        sys = sys with { Part = sys.Part with { BlendSource = 0, BlendDest = 1 } };
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, sys));
        sim.StepSources(0.25f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Assert.Equal(ParticleFlags.InterpColor | ParticleFlags.Emissive, p.Flags);
        Assert.Equal(7f, p.MaxAge);
        Assert.Equal(0f, p.Age);
        Near(new Vector4(1, 0, 0, 1), p.Color);
        Near(new Vector4(1, 0, 0, 1), p.StartColor);
        Near(new Vector4(0, 0, 1, 0), p.EndColor);
        Assert.Equal(new Vector2(2, 4), p.Scale);
        Assert.Equal(new Vector2(4, 8), p.EndScale);
        Assert.Equal(accel, p.Accel);
        Assert.Equal((byte)0, p.BlendSource);
        Assert.Equal((byte)1, p.BlendDest);
        Assert.Equal((byte)51, p.Glow);   // round(0.2 * 255)
    }

    [Fact]
    public void A_particle_from_a_hud_attachment_carries_the_hud_flag_and_loses_it_when_the_object_is_gone()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f), at: new Vector3(1, 2, 3), hud: true);
        sim.SetSource(Src(1, Sys(rate: 0.125f, partFlags: ParticleFlags.Emissive)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(ParticleFlags.Emissive | 0x40000000u, sim.Particles[0].Flags);
        scene.Frames.Clear();   // the object is gone: the source keeps its last place but is no longer a hud attachment
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(ParticleFlags.Emissive, sim.Particles[1].Flags);
        Near(new Vector3(1, 2, 3), sim.Particles[1].Position);
        Assert.False(sim.Sources[0].HasObject);
    }

    [Fact]
    public void Once_the_object_is_gone_its_rotation_no_longer_turns_the_emission()
    {
        float half = MathF.PI / 2;
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.9f, 0f, 0.25f, 0f, 0.9f, 0f, 0.25f, 0f), at: new Vector3(1, 2, 3),
            rot: Quaternion.CreateFromAxisAngle(Vector3.UnitZ, half));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, rate: 0.125f, inner: half, outer: half, speedMin: 1f, speedMax: 1f, sysFlags: ParticleFlags.SystemUseNewAngle)));
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(-1, 0, 0), sim.Particles[0].Velocity);
        scene.Frames.Clear();
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(0, 1, 0), sim.Particles[1].Velocity);
    }

    [Fact]
    public void The_source_follows_its_objects_position_each_update()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f), at: new Vector3(1, 0, 0));
        sim.SetSource(Src(1, Sys(rate: 0.125f)));
        sim.StepSources(0.25f, Cam, scene);
        scene.Frames[1] = new ParticleSourceFrame(new Vector3(5, 0, 0), Quaternion.Identity, false);
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(1, 0, 0), sim.Particles[0].Position);
        Near(new Vector3(5, 0, 0), sim.Particles[1].Position);
    }

    [Fact]
    public void The_target_is_the_target_objects_position_when_it_is_found_and_the_source_itself_when_not()
    {
        var target = Guid.NewGuid();
        var (sim, scene) = Rig(new ScriptedRandom(0f), at: new Vector3(1, 1, 1));
        sim.SetSource(Src(1, Sys(rate: 0.125f, target: target)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.False(sim.Sources[0].HasTarget);
        Near(new Vector3(1, 1, 1), sim.Sources[0].TargetPosition);
        scene.Objects[target] = new Vector3(5, 6, 7);   // it turns up later: looked up again every update until found
        sim.StepSources(0.25f, Cam, scene);
        Assert.True(sim.Sources[0].HasTarget);
        Near(new Vector3(5, 6, 7), sim.Sources[0].TargetPosition);
        scene.Objects[target] = new Vector3(8, 6, 7);
        sim.StepSources(0.25f, Cam, scene);
        Near(new Vector3(8, 6, 7), sim.Sources[0].TargetPosition);
        scene.Objects.Clear();   // it is gone: the target is the source again
        sim.StepSources(0.25f, Cam, scene);
        Assert.False(sim.Sources[0].HasTarget);
        Near(new Vector3(1, 1, 1), sim.Sources[0].TargetPosition);
    }

    // ---- throttles and limits at emission ---------------------------------------------------------------------------------------------

    [Fact]
    public void A_particle_is_skipped_when_the_draw_is_under_one_minus_the_simulations_burst_rate()
    {
        // burst rate 0.5: threshold max(1-0.5, 0) = 0.5. Draw 0.25 skips, draw 0.75 emits.
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.25f, 0.75f));
        sim.BurstRate = 0.5f;
        sim.SetSource(Src(1, Sys(count: 2)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.ParticleCount);
    }

    [Fact]
    public void The_simulations_starting_rates_are_the_official_ones()
    {
        var sim = new ParticleSimulator(new ScriptedRandom(0f));
        Assert.Equal(0.5f, sim.BurstRate);       // sParticleBurstRate, llviewerpartsim.cpp:54
        Assert.Equal(0.0625f, sim.RefRate);      // sParticleAdaptiveRate, llviewerpartsim.cpp:53
        Assert.Equal(4096, sim.MaxParticleCount);   // RenderMaxPartCount default
        Assert.Equal(8192, ParticleSimulator.HardMaxParticles);
    }

    [Fact]
    public void A_far_source_emits_nothing_when_its_particles_would_not_be_seen_for_the_minimum_time()
    {
        // source 100 m away, particle size 0.1, pixel ratio 100: visible out to 10 m. (100-10) * 0.0625 = 5.625 > max age 5 - 0.2 = 4.8: nothing,
        // and no random draw. The source's clock still moves on.
        var rng = new ScriptedRandom(null);
        var (sim, scene) = Rig(rng, at: new Vector3(0, 0, 100));
        sim.SetSource(Src(1, Sys(count: 3, partMaxAge: 5f, startScale: new Vector2(0.1f, 0.1f), endScale: new Vector2(0.1f, 0.1f))));
        sim.StepSources(0.25f, new ParticleCamera(Vector3.Zero, 100f), scene);
        Assert.Equal(0, sim.ParticleCount);
        Assert.Equal(0, rng.Consumed);
        Assert.Equal(sim.Sources[0].LastUpdateTime, sim.Sources[0].LastPartTime);
    }

    [Fact]
    public void A_far_source_that_may_be_seen_skips_particles_in_proportion_to_the_distance()
    {
        // max age 10: limited rate = 5.625 / 10 = 0.5625, above 1 - 1 = 0. Draw 0.5 skips, 0.6 emits.
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.5f, 0.6f), at: new Vector3(0, 0, 100));
        sim.SetSource(Src(1, Sys(count: 2, partMaxAge: 10f, startScale: new Vector2(0.1f, 0.1f), endScale: new Vector2(0.1f, 0.1f))));
        sim.StepSources(0.25f, new ParticleCamera(Vector3.Zero, 100f), scene);
        Assert.Equal(1, sim.ParticleCount);
    }

    [Fact]
    public void The_reference_rate_counts_at_most_one_in_the_distance_throttle()
    {
        // ref rate 4 is used as 1: (100-10) * 1 = 90 is under 100 - 0.2, so particles are emitted, with limited rate 0.9. Draw 0.95 emits.
        var (sim, scene) = Rig(new ScriptedRandom(null, 0.95f), at: new Vector3(0, 0, 100));
        sim.RefRate = 4f;
        sim.SetSource(Src(1, Sys(partMaxAge: 100f, startScale: new Vector2(0.1f, 0.1f), endScale: new Vector2(0.1f, 0.1f))));
        sim.StepSources(0.25f, new ParticleCamera(Vector3.Zero, 100f), scene);
        Assert.Equal(1, sim.ParticleCount);
    }

    [Fact]
    public void Particles_too_small_to_see_from_a_quarter_metre_are_not_emitted()
    {
        // size 0.0625: at pixel ratio 4 the reach is exactly 0.25 (emits); at 3.9375 it is 0.246 (under 0.25: nothing).
        var small = Sys(count: 2, startScale: new Vector2(0.0625f, 0.0625f), endScale: new Vector2(0.0625f, 0.0625f));
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, small));
        sim.StepSources(0.25f, new ParticleCamera(Vector3.Zero, 4f), scene);
        Assert.Equal(2, sim.ParticleCount);

        var (sim2, scene2) = Rig(new ScriptedRandom(null));
        sim2.SetSource(Src(1, small));
        sim2.StepSources(0.25f, new ParticleCamera(Vector3.Zero, 3.9375f), scene2);
        Assert.Equal(0, sim2.ParticleCount);
        Assert.Equal(sim2.Sources[0].LastUpdateTime, sim2.Sources[0].LastPartTime);
    }

    [Fact]
    public void The_size_used_for_the_cull_is_the_largest_of_the_shortest_start_and_end_sides_and_the_shortest_side_of_their_mean()
    {
        // start (1, 0.25), end (0.25, 1): shortest sides 0.25 and 0.25; the mean (0.625, 0.625) has 0.625. Largest 0.625; at ratio 0.5 the reach
        // is 0.3125 (emits), at 0.3 it is 0.1875 (nothing).
        var sys = Sys(startScale: new Vector2(1f, 0.25f), endScale: new Vector2(0.25f, 1f));
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, sys));
        sim.StepSources(0.25f, new ParticleCamera(Vector3.Zero, 0.5f), scene);
        Assert.Equal(1, sim.ParticleCount);
        var (sim2, scene2) = Rig(new ScriptedRandom(null));
        sim2.SetSource(Src(1, sys));
        sim2.StepSources(0.25f, new ParticleCamera(Vector3.Zero, 0.3f), scene2);
        Assert.Equal(0, sim2.ParticleCount);
    }

    [Fact]
    public void A_burst_is_not_started_above_the_particle_limit_but_one_that_starts_may_pass_it()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.MaxParticleCount = 3;
        sim.SetSource(Src(1, Sys(count: 5, rate: 0.25f)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(5, sim.ParticleCount);       // the check is per burst, so the burst of 5 went over 3
        sim.StepSources(0.5f, Cam, scene);
        Assert.Equal(5, sim.ParticleCount);       // 5 > 3: given up
        Assert.Equal(sim.Sources[0].LastUpdateTime, sim.Sources[0].LastPartTime);

        var (equal, equalScene) = Rig(new ScriptedRandom(0f));
        equal.MaxParticleCount = 5;               // 5 is not above 5
        equal.SetSource(Src(1, Sys(count: 5, rate: 0.25f)));
        equal.StepSources(0.25f, Cam, equalScene);
        equal.StepSources(0.5f, Cam, equalScene);
        Assert.Equal(10, equal.ParticleCount);
    }

    [Fact]
    public void The_particle_count_never_passes_the_hard_limit_of_8192_whatever_the_setting()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.MaxParticleCount = 100000;
        Assert.Equal(8192, sim.MaxParticleCount);
        sim.MaxParticleCount = -5;
        Assert.Equal(0, sim.MaxParticleCount);
        sim.MaxParticleCount = 8192;
        sim.SetSource(Src(1, Sys(count: 255, rate: 0.25f)));
        int most = 0;
        for (int i = 0; i < 40; i++)
        {
            sim.StepSources(0.5f, Cam, scene);
            most = Math.Max(most, sim.ParticleCount);
        }
        Assert.Equal(8192, most);
        Assert.Equal(8192, sim.ParticleCount);
    }

    // ---- the per-particle step this stage covers ---------------------------------------------------------------------------------------

    [Fact]
    public void A_particle_lives_until_its_age_passes_its_max_age()
    {
        // max age 0.25, frames of 0.0625 (exact): ages 0.0625, 0.125, 0.1875, 0.25 (not over 0.25: alive), 0.3125 (dead). One burst only (rate 200).
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 200f, partMaxAge: 0.25f)));
        var counts = new List<int>();
        for (int i = 0; i < 5; i++) { sim.Update(0.0625f, Cam, scene); counts.Add(sim.ParticleCount); }
        Assert.Equal(new[] { 1, 1, 1, 1, 0 }, counts);
    }

    [Fact]
    public void A_particle_made_this_frame_is_stepped_this_frame()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(rate: 200f)));
        sim.Update(0.0625f, Cam, scene);
        Assert.Equal(0.0625f, Assert.Single(sim.Particles).Age);
    }

    [Fact]
    public void A_particle_whose_flags_are_exactly_the_dead_flag_is_removed_at_its_first_step()
    {
        var (dead, deadScene) = Rig(new ScriptedRandom(0f));
        dead.SetSource(Src(1, Sys(rate: 200f, partFlags: 0x80000000u)));
        dead.Update(0.0625f, Cam, deadScene);
        Assert.Equal(0, dead.ParticleCount);

        var (alive, aliveScene) = Rig(new ScriptedRandom(0f));   // with any other bit too it is not "exactly" the dead flag
        alive.SetSource(Src(1, Sys(rate: 200f, partFlags: 0x80000001u)));
        alive.Update(0.0625f, Cam, aliveScene);
        Assert.Equal(1, alive.ParticleCount);
    }

    [Fact]
    public void A_particle_moves_by_velocity_times_time_plus_half_acceleration_times_time_squared()
    {
        // direction (0,0,1), speed 2, accel (0,0,-1), dt 0.0625 (a frame is at most 0.1 s): z = 0.0625*2 + 0.5*0.00390625*(-1) = 0.125 - 0.001953125,
        // velocity z = 2 - 0.0625 = 1.9375.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(ParticleFlags.PatternAngle, rate: 200f, speedMin: 2f, speedMax: 2f, sysFlags: ParticleFlags.SystemUseNewAngle, accel: new Vector3(0, 0, -1))));
        sim.Update(0.0625f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector3(0, 0, 0.125f - 0.001953125f), p.Position);
        Near(new Vector3(0, 0, 1.9375f), p.Velocity);
        sim.Update(0.0625f, Cam, scene);
        // z += 0.0625*1.9375 - 0.001953125 = 0.12109375 - 0.001953125; velocity 1.875
        Near(new Vector3(0, 0, 0.125f - 0.001953125f + 0.12109375f - 0.001953125f), p.Position);
        Near(new Vector3(0, 0, 1.875f), p.Velocity);
    }

    [Fact]
    public void Colour_scale_and_glow_move_from_start_to_end_with_the_fraction_of_the_particles_life()
    {
        // max age 1, one step of 0.0625... use frac 0.25 by stepping 0.1 (clamped) is inexact, so run a 0.0625 step with max age 0.25: frac 0.25.
        // colour (1,0,0,1)*0.75 + (0,0,1,0)*0.25 = (0.75, 0, 0.25, 0.75); scale (2,4)*0.75 + (4,8)*0.25 = (2.5, 5); glow lerp(0.2, 1, 0.25) = 0.4 -> 102.
        var sys = Sys(rate: 200f, partMaxAge: 0.25f, partFlags: ParticleFlags.InterpColor | ParticleFlags.InterpScale,
            startColor: new Vector4(1, 0, 0, 1), endColor: new Vector4(0, 0, 1, 0), startScale: new Vector2(2, 4), endScale: new Vector2(4, 8),
            startGlow: 0.2f, endGlow: 1f);
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, sys));
        sim.Update(0.0625f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector4(0.75f, 0, 0.25f, 0.75f), p.Color);
        Assert.Equal(2.5f, p.Scale.X, 4);
        Assert.Equal(5f, p.Scale.Y, 4);
        Assert.Equal((byte)102, p.Glow);
    }

    [Fact]
    public void Colour_and_scale_stay_at_their_start_without_the_interpolation_flags_but_glow_always_moves()
    {
        var sys = Sys(rate: 200f, partMaxAge: 0.25f, startColor: new Vector4(1, 0, 0, 1), endColor: new Vector4(0, 0, 1, 0),
            startScale: new Vector2(2, 4), endScale: new Vector2(4, 8), startGlow: 0.2f, endGlow: 1f);
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, sys));
        sim.Update(0.0625f, Cam, scene);
        var p = Assert.Single(sim.Particles);
        Near(new Vector4(1, 0, 0, 1), p.Color);
        Assert.Equal(new Vector2(2, 4), p.Scale);
        Assert.Equal((byte)102, p.Glow);
    }

    // ---- ribbons --------------------------------------------------------------------------------------------------------------------

    [Fact]
    public void Ribbon_particles_chain_to_the_one_before_it_with_the_sources_up_axis()
    {
        // each new ribbon particle becomes the parent of the one before it (llviewerpartsource.cpp:313-324); its axis is +Z turned by the source's rotation.
        var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 2);   // +Z -> (0, -1, 0)
        var (sim, scene) = Rig(new ScriptedRandom(0f), rot: turn);
        sim.SetSource(Src(1, Sys(count: 3, partFlags: ParticleFlags.Ribbon)));
        sim.StepSources(0.25f, Cam, scene);
        var (a, b, c) = (sim.Particles[0], sim.Particles[1], sim.Particles[2]);
        Assert.Null(a.Child); Assert.Same(b, a.Parent);
        Assert.Same(a, b.Child); Assert.Same(c, b.Parent);
        Assert.Same(b, c.Child); Assert.Null(c.Parent);
        Assert.Equal(Vector3.Zero, a.Axis);
        Near(new Vector3(0, -1, 0), b.Axis);
        Near(new Vector3(0, -1, 0), c.Axis);
        Assert.Same(c, sim.Sources[0].LastParticle);
    }

    [Fact]
    public void Non_ribbon_particles_are_not_chained_but_still_become_the_last_particle()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.SetSource(Src(1, Sys(count: 2)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.All(sim.Particles, p => { Assert.Null(p.Parent); Assert.Null(p.Child); });
        Assert.Same(sim.Particles[1], sim.Sources[0].LastParticle);
    }

    [Fact]
    public void A_particle_that_dies_in_the_middle_of_a_ribbon_is_patched_out_of_the_chain()
    {
        // three bursts of one ribbon particle; the middle one is made with a short life (0.15 s) and dies at its second step.
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        var life = Sys(rate: 0.0625f, partFlags: ParticleFlags.Ribbon, partMaxAge: 10f);
        sim.SetSource(Src(1, life));
        sim.Update(0.1f, Cam, scene);
        sim.SetSource(Src(1, life with { Part = life.Part with { MaxAge = 0.15f } }));
        sim.Update(0.1f, Cam, scene);
        sim.SetSource(Src(1, life));
        sim.Update(0.1f, Cam, scene);
        Assert.Equal(2, sim.ParticleCount);
        var (first, last) = (sim.Particles.Single(p => p.MaxAge == 10f && p.Parent is not null), sim.Particles.Single(p => p.Parent is null));
        Assert.Same(last, first.Parent);
        Assert.Same(first, last.Child);
    }

    // ---- hooks for the later stages -------------------------------------------------------------------------------------------------

    [Fact]
    public void The_gate_can_refuse_to_create_a_source_and_to_update_one()
    {
        var gate = new RecordingGate { Create = false };
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        sim.Gate = gate;
        sim.SetSource(Src(1, Sys()));
        Assert.Equal(0, sim.SourceCount);

        gate.Create = true;
        sim.SetSource(Src(1, Sys()));
        gate.Update = false;
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(0, sim.ParticleCount);
        Assert.Equal(0f, sim.Sources[0].LastUpdateTime);   // a source not updated does not age
        gate.Update = true;
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.ParticleCount);
    }

    [Fact]
    public void A_disabled_simulator_does_nothing_and_draws_nothing_from_the_random_source()
    {
        var rng = new ScriptedRandom(null);
        var (sim, scene) = Rig(rng);
        sim.SetSource(Src(1, Sys()));
        sim.Enabled = false;
        sim.Update(0.25f, Cam, scene);
        Assert.Equal(0, sim.ParticleCount);
        Assert.Equal(0, rng.Consumed);
        Assert.Equal(0f, sim.Sources[0].LastUpdateTime);
    }

    [Fact]
    public void Sources_are_updated_from_a_random_start_in_a_random_direction()
    {
        // draws: start = 0.5 * 3 = 1.5 -> 1; direction: draw 0.9 > 0.5 means backwards: order 1, 0, 2 (wrapping). With 0.2 it is forwards: 1, 2, 0.
        foreach (var (dirDraw, expected) in new[] { (0.9f, new uint[] { 20, 10, 30 }), (0.2f, new uint[] { 20, 30, 10 }) })
        {
            var gate = new RecordingGate();
            var sim = new ParticleSimulator(new ScriptedRandom(null, 0.5f, dirDraw)) { Gate = gate, BurstRate = 1f };
            var scene = new FakeScene();
            foreach (uint id in new uint[] { 10, 20, 30 })
            {
                scene.Frames[id] = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
                sim.SetSource(Src(id, Sys(count: 0)));
            }
            sim.Update(0.0625f, Cam, scene);
            Assert.Equal(expected, gate.Updated);
        }
    }

    // ---- the records, the dump, the random source ------------------------------------------------------------------------------------

    [Fact]
    public void Syncing_with_the_worlds_records_adds_replaces_and_removes_sources()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        scene.Frames[2] = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
        var a = Src(1, Sys(rate: 0.25f, maxAge: 5f));
        var b = Src(2, Sys(rate: 0.25f));
        sim.SyncSources([a, b]);
        Assert.Equal(2, sim.SourceCount);
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(2, sim.ParticleCount);

        sim.SyncSources([a, b]);   // the same records: nothing changes, no clock restarts
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(2, sim.ParticleCount);

        var a2 = a with { System = a.System with { MaxAge = 6f } };
        sim.SyncSources([a2, b]);   // a changed max age restarts that source's clock: it bursts again
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(4, sim.ParticleCount);   // the first source's first run, and the second source's third frame (0.5 s since its burst)

        sim.SyncSources([b]);       // the first record is gone: its source is removed, its particles stay
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.SourceCount);
        Assert.Equal(4, sim.ParticleCount);
    }

    [Fact]
    public void A_source_whose_object_has_not_been_seen_yet_waits_and_a_source_whose_object_was_seen_and_is_gone_goes_on_from_its_last_place()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f));
        scene.Frames.Clear();   // the record came before its object
        sim.SetSource(Src(1, Sys(rate: 0.125f)));
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(0, sim.ParticleCount);
        Assert.Equal(0f, sim.Sources[0].LastUpdateTime);
        scene.Frames[1] = new ParticleSourceFrame(new Vector3(2, 0, 0), Quaternion.Identity, false);
        sim.StepSources(0.25f, Cam, scene);
        Assert.Equal(1, sim.ParticleCount);
        Assert.True(sim.Sources[0].HasObject);
    }

    [Fact]
    public void The_dump_lists_every_particle_and_every_source_with_its_state()
    {
        var (sim, scene) = Rig(new ScriptedRandom(0f), local: 7, at: new Vector3(1, 2, 3));
        sim.SetSource(Src(7, Sys(count: 2, partFlags: ParticleFlags.Emissive, partMaxAge: 4f)));
        sim.StepSources(0.25f, Cam, scene);
        var particles = sim.DumpParticles().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(2, particles.Length);
        Assert.All(particles, l =>
        {
            Assert.Contains("src=7", l);
            Assert.Contains("flags=0x100", l);
            Assert.Contains("age=0", l);
            Assert.Contains("maxAge=4", l);
            Assert.Contains("pos=<1,2,3>", l);
            Assert.Contains("vel=<0,0,0>", l);
        });
        var sources = sim.DumpSources().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var line = Assert.Single(sources);
        Assert.Contains("local=7", line);
        Assert.Contains("pos=<1,2,3>", line);
        Assert.Contains("clock=0.25", line);
        Assert.Contains("lastBurst=0.25", line);
    }

    [Fact]
    public void The_same_seed_gives_the_same_particles_and_another_seed_does_not()
    {
        string Run(uint seed)
        {
            var sim = new ParticleSimulator(new SeededParticleRandom(seed)) { BurstRate = 1f };
            var scene = new FakeScene();
            scene.Frames[1] = new ParticleSourceFrame(Vector3.Zero, Quaternion.Identity, false);
            sim.SetSource(Src(1, Sys(ParticleFlags.PatternExplode, rate: 0.125f, count: 5, radius: 1f, speedMin: 1f, speedMax: 3f)));
            for (int i = 0; i < 6; i++) sim.Update(0.1f, Cam, scene);
            return sim.DumpParticles();
        }
        Assert.Equal(Run(42), Run(42));
        Assert.NotEqual(Run(42), Run(43));
    }

    [Fact]
    public void The_seeded_random_source_stays_in_zero_to_below_one_and_repeats_for_a_seed()
    {
        var a = new SeededParticleRandom(5);
        var b = new SeededParticleRandom(5);
        float sum = 0;
        for (int i = 0; i < 10000; i++)
        {
            float x = a.NextUnit();
            Assert.InRange(x, 0f, 0.99999994f);
            Assert.Equal(x, b.NextUnit());
            sum += x;
        }
        Assert.InRange(sum / 10000, 0.45f, 0.55f);
    }
}
