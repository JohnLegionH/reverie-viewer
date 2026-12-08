// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Security.Cryptography;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The picture a particle with no texture is drawn with: the official viewer's own file, bundled unchanged.</summary>
public class ParticleDefaultTextureTests
{
    // SHA-256 of indra/newview/skins/default/textures/pixiesmall.j2c in the Second Life viewer's source (release 26.4); the bundled copy must not change
    private const string OfficialSha256 = "1b65031a18ea39bcfc3ec95ea6a3dfa0c65cb71ff1f728cd9ce044d827f3e7af";

    [Fact]
    public void The_bundled_picture_is_the_official_file_byte_for_byte()
    {
        var bytes = ParticleDefaultTexture.Codestream();
        Assert.Equal(2845, bytes.Length);
        Assert.Equal(OfficialSha256, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }

    [Fact]
    public void The_picture_decodes_to_128_by_128_with_a_soft_alpha()
    {
        var t = ParticleDefaultTexture.Decoded();
        Assert.NotNull(t);
        Assert.Equal(128, t!.Width);
        Assert.Equal(128, t.Height);
        Assert.Equal(128 * 128 * 4, t.Rgba.Length);
        byte AlphaAt(int x, int y) => t.Rgba[(y * 128 + x) * 4 + 3];
        // a particle picture is a soft shape in the middle with clear corners
        Assert.True(AlphaAt(64, 64) > 128, $"centre alpha {AlphaAt(64, 64)}");
        Assert.True(AlphaAt(0, 0) < 16, $"corner alpha {AlphaAt(0, 0)}");
        Assert.True(AlphaAt(127, 127) < 16, $"corner alpha {AlphaAt(127, 127)}");
    }

    [Fact]
    public void The_picture_is_decoded_once()
    {
        Assert.Same(ParticleDefaultTexture.Decoded(), ParticleDefaultTexture.Decoded());
    }
}
