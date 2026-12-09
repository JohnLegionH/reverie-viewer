// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Avatars;
using Viewer.Core.Imaging;
using Viewer.Godot.Presentation;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>One square of 1 m, horizontal at <paramref name="z"/> above the region centre, facing up (normals up), as a surface. <paramref name="backFacing"/>
    /// winds its triangles the other way round, so that seen from above it is a back face.</summary>
    private static PreparedSurface FlatQuad(float z, bool backFacing)
    {
        const float x = 128f, y = 128f, h = 0.5f;
        float[] pos = [x - h, y - h, z, x + h, y - h, z, x + h, y + h, z, x - h, y + h, z];
        float[] nrm = [0, 0, 1, 0, 0, 1, 0, 0, 1, 0, 0, 1];
        int[] idx = backFacing ? [0, 2, 1, 0, 3, 2] : [0, 1, 2, 0, 2, 3];
        return MeshSurfaceData.Encode(new Viewer.Core.Meshing.MeshFace(pos, nrm, [0, 0, 1, 0, 1, 1, 0, 1], idx));
    }

    private static ImageTexture FlatTexture(byte r, byte g, byte b, byte a)
    {
        const int n = 8;
        var px = new byte[n * n * 4];
        for (int i = 0; i < px.Length; i += 4) { px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = a; }
        var img = Image.CreateFromData(n, n, true, Image.Format.Rgba8, MipChain.Build(n, n, px));
        var tex = ImageTexture.CreateFromImage(img);
        img.Dispose();
        return tex;
    }

    /// <summary>The mean colour of the middle 20 by 20 pixels of the picture.</summary>
    private static (double R, double G, double B) CentreColour(Image img)
    {
        var d = img.GetData();
        int w = img.GetWidth(), h = img.GetHeight();
        double r = 0, g = 0, b = 0;
        int n = 0;
        for (int y = h / 2 - 10; y < h / 2 + 10; y++)
            for (int x = w / 2 - 10; x < w / 2 + 10; x++) { int i = (y * w + x) * 4; r += d[i]; g += d[i + 1]; b += d[i + 2]; n++; }
        return (r / n, g / n, b / n);
    }

    private static void LookDown(Camera3D rig, float z)
    {
        rig.Fov = 30f; rig.Near = 0.1f; rig.Far = 100f;
        rig.Position = new Vector3(128f, z + 2.0f, -127.2f);
        rig.LookAt(new Vector3(128f, z, -128f), Vector3.Up);
    }

    /// <summary>
    /// The tie order of the alpha-blended body parts: the skirt, the eyelash and the hair drawn over one another at the same depth (one square each, the same
    /// triangles), with the parts' own materials, must come out in the official order (skirt, then eyelash, then hair: LLVOAvatar::renderTransparent), whatever
    /// order the surfaces of the mesh are in. Skirt red, eyelash green, hair blue, each at 60 per cent alpha: the last drawn gives the most. The same is rendered
    /// with the mesh's surfaces in the official order and in the opposite one. --tr-alter=nopriority (the control): the parts' draw priority removed, so the
    /// engine's own surface order shows and the check MUST fail.
    /// </summary>
    private async Task<int> AvatarSystemTie(string? alter)
    {
        var rig = MakeRig();
        LookDown(rig.Camera, 22f);
        var order = TransparentMeshDraw.AlphaPassOrder;   // skirtMesh, eyelashMesh, hairMesh
        var colours = new Dictionary<string, (byte R, byte G, byte B)> { ["skirtMesh"] = (255, 0, 0), ["eyelashMesh"] = (0, 255, 0), ["hairMesh"] = (0, 0, 255) };
        var results = new List<object>();
        foreach (var arrangement in new[] { "official", "opposite" })
        {
            var types = arrangement == "official" ? order.ToList() : order.Reverse().ToList();
            var mesh = Rids.MeshCreate("test mesh");
            var keep = new List<IDisposable>();
            var chain = new List<Material>();
            for (int i = 0; i < types.Count; i++)
            {
                PrimLayer.HandOver(mesh, FlatQuad(22f, backFacing: false));
                var c = colours[types[i]];
                var tex = FlatTexture(c.R, c.G, c.B, 153);
                keep.Add(tex);
                var m = AvatarLayer.MeshMaterial(types[i], tex, Colors.White, small: false, chain);
                if (alter == "nopriority") { m.RenderPriority = 0; foreach (var n in chain) n.RenderPriority = 0; }
                keep.Add(m);
                RenderingServer.MeshSurfaceSetMaterial(mesh, i, m.GetRid());
            }
            var inst = Rids.InstanceCreate2(mesh, rig.Scenario, "test instance");
            await Frames(8);
            var img = rig.Texture.GetImage();
            img.Convert(Image.Format.Rgba8);
            var (r, g, b) = CentreColour(img);
            img.SavePng(Path.Combine(_out, _tag + "-" + arrangement + ".png"));
            // the last drawn gives the most: hair (blue) over eyelash (green) over skirt (red)
            bool ok = b > g + 10 && g > r + 10;
            if (!ok) _failures.Add($"the skirt, eyelash and hair are not drawn in that order with the surfaces in the {arrangement} order: red {r:0.0}, green {g:0.0}, blue {b:0.0} (blue over green over red expected)");
            results.Add(new { arrangement, surfaces = string.Join(",", types), red = Math.Round(r, 1), green = Math.Round(g, 1), blue = Math.Round(b, 1), in_official_order = ok });
            Rids.Free(inst);
            Rids.Free(mesh);
            foreach (var k in keep) k.Dispose();
            foreach (var k in chain) k.Dispose();
        }
        _result["mode"] = "avatar-system-tie";
        _result["avatar_system_tie"] = new { altered = alter, cases = results };
        return _failures.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// The band of the avatar's blended parts against the world's own blended faces. The official viewer draws an avatar's skirt, eyelash and hair in the avatar
    /// pool, which comes before both alpha pools (LLVOAvatar::renderTransparent, llvoavatar.cpp 5384-5431; pool order lldrawpool.h 71-78, LLPipeline::compare_pools,
    /// pipeline.h 918-937), and the hair's second pass writes depth where its alpha is at least 0.2 (llviewerjoint.cpp 98-117). So a blended square BEHIND the hair
    /// is cut by the hair and shows nothing of itself, and one IN FRONT is blended over the hair, whether it is a prim face or a particle. The hair is a square
    /// with the real hair passes and a texture at half alpha (so that, without the band, a square behind it would show through). Each arrangement is compared with
    /// the hair alone: behind = the same colour within 3 of 255, in front = red raised by at least 30. A last arrangement, a hair of alpha 0.1 (below the cut, so
    /// no depth), is only recorded. --tr-alter=noband (the control): the hair's draw priority removed, so the square behind is drawn first and the hair blended over
    /// it; the check MUST fail on the squares behind.
    /// </summary>
    private async Task<int> AvatarSystemBand(string? alter)
    {
        var rig = MakeRig();
        LookDown(rig.Camera, 22f);
        var results = new List<object>();

        async Task<(double R, double G, double B)> Draw(byte hairAlpha, string? other, float otherZ)
        {
            var chain = new List<Material>();
            var hairTex = FlatTexture(0, 0, 255, hairAlpha);
            var hairMat = AvatarLayer.MeshMaterial("hairMesh", hairTex, Colors.White, small: false, chain);
            if (alter == "noband") { hairMat.RenderPriority = 0; foreach (var n in chain) n.RenderPriority = 0; }
            var hairMesh = Rids.MeshCreate("test mesh");
            PrimLayer.HandOver(hairMesh, FlatQuad(22f, backFacing: false));
            RenderingServer.MeshSurfaceSetMaterial(hairMesh, 0, hairMat.GetRid());
            var hair = Rids.InstanceCreate2(hairMesh, rig.Scenario, "test instance");
            Rid otherMesh = default, otherInst = default;
            Material? otherMat = null;
            ImageTexture? otherTex = null;
            if (other == "prim")
            {
                // the prim layer's own material for a 90 per cent red face
                otherMat = PrimLayer.ColourMaterial(new Viewer.Core.World.Rgba(1f, 0f, 0f, 0.9f));
                otherMesh = Rids.MeshCreate("test mesh");
                PrimLayer.HandOver(otherMesh, FlatQuad(otherZ, backFacing: false));
                RenderingServer.MeshSurfaceSetMaterial(otherMesh, 0, otherMat.GetRid());
                otherInst = Rids.InstanceCreate2(otherMesh, rig.Scenario, "test instance");
            }
            else if (other == "particle")
            {
                // a particle batch's own shader (source alpha, one minus source alpha), as a material override on the instance
                var shader = new Shader { Code = ParticleLayer.ShaderCode(Viewer.Core.World.ParticleBlend.Map(Viewer.Core.World.ParticleBlend.SourceAlpha, Viewer.Core.World.ParticleBlend.OneMinusSourceAlpha), emissive: true) };
                var sm = new ShaderMaterial { Shader = shader };
                otherTex = FlatTexture(255, 0, 0, 230);
                sm.SetShaderParameter("tex", otherTex);
                otherMat = sm;
                otherMesh = Rids.MeshCreate("test mesh");
                PrimLayer.HandOver(otherMesh, FlatQuad(otherZ, backFacing: false));
                otherInst = Rids.InstanceCreate2(otherMesh, rig.Scenario, "test instance");
                RenderingServer.InstanceGeometrySetMaterialOverride(otherInst, sm.GetRid());
            }
            await Frames(8);
            var img = rig.Texture.GetImage();
            img.Convert(Image.Format.Rgba8);
            var c = CentreColour(img);
            img.SavePng(Path.Combine(_out, _tag + "-" + (other ?? "alone") + (otherZ < 22f ? "-behind" : otherZ > 22f ? "-front" : "") + (hairAlpha < 50 ? "-soft" : "") + ".png"));
            Rids.Free(hair); Rids.Free(hairMesh);
            if (otherInst.IsValid) Rids.Free(otherInst);
            if (otherMesh.IsValid) Rids.Free(otherMesh);
            otherMat?.Dispose(); otherTex?.Dispose();
            hairMat.Dispose(); hairTex.Dispose();
            foreach (var k in chain) k.Dispose();
            return c;
        }

        const byte hairAlpha = 128;
        var alone = await Draw(hairAlpha, null, 22f);
        foreach (var other in new[] { "prim", "particle" })
            foreach (var where in new[] { "behind", "front" })
            {
                var c = await Draw(hairAlpha, other, where == "behind" ? 21.5f : 22.5f);
                double diff = Math.Max(Math.Abs(c.R - alone.R), Math.Max(Math.Abs(c.G - alone.G), Math.Abs(c.B - alone.B)));
                bool ok = where == "behind" ? diff <= 3.0 : c.R >= alone.R + 30.0;
                if (!ok)
                    _failures.Add(where == "behind"
                        ? $"a blended {other} behind the hair shows through it (the hair's depth should cut it): hair alone {alone.R:0.0},{alone.G:0.0},{alone.B:0.0}, with it {c.R:0.0},{c.G:0.0},{c.B:0.0}"
                        : $"a blended {other} in front of the hair is not drawn over it: hair alone {alone.R:0.0},{alone.G:0.0},{alone.B:0.0}, with it {c.R:0.0},{c.G:0.0},{c.B:0.0}");
                results.Add(new { other, where, red = Math.Round(c.R, 1), green = Math.Round(c.G, 1), blue = Math.Round(c.B, 1), max_difference_from_hair_alone = Math.Round(diff, 1), as_official = ok });
            }
        // observe only: hair below the depth cut (alpha 0.1 is under the official 0.2), a prim behind it
        var softAlone = await Draw(26, null, 22f);
        var softBehind = await Draw(26, "prim", 21.5f);
        var observed = new { hair_alpha = 26, hair_alone = new[] { Math.Round(softAlone.R, 1), Math.Round(softAlone.G, 1), Math.Round(softAlone.B, 1) }, prim_behind = new[] { Math.Round(softBehind.R, 1), Math.Round(softBehind.G, 1), Math.Round(softBehind.B, 1) } };
        _result["mode"] = "avatar-system-band";
        _result["avatar_system_band"] = new { altered = alter, hair_alone = new[] { Math.Round(alone.R, 1), Math.Round(alone.G, 1), Math.Round(alone.B, 1) }, cases = results, soft_edge_observed = observed };
        return _failures.Count == 0 ? 0 : 1;
    }

    /// <summary>
    /// The lighting the front-cull pass gives a back face. The official avatar shader (deferred/avatarV.glsl and avatarF.glsl) takes the vertex normal as it is and
    /// does not turn it round for a back face, so a back face and a front face with the same normal are lit alike. The same square with the same upward normals is
    /// drawn once as a front face (cull back) and once as a back face (cull front), each opaque mid grey (so that neither saturates), and the two colours must agree within 2 of 255.
    /// </summary>
    private async Task<int> AvatarBackFaceLight()
    {
        var rig = MakeRig();
        LookDown(rig.Camera, 22f);
        var seen = new List<(double R, double G, double B)>();
        foreach (var back in new[] { false, true })
        {
            var mesh = Rids.MeshCreate("test mesh");
            PrimLayer.HandOver(mesh, FlatQuad(22f, backFacing: back));
            var tex = FlatTexture(110, 110, 110, 255);
            var m = AvatarLayer.BodyPassMaterial(new DrawPass(back ? DrawCull.Front : DrawCull.Back, ColorWrite: true, DepthWrite: true), tex, Colors.White);
            RenderingServer.MeshSurfaceSetMaterial(mesh, 0, m.GetRid());
            var inst = Rids.InstanceCreate2(mesh, rig.Scenario, "test instance");
            await Frames(8);
            var img = rig.Texture.GetImage();
            img.Convert(Image.Format.Rgba8);
            seen.Add(CentreColour(img));
            img.SavePng(Path.Combine(_out, _tag + (back ? "-back" : "-front") + ".png"));
            Rids.Free(inst);
            Rids.Free(mesh);
            m.Dispose();
            tex.Dispose();
        }
        var (f, k) = (seen[0], seen[1]);
        double diff = Math.Max(Math.Abs(f.R - k.R), Math.Max(Math.Abs(f.G - k.G), Math.Abs(f.B - k.B)));
        if (diff > 2.0) _failures.Add($"a back face (front-cull pass) is lit differently from a front face with the same normal: front {f.R:0.0},{f.G:0.0},{f.B:0.0}, back {k.R:0.0},{k.G:0.0},{k.B:0.0}");
        _result["mode"] = "avatar-back-face-light";
        _result["avatar_back_face_light"] = new { front = new[] { Math.Round(f.R, 1), Math.Round(f.G, 1), Math.Round(f.B, 1) }, back = new[] { Math.Round(k.R, 1), Math.Round(k.G, 1), Math.Round(k.B, 1) }, max_channel_difference = Math.Round(diff, 2) };
        return _failures.Count == 0 ? 0 : 1;
    }
}
