// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;

namespace Viewer.Core.World;

/// <summary>The engine's built-in blend modes a particle batch is drawn with (the Godot spatial shader modes blend_mix, blend_add, blend_premul_alpha and blend_mul).</summary>
public enum ParticleBlendMode : byte
{
    /// <summary>Result = S * a + D * (1 - a).</summary>
    Mix,
    /// <summary>Result = S * a + D.</summary>
    Add,
    /// <summary>Result = S + D * (1 - a).</summary>
    PremulAlpha,
    /// <summary>Result = S * D.</summary>
    Mul,
}

/// <summary>What the particle shader writes as the colour (S) the engine's blend mode takes, from the particle's colour <c>c</c> (texture times vertex colour) and alpha <c>a</c>.</summary>
public enum ParticleColourOut : byte
{
    /// <summary>c.</summary>
    Source,
    /// <summary>0.</summary>
    Zero,
    /// <summary>c * a.</summary>
    SourceTimesAlpha,
    /// <summary>c * (1 - a).</summary>
    SourceTimesOneMinusAlpha,
    /// <summary>c * c.</summary>
    SourceSquared,
    /// <summary>c * (1 - c).</summary>
    SourceTimesOneMinusSource,
    /// <summary>1 - c.</summary>
    OneMinusSource,
}

/// <summary>What the particle shader writes as the alpha (a') the engine's blend mode takes, from the particle's alpha <c>a</c>.</summary>
public enum ParticleAlphaOut : byte
{
    /// <summary>1.</summary>
    One,
    /// <summary>a.</summary>
    SourceAlpha,
    /// <summary>1 - a.</summary>
    OneMinusSourceAlpha,
}

/// <summary>
/// How one source and destination blend factor pair of a particle is drawn: the engine blend mode, and what the shader writes as colour and alpha for
/// that mode. <see cref="Exact"/> pairs give, for every colour, alpha and background, the colour the official viewer's blend function gives;
/// the others are the nearest mode and <see cref="Difference"/> says in one line what looks different.
/// </summary>
public readonly record struct ParticleBlendMapping(
    byte Source, byte Dest, ParticleBlendMode Mode, ParticleColourOut Colour, ParticleAlphaOut Alpha, bool Exact, string Difference);

/// <summary>
/// The blend factor pairs a particle can carry (llpartdata.h:128-141, the values <c>LLPartData::validBlendFunc</c> accepts: 0 one, 1 zero, 2 destination colour,
/// 3 source colour, 4 one minus destination colour, 5 one minus source colour, 7 source alpha, 9 one minus source alpha) and how the engine draws each.
/// The official viewer hands the pair to OpenGL as it is (llvopartgroup.cpp:201-209, lldrawpoolalpha.cpp:802); the engine's spatial shaders have only a
/// handful of fixed blend modes, so the pairs that cannot be written as one of them with the shader's help are drawn with the nearest mode.
/// <para>
/// A pair is exact when the result S*sf + D*df can be written in one mode with a colour and an alpha the shader computes from the particle's own colour
/// and alpha: a destination factor of one, zero, source alpha or one minus source alpha (add; mix with alpha 1; premultiplied alpha with alpha 1 - a or a)
/// with a source factor that depends on the particle alone, plus the three pairs whose whole result is the background times a colour (multiply).
/// Whatever uses the destination colour as a factor of the source, or the colour of the particle as a factor of the background beside a source term, cannot.
/// </para>
/// </summary>
public static class ParticleBlend
{
    public const byte One = 0, Zero = 1, DestColour = 2, SourceColour = 3, OneMinusDestColour = 4, OneMinusSourceColour = 5, SourceAlpha = 7, OneMinusSourceAlpha = 9;

    private static readonly IReadOnlyList<byte> Valid = Array.AsReadOnly<byte>([One, Zero, DestColour, SourceColour, OneMinusDestColour, OneMinusSourceColour, SourceAlpha, OneMinusSourceAlpha]);

    /// <summary>The factor values a particle may carry.</summary>
    public static IReadOnlyList<byte> ValidFactors => Valid;

    public static bool IsValid(byte factor) => Valid.Contains(factor);

    private static readonly IReadOnlyDictionary<(byte, byte), ParticleBlendMapping> Table = Build();

    /// <summary>The drawing of a pair. A pair with an unsupported factor (destination alpha, one minus destination alpha, or a value above 9) is the default pair's.</summary>
    public static ParticleBlendMapping Map(byte source, byte dest)
        => Table.TryGetValue((source, dest), out var m) ? m : Table[(SourceAlpha, OneMinusSourceAlpha)];

    /// <summary>Every pair of valid factors, 64 of them.</summary>
    public static IReadOnlyList<ParticleBlendMapping> All => Table.Values.OrderBy(m => m.Source).ThenBy(m => m.Dest).ToList();

    /// <summary>
    /// What the official viewer's blend gives: S*sf + D*df per channel, with S the particle's colour, <paramref name="a"/> its alpha and D the background.
    /// Colours in linear light, 0 to 1 (or beyond, for light added).
    /// </summary>
    public static Vector3 Reference(byte source, byte dest, Vector3 s, float a, Vector3 d)
        => s * Factor(source, s, a, d) + d * Factor(dest, s, a, d);

    /// <summary>What the engine's blend mode gives for what the pair's mapping makes the shader write.</summary>
    public static Vector3 Drawn(ParticleBlendMapping m, Vector3 s, float a, Vector3 d)
    {
        var c = ColourOf(m.Colour, s, a);
        float aa = m.Alpha switch { ParticleAlphaOut.One => 1f, ParticleAlphaOut.SourceAlpha => a, _ => 1f - a };
        return m.Mode switch
        {
            ParticleBlendMode.Mix => c * aa + d * (1f - aa),
            ParticleBlendMode.Add => c * aa + d,
            ParticleBlendMode.PremulAlpha => c + d * (1f - aa),
            _ => c * d,
        };
    }

    /// <summary>The colour the shader writes (the formula of <see cref="ParticleColourOut"/>).</summary>
    public static Vector3 ColourOf(ParticleColourOut o, Vector3 c, float a) => o switch
    {
        ParticleColourOut.Source => c,
        ParticleColourOut.Zero => Vector3.Zero,
        ParticleColourOut.SourceTimesAlpha => c * a,
        ParticleColourOut.SourceTimesOneMinusAlpha => c * (1f - a),
        ParticleColourOut.SourceSquared => c * c,
        ParticleColourOut.SourceTimesOneMinusSource => c * (Vector3.One - c),
        _ => Vector3.One - c,
    };

    private static Vector3 Factor(byte f, Vector3 s, float a, Vector3 d) => f switch
    {
        One => Vector3.One,
        Zero => Vector3.Zero,
        DestColour => d,
        SourceColour => s,
        OneMinusDestColour => Vector3.One - d,
        OneMinusSourceColour => Vector3.One - s,
        SourceAlpha => new Vector3(a),
        _ => new Vector3(1f - a),
    };

    private static Dictionary<(byte, byte), ParticleBlendMapping> Build()
    {
        var t = new Dictionary<(byte, byte), ParticleBlendMapping>();
        foreach (var sf in Valid)
            foreach (var df in Valid)
                t[(sf, df)] = MapPair(sf, df);
        return t;
    }

    // the colour a source factor that depends on the particle alone gives: S * sf
    private static ParticleColourOut SourceTerm(byte sf) => sf switch
    {
        One => ParticleColourOut.Source,
        Zero => ParticleColourOut.Zero,
        SourceColour => ParticleColourOut.SourceSquared,
        OneMinusSourceColour => ParticleColourOut.SourceTimesOneMinusSource,
        SourceAlpha => ParticleColourOut.SourceTimesAlpha,
        _ => ParticleColourOut.SourceTimesOneMinusAlpha,   // one minus source alpha
    };

    private static bool DependsOnBackground(byte f) => f is DestColour or OneMinusDestColour;

    private static ParticleBlendMapping MapPair(byte sf, byte df)
    {
        // the three pairs that are the background times a colour: multiply
        if (sf == DestColour && df == Zero) return new(sf, df, ParticleBlendMode.Mul, ParticleColourOut.Source, ParticleAlphaOut.One, true, "");
        if (sf == Zero && df == SourceColour) return new(sf, df, ParticleBlendMode.Mul, ParticleColourOut.Source, ParticleAlphaOut.One, true, "");
        if (sf == Zero && df == OneMinusSourceColour) return new(sf, df, ParticleBlendMode.Mul, ParticleColourOut.OneMinusSource, ParticleAlphaOut.One, true, "");

        // a destination factor of one, zero, source alpha or one minus source alpha, with a source factor of the particle alone: exact
        if (df is One or Zero or SourceAlpha or OneMinusSourceAlpha && !DependsOnBackground(sf))
        {
            // the two common pairs are written the way they read: mix and add with the particle's own alpha
            if (sf == SourceAlpha && df == OneMinusSourceAlpha) return new(sf, df, ParticleBlendMode.Mix, ParticleColourOut.Source, ParticleAlphaOut.SourceAlpha, true, "");
            if (sf == SourceAlpha && df == One) return new(sf, df, ParticleBlendMode.Add, ParticleColourOut.Source, ParticleAlphaOut.SourceAlpha, true, "");
            var colour = SourceTerm(sf);
            return df switch
            {
                One => new(sf, df, ParticleBlendMode.Add, colour, ParticleAlphaOut.One, true, ""),
                Zero => new(sf, df, ParticleBlendMode.Mix, colour, ParticleAlphaOut.One, true, ""),
                SourceAlpha => new(sf, df, ParticleBlendMode.PremulAlpha, colour, ParticleAlphaOut.OneMinusSourceAlpha, true, ""),
                _ => new(sf, df, ParticleBlendMode.PremulAlpha, colour, ParticleAlphaOut.SourceAlpha, true, ""),
            };
        }

        // not exact: the particle's own colour stands for a source factor that reads the background, and a destination factor that reads colours
        // stands for the nearest one of the four above
        byte nsf = DependsOnBackground(sf) ? One : sf;
        byte ndf = df switch
        {
            SourceColour => One,                      // background times the particle's colour: brightens, so added
            OneMinusSourceColour => OneMinusSourceAlpha,   // background times (1 - colour): darkens by the particle's strength, so its alpha stands in
            DestColour => One,                        // the background squared: brightens the bright parts, so added
            OneMinusDestColour => Zero,               // the background times its own inverse: close to nothing of the background is kept
            _ => df,
        };
        var near = MapPair(nsf, ndf);
        return near with { Source = sf, Dest = df, Exact = false, Difference = DifferenceOf(sf, df) };
    }

    private static string DifferenceOf(byte sf, byte df)
    {
        if (DependsOnBackground(sf) && df is One or Zero or SourceAlpha or OneMinusSourceAlpha)
            return "the particle's colour is added or laid over the background as it is; the official viewer scales it by the background's own colour first, so its effect follows the picture behind it";
        return df switch
        {
            SourceColour => "the background is brightened by adding the particle's colour; the official viewer multiplies the background by that colour, so dark parts of the background stay dark",
            OneMinusSourceColour => "the background is dimmed evenly by the particle's alpha; the official viewer dims each colour channel by its own amount, so a coloured particle tints the background less",
            DestColour => "the background is brightened by adding the particle's colour; the official viewer multiplies the background by itself, so bright parts of the background gain much more and dark parts none",
            _ => "the background is mostly covered by the particle; the official viewer keeps the middle tones of the background (the background times its own inverse) and drops the dark and bright ends",
        };
    }
}
