// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text.Json.Nodes;
using Viewer.Core.Building;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>One mesh written four ways is the same model, within 1 mm: a plain .glb is the reference.</summary>
public class ModelAgreementTests
{
    // a bent strip of three triangles (x forward, z up), with a normal and a texture coordinate at each corner
    private static readonly Vector3[] P = [new(0, 0, 0), new(0.4f, 0, 0), new(0, 0.5f, 0.1f), new(0.4f, 0.5f, 0.2f), new(0, 1f, 0.4f)];
    private static readonly Vector3[] N = [Vector3.UnitZ, Vector3.UnitZ, Vector3.Normalize(new(0, -0.3f, 1)), Vector3.Normalize(new(0.1f, -0.3f, 1)), Vector3.Normalize(new(0, -0.5f, 1))];
    private static readonly Vector2[] T = [new(0, 0), new(1, 0), new(0, 0.5f), new(1, 0.5f), new(0, 1)];
    private static readonly int[] Plain = [0, 1, 2, 1, 3, 2, 2, 3, 4];

    private static Vector3 Gltf(Vector3 v) => RiggedGlb.FromViewer(v);

    private static byte[] Glb(bool strip)
    {
        var glb = new GlbKit();
        int p = glb.Vectors(P.Select(Gltf)), n = glb.Vectors(N.Select(Gltf));
        // glTF's texture origin is the image's top left
        int t = glb.Floats("VEC2", T.SelectMany(u => new[] { u.X, 1 - u.Y }).ToArray());
        var primitive = new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = p, ["NORMAL"] = n, ["TEXCOORD_0"] = t } };
        if (strip) primitive["mode"] = 5;
        else primitive["indices"] = glb.Indices(Plain);
        return glb.OneMesh(primitive);
    }

    private static string Sources(string suffix, bool padded)
    {
        float[] Wide(IEnumerable<float[]> elements, int lead, int tail) =>
            Enumerable.Repeat(99f, lead).Concat(elements.SelectMany(e => e.Concat(Enumerable.Repeat(77f, tail)))).ToArray();
        var p = P.Select(v => new[] { v.X, v.Y, v.Z });
        var n = N.Select(v => new[] { v.X, v.Y, v.Z });
        var t = T.Select(v => new[] { v.X, v.Y });
        return padded
            ? DaeKit.Source("p" + suffix, Wide(p, 3, 1), 4, 3, 5) + DaeKit.Source("n" + suffix, Wide(n, 1, 2), 5, 1, 5) + DaeKit.Source("t" + suffix, Wide(t, 2, 1), 3, 2, 5)
            : DaeKit.Source("p" + suffix, Wide(p, 0, 0), 3) + DaeKit.Source("n" + suffix, Wide(n, 0, 0), 3) + DaeKit.Source("t" + suffix, Wide(t, 0, 0), 2);
    }

    private static string Block(string suffix, IEnumerable<int> corners) =>
        "<triangles material=\"m\"><input semantic=\"VERTEX\" source=\"#v\" offset=\"0\"/>"
        + $"<input semantic=\"NORMAL\" source=\"#n{suffix}\" offset=\"1\"/><input semantic=\"TEXCOORD\" source=\"#t{suffix}\" offset=\"2\"/><p>"
        + string.Join(" ", corners.Select((c, i) => suffix == "2" ? $"{c} {i} {i}" : $"{c} {c} {c}")) + "</p></triangles>";

    private const string Vertices = "<vertices id=\"v\"><input semantic=\"POSITION\" source=\"#p\"/></vertices>";

    /// <summary>The last triangle in a block of its own, with its own normals and texture coordinates numbered from zero.</summary>
    private static byte[] TwoBlocks()
    {
        var corners = Plain[6..];
        return DaeKit.File(Sources("", false)
            + DaeKit.Source("n2", corners.SelectMany(c => new[] { N[c].X, N[c].Y, N[c].Z }).ToArray(), 3)
            + DaeKit.Source("t2", corners.SelectMany(c => new[] { T[c].X, T[c].Y }).ToArray(), 2)
            + Vertices + Block("", Plain[..6]) + Block("2", corners));
    }

    private static void Same(ImportedModel want, ImportedModel got)
    {
        var a = DaeKit.Triangles(want);
        var b = DaeKit.Triangles(got);
        Assert.Equal(a.Count, b.Count);
        foreach (var t in a)
            Assert.Contains(b, u => Enumerable.Range(0, 3).Any(turn => Enumerable.Range(0, 3).All(i =>
                Vector3.Distance(t[i].P, u[(i + turn) % 3].P) <= 0.001f && Vector3.Distance(t[i].N, u[(i + turn) % 3].N) <= 0.001f
                && Vector2.Distance(t[i].T, u[(i + turn) % 3].T) <= 0.001f)));
    }

    private static ImportedModel Reference => ModelImport.Read("m.glb", Glb(strip: false), _ => null);

    [Fact]
    public void A_dae_with_offsets_is_the_same_mesh() => Same(Reference, DaeKit.Read(DaeKit.File(Sources("", true) + Vertices + Block("", Plain))));

    [Fact]
    public void A_dae_in_two_blocks_is_the_same_mesh() => Same(Reference, DaeKit.Read(TwoBlocks()));

    [Fact]
    public void A_strip_is_the_same_mesh() => Same(Reference, ModelImport.Read("m.glb", Glb(strip: true), _ => null));

    /// <summary>A .dae block of <paramref name="kind"/> with one &lt;p&gt; element for each run of corners.</summary>
    private static string Runs(string kind, params int[][] runs) =>
        $"<{kind} material=\"m\"><input semantic=\"VERTEX\" source=\"#v\" offset=\"0\"/>"
        + "<input semantic=\"NORMAL\" source=\"#n\" offset=\"1\"/><input semantic=\"TEXCOORD\" source=\"#t\" offset=\"2\"/>"
        + string.Concat(runs.Select(run => "<p>" + string.Join(" ", run.Select(c => $"{c} {c} {c}")) + "</p>")) + $"</{kind}>";

    private static ImportedModel Dae(string blocks) => ModelImport.Read("m.dae", DaeKit.File(Sources("", false) + Vertices + blocks), _ => null);

    [Fact]
    public void A_dae_tristrip_is_the_same_mesh() => Same(Reference, Dae(Runs("tristrips", [0, 1, 2, 3, 4])));

    [Fact]
    public void Two_dae_tristrips_in_one_block_are_the_same_mesh() => Same(Reference, Dae(Runs("tristrips", [0, 1, 2, 3], [2, 3, 4])));

    [Fact]
    public void A_dae_trifan_is_the_same_mesh_as_its_plain_triangles() =>
        Same(Dae(Block("", [0, 1, 3, 0, 3, 4, 0, 4, 2])), Dae(Runs("trifans", [0, 1, 3, 4, 2])));

    [Theory]
    [InlineData("lines")]
    [InlineData("linestrips")]
    public void Lines_in_a_dae_are_left_out_and_said(string kind)
    {
        var model = Dae(Block("", Plain) + Runs(kind, [0, 4]));
        Same(Reference, model);
        Assert.Equal(ModelWarnings.PartsLeftOut, Assert.Single(model.Warnings).Key);
    }

    [Fact]
    public void A_dae_of_triangles_alone_warns_of_nothing() => Assert.Empty(Dae(Block("", Plain)).Warnings);
}
