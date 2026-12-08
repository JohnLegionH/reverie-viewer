// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Protocol;
using Viewer.Core.World;
using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>
/// An offline run of the seven captured particle sources (the compressed updates in <see cref="ParticleFixtures"/>) through the simulator for ten
/// simulated seconds at 60 frames a second with a fixed seed, and the proof that no count grows without bound. The counts are written to the test output.
/// </summary>
public class ParticleOfflineCheckTests(ITestOutputHelper output)
{
    private sealed class Scene : IParticleScene
    {
        public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame)
        {
            frame = new ParticleSourceFrame(new Vector3(128, 128, 30), Quaternion.Identity, false);
            return true;
        }

        public bool TryGetObjectPosition(Guid id, out Vector3 position)
        {
            position = default;
            return false;
        }
    }

    [Fact]
    public void The_seven_captured_sources_run_ten_seconds_with_counts_that_stop_growing()
    {
        var records = new List<ParticleSource>();
        foreach (var c in ParticleFixtures.CompressedLegacy)
        {
            Assert.True(ParticleBlock.ReadCompressed(Convert.FromHexString(c.Hex), out var r));
            records.Add(new ParticleSource(c.LocalId, Guid.NewGuid(), r.OwnerId, Assert.IsType<ParticleSystemData>(r.System)));
        }

        // the official starting values for the rates (burst factor 0.5, reference rate 0.0625) and the default limit of 4096; a camera 3 m from the sources
        var sim = new ParticleSimulator(new SeededParticleRandom(20261207));
        var camera = new ParticleCamera(new Vector3(128, 125, 30), 665f);
        var scene = new Scene();
        sim.SyncSources(records);
        Assert.Equal(7, sim.SourceCount);

        // The most a source can hold at a time: a burst needs more than its burst rate since the last one, so a particle life holds at most
        // ceil(life / rate) + 1 bursts, plus one the clock may have just made. A source cannot hold more than the bursts it has made so far either.
        int Most(ParticleSystemData s, double seconds) =>
            s.BurstPartCount * (int)Math.Min(Math.Ceiling(s.Part.MaxAge / s.BurstRate) + 2, Math.Floor(seconds / s.BurstRate) + 1);

        const int fps = 60;
        float dt = 1f / fps;
        var perSecond = new List<int>();
        var perSource = records.ToDictionary(r => r.LocalId, _ => new List<int>());
        int peak = 0;
        for (int frame = 1; frame <= 10 * fps; frame++)
        {
            sim.Update(dt, camera, scene);
            peak = Math.Max(peak, sim.ParticleCount);
            if (frame % fps != 0)
                continue;
            perSecond.Add(sim.ParticleCount);
            int second = frame / fps;
            foreach (var rec in records)
            {
                int live = sim.Particles.Count(p => p.SourceLocalId == rec.LocalId);
                perSource[rec.LocalId].Add(live);
                Assert.True(live <= Most(rec.System, second), $"second {second}: source {rec.LocalId} holds {live}, more than the {Most(rec.System, second)} it can");
            }
        }

        output.WriteLine("seconds:       " + string.Join(" ", Enumerable.Range(1, 10).Select(s => s.ToString().PadLeft(5))));
        output.WriteLine("all particles: " + string.Join(" ", perSecond.Select(n => n.ToString().PadLeft(5))));
        foreach (var rec in records)
        {
            var s = rec.System;
            output.WriteLine($"local {rec.LocalId}:     " + string.Join(" ", perSource[rec.LocalId].Select(n => n.ToString().PadLeft(5)))
                + $"   (pattern 0x{s.Pattern:X2}, {s.BurstPartCount} per burst every {s.BurstRate} s, particle life {s.Part.MaxAge} s, at most {Most(s, 10)})");
        }
        output.WriteLine($"peak: {peak}, sources alive: {sim.SourceCount}, limit: {sim.MaxParticleCount}");

        Assert.Equal(perSecond[9], records.Sum(r => perSource[r.LocalId][9]));
        Assert.Equal(sim.ParticleCount, perSecond[9]);
        Assert.Equal(7, sim.SourceCount);
        // nothing passes the limit by more than one burst
        Assert.True(peak <= sim.MaxParticleCount + 255, $"peak {peak}");
        Assert.True(perSecond[9] > 0);
        // a source whose particles live under 10 s has stopped growing by then: its count at ten seconds is no more than it can hold
        foreach (var rec in records.Where(r => r.System.Part.MaxAge < 10f))
            Assert.True(perSource[rec.LocalId][9] <= Most(rec.System, 10) && perSource[rec.LocalId][9] > 0, $"source {rec.LocalId}");
    }
}
