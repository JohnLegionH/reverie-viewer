// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Avatars;
using Viewer.Godot.Presentation;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// The follow camera about 0.3 m from an avatar's chest. The camera is set up the way the viewer sets up the live camera: the region
    /// overview first (it sets a 1 m near plane), then the follow camera's near plane (<see cref="CameraDefaults.NearMetres"/>, 0.1 m, the
    /// official viewer's). The near side of the avatar MUST be drawn: the same view with the overview's 1 m plane is rendered as a reference, and
    /// most of the central part of the picture must differ from it. --tr-alter=overviewnear leaves the overview's 1 m plane on the camera (the
    /// control): the avatar is cut away, the picture equals the reference, and the check MUST fail. --tr-golden= compares the picture.
    /// </summary>
    private async Task<int> AvatarCloseUp(AvatarBody body, PreparedSkinnedSurface[] surfaces, string? golden, string? alter)
    {
        var rig = MakeRig();
        var floor = Floor(rig.Scenario, new System.Numerics.Vector3(128, 128, 20), 2f);
        var layer = new AvatarLayer(rig.Scenario, body, surfaces);
        layer.Add(new(128, 128, 20), 0f, null, 0, null);
        layer.Frame(0);
        var cam = rig.Camera;
        Stage.Overview(cam, 256, 256);   // what the live camera is given on the first frame in a region
        cam.Fov = CameraDefaults.VerticalFovDegrees;
        if (alter != "overviewnear") cam.Near = CameraDefaults.NearMetres;   // what the follow step then sets
        float chestY = 20f + 0.72f * body.Height;
        const float distanceFromCentreLine = 0.42f;   // the chest's front is about 0.12 m in front of the centre line: about 0.3 m from the lens
        cam.Position = new Vector3(128f + distanceFromCentreLine, chestY, -128f);
        cam.LookAt(new Vector3(128f, chestY, -128f), Vector3.Up);
        await Frames(8);
        var img = rig.Texture.GetImage();
        img.Convert(Image.Format.Rgba8);
        string png = Path.Combine(_out, _tag + ".png");
        img.SavePng(png);

        // the reference: the same view with the overview's 1 m near plane, which cuts the avatar away
        float usedNear = cam.Near;
        cam.Near = 1f;
        await Frames(8);
        var cut = rig.Texture.GetImage();
        cut.Convert(Image.Format.Rgba8);
        cam.Near = usedNear;

        int w = img.GetWidth(), h = img.GetHeight();
        var a = img.GetData(); var b = cut.GetData();
        int total = 0, differing = 0;
        for (int y = h / 4; y < h * 3 / 4; y++)
            for (int x = w / 4; x < w * 3 / 4; x++)
            {
                int i = (y * w + x) * 4;
                total++;
                if (Math.Abs(a[i] - b[i]) > 12 || Math.Abs(a[i + 1] - b[i + 1]) > 12 || Math.Abs(a[i + 2] - b[i + 2]) > 12) differing++;
            }
        double fraction = total == 0 ? 0 : (double)differing / total;
        if (fraction < 0.5)
            _failures.Add($"the near side of the avatar is not drawn: only {fraction:P0} of the central pixels differ from the view with a 1 m near plane (near {usedNear} m)");
        _result["mode"] = "avatar-closeup";
        _result["avatar_closeup"] = new
        {
            near_m = Math.Round(usedNear, 3), lens_to_centre_line_m = distanceFromCentreLine, central_pixels = total,
            differing_from_cut_away = differing, differing_fraction = Math.Round(fraction, 4), altered = alter, png = Path.GetFileName(png),
        };
        if (golden is not null) DiffGolden(img, golden);
        layer.Dispose();
        Rids.Free(floor.Instance);
        Rids.Free(floor.Mesh);
        floor.Material.Dispose();
        return _failures.Count == 0 ? 0 : 1;
    }
}
