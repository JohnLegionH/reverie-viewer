// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Avatars;
using Viewer.Core.Imaging;
using Viewer.Godot.Presentation;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// Observation only (nothing here fails the run): an avatar wearing the system hair, standing waist deep in the region's water, seen from two heights: at the
    /// water line, and one metre above it looking at the head with the water behind the hair. For each view three pictures are saved and compared:
    /// without water; with the water placed as the live view places it (<see cref="EnvironmentLayer.OrderWater"/> called for the eye, which gives the water the same
    /// draw priority as the world's other blended faces, so after the avatar's blended parts); and with the water as it is made, before the first placement (priority
    /// -100, so before them). The official viewer draws the avatar pool before the water pools (lldrawpool.h 71-78, pipeline.h 918-937), so the placed water is the
    /// official order and the unplaced one the opposite. The result records how many pixels differ between the pictures; the pictures are for a person to look at.
    /// </summary>
    private async Task<int> AvatarSystemWater(AvatarBody body, PreparedSkinnedSurface[] surfaces)
    {
        var rig = MakeRig();
        var floor = Floor(rig.Scenario, new System.Numerics.Vector3(128, 128, 20), 3f);
        var layer = new AvatarLayer(rig.Scenario, body, surfaces);
        int avatar = layer.Add(new(128, 128, 20), 0f, null, 0, null);
        float waterHeight = 20f + 0.5f * body.Height;   // waist deep
        const int n = 256;
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                float alpha = 0.5f + 0.5f * MathF.Sin(MathF.Tau * (x / (float)n * 10f + y / (float)n * 10f));   // as the hair case: soft stripes from clear to solid
                int i = (y * n + x) * 4;
                px[i] = 90; px[i + 1] = 50; px[i + 2] = 20; px[i + 3] = (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
            }
        var img0 = Image.CreateFromData(n, n, true, Image.Format.Rgba8, MipChain.Build(n, n, px));
        var bake = ImageTexture.CreateFromImage(img0);
        img0.Dispose();
        layer.SetBakes(avatar, new Dictionary<string, Texture2D> { ["hair"] = bake });
        layer.Frame(0);

        var cam = rig.Camera;
        cam.Fov = 40f; cam.Near = 0.1f; cam.Far = 100f;
        float headHeight = 20f + 0.9f * body.Height;
        var views = new[] { ("waterline", waterHeight + 0.03f), ("above", waterHeight + 1.0f) };
        var sky = new EnvironmentLayer(rig.Scenario, rig.Environment, rig.Sun) { HdrEnabled = true };
        var rows = new List<object>();
        var states = new List<(string Name, bool Water, bool Placed)> { ("nowater", false, false), ("placed", true, true), ("unplaced", true, false) };
        foreach (var (viewName, camHeight) in views)
        {
            var eye = new Vector3(128f - 1.5f * 0.92f, camHeight, -128f + 1.5f * 0.38f);
            cam.Position = eye;
            cam.LookAt(new Vector3(128f, headHeight, -128f), Vector3.Up);
            var shots = new Dictionary<string, byte[]>();
            foreach (var (name, water, placed) in states)
            {
                sky.Clear();
                sky.Apply(Viewer.Core.World.RegionEnvironment.Default, SkinFrame(0f), water ? waterHeight : null, 256, 256);
                if (water && placed) sky.OrderWater(eye);
                await Frames(8);
                var img = rig.Texture.GetImage();
                img.Convert(Image.Format.Rgba8);
                img.SavePng(Path.Combine(_out, _tag + "-" + viewName + "-" + name + ".png"));
                shots[name] = img.GetData();
                img.Dispose();
            }
            int Differ(string a, string b)
            {
                byte[] x = shots[a], y = shots[b];
                int count = 0;
                for (int i = 0; i < x.Length; i += 4)
                    if (Math.Abs(x[i] - y[i]) + Math.Abs(x[i + 1] - y[i + 1]) + Math.Abs(x[i + 2] - y[i + 2]) > 12) count++;
                return count;
            }
            rows.Add(new { view = viewName, camera_height_above_water = Math.Round(camHeight - waterHeight, 2), pixels_water_changes_picture = Differ("nowater", "placed"), pixels_placed_vs_unplaced = Differ("placed", "unplaced") });
        }
        _result["mode"] = "avatar-system-water";
        _result["avatar_system_water"] = new { water_height = Math.Round(waterHeight, 2), views = rows };
        sky.Clear();
        layer.Dispose();
        bake.Dispose();
        Rids.Free(floor.Instance);
        Rids.Free(floor.Mesh);
        floor.Material.Dispose();
        return 0;
    }
}
