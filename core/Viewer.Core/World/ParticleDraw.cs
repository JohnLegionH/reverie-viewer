// SPDX-License-Identifier: LGPL-2.1-only
/**
 * @file llvopartgroup.cpp
 * @brief Group of particle systems
 *
 * $LicenseInfo:firstyear=2001&license=viewerlgpl$
 * Second Life Viewer Source Code
 * Copyright (C) 2010, Linden Research, Inc.
 *
 * This library is free software; you can redistribute it and/or
 * modify it under the terms of the GNU Lesser General Public
 * License as published by the Free Software Foundation;
 * version 2.1 of the License only.
 *
 * This library is distributed in the hope that it will be useful,
 * but WITHOUT ANY WARRANTY; without even the implied warranty of
 * MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the GNU
 * Lesser General Public License for more details.
 *
 * You should have received a copy of the GNU Lesser General Public
 * License along with this library; if not, write to the Free Software
 * Foundation, Inc., 51 Franklin Street, Fifth Floor, Boston, MA  02110-1301  USA
 *
 * Linden Research, Inc., 945 Battery Street, San Francisco, CA  94111  USA
 * $/LicenseInfo$
 */

// What changed: the drawing rules of the particle group (LLVOPartGroup::updateGeometry's area budget and tiny-particle cull, getGeometry's quad
// orientation, and LLParticlePartition::getGeometry's rule for which particles share a draw) are carried into C#; the engine draws the result, so the
// vertex buffers, faces and lighting state are not carried. File and line of each rule are named at the rule. The rest of this file is our own code.
// Adapted 2026 by Legion Builds
// Copyright (c) 2026 Legion Builds

using System.Numerics;

namespace Viewer.Core.World;

/// <summary>What one batch of particles shares: the texture (the empty id is the default particle picture), the blend factor pair, whether it is drawn fullbright, and whether it glows (llvopartgroup.cpp:851-894).</summary>
public readonly record struct ParticleBatchKey(Guid Texture, byte BlendSource, byte BlendDest, bool Emissive, bool HasGlow);

/// <summary>
/// One particle to draw, as a flat square facing the camera: its centre, and the two half-edge vectors (<see cref="Right"/> along the width, <see cref="Up"/> along the
/// height, each already half the particle's size). Places and vectors are in the world's axes (x east, y north, z up), colour is 0 to 1 per channel.
/// </summary>
public readonly record struct ParticleQuad(Vector3 Position, Vector3 Right, Vector3 Up, Vector4 Color, float Glow, float DistanceSquared);

/// <summary>The particles that share a <see cref="Key"/>, far to near, with the box that holds them all.</summary>
public sealed class ParticleBatch
{
    public ParticleBatch(ParticleBatchKey key) => Key = key;
    public ParticleBatchKey Key { get; }
    public List<ParticleQuad> Quads { get; } = new();
    public Vector3 Min { get; private set; } = new(float.MaxValue);
    public Vector3 Max { get; private set; } = new(float.MinValue);

    /// <summary>Empties the batch for reuse: no squares, and no box.</summary>
    internal void Reset()
    {
        Quads.Clear();
        Min = new Vector3(float.MaxValue);
        Max = new Vector3(float.MinValue);
    }

    /// <summary>Adds a square and grows the box that holds them all.</summary>
    public void Add(ParticleQuad quad)
    {
        Quads.Add(quad);
        float reach = quad.Right.Length() + quad.Up.Length();
        Min = Vector3.Min(Min, quad.Position - new Vector3(reach));
        Max = Vector3.Max(Max, quad.Position + new Vector3(reach));
    }
}

/// <summary>What one frame of particles draws, and what it left out and why.</summary>
public sealed class ParticleDrawFrame
{
    public List<ParticleBatch> Batches { get; } = new();
    /// <summary>Quads in all batches.</summary>
    public int Drawn { get; internal set; }
    /// <summary>Dropped for being under 5 mm by 5 mm at one metre and more than 5 m away (llvopartgroup.cpp:333-340).</summary>
    public int TooSmall { get; internal set; }
    /// <summary>Left out because a particle of its group covered more of the view than the group's budget allows (llvopartgroup.cpp:316-321).</summary>
    public int OverBudget { get; internal set; }
    /// <summary>HUD particles, drawn by a later stage.</summary>
    public int Hud { get; internal set; }
    /// <summary>Ribbon particles, drawn by a later stage.</summary>
    public int Ribbons { get; internal set; }

    /// <summary>Empties the frame for reuse (<see cref="ParticleDrawer"/>): the batches stay with the drawer, and the counts go to zero.</summary>
    internal void Clear()
    {
        Batches.Clear();
        Drawn = TooSmall = OverBudget = Hud = Ribbons = 0;
    }
}

/// <summary>
/// Turns the simulator's particles into what the engine draws: which particles are drawn, the square each one is, and the batches that share one draw.
/// Follows <c>LLVOPartGroup::updateGeometry</c> (llvopartgroup.cpp:257-340) for what is drawn and <c>LLVOPartGroup::getGeometry</c> (503-551) for the
/// square's orientation: it faces the camera's position, not the view plane, with its up edge as near to the world's up as it can be.
/// </summary>
public static class ParticleDraw
{
    /// <summary>The official <c>MAX_PARTICLE_AREA_SCALE</c> (llvopartgroup.cpp:158): a group stops once one particle's share of the view passes the particle limit times this.</summary>
    public const float AreaBudgetPerParticle = 0.02f;
    /// <summary>The official <c>NEAR_PART_DIST_SQ</c> (llvopartgroup.cpp:331): nearer than 5 m a particle is never dropped for being small.</summary>
    public const float NearDistanceSquared = 5f * 5f;
    /// <summary>The official <c>MIN_PART_AREA</c> (llvopartgroup.cpp:332): 5 mm by 5 mm at one metre.</summary>
    public const float MinArea = 0.005f * 0.005f;

    internal const uint HudFlag = 0x40000000;   // LLPartData::LL_PART_HUD

    /// <summary>
    /// The frame's batches. The particle limit is the simulator's current one. Each batch is sorted far to near: the official viewer sorts the faces of one group
    /// that way (llvopartgroup.cpp:789); here the sort is over every group at once, since the engine draws one batch as one object.
    /// </summary>
    public static ParticleDrawFrame Build(ParticleSimulator sim, Vector3 camera)
    {
        var frame = new ParticleDrawFrame();
        new ParticleDrawer().Build(sim, camera, frame);
        return frame;
    }

    /// <summary>
    /// The half-edge vectors of a particle's square (llvopartgroup.cpp:503-551): right is the view direction crossed with up, normalised; up is right crossed with
    /// the view direction, normalised; a particle that follows its velocity turns the square so its up edge points along the velocity as seen from the camera.
    /// A particle straight above or below the camera has no right (the official code divides by zero there); this uses the world's x axis then.
    /// </summary>
    public static (Vector3 Right, Vector3 Up) Orientation(Vector3 at, uint flags, Vector3 velocity, Vector2 scale)
    {
        var worldUp = new Vector3(0, 0, 1);
        var right = Vector3.Cross(at, worldUp);
        right = right.LengthSquared() > 1e-12f ? Vector3.Normalize(right) : new Vector3(1, 0, 0);
        var up = Vector3.Cross(right, at);
        up = up.LengthSquared() > 1e-12f ? Vector3.Normalize(up) : worldUp;
        if ((flags & ParticleFlags.FollowVelocity) != 0 && velocity != Vector3.Zero)
        {
            var normvel = Vector3.Normalize(velocity);
            var fracs = new Vector2(Vector3.Dot(normvel, right), Vector3.Dot(normvel, up));
            if (fracs.LengthSquared() > 1e-12f)   // a velocity straight at or away from the camera leaves the square as it was
            {
                fracs = Vector2.Normalize(fracs);
                var newUp = up * fracs.Y + right * fracs.X;
                var newRight = right * fracs.Y - up * fracs.X;
                up = Vector3.Normalize(newUp);
                right = Vector3.Normalize(newRight);
            }
        }
        return (right * (0.5f * scale.X), up * (0.5f * scale.Y));
    }
}

/// <summary>
/// Builds each frame's batches into a frame it is given and keeps its batches (and their lists) from one frame to the next, so a steady scene allocates nothing a
/// frame (<see cref="ParticleDraw.Build"/> makes a new frame and drawer each time). The rules are <see cref="ParticleDraw"/>'s.
/// </summary>
public sealed class ParticleDrawer
{
    /// <summary>The most batches kept between frames; a scene that has made more kinds than this starts the set again (a batch costs a list of squares).</summary>
    private const int KeptBatches = 256;

    private readonly Dictionary<ParticleBatchKey, ParticleBatch> _kept = new();

    /// <summary>The frame's batches, as <see cref="ParticleDraw.Build"/> gives them, into <paramref name="frame"/> (which is emptied first).</summary>
    public void Build(ParticleSimulator sim, Vector3 camera, ParticleDrawFrame frame)
    {
        if (_kept.Count > KeptBatches)
            _kept.Clear();
        else
            foreach (var b in _kept.Values) b.Reset();
        frame.Clear();
        float maxArea = sim.MaxParticleCount * ParticleDraw.AreaBudgetPerParticle;
        foreach (var group in sim.DrawGroups)
        {
            float totalArea = 0f;
            var parts = group.Particles;
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i];
                var at = p.Position - camera;
                float distSq = at.LengthSquared();
                float inv = distSq > 1f ? 1f / distSq : 1f;
                float area = p.Scale.X * p.Scale.Y * inv;
                totalArea = Math.Max(totalArea, area);
                if (totalArea > maxArea)
                {
                    frame.OverBudget += parts.Count - i;   // this particle and every one after it in the group (llvopartgroup.cpp:316-321)
                    break;
                }
                if ((p.Flags & ParticleDraw.HudFlag) != 0) { frame.Hud++; continue; }
                if ((p.Flags & ParticleFlags.Ribbon) != 0) { frame.Ribbons++; continue; }
                if (distSq > ParticleDraw.NearDistanceSquared && area < ParticleDraw.MinArea) { frame.TooSmall++; continue; }
                var (right, up) = ParticleDraw.Orientation(at, p.Flags, p.Velocity, p.Scale);
                var key = new ParticleBatchKey(
                    p.Source?.System.PartImageId ?? Guid.Empty, p.BlendSource, p.BlendDest,
                    (p.Flags & ParticleFlags.Emissive) != 0, p.Glow != 0);
                if (!_kept.TryGetValue(key, out var batch))
                {
                    batch = new ParticleBatch(key);
                    _kept[key] = batch;
                }
                if (batch.Quads.Count == 0)
                    frame.Batches.Add(batch);   // first square of this frame
                batch.Add(new ParticleQuad(p.Position, right, up, p.Color, p.Glow / 255f, distSq));
                frame.Drawn++;
            }
        }
        foreach (var b in frame.Batches)
            b.Quads.Sort(FarToNear);
    }

    private static readonly Comparison<ParticleQuad> FarToNear = static (x, y) => y.DistanceSquared.CompareTo(x.DistanceSquared);
}
