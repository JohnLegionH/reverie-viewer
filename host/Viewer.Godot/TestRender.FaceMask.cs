// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Avatars;
using Viewer.Core.World;
using Viewer.Godot.Presentation;
using Viewer.Shell;
using GVector3 = Godot.Vector3;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// An avatar's head drawn with its own head bake and the bake's morph mask, in a 700 x 700 picture from the front at a close-up's distance (0.76 m, 10 degrees above
    /// level, a 22 degree vertical field), aimed at the point halfway down the front of the head (0.06 m behind the foremost point, at the median height of the
    /// frontmost fifth of the head's vertices).
    /// The shape comes from a local JSON file (NV_FACE_LOOK_PARAMS: {"order": [ids], "bytes": [values]}) and the head bake id from NV_FACE_MASK_HEAD_BAKE, its
    /// texture file in the asset cache (--tr-assets=); with either missing the case is skipped with its reason. The avatar goes through the avatar presenter,
    /// which decodes the bake's fifth component as the head's morph mask and makes the body with it (the official viewer scales Displace_Hair_Facial by that mask).
    /// The picture is written, the head's morph and mask are reported, and --tr-golden= compares the picture. --tr-alter=unmasked is the negative control: the
    /// presenter ignores the mask (the morph at its full weight, as before masks were read), the picture changes and the comparison MUST fail.
    /// </summary>
    private async Task<int> AvatarFaceMask(AvatarBody body, PreparedSkinnedSurface[] surfaces, string? assets, string? golden, string? alter)
    {
        string? file = System.Environment.GetEnvironmentVariable("NV_FACE_LOOK_PARAMS");
        string? bakeText = System.Environment.GetEnvironmentVariable("NV_FACE_MASK_HEAD_BAKE");
        if (file is null || !File.Exists(file) || !Guid.TryParse(bakeText, out var headBake) || assets is null)
        {
            _result["skipped"] = "NV_FACE_LOOK_PARAMS, NV_FACE_MASK_HEAD_BAKE and --tr-assets= are not all given";
            return 0;
        }
        if (!new Viewer.Core.Assets.LocalAssetCache(assets).HasTexture(headBake)) { _failures.Add("the asset cache has no texture for the head bake"); return 1; }
        if (body.Shape is null) { _failures.Add("the character folder gave no visual parameters"); return 1; }
        using var doc = JsonDocument.Parse(File.ReadAllText(file));
        var order = doc.RootElement.GetProperty("order").EnumerateArray().Select(e => e.GetInt32()).ToImmutableArray();
        var raw = doc.RootElement.GetProperty("bytes").EnumerateArray().Select(e => (byte)e.GetInt32()).ToArray();
        var vp = new VisualParamSet(raw, order);
        var avatarRig = new AvatarRig(body.Skeleton);
        var shape = AvatarShape.From(avatarRig, body.Shape, vp);
        var measure = shape.Measure(null)!.Value;

        var rig = MakeRig(new Vector2I(700, 700));
        var world = new WorldState(new Viewer.Core.Diagnostics.CoreLog(new DiscardSink(), "test-render"));
        world.BeginRegion(FixtureSim, new Viewer.Core.Session.RegionInfo("face-mask", 1000, 1000, 256, 256, true));
        double now = 0;
        var view = MakeView("server", rig);
        var self = Guid.Parse("5a4e0004-0000-4000-8000-000000000001");
        var agent = Guid.Parse("5a4e0004-0000-4000-8000-000000000011");
        var textures = CacheTextureSource(assets);
        var avatars = new AvatarPresenter(rig.Scenario, world, self, Task.FromResult<AvatarPresenter.LoadedBody?>(new(body, surfaces)), null, textures, null, () => now) { IgnoreMorphMasks = alter == "unmasked" };
        var presenter = new WorldPresenter(world, view, avatars: avatars);

        const float Soles = 20.0f;
        float Num(string name, float fallback) => float.TryParse(System.Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;
        float distance = Num("NV_FACE_LOOK_DISTANCE", 0.76f), fovDeg = Num("NV_FACE_LOOK_FOV", 22.1f), pitch = float.DegreesToRadians(Num("NV_FACE_LOOK_PITCH", 10f));
        var cam = rig.Camera;
        cam.Fov = fovDeg; cam.Near = 0.05f; cam.Far = 100f;

        world.ApplyAvatar(FixtureSim, new(901, agent, "Test User", new(128, 128, Soles + measure.Height / 2), System.Numerics.Quaternion.Identity, new(0.45f, 0.6f, measure.Height)));
        var ids = new Guid[45];
        ids[8] = headBake;   // the head's baked texture entry
        world.ApplyAppearance(FixtureSim, new AvatarAppearanceData(agent, [.. ids], vp, 1, 1), self);

        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!(avatars.Drawn == 1 && avatars.BodiesPending == 0 && avatars.BakeTextures >= 1 && avatars.Morphed >= 1) && sw.Elapsed < TimeSpan.FromSeconds(60)) { presenter.Frame(); await Frames(1); }
        if (!(avatars.BakeTextures >= 1)) _failures.Add("the head bake was not drawn in 60 s");
        for (int i = 0; i < 30; i++) { presenter.Frame(); await Frames(1); }   // the body made with the mask, and any level change of the bake
        // the aim point, from the head as it is drawn: the shape's morphs with the masks the presenter holds, skinned in the pose at clock zero
        var morphed = BodyMorph.Compute(body, body.Shape, shape, avatars.MasksOf(agent));
        var pose = new AvatarPose(body, null);
        var skin = new System.Numerics.Matrix4x4[pose.PaletteSize];
        pose.Evaluate(0, skin, shape, null);
        int hi = body.Parts.ToList().FindIndex(p => p.Type == "headMesh");
        var part = body.Parts[hi];
        var pos = morphed?[hi].Positions ?? part.Positions;
        var head = new System.Numerics.Vector3[pos.Length];
        for (int i = 0; i < pos.Length; i++)
        {
            var a = System.Numerics.Vector3.Transform(pos[i], skin[part.BoneA[i]]);
            var b = System.Numerics.Vector3.Transform(pos[i], skin[part.BoneB[i]]);
            head[i] = a * (1 - part.WeightB[i]) + b * part.WeightB[i];
        }
        var xs = head.Select(v => v.X).Order().ToArray();
        float x80 = xs[(int)(0.8 * (xs.Length - 1))];
        var front = head.Where(v => v.X > x80).ToArray();
        var zs = front.Select(v => v.Z).Order().ToArray();
        var local = new System.Numerics.Vector3(front.Max(v => v.X) - 0.06f, 0f, zs[zs.Length / 2]);
        // the head's frame is the skeleton's: the aim is the point's offset from the eyes' midpoint there, added to where the layer drew the eyes (region metres; the engine's axes are x, z, -y)
        var joints = new AvatarJoints(avatarRig) { Shape = shape };
        joints.Begin(null, 0);
        var eyesHere = (joints.World(avatarRig.Find("mEyeLeft")).Translation + joints.World(avatarRig.Find("mEyeRight")).Translation) / 2;
        if (!avatars.TryDrawnJoint(agent, "mEyeLeft", out var drawnLeft) || !avatars.TryDrawnJoint(agent, "mEyeRight", out var drawnRight)) { _failures.Add("no drawn body to aim at"); return 1; }
        var at = (drawnLeft + drawnRight) / 2 + (local - eyesHere);
        var aim = new GVector3(at.X, at.Z, -at.Y);
        cam.Position = aim + new GVector3(distance * MathF.Cos(pitch), distance * MathF.Sin(pitch), 0f);
        cam.LookAt(aim, GVector3.Up);
        for (int i = 0; i < 4; i++) { presenter.Frame(); await Frames(1); }
        await SettlePoses(avatars, presenter);
        await Frames(8);
        presenter.Frame();
        ExpectBodiesSettled(avatars, "head with its bake and mask");
        var img = rig.Texture.GetImage();
        img.Convert(Image.Format.Rgba8);
        img.SavePng(Path.Combine(_out, _tag + ".png"));
        _result["mode"] = "avatars-face-mask";
        _result["avatars_face_mask"] = new { unmasked = alter == "unmasked", distance, fov = fovDeg, pitch_deg = Num("NV_FACE_LOOK_PITCH", 10f), aim_local = new[] { local.X, local.Y, local.Z }, bake_textures = avatars.BakeTextures, morphed = avatars.Morphed, masks = avatars.MaskReport(agent) };
        if (golden is not null) DiffGolden(img, golden);
        presenter.Dispose();
        view.Clear();
        if (view is Node n) { n.GetParent()?.RemoveChild(n); n.Free(); }
        world.Dispose();
        return _failures.Count == 0 ? 0 : 1;
    }
}
