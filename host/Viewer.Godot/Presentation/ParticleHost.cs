// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using Godot;
using Viewer.Core.Residency;
using Viewer.Core.World;
using Viewer.Shell;

namespace Viewer.Godot.Presentation;

/// <summary>
/// The frame loop of the particles of one world: the world's particle sources go to the simulator, the simulator is stepped by the frame time with the
/// camera, and what it holds is drawn by the <see cref="ParticleLayer"/>. Sources of the region the world holds only; a source on a worn object waits for
/// a place (<see cref="WorldParticleScene"/>) until the avatar that wears it is drawn.
/// </summary>
public sealed class ParticleHost : IDisposable
{
    private readonly WorldState _world;
    private readonly ParticleDrawer _drawer = new();
    private readonly ParticleDrawFrame _frame = new();
    private ResidencyCamera _view;

    /// <param name="attachmentPoints">Where the drawn avatars' attachment points are; with it a source on a worn object has a place (null: worn objects' sources wait).</param>
    public ParticleHost(WorldState world, Rid scenario, TextureSource? textures, IParticleRandom? random = null, WorldParticleScene.AttachmentPointFrame? attachmentPoints = null)
    {
        _world = world;
        Simulator = new ParticleSimulator(random ?? new SeededParticleRandom((uint)System.Environment.TickCount | 1u));
        Scene = new WorldParticleScene(world) { GroupVisible = (c, r) => _view.Sees(new Bounds(c, r)), AttachmentPoints = attachmentPoints };
        Layer = new ParticleLayer(scenario, textures);
    }

    public ParticleSimulator Simulator { get; }
    public WorldParticleScene Scene { get; }
    public ParticleLayer Layer { get; }

    /// <summary>The last frame's drawing: what was drawn and what was left out. The same object every frame, emptied and filled again by the next one.</summary>
    public ParticleDrawFrame? Last { get; private set; }

    /// <summary>
    /// The frame hook the viewer's main loop calls once a frame, after the own avatar is followed: the particles' texture size follows the user's texture
    /// resolution cap (<paramref name="textureCap"/>, 0: none), then one <see cref="Step"/> by the frame's time with the viewport's size.
    /// </summary>
    public void OnFrame(double delta, Camera3D camera, Vector2 viewportSize, int textureCap)
    {
        if (textureCap > 0) Layer.MaxTextureSize = textureCap;
        Step(delta, camera, (int)viewportSize.X, (int)viewportSize.Y);
    }

    /// <summary>Draws nothing from now on until the next <see cref="Step"/> (a region out of reach, or being let go).</summary>
    public void Hide()
    {
        if (Layer.QuadsDrawn > 0 || Layer.BatchesHeld > 0) Layer.Present(new ParticleDrawFrame());
        Last = null;
    }

    /// <summary>One frame: sources in step with the world, the simulation by <paramref name="delta"/> seconds, the drawing.</summary>
    public void Step(double delta, Camera3D camera, int viewportWidth, int viewportHeight)
    {
        Simulator.SyncSources(_world.ParticleSources());
        if (Simulator.SourceCount == 0 && Simulator.ParticleCount == 0)
        {
            if (Layer.QuadsDrawn > 0 || Layer.BatchesHeld > 0) Layer.Present(new ParticleDrawFrame());
            Last = null;
            return;
        }
        _view = PrimLayer.ViewOf(camera, viewportWidth, Math.Max(1, viewportHeight));
        float pixelsPerMetre = _view.ViewportHeight / (2f * MathF.Tan(_view.FovY / 2f));   // the official getPixelMeterRatio
        var eye = _view.Position;
        Simulator.Update((float)delta, new ParticleCamera(eye, pixelsPerMetre), Scene);
        _drawer.Build(Simulator, eye, _frame);   // the same frame and batches every frame: a steady scene allocates nothing here
        Last = _frame;
        Layer.Present(_frame);
    }

    public void Dispose() => Layer.Dispose();
}
