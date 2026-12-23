// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Avatars;
using Viewer.Core.Building;
using Viewer.Core.Meshing;
using Viewer.Core.Protocol;
using Viewer.Core.World;
using Viewer.Godot.Presentation;
using Viewer.Shell;
using Matrix4x4 = System.Numerics.Matrix4x4;
using Quaternion = System.Numerics.Quaternion;
using Vector3 = System.Numerics.Vector3;
using GVector3 = Godot.Vector3;

namespace Viewer.Godot;

/// <summary>
/// Rigged model files on the viewer's own avatar (--tr-avatars=riggedupload --tr-models=&lt;folder of .dae, .glb and .gltf files&gt;): each file is read, planned and
/// written as the upload would write it, the mesh assets are decoded again and worn, and the avatar is drawn standing in its rest pose and in two
/// poses with a bent arm and a bent leg, from the front and its left. The check is that every mesh is read, drawn and skinned and that each pose
/// changes the picture; where the meshes sit is judged from the pictures.
/// </summary>
public partial class TestRender
{
    private static readonly Guid UploadPoseA = Guid.Parse("a77a3000-0000-4000-8000-000000000001"), UploadPoseB = Guid.Parse("a77a3000-0000-4000-8000-000000000002");

    /// <summary>A looping animation in the grid's format that holds each named joint turned as given.</summary>
    private static byte[] HeldPose(params (string Joint, Vector3 Axis, float Degrees)[] turns)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        void Text(string s) { w.Write(System.Text.Encoding.ASCII.GetBytes(s)); w.Write((byte)0); }
        static ushort Signed(float v) => (ushort)Math.Round((Math.Clamp(v, -1f, 1f) + 1f) / 2f * 65535f);
        w.Write((ushort)1); w.Write((ushort)0);
        w.Write(4); w.Write(10f); Text("");                    // priority, duration, no emote
        w.Write(0f); w.Write(10f); w.Write(1);                 // loop in, loop out, looping
        w.Write(0f); w.Write(0f); w.Write(1); w.Write(turns.Length);   // no easing, relaxed hands
        foreach (var (joint, axis, degrees) in turns)
        {
            var q = Quaternion.CreateFromAxisAngle(axis, degrees * MathF.PI / 180f);
            if (q.W < 0) q = Quaternion.Negate(q);
            Text(joint); w.Write(4);
            w.Write(1); w.Write((ushort)0); w.Write(Signed(q.X)); w.Write(Signed(q.Y)); w.Write(Signed(q.Z));
            w.Write(0);                                        // no position keys
        }
        w.Write(0);                                            // no constraints
        return ms.ToArray();
    }

    private async Task<int> AvatarRiggedUpload(AvatarBody body, PreparedSkinnedSurface[] surfaces, string? models)
    {
        var files = models is null || !Directory.Exists(models) ? [] : Directory.GetFiles(models).Where(ModelImport.IsSupportedFile).Order(StringComparer.Ordinal).ToArray();
        if (files.Length == 0) { _failures.Add("--tr-models= must name a folder with model files"); return 1; }
        var avatarRig = new AvatarRig(body.Skeleton);
        var assets = new Viewer.Core.Assets.LocalAssetCache(Path.Combine(_out, _tag + "-poses"));
        assets.PutAnimation(UploadPoseA, HeldPose(("mShoulderLeft", Vector3.UnitX, -45), ("mElbowLeft", Vector3.UnitZ, -90),
            ("mHipLeft", Vector3.UnitY, -60), ("mKneeLeft", Vector3.UnitY, 80)));
        assets.PutAnimation(UploadPoseB, HeldPose(("mShoulderLeft", Vector3.UnitX, 35), ("mElbowLeft", Vector3.UnitX, -100),
            ("mHipLeft", Vector3.UnitX, 35), ("mKneeLeft", Vector3.UnitY, 60)));
        var report = new List<object>();
        uint local = 9000;
        foreach (var file in files)
        {
            // the extension stays in the name: a mesh may be there both as .dae and as .glb
            string name = Path.GetFileName(file).Replace('.', '-');
            var model = ModelImport.Read(file, File.ReadAllBytes(file), ModelFiles.Beside(Path.GetDirectoryName(Path.GetFullPath(file))!), avatarRig);
            if (!model.Ok) { _failures.Add($"{name}: {model.Refusal} {model.Detail}"); continue; }
            var plan = LmvModelUpload.Plan(model, new ModelSettings(), name, "", Guid.Empty, Guid.Empty, _ => null);
            var pieces = new List<RiggedPiece>();
            for (int i = 0; i < plan.Meshes.Count; i++)
            {
                var id = new Guid(i + 1, 0x77a3, 0x4000, 0x80, 0, 0, 0, 0, 0, 0, 0);
                var decoded = LmvMesh.Decode(id, plan.Meshes[i]);
                if (!decoded.Ok || decoded.Geometry!.Skin?.Data?.Block is null) { _failures.Add($"{name}: mesh {i} has no readable skin"); continue; }
                var colour = i % 2 == 0 ? new Rgba(0.85f, 0.2f, 0.15f, 1) : new Rgba(0.15f, 0.4f, 0.85f, 1);
                pieces.Add(new(id, decoded.Geometry, 9, new FaceColors(colour)));
            }

            var rig = MakeRig(new Vector2I(960, 720));
            var scenario = rig.Scenario;
            var floor = Floor(scenario, new Vector3(128, 128, 20), 8f);
            var world = new WorldState(new Viewer.Core.Diagnostics.CoreLog(new DiscardSink(), "test-render"));
            world.BeginRegion(FixtureSim, new Viewer.Core.Session.RegionInfo("rigged-upload", 1000, 1000, 256, 256, true));
            double now = 0;
            var view = MakeView("server", rig);
            using var animations = AnimationSourceFor(assets.Directory);
            var own = RiggedAgents[0];
            var avatars = new AvatarPresenter(scenario, world, own, Task.FromResult<AvatarPresenter.LoadedBody?>(new(body, surfaces)), animations, null, null, () => now);
            using var meshes = RiggedMeshes(pieces);
            var prims = new PrimLayer(scenario, world, meshes, null, _budget);
            var presenter = new WorldPresenter(world, view, prims: prims, avatars: avatars);
            world.ApplyAvatar(FixtureSim, new(800, own, "Example User", new(128, 128, 20.95f), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f)));
            foreach (var piece in pieces)
                world.ApplyObject(FixtureSim, WornRigged(local++, 800, piece), eventIsAttachment: true);
            var cam = rig.Camera;
            cam.Fov = 36f; cam.Near = 0.1f; cam.Far = 100f;
            cam.Position = new GVector3(131.4f, 21.6f, -130.6f);   // in front of the avatar, which faces east, and to its left
            cam.LookAt(new GVector3(128f, 20.95f, -128f), GVector3.Up);
            prims.Camera = cam.GlobalPosition;

            var sw = Stopwatch.StartNew();
            bool Settled() => avatars.Drawn == 1 && avatars.BodiesPending == 0 && prims.Instances == pieces.Count && prims.Dirty == 0
                && (Figure(prims.Describe(), "rigged_shown") ?? 0) == pieces.Count && (Figure(prims.Describe(), "rigged_lod_min") ?? 3) == 3;
            while (!Settled() && sw.Elapsed < TimeSpan.FromSeconds(30))
            {
                prims.UpdateLods();
                presenter.Frame();
                await Frames(1);
            }
            if (!Settled()) _failures.Add($"{name}: not settled in 30 s: rigged meshes drawn {prims.Instances} of {pieces.Count}");

            async Task<Image> Picture(string pose)
            {
                presenter.Frame();
                now += 1.0;
                presenter.Frame();
                await SettlePoses(avatars, presenter);
                await Frames(8);
                presenter.Frame();
                ExpectBodiesSettled(avatars, $"{name} {pose}");
                var image = rig.Texture.GetImage();
                image.Convert(Image.Format.Rgba8);
                image.SavePng(Path.Combine(_out, $"{_tag}-{name}-{pose}.png"));
                return image;
            }
            async Task<Image> Posed(Guid animation, int sequence, string pose)
            {
                world.ApplyAnimations(FixtureSim, own, [new(animation, sequence)]);
                var wait = Stopwatch.StartNew();
                while ((animations.InFlight != 0 || animations.Waiting != 0 || animations.Ready < sequence) && wait.Elapsed < TimeSpan.FromSeconds(30))
                {
                    presenter.Frame();
                    await Frames(1);
                }
                return await Picture(pose);
            }
            var standing = await Picture("standing");
            var first = await Posed(UploadPoseA, 1, "pose-a");
            var second = await Posed(UploadPoseB, 2, "pose-b");
            double Changed(Image a, Image b) => ImageDiff.Compare(a.GetData(), b.GetData(), a.GetWidth(), a.GetHeight(), 4,
                new DiffTolerance(ChannelThreshold: 24, MaxDifferingFraction: 1, MaxMeanAbsError: 255)).DifferingFraction;
            double changedA = Changed(standing, first), changedB = Changed(first, second);
            if (!(changedA > 0.003 && changedB > 0.003)) _failures.Add($"{name}: the poses changed only {changedA:P2} and {changedB:P2} of the picture");
            report.Add(new { file = name, warnings = model.Warnings.Select(w => $"{w.Key}: {w.Detail}").ToArray(), meshes = pieces.Count, drawn = prims.Instances, shown = Figure(prims.Describe(), "rigged_shown"), changed_a = Math.Round(changedA, 4), changed_b = Math.Round(changedB, 4) });

            presenter.Dispose();
            prims.Clear();
            view.Clear();
            if (view is Node n) { n.GetParent()?.RemoveChild(n); n.Free(); }
            Rids.Free(floor.Instance);
            Rids.Free(floor.Mesh);
            floor.Material.Dispose();
            world.Dispose();
        }
        _result["mode"] = "avatars-rigged-upload";
        _result["avatars_rigged_upload"] = new { files = report };
        return _failures.Count == 0 ? 0 : 1;
    }
}
