// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using Viewer.Core.Avatars;
using Viewer.Core.Building;
using Viewer.Core.Meshing;
using Viewer.Core.Protocol;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Reading rigged COLLADA files. Every file is generated here; no grid, no engine and no shared state. A skinned mesh is worn where the official
/// viewer puts it: the file's positions through its own bind shape and inverse bind matrices, with no node transform, unit or up axis.
/// </summary>
public class ModelSkinDaeTests
{
    private static readonly Lazy<AvatarRig> Rig = new(() =>
    {
        string folder = Path.Combine(TestPaths.RepoRoot, "vendor", "second-life-character");
        return new AvatarRig(CharacterSkeleton.Parse(File.ReadAllBytes(Path.Combine(folder, "avatar_skeleton.xml")), File.ReadAllBytes(Path.Combine(folder, "avatar_lad.xml"))));
    });

    private static ImportedModel Read(byte[] file) => ModelImport.Read("rig.dae", file, _ => null, Rig.Value);

    private static readonly Vector3[] Points = [new(0, 0, 0), new(0.4f, 0, 0), new(0.4f, 0.2f, 0.1f), new(0, 0.2f, 0.3f), new(0.7f, 0.1f, 0.5f)];

    private static readonly (int Joint, float Weight)[][] Weights =
        [[(0, 1f)], [(1, 1f)], [(2, 1f)], [(0, 0.75f), (1, 0.25f)], [(1, 0.5f), (2, 0.375f), (0, 0.125f)]];

    private static readonly string[] Names = ["mShoulderLeft", "mElbowLeft", "mWristLeft"];

    private static RiggedDae.Mesh Mesh(string name = "sleeve", float unit = 1f) =>
        new(name, Points.Select(p => p / unit).ToArray(), [Vector3.UnitZ], [[0, 1, 2, 0, 2, 3], [1, 4, 2]], Weights);

    private static RiggedDae Dae(params RiggedDae.Mesh[] meshes) => new()
    {
        Joints = Names.Select((n, i) => (n, Matrix4x4.CreateRotationZ(0.3f * i) * Matrix4x4.CreateTranslation(-0.1f * i, 0.05f, -1f))).ToList(),
        Meshes = meshes.Length == 0 ? [Mesh()] : meshes.ToList(),
    };

    private static Vector3 At(float[] a, int v) => new(a[v * 3], a[v * 3 + 1], a[v * 3 + 2]);

    private static void Near(Vector3 want, Vector3 got, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(want, got) <= tolerance, $"expected {want}, got {got}");

    /// <summary>The asset's unit and up axis as a matrix: what they do to the object the mesh is rezzed as.</summary>
    private static Matrix4x4 ObjectSpace(string up, float meter) => Matrix4x4.CreateScale(meter) * up switch
    {
        "Z_UP" => Matrix4x4.Identity,
        "X_UP" => Matrix4x4.CreateRotationY(MathF.PI / 2),
        _ => Matrix4x4.CreateRotationX(MathF.PI / 2),
    };

    /// <summary>Each face vertex is the file position it came from (found through <paramref name="raw"/>), put through the file's bind shape, with
    /// that position's weights.</summary>
    private static void AssertFollowsFile(ModelMesh mesh, Vector3[] raw, (int, float)[][] weights, Matrix4x4 bindShape, Matrix4x4 objectSpace)
    {
        var skin = mesh.Skin;
        Assert.NotNull(skin);
        float tolerance = 1e-4f * MathF.Max(1, raw.Max(p => p.Length()));
        foreach (var face in mesh.Faces)
        {
            Assert.NotNull(face.Weights);
            Assert.Equal(face.Vertices, face.Weights.Vertices);
            for (int v = 0; v < face.Vertices; v++)
            {
                var p = At(face.Positions, v);
                int from = Enumerable.Range(0, raw.Length).MinBy(i => Vector3.DistanceSquared(Vector3.Transform(raw[i], objectSpace), p));
                Near(Vector3.Transform(raw[from], objectSpace), p, tolerance);
                Near(Vector3.Transform(raw[from], bindShape), Vector3.Transform(p, skin.BindShape), tolerance);
                var got = Enumerable.Range(0, 4).Where(k => face.Weights.Weights[v * 4 + k] > 0)
                    .Select(k => ((int)face.Weights.Joints[v * 4 + k], MathF.Round(face.Weights.Weights[v * 4 + k], 4))).Order();
                Assert.Equal(weights[from].Select(w => (w.Item1, MathF.Round(w.Item2, 4))).Order(), got);
            }
        }
    }

    [Fact]
    public void A_skin_is_read_with_its_joints_matrices_bind_shape_and_weights()
    {
        var dae = Dae();
        dae.BindShape = Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateRotationZ(0.4f) * Matrix4x4.CreateTranslation(0.1f, -0.2f, 0.3f);
        var model = Read(dae.Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var mesh = Assert.Single(model.Meshes);
        Assert.Equal(Names, mesh.Skin!.JointNames);
        for (int i = 0; i < Names.Length; i++)
            Assert.Equal(dae.Joints[i].InverseBind, mesh.Skin.InverseBind[i]);
        Assert.Empty(mesh.Skin.AlternateInverseBind);
        Assert.Equal(2, mesh.Faces.Count);
        AssertFollowsFile(mesh, Points, Weights, dae.BindShape.Value, Matrix4x4.Identity);
    }

    [Fact]
    public void A_skin_without_a_bind_shape_matrix_has_the_identity_one()
    {
        var dae = Dae();
        dae.BindShape = null;
        var mesh = Assert.Single(Read(dae.Bytes()).Meshes);
        AssertFollowsFile(mesh, Points, Weights, Matrix4x4.Identity, Matrix4x4.Identity);
    }

    [Theory]
    [InlineData("Z_UP", 1f)]
    [InlineData("Y_UP", 1f)]
    [InlineData("X_UP", 1f)]
    [InlineData("Z_UP", 0.01f)]
    [InlineData("Y_UP", 0.01f)]
    [InlineData("Z_UP", 0.0254f)]
    [InlineData("Y_UP", 0.0254f)]
    public void The_up_axis_and_unit_size_the_object_and_leave_the_worn_mesh_to_the_files_matrices(string up, float meter)
    {
        var dae = Dae(Mesh(unit: meter));
        dae.Up = up;
        dae.Meter = meter;
        dae.BindShape = Matrix4x4.CreateScale(meter) * Matrix4x4.CreateTranslation(0.2f, 0, 1f);
        var model = Read(dae.Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var mesh = Assert.Single(model.Meshes);
        AssertFollowsFile(mesh, dae.Meshes[0].Positions, Weights, dae.BindShape.Value, ObjectSpace(up, meter));
        for (int i = 0; i < Names.Length; i++)
            Assert.Equal(dae.Joints[i].InverseBind, mesh.Skin!.InverseBind[i]);
    }

    [Theory]
    [InlineData("<translate>5 -3 2</translate>")]
    [InlineData("<rotate>0 0 1 90</rotate>")]
    [InlineData("<scale>3 0.5 2</scale>")]
    [InlineData("<translate>1 2 3</translate><rotate>1 0 0 45</rotate><scale>2 2 2</scale>")]
    [InlineData("<matrix>0 -2 0 4 2 0 0 5 0 0 2 6 0 0 0 1</matrix>")]
    public void A_skinned_meshs_node_transform_has_no_effect(string transform)
    {
        var plain = Assert.Single(Read(Dae().Bytes()).Meshes);
        var dae = Dae();
        dae.NodeTransform = transform;
        var moved = Assert.Single(Read(dae.Bytes()).Meshes);
        Assert.Equal(plain.Skin!.BindShape, moved.Skin!.BindShape);
        Assert.Equal(plain.Faces.Count, moved.Faces.Count);
        for (int f = 0; f < plain.Faces.Count; f++)
        {
            Assert.Equal(plain.Faces[f].Positions, moved.Faces[f].Positions);
            Assert.Equal(plain.Faces[f].Normals, moved.Faces[f].Normals);
        }
    }

    [Fact]
    public void Each_of_several_meshes_keeps_its_own_weights_on_every_material()
    {
        var other = new (int, float)[][] { [(2, 1f)], [(0, 1f)], [(1, 1f)], [(2, 0.5f), (0, 0.5f)], [(0, 1f)] };
        var second = Mesh("cuff") with { Positions = Points.Select(p => p + new Vector3(2, 0, 0)).ToArray(), Weights = other };
        var model = Read(Dae(Mesh(), second).Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(["sleeve", "cuff"], model.Meshes.Select(m => m.Name));
        AssertFollowsFile(model.Meshes[0], Points, Weights, Matrix4x4.Identity, Matrix4x4.Identity);
        AssertFollowsFile(model.Meshes[1], second.Positions, other, Matrix4x4.Identity, Matrix4x4.Identity);
    }

    private static string Nodes(Func<string, string> id, Func<string, string> sid, Func<string, string> name) =>
        string.Concat(Names.Select(n => $"<node id=\"{id(n)}\" sid=\"{sid(n)}\" name=\"{name(n)}\" type=\"JOINT\"><translate>0 0 0</translate></node>"));

    [Fact]
    public void Joints_named_by_sid_are_found_through_their_nodes_name()
    {
        var dae = Dae();
        dae.JointEntry = n => "sid_" + n;
        dae.JointNodes = Nodes(n => "Armature_" + n, n => "sid_" + n, n => n);
        var model = Read(dae.Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(Names, Assert.Single(model.Meshes).Skin!.JointNames);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Joints_given_as_node_ids_are_found_by_name_or_sid(bool byName)
    {
        var dae = Dae();
        dae.IdRefs = true;
        dae.JointEntry = n => "Armature_" + n;
        dae.JointNodes = byName ? Nodes(n => "Armature_" + n, n => "x_" + n, n => n) : Nodes(n => "Armature_" + n, n => n, n => "x_" + n);
        var model = Read(dae.Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(Names, Assert.Single(model.Meshes).Skin!.JointNames);
    }

    [Fact]
    public void Aliases_and_underscored_names_are_written_as_the_skeletons_own()
    {
        var dae = Dae();
        dae.JointEntry = n => n == "mShoulderLeft" ? "lShldr" : n == "mElbowLeft" ? "Left_Hand" : n;
        var model = Read(dae.Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(["mShoulderLeft", "Left Hand", "mWristLeft"], Assert.Single(model.Meshes).Skin!.JointNames);
    }

    [Fact]
    public void A_rigged_file_read_without_a_skeleton_is_refused_as_rigged()
    {
        Assert.Equal(ModelRefusals.Rigged, ModelImport.Read("rig.dae", Dae().Bytes(), _ => null).Refusal);
    }

    [Fact]
    public void The_written_asset_of_a_rigged_file_is_worn_where_the_file_puts_it()
    {
        var dae = Dae(Mesh(unit: 0.01f));
        dae.Up = "Y_UP";
        dae.Meter = 0.01f;
        dae.BindShape = Matrix4x4.CreateScale(0.01f) * Matrix4x4.CreateTranslation(0.2f, 0, 1f);
        var model = Read(dae.Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var plan = LmvModelUpload.Plan(model, new ModelSettings(Scale: 2f), "rig", "", Guid.Empty, Guid.Empty, _ => null);
        var asset = Assert.Single(plan.Meshes);
        var block = MeshSkinReader.Read(asset).Block;
        Assert.NotNull(block);
        Assert.Equal(Names, block.JointNames);
        var want = dae.Meshes[0].Positions.Select(p => Vector3.Transform(p, dae.BindShape.Value)).ToArray();
        foreach (var face in LmvMesh.Decode(Guid.NewGuid(), asset).Geometry!.Lods[3]!.Faces)
            for (int v = 0; v < face.Vertices; v++)
            {
                var worn = Vector3.Transform(At(face.Positions, v), block.BindShape);
                Assert.True(want.Min(w => Vector3.Distance(w, worn)) < 0.001f, $"{worn} is no position of the file");
            }
    }

    [Theory]
    [InlineData("sleeve", "mShoulderLeft mElbowLeft mWristLeft")]
    [InlineData("fitted-leg", "PELVIS L_UPPER_LEG L_LOWER_LEG")]
    public void The_exported_test_meshes_are_read_and_rest_on_their_joints(string name, string joints)
    {
        var model = Read(File.ReadAllBytes(Path.Combine(TestPaths.RepoRoot, "fixtures", "rigged-upload", name + ".dae")));
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var mesh = Assert.Single(model.Meshes);
        Assert.Equal(joints.Split(' '), mesh.Skin!.JointNames);
        // each inverse bind matrix is the inverse of the skeleton's rest world for its joint: bind shape aside, the mesh is worn as authored
        var rest = new Matrix4x4[Rig.Value.NodeCount];
        JointWorlds.Rest(Rig.Value, rest);
        for (int j = 0; j < mesh.Skin.JointNames.Count; j++)
        {
            var product = mesh.Skin.InverseBind[j] * rest[Rig.Value.Find(mesh.Skin.JointNames[j])];
            for (int r = 0; r < 4; r++)
                for (int c = 0; c < 4; c++)
                    Assert.Equal(r == c ? 1f : 0f, product[r, c], 3);
        }
    }

    // ---------------- files that cannot work ----------------

    [Fact]
    public void Unknown_joints_are_refused_by_name()
    {
        var dae = Dae();
        dae.JointEntry = n => n == "mElbowLeft" ? "Bone.001" : n;
        var model = Read(dae.Bytes());
        Assert.Equal((ModelRefusals.SkinUnknownJoints, (string?)"sleeve: Bone.001"), (model.Refusal, model.Detail));
    }

    [Fact]
    public void More_joints_than_a_mesh_may_use_are_refused()
    {
        var dae = Dae();
        dae.Joints = Enumerable.Range(0, 300).Select(i => ("mElbowLeft", Matrix4x4.Identity)).ToList();
        var model = Read(dae.Bytes());
        Assert.Equal((ModelRefusals.SkinTooManyJoints, (string?)"sleeve: 300 (110)"), (model.Refusal, model.Detail));
    }

    [Fact]
    public void A_vertex_without_weights_is_read_without_influences_counted_and_written_so()
    {
        var weights = Weights.ToArray();
        weights[2] = [];
        var model = Read(Dae(Mesh() with { Weights = weights }).Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var mesh = Assert.Single(model.Meshes);
        AssertFollowsFile(mesh, Points, weights, Matrix4x4.Identity, Matrix4x4.Identity);
        int empty = mesh.Faces.Sum(f => f.Weights!.Unweighted.Count);
        Assert.True(empty > 0);
        Assert.Equal([(ModelWarnings.SkinUnweightedFirstJoint, $"sleeve: {empty}")], model.Warnings);
        // written as the official viewer writes it, an empty list, which the official viewer wears on the skin's first joint
        var asset = Assert.Single(LmvModelUpload.Plan(model, new ModelSettings(), "rig", "", Guid.Empty, Guid.Empty, _ => null).Meshes);
        var read = MeshSkinReader.Read(asset);
        Assert.NotNull(read.Block);
        var decoded = LmvMesh.Decode(Guid.NewGuid(), asset);
        Assert.True(decoded.Ok);
        // a list shorter than the positions leaves the rest without a weight
        Assert.True(Read(Dae(Mesh() with { Weights = Weights[..3] }).Bytes()).Ok);
    }

    [Fact]
    public void Thousands_of_meshes_that_share_one_huge_array_are_read_in_time()
    {
        var positions = Enumerable.Range(0, 100_000).Select(i => new Vector3(i % 100 * 0.01f, i / 100 * 0.001f, 1)).ToArray();
        var dae = Dae(new RiggedDae.Mesh("sheet", positions, [Vector3.UnitZ], [[0, 1, 2]], positions.Select(_ => new (int, float)[] { (0, 1f) }).ToArray()));
        string text = dae.Text();
        int a = text.IndexOf("<geometry ", StringComparison.Ordinal), b = text.IndexOf("</geometry>", StringComparison.Ordinal) + "</geometry>".Length;
        var geometries = new StringBuilder();
        var nodes = new StringBuilder();
        for (int i = 0; i < 2000; i++)
        {
            geometries.Append($"<geometry id=\"s{i}\"><mesh><vertices id=\"s{i}-v\"><input semantic=\"POSITION\" source=\"#g0-p\"/></vertices>")
                .Append($"<triangles><input semantic=\"VERTEX\" source=\"#s{i}-v\" offset=\"0\"/><p>0 1 2</p></triangles></mesh></geometry>");
            nodes.Append($"<node><instance_geometry url=\"#s{i}\"/></node>");
        }
        text = text[..b] + geometries + text[b..];
        text = text.Replace("</visual_scene>", nodes + "</visual_scene>");
        var task = Task.Run(() => Read(Encoding.UTF8.GetBytes(text)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(30)), "the read did not end");
        Assert.True(task.Result.Ok, $"{task.Result.Refusal} {task.Result.Detail}");
        Assert.Equal(2001, task.Result.Meshes.Count);
    }

    [Fact]
    public void One_geometry_shown_by_thousands_of_nodes_ends_in_a_refusal()
    {
        var positions = Enumerable.Range(0, 60_000).Select(i => new Vector3(i % 100 * 0.01f, i / 100 * 0.001f, 1)).ToArray();
        var dae = Dae(new RiggedDae.Mesh("sheet", positions, [Vector3.UnitZ], [Enumerable.Range(0, 60_000).ToArray()], positions.Select(_ => new (int, float)[] { (0, 1f) }).ToArray()));
        string nodes = string.Concat(Enumerable.Repeat("<node><instance_geometry url=\"#g0\"/></node>", 5000));
        // without its skin, which would make it one mesh however often it is shown
        string text = dae.Text();
        int a = text.IndexOf("<library_controllers>", StringComparison.Ordinal), b = text.IndexOf("</library_controllers>", StringComparison.Ordinal);
        text = text[..a] + "<library_controllers>" + text[b..];
        a = text.IndexOf("<node id=\"n0\"", StringComparison.Ordinal);
        b = text.IndexOf("</node>", a, StringComparison.Ordinal) + "</node>".Length;
        text = text[..a] + nodes + text[b..];
        var task = Task.Run(() => Read(Encoding.UTF8.GetBytes(text)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(60)), "the read did not end");
        Assert.Equal(ModelRefusals.TooLarge, task.Result.Refusal);
    }

    // ---------------- files made to hang or swamp the window ----------------

    [Fact]
    public void Long_names_in_a_refusal_are_cut()
    {
        string joint = new('j', 100_000), mesh = new('m', 100_000);
        var dae = Dae(Mesh(mesh));
        dae.Joints[1] = (joint, dae.Joints[1].InverseBind);
        var model = Read(dae.Bytes());
        Assert.Equal(ModelRefusals.SkinUnknownJoints, model.Refusal);
        Assert.InRange(model.Detail!.Length, 1, 400);
        Assert.InRange(ModelRigInfo.FirstNames(model.UnknownJoints).Shown.Length, 1, 400);
        var damaged = Mesh(mesh) with { Weights = [[(7, 1f)]] };
        Assert.InRange(Read(Dae(damaged).Bytes()).Detail!.Length, 1, 400);
    }

    [Theory]
    [InlineData("Y_UP", 1f)]
    [InlineData("Z_UP", 0.01f)]
    [InlineData("Y_UP", 0.01f)]
    public void Made_plain_a_rigged_mesh_is_the_size_and_way_up_it_is_without_its_skin(string up, float meter)
    {
        var dae = Dae();
        dae.Up = up;
        dae.Meter = meter;
        var mesh = Assert.Single(Read(dae.Bytes()).Meshes);
        var plain = ModelSkins.Unrigged(mesh);
        // the stored positions are the file's through its unit and up axis, as an unskinned mesh's are
        for (int f = 0; f < mesh.Faces.Count; f++)
            for (int v = 0; v < mesh.Faces[f].Vertices; v++)
                Near(At(mesh.Faces[f].Positions, v), At(plain.Faces[f].Positions, v));
        Assert.All(plain.Faces, f => Assert.Null(f.Weights));
    }

    [Theory]
    [InlineData("<Name_array ")]
    [InlineData("<float_array id=\"c0-wa\"")]
    public void Skins_that_share_a_padded_source_end_in_a_refusal(string before)
    {
        string text = Valid().Replace(before, string.Concat(Enumerable.Repeat("<x/>", 100_000)) + before);
        int a = text.IndexOf("<node id=\"n0\"", StringComparison.Ordinal), b = text.IndexOf("</node>", a, StringComparison.Ordinal) + "</node>".Length;
        int c = text.IndexOf("<controller ", StringComparison.Ordinal), d = text.IndexOf("</controller>", StringComparison.Ordinal) + "</controller>".Length;
        string skin = text[(text.IndexOf("<joints>", StringComparison.Ordinal))..(text.IndexOf("</skin>", StringComparison.Ordinal))];
        var controllers = new StringBuilder();
        var nodes = new StringBuilder();
        for (int i = 0; i < 2000; i++)
        {
            controllers.Append($"<controller id=\"x{i}\"><skin source=\"#g0\">{skin}</skin></controller>");
            nodes.Append($"<node><instance_controller url=\"#x{i}\"/></node>");
        }
        text = text[..b] + nodes + text[b..];
        text = text[..d] + controllers + text[d..];
        var task = Task.Run(() => Read(Encoding.UTF8.GetBytes(text)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(60)), "the read did not end");
        Assert.Equal(ModelRefusals.TooLarge, task.Result.Refusal);
    }

    [Fact]
    public void A_bind_shape_that_throws_the_mesh_out_of_all_measure_is_refused()
    {
        var mesh = Mesh() with { Positions = Points.Select(p => p * 1e20f).ToArray() };
        var dae = Dae(mesh);
        dae.BindShape = Matrix4x4.CreateScale(1e20f);
        Assert.Equal(ModelRefusals.SkinInvalid, Read(dae.Bytes()).Refusal);
    }

    [Fact]
    public void The_avatar_view_is_left_out_past_a_linksets_worth_of_meshes()
    {
        var mesh = Assert.Single(Read(Dae().Bytes()).Meshes);
        ImportedModel Of(int n) => new(Enumerable.Repeat(mesh, n).ToArray(), [ModelMaterial.Default], []);
        Assert.False(ModelRigInfo.TooManyForAvatarView(Of(ModelRigInfo.PiecesShown)));
        Assert.True(ModelRigInfo.TooManyForAvatarView(Of(ModelRigInfo.PiecesShown + 1)));
    }

    [Fact]
    public void Unknown_joint_names_are_cut_before_they_are_put_together()
    {
        var skin = new ModelSkin(Enumerable.Repeat(new string('j', 100_000), 110).ToArray(), new Matrix4x4[110], Matrix4x4.Identity);
        var mesh = new ModelMesh("sleeve", []) { Skin = skin with { InverseBind = Enumerable.Repeat(Matrix4x4.Identity, 110).ToArray() } };
        long before = GC.GetAllocatedBytesForCurrentThread();
        var refusal = ModelSkins.Check(mesh, Rig.Value);
        Assert.Equal(ModelRefusals.SkinUnknownJoints, refusal!.Value.Key);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 2_000_000);
    }

    [Fact]
    public void Skins_that_name_a_huge_joint_node_end_in_a_refusal()
    {
        var dae = Dae();
        dae.IdRefs = true;
        dae.JointEntry = n => "node-" + n;
        dae.JointNodes = string.Concat(dae.Joints.Select(j => $"<node id=\"node-{j.Name}\" name=\"{new string('n', 100_000)}{j.Name}\"/>"));
        string text = dae.Text();
        string skin = text[(text.IndexOf("<source id=\"c0-j\"", StringComparison.Ordinal))..(text.IndexOf("</skin>", StringComparison.Ordinal))];
        var controllers = new StringBuilder();
        var nodes = new StringBuilder();
        for (int i = 0; i < 500; i++)
        {
            controllers.Append($"<controller id=\"x{i}\"><skin source=\"#g0\">{skin}</skin></controller>");
            nodes.Append($"<node><instance_controller url=\"#x{i}\"/></node>");
        }
        text = text.Replace("</library_controllers>", controllers + "</library_controllers>").Replace("</visual_scene>", nodes + "</visual_scene>");
        var task = Task.Run(() => Read(Encoding.UTF8.GetBytes(text)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(60)), "the read did not end");
        Assert.Equal(ModelRefusals.TooLarge, task.Result.Refusal);
    }

    [Fact]
    public void Controllers_over_a_padded_geometry_without_a_mesh_end_in_a_refusal()
    {
        string text = Valid().Replace("</library_geometries>",
            $"<geometry id=\"padded\">{string.Concat(Enumerable.Repeat("<x/>", 100_000))}</geometry></library_geometries>");
        string controllers = "<controller id=\"y\"><skin source=\"#padded\"/></controller></library_controllers>";
        string nodes = string.Concat(Enumerable.Repeat("<node><instance_controller url=\"#y\"/></node>", 2000));
        text = text.Replace("</library_controllers>", controllers).Replace("</visual_scene>", nodes + "</visual_scene>");
        var task = Task.Run(() => Read(Encoding.UTF8.GetBytes(text)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(60)), "the read did not end");
        Assert.Equal(ModelRefusals.TooLarge, task.Result.Refusal);
    }

    [Fact]
    public void Long_material_and_image_names_are_cut_in_the_texture_list()
    {
        var mesh = Assert.Single(Read(Dae().Bytes()).Meshes);
        var model = new ImportedModel([mesh], [new ModelMaterial(new string('m', 100_000), Vector4.One, -1)], [new ModelImage(new string('i', 100_000), [1])]);
        var report = ModelTextures.Check(model, include: true, decode: null);
        Assert.All(report.PlainMaterials, n => Assert.InRange(n.Length, 1, 201));
        Assert.All(report.NotUploading, n => Assert.InRange(n.Name.Length, 1, 201));
        Assert.NotEmpty(report.PlainMaterials);
        Assert.NotEmpty(report.NotUploading);
    }

    private static string Valid() => Dae().Text();

    private static string Swap(string from, string to)
    {
        string text = Valid();
        Assert.Contains(from, text);
        return text.Replace(from, to);
    }

    private static string Element(string name, string content)
    {
        string text = Valid();
        int a = text.IndexOf("<" + name + ">", StringComparison.Ordinal) + name.Length + 2;
        int b = text.IndexOf("</" + name + ">", a, StringComparison.Ordinal);
        return text[..a] + content + text[b..];
    }

    public static TheoryData<string> Damage => new()
    {
        "joint index past the joints", "weight index past the weights", "a negative count", "a huge count", "a short v list", "a long v list",
        "letters in v", "a short matrix array", "no inverse binds", "no joints element", "no vertex_weights", "a skin of no geometry",
        "a skin of itself", "a controller that is not there", "a morph controller", "a short bind shape", "a number that is none", "a huge offset",
        "a negative offset",
    };

    private static string Damaged(string damage) => damage switch
    {
        "joint index past the joints" => Element("v", "7 0 1 1 2 2 0 3 1 4 1 5 2 6 0 7"),
        "weight index past the weights" => Element("v", "0 0 1 1 2 2 0 3 1 4 1 5 2 6 0 99"),
        "a negative count" => Element("vcount", "1 1 -1 2 3"),
        "a huge count" => Element("vcount", "2000000000 2000000000 2000000000 2 3"),
        "a short v list" => Element("v", "0 0 1"),
        "a long v list" => Element("v", "0 0 1 1 2 2 0 3 1 4 1 5 2 6 0 7 0 0 0 0"),
        "letters in v" => Element("v", "a b c"),
        "a short matrix array" => Swap("count=\"48\">", "count=\"48\">1 2 3 </float_array><float_array>"),
        "no inverse binds" => Swap("semantic=\"INV_BIND_MATRIX\"", "semantic=\"OTHER\""),
        "no joints element" => Valid().Replace("<joints>", "<other>").Replace("</joints>", "</other>"),
        "no vertex_weights" => Valid().Replace("<vertex_weights", "<other").Replace("</vertex_weights>", "</other>"),
        "a skin of no geometry" => Swap("<skin source=\"#g0\">", "<skin source=\"#nothing\">"),
        "a skin of itself" => Swap("<skin source=\"#g0\">", "<skin source=\"#c0\">"),
        "a controller that is not there" => Swap("<instance_controller url=\"#c0\">", "<instance_controller url=\"#c9\">"),
        "a morph controller" => Valid().Replace("<skin source=\"#g0\">", "<morph source=\"#g0\">").Replace("</skin>", "</morph>"),
        "a short bind shape" => Element("bind_shape_matrix", "1 0 0"),
        "a number that is none" => Element("bind_shape_matrix", "NaN 0 0 0 0 1 0 0 0 0 1 0 0 0 0 1"),
        "a huge offset" => Swap("source=\"#c0-w\" offset=\"1\"", "source=\"#c0-w\" offset=\"2000000000\""),
        "a negative offset" => Swap("source=\"#c0-w\" offset=\"1\"", "source=\"#c0-w\" offset=\"-5\""),
        _ => throw new ArgumentOutOfRangeException(nameof(damage)),
    };

    [Theory]
    [MemberData(nameof(Damage))]
    public void A_damaged_skin_refuses_the_file_with_a_plain_message(string damage)
    {
        var model = Read(Encoding.UTF8.GetBytes(Damaged(damage)));
        Assert.False(model.Ok);
        Assert.Contains(model.Refusal, new[] { ModelRefusals.SkinInvalid, ModelRefusals.Unreadable, ModelRefusals.NoGeometry });
    }

    [Fact]
    public void Nodes_that_instance_each_other_many_times_end_in_a_refusal()
    {
        var library = new StringBuilder("<library_nodes>");
        for (int i = 0; i < 40; i++)
            library.Append($"<node id=\"d{i}\"><instance_node url=\"#d{i + 1}\"/><instance_node url=\"#d{i + 1}\"/></node>");
        library.Append("<node id=\"d40\"/></library_nodes>");
        string text = Swap("<library_visual_scenes>", library + "<library_visual_scenes>").Replace("</visual_scene>", "<node><instance_node url=\"#d0\"/></node></visual_scene>");
        var task = Task.Run(() => Read(Encoding.UTF8.GetBytes(text)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(30)), "the read did not end");
        Assert.Equal(ModelRefusals.Unreadable, task.Result.Refusal);
    }

    [Fact]
    public void Millions_of_influences_on_one_position_do_not_stall_the_read()
    {
        var weights = Weights.ToArray();
        weights[0] = Enumerable.Repeat((0, 1f), 200_000).ToArray();
        string text = Dae(Mesh() with { Weights = weights }).Text();
        // thirty thousand corners of that one position, each a vertex of its own by its normal index
        int a = text.IndexOf("<p>", StringComparison.Ordinal) + 3, b = text.IndexOf("</p>", a, StringComparison.Ordinal);
        text = text[..a] + string.Join(" ", Enumerable.Range(1, 30_000).Select(n => "0 " + n)) + text[b..];
        var task = Task.Run(() => Read(Encoding.UTF8.GetBytes(text)));
        Assert.True(task.Wait(TimeSpan.FromSeconds(30)), "the read did not end");
        Assert.True(task.Result.Ok, task.Result.Refusal);
    }

    [Fact]
    public void Two_skins_of_one_geometry_are_two_meshes()
    {
        string text = Valid();
        int a = text.IndexOf("<controller ", StringComparison.Ordinal), b = text.IndexOf("</controller>", StringComparison.Ordinal) + "</controller>".Length;
        string second = text[a..b].Replace("id=\"c0", "id=\"d0").Replace("#c0", "#d0").Replace("<bind_shape_matrix>1 0 0 0", "<bind_shape_matrix>1 0 0 5");
        text = text[..b] + second + text[b..];
        text = text.Replace("</visual_scene>", "<node name=\"other\"><instance_controller url=\"#d0\"/></node></visual_scene>");
        var model = Read(Encoding.UTF8.GetBytes(text));
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(2, model.Meshes.Count);
        Assert.Equal([0f, 5f], model.Meshes.Select(m => m.Skin!.BindShape.M41).Order());
    }

    [Fact]
    public void Randomly_damaged_rigged_files_are_read_or_refused_and_never_throw_or_hang()
    {
        var random = new Random(20261223);
        var good = Dae(Mesh(), Mesh("cuff")).Bytes();
        var task = Task.Run(() =>
        {
            for (int n = 0; n < 3000; n++)
            {
                var bytes = good.ToList();
                for (int k = random.Next(1, 8); k > 0 && bytes.Count > 10; k--)
                {
                    int at = random.Next(bytes.Count);
                    switch (random.Next(4))
                    {
                        case 0: bytes[at] = (byte)"0123456789- .e#<>/\""[random.Next(19)]; break;
                        case 1: bytes.RemoveRange(at, Math.Min(random.Next(1, 40), bytes.Count - at)); break;
                        case 2: bytes.InsertRange(at, Encoding.ASCII.GetBytes(random.Next(-2, int.MaxValue).ToString())); break;
                        default: bytes.InsertRange(at, bytes.GetRange(at, Math.Min(random.Next(1, 60), bytes.Count - at))); break;
                    }
                }
                var model = Read(bytes.ToArray());
                if (model.Ok)
                    LmvModelUpload.Plan(model, new ModelSettings(), "x", "", Guid.Empty, Guid.Empty, _ => null);
            }
        });
        Assert.True(task.Wait(TimeSpan.FromSeconds(120)), "a damaged file did not finish reading");
    }

    // ---------------- normals of a mesh stretched unevenly (every model, rigged or not) ----------------

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Normals_stay_across_their_surface_when_a_mesh_is_normalised_into_the_unit_cube(bool rigged)
    {
        // a slope 4 long, 1 wide and 1 high: stretched unevenly on the way into the cube
        float[] positions = [0, 0, 0, 4, 0, 1, 4, 1, 1, 0, 1, 0];
        var n = Vector3.Normalize(new Vector3(-1, 0, 4));
        float[] normals = [n.X, n.Y, n.Z, n.X, n.Y, n.Z, n.X, n.Y, n.Z, n.X, n.Y, n.Z];
        var face = new ModelFace(positions, normals, new float[8], [0, 1, 2, 0, 2, 3], 0)
        { Weights = rigged ? ModelWeights.From([[(0, 1f)], [(0, 1f)], [(0, 1f)], [(0, 1f)]]) : null };
        var mesh = new ModelMesh("slope", [face]) { Skin = rigged ? new ModelSkin(["mPelvis"], [Matrix4x4.Identity], Matrix4x4.Identity) : null };
        var plan = LmvModelUpload.Plan(new ImportedModel([mesh], [ModelMaterial.Default], []), new ModelSettings(), "slope", "", Guid.Empty, Guid.Empty, _ => null);
        var read = LmvMesh.Decode(Guid.NewGuid(), Assert.Single(plan.Meshes)).Geometry!.Lods[3]!.Faces[0];
        var p = read.Positions;
        var i = read.Indices;
        var surface = Vector3.Normalize(Vector3.Cross(At(p, i[1]) - At(p, i[0]), At(p, i[2]) - At(p, i[0])));
        for (int v = 0; v < read.Vertices; v++)
            Near(surface, At(read.Normals, v), 0.001f);
    }
}
