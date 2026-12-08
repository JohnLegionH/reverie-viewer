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
    /// <summary>
    /// The system hair (<c>hairlook</c>) or a worn system skirt (<c>skirtlook</c>) on the default body, drawn as the official viewer draws them: alpha blended
    /// (a soft edge shows the body behind it), cut at 0.2, in two or three passes, only with a bake of their own. The bake is made here: a colour with a soft
    /// alpha pattern, so no grid asset is needed (the avatar body files are local, NV_CHARACTER_DIR).
    /// Three pictures from one camera: wearing the soft bake, wearing the same colours with the alpha at 1, and wearing no bake for the slot. The checks:
    /// the part is drawn (the opaque picture differs from the bare one), and the soft picture holds pixels that lie between the bare and the opaque ones
    /// (blended, not cut out). The skirt is drawn only when worn: the bare picture has none. --tr-alter=bare: the soft bake is not given, so nothing is
    /// drawn and the check MUST fail. --tr-golden= compares the soft picture.
    /// </summary>
    private async Task<int> AvatarSystemLook(AvatarBody body, PreparedSkinnedSurface[] surfaces, bool hair, string? golden, string? alter)
    {
        string slot = hair ? "hair" : "skirt";
        var rig = MakeRig();
        var floor = Floor(rig.Scenario, new System.Numerics.Vector3(128, 128, 20), 3f);
        var layer = new AvatarLayer(rig.Scenario, body, surfaces);
        int avatar = layer.Add(new(128, 128, 20), 0f, null, 0, null);
        layer.Frame(0);
        var cam = rig.Camera;
        cam.Fov = 40f; cam.Near = 0.1f; cam.Far = 100f;
        // the hair from behind and a little to the side, head and shoulders; the skirt from the front and the side, the whole body
        float lookHeight = hair ? 20f + 0.9f * body.Height : 20f + 0.5f * body.Height;
        float distance = hair ? 1.5f : 3.2f;
        var from = hair ? new Vector3(128f - distance * 0.92f, lookHeight, -128f + distance * 0.38f) : new Vector3(128f + distance * 0.92f, lookHeight, -128f + distance * 0.38f);
        cam.Position = from;
        cam.LookAt(new Vector3(128f, lookHeight, -128f), Vector3.Up);

        var made = new List<ImageTexture>();
        ImageTexture Make(bool opaque)
        {
            const int n = 256;
            var px = new byte[n * n * 4];
            for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float u = x / (float)n, v = y / (float)n;
                    // hair: dark brown with soft diagonal stripes from clear to solid; skirt: red with soft vertical bands between 0.4 and 1
                    float alpha = hair ? 0.5f + 0.5f * MathF.Sin(MathF.Tau * (u * 10f + v * 10f)) : 0.7f + 0.3f * MathF.Sin(MathF.Tau * u * 8f);
                    var (r, g, b) = hair ? ((byte)90, (byte)50, (byte)20) : ((byte)190, (byte)30, (byte)60);
                    int i = (y * n + x) * 4;
                    px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = opaque ? (byte)255 : (byte)Math.Clamp((int)MathF.Round(alpha * 255f), 0, 255);
                }
            var mips = MipChain.Build(n, n, px);
            var img = Image.CreateFromData(n, n, true, Image.Format.Rgba8, mips);
            var tex = ImageTexture.CreateFromImage(img);
            img.Dispose();
            made.Add(tex);
            return tex;
        }
        async Task<Image> Shot(Texture2D? bake)
        {
            var bakes = new Dictionary<string, Texture2D>();
            if (bake is not null) bakes[slot] = bake;
            layer.SetBakes(avatar, bakes);
            layer.Frame(0);
            await Frames(8);
            var img = rig.Texture.GetImage();
            img.Convert(Image.Format.Rgba8);
            return img;
        }
        var soft = await Shot(alter == "bare" ? null : Make(opaque: false));
        var solid = await Shot(Make(opaque: true));
        var bare = await Shot(null);
        string png = Path.Combine(_out, _tag + ".png");
        soft.SavePng(png);
        string barePng = Path.Combine(_out, _tag + "-bare.png"), solidPng = Path.Combine(_out, _tag + "-solid.png");
        bare.SavePng(barePng);
        solid.SavePng(solidPng);

        byte[] s = soft.GetData(), o = solid.GetData(), c = bare.GetData();
        int drawn = 0, blended = 0, softDifferent = 0;
        for (int i = 0; i < c.Length; i += 4)
        {
            int dr = o[i] - c[i], dg = o[i + 1] - c[i + 1], db = o[i + 2] - c[i + 2];
            int span = Math.Abs(dr) + Math.Abs(dg) + Math.Abs(db);
            if (span <= 40) continue;
            drawn++;   // the part is drawn here (the opaque picture differs from the bare one)
            float t = ((s[i] - c[i]) * dr + (s[i + 1] - c[i + 1]) * dg + (s[i + 2] - c[i + 2]) * db) / (float)(dr * dr + dg * dg + db * db);
            if (Math.Abs(s[i] - c[i]) + Math.Abs(s[i + 1] - c[i + 1]) + Math.Abs(s[i + 2] - c[i + 2]) > 12) softDifferent++;
            if (t is > 0.15f and < 0.85f
                && Math.Abs(s[i] - (c[i] + t * dr)) < 30 && Math.Abs(s[i + 1] - (c[i + 1] + t * dg)) < 30 && Math.Abs(s[i + 2] - (c[i + 2] + t * db)) < 30)
                blended++;
        }
        int minDrawn = hair ? 600 : 3000, minBlended = hair ? 120 : 500;
        if (drawn < minDrawn) _failures.Add($"the system {slot} is not drawn: {drawn} pixels differ between the picture wearing a {slot} bake and the bare one (at least {minDrawn} expected)");
        if (blended < minBlended) _failures.Add($"the system {slot} is not alpha blended: {blended} pixels of the soft picture lie between the bare and the opaque ones (at least {minBlended} expected)");
        _result["mode"] = "avatar-system-" + slot;
        _result["avatar_system_look"] = new
        {
            slot, pixels_drawn = drawn, pixels_blended = blended, pixels_soft_differs_from_bare = softDifferent, min_drawn = minDrawn, min_blended = minBlended,
            altered = alter, png = Path.GetFileName(png), bare_png = Path.GetFileName(barePng), solid_png = Path.GetFileName(solidPng),
        };
        if (golden is not null) DiffGolden(soft, golden);
        layer.Dispose();
        foreach (var t in made) t.Dispose();
        Rids.Free(floor.Instance);
        Rids.Free(floor.Mesh);
        floor.Material.Dispose();
        return _failures.Count == 0 ? 0 : 1;
    }
}
