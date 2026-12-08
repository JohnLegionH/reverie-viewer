// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Reflection;
using Viewer.Core.Protocol;

namespace Viewer.Core.World;

/// <summary>
/// The picture a particle is drawn with when its system names no texture: the official viewer's <c>pixiesmall.j2c</c> (llviewertexturelist.cpp:128,
/// llviewerobject.cpp:6444-6455), a 128 x 128 picture with an alpha channel. The bundled file is a byte-identical copy of the one in the viewer's repository
/// (skins/default/textures/pixiesmall.j2c; THIRD-PARTY-NOTICES.md). It is decoded once, on first use.
/// </summary>
public static class ParticleDefaultTexture
{
    // Both are made once from the bundled file and never change, so one copy serves every session.
    private static readonly Lazy<byte[]> Bytes = new(Load);
    private static readonly Lazy<Viewer.Core.Imaging.DecodedTexture?> Picture = new(() => LmvTexture.Decode(Bytes.Value).Texture);

    private static byte[] Load()
    {
        using var s = typeof(ParticleDefaultTexture).Assembly.GetManifestResourceStream("pixiesmall.j2c")
            ?? throw new InvalidOperationException("the default particle picture is not bundled");
        using var m = new MemoryStream();
        s.CopyTo(m);
        return m.ToArray();
    }

    /// <summary>The JPEG 2000 codestream as bundled.</summary>
    public static byte[] Codestream() => Bytes.Value;

    /// <summary>The decoded picture (full size, RGBA, no mipmaps); null when the codestream will not decode.</summary>
    public static Viewer.Core.Imaging.DecodedTexture? Decoded() => Picture.Value;
}
