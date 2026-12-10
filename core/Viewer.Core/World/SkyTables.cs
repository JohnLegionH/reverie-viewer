// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Numerics;

namespace Viewer.Core.World;

/// <summary>
/// What the renderer's sky textures hold for one sky frame, as the bytes it hands to the engine (32-bit floats, four to a
/// texel): the dome's colours, the cloud layer's two profiles, and under a tone-mapped sky the sky probe's irradiance map.
/// Pure arithmetic over immutable inputs, so it can be made on any thread.
/// </summary>
public sealed record SkyTables(SkyFrame Frame, bool Hdr, byte[] Dome, byte[]? CloudSun, byte[]? CloudAmbient, Vector3[][]? Irradiance, byte[]? ProbeAtlas)
{
    public static SkyTables Build(SkyFrame f, bool hdr, bool clouds, SkyProbe.WorldSample? world)
    {
        var dome = DomeBytes(f, hdr);
        var (sun, amb) = clouds ? CloudBytes(f) : default;
        var irradiance = hdr ? SkyProbe.Irradiance(f, 1f, world) : null;
        return new(f, hdr, dome, sun, amb, irradiance, irradiance is null ? null : AtlasBytes(irradiance));
    }

    /// <summary>The dome's colour at each elevation (columns) and angle from the light (rows).</summary>
    public static byte[] DomeBytes(SkyFrame f, bool hdr)
    {
        var profile = hdr ? SkyLighting.DomeProfileHdr(f) : SkyLighting.DomeProfile(f);
        var bytes = new byte[profile.Length * 16];
        for (int k = 0; k < profile.Length; k++) Put(bytes, k * 16, profile[k].X, profile[k].Y, profile[k].Z, 1f);
        return bytes;
    }

    /// <summary>The cloud layer's sun colour with altitude blend, and its ambient colour, over the same grid as the dome.</summary>
    public static (byte[] Sun, byte[] Ambient) CloudBytes(SkyFrame f)
    {
        const int pw = SkyLighting.DomeElevations, ph = SkyLighting.DomeAzimuths;
        var sun = new byte[pw * ph * 16];
        var amb = new byte[pw * ph * 16];
        for (int j = 0; j < ph; j++)
            for (int k = 0; k < pw; k++)
            {
                var t = CloudLighting.VertexTerms(f, SkyLighting.DomeElevation(k, pw), SkyLighting.DomeAzimuth(j, ph));
                int o = (j * pw + k) * 16;
                Put(sun, o, t.Sun.X, t.Sun.Y, t.Sun.Z, t.AltitudeBlend);
                Put(amb, o, t.Ambient.X, t.Ambient.Y, t.Ambient.Z, 1f);
            }
        return (sun, amb);
    }

    /// <summary>The irradiance map as the one picture the shaders read (<see cref="SkyProbe.Atlas"/>).</summary>
    public static byte[] AtlasBytes(Vector3[][] irradiance)
    {
        var rgb = SkyProbe.Atlas(irradiance);
        var bytes = new byte[SkyProbe.AtlasWidth * SkyProbe.AtlasHeight * 16];
        for (int k = 0; k < SkyProbe.AtlasWidth * SkyProbe.AtlasHeight; k++) Put(bytes, k * 16, rgb[k * 3], rgb[k * 3 + 1], rgb[k * 3 + 2], 1f);
        return bytes;
    }

    private static void Put(byte[] b, int o, float x, float y, float z, float w)
    {
        BitConverter.TryWriteBytes(new Span<byte>(b, o, 4), x);
        BitConverter.TryWriteBytes(new Span<byte>(b, o + 4, 4), y);
        BitConverter.TryWriteBytes(new Span<byte>(b, o + 8, 4), z);
        BitConverter.TryWriteBytes(new Span<byte>(b, o + 12, 4), w);
    }
}
