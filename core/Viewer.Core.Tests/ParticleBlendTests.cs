// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The blend factor pairs a particle can carry and how the engine draws them. The reference is the blend the official viewer asks OpenGL for:
/// result = source * source factor + background * destination factor, per channel. A pair is called exact only when the engine's blend mode, with the colour
/// and alpha the shader writes for that pair, gives the same result for every particle colour, alpha and background; the tests check that on a grid of values.
/// </summary>
public class ParticleBlendTests
{
    private static readonly float[] Levels = [0f, 0.25f, 0.5f, 1f];

    private static IEnumerable<(Vector3 S, float A, Vector3 D)> Samples()
    {
        foreach (var r in Levels) foreach (var g in Levels) foreach (var a in Levels)
            foreach (var d in new[] { 0f, 0.5f, 1f })
                yield return (new Vector3(r, g, 1f - r), a, new Vector3(d, 1f - d, d));
    }

    [Fact]
    public void Every_pair_of_valid_factors_has_a_mapping()
    {
        Assert.Equal(8, ParticleBlend.ValidFactors.Count);
        var all = ParticleBlend.All;
        Assert.Equal(64, all.Count);
        foreach (var f in ParticleBlend.ValidFactors) Assert.True(ParticleBlend.IsValid(f));
        Assert.False(ParticleBlend.IsValid(6));   // destination alpha: not supported (llpartdata.cpp:201-211)
        Assert.False(ParticleBlend.IsValid(8));   // one minus destination alpha: not supported
        Assert.False(ParticleBlend.IsValid(10));
    }

    [Fact]
    public void Twenty_seven_pairs_are_exact_and_thirty_seven_are_the_nearest_mode()
    {
        var all = ParticleBlend.All;
        Assert.Equal(27, all.Count(m => m.Exact));
        Assert.Equal(37, all.Count(m => !m.Exact));
    }

    [Fact]
    public void An_exact_pair_gives_the_official_blend_for_every_colour_alpha_and_background()
    {
        foreach (var m in ParticleBlend.All.Where(m => m.Exact))
            foreach (var (s, a, d) in Samples())
            {
                var want = ParticleBlend.Reference(m.Source, m.Dest, s, a, d);
                var got = ParticleBlend.Drawn(m, s, a, d);
                Assert.True(Vector3.Distance(want, got) < 1e-5f, $"pair ({m.Source},{m.Dest}) mode {m.Mode}: S={s} a={a} D={d} wanted {want} got {got}");
            }
    }

    [Fact]
    public void A_nearest_pair_differs_from_the_official_blend_somewhere_and_says_how()
    {
        foreach (var m in ParticleBlend.All.Where(m => !m.Exact))
        {
            Assert.False(string.IsNullOrWhiteSpace(m.Difference), $"pair ({m.Source},{m.Dest}) has no difference text");
            bool differs = Samples().Any(x => Vector3.Distance(ParticleBlend.Reference(m.Source, m.Dest, x.S, x.A, x.D), ParticleBlend.Drawn(m, x.S, x.A, x.D)) > 1e-4f);
            Assert.True(differs, $"pair ({m.Source},{m.Dest}) is marked nearest but is exact on every sample");
        }
    }

    [Fact]
    public void An_exact_pair_has_no_difference_text()
    {
        foreach (var m in ParticleBlend.All.Where(m => m.Exact))
            Assert.Equal("", m.Difference);
    }

    [Fact]
    public void The_default_pair_is_mix_with_the_particles_own_colour_and_alpha()
    {
        var m = ParticleBlend.Map(ParticleBlend.SourceAlpha, ParticleBlend.OneMinusSourceAlpha);
        Assert.Equal(ParticleBlendMode.Mix, m.Mode);
        Assert.Equal(ParticleColourOut.Source, m.Colour);
        Assert.Equal(ParticleAlphaOut.SourceAlpha, m.Alpha);
        Assert.True(m.Exact);
    }

    [Fact]
    public void The_common_pairs_use_the_modes_scripts_expect()
    {
        // source alpha, one: the usual additive glow
        var add = ParticleBlend.Map(ParticleBlend.SourceAlpha, ParticleBlend.One);
        Assert.Equal((ParticleBlendMode.Add, ParticleColourOut.Source, ParticleAlphaOut.SourceAlpha), (add.Mode, add.Colour, add.Alpha));
        // one, one: added at full strength whatever the alpha
        var full = ParticleBlend.Map(ParticleBlend.One, ParticleBlend.One);
        Assert.Equal((ParticleBlendMode.Add, ParticleColourOut.Source, ParticleAlphaOut.One), (full.Mode, full.Colour, full.Alpha));
        // one, one minus source alpha: premultiplied alpha
        var pre = ParticleBlend.Map(ParticleBlend.One, ParticleBlend.OneMinusSourceAlpha);
        Assert.Equal((ParticleBlendMode.PremulAlpha, ParticleColourOut.Source, ParticleAlphaOut.SourceAlpha), (pre.Mode, pre.Colour, pre.Alpha));
        // destination colour, zero and zero, source colour: the background times the particle's colour
        Assert.Equal(ParticleBlendMode.Mul, ParticleBlend.Map(ParticleBlend.DestColour, ParticleBlend.Zero).Mode);
        Assert.Equal(ParticleBlendMode.Mul, ParticleBlend.Map(ParticleBlend.Zero, ParticleBlend.SourceColour).Mode);
        // zero, one minus source colour: the background times the inverse of the colour
        var inv = ParticleBlend.Map(ParticleBlend.Zero, ParticleBlend.OneMinusSourceColour);
        Assert.Equal((ParticleBlendMode.Mul, ParticleColourOut.OneMinusSource), (inv.Mode, inv.Colour));
    }

    [Fact]
    public void The_nearest_pairs_that_scripts_use_are_named()
    {
        // one, one minus source colour (the screen blend) is drawn as premultiplied alpha, and says so
        var screen = ParticleBlend.Map(ParticleBlend.One, ParticleBlend.OneMinusSourceColour);
        Assert.False(screen.Exact);
        Assert.Equal(ParticleBlendMode.PremulAlpha, screen.Mode);
        // destination colour, one: added
        var dc = ParticleBlend.Map(ParticleBlend.DestColour, ParticleBlend.One);
        Assert.False(dc.Exact);
        Assert.Equal(ParticleBlendMode.Add, dc.Mode);
    }

    [Fact]
    public void An_unsupported_factor_is_drawn_as_the_default_pair()
    {
        var def = ParticleBlend.Map(ParticleBlend.SourceAlpha, ParticleBlend.OneMinusSourceAlpha);
        Assert.Equal(def with { Source = 6, Dest = 9 }, ParticleBlend.Map(6, 9) with { Source = 6, Dest = 9 });
        Assert.Equal(def.Mode, ParticleBlend.Map(7, 8).Mode);
        Assert.Equal(def.Mode, ParticleBlend.Map(200, 200).Mode);
    }

    /// <summary>The nearest-mapped pairs fall into five kinds of difference, and every one of them says what looks different (the wording is what the features list repeats).</summary>
    [Fact]
    public void EveryNearestPairNamesItsDifference_InFiveKinds()
    {
        var nearest = ParticleBlend.All.Where(m => !m.Exact).ToList();
        Assert.Equal(37, nearest.Count);
        Assert.All(nearest, m => Assert.False(string.IsNullOrWhiteSpace(m.Difference)));
        Assert.All(ParticleBlend.All.Where(m => m.Exact), m => Assert.True(string.IsNullOrEmpty(m.Difference)));
        Assert.Equal(5, nearest.Select(m => m.Difference).Distinct().Count());
        foreach (var g in nearest.GroupBy(m => m.Difference))
            Console.WriteLine($"KIND {g.Count()} :: {g.Key.Substring(0, 40)} :: " + string.Join(" ", g.Select(m => $"({m.Source},{m.Dest})")));
    }

    /// <summary>Lists the whole table (pair, engine mode, exact or nearest) in the test output, for the record of what each pair is drawn with.</summary>
    [Fact]
    public void The_whole_table_is_listed()
    {
        var all = ParticleBlend.All;
        Assert.Equal(64, all.Count);
        foreach (var m in all)
            Console.WriteLine($"ROW {m.Source},{m.Dest},{m.Mode},{(m.Exact ? "exact" : "nearest")},{m.Colour},{m.Alpha}");
    }
}
