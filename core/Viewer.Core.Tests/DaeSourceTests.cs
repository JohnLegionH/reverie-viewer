// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using Viewer.Core.Avatars;
using Viewer.Core.Building;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A .dae's corners come from the sources their own block names, read at the accessor's offset and stride.</summary>
public class DaeSourceTests
{
    private static readonly float[] Triangle = [0, 0, 0, 1, 0, 0, 0, 1, 0];

    private static string Vertices(string position) => $"<vertices id=\"v\"><input semantic=\"POSITION\" source=\"#{position}\"/></vertices>";

    private static string Block(string normal, string uv) =>
        "<triangles material=\"m\" count=\"1\"><input semantic=\"VERTEX\" source=\"#v\" offset=\"0\"/>"
        + $"<input semantic=\"NORMAL\" source=\"#{normal}\" offset=\"1\"/><input semantic=\"TEXCOORD\" source=\"#{uv}\" offset=\"2\"/>"
        + "<p>0 0 0 1 0 1 2 0 2</p></triangles>";

    [Fact]
    public void Two_blocks_of_one_material_keep_their_own_normals_and_texture_coordinates()
    {
        var model = DaeKit.Read(DaeKit.File(
            DaeKit.Source("p", Triangle, 3)
            + DaeKit.Source("n1", [0, 0, 1], 3) + DaeKit.Source("n2", [0, 0, -1], 3)
            + DaeKit.Source("t1", [0, 0, 0.1f, 0, 0, 0.1f], 2) + DaeKit.Source("t2", [0.5f, 0.5f, 0.6f, 0.5f, 0.5f, 0.6f], 2)
            + Vertices("p") + Block("n1", "t1") + Block("n2", "t2")));
        var triangles = DaeKit.Triangles(model);
        Assert.Equal(2, triangles.Count);
        Assert.All(triangles[0], c => Assert.Equal(Vector3.UnitZ, c.N));
        Assert.All(triangles[1], c => Assert.Equal(-Vector3.UnitZ, c.N));
        Assert.Equal([new(0, 0), new(0.1f, 0), new(0, 0.1f)], triangles[0].Select(c => c.T));
        Assert.Equal([new(0.5f, 0.5f), new(0.6f, 0.5f), new(0.5f, 0.6f)], triangles[1].Select(c => c.T));
    }

    [Fact]
    public void Positions_normals_and_texture_coordinates_are_read_at_the_accessors_offset_and_stride()
    {
        // padding before the values, and one extra value after each element
        var model = DaeKit.Read(DaeKit.File(
            DaeKit.Source("p", [9, 9, 9, 0, 0, 0, 7, 1, 0, 0, 7, 0, 1, 0, 7], 4, offset: 3, count: 3)
            + DaeKit.Source("n", [5, 1, 0, 0], 3, offset: 1, count: 1)
            + DaeKit.Source("t", [8, 8, 0, 0, 6, 0.25f, 0, 6, 0, 0.75f, 6], 3, offset: 2, count: 3)
            + Vertices("p") + Block("n", "t")));
        var corners = Assert.Single(DaeKit.Triangles(model));
        Assert.Equal([new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], corners.Select(c => c.P));
        Assert.All(corners, c => Assert.Equal(Vector3.UnitX, c.N));
        Assert.Equal([new(0, 0), new(0.25f, 0), new(0, 0.75f)], corners.Select(c => c.T));
    }

    private static readonly Lazy<AvatarRig> Rig = new(() =>
    {
        string folder = Path.Combine(TestPaths.RepoRoot, "vendor", "second-life-character");
        return new AvatarRig(CharacterSkeleton.Parse(File.ReadAllBytes(Path.Combine(folder, "avatar_skeleton.xml")), File.ReadAllBytes(Path.Combine(folder, "avatar_lad.xml"))));
    });

    [Fact]
    public void Weights_and_bind_matrices_are_read_at_the_accessors_offset_and_stride()
    {
        var dae = new RiggedDae
        {
            Joints = [("mShoulderLeft", Matrix4x4.CreateTranslation(-1, 0, 0)), ("mElbowLeft", Matrix4x4.CreateTranslation(0, -2, 0))],
            Meshes = [new("m", [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0)], [Vector3.UnitZ], [[0, 1, 2]],
                [[(0, 0.75f), (1, 0.25f)], [(0, 0.75f), (1, 0.25f)], [(0, 0.75f), (1, 0.25f)]])],
        };
        string text = dae.Text();
        // the weights after one padding value, two apart; the matrices after two padding values, seventeen apart
        string Replace(string text, string id, Func<float[], (string Values, int Count, int Offset, int Stride)> with)
        {
            int a = text.IndexOf($"<source id=\"{id}\">", StringComparison.Ordinal), b = text.IndexOf("</source>", a, StringComparison.Ordinal) + "</source>".Length;
            string old = text[a..b];
            var values = old[(old.IndexOf('>', old.IndexOf("<float_array", StringComparison.Ordinal)) + 1)..old.IndexOf("</float_array>", StringComparison.Ordinal)]
                .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var made = with(values);
            return text[..a] + $"<source id=\"{id}\"><float_array id=\"{id}a\">{made.Values}</float_array><technique_common><accessor source=\"#{id}a\" count=\"{made.Count}\" offset=\"{made.Offset}\" stride=\"{made.Stride}\"/></technique_common></source>" + text[b..];
        }
        text = Replace(text, "c0-w", w => (DaeKit.Numbers(new float[] { 0 }.Concat(w.SelectMany(x => new[] { x, 0f }))), w.Length, 1, 2));
        text = Replace(text, "c0-b", m => (DaeKit.Numbers(new float[] { 9, 9 }.Concat(m.Chunk(16).SelectMany(c => c.Append(9)))), m.Length / 16, 2, 17));
        var model = ModelImport.Read("rig.dae", Encoding.UTF8.GetBytes(text), _ => null, Rig.Value);
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var mesh = Assert.Single(model.Meshes);
        Assert.Equal(dae.Joints.Select(j => j.InverseBind), mesh.Skin!.InverseBind);
        var weights = Assert.Single(mesh.Faces).Weights!;
        for (int v = 0; v < 3; v++)
        {
            Assert.Equal([(byte)0, (byte)1], weights.Joints.Skip(v * 4).Take(2));
            Assert.Equal([0.75f, 0.25f, 0, 0], weights.Weights.Skip(v * 4).Take(4));
        }
    }
}
