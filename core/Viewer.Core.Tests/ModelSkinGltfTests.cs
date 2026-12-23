// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Viewer.Core.Avatars;
using Viewer.Core.Building;
using Viewer.Core.Meshing;
using Viewer.Core.Protocol;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Reading rigged glTF files. Every file is generated here; no grid, no engine and no shared state. A skinned mesh is read as the official
/// viewer reads it (llgltfloader.cpp): its node transforms go into the positions, and each inverse bind matrix is rebuilt as the joint's place
/// (and a collision volume's scale and, unlike the official viewer, its turn) without the file's joint rotations.
/// </summary>
public class ModelSkinGltfTests
{
    private static readonly Lazy<AvatarRig> Rig = new(() =>
    {
        string folder = Path.Combine(TestPaths.RepoRoot, "vendor", "second-life-character");
        return new AvatarRig(CharacterSkeleton.Parse(File.ReadAllBytes(Path.Combine(folder, "avatar_skeleton.xml")), File.ReadAllBytes(Path.Combine(folder, "avatar_lad.xml"))));
    });

    private static ImportedModel Read(byte[] file) => ModelImport.Read("rig.glb", file, _ => null, Rig.Value);

    private static readonly Vector3[] Points = [new(0, 0, 1), new(0.4f, 0, 1), new(0.4f, 0.2f, 1.1f), new(0, 0.2f, 1.3f), new(0.7f, 0.1f, 1.5f)];
    private static readonly int[][] Faces = [[0, 1, 2, 0, 2, 3], [1, 4, 2]];
    private static readonly (int Joint, float Weight)[][] Weights =
        [[(0, 1f)], [(1, 1f)], [(2, 1f)], [(0, 0.75f), (1, 0.25f)], [(1, 0.5f), (2, 0.375f), (0, 0.125f)]];
    private static readonly string[] Names = ["mShoulderLeft", "mElbowLeft", "mWristLeft"];
    private static readonly Vector3[] At = [new(0, 0.16f, 1.4f), new(0, 0.4f, 1.4f), new(0.02f, 0.6f, 1.4f)];

    private static RiggedGlb.Mesh Mesh(string name = "sleeve") => new(name, Points, Faces, Weights);

    private static RiggedGlb Glb(params RiggedGlb.Mesh[] meshes) => new()
    {
        Joints = Names.Select((n, i) => new RiggedGlb.Joint(n, At[i], Quaternion.CreateFromYawPitchRoll(0.3f * i + 0.2f, 0.1f * i, -0.4f))).ToList(),
        Meshes = meshes.Length == 0 ? [Mesh()] : meshes.ToList(),
    };

    private static Vector3 Vertex(ModelFace f, int v) => new(f.Positions[v * 3], f.Positions[v * 3 + 1], f.Positions[v * 3 + 2]);

    private static void Near(Vector3 want, Vector3 got, float tolerance = 1e-4f) =>
        Assert.True(Vector3.Distance(want, got) <= tolerance, $"expected {want}, got {got}");

    private static void Near(Matrix4x4 want, Matrix4x4 got)
    {
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                Assert.True(MathF.Abs(want[r, c] - got[r, c]) < 1e-4f, $"expected {want}, got {got}");
    }

    private static Matrix4x4 InversePlace(Vector3 at, Vector3 scale)
    {
        Matrix4x4.Invert(Matrix4x4.CreateScale(scale) * Matrix4x4.CreateTranslation(at), out var inverse);
        return inverse;
    }

    private static ModelMesh One(ImportedModel model)
    {
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        return Assert.Single(model.Meshes);
    }

    /// <summary>Every face vertex is one of <paramref name="want"/>'s places and carries that place's weights, by joint name.</summary>
    private static void AssertFollows(ModelMesh mesh, Vector3[] want, (int Joint, float Weight)[][] weights, string[] names)
    {
        foreach (var face in mesh.Faces)
        {
            Assert.NotNull(face.Weights);
            for (int v = 0; v < face.Vertices; v++)
            {
                var p = Vertex(face, v);
                int from = Enumerable.Range(0, want.Length).MinBy(i => Vector3.DistanceSquared(want[i], p));
                Near(want[from], p);
                var got = Enumerable.Range(0, 4).Where(k => face.Weights.Weights[v * 4 + k] > 0)
                    .Select(k => (mesh.Skin!.JointNames[face.Weights.Joints[v * 4 + k]], MathF.Round(face.Weights.Weights[v * 4 + k], 2))).Order();
                Assert.Equal(weights[from].Select(w => (names[w.Joint], MathF.Round(w.Weight, 2))).Order(), got);
            }
        }
    }

    [Theory]
    [InlineData(false, 5126)]
    [InlineData(false, 5121)]
    [InlineData(true, 5123)]
    public void A_skin_is_read_with_its_joints_and_weights_and_inverse_binds_that_hold_only_each_joints_place(bool shortJoints, int weightType)
    {
        var glb = Glb();
        glb.ShortJoints = shortJoints;
        glb.WeightType = weightType;
        var mesh = One(Read(glb.Bytes()));
        Assert.Equal(Names, mesh.Skin!.JointNames);
        Assert.Equal(Matrix4x4.Identity, mesh.Skin.BindShape);
        for (int j = 0; j < Names.Length; j++)
            Near(InversePlace(At[j], Vector3.One), mesh.Skin.InverseBind[j]);
        Assert.Equal(2, mesh.Faces.Count);
        AssertFollows(mesh, Points, Weights, Names);
    }

    [Fact]
    public void Joints_that_hang_off_each_other_are_placed_the_same()
    {
        var glb = Glb();
        glb.Joints[1] = glb.Joints[1] with { Parent = Names[0] };
        glb.Joints[2] = glb.Joints[2] with { Parent = Names[1] };
        var mesh = One(Read(glb.Bytes()));
        for (int j = 0; j < Names.Length; j++)
            Near(InversePlace(At[j], Vector3.One), mesh.Skin!.InverseBind[j]);
    }

    [Fact]
    public void A_collision_volume_takes_the_skeletons_scale_and_turn()
    {
        var glb = Glb();
        glb.Joints = [new("PELVIS", new(0, 0, 1)), new("L_UPPER_LEG", new(0, 0.12f, 0.8f)), new("L_LOWER_LEG", new(0, 0.12f, 0.4f))];
        var mesh = One(Read(glb.Bytes()));
        for (int j = 0; j < 3; j++)
        {
            int node = Rig.Value.Find(glb.Joints[j].Name);
            var scale = Rig.Value.DefaultScale[node];
            Assert.NotEqual(Vector3.One, scale);
            Matrix4x4.Invert(Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(Rig.Value.DefaultRotation[node]) * Matrix4x4.CreateTranslation(glb.Joints[j].At), out var want);
            Near(want, mesh.Skin!.InverseBind[j]);
        }
    }

    [Fact]
    public void The_armatures_and_the_mesh_nodes_transforms_go_into_the_positions()
    {
        var glb = Glb();
        glb.MeshNode = Matrix4x4.CreateScale(2f) * Matrix4x4.CreateTranslation(0.1f, 0.2f, 0.3f);
        glb.Armature = Matrix4x4.CreateTranslation(0, 0.5f, 0);   // glTF y: up
        var mesh = One(Read(glb.Bytes()));
        var moved = Points.Select(p => GltfReader.ToViewer(Vector3.Transform(RiggedGlb.FromViewer(p), glb.MeshNode * glb.Armature))).ToArray();
        AssertFollows(mesh, moved, Weights, Names);
    }

    [Fact]
    public void Each_of_several_meshes_keeps_its_own_weights_on_every_material()
    {
        var other = new (int, float)[][] { [(2, 1f)], [(0, 1f)], [(1, 1f)], [(2, 0.5f), (0, 0.5f)], [(0, 1f)] };
        var second = Mesh("cuff") with { Positions = Points.Select(p => p + new Vector3(2, 0, 0)).ToArray(), Weights = other };
        var model = Read(Glb(Mesh(), second).Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(["sleeve", "cuff"], model.Meshes.Select(m => m.Name));
        AssertFollows(model.Meshes[0], Points, Weights, Names);
        AssertFollows(model.Meshes[1], second.Positions, other, Names);
    }

    [Fact]
    public void Without_inverse_bind_matrices_the_joint_nodes_give_them()
    {
        var glb = Glb();
        glb.Joints = Names.Select((n, i) => new RiggedGlb.Joint(n, At[i])).ToList();
        glb.InverseBinds = false;
        var mesh = One(Read(glb.Bytes()));
        // what llgltfloader.cpp makes of an identity: the rest transform turned into the viewer's axes, then the place taken back
        var turn = new Matrix4x4(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1);
        for (int j = 0; j < Names.Length; j++)
            Near(InversePlace(At[j], Vector3.One) * Matrix4x4.CreateTranslation(RiggedGlb.FromViewer(At[j])) * turn, mesh.Skin!.InverseBind[j]);
    }

    [Fact]
    public void A_model_whose_shoulders_show_it_turned_is_turned_back()
    {
        // both shoulders' inverse binds against their rest leave nothing on the diagonal: the official viewer turns such a model a quarter turn
        var turn = Quaternion.CreateFromAxisAngle(Vector3.Normalize(Vector3.One), MathF.PI / 3);
        var glb = new RiggedGlb
        {
            Joints = [new("mShoulderLeft", At[0], turn), new("mShoulderRight", new(0, -0.16f, 1.4f), turn)],
            Meshes = [new("yoke", [new(0, 0, 1), new(1, 0, 1), new(0, 1, 1)], [[0, 1, 2]], [[(0, 1f)], [(1, 1f)], [(0, 1f)]])],
        };
        var mesh = One(Read(glb.Bytes()));
        var positions = mesh.Faces[0].Positions;
        Near(new Vector3(0, 1, 1), new Vector3(positions[3], positions[4], positions[5]));   // (1, 0, 1) turned to (0, 1, 1)
    }

    [Fact]
    public void Aliases_are_written_as_the_skeletons_own_names()
    {
        var glb = Glb();
        glb.Joints[0] = glb.Joints[0] with { Name = "lShldr" };
        Assert.Equal(Names, One(Read(glb.Bytes())).Skin!.JointNames);
    }

    [Fact]
    public void A_joint_the_skeleton_lacks_is_dropped_when_it_weighs_nothing_and_named_when_it_does()
    {
        var glb = Glb();
        glb.Joints.Add(new("Prop", Vector3.Zero));
        var mesh = One(Read(glb.Bytes()));
        Assert.Equal(Names, mesh.Skin!.JointNames);
        AssertFollows(mesh, Points, Weights, Names);
        var used = Weights.ToArray();
        used[0] = [(3, 1f)];
        glb.Meshes = [Mesh() with { Weights = used }];
        var refused = Read(glb.Bytes());
        Assert.Equal((ModelRefusals.SkinUnknownJoints, (string?)"sleeve: Prop"), (refused.Refusal, refused.Detail));
    }

    [Fact]
    public void Of_more_joints_than_a_mesh_may_use_only_the_weighted_ones_stay()
    {
        var glb = Glb();
        var bones = Enumerable.Range(0, Rig.Value.NodeCount).Select(Rig.Value.NodeName).Except(Names).Take(120).ToList();
        glb.Joints.AddRange(bones.Select(n => new RiggedGlb.Joint(n, Vector3.Zero)));
        var mesh = One(Read(glb.Bytes()));
        Assert.Equal(Names, mesh.Skin!.JointNames);
        AssertFollows(mesh, Points, Weights, Names);
    }

    [Fact]
    public void A_rigged_glb_read_without_a_skeleton_is_refused_as_rigged() =>
        Assert.Equal(ModelRefusals.Rigged, ModelImport.Read("rig.glb", Glb().Bytes(), _ => null).Refusal);

    // ---------------- the same meshes as Blender exports them both ways ----------------

    /// <summary>Where each vertex is worn with every joint bent <paramref name="bend"/> radians about one axis, from the skeleton's rest.</summary>
    private static List<Vector3> Worn(ModelMesh mesh, float bend)
    {
        var rig = Rig.Value;
        var rotation = rig.DefaultRotation.Select(r => Quaternion.Normalize(r * Quaternion.CreateFromAxisAngle(Vector3.Normalize(new Vector3(1, 0.3f, 0.2f)), bend))).ToArray();
        var world = new Matrix4x4[rig.NodeCount];
        JointWorlds.Compute(rig, rig.DefaultPosition, rotation, world);
        var skin = mesh.Skin!;
        var bound = skin.JointNames.Select((n, j) => skin.BindShape * skin.InverseBind[j] * world[rig.Find(n)]).ToArray();
        var result = new List<Vector3>();
        foreach (var f in mesh.Faces)
            for (int v = 0; v < f.Vertices; v++)
            {
                var worn = Vector3.Zero;
                for (int k = v * 4; k < v * 4 + 4; k++)
                    if (f.Weights!.Weights[k] > 0) worn += Vector3.Transform(Vertex(f, v), bound[f.Weights.Joints[k]]) * f.Weights.Weights[k];
                result.Add(worn);
            }
        return result;
    }

    [Theory]
    [InlineData("sleeve")]
    [InlineData("fitted-leg")]
    public void The_glb_of_a_test_mesh_is_worn_as_its_dae_is_within_a_millimetre(string name)
    {
        string folder = Path.Combine(TestPaths.RepoRoot, "fixtures", "rigged-upload");
        ModelMesh Of(string extension)
        {
            string file = Path.Combine(folder, name + extension);
            var model = ModelImport.Read(file, File.ReadAllBytes(file), _ => null, Rig.Value);
            Assert.Empty(model.Warnings);
            return One(model);
        }
        var glb = Of(".glb");
        var dae = Of(".dae");
        Assert.Equal(dae.Skin!.JointNames, glb.Skin!.JointNames);
        foreach (float bend in new[] { 0f, 0.9f })
        {
            var a = Worn(glb, bend);
            var b = Worn(dae, bend);
            float far = Math.Max(a.Max(p => b.Min(q => Vector3.Distance(p, q))), b.Max(p => a.Min(q => Vector3.Distance(p, q))));
            Assert.True(far < 0.001f, $"bent {bend}: {far * 1000:0.00} mm apart");
        }
    }

    // ---------------- vertices without a weight ----------------

    [Fact]
    public void A_vertex_without_weights_takes_the_nearest_weighted_ones_and_is_counted()
    {
        var weights = Weights.ToArray();
        weights[2] = [];   // (0.4, 0.2, 1.1): its nearest weighted neighbour is (0.4, 0, 1)
        var model = Read(Glb(Mesh() with { Weights = weights }).Bytes());
        var mesh = One(model);
        var want = Weights.ToArray();
        want[2] = Weights[1];
        AssertFollows(mesh, Points, want, Names);
        // the vertex is in both faces, so it counts twice
        Assert.Equal([(ModelWarnings.SkinUnweightedNearest, "sleeve: 2")], model.Warnings);
    }

    [Fact]
    public void A_mesh_with_no_weight_at_all_is_refused()
    {
        var model = Read(Glb(Mesh() with { Weights = [] }).Bytes());
        Assert.Equal(ModelRefusals.SkinUnweighted, model.Refusal);
    }

    [Fact]
    public void Many_vertices_without_weights_around_many_weighted_ones_end_in_time()
    {
        // every weighted place is as far from every unweighted one: the worst case for a nearest search
        const int n = 20_000;
        var positions = new Vector3[2 * n];
        var weights = new (int, float)[2 * n][];
        for (int i = 0; i < n; i++)
        {
            float a = i * MathF.Tau / n;
            positions[i] = new(MathF.Cos(a), MathF.Sin(a), 0);
            weights[i] = [(0, 1f)];
            positions[n + i] = new(0, 0, i * 1e-9f);
            weights[n + i] = [];
        }
        var faces = new[] { Enumerable.Range(0, 2 * n / 3 * 3).ToArray() };
        var file = Glb(new RiggedGlb.Mesh("ring", positions, faces, weights)).Bytes();
        var task = Task.Run(() => Read(file));
        Assert.True(task.Wait(TimeSpan.FromSeconds(30)), "the read did not end");
        Assert.True(task.Result.Ok || task.Result.Refusal == ModelRefusals.TooLarge, task.Result.Refusal);
    }

    // ---------------- a mesh far from the avatar's size ----------------

    [Theory]
    [InlineData(100f, ModelWarnings.SkinWornLarge)]
    [InlineData(0.001f, ModelWarnings.SkinWornSmall)]
    [InlineData(1f, null)]
    public void A_mesh_that_would_be_worn_far_from_the_avatars_size_is_read_with_a_warning(float factor, string? warning)
    {
        // joints where the skeleton rests them, so the mesh is worn at the size the file holds
        var rest = new Matrix4x4[Rig.Value.NodeCount];
        JointWorlds.Rest(Rig.Value, rest);
        var glb = Glb();
        glb.Joints = Names.Select(n => new RiggedGlb.Joint(n, rest[Rig.Value.Find(n)].Translation)).ToList();
        var model = Read(glb.Bytes());
        var mesh = One(model);
        var scaled = mesh with { Skin = mesh.Skin! with { BindShape = Matrix4x4.CreateScale(factor) * mesh.Skin.BindShape } };
        var checkedModel = ModelImport.Validate(new ImportedModel([scaled], model.Materials, []), Rig.Value);
        Assert.True(checkedModel.Ok, checkedModel.Refusal);
        Assert.Equal(warning is null ? [] : [warning], checkedModel.Warnings.Select(w => w.Key));
        if (warning is not null) Assert.StartsWith("sleeve: ", checkedModel.Warnings[0].Detail);
    }

    // ---------------- shared data and the work of one file ----------------

    private static ImportedModel InTime(byte[] file, int seconds = 30)
    {
        var task = Task.Run(() => Read(file));
        Assert.True(task.Wait(TimeSpan.FromSeconds(seconds)), "the read did not end");
        return task.Result;
    }

    private static RiggedGlb BigMesh()
    {
        var positions = Enumerable.Range(0, 60_000).Select(i => new Vector3(i % 300 * 0.001f, i / 300 * 0.001f, 1)).ToArray();
        return Glb(new RiggedGlb.Mesh("sheet", positions, [Enumerable.Range(0, 60_000).ToArray()], positions.Select(_ => new (int, float)[] { (0, 1f) }).ToArray()));
    }

    [Fact]
    public void One_big_mesh_shown_by_thousands_of_nodes_ends_in_a_refusal()
    {
        var glb = BigMesh();
        glb.Change = doc =>
        {
            var nodes = (JsonArray)doc["nodes"]!;
            var children = (JsonArray)nodes[0]!["children"]!;
            var shown = nodes[^1]!;
            for (int i = 0; i < 5000; i++)
            {
                nodes.Add(shown.DeepClone());
                children.Add(nodes.Count - 1);
            }
        };
        Assert.Equal(ModelRefusals.TooLarge, InTime(glb.Bytes()).Refusal);
    }

    [Fact]
    public void Thousands_of_accessors_over_the_same_bytes_end_in_a_refusal()
    {
        var glb = BigMesh();
        glb.Change = doc =>
        {
            var accessors = (JsonArray)doc["accessors"]!;
            var primitives = (JsonArray)doc["meshes"]![0]!["primitives"]!;
            var first = primitives[0]!;
            int position = first["attributes"]!["POSITION"]!.GetValue<int>();
            for (int i = 0; i < 4000; i++)
            {
                accessors.Add(accessors[position]!.DeepClone());
                var copy = first.DeepClone();
                copy["attributes"]!["POSITION"] = accessors.Count - 1;
                primitives.Add(copy);
            }
        };
        Assert.Equal(ModelRefusals.TooLarge, InTime(glb.Bytes()).Refusal);
    }

    [Fact]
    public void A_node_listed_as_its_own_child_many_times_ends_in_a_refusal()
    {
        var glb = Glb();
        glb.Change = doc =>
        {
            var children = (JsonArray)doc["nodes"]![0]!["children"]!;
            for (int i = 0; i < 10; i++) children.Add(0);
        };
        var model = InTime(glb.Bytes());
        Assert.False(model.Ok);
    }

    [Fact]
    public void A_dae_polygon_list_shown_by_thousands_of_nodes_ends_in_a_refusal()
    {
        string corners = string.Join(" ", Enumerable.Range(0, 30_000).Select(i => i % 3));
        string text = Collada($"<polygons><input semantic=\"VERTEX\" source=\"#v\" offset=\"0\"/><p>{corners}</p></polygons>",
            string.Concat(Enumerable.Repeat("<node><instance_geometry url=\"#g\"/></node>", 3000)));
        Assert.Equal(ModelRefusals.TooLarge, DaeInTime(text).Refusal);
    }

    [Fact]
    public void Dae_nodes_with_thousands_of_children_instanced_thousands_of_times_end_in_a_refusal()
    {
        string text = Collada("<triangles><input semantic=\"VERTEX\" source=\"#v\" offset=\"0\"/><p>0 1 2</p></triangles>",
            "<node><instance_geometry url=\"#g\"/></node>" + string.Concat(Enumerable.Repeat("<node><instance_node url=\"#wide\"/></node>", 5000)),
            "<library_nodes><node id=\"wide\">" + string.Concat(Enumerable.Repeat("<extra/>", 20_000)) + "</node></library_nodes>");
        Assert.Equal(ModelRefusals.TooLarge, DaeInTime(text).Refusal);
    }

    private static string Collada(string primitive, string nodes, string library = "") =>
        "<COLLADA xmlns=\"http://www.collada.org/2005/11/COLLADASchema\" version=\"1.4.1\"><library_geometries><geometry id=\"g\"><mesh>" +
        "<source id=\"p\"><float_array>0 0 0 1 0 0 0 1 0</float_array></source><vertices id=\"v\"><input semantic=\"POSITION\" source=\"#p\"/></vertices>" +
        primitive + "</mesh></geometry></library_geometries>" + library + "<library_visual_scenes><visual_scene id=\"s\">" + nodes +
        "</visual_scene></library_visual_scenes></COLLADA>";

    private static ImportedModel DaeInTime(string text)
    {
        var task = Task.Run(() => ModelImport.Read("m.dae", Encoding.UTF8.GetBytes(text), _ => null, Rig.Value));
        Assert.True(task.Wait(TimeSpan.FromSeconds(60)), "the read did not end");
        return task.Result;
    }

    [Fact]
    public void Millions_of_child_entries_that_lead_nowhere_end_in_a_refusal()
    {
        var glb = Glb();
        glb.Change = doc =>
        {
            var nodes = (JsonArray)doc["nodes"]!;
            nodes.Add(new JsonObject { ["children"] = new JsonArray(Enumerable.Range(0, 20_000).Select(_ => (JsonNode)(-1)).ToArray()) });
            int empty = nodes.Count - 1;
            var children = (JsonArray)nodes[0]!["children"]!;
            for (int i = 0; i < 2000; i++) children.Add(empty);
        };
        Assert.Equal(ModelRefusals.TooLarge, InTime(glb.Bytes()).Refusal);
    }

    [Fact]
    public void A_nodes_long_name_is_read_once_however_often_the_node_is_shown()
    {
        var glb = Glb();
        glb.Change = doc =>
        {
            var nodes = (JsonArray)doc["nodes"]!;
            nodes[^1]!["name"] = new string('n', 1000);
            ((JsonArray)nodes[0]!["children"]!).Add(nodes.Count - 1);
        };
        var model = InTime(glb.Bytes());
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Same(model.Meshes[0].Name, model.Meshes[1].Name);
    }

    [Theory]
    [InlineData("m.gltf")]
    [InlineData("m.dae")]
    public void A_file_beside_the_model_is_read_once_however_it_is_spelled(string path)
    {
        // names differing only in case are one file on Windows alone
        string[] spellings = ["a.png", "./a.png", "././a.png", OperatingSystem.IsWindows() ? "A.png" : "a.png", "d1/a.png", "d2/a.png"];
        byte[] file = path.EndsWith(".gltf")
            ? Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"images\":[" + string.Join(",", spellings.Select(n => $"{{\"uri\":\"{n}\"}}")) + "]}")
            : Encoding.UTF8.GetBytes("<COLLADA><library_images>" + string.Concat(spellings.Select(n => $"<image><init_from>{n}</init_from></image>")) +
                "</library_images><library_geometries><geometry id=\"g\"><mesh><source id=\"p\"><float_array>0 0 0 1 0 0 0 1 0</float_array></source>" +
                "<vertices id=\"v\"><input semantic=\"POSITION\" source=\"#p\"/></vertices><triangles><input semantic=\"VERTEX\" source=\"#v\" offset=\"0\"/><p>0 1 2</p>" +
                "</triangles></mesh></geometry></library_geometries><library_visual_scenes><visual_scene><node><instance_geometry url=\"#g\"/></node></visual_scene></library_visual_scenes></COLLADA>");
        int reads = 0;
        ModelImport.Read(path, file, name =>
        {
            if (!name.EndsWith("a.png", StringComparison.OrdinalIgnoreCase) || name.StartsWith('d')) return null;
            reads++;
            return [1, 2, 3];
        });
        Assert.Equal(1, reads);
    }

    // ---------------- files that cannot work ----------------

    public static TheoryData<string> Damage => new()
    {
        "joint index past the joints", "a joint that is no node", "no joints", "a huge joints list", "a skin that is not there",
        "too few inverse binds", "inverse binds of the wrong shape", "an inverse bind that is no number", "weights of the wrong shape",
        "a huge accessor count", "a negative accessor count", "a stride of less than nothing", "joints past the buffer", "an accessor that is not there",
    };

    private static byte[] Damaged(string damage)
    {
        var glb = Glb();
        if (damage == "joint index past the joints") glb.Meshes = [Mesh() with { Weights = [[(9, 1f)], [(1, 1f)], [(2, 1f)], [(0, 1f)], [(1, 1f)]] }];
        var doc = glb.Document(out var binary);
        var skin = doc["skins"]![0]!;
        var accessors = (JsonArray)doc["accessors"]!;
        var attributes = doc["meshes"]![0]!["primitives"]![0]!["attributes"]!;
        var inverse = accessors[skin["inverseBindMatrices"]!.GetValue<int>()]!;
        switch (damage)
        {
            case "joint index past the joints": break;
            case "a joint that is no node": skin["joints"]![0] = 999; break;
            case "no joints": skin["joints"] = new JsonArray(); break;
            case "a huge joints list": skin["joints"] = new JsonArray(Enumerable.Range(0, 100_000).Select(_ => (JsonNode)1).ToArray()); break;
            case "a skin that is not there": doc["nodes"]![4]!["skin"] = 7; break;
            case "too few inverse binds": inverse["count"] = 1; break;
            case "inverse binds of the wrong shape": inverse["type"] = "VEC3"; break;
            case "an inverse bind that is no number":
                BitConverter.TryWriteBytes(binary.AsSpan(doc["bufferViews"]![inverse["bufferView"]!.GetValue<int>()]!["byteOffset"]!.GetValue<int>()), float.NaN);
                break;
            case "weights of the wrong shape": accessors[attributes["WEIGHTS_0"]!.GetValue<int>()]!["type"] = "VEC2"; break;
            case "a huge accessor count": accessors[attributes["JOINTS_0"]!.GetValue<int>()]!["count"] = int.MaxValue; break;
            case "a negative accessor count": accessors[attributes["JOINTS_0"]!.GetValue<int>()]!["count"] = -5; break;
            case "a stride of less than nothing": doc["bufferViews"]![0]!["byteStride"] = -12; break;
            case "joints past the buffer": accessors[attributes["JOINTS_0"]!.GetValue<int>()]!["byteOffset"] = 1_000_000; break;
            case "an accessor that is not there": attributes["JOINTS_0"] = 500; break;
            default: throw new ArgumentOutOfRangeException(nameof(damage));
        }
        return RiggedGlb.Glb(doc.ToJsonString(), binary);
    }

    [Theory]
    [MemberData(nameof(Damage))]
    public void A_damaged_rigged_glb_is_refused_with_a_plain_message(string damage)
    {
        var model = InTime(Damaged(damage));
        Assert.False(model.Ok);
        Assert.Contains(model.Refusal, new[] { ModelRefusals.SkinInvalid, ModelRefusals.Unreadable, ModelRefusals.NoGeometry, ModelRefusals.SkinTooManyJoints });
    }

    [Fact]
    public void Randomly_damaged_rigged_glbs_are_read_or_refused_and_many_reach_the_skin_code()
    {
        var random = new Random(20261223);
        var glb = Glb(Mesh(), Mesh("cuff"));
        var doc = glb.Document(out var binary);
        string json = doc.ToJsonString();
        var whole = RiggedGlb.Glb(json, binary);
        int reached = 0;
        var task = Task.Run(() =>
        {
            for (int n = 0; n < 3000; n++)
            {
                byte[] file;
                if (n % 3 == 0)
                {
                    // any byte of the file
                    var bytes = whole.ToList();
                    for (int k = random.Next(1, 8); k > 0; k--)
                        bytes[random.Next(bytes.Count)] = (byte)random.Next(256);
                    file = bytes.ToArray();
                }
                else if (n % 3 == 1)
                {
                    // a number of the JSON changed: the file still parses, and the change lands where numbers are used
                    var digits = Enumerable.Range(0, json.Length).Where(i => char.IsAsciiDigit(json[i])).ToArray();
                    var text = new StringBuilder(json);
                    for (int k = random.Next(1, 3); k > 0; k--)
                        text[digits[random.Next(digits.Length)]] = (char)('0' + random.Next(10));
                    file = RiggedGlb.Glb(text.ToString(), binary);
                }
                else
                {
                    // the binary chunk: joints, weights, matrices and positions
                    var bytes = binary.ToArray();
                    for (int k = random.Next(1, 12); k > 0; k--)
                        bytes[random.Next(bytes.Length)] = (byte)random.Next(256);
                    file = RiggedGlb.Glb(json, bytes);
                }
                var model = Read(file);
                Assert.True(model.Ok || model.Refusal is not null);
                if (model.SkinsReached > 0) reached++;
            }
        });
        Assert.True(task.Wait(TimeSpan.FromSeconds(120)), "the reads did not end");
        Console.WriteLine($"damaged glb files that reached the skin code: {reached} of 3000");
        Assert.True(reached > 1000, $"only {reached} of 3000 damaged files reached the skin code");
    }
}
