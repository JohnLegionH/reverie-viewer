// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Avatars;
using Viewer.Core.Building;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>What the upload window needs from a model: what it says about a rigged file, the plain upload of one, and the region's mesh upload
/// permission. No grid, no engine and no shared state.</summary>
public class ModelUploadWindowTests
{
    private static readonly Lazy<AvatarRig> Rig = new(() =>
    {
        string folder = Path.Combine(TestPaths.RepoRoot, "vendor", "second-life-character");
        return new AvatarRig(CharacterSkeleton.Parse(File.ReadAllBytes(Path.Combine(folder, "avatar_skeleton.xml")), File.ReadAllBytes(Path.Combine(folder, "avatar_lad.xml"))));
    });

    private static readonly string[] Arm = ["mShoulderLeft", "mElbowLeft", "mWristLeft"];

    private static Matrix4x4 Bind(string joint, Vector3 moved)
    {
        var rest = new Matrix4x4[Rig.Value.NodeCount];
        JointWorlds.Rest(Rig.Value, rest);
        var world = JointWorlds.Of(Rig.Value.Find(joint), rest);
        world.Translation += moved;
        Assert.True(Matrix4x4.Invert(world, out var inverse));
        return inverse;
    }

    private static ImportedModel Sleeve(Vector3 elbowMoved = default, Vector3 allMoved = default, Matrix4x4? bindShape = null, string[]? names = null)
    {
        names ??= Arm;
        var binds = Arm.Select((n, i) => Bind(n, allMoved + (i == 1 ? elbowMoved : default))).ToArray();
        var face = new ModelFace([0, 0, 0, 1, 0, 0, 0, 1, 0], [1, 0, 0, 1, 0, 0, 1, 0, 0], [0, 0, 1, 0, 0, 1], [0, 1, 2], 0)
        {
            Weights = ModelWeights.From([[(0, 1f)], [(1, 1f)], [(2, 1f)]]),
        };
        var mesh = new ModelMesh("sleeve", [face]) { Skin = new ModelSkin(names, binds, bindShape ?? Matrix4x4.Identity) };
        return new ImportedModel([mesh], [], []);
    }

    private static ImportedModel Fixture(string name)
    {
        string path = Path.Combine(TestPaths.RepoRoot, "fixtures", "rigged-upload", name);
        return ModelImport.Read(path, File.ReadAllBytes(path), ModelFiles.Beside(Path.GetDirectoryName(path)!), Rig.Value);
    }

    [Theory]
    [InlineData(0, 0, false, false, false, false, false, 0, "model.off.empty")]
    [InlineData(1, 1, true, false, false, false, true, 1, "model.off.sending")]
    [InlineData(1, 1, false, true, false, false, true, 1, "model.off.done")]
    [InlineData(1, 0, false, false, false, false, false, 0, "model.none")]
    [InlineData(1, 1, false, false, false, true, true, 0, "model.refused.no_permission")]
    [InlineData(1, 1, false, false, true, false, false, 0, "upload.cost.no_service")]
    [InlineData(1, 1, false, false, false, false, false, 0, "model.fee.checking")]
    [InlineData(2, 2, false, false, false, false, true, 0, "model.off.refused")]
    [InlineData(2, 1, false, false, false, false, true, 1, null)]
    public void Upload_says_why_it_is_off(int models, int readable, bool sending, bool done, bool noService, bool noPermission, bool feesKnown, int priced, string? reason) =>
        Assert.Equal(reason, ModelUploadButton.OffReason(models, readable, sending, done, noService, noPermission, feesKnown, priced));

    [Fact]
    public void A_long_warning_list_is_cut_and_the_rest_counted()
    {
        var warnings = Enumerable.Range(0, 60).Select(i => (ModelWarnings.SkinWornSmall, (string?)$"mesh{i}: 4 mm")).ToArray();
        var (shown, more) = ModelRigInfo.WarningLines(warnings);
        Assert.Equal((50, 10), (shown.Count, more));
        Assert.Equal((ModelWarnings.SkinWornSmall, "mesh0: 4 mm"), shown[0]);
    }

    [Fact]
    public void A_warning_s_detail_is_cut_to_a_length_that_can_be_read()
    {
        var (shown, more) = ModelRigInfo.WarningLines([(ModelWarnings.SkinWornSmall, new string('a', 100_000)), (ModelWarnings.SkinWornLarge, null)]);
        Assert.Equal((201, "", 0), (shown[0].Detail.Length, shown[1].Detail, more));
        Assert.EndsWith("\u2026", shown[0].Detail);
    }

    // a mesh without skin weights is drawn and uploaded where its bind shape puts it, not at the size of its own coordinates
    [Fact]
    public void A_rigged_mesh_made_plain_takes_the_size_its_bind_shape_gives()
    {
        var mesh = Sleeve(bindShape: Matrix4x4.CreateScale(10)).Meshes[0];
        var plain = ModelSkins.Unrigged(mesh);
        Assert.Null(plain.Skin);
        Assert.Equal(mesh.Bounds().Max * 10, plain.Bounds().Max);
    }

    [Fact]
    public void A_rigged_model_states_its_joints_counted_once_over_all_meshes()
    {
        var one = Sleeve();
        var two = one with { Meshes = [one.Meshes[0], one.Meshes[0] with { Name = "other" }] };
        var info = ModelRigInfo.Of(two, Rig.Value);
        Assert.Equal((true, 3), (info.Rigged, info.Joints));
    }

    [Fact]
    public void An_unrigged_model_is_not_stated_as_rigged()
    {
        var mesh = Sleeve().Meshes[0] with { Skin = null };
        var info = ModelRigInfo.Of(new ImportedModel([mesh], [], []), Rig.Value);
        Assert.Equal((false, 0, false), (info.Rigged, info.Joints, info.HasJointPositions));
    }

    [Theory]
    [InlineData("sleeve.dae")]
    [InlineData("sleeve.glb")]
    [InlineData("fitted-leg.dae")]
    [InlineData("fitted-leg.glb")]
    public void A_file_bound_on_the_avatars_own_joints_has_no_joint_positions(string name)
    {
        var model = Fixture(name);
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var info = ModelRigInfo.Of(model, Rig.Value);
        Assert.Equal((true, 3, false), (info.Rigged, info.Joints, info.HasJointPositions));
    }

    [Fact]
    public void A_joint_bound_away_from_its_place_is_a_joint_position()
    {
        Assert.True(ModelRigInfo.Of(Sleeve(elbowMoved: new(0, 0.1f, 0)), Rig.Value).HasJointPositions);
    }

    [Fact]
    public void The_whole_skin_bound_elsewhere_is_not_a_joint_position()
    {
        Assert.False(ModelRigInfo.Of(Sleeve(allMoved: new(0, 0, 0.5f)), Rig.Value).HasJointPositions);
    }

    [Fact]
    public void A_refusal_for_unknown_joints_names_every_one_over_all_meshes()
    {
        var a = Sleeve(names: ["a1", "a2", "mWristLeft"]).Meshes[0];
        var b = Sleeve(names: ["a2", "b1", "b2"]).Meshes[0] with { Name = "other" };
        var model = ModelImport.Validate(new ImportedModel([a, b], [], []), Rig.Value);
        Assert.Equal(ModelRefusals.SkinUnknownJoints, model.Refusal);
        Assert.Equal(["a1", "a2", "b1", "b2"], model.UnknownJoints);
    }

    [Theory]
    [InlineData(3, "j0, j1, j2", 0)]
    [InlineData(5, "j0, j1, j2, j3, j4", 0)]
    [InlineData(12, "j0, j1, j2, j3, j4", 7)]
    public void The_first_few_names_are_shown_and_the_rest_counted(int count, string shown, int more)
    {
        Assert.Equal((shown, more), ModelRigInfo.FirstNames(Enumerable.Range(0, count).Select(i => "j" + i).ToArray()));
    }

    [Fact]
    public void Without_skin_weights_the_model_is_planned_as_a_plain_mesh_where_the_bind_shape_puts_it()
    {
        var model = Sleeve(bindShape: Matrix4x4.CreateScale(2) * Matrix4x4.CreateTranslation(0, 0, 3));
        var with = LmvPlan(model, new ModelSettings());
        var without = LmvPlan(model, new ModelSettings(IncludeSkin: false));
        Assert.NotNull(Decode(with).Skin);
        Assert.Null(Decode(without).Skin);
        Assert.Equal(new Vector3(1, 1, 0.01f), with.Instances[0].Scale);
        Assert.Equal(new Vector3(2, 2, 0.01f), without.Instances[0].Scale);
        Assert.Equal(new Vector3(1, 1, 3), without.Instances[0].Position);
    }

    [Fact]
    public void A_plain_model_is_planned_the_same_whether_skin_weights_are_included_or_not()
    {
        var mesh = Sleeve().Meshes[0] with { Skin = null };
        var model = new ImportedModel([mesh], [], []);
        Assert.Equal(LmvPlan(model, new ModelSettings()).Meshes[0], LmvPlan(model, new ModelSettings(IncludeSkin: false)).Meshes[0]);
    }

    private static ModelUploadPlan LmvPlan(ImportedModel m, ModelSettings s) =>
        Viewer.Core.Protocol.LmvModelUpload.Plan(m, s, "n", "", Guid.Empty, Guid.Empty, _ => null);

    private static Viewer.Core.Meshing.MeshGeometry Decode(ModelUploadPlan plan)
    {
        var decoded = Viewer.Core.Protocol.LmvMesh.Decode(Guid.NewGuid(), plan.Meshes[0]);
        Assert.True(decoded.Ok);
        return decoded.Geometry!;
    }

    private sealed class Region(bool? allowed) : IModelUploadService
    {
        public bool? Allowed = allowed;
        public int Requests, Sends;
        public bool? MeshUploadAllowed => Allowed;

        public Task<ModelTicket> RequestModelAsync(ModelUploadPlan plan, CancellationToken ct)
        {
            Requests++;
            return Task.FromResult(new ModelTicket(new Uri("http://grid.example.org/up"), 10, 1, 1, 1, 1, null));
        }

        public Task<UploadDone> SendModelAsync(Uri uploader, ModelUploadPlan plan, CancellationToken ct)
        {
            Sends++;
            return Task.FromResult(new UploadDone(Guid.NewGuid(), Guid.NewGuid(), null));
        }
    }

    private static ModelJob Job() => new("a", () => new ModelUploadPlan("a", "", Guid.Empty, Guid.Empty, [[1]], [], []));

    [Fact]
    public async Task A_region_that_does_not_allow_mesh_upload_is_sent_nothing()
    {
        var region = new Region(false);
        var batch = new ModelUploadBatch(region, [Job()]);
        await batch.CheckFeesAsync(default);
        await batch.RunAsync(default);
        Assert.Equal((0, 0), (region.Requests, region.Sends));
        Assert.Equal((UploadItemState.Failed, ModelRefusals.NoPermission), (batch.States[0].State, batch.States[0].Error));
    }

    [Fact]
    public async Task A_region_that_stops_allowing_mesh_upload_after_the_fee_is_sent_no_model()
    {
        var region = new Region(true);
        var batch = new ModelUploadBatch(region, [Job()]);
        await batch.CheckFeesAsync(default);
        region.Allowed = false;
        await batch.RunAsync(default);
        Assert.Equal((1, 0), (region.Requests, region.Sends));
        Assert.Equal(ModelRefusals.NoPermission, batch.States[0].Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(null)]
    public async Task A_region_that_allows_mesh_upload_or_does_not_say_is_asked(bool? allowed)
    {
        var region = new Region(allowed);
        var batch = new ModelUploadBatch(region, [Job()]);
        await batch.CheckFeesAsync(default);
        await batch.RunAsync(default);
        Assert.Equal((2, 1), (region.Requests, region.Sends));
    }
}
