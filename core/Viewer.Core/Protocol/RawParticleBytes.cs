// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Protocol;

/// <summary>Which object update packet a <see cref="RawParticleBytes"/> came from.</summary>
public enum RawParticleKind
{
    /// <summary>An ObjectUpdate block; the bytes are its PSBlock field.</summary>
    FullUpdate,
    /// <summary>An ObjectUpdateCompressed block; the bytes are its whole Data field (the particle blocks sit inside it, see <see cref="ExtraParams.CompressedLayout(System.ReadOnlySpan{byte}, out uint, out byte, out int)"/>).</summary>
    CompressedUpdate,
}

/// <summary>An object update's particle bytes exactly as the packet carried them, before any decoding (a capture tool's input).</summary>
public sealed record RawParticleBytes(RawParticleKind Kind, Guid FullId, uint LocalId, byte PCode, Guid OwnerId, byte[] Bytes);

/// <summary>A transport that reports the raw particle bytes of the object updates it receives.</summary>
public interface IRawParticleTransport
{
    /// <summary>Raised for every full update that carries a non-empty PSBlock and every compressed update (the listener picks out those with particle flags).</summary>
    event Action<RawParticleBytes>? RawParticleSeen;
}
