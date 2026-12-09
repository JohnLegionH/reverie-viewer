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

// What changed: the source's emission rules (LLViewerPartSourceScript::update), the per-particle step (LLViewerPartGroup::updateParticles), the groups
// (LLViewerPartGroup, LLViewerPartSim::put), the adaptive rates, shouldAddPart, shift and region cleanup are carried into C#, with the random source,
// the camera, the wind and the source objects' places passed in instead of read from globals. File and line of each rule are named at the rule. The rest of this file is our own code.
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

    /// <summary>The wind at a place (the official <c>regionp->mWind.getVelocity(regionp->getPosRegionFromAgent(pos))</c>, llviewerpartsim.cpp:315); <paramref name="regionKey"/> is what <see cref="GetRegionAt"/> gave when the particle's group was made.</summary>
    Vector3 GetWind(ulong regionKey, Vector3 positionAgent) => Vector3.Zero;

    /// <summary>The region a place lies in (the official <c>getRegionFromPosAgent</c>, llviewerpartsim.cpp:142); 0 when the scene has only one.</summary>
    ulong GetRegionAt(Vector3 positionAgent) => 0;

    /// <summary>Whether the group of particles around a place is on screen (the official <c>group->isVisible()</c>, llviewerpartsim.cpp:759); a group that is not is updated every eighth frame.</summary>
    bool IsGroupVisible(Vector3 center, float radius) => true;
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
    /// <summary>Where the particle is from its source while it follows the source (the official <c>mPosOffset</c>, zero when made).</summary>
    internal Vector3 PosOffset { get; set; }
    /// <summary>The time its group had already skipped when it joined (the official <c>mSkipOffset</c>).</summary>
    internal float SkipOffset { get; set; }
}

/// <summary>
/// A box of particles near each other (the official LLViewerPartGroup, llviewerpartsim.cpp:136-273). Particles are added to the first group they fit
/// and stepped group by group; a group that is off screen is stepped every eighth frame. The official group takes its bounds from its drawable's
/// spatial group; with no drawable it uses the box around its centre (llviewerpartsim.cpp:185-189), which is the only form here.
/// </summary>
internal sealed class ParticleGroup
{
    private const float Sqrt3 = 1.73205080756888f;    // F_SQRT3, llmath.h:61

    public uint Id { get; init; }
    public ulong Region { get; init; }
    public Vector3 Center { get; private set; }
    public float BoxRadius { get; }
    public bool Hud { get; init; }
    public bool Uniform { get; set; } = true;
    public float SkippedTime { get; set; }
    public readonly List<SimParticle> Particles = new();
    private Vector3 _min, _max;

    public ParticleGroup(Vector3 center, float boxSide)
    {
        Center = center;
        BoxRadius = Sqrt3 * boxSide * 0.5f;
        var extents = new Vector3(BoxRadius);
        _min = center - extents;
        _max = center + extents;
    }

    /// <summary>llviewerpartsim.cpp:223-247.</summary>
    public bool PosInGroup(Vector3 pos, float desiredSize)
    {
        if (pos.X < _min.X || pos.Y < _min.Y || pos.Z < _min.Z)
            return false;
        if (pos.X > _max.X || pos.Y > _max.Y || pos.Z > _max.Z)
            return false;
        if (desiredSize > 0 && (desiredSize < BoxRadius * 0.5f || desiredSize > BoxRadius * 2f))
            return false;
        return true;
    }

    public void Shift(Vector3 offset)
    {
        Center += offset;
        _min += offset;
        _max += offset;
        foreach (var p in Particles)
            p.Position += offset;
    }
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
/// Simulates the particles of the particle sources the world carries. Sources emit by the official rules; particles age, move and fade by the official
/// per-particle step (llviewerpartsim.cpp:276-442), are kept in groups of nearby particles, and the rates adapt every 16 frames. Nothing is drawn.
/// <para>
/// Left for the later stages, as hooks: the owner mute and the avatar-based filters (<see cref="IParticleGate"/>) and the budgets (<see cref="MaxParticleCount"/>,
/// <see cref="Enabled"/>). The official group's bounds come from the renderer's spatial group when it has one; here they are always the box around the
/// group's centre (llviewerpartsim.cpp:185-189).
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
    private readonly List<ParticleGroup> _groups = new();
    private uint _nextParticleId = 1;

    /// <summary>How many particles have been made since the simulator began (their ids run from 1); the allocation test counts the particle objects the frames made.</summary>
    internal uint ParticlesMade => _nextParticleId - 1;
    private uint _nextGroupId = 1;
    private int _count;                      // sParticleCount: raised when a group takes a particle, lowered when a group's pass has removed some
    private int _maxParticleCount = 4096;
    private ParticleCamera _camera;
    private IParticleScene? _scene;

    // llviewerpartsim.cpp:46, 58-63
    private const float BoxSide = 16f;                                           // PART_SIM_BOX_SIDE
    private const float ThrottleThreshold = 0.9f;                                // PART_THROTTLE_THRESHOLD
    private const float ThrottleRescale = ThrottleThreshold / (1.0f - ThrottleThreshold);   // PART_THROTTLE_RESCALE
    private const float MaxMagnitudeSquared = 1000000f * 1000000f;               // put: the largest distance from the origin, squared
    private const float MinFrameRateForNewParticles = 4f;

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

    /// <summary>
    /// The frame number the 16-frame rules and the hidden-group schedule count by (the official <c>LLDrawable::getCurrentFrame()</c>); it goes up by one
    /// at the end of each <see cref="Update"/>. The host may set it to its own frame number. It starts at 1, as the official counter has already moved on
    /// by the time the first simulation frame runs.
    /// </summary>
    public uint Frame { get; set; } = 1;

    /// <summary>The viewer's clamped frame rate (<c>gFPSClamped</c>), which <see cref="ShouldAddPart"/> reads; the host sets it.</summary>
    public float FpsClamped { get; set; } = 60f;

    /// <summary>The number of live particles (<c>sParticleCount</c>).</summary>
    public int ParticleCount => _count;

    /// <summary>How many groups of nearby particles there are.</summary>
    public int GroupCount => _groups.Count;

    /// <summary>Every live particle, group by group.</summary>
    public IReadOnlyList<SimParticle> Particles => _groups.SelectMany(g => g.Particles).ToList();

    /// <summary>The groups of particles as they stand, for the drawing (<see cref="ParticleDraw"/>); not a copy, and not to be changed.</summary>
    internal IReadOnlyList<ParticleGroup> DrawGroups => _groups;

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
        // the same list as last time, and every record in it already has its source: nothing to do (a record the gate refused is tried again each time)
        if (ReferenceEquals(records, _lastSynced) && _lastSyncedAll)
            return;
        _seen.Clear();
        bool all = true;
        foreach (var r in records)
        {
            _seen.Add(r.LocalId);
            if (_byLocal.TryGetValue(r.LocalId, out var s) && ReferenceEquals(s.Record, r))
                continue;
            SetSource(r);
            if (!_byLocal.TryGetValue(r.LocalId, out var made) || !ReferenceEquals(made.Record, r))
                all = false;
        }
        _gone.Clear();
        foreach (var local in _byLocal.Keys)
            if (!_seen.Contains(local))
                _gone.Add(local);
        foreach (var local in _gone)
            RemoveSource(local);
        _lastSynced = records;
        _lastSyncedAll = all;
    }

    private readonly HashSet<uint> _seen = new();
    private readonly List<uint> _gone = new();
    private IReadOnlyList<ParticleSource>? _lastSynced;
    private bool _lastSyncedAll;

    /// <summary>
    /// A system arrived for an object (the official <c>unpackParticleSource</c>, llviewerobject.cpp:6411-6506). With a live source the system is applied to it,
    /// and when its max age is not zero and it or the start age changed the source's clocks restart (llviewerpartsource.cpp:472-484). With none, or one that
    /// died of age, a new source is made, unless the gate refuses.
    /// </summary>
    public void SetSource(ParticleSource record)
    {
        _lastSynced = null;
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
        _lastSynced = null;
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
        StepGroups(dt, scene);
        AdaptRates();
        Frame++;
    }

    // ---- groups, the rates, shift and cleanup ----------------------------------------------------------------------------------------

    /// <summary>
    /// The groups' part of a frame, llviewerpartsim.cpp:750-786: a group that is on screen is stepped every frame; one that is not is stepped when
    /// <c>(frame + its id) % 8 == 0</c> with eight times the frame time, and otherwise adds the frame time to the time it has skipped. A group left with
    /// no particles is removed. Groups made during this pass wait for the next frame.
    /// </summary>
    private void StepGroups(float dt, IParticleScene scene)
    {
        int count = _groups.Count;
        for (int i = 0; i < count; i++)
        {
            var group = _groups[i];
            int visirate = scene.IsGroupVisible(group.Center, group.BoxRadius) ? 1 : 8;
            if ((Frame + group.Id) % (uint)visirate == 0)
            {
                StepParticles(group, dt * visirate, scene);
                group.SkippedTime = 0f;
                if (group.Particles.Count == 0)
                {
                    _groups.RemoveAt(i);
                    i--;
                    count--;
                }
            }
            else
            {
                group.SkippedTime += dt;
            }
        }
    }

    /// <summary>The adaptive reference rate (llviewerpartsim.cpp:787-802) and the burst-rate factor (809-838), both every 16th frame.</summary>
    private void AdaptRates()
    {
        if (Frame % 16 == 0)
        {
            if (_count > _maxParticleCount * 0.875f && RefRate < 2.0f)
            {
                RefRate *= 2.0f;                                           // PART_ADAPT_RATE_MULT
            }
            else if (_count < _maxParticleCount * 0.5f && RefRate > 0.03125f)
            {
                RefRate *= 0.5f;                                           // PART_ADAPT_RATE_MULT_RECIP
            }
        }

        if ((Frame & 0xf) != 0)
            return;
        if (_count >= HardMaxParticles)
        {
            BurstRate = 0f;
        }
        else if (_count > 0)
        {
            if (BurstRate > 0.0000001f)
            {
                float totalParticles = _count / BurstRate;                 // estimated
                float newRate = LlClamp(0.9f * _maxParticleCount / totalParticles, 0f, 1f);
                float deltaRateThreshold = MathF.Min(0.1f * MathF.Max(newRate, BurstRate), 0.1f);
                float deltaRate = LlClamp(newRate - BurstRate, -1.0f * deltaRateThreshold, deltaRateThreshold);
                BurstRate = LlClamp(BurstRate + 0.5f * deltaRate, 0f, 1f);
            }
            else
            {
                BurstRate += 0.0000001f;
            }
        }
        else
        {
            BurstRate += 0.00125f;
        }
    }

    /// <summary>
    /// Whether a viewer-made source should add one more particle (<c>LLViewerPartSim::shouldAddPart</c>, llviewerpartsim.cpp:528-555): never at the hard
    /// limit; over nine tenths of the limit with a probability that rises to one at the limit; never while the frame rate is under four. The official
    /// script sources do not call it (only the chat, spiral and beam sources do, llviewerpartsource.cpp:636, 784, 903); it is here for the stages that
    /// make those.
    /// </summary>
    public bool ShouldAddPart()
    {
        if (_count >= HardMaxParticles)
            return false;
        if (_count > ThrottleThreshold * _maxParticleCount)
        {
            float frac = (float)_count / _maxParticleCount;
            frac -= ThrottleThreshold;
            frac *= ThrottleRescale;
            if (Rand() < frac)
                return false;
        }
        return FpsClamped >= MinFrameRateForNewParticles;
    }

    /// <summary>The region moved: every source, its target and every group and particle move by the offset (<c>LLViewerPartSim::shift</c>, llviewerpartsim.cpp:639-657).</summary>
    public void Shift(Vector3 offset)
    {
        foreach (var s in _sources)
        {
            s.Position += offset;
            s.TargetPosition += offset;
        }
        foreach (var g in _groups)
            g.Shift(offset);
    }

    /// <summary>
    /// A region went away: the groups of that region, and the particles in them, are removed (<c>cleanupRegion</c>, llviewerpartsim.cpp:856-868; the group's
    /// destructor lowers the count, 197-209). Sources are not touched.
    /// </summary>
    public void CleanupRegion(ulong regionKey)
    {
        for (int i = 0; i < _groups.Count;)
        {
            var g = _groups[i];
            if (g.Region != regionKey)
            {
                i++;
                continue;
            }
            foreach (var p in g.Particles)
                Unlink(p);
            _count -= g.Particles.Count;
            _groups.RemoveAt(i);
        }
    }

    /// <summary>
    /// The sources' part of a frame: llviewerpartsim.cpp:690-748. A source that is dead is taken out of the list as it is reached, and the pass is as long as the
    /// list was when it began, so the source after an erased one is not reached that frame (the official loop does the same).
    /// </summary>
    internal void StepSources(float dt, in ParticleCamera camera, IParticleScene scene, int start = 0, bool backwards = false)
    {
        _camera = camera;
        _scene = scene;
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
            if (_count > _maxParticleCount)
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
        if (_count < HardMaxParticles)
            Put(p);
        else
            Unlink(p);
    }

    // ---- groups: where a particle goes ------------------------------------------------------------------------------------------------

    /// <summary>The size a particle's group box is made for: a quarter of its distance from the camera, between half its scale's length and two box sides (llviewerpartsim.cpp:68-73).</summary>
    private float CalcDesiredSize(Vector3 pos, Vector2 scale)
        => LlClamp((pos - _camera.Position).Length() / 4f, scale.Length() * 0.5f, BoxSide * 2f);

    /// <summary>
    /// <c>LLViewerPartSim::put</c> (llviewerpartsim.cpp:572-627): a particle further than a million metres from the origin, or not finite, is dropped;
    /// otherwise it goes to the first group it fits, or to a new group made around it. A dropped particle is deleted (its destructor's ribbon work runs).
    /// </summary>
    private ParticleGroup? Put(SimParticle p)
    {
        ParticleGroup? result = null;
        var pos = p.Position;
        if (pos.LengthSquared() > MaxMagnitudeSquared || !float.IsFinite(pos.X) || !float.IsFinite(pos.Y) || !float.IsFinite(pos.Z))
        {
            // out of range: not kept
        }
        else
        {
            float desiredSize = CalcDesiredSize(pos, p.Scale);
            for (int i = 0; i < _groups.Count; i++)
            {
                if (TryAdd(_groups[i], p, desiredSize))
                {
                    result = _groups[i];
                    break;
                }
            }
            if (result is null)
            {
                // it fitted no group: make one around it (the group is HUD when the particle is, and uniform when the particle is)
                var group = new ParticleGroup(pos, desiredSize)
                {
                    Id = _nextGroupId++,
                    Region = _scene?.GetRegionAt(pos) ?? 0,
                    Hud = (p.Flags & HudFlag) != 0,
                    Uniform = IsUniform(p),
                };
                _groups.Add(group);
                if (TryAdd(group, p, -1f))
                    result = group;
                else
                    _groups.RemoveAt(_groups.Count - 1);
            }
        }
        if (result is null)
            Unlink(p);
        return result;
    }

    private static bool IsUniform(SimParticle p) => p.Scale.X == p.Scale.Y && (p.Flags & ParticleFlags.FollowVelocity) == 0;

    /// <summary><c>LLViewerPartGroup::addPart</c>, llviewerpartsim.cpp:250-273: a HUD particle needs a HUD group; the particle must be in the box, of a fitting size, and as uniform (equal sides, not turned to its velocity) as the group.</summary>
    private bool TryAdd(ParticleGroup group, SimParticle p, float desiredSize)
    {
        if ((p.Flags & HudFlag) != 0 && !group.Hud)
            return false;
        bool uniform = IsUniform(p);
        if (!group.PosInGroup(p.Position, desiredSize) || (group.Uniform && !uniform) || (!group.Uniform && uniform))
            return false;
        group.Particles.Add(p);
        p.SkipOffset = group.SkippedTime;
        _count++;
        return true;
    }

    private static float LlClamp(float a, float min, float max) => a < min ? min : a > max ? max : a;   // llclamp, lldefs.h:234-261

    // ---- particles -------------------------------------------------------------------------------------------------------------------

    /// <summary>
    /// <c>LLViewerPartGroup::updateParticles</c>, llviewerpartsim.cpp:276-442, for one group: each particle's step is the group's step plus the time the
    /// group skipped, less what it had skipped when it joined; it follows its source, takes the wind, flies to its target, moves, bounces, fades and ages,
    /// and is removed when it is too old or flagged dead; one that left the group's box goes to another group.
    /// </summary>
    private void StepParticles(ParticleGroup group, float lastDt, IParticleScene scene)
    {
        int end = group.Particles.Count;
        var list = group.Particles;
        for (int i = 0; i < list.Count;)
        {
            var p = list[i];
            var src = p.Source!;
            float dt = lastDt + group.SkippedTime - p.SkipOffset;          // 292-293
            p.SkipOffset = 0f;

            float cur = p.Age + dt;                                        // 296-297
            float frac = cur / p.MaxAge;

            if ((p.Flags & ParticleFlags.FollowSource) != 0)               // 300-304: drift with the source
                p.Position = src.Position + p.PosOffset;

            if ((p.Flags & ParticleFlags.Wind) != 0)                       // 312-316
            {
                p.Velocity *= 1f - 0.1f * dt;
                p.Velocity += 0.1f * dt * scene.GetWind(group.Region, p.Position);
            }

            if ((p.Flags & ParticleFlags.TargetPosition) != 0)             // 319-334: steer the velocity towards the target
            {
                float remaining = p.MaxAge - p.Age;
                float step = dt / remaining;
                step = LlClamp(step, 0f, 0.1f);
                step *= 5f;
                Vector3 deltaPos = src.TargetPosition - p.Position;
                deltaPos /= remaining;
                p.Velocity *= 1f - step;
                p.Velocity += step * deltaPos;
            }

            if ((p.Flags & ParticleFlags.TargetLinear) != 0)               // 337-343: on the line from the source to the target, by the fraction of its life
            {
                Vector3 deltaPos = src.TargetPosition - src.Position;
                p.Position = src.Position;
                p.Position += frac * deltaPos;
                p.Velocity = deltaPos;
            }
            else
            {
                p.Position += dt * p.Velocity;                             // 347-349
                p.Position += 0.5f * dt * dt * p.Accel;
                p.Velocity += p.Accel * dt;
            }

            if ((p.Flags & ParticleFlags.Bounce) != 0)                     // 353-363: against the height of the source
            {
                float dz = p.Position.Z - src.Position.Z;
                if (dz < 0)
                {
                    p.Position += new Vector3(0, 0, -2f * dz);
                    p.Velocity = new Vector3(p.Velocity.X, p.Velocity.Y, p.Velocity.Z * -0.75f);
                }
            }

            if ((p.Flags & ParticleFlags.FollowSource) != 0)               // 367-371: remember where it is from the source
                p.PosOffset = p.Position - src.Position;

            if ((p.Flags & ParticleFlags.InterpColor) != 0)                // 374-382: start*(1-frac) + end*frac, alpha too
                p.Color = p.StartColor * (1f - frac) + p.EndColor * frac;
            if ((p.Flags & ParticleFlags.InterpScale) != 0)                // 385-390
                p.Scale = p.StartScale * (1f - frac) + p.EndScale * frac;
            p.Glow = ToGlowByte(p.StartGlow + frac * (p.EndGlow - p.StartGlow));   // 393: always, with no flag

            p.Age = cur;

            if (p.Age > p.MaxAge || p.Flags == DeadFlag)                   // 400-405: the last particle takes its place
            {
                Unlink(p);
                list[i] = list[^1];
                list.RemoveAt(list.Count - 1);
            }
            else if (!group.PosInGroup(p.Position, CalcDesiredSize(p.Position, p.Scale)))   // 408-415: left the box
            {
                list[i] = list[^1];
                list.RemoveAt(list.Count - 1);
                Put(p);                                                    // it joins another group (or is dropped) and is counted there
            }
            else
            {
                i++;
            }
        }

        int removed = end - list.Count;                                    // 423-432
        if (removed > 0)
            _count -= removed;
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
        foreach (var p in Particles)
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
