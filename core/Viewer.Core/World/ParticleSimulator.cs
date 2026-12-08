// SPDX-License-Identifier: LGPL-2.1-only
/**
 * @file llviewerpartsource.cpp
 * @brief LLViewerPartSource class implementation
 *
 * $LicenseInfo:firstyear=2003&license=viewerlgpl$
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

/**
 * @file llviewerpartsim.cpp
 * @brief LLViewerPart class implementation
 *
 * $LicenseInfo:firstyear=2003&license=viewerlgpl$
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

// What changed: the source's emission rules (LLViewerPartSourceScript::update) and the part of the per-particle step this stage covers
// (LLViewerPartGroup::updateParticles) are carried into C#, with the random source, the camera and the source objects' places passed in
// instead of read from globals. File and line of each rule are named at the rule. The rest of this file is our own code.
// Adapted 2026 by Legion Builds
// Copyright (c) 2026 Legion Builds

using System.Globalization;
using System.Numerics;
using System.Text;
using Viewer.Core.Avatars;

namespace Viewer.Core.World;

/// <summary>
/// The random numbers the simulation draws, each in [0, 1) (the official viewer's <c>ll_frand()</c>). The simulator takes it as an argument so a test
/// can fix the sequence.
/// </summary>
public interface IParticleRandom
{
    float NextUnit();
}

/// <summary>A small fixed-algorithm generator (xorshift32): the same seed gives the same numbers on every machine and every run.</summary>
public sealed class SeededParticleRandom : IParticleRandom
{
    private uint _state;

    public SeededParticleRandom(uint seed) => _state = seed == 0 ? 0x9E3779B9u : seed;

    public float NextUnit()
    {
        _state ^= _state << 13;
        _state ^= _state >> 17;
        _state ^= _state << 5;
        return (_state >> 8) * (1f / 16777216f);   // 24 bits: every value is exact in a float and the largest is 1 - 2^-24
    }
}

/// <summary>Where a source's object is and how it is turned (the official <c>getRenderPosition</c> and <c>getRenderRotation</c>), and whether it is a HUD attachment.</summary>
public readonly record struct ParticleSourceFrame(Vector3 Position, Quaternion Rotation, bool IsHud);

/// <summary>What the camera tells the simulation: where it is, and the pixels per metre at one metre (the official <c>getPixelMeterRatio</c>).</summary>
public readonly record struct ParticleCamera(Vector3 Position, float PixelMeterRatio);

/// <summary>What the simulation asks of the world: where a source's object is, and where an object named as a target is.</summary>
public interface IParticleScene
{
    /// <summary>The place and rotation of the object that carries the source with this local id; false when it is not known (or gone).</summary>
    bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame);

    /// <summary>The place of the object a system names as its target; false when it is not known (or gone).</summary>
    bool TryGetObjectPosition(Guid id, out Vector3 position);
}

/// <summary>
/// The hook for the filters a later stage adds (a muted owner, a jelly-doll or too-complex wearer, "render attached particles"). The simulator asks it
/// and does nothing else about the answer. With no gate set everything is allowed.
/// </summary>
public interface IParticleGate
{
    /// <summary>False: do not make a source for this record (the official viewer does not create a source for a muted owner, llviewerobject.cpp:6431).</summary>
    bool MayCreate(ParticleSource source);

    /// <summary>False: leave this source alone this frame (llviewerpartsim.cpp:702-729); its clock does not move.</summary>
    bool MayUpdate(ParticleSource source);
}

/// <summary>One live particle (the official LLViewerPart). Colours are 0 to 1 per channel, glow is 0 to 255, ages are seconds, places are metres.</summary>
public sealed class SimParticle
{
    public uint Id { get; internal set; }
    public uint SourceLocalId { get; internal set; }
    public uint Flags { get; internal set; }
    public float MaxAge { get; internal set; }
    /// <summary>Seconds since it was made (the official <c>mLastUpdateTime</c>).</summary>
    public float Age { get; internal set; }
    public Vector3 Position { get; internal set; }
    public Vector3 Velocity { get; internal set; }
    public Vector3 Accel { get; internal set; }
    public Vector4 Color { get; internal set; }
    public Vector4 StartColor { get; internal set; }
    public Vector4 EndColor { get; internal set; }
    public Vector2 Scale { get; internal set; }
    public Vector2 StartScale { get; internal set; }
    public Vector2 EndScale { get; internal set; }
    public float StartGlow { get; internal set; }
    public float EndGlow { get; internal set; }
    public byte Glow { get; internal set; }
    public byte BlendSource { get; internal set; }
    public byte BlendDest { get; internal set; }
    /// <summary>The ribbon's up axis, for a particle chained to the one before it; zero otherwise.</summary>
    public Vector3 Axis { get; internal set; }
    /// <summary>The ribbon particle made after this one (the official <c>mParent</c>).</summary>
    public SimParticle? Parent { get; internal set; }
    /// <summary>The ribbon particle made before this one (the official <c>mChild</c>).</summary>
    public SimParticle? Child { get; internal set; }
    internal SimSource? Source { get; set; }
}

/// <summary>One running source (the official LLViewerPartSourceScript): its system, its clocks and where it is.</summary>
public sealed class SimSource
{
    public uint LocalId { get; internal set; }
    public Guid FullId { get; internal set; }
    public Guid OwnerId { get; internal set; }
    /// <summary>The system as last sent, except that the burst radius is zero once a follow or linear-target particle has been made (llviewerpartsource.cpp:430-434).</summary>
    public ParticleSystemData System { get; internal set; } = null!;
    /// <summary>The source's own clock (the official <c>mLastUpdateTime</c>).</summary>
    public float LastUpdateTime { get; internal set; }
    /// <summary>The clock at its last burst (the official <c>mLastPartTime</c>).</summary>
    public float LastPartTime { get; internal set; }
    /// <summary>The emission turn the angular velocity has built up (the official <c>mRotation</c>).</summary>
    public Quaternion Rotation { get; internal set; } = Quaternion.Identity;
    public Vector3 Position { get; internal set; }
    public Vector3 TargetPosition { get; internal set; }
    public bool HasTarget { get; internal set; }
    /// <summary>The object is known and has not gone: its rotation and HUD state still apply.</summary>
    public bool HasObject { get; internal set; }
    public bool IsDead { get; internal set; }
    public SimParticle? LastParticle { get; internal set; }
    internal ParticleSource Record { get; set; } = null!;
    internal Quaternion ObjectRotation { get; set; } = Quaternion.Identity;
    internal bool IsHud { get; set; }
    internal bool ObjectSeen { get; set; }
}

/// <summary>
/// Simulates the particles of the particle sources the world carries. Sources emit by the official rules; particles age, move and fade by the part of the
/// official per-particle step this stage covers. Nothing is drawn.
/// <para>
/// Not yet covered (stage b, part 2), each with its official place: following the source (llviewerpartsim.cpp:300-304 and 367-371), the wind (312-316),
/// flying to a target (319-334, 337-343), bouncing (353-363), the adaptive reference and burst rates every 16 frames (787-838), the keep-or-skip
/// probability near the limit (<c>shouldAddPart</c>, 528-555), region shifts, and the groups. A particle with those flags is moved by its velocity
/// and acceleration only.
/// </para>
/// </summary>
public sealed class ParticleSimulator
{
    /// <summary>The hard limit on live particles whatever the setting (<c>LL_MAX_PARTICLE_COUNT</c> and <c>MAX_PART_COUNT</c>, llviewerpartsim.h:40, llviewerpartsim.cpp:57).</summary>
    public const int HardMaxParticles = 8192;

    /// <summary>The longest step a frame counts for (llviewerpartsim.cpp:665).</summary>
    public const float MaxStep = 0.1f;

    private const uint HudFlag = 0x40000000;     // LLPartData::LL_PART_HUD
    private const uint DeadFlag = 0x80000000;    // LLPartData::LL_PART_DEAD_MASK

    private readonly IParticleRandom _random;
    private readonly List<SimSource> _sources = new();            // dead ones stay until the next pass over the list, as in the official viewer
    private readonly Dictionary<uint, SimSource> _byLocal = new();
    private readonly List<SimParticle> _particles = new();
    private uint _nextParticleId = 1;
    private int _maxParticleCount = 4096;

    public ParticleSimulator(IParticleRandom random) => _random = random;

    /// <summary>False: nothing is simulated and no random number is drawn (the official viewer returns at once when particles are hidden, llviewerpartsim.cpp:667-670).</summary>
    public bool Enabled { get; set; } = true;

    /// <summary>The limit that stops bursts starting (<c>sMaxParticleCount</c>): 0 to <see cref="HardMaxParticles"/>; the official default setting is 4096.</summary>
    public int MaxParticleCount
    {
        get => _maxParticleCount;
        set => _maxParticleCount = Math.Clamp(value, 0, HardMaxParticles);
    }

    /// <summary>The simulation's burst-rate factor (<c>sParticleBurstRate</c>, starts at 0.5, llviewerpartsim.cpp:54): a particle is skipped when a draw is under one minus this.</summary>
    public float BurstRate { get; set; } = 0.5f;

    /// <summary>The adaptive reference rate (<c>sParticleAdaptiveRate</c>, starts at 0.0625, llviewerpartsim.cpp:53) of the distance throttle.</summary>
    public float RefRate { get; set; } = 0.0625f;

    /// <summary>The filters of the later stages; null allows everything.</summary>
    public IParticleGate? Gate { get; set; }

    public int ParticleCount => _particles.Count;

    public IReadOnlyList<SimParticle> Particles => _particles;

    public int SourceCount => _sources.Count(s => !s.IsDead);

    public IReadOnlyList<SimSource> Sources => _sources.FindAll(s => !s.IsDead);

    private float Rand() => _random.NextUnit();

    // ---- sources: made, changed, removed ---------------------------------------------------------------------------------------------

    /// <summary>
    /// Brings the simulator's sources in line with the world's records: a record with no source gets one, a record that is not the same one as the source's
    /// is applied as an update, and a source whose record is gone is removed. A source that ran out of age is not made again until its record changes.
    /// </summary>
    public void SyncSources(IReadOnlyList<ParticleSource> records)
    {
        var seen = new HashSet<uint>();
        foreach (var r in records)
        {
            seen.Add(r.LocalId);
            if (_byLocal.TryGetValue(r.LocalId, out var s) && ReferenceEquals(s.Record, r))
                continue;
            SetSource(r);
        }
        foreach (var local in _byLocal.Keys.Where(k => !seen.Contains(k)).ToList())
            RemoveSource(local);
    }

    /// <summary>
    /// A system arrived for an object (the official <c>unpackParticleSource</c>, llviewerobject.cpp:6411-6506). With a live source the system is applied to it,
    /// and when its max age is not zero and it or the start age changed the source's clocks restart (llviewerpartsource.cpp:472-484). With none, or one that
    /// died of age, a new source is made, unless the gate refuses.
    /// </summary>
    public void SetSource(ParticleSource record)
    {
        if (_byLocal.TryGetValue(record.LocalId, out var s) && !s.IsDead)
        {
            float prevMaxAge = s.System.MaxAge, prevStartAge = s.System.StartAge;
            s.Record = record;
            s.FullId = record.FullId;
            s.OwnerId = record.OwnerId;
            s.System = record.System;
            if (s.System.MaxAge != 0f && (prevMaxAge != s.System.MaxAge || prevStartAge != s.System.StartAge))
            {
                s.LastUpdateTime = 0f;
                s.LastPartTime = 0f;
            }
            return;
        }
        if (Gate is not null && !Gate.MayCreate(record))
            return;
        var made = new SimSource { LocalId = record.LocalId, FullId = record.FullId, OwnerId = record.OwnerId, System = record.System, Record = record };
        _sources.Add(made);
        _byLocal[record.LocalId] = made;
    }

    /// <summary>The object lost its system or was killed: the source stops (the official <c>setDead</c>). Its particles stay until their own age is up.</summary>
    public void RemoveSource(uint localId)
    {
        if (_byLocal.Remove(localId, out var s))
            s.IsDead = true;
    }

    // ---- one frame -------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// One frame (the official <c>LLViewerPartSim::updateSimulation</c>, llviewerpartsim.cpp:661-807, as far as this stage covers it): the step is the frame time
    /// clamped to 0.1 s, the sources emit, then every particle, including those made this frame, takes the step.
    /// </summary>
    public void Update(float elapsedSeconds, in ParticleCamera camera, IParticleScene scene)
    {
        float dt = Math.Clamp(elapsedSeconds, 0f, MaxStep);
        if (!Enabled)
            return;
        // Start at a random source and go up or down the list, so no source always gets the first pick (llviewerpartsim.cpp:674-688).
        int start = (int)(Rand() * _sources.Count);
        bool backwards = Rand() > 0.5f;
        StepSources(dt, camera, scene, start, backwards);
        StepParticles(dt);
    }

    /// <summary>
    /// The sources' part of a frame: llviewerpartsim.cpp:690-748. A source that is dead is taken out of the list as it is reached, and the pass is as long as the
    /// list was when it began, so the source after an erased one is not reached that frame (the official loop does the same).
    /// </summary>
    internal void StepSources(float dt, in ParticleCamera camera, IParticleScene scene, int start = 0, bool backwards = false)
    {
        int count = _sources.Count;
        int dir = backwards ? -1 : 1;
        int deldir = backwards ? -1 : 0;
        int updates = 0;
        for (int i = start; updates < count;)
        {
            if (i >= count) i = 0;
            if (i < 0) i = count - 1;
            var s = _sources[i];
            if (!s.IsDead && (Gate is null || Gate.MayUpdate(s.Record)))
                UpdateSource(s, dt, camera, scene);
            if (s.IsDead)
            {
                _sources.RemoveAt(i);
                count--;
                i += deldir;
            }
            else
            {
                i += dir;
            }
            updates++;
        }
    }

    /// <summary>LLViewerPartSourceScript::update, llviewerpartsource.cpp:130-442.</summary>
    private void UpdateSource(SimSource s, float dt, in ParticleCamera camera, IParticleScene scene)
    {
        // The object: followed every update while it is known; once it is gone the source keeps its last place and loses the object's rotation and HUD state
        // (llviewerpartsource.cpp:152-162). A record that arrives before its object waits: the official source is made with its object in hand, so this has no
        // official counterpart.
        if (!s.ObjectSeen || s.HasObject)
        {
            if (scene.TryGetSourceFrame(s.LocalId, out var frame))
            {
                s.ObjectSeen = true;
                s.HasObject = true;
                s.Position = frame.Position;
                s.ObjectRotation = frame.Rotation;
                s.IsHud = frame.IsHud;
            }
            else if (!s.ObjectSeen)
            {
                return;
            }
            else
            {
                s.HasObject = false;
            }
        }

        float oldUpdateTime = s.LastUpdateTime;
        s.LastUpdateTime += dt;
        float refRateTravelSpeed = MathF.Min(RefRate, 1f);                 // llviewerpartsource.cpp:147
        float dtUpdate = s.LastUpdateTime - s.LastPartTime;                // 149

        // The target: looked up again each update until found, then followed; when it goes the target is the source (164-190).
        if (!s.HasTarget && s.System.TargetId != Guid.Empty && scene.TryGetObjectPosition(s.System.TargetId, out var found))
        {
            s.HasTarget = true;
            s.TargetPosition = found;
        }
        else if (s.HasTarget)
        {
            if (scene.TryGetObjectPosition(s.System.TargetId, out var moved))
                s.TargetPosition = moved;
            else
                s.HasTarget = false;
        }
        if (!s.HasTarget)
            s.TargetPosition = s.Position;

        // Past its max age the source is dead. The time since the last burst is counted a second time here (192-197).
        var sys = s.System;
        if (sys.MaxAge != 0f && (sys.StartAge + s.LastUpdateTime + dtUpdate) > sys.MaxAge)
        {
            s.IsDead = true;
            return;
        }

        bool firstRun = oldUpdateTime <= 0f;                               // 210-214
        float maxTime = MathF.Max(1f, 10f * sys.BurstRate);                // 216
        dtUpdate = MathF.Min(maxTime, dtUpdate);                           // 217
        while ((dtUpdate > sys.BurstRate) || firstRun)                     // 218
        {
            firstRun = false;

            // The angular velocity turns the emission by dt * |w| about w each burst; none resets it (222-235).
            float angularMag = s.System.AngularVelocity.Length();
            if (angularMag != 0f)
                s.Rotation = OfficialMath.Then(s.Rotation, AngleAxis(dt * angularMag, s.System.AngularVelocity));
            else
                s.Rotation = Quaternion.Identity;

            // Above the limit a burst does not start (237-244); one that has started may take the count past it.
            if (_particles.Count > _maxParticleCount)
            {
                s.LastPartTime = s.LastUpdateTime;
                break;
            }

            // The greatest length the shortest side of a particle is expected to have, from the start and end scales and from their mean (246-257).
            var part = s.System.Part;
            float maxShortSide = MathF.Max(
                MathF.Max(MathF.Min(part.StartScale.X, part.StartScale.Y), MathF.Min(part.EndScale.X, part.EndScale.Y)),
                MathF.Min((part.StartScale.X + part.EndScale.X) / 2, (part.StartScale.Y + part.EndScale.Y) / 2));
            float maxDist = maxShortSide * camera.PixelMeterRatio;         // 259-262
            if (maxDist < 0.25f)
            {
                // under a pixel wide at 25 cm: useless, and mostly made by broken sources (264-271)
                s.LastPartTime = s.LastUpdateTime;
                break;
            }

            // Size against distance against max age (273-288).
            float dist = (s.Position - camera.Position).Length();
            float limitedRate = 0f;
            if (dist - maxDist > 0f)
            {
                if ((dist - maxDist) * refRateTravelSpeed > part.MaxAge - 0.2f)
                {
                    s.LastPartTime = s.LastUpdateTime;
                    break;
                }
                limitedRate = ((dist - maxDist) * refRateTravelSpeed) / part.MaxAge;
            }

            for (int i = 0; i < s.System.BurstPartCount; i++)
            {
                if (Rand() < MathF.Max(1f - BurstRate, limitedRate))       // 298-302
                    continue;
                EmitParticle(s);
            }

            s.LastPartTime = s.LastUpdateTime;                             // 439
            dtUpdate -= sys.BurstRate;                                     // 440
        }
    }

    /// <summary>One particle of a burst: llviewerpartsource.cpp:304-436.</summary>
    private void EmitParticle(SimSource s)
    {
        var sys = s.System;
        var tpl = sys.Part;
        var p = new SimParticle { Id = _nextParticleId++, SourceLocalId = s.LocalId, Source = s };
        p.Flags = tpl.Flags;
        if (s.HasObject && s.IsHud)
            p.Flags |= HudFlag;                                            // 308-311

        if ((p.Flags & ParticleFlags.Ribbon) != 0 && s.LastParticle is { } previous)
        {
            // the new particle is the parent of the one before it, and its axis is +Z turned by the object's rotation (313-324)
            previous.Parent = p;
            p.Child = previous;
            p.Axis = s.HasObject ? Vector3.Transform(Vector3.UnitZ, s.ObjectRotation) : Vector3.UnitZ;
        }
        s.LastParticle = p;

        p.MaxAge = tpl.MaxAge;
        p.StartColor = tpl.StartColor;
        p.EndColor = tpl.EndColor;
        p.Color = tpl.StartColor;
        p.StartScale = tpl.StartScale;
        p.EndScale = tpl.EndScale;
        p.Scale = tpl.StartScale;
        p.Accel = sys.PartAccel;
        p.BlendDest = tpl.BlendDest;
        p.BlendSource = tpl.BlendSource;
        p.StartGlow = tpl.StartGlow;
        p.EndGlow = tpl.EndGlow;
        p.Glow = ToGlowByte(tpl.StartGlow);

        byte pattern = sys.Pattern;
        if ((pattern & ParticleFlags.PatternDrop) != 0)
        {
            p.Position = s.Position;                                       // 346-350
            p.Velocity = Vector3.Zero;
        }
        else if ((pattern & ParticleFlags.PatternExplode) != 0)
        {
            p.Position = s.Position;                                       // 351-371
            Vector3 direction = Vector3.UnitZ;
            for (int tries = 0; ; tries++)
            {
                direction = new Vector3(Rand() * 2f - 1f, Rand() * 2f - 1f, Rand() * 2f - 1f);
                float lengthSquared = direction.LengthSquared();
                if (lengthSquared <= 1f && lengthSquared >= 0.01f)
                    break;
                if (tries >= 1000)    // the official loop has no bound; a random source that never lands in the shell would hang it
                {
                    direction = Vector3.UnitZ;
                    break;
                }
            }
            direction = Vector3.Normalize(direction);
            p.Position += sys.BurstRadius * direction;
            p.Velocity = direction * (sys.BurstSpeedMin + Rand() * (sys.BurstSpeedMax - sys.BurstSpeedMin));
        }
        else if ((pattern & ParticleFlags.PatternAngle) != 0 || (pattern & ParticleFlags.PatternAngleCone) != 0)
        {
            p.Position = s.Position;                                       // 372-422
            Vector3 direction = Vector3.UnitZ;
            float inner = sys.InnerAngle, outer = sys.OuterAngle;
            float angle = inner + Rand() * (outer - inner);                // a random angle between the inner and the outer
            if (Rand() < 0.5f)
                angle = -angle;                                            // on a random side
            direction = Vector3.Transform(direction, AngleAxis(angle, Vector3.UnitX));   // both patterns turn about X first: a flat fan in the source's Y-Z plane
            if ((pattern & ParticleFlags.PatternAngleCone) != 0)
                direction = Vector3.Transform(direction, AngleAxis(Rand() * (4f * MathF.PI), Vector3.UnitZ));   // the cone turns that fan about Z
            if ((sys.Flags & ParticleFlags.SystemUseNewAngle) == 0)
                direction = Vector3.Transform(direction, AngleAxis(outer, Vector3.UnitX));   // the deprecated extra turn by the outer angle
            if (s.HasObject)
                direction = Vector3.Transform(direction, s.ObjectRotation);
            direction = Vector3.Transform(direction, s.Rotation);
            p.Position += sys.BurstRadius * direction;
            p.Velocity = direction * (sys.BurstSpeedMin + Rand() * (sys.BurstSpeedMax - sys.BurstSpeedMin));
        }
        else
        {
            // ANGLE_CONE_EMPTY has no branch of its own in the official code, nor has any unknown pattern: the particle is made at the source and does not move (423-428)
            p.Position = s.Position;
            p.Velocity = Vector3.Zero;
        }

        // Following the source or flying linearly to a target zeroes the source's stored burst radius, for the particles after this one (430-434).
        if ((p.Flags & (ParticleFlags.FollowSource | ParticleFlags.TargetLinear)) != 0 && s.System.BurstRadius != 0f)
            s.System = s.System with { BurstRadius = 0f };

        // addPart: at the hard limit the particle is dropped (llviewerpartsim.cpp:557-569)
        if (_particles.Count < HardMaxParticles)
            _particles.Add(p);
        else
            Unlink(p);
    }

    // ---- particles -------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// The per-particle step, llviewerpartsim.cpp:276-442, as far as this stage covers it: the age, the move by velocity and acceleration (step 5, the plain
    /// branch), the colour, scale and glow interpolation (step 8), and the death test (step 9). Particles are never skipped or batched here (the official
    /// groups update hidden ones every eighth frame with eight times the step).
    /// </summary>
    private void StepParticles(float dt)
    {
        for (int i = 0; i < _particles.Count;)
        {
            var p = _particles[i];
            float cur = p.Age + dt;
            float frac = cur / p.MaxAge;

            p.Position += dt * p.Velocity;                                 // 347-349
            p.Position += 0.5f * dt * dt * p.Accel;
            p.Velocity += p.Accel * dt;

            if ((p.Flags & ParticleFlags.InterpColor) != 0)                // 374-382: start*(1-frac) + end*frac, alpha too
                p.Color = p.StartColor * (1f - frac) + p.EndColor * frac;
            if ((p.Flags & ParticleFlags.InterpScale) != 0)                // 385-390
                p.Scale = p.StartScale * (1f - frac) + p.EndScale * frac;
            p.Glow = ToGlowByte(p.StartGlow + frac * (p.EndGlow - p.StartGlow));   // 393: always, with no flag

            p.Age = cur;

            if (p.Age > p.MaxAge || p.Flags == DeadFlag)                   // 400
            {
                Unlink(p);
                _particles[i] = _particles[^1];                            // the official removal: the last one takes its place
                _particles.RemoveAt(_particles.Count - 1);
            }
            else
            {
                i++;
            }
        }
    }

    /// <summary>The official particle destructor's ribbon work, llviewerpartsim.cpp:88-110: no longer the source's last particle, and the chain closed over the gap.</summary>
    private static void Unlink(SimParticle p)
    {
        if (p.Source is { } s && ReferenceEquals(s.LastParticle, p))
            s.LastParticle = null;
        if (p.Parent is { } parent)
            parent.Child = p.Child;
        if (p.Child is { } child)
            child.Parent = p.Parent;
        p.Parent = null;
        p.Child = null;
    }

    /// <summary><c>(U8) ll_round(x * 255.f)</c>: rounded half up, and wrapped like the cast does when it is out of range.</summary>
    private static byte ToGlowByte(float glow) => unchecked((byte)(int)MathF.Floor(glow * 255f + 0.5f));

    /// <summary>The official <c>LLQuaternion(angle, axis)</c> (llquaternion.cpp): the axis need not be a unit vector, and a zero axis is no turn.</summary>
    private static Quaternion AngleAxis(float angle, Vector3 axis)
    {
        float mag = axis.Length();
        if (mag <= 1e-7f)
            return Quaternion.Identity;
        float half = angle * 0.5f;
        float s = MathF.Sin(half) / mag;
        return new Quaternion(axis.X * s, axis.Y * s, axis.Z * s, MathF.Cos(half));
    }

    // ---- the debug dump --------------------------------------------------------------------------------------------------------------

    /// <summary>One line per live particle with its whole state. For a debug window or a log (it names source local ids only, no object or owner ids).</summary>
    public string DumpParticles()
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        foreach (var p in _particles)
        {
            sb.Append(c, $"id={p.Id} src={p.SourceLocalId} flags=0x{p.Flags:X} age={p.Age:R} maxAge={p.MaxAge:R} pos={V3(p.Position)} vel={V3(p.Velocity)} accel={V3(p.Accel)}")
              .Append(c, $" color=<{p.Color.X:R},{p.Color.Y:R},{p.Color.Z:R},{p.Color.W:R}> scale=<{p.Scale.X:R},{p.Scale.Y:R}> glow={p.Glow} blend={p.BlendSource}/{p.BlendDest}")
              .Append(c, $" parent={(p.Parent is null ? "-" : p.Parent.Id.ToString(c))} child={(p.Child is null ? "-" : p.Child.Id.ToString(c))}")
              .Append('\n');
        }
        return sb.ToString();
    }

    /// <summary>One line per live source with its clocks and place. For a debug window or a log (it holds object and owner ids, so it is for the person at the keyboard only).</summary>
    public string DumpSources()
    {
        var c = CultureInfo.InvariantCulture;
        var sb = new StringBuilder();
        foreach (var s in _sources)
        {
            if (s.IsDead)
                continue;
            sb.Append(c, $"local={s.LocalId} id={s.FullId} owner={s.OwnerId} pos={V3(s.Position)} target={V3(s.TargetPosition)} hasTarget={s.HasTarget} hasObject={s.HasObject}")
              .Append(c, $" clock={s.LastUpdateTime:R} lastBurst={s.LastPartTime:R} pattern=0x{s.System.Pattern:X2} burstRate={s.System.BurstRate:R} radius={s.System.BurstRadius:R}")
              .Append(c, $" turn=<{s.Rotation.X:R},{s.Rotation.Y:R},{s.Rotation.Z:R},{s.Rotation.W:R}>")
              .Append('\n');
        }
        return sb.ToString();
    }

    private static string V3(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"<{v.X:R},{v.Y:R},{v.Z:R}>");
}
