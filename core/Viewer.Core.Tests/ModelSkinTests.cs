// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Avatars;
using Viewer.Core.Building;
using Viewer.Core.Meshing;
using Viewer.Core.Protocol;
using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>
/// The skin of a rigged model upload: weights cut to four, joint names matched to the avatar skeleton, the limits, the skin block and weights of the
/// written mesh asset (read back by the viewer's own skin reader and mesh decoder), and weights kept through the levels of detail and the size
/// normalisation. Every model is generated here except the one test on the local fixtures' meshes; no grid, no engine and no shared state.
/// </summary>
public class ModelSkinTests(ITestOutputHelper output)
{
    private static readonly Lazy<CharacterSkeleton> Skeleton = new(() =>
    {
        string folder = Path.Combine(TestPaths.RepoRoot, "vendor", "second-life-character");
        return CharacterSkeleton.Parse(File.ReadAllBytes(Path.Combine(folder, "avatar_skeleton.xml")), File.ReadAllBytes(Path.Combine(folder, "avatar_lad.xml")));
    });

    private static readonly Lazy<AvatarRig> Rig = new(() => new AvatarRig(Skeleton.Value));

    private static IReadOnlyList<(int, float)> V(params (int, float)[] w) => w;

    private static (int Joint, float Weight)[] Influences(ModelWeights w, int v) =>
        Enumerable.Range(0, 4).Where(k => w.Weights[v * 4 + k] > 0).Select(k => ((int)w.Joints[v * 4 + k], w.Weights[v * 4 + k])).ToArray();

    // ---------------- item 1: the model holds a skin ----------------

    [Fact]
    public void More_than_four_weights_are_cut_to_the_four_largest_and_made_to_add_up_to_one()
    {
        var w = ModelWeights.From([V((0, 0.05f), (1, 0.3f), (2, 0.2f), (3, 0.1f), (4, 0.25f), (5, 0.1f)), V((7, 0.5f), (8, 0.25f))]);
        var first = Influences(w, 0);
        Assert.Equal([1, 2, 3, 4], first.Select(i => i.Joint).Order());
        Assert.Equal(1f, first.Sum(i => i.Weight), 5);
        Assert.Equal(0.3f / 0.85f, first.Single(i => i.Joint == 1).Weight, 5);
        var second = Influences(w, 1);
        Assert.Equal([7, 8], second.Select(i => i.Joint));
        Assert.Equal(2f / 3f, second[0].Weight, 5);
        Assert.Empty(w.Unweighted);
    }

    [Fact]
    public void A_vertex_with_no_weight_is_reported_and_left_without_one()
    {
        var w = ModelWeights.From([V((1, 1f)), V(), V((2, 0f), (3, -1f), (4, float.NaN)), V((5, 1f))]);
        Assert.Equal([1, 2], w.Unweighted);
        Assert.Empty(Influences(w, 1));
        Assert.Empty(Influences(w, 2));
        Assert.Equal([(5, 1f)], Influences(w, 3));
    }

    // ---------------- item 2: joint names ----------------

    [Fact]
    public void Joint_names_match_bones_their_aliases_collision_volumes_and_attachment_points()
    {
        var skin = SkinOf("mPelvis", "hip", "avatar_mTorso", "chest", "PELVIS", "L_UPPER_ARM", "Left Hand", "Left_Hand", "mWristLeft");
        var (matched, unknown) = ModelSkins.Match(skin, Rig.Value);
        Assert.Empty(unknown);
        Assert.Equal(["mPelvis", "mPelvis", "mTorso", "mChest", "PELVIS", "L_UPPER_ARM", "Left Hand", "Left Hand", "mWristLeft"], matched.JointNames);
        Assert.Equal(skin.InverseBind, matched.InverseBind);
    }

    [Fact]
    public void Unknown_joint_names_are_listed_by_name()
    {
        var (_, unknown) = ModelSkins.Match(SkinOf("mPelvis", "Bone.001", "mpelvis", "mRoot", "Armature"), Rig.Value);
        Assert.Equal(["Bone.001", "mpelvis", "mRoot", "Armature"], unknown);
        var mesh = Triangle(SkinOf("mPelvis", "Bone.001", "Armature"), V((0, 1f)), V((1, 1f)), V((2, 1f)));
        Assert.Equal((ModelRefusals.SkinUnknownJoints, (string?)"tri: Bone.001, Armature"), ModelSkins.Check(mesh, Rig.Value));
    }

    // ---------------- item 5: the limits ----------------

    private static ModelSkin SkinOf(params string[] names) =>
        new(names, names.Select((_, i) => Matrix4x4.CreateTranslation(i, 0, 0)).ToArray(), Matrix4x4.Identity);

    private static ModelMesh Triangle(ModelSkin skin, params IReadOnlyList<(int, float)>[] weights) =>
        new("tri", [new ModelFace([0, 0, 0, 1, 0, 0, 0, 1, 1], [0, 0, 1, 0, 0, 1, 0, 0, 1], [0, 0, 1, 0, 0, 1], [0, 1, 2], 0)
            { Weights = weights.Length == 0 ? null : ModelWeights.From(weights) }]) { Skin = skin };

    private static string[] Joints(int n) => Enumerable.Range(0, n).Select(i => "j" + i).ToArray();

    [Fact]
    public void A_mesh_may_use_110_joints_and_no_more()
    {
        Assert.Null(ModelSkins.Check(Triangle(SkinOf(Joints(110)), V((109, 1f)), V((0, 1f)), V((0, 1f)))));
        var r = ModelSkins.Check(Triangle(SkinOf(Joints(111)), V((0, 1f)), V((0, 1f)), V((0, 1f))));
        Assert.Equal((ModelRefusals.SkinTooManyJoints, (string?)"tri: 111 (110)"), r);
    }

    [Fact]
    public void A_vertex_without_weights_is_warned_about_and_a_face_with_no_weights_at_all_refused()
    {
        Assert.Null(ModelSkins.Check(Triangle(SkinOf("mPelvis"), V((0, 1f)), V(), V((0, 1f)))));
        Assert.Equal((ModelRefusals.SkinUnweighted, (string?)"tri: 3"), ModelSkins.Check(Triangle(SkinOf("mPelvis"))));
        var model = new ImportedModel([Triangle(SkinOf("mPelvis"), V((0, 1f)), V(), V((0, 1f)))], [ModelMaterial.Default], []);
        // without a skeleton a rigged mesh is still never passed on
        Assert.Equal(ModelRefusals.SkinInvalid, ModelImport.Validate(model).Refusal);
    }

    [Fact]
    public void Validation_writes_the_skeletons_own_joint_names_and_never_passes_a_skin_unchecked()
    {
        var weights = new[] { V((0, 1f)), V((1, 1f)), V((1, 1f)) };
        var model = new ImportedModel([Triangle(SkinOf("hip", "avatar_mTorso"), weights)], [ModelMaterial.Default], []);
        var ok = ModelImport.Validate(model, Rig.Value);
        Assert.True(ok.Ok, ok.Refusal);
        Assert.Equal(["mPelvis", "mTorso"], Assert.Single(ok.Meshes).Skin!.JointNames);
        var unknown = ModelImport.Validate(new ImportedModel([Triangle(SkinOf("hip", "Bone.001"), weights)], [ModelMaterial.Default], []), Rig.Value);
        Assert.Equal((ModelRefusals.SkinUnknownJoints, (string?)"tri: Bone.001"), (unknown.Refusal, unknown.Detail));
        Assert.Equal(ModelRefusals.SkinInvalid, ModelImport.Validate(model).Refusal);   // no skeleton to check the names against
    }

    [Fact]
    public void A_skin_that_does_not_fit_itself_refuses_the_model()
    {
        var good = new[] { V((0, 1f)), V((0, 1f)), V((0, 1f)) };
        Assert.Equal(ModelRefusals.SkinInvalid, ModelSkins.Check(Triangle(SkinOf(), good))?.Key);
        Assert.Equal(ModelRefusals.SkinInvalid, ModelSkins.Check(Triangle(SkinOf("mPelvis"), V((1, 1f)), V((0, 1f)), V((0, 1f))))?.Key);
        Assert.Equal(ModelRefusals.SkinInvalid, ModelSkins.Check(Triangle(SkinOf("mPelvis", "mTorso") with { InverseBind = [Matrix4x4.Identity] }, good))?.Key);
        Assert.Equal(ModelRefusals.SkinInvalid, ModelSkins.Check(Triangle(SkinOf("mPelvis") with { BindShape = new Matrix4x4 { M11 = float.NaN } }, good))?.Key);
    }

    [Fact]
    public void The_writer_never_guesses_a_missing_weight()
    {
        var mesh = Triangle(SkinOf("mPelvis"));   // a face that was given no weights at all
        IReadOnlyList<ModelFace>[] lods = [mesh.Faces, mesh.Faces, mesh.Faces, mesh.Faces];
        Assert.Throws<InvalidOperationException>(() => LmvModelUpload.WriteMeshAsset(lods, PhysicsSource.None, mesh.Skin));
    }

    // ---------------- items 3 and 6a: written and read back ----------------

    [Fact]
    public void A_written_skin_reads_back_the_same()
    {
        var skin = new ModelSkin(["mShoulderLeft", "mElbowLeft"], [Matrix(1), Matrix(20)], Matrix(40))
        { AlternateInverseBind = [Matrix(60), Matrix(80)], PelvisOffset = 0.25f, LockScaleIfJointPosition = true };
        var mesh = Triangle(skin, V((0, 1f)), V((1, 0.75f), (0, 0.25f)), V((0, 0.4f), (1, 0.3f), (0, 0.2f), (1, 0.1f)));
        IReadOnlyList<ModelFace>[] lods = [mesh.Faces, mesh.Faces, mesh.Faces, mesh.Faces];
        var read = MeshSkinReader.Read(LmvModelUpload.WriteMeshAsset(lods, PhysicsSource.LowestLod, skin));
        Assert.Null(read.BlockProblem);
        var block = read.Block;
        Assert.NotNull(block);
        Assert.Equal(skin.JointNames, block.JointNames);
        Assert.Equal(skin.InverseBind, block.InverseBind);
        Assert.Equal(skin.BindShape, block.BindShape);
        Assert.Equal(skin.AlternateInverseBind, block.AlternateInverseBind);
        Assert.Equal(0.25f, block.PelvisOffset);
        Assert.True(block.LockScaleIfJointPosition);
        for (int lod = 0; lod < 4; lod++)
        {
            Assert.Null(read.LodProblems[lod]);
            var face = Assert.Single(read.Lods[lod]!);
            Assert.Equal((3, 0, 0), (face.Vertices, face.Repaired, face.Unmatched));
            AssertSameWeights(mesh.Faces[0].Weights!, new ModelWeights(face.Joints, face.Weights), 3, 0.0001f);
        }
    }

    private static Matrix4x4 Matrix(float s) => SkinAssetBuilder.Mat(s / 7f);

    private static float AssertSameWeights(ModelWeights want, ModelWeights got, int vertices, float tolerance)
    {
        float worst = 0;
        for (int v = 0; v < vertices; v++)
        {
            var a = Influences(want, v).GroupBy(i => i.Joint).ToDictionary(g => g.Key, g => g.Sum(i => i.Weight));
            var b = Influences(got, v).GroupBy(i => i.Joint).ToDictionary(g => g.Key, g => g.Sum(i => i.Weight));
            foreach (var joint in a.Keys.Union(b.Keys))
                worst = Math.Max(worst, Math.Abs(a.GetValueOrDefault(joint) - b.GetValueOrDefault(joint)));
        }
        Assert.InRange(worst, 0, tolerance);
        return worst;
    }

    // ---------------- items 4 and 6c: levels of detail and normalisation ----------------

    private static readonly string[] ArmJoints = ["mShoulderLeft", "mElbowLeft", "mWristLeft"];

    /// <summary>A tube along the left arm, shoulder to past the wrist, in two faces (upper and lower), weighted by how far along it a vertex is,
    /// with a bind shape that is not the identity (the mesh is authored at half size and moved).</summary>
    private static ModelMesh Arm()
    {
        var sk = Skeleton.Value;
        var at = ArmJoints.Select(n => sk.DefaultWorld[sk.IndexOf(n)].Translation).ToArray();
        var bindShape = Matrix4x4.CreateScale(2f) * Matrix4x4.CreateTranslation(0.1f, -0.2f, 0.3f);
        Assert.True(Matrix4x4.Invert(bindShape, out var toMesh));
        var inverse = ArmJoints.Select(n => { Assert.True(Matrix4x4.Invert(sk.DefaultWorld[sk.IndexOf(n)], out var i)); return i; }).ToArray();
        const int rings = 25, around = 24;
        var faces = new List<ModelFace>();
        for (int part = 0; part < 2; part++)
        {
            var from = part == 0 ? at[0] : at[1];
            var to = part == 0 ? at[1] : at[2] + (at[2] - at[1]) * 0.3f;
            var axis = Vector3.Normalize(to - from);
            var side = Vector3.Normalize(Vector3.Cross(axis, Vector3.UnitZ));
            var up = Vector3.Cross(side, axis);
            var pos = new List<float>(); var nrm = new List<float>(); var uv = new List<float>(); var idx = new List<int>();
            var weights = new List<IReadOnlyList<(int, float)>>();
            for (int r = 0; r < rings; r++)
                for (int a = 0; a < around; a++)
                {
                    float t = r / (rings - 1f), angle = a * MathF.Tau / around;
                    var n = side * MathF.Cos(angle) + up * MathF.Sin(angle);
                    var p = Vector3.Transform(Vector3.Lerp(from, to, t) + n * (0.05f - 0.01f * t), toMesh);
                    pos.AddRange([p.X, p.Y, p.Z]); nrm.AddRange([n.X, n.Y, n.Z]); uv.AddRange([t, a / (float)around]);
                    weights.Add(part == 0 ? V((0, 1f - t * t), (1, t * t)) : V((1, 1f - t), (2, t)));
                    if (r + 1 < rings)
                    {
                        int i = r * around + a, j = r * around + (a + 1) % around;
                        idx.AddRange([i, j, i + around, j, j + around, i + around]);
                    }
                }
            faces.Add(new ModelFace(pos.ToArray(), nrm.ToArray(), uv.ToArray(), idx.ToArray(), 0) { Weights = ModelWeights.From(weights) });
        }
        return new ModelMesh("arm", faces) { Skin = new ModelSkin(ArmJoints, inverse, bindShape) };
    }

    private static Vector3 At(float[] positions, int v) => new(positions[v * 3], positions[v * 3 + 1], positions[v * 3 + 2]);

    private static Vector3 Skinned(Vector3 p, Matrix4x4 bindShape, IReadOnlyList<Matrix4x4> inverseBind, byte[] joints, float[] weights, int v, Matrix4x4[] world)
    {
        var sum = Vector3.Zero;
        for (int k = 0; k < 4; k++)
            if (weights[v * 4 + k] > 0)
            {
                int j = joints[v * 4 + k];
                sum += weights[v * 4 + k] * Vector3.Transform(p, bindShape * inverseBind[j] * world[j]);
            }
        return sum;
    }

    /// <summary>The arm joints' world matrices with the shoulder, elbow and wrist turned by the given degrees.</summary>
    private static Matrix4x4[] Pose(float shoulder, float elbow, float wrist)
    {
        var sk = Skeleton.Value;
        var rest = ArmJoints.Select(n => sk.DefaultWorld[sk.IndexOf(n)]).ToArray();
        var turns = new[] { shoulder, elbow, wrist };
        var world = new Matrix4x4[3];
        var parent = Matrix4x4.Identity;
        var parentRest = Matrix4x4.Identity;
        for (int i = 0; i < 3; i++)
        {
            Assert.True(Matrix4x4.Invert(parentRest, out var inv));
            world[i] = Matrix4x4.CreateRotationZ(turns[i] * MathF.PI / 180f) * (rest[i] * inv) * parent;
            parent = world[i];
            parentRest = rest[i];
        }
        return world;
    }

    [Theory]
    [InlineData(1f)]
    [InlineData(2.5f)]
    public void A_posed_arm_is_the_same_before_writing_and_after_reading_at_every_level_of_detail(float uploadScale)
    {
        var arm = Arm();
        var plan = LmvModelUpload.Plan(new ImportedModel([arm], [ModelMaterial.Default], []), new ModelSettings(Scale: uploadScale), "arm", "",
            Guid.Empty, Guid.Empty, _ => null);
        var asset = Assert.Single(plan.Meshes);
        var read = MeshSkinReader.Read(asset);
        var geometry = LmvMesh.Decode(Guid.NewGuid(), asset).Geometry!;
        var block = read.Block;
        Assert.NotNull(block);
        var size = plan.Instances[0].Scale;
        var centre = plan.Instances[0].Position;
        Matrix4x4[][] poses = [Pose(0, 0, 0), Pose(0, 90, 0), Pose(-45, 30, -60)];
        var triangles = new int[4];
        for (int lod = 0; lod < 4; lod++)
        {
            var faces = geometry.Lods[lod]!.Faces;
            var influences = read.Lods[lod];
            Assert.NotNull(influences);
            triangles[lod] = geometry.Lods[lod]!.Triangles;
            double worst = 0;
            int checkedVertices = 0;
            for (int f = 0; f < faces.Count; f++)
            {
                var source = arm.Faces[f];
                Assert.Equal(faces[f].Vertices, influences[f].Vertices);
                for (int v = 0; v < faces[f].Vertices; v++)
                {
                    // the vertex of the model this one came from: where its normalised position lies in the model's own space
                    var inModel = (At(faces[f].Positions, v) * size + centre) / uploadScale;
                    int from = Enumerable.Range(0, source.Vertices).MinBy(i => Vector3.DistanceSquared(At(source.Positions, i), inModel));
                    foreach (var pose in poses)
                    {
                        var before = Skinned(At(source.Positions, from), arm.Skin!.BindShape, arm.Skin.InverseBind, source.Weights!.Joints, source.Weights.Weights, from, pose);
                        var after = Skinned(At(faces[f].Positions, v), block.BindShape, block.InverseBind, influences[f].Joints, influences[f].Weights, v, pose);
                        worst = Math.Max(worst, Vector3.Distance(before, after));
                    }
                    checkedVertices++;
                }
            }
            output.WriteLine($"scale {uploadScale}, LOD {lod}: {triangles[lod]} triangles, {checkedVertices} vertices, worst {worst * 1000:F4} mm");
            Assert.True(checkedVertices > 0);
            Assert.InRange(worst, 0, 0.001);
        }
        Assert.True(triangles[0] < triangles[1] && triangles[1] < triangles[2] && triangles[2] < triangles[3], string.Join(",", triangles));
    }

    [Fact]
    public void Simplified_faces_keep_each_kept_vertexs_own_weights()
    {
        var face = Arm().Faces[0];
        var simplified = ModelLods.Simplify([face], face.Triangles / 9)[0];
        Assert.InRange(simplified.Vertices, 3, face.Vertices - 1);
        Assert.NotNull(simplified.Weights);
        Assert.Equal(simplified.Vertices * 4, simplified.Weights.Weights.Length);
        for (int v = 0; v < simplified.Vertices; v++)
        {
            int from = Enumerable.Range(0, face.Vertices).Single(i => At(face.Positions, i) == At(simplified.Positions, v));
            Assert.Equal(Influences(face.Weights!, from), Influences(simplified.Weights, v));
        }
    }

    // ---------------- item 6b: real rigged meshes from the local fixtures ----------------

    [LocalMeshesFact]
    public void Rigged_meshes_from_the_local_fixtures_survive_being_written_again()
    {
        int done = 0, skipped = 0, unknownJoints = 0;
        string? more = Environment.GetEnvironmentVariable(LocalMeshesFactAttribute.MoreVariable);
        var files = Directory.GetFiles(LocalMeshesFactAttribute.Folder, "*.mesh").Order(StringComparer.Ordinal)
            .Concat(string.IsNullOrEmpty(more) ? [] : Directory.GetFiles(more, "*.mesh").Order(StringComparer.Ordinal));
        float worst = 0;
        foreach (var path in files)
        {
            var bytes = File.ReadAllBytes(path);
            var decoded = LmvMesh.Decode(Guid.NewGuid(), bytes);
            if (!decoded.Ok || decoded.Geometry!.Skin?.Data is not { Block: { } block } data || block.BindingsDropped || block.JointNames.Count == 0 || data.Lods[3] is null || decoded.Geometry.Lods[3] is null)
            {
                skipped++;   // unrigged, refused by the decoder, or with no rigged high level to read
                continue;
            }
            var skin = new ModelSkin(block.JointNames, block.InverseBind, block.BindShape)
            { AlternateInverseBind = block.AlternateInverseBind, PelvisOffset = block.PelvisOffset, LockScaleIfJointPosition = block.LockScaleIfJointPosition };
            var lods = new IReadOnlyList<ModelFace>[4];
            for (int lod = 0; lod < 4; lod++)
            {
                int from = decoded.Geometry.Lods[lod] is not null && data.Lods[lod] is not null ? lod : 3;
                lods[lod] = decoded.Geometry.Lods[from]!.Faces.Select((f, i) => new ModelFace(f.Positions, f.Normals,
                    f.Uvs.Length == f.Vertices * 2 ? f.Uvs : new float[f.Vertices * 2], f.Indices, i)
                    { Weights = new ModelWeights(data.Lods[from]![i].Joints, data.Lods[from]![i].Weights) }).ToArray();
            }
            var again = MeshSkinReader.Read(LmvModelUpload.WriteMeshAsset(lods, PhysicsSource.None, skin));
            string name = Path.GetFileName(path);
            Assert.True(again.Block is not null, $"{name}: {again.BlockProblem}");
            Assert.Equal(block.JointNames, again.Block.JointNames);
            Assert.Equal(block.InverseBind, again.Block.InverseBind);
            Assert.Equal(block.BindShape, again.Block.BindShape);
            Assert.Equal(block.AlternateInverseBind, again.Block.AlternateInverseBind);
            if (block.AlternateInverseBind.Count > 0)
                Assert.Equal((block.PelvisOffset, block.LockScaleIfJointPosition), (again.Block.PelvisOffset, again.Block.LockScaleIfJointPosition));
            for (int lod = 0; lod < 4; lod++)
                for (int f = 0; f < lods[lod].Count; f++)
                {
                    if (lods[lod][f].Triangles == 0) continue;
                    var face = again.Lods[lod]![f];
                    Assert.Equal((lods[lod][f].Vertices, 0, 0), (face.Vertices, face.Repaired, face.Unmatched));
                    worst = Math.Max(worst, AssertSameWeights(lods[lod][f].Weights!, new ModelWeights(face.Joints, face.Weights), face.Vertices, 0.0015f));
                }
            unknownJoints += ModelSkins.Match(skin, Rig.Value).Unknown.Count;
            done++;
        }
        output.WriteLine($"{done} rigged meshes written and read again; worst weight difference {worst}; joint names the skeleton lacks: {unknownJoints}; files passed over (unrigged, refused or without a rigged high level): {skipped}");
        // ten or more when a folder of further meshes is named; the fixtures alone hold only a few
        int least = string.IsNullOrEmpty(more) ? 1 : 10;
        Assert.True(done >= least, $"only {done} rigged meshes");
    }
}

/// <summary>A test on the mesh assets of the local fixtures (grid content, never committed): skipped with its reason when there are none.</summary>
public sealed class LocalMeshesFactAttribute : FactAttribute
{
    /// <summary>A further folder of .mesh files to read as well.</summary>
    public const string MoreVariable = "NV_RIGGED_MESH_DIR";

    public static string Folder => Path.Combine(TestPaths.FixturesLocal, "assets");

    public LocalMeshesFactAttribute()
    {
        if (!Directory.Exists(Folder) || Directory.GetFiles(Folder, "*.mesh").Length == 0)
            Skip = "local-only mesh assets are absent from fixtures-local\\assets (grid content, never committed)";
    }
}
