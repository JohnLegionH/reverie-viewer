// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Diagnostics;
using Viewer.Core.Session;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The per-frame work of the particles on the main thread (the world's source list, the simulator's source sync, the step, and the drawing's batches) does not
/// allocate once the scene is in a steady state: a scene of a few dozen sources and a few hundred particles allocates the particle objects it makes and a small
/// constant, not memory in proportion to the sources, the particles or the batches.
/// </summary>
public class ParticleFrameAllocationTests
{
    private static readonly SimRef Sim = new(256000UL << 32 | 256000UL, "Here");
    private static readonly RegionInfo Region256 = new("Here", 1000, 1000, 256, 256, false);

    private static WorldState SteadyWorld(int sources)
    {
        var w = new WorldState(new CoreLog(new ListSink(), "test"));
        w.BeginRegion(Sim, Region256);
        for (uint i = 1; i <= sources; i++)
        {
            var at = new Vector3(100 + i, 100, 30);
            w.ApplyObject(Sim, new PrimData(i, new Guid((int)i, 0, 0, new byte[8]), 0, 0, at, Quaternion.Identity, Vector3.One));
            var colour = new Vector4(1, 1, 1, 0.8f);
            var part = new ParticleData(i % 2 == 0 ? ParticleFlags.Emissive : 0u, 1.0f, colour, colour, new Vector2(0.5f), new Vector2(0.5f), 0f, 0f,
                ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha);
            // a burst of two every tenth of a second, each particle living one second: a steady state of about twenty particles a source
            var sys = new ParticleSystemData(1, 0, ParticleFlags.PatternExplode, 0f, 0f, 0f, 0f, 0.1f, 0.1f, 0.1f, 0.5f, 2,
                Vector3.Zero, Vector3.Zero, i % 3 == 0 ? Guid.Empty : new Guid((int)i, 1, 1, new byte[8]), Guid.Empty, part);
            w.ApplyParticleSource(Sim, i, new Guid((int)i, 0, 0, new byte[8]), Guid.NewGuid(), sys);
        }
        return w;
    }

    [Fact]
    public void A_steady_scene_allocates_next_to_nothing_a_frame()
    {
        var world = SteadyWorld(40);
        var sim = new ParticleSimulator(new SeededParticleRandom(12345)) { BurstRate = 1f };
        var scene = new WorldParticleScene(world);
        var eye = new Vector3(110, 80, 32);
        var camera = new ParticleCamera(eye, 600f);
        var frame = new ParticleDrawFrame();
        var drawer = new ParticleDrawer();
        void OneFrame()
        {
            sim.SyncSources(world.ParticleSources());
            sim.Update(1f / 60f, camera, scene);
            drawer.Build(sim, eye, frame);
        }
        for (int i = 0; i < 400; i++) OneFrame();   // seconds of warm-up: the lists have grown to the scene's size
        Assert.True(sim.ParticleCount > 200, $"only {sim.ParticleCount} particles in the steady scene");
        Assert.True(frame.Drawn > 100 && frame.Batches.Count > 3, $"drawn {frame.Drawn}, batches {frame.Batches.Count}");
        long before = GC.GetAllocatedBytesForCurrentThread();
        uint madeBefore = sim.ParticlesMade;
        const int frames = 120;
        for (int i = 0; i < frames; i++) OneFrame();
        long perFrame = (GC.GetAllocatedBytesForCurrentThread() - before) / frames;
        double madePerFrame = (sim.ParticlesMade - madeBefore) / (double)frames;
        Assert.True(madePerFrame > 5, $"only {madePerFrame} particles made a frame");
        // a new particle is an object of about 200 bytes (and room in its group's list): allow 320 bytes each, and 256 for everything else
        double allowed = 256 + 320 * madePerFrame;
        Assert.True(perFrame <= allowed, $"{perFrame} bytes a frame, {allowed:0} allowed for {madePerFrame:0.0} new particles a frame, with {sim.SourceCount} sources, {sim.ParticleCount} particles and {frame.Batches.Count} batches");
    }
}
