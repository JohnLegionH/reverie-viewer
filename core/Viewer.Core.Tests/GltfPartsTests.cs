// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text.Json.Nodes;
using Viewer.Core.Avatars;
using Viewer.Core.Building;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>Everything a glTF mesh holds is read: every joint and weight set, strips and fans; what cannot be taken is named.</summary>
public class GltfPartsTests
{
    private static readonly Lazy<AvatarRig> Rig = new(() =>
    {
        string folder = Path.Combine(TestPaths.RepoRoot, "vendor", "second-life-character");
        return new AvatarRig(CharacterSkeleton.Parse(File.ReadAllBytes(Path.Combine(folder, "avatar_skeleton.xml")), File.ReadAllBytes(Path.Combine(folder, "avatar_lad.xml"))));
    });

    [Fact]
    public void The_strongest_joint_of_a_second_set_is_kept()
    {
        string[] names = ["mShoulderLeft", "mElbowLeft", "mWristLeft", "mShoulderRight", "mElbowRight"];
        var glb = new GlbKit();
        int position = glb.Vectors([Vector3.Zero, Vector3.UnitX, Vector3.UnitY]);
        int j0 = glb.Bytes4([0, 1, 2, 3, 0, 1, 2, 3, 0, 1, 2, 3]);
        int w0 = glb.Floats("VEC4", Enumerable.Repeat(0.05f, 12).ToArray());
        int j1 = glb.Bytes4([4, 0, 0, 0, 4, 0, 0, 0, 4, 0, 0, 0]);
        int w1 = glb.Floats("VEC4", [0.8f, 0, 0, 0, 0.8f, 0, 0, 0, 0.8f, 0, 0, 0]);
        var nodes = new JsonArray(names.Select(n => (JsonNode)new JsonObject { ["name"] = n }).ToArray());
        nodes.Add(new JsonObject { ["name"] = "thing", ["mesh"] = 0, ["skin"] = 0 });
        var file = glb.Build(new JsonObject
        {
            ["nodes"] = nodes,
            ["skins"] = new JsonArray(new JsonObject { ["joints"] = new JsonArray(0, 1, 2, 3, 4) }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["primitives"] = new JsonArray(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = position, ["JOINTS_0"] = j0, ["WEIGHTS_0"] = w0, ["JOINTS_1"] = j1, ["WEIGHTS_1"] = w1 },
                }),
            }),
        });
        var model = ModelImport.Read("m.glb", file, _ => null, Rig.Value);
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var mesh = Assert.Single(model.Meshes);
        var w = Assert.Single(mesh.Faces).Weights!;
        for (int v = 0; v < 3; v++)
        {
            var got = Enumerable.Range(v * 4, 4).Where(k => w.Weights[k] > 0).Select(k => (Name: mesh.Skin!.JointNames[w.Joints[k]], Weight: w.Weights[k])).ToArray();
            Assert.Equal(4, got.Length);
            var strongest = got.MaxBy(g => g.Weight);
            Assert.Equal("mElbowRight", strongest.Name);
            Assert.Equal(0.8f / 0.95f, strongest.Weight, 3);
        }
    }

    private static readonly Vector3[] Square = [new(0, 0, 0), new(1, 0, 0), new(0, 0, -1), new(1, 0, -1), new(0, 0, -2)];

    private static JsonObject Primitive(int position, int? mode = null, int? indices = null)
    {
        var p = new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = position } };
        if (mode is { } m) p["mode"] = m;
        if (indices is { } i) p["indices"] = i;
        return p;
    }

    /// <summary>The triangles as index triples into <see cref="Square"/>, each turned to start at its smallest.</summary>
    private static List<(int, int, int)> Read(ImportedModel model)
    {
        var places = Square.Select(GltfReader.ToViewer).ToArray();
        return DaeKit.Triangles(model).Select(t => t.Select(c => Enumerable.Range(0, places.Length).Single(i => Vector3.Distance(places[i], c.P) < 1e-4f)).ToArray())
            .Select(a => { int s = Array.IndexOf(a, a.Min()); return (a[s], a[(s + 1) % 3], a[(s + 2) % 3]); }).Order().ToList();
    }

    [Theory]
    [InlineData(5, false)]
    [InlineData(5, true)]
    [InlineData(6, false)]
    [InlineData(6, true)]
    public void A_strip_or_fan_becomes_triangles_wound_as_glTF_says(int mode, bool indexed)
    {
        var glb = new GlbKit();
        int position = glb.Vectors(Square);
        int? indices = indexed ? glb.Indices(0, 1, 2, 3, 4) : null;
        int plain = glb.Vectors([new(5, 0, 0), new(6, 0, 0), new(5, 1, 0)]);
        var model = ModelImport.Read("m.glb", glb.OneMesh(Primitive(position, mode, indices)), _ => null);
        // glTF 2.0, 3.7.2.1: strip triangle i is (i, i+1+i%2, i+2-i%2); fan triangle i is (i+1, i+2, 0)
        var want = mode == 5 ? new List<(int, int, int)> { (0, 1, 2), (1, 3, 2), (2, 3, 4) } : [(0, 1, 2), (0, 2, 3), (0, 3, 4)];
        Assert.Equal(want, Read(model));
        Assert.Empty(model.Warnings);
    }

    [Fact]
    public void A_strip_beside_an_ordinary_triangle_keeps_every_surface()
    {
        var glb = new GlbKit();
        int one = glb.Vectors([new(5, 0, 0), new(6, 0, 0), new(5, 1, 0)]);
        int strip = glb.Vectors(Square[..4]);
        var model = ModelImport.Read("m.glb", glb.OneMesh(Primitive(one), Primitive(strip, 5)), _ => null);
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(3, model.Triangles);
    }

    [Fact]
    public void A_strips_repeated_corner_makes_no_triangle()
    {
        var glb = new GlbKit();
        int position = glb.Vectors(Square);
        var model = ModelImport.Read("m.glb", glb.OneMesh(Primitive(position, 5, glb.Indices(0, 1, 2, 2, 3))), _ => null);
        Assert.Equal(1, model.Triangles);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void Points_and_lines_are_left_out_and_the_window_says_so(int mode)
    {
        var glb = new GlbKit();
        int position = glb.Vectors(Square);
        var model = ModelImport.Read("m.glb", glb.OneMesh(Primitive(position, 4, glb.Indices(0, 1, 2)), Primitive(position, mode)), _ => null);
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(1, model.Triangles);
        Assert.Equal([("model.warn.parts_left_out", "thing")], model.Warnings);
    }
}
