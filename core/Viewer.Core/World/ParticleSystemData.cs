// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;

namespace Viewer.Core.World;

/// <summary>
/// The flags of a particle system and of its particles, and the emission patterns, with the values the wire carries
/// (the official viewer's llmessage/llpartdata.h: LLPartSysData::LL_PART_SRC_* and LLPartData::LL_PART_*).
/// </summary>
public static class ParticleFlags
{
    /// <summary>System flag: the source's position is relative to its object (llpartdata.h:195). The official viewer never reads it.</summary>
    public const uint SystemObjectRelative = 0x01;
    /// <summary>System flag: the angle patterns use the corrected angle maths (llpartdata.h:196).</summary>
    public const uint SystemUseNewAngle = 0x02;

    public const byte PatternDrop = 0x01;
    public const byte PatternExplode = 0x02;
    public const byte PatternAngle = 0x04;
    public const byte PatternAngleCone = 0x08;
    public const byte PatternAngleConeEmpty = 0x10;

    public const uint InterpColor = 0x001;
    public const uint InterpScale = 0x002;
    public const uint Bounce = 0x004;
    public const uint Wind = 0x008;
    public const uint FollowSource = 0x010;
    public const uint FollowVelocity = 0x020;
    public const uint TargetPosition = 0x040;
    public const uint TargetLinear = 0x080;
    public const uint Emissive = 0x100;
    public const uint Beam = 0x200;
    public const uint Ribbon = 0x400;
    /// <summary>Set by the sender when the particle block carries start and end glow (llpartdata.h:122).</summary>
    public const uint DataGlow = 0x10000;
    /// <summary>Set by the sender when the particle block carries a blend factor pair (llpartdata.h:123).</summary>
    public const uint DataBlend = 0x20000;

    /// <summary>The blend factor a particle block names when it carries none: source alpha (llpartdata.h:137).</summary>
    public const byte BlendSourceAlpha = 7;
    /// <summary>The destination blend factor a particle block names when it carries none: one minus source alpha (llpartdata.h:139).</summary>
    public const byte BlendOneMinusSourceAlpha = 9;
}

/// <summary>
/// The particles one source emits (the official viewer's LLPartData). Colours are 0 to 1 per channel (RGBA), scales are
/// metres (x wide, y high), glow is 0 to 1, ages are seconds.
/// </summary>
/// <param name="Flags">The particle flags as sent, <see cref="ParticleFlags.DataGlow"/> and <see cref="ParticleFlags.DataBlend"/> included.</param>
/// <param name="BlendSource">The source blend factor (0 one, 1 zero, 2 destination colour, 3 source colour, 4 one minus destination colour, 5 one minus source colour, 7 source alpha, 9 one minus source alpha).</param>
public sealed record ParticleData(
    uint Flags, float MaxAge, Vector4 StartColor, Vector4 EndColor, Vector2 StartScale, Vector2 EndScale,
    float StartGlow, float EndGlow, byte BlendSource, byte BlendDest);

/// <summary>
/// A particle system as an object update carries it (the official viewer's LLPartSysData): when and how the source emits
/// (<see cref="Pattern"/>, rates, speeds, angles), and the particles it emits (<see cref="Part"/>). Data only; nothing here simulates.
/// </summary>
/// <param name="Crc">The sender's checksum of the system; 0 in a full update means there is no system.</param>
/// <param name="Flags">System flags, see <see cref="ParticleFlags.SystemObjectRelative"/> and <see cref="ParticleFlags.SystemUseNewAngle"/>.</param>
/// <param name="Pattern">One of the <c>ParticleFlags.Pattern*</c> values.</param>
/// <param name="MaxAge">How long the source lives in seconds; 0 is for ever.</param>
/// <param name="StartAge">The age the source already has when it is sent.</param>
/// <param name="InnerAngle">Radians.</param>
/// <param name="OuterAngle">Radians.</param>
/// <param name="BurstRate">Seconds between bursts, at least 0.01.</param>
/// <param name="AngularVelocity">Rotates the emission axis, radians per second.</param>
/// <param name="PartAccel">Acceleration of every particle, metres per second squared.</param>
/// <param name="PartImageId">The particle texture; the empty id names the viewer's default particle image.</param>
/// <param name="TargetId">The object the particles fly to (TARGET flags); empty for none.</param>
public sealed record ParticleSystemData(
    uint Crc, uint Flags, byte Pattern, float MaxAge, float StartAge, float InnerAngle, float OuterAngle,
    float BurstRate, float BurstRadius, float BurstSpeedMin, float BurstSpeedMax, byte BurstPartCount,
    Vector3 AngularVelocity, Vector3 PartAccel, Guid PartImageId, Guid TargetId, ParticleData Part);

/// <summary>The particle system of one object, with the owner the update named (the official viewer's source owner: it mutes by it).</summary>
public sealed record ParticleSource(uint LocalId, Guid FullId, Guid OwnerId, ParticleSystemData System);
