// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Viewer.Core.Diagnostics;
using Viewer.Core.Protocol;
using Viewer.Core.World;
using Viewer.Godot.Presentation;
using Viewer.Shell;

namespace Viewer.Godot;

public partial class TestRender
{
    /// <summary>
    /// --tr-particles=blend|texture|sim: particles drawn by the particle layer, probed against their own arithmetic.
    ///   blend:   every blend factor pair (8 x 8) as one square on a flat background; each square's centre must be the colour the pair's mapping gives
    ///            (<see cref="ParticleBlend.Drawn"/>), and for the pairs called exact the colour the official blend gives (<see cref="ParticleBlend.Reference"/>).
    ///   texture: one picture with four differently coloured quarters on a wider-than-high particle: the quarters are where the picture says and the shape is as wide as asked.
    ///   sim:     particles made by the simulator from two sources, a near one made first and a far one made second, both half transparent over each other: the nearer
    ///            must lie on top (far to near), plus a lit particle, a default-picture particle and a bigger particle at the edge; a picture compared with a golden.
    ///   fade:    faint particles, as at the rim of a fading picture: a stack of 100 squares whose picture alpha times colour alpha is under the official cut-off (0.004,
    ///            lldrawpoolalpha.cpp:63) must leave the background as it was, while the same stack just over the cut-off, and a stack drawn with a blend pair that
    ///            has no source-alpha factor (the official viewer lifts the cut-off for it, lldrawpoolalpha.cpp:776-783), must show.
    ///   world:   sources in a world (a prim and an object worn on an avatar) drawn through <see cref="ParticleHost.OnFrame"/>, the call the viewer's main loop makes each frame: the
    ///            host takes the sources from the world, finds the worn one's place from the attachment point the test gives, steps the simulation and draws.
    ///   glow:    a particle with a glow weight beside one with none, over a flat background with the glow pass on: the pixels just outside the glowing one's edge are
    ///            brighter than the background (its halo), and the same place by the other is not.
    ///   neighbour: a source in a neighbouring region's world (placed in the home region's frame by the world's origin offset) drawn through <see cref="NeighbourStack.Frame"/>, the call the
    ///            viewer's main loop makes for each neighbour each frame; where the offset would not have put it the background shows.
    ///   lit:     particles that are not fullbright in the add, premultiplied-alpha and multiply modes: a lit square drawn with alpha 1 gives the lit colour of the picture's colour
    ///            (the same lighting for every square, which all face the camera), and each mode's square must be what that colour gives under the mode's arithmetic.
    ///   prepared: the texture picture again, with the texture source set up as the viewer sets it up (the engine image made with the decode, the level handed
    ///            back with no pixels of its own).
    ///   capped:  as prepared, with a texture size cap under the picture's size: the picture uploaded is no larger than the cap.
    ///   failed:  a level that comes back with neither pixels nor an engine image: the particle is drawn as the flat grey the official viewer binds for a texture
    ///            it cannot have (llrender.cpp:254-259, llviewertexture.cpp:383-409), and the failure is logged once however many frames are drawn.
    /// --tr-alter=noparticles draws nothing: the negative control, which must fail the same probes.
    /// </summary>
    private async Task<int> ParticlesRun(string kind, string? golden, string? alter)
    {
        var rig = MakeRig();
        var env = Stage.EnvironmentOf(rig.Environment);
        env.BackgroundColor = new Color(0.35f, 0.50f, 0.25f);
        rig.Sun.LightEnergy = 1.0f;
        rig.Camera.Fov = 60f;
        rig.Camera.Near = 0.1f;
        rig.Camera.Far = 200f;
        // the eye at the origin of the region's axes, looking north (the engine's -z)
        rig.Camera.LookAtFromPosition(Vector3.Zero, new Vector3(0, 0, -10), Vector3.Up);
        var white = Guid.Parse("11111111-2222-4333-8444-555555555555");
        var quarters = Guid.Parse("66666666-7777-4888-8999-aaaaaaaaaaaa");
        var faint = Guid.Parse("bbbbbbbb-cccc-4ddd-8eee-ffffffffffff");
        var textures = TextureSourceFromBytes(new Dictionary<Guid, byte[]>
        {
            [white] = LmvTexture.EncodeLossless(8, 8, SolidPixels(8, 8, 255, 255, 255, 255)),
            [quarters] = LmvTexture.EncodeLossless(16, 16, QuarterPixels(16)),
            [faint] = LmvTexture.EncodeUpload(8, 8, SolidPixels(8, 8, 255, 255, 255, FaintAlpha), true)   /* with the alpha plane; at this size stored losslessly */,
        });
        var logged = new ParticleLogSink();
        textures.Log = new CoreLog(logged, "test-render");
        int engineImages = 0;
        if (kind is "prepared" or "capped")
            textures.Prepare = d =>   // as PrimLayer does
            {
                if (d.Mips is null) return null;
                var made = PreparedUpload.Make(d);
                System.Threading.Interlocked.Increment(ref engineImages);
                return made;
            };
        if (kind == "failed") textures.Prepare = _ => new object();
        var layer = new ParticleLayer(rig.Scenario, textures) { DrawNothing = alter == "noparticles" };
        if (kind == "capped") layer.MaxTextureSize = 8;
        ParticleHost? host = null;
        NeighbourStack? stack = null;
        int hostFrames = 0;
        var frame = new ParticleDrawFrame();
        List<Probe> probes = new();
        object? extra = null;

        switch (kind)
        {
            case "blend": extra = BuildBlendScene(frame, white, rig.Camera, probes); break;
            case "texture": extra = BuildTextureScene(frame, quarters, rig.Camera, probes); break;
            case "prepared" or "capped": extra = BuildTextureScene(frame, quarters, rig.Camera, probes); break;
            case "failed": extra = BuildFailedScene(frame, white, rig.Camera, probes); break;
            case "sim": extra = BuildSimScene(frame, white, rig.Camera, probes); break;
            case "fade": extra = BuildFadeScene(frame, faint, rig.Camera, probes); break;
            case "lit": extra = BuildLitScene(frame, white, rig.Camera, probes); break;
            case "glow":
                extra = BuildGlowScene(frame, white, rig.Camera, probes);
                rig.Root.AddChild(new GlowPass(null, rig.World, rig.Environment) { Particles = layer });
                break;
            case "neighbour":
                stack = BuildNeighbourScene(rig, probes, out extra);
                host = stack.Particles;
                host.Layer.DrawNothing = alter == "noparticles";
                layer.Dispose();
                layer = host.Layer;
                break;
            case "world":
                host = BuildWorldScene(rig.Scenario, rig.Camera, probes, out extra);
                host.Layer.DrawNothing = alter == "noparticles";
                layer.Dispose();
                layer = host.Layer;
                break;
            default: throw new ArgumentException("--tr-particles must be blend, texture, sim, fade, glow, lit, world, neighbour, prepared, capped or failed");
        }

        // the textures arrive off the main thread: present until no batch waits, with a cap
        int waited = 0;
        if (host is not null)
        {
            // the viewer's frame hook, as the main loop calls it, a fixed 60 times a second
            for (; hostFrames < 12; hostFrames++)
            {
                if (stack is not null)
                    stack.Frame(rig.Camera, PrimLayer.ViewOf(rig.Camera, Width, Height), true, 1.0 / 60.0, new Vector2(Width, Height));   // what the main loop does for each neighbour
                else
                    host.OnFrame(1.0 / 60.0, rig.Camera, new Vector2(Width, Height), 0);
                await Frames(1);
            }
            await Frames(3);
        }
        else
        {
            for (; waited < 400; waited++)
            {
                layer.Present(frame);
                await Frames(1);
                if (layer.BatchesWaiting == 0 && waited > 2) break;
            }
            await Frames(3);
            layer.Present(frame);
            await Frames(4);
        }
        var img = rig.Texture.GetImage();
        img.Convert(Image.Format.Rgba8);
        Directory.CreateDirectory(_out);
        img.SavePng(Path.Combine(_out, _tag + ".png"));

        var rows = new List<object>();
        int failed = 0;
        foreach (var p in probes)
        {
            var got = img.GetPixel(p.X, p.Y);
            var want = p.Want(img);
            double err = Math.Max(Math.Abs(got.R - want.R), Math.Max(Math.Abs(got.G - want.G), Math.Abs(got.B - want.B)));
            bool ok = p.Differs ? err >= p.Tolerance : err <= p.Tolerance;
            if (!ok) failed++;
            rows.Add(new { p.Name, pixel = new[] { p.X, p.Y }, got = new[] { Math.Round(got.R, 4), Math.Round(got.G, 4), Math.Round(got.B, 4) }, want = new[] { Math.Round(want.R, 4), Math.Round(want.G, 4), Math.Round(want.B, 4) }, error = Math.Round(err, 4), ok });
        }
        _result["particles"] = new
        {
            kind, probes = probes.Count, failed, batches_drawn = layer.BatchesDrawn, quads_drawn = layer.QuadsDrawn, batches_waiting = layer.BatchesWaiting,
            frames_waited = waited, rows = failed > 0 || kind != "blend" ? rows : rows.Take(0).ToList(), extra,
            draw_nothing = alter == "noparticles", host_frames = hostFrames,
        };
        if (failed > 0)
            _failures.Add($"particles {kind}: {failed} of {probes.Count} probes off (first: {probes.Zip(rows, (p, r) => (p, r)).First(t => !(bool)t.r.GetType().GetProperty("ok")!.GetValue(t.r)!).p.Name})");
        int failureLines = logged.Entries.Count(e => e.Event == "particles.texture.failed");
        if (kind is "prepared" or "capped" && alter is null)
        {
            if (engineImages == 0)
                _failures.Add($"particles {kind}: no level was prepared, so the path under test did not run");
            if (kind == "capped" && !layer.EngineObjects().Any(o => o.Object is ImageTexture t && t.GetWidth() == 8 && t.GetHeight() == 8))
                _failures.Add("particles capped: no texture was uploaded at the cap of 8");
        }
        if (kind is "prepared" or "capped" or "failed" && failureLines != (kind == "failed" ? 1 : 0))
            _failures.Add($"particles {kind}: {failureLines} failure lines logged");
        if (waited >= 400)
            _failures.Add("particles: a batch still waits for its texture after 400 frames");
        if (golden is not null)
        {
            if (!Path.IsPathFullyQualified(golden) || !File.Exists(golden))
                _failures.Add("golden not found: " + Path.GetFileName(golden));
            else
            {
                var g = Image.LoadFromFile(golden);
                g.Convert(Image.Format.Rgba8);
                var diff = g.GetWidth() != Width || g.GetHeight() != Height
                    ? new DiffResult(false, g.GetWidth(), g.GetHeight(), 0, 0, 0, 0, "golden size differs")
                    : ImageDiff.Compare(img.GetData(), g.GetData(), Width, Height, 4, DiffTolerance.Terrain);
                _result["diff"] = new Dictionary<string, object?>
                {
                    ["golden"] = Path.GetFileName(golden), ["pass"] = diff.Pass, ["differing"] = diff.Differing,
                    ["differing_fraction"] = diff.DifferingFraction, ["mean_abs_error"] = Math.Round(diff.MeanAbsError, 4),
                    ["max_channel_error"] = diff.MaxChannelError, ["tolerance"] = DiffTolerance.Terrain, ["summary"] = diff.ToString(),
                };
                if (!diff.Pass)
                    _failures.Add("diff " + diff);
            }
        }
        if (stack is not null) stack.Dispose(); else if (host is not null) host.Dispose(); else layer.Dispose();
        textures.Dispose();
        RemoveChild(rig.Viewport);
        rig.Viewport.Free();
        return _failures.Count == 0 ? 0 : 1;
    }

    /// <summary>A pixel's wanted colour within a tolerance, or (Differs) any colour at least <see cref="Tolerance"/> away from the wanted one.</summary>
    private sealed record Probe(string Name, int X, int Y, Func<Image, Color> Want, double Tolerance, bool Differs = false);

    private static double SrgbToLinear(double c) => c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
    private static double LinearToSrgb(double c) { c = Math.Clamp(c, 0, 1); return c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055; }
    private static System.Numerics.Vector3 Lin(Color c) => new((float)SrgbToLinear(c.R), (float)SrgbToLinear(c.G), (float)SrgbToLinear(c.B));
    private static Color Enc(System.Numerics.Vector3 v) => new((float)LinearToSrgb(v.X), (float)LinearToSrgb(v.Y), (float)LinearToSrgb(v.Z));

    private static byte[] SolidPixels(int w, int h, byte r, byte g, byte b, byte a)
    {
        var px = new byte[w * h * 4];
        for (int i = 0; i < w * h; i++) { px[i * 4] = r; px[i * 4 + 1] = g; px[i * 4 + 2] = b; px[i * 4 + 3] = a; }
        return px;
    }

    /// <summary>Top left red, top right green, bottom left blue, bottom right yellow, all opaque.</summary>
    private static byte[] QuarterPixels(int n)
    {
        var px = new byte[n * n * 4];
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                bool top = y < n / 2, left = x < n / 2;
                (byte r, byte g, byte b) = top ? (left ? ((byte)255, (byte)0, (byte)0) : ((byte)0, (byte)255, (byte)0)) : (left ? ((byte)0, (byte)0, (byte)255) : ((byte)255, (byte)255, (byte)0));
                int k = (y * n + x) * 4;
                px[k] = r; px[k + 1] = g; px[k + 2] = b; px[k + 3] = 255;
            }
        return px;
    }

    /// <summary>The pixel of a place in the region's axes (x east, y north, z up) for the test camera.</summary>
    private static (int X, int Y) PixelOf(Camera3D cam, System.Numerics.Vector3 sl)
    {
        var p = cam.UnprojectPosition(new Vector3(sl.X, sl.Z, -sl.Y));
        return ((int)Math.Round(p.X), (int)Math.Round(p.Y));
    }

    private static ParticleBatch Single(ParticleDrawFrame frame, ParticleBatchKey key)
    {
        var b = new ParticleBatch(key);
        frame.Batches.Add(b);
        return b;
    }

    private static ParticleQuad QuadFacing(System.Numerics.Vector3 at, System.Numerics.Vector2 size, System.Numerics.Vector4 colour, float glow = 0f)
    {
        var (right, up) = ParticleDraw.Orientation(at, 0, System.Numerics.Vector3.Zero, size);
        return new ParticleQuad(at, right, up, colour, glow, at.LengthSquared());
    }

    // ---- blend: 64 squares ----------------------------------------------------------------------------------------------------------

    private object BuildBlendScene(ParticleDrawFrame frame, Guid texture, Camera3D cam, List<Probe> probes)
    {
        var colour = new System.Numerics.Vector4(0.55f, 0.30f, 0.15f, 0.6f);
        var factors = ParticleBlend.ValidFactors;
        // the background pixel the colours are worked from: the corner, which no square covers
        Color Background(Image i) => i.GetPixel(2, 2);
        int exact = 0, nearest = 0;
        for (int r = 0; r < 8; r++)
            for (int c = 0; c < 8; c++)
            {
                byte sf = factors[r], df = factors[c];
                var map = ParticleBlend.Map(sf, df);
                var key = new ParticleBatchKey(texture, sf, df, true, false);
                var at = new System.Numerics.Vector3((c - 3.5f) * 2.2f, 12f, (3.5f - r) * 1.25f);
                Single(frame, key).Add(QuadFacing(at, new System.Numerics.Vector2(1.4f, 0.9f), colour));
                var (px, py) = PixelOf(cam, at);
                var s = Lin(new Color(colour.X, colour.Y, colour.Z));
                float a = colour.W;
                probes.Add(new Probe($"drawn({sf},{df})", px, py, img => Enc(ParticleBlend.Drawn(map, s, a, Lin(Background(img)))), 0.012));
                if (map.Exact)
                {
                    exact++;
                    probes.Add(new Probe($"official({sf},{df})", px, py, img => Enc(ParticleBlend.Reference(sf, df, s, a, Lin(Background(img)))), 0.012));
                }
                else nearest++;
            }
        return new { exact_pairs = exact, nearest_pairs = nearest };
    }

    // ---- texture: quarters and shape ---------------------------------------------------------------------------------------------------

    private object BuildTextureScene(ParticleDrawFrame frame, Guid texture, Camera3D cam, List<Probe> probes)
    {
        var key = new ParticleBatchKey(texture, ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha, true, false);
        var at = new System.Numerics.Vector3(0, 10, 0);
        Single(frame, key).Add(QuadFacing(at, new System.Numerics.Vector2(6f, 3f), System.Numerics.Vector4.One));
        // the quarters: a point a quarter of the width and height from the centre, in each direction
        foreach (var (name, dx, dz, col) in new[] { ("top left", -1.5f, 0.75f, new Color(1, 0, 0)), ("top right", 1.5f, 0.75f, new Color(0, 1, 0)), ("bottom left", -1.5f, -0.75f, new Color(0, 0, 1)), ("bottom right", 1.5f, -0.75f, new Color(1, 1, 0)) })
        {
            var (px, py) = PixelOf(cam, at + new System.Numerics.Vector3(dx, 0, dz));
            probes.Add(new Probe("quarter " + name, px, py, _ => col, 0.02));
        }
        // outside the square the background shows: a point just beyond each side
        foreach (var (name, dx, dz) in new[] { ("left", -3.4f, 0f), ("right", 3.4f, 0f), ("above", 0f, 1.75f), ("below", 0f, -1.75f) })
        {
            var (px, py) = PixelOf(cam, at + new System.Numerics.Vector3(dx, 0, dz));
            probes.Add(new Probe("outside " + name, px, py, i => i.GetPixel(2, 2), 0.01));
        }
        return new { square = "6 m wide, 3 m high, 10 m away" };
    }

    private object BuildFailedScene(ParticleDrawFrame frame, Guid texture, Camera3D cam, List<Probe> probes)
    {
        var key = new ParticleBatchKey(texture, ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha, true, false);
        var at = new System.Numerics.Vector3(0, 10, 0);
        Single(frame, key).Add(QuadFacing(at, new System.Numerics.Vector2(4f, 4f), System.Numerics.Vector4.One));
        var grey = new Color(127f / 255f, 127f / 255f, 127f / 255f);
        foreach (var (name, dx, dz) in new[] { ("centre", 0f, 0f), ("near a corner", 1.7f, 1.7f) })
        {
            var (px, py) = PixelOf(cam, at + new System.Numerics.Vector3(dx, 0, dz));
            probes.Add(new Probe("grey " + name, px, py, _ => grey, 0.02));
        }
        return new { square = "4 m, 10 m away, its texture has no pixels" };
    }

    private sealed class ParticleLogSink : ILogSink
    {
        public List<LogEntry> Entries { get; } = new();
        public void Write(LogEntry entry) { lock (Entries) Entries.Add(entry); }
    }

    // ---- fade: the alpha cut-off -------------------------------------------------------------------------------------------------------

    /// <summary>The faint picture's alpha, 2 of 255: the rim of the official default particle picture is 2 to 7.</summary>
    private const byte FaintAlpha = 2;
    private const int FadeStack = 100;
    /// <summary>Blend factor 0, ONE (llpartdata.h).</summary>
    private const byte FactorOne = 0;
    /// <summary>The official minimum alpha (lldrawpoolalpha.cpp:63): a fragment whose picture alpha times colour alpha is under it is not drawn.</summary>
    private const float OfficialMinimumAlpha = 0.004f;

    private object BuildFadeScene(ParticleDrawFrame frame, Guid faint, Camera3D cam, List<Probe> probes)
    {
        float texAlpha = FaintAlpha / 255f;
        // under the cut-off: 2/255 times 0.4 is 0.0031; over it: 2/255 times 1 is 0.0078
        float under = texAlpha * 0.4f, over = texAlpha;
        System.Diagnostics.Debug.Assert(under < OfficialMinimumAlpha && over > OfficialMinimumAlpha);
        var mixKey = new ParticleBatchKey(faint, ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha, true, false);
        var addKey = new ParticleBatchKey(faint, FactorOne, FactorOne, true, false);
        var size = new System.Numerics.Vector2(2f, 2f);
        var mix = Single(frame, mixKey);
        var add = Single(frame, addKey);
        System.Numerics.Vector3 Place(float x) => new(x, 12f, 0f);
        for (int i = 0; i < FadeStack; i++)
        {
            mix.Add(QuadFacing(Place(-3f), size, new System.Numerics.Vector4(1, 1, 1, 0.4f)));
            mix.Add(QuadFacing(Place(0f), size, new System.Numerics.Vector4(1, 1, 1, 1f)));
            add.Add(QuadFacing(Place(3f), size, new System.Numerics.Vector4(1, 1, 1, 0.4f)));
        }
        Color Background(Image i) => i.GetPixel(2, 2);
        var white = new System.Numerics.Vector3(1, 1, 1);
        var (ux, uy) = PixelOf(cam, Place(-3f));
        probes.Add(new Probe("under the cut-off leaves the background", ux, uy, Background, 0.006));
        var (ox, oy) = PixelOf(cam, Place(0f));
        float shown = 1f - MathF.Pow(1f - over, FadeStack);
        probes.Add(new Probe("over the cut-off is drawn", ox, oy, i => Enc(white * shown + Lin(Background(i)) * (1f - shown)), 0.02));
        var (ax, ay) = PixelOf(cam, Place(3f));
        probes.Add(new Probe("add pair has no cut-off", ax, ay, i => Enc(ParticleBlend.Reference(FactorOne, FactorOne, white, under, Lin(Background(i)))), 0.02));
        return new { stack = FadeStack, under_cutoff = under, over_cutoff = over, shown_over = shown };
    }

    // ---- lit: not fullbright, in the modes that are not a plain mix -------------------------------------------------------------------------

    private object BuildLitScene(ParticleDrawFrame frame, Guid texture, Camera3D cam, List<Probe> probes)
    {
        var colour = new System.Numerics.Vector4(0.55f, 0.30f, 0.15f, 0.6f);
        var size = new System.Numerics.Vector2(2f, 2f);
        System.Numerics.Vector3 Place(int slot) => new((slot - 2) * 3f, 12f, 0f);
        Color Background(Image i) => i.GetPixel(2, 2);
        // slot 0: the reference, the mix pair with alpha 1, so its centre is the lit colour of the picture's colour
        var mixKey = new ParticleBatchKey(texture, ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha, false, false);
        Single(frame, mixKey).Add(QuadFacing(Place(0), size, new System.Numerics.Vector4(colour.X, colour.Y, colour.Z, 1f)));
        var (refX, refY) = PixelOf(cam, Place(0));
        var pairs = new (string Name, byte Source, byte Dest)[]
        {
            ("add (source alpha, one)", ParticleFlags.BlendSourceAlpha, FactorOne),
            ("premultiplied (one, one minus source alpha)", FactorOne, ParticleFlags.BlendOneMinusSourceAlpha),
            ("multiply (destination colour, zero)", 2, 1),
            ("add (one, one)", FactorOne, FactorOne),
        };
        int slot = 1;
        foreach (var (name, sf, df) in pairs)
        {
            var map = ParticleBlend.Map(sf, df);
            Single(frame, new ParticleBatchKey(texture, sf, df, false, false)).Add(QuadFacing(Place(slot), size, colour));
            var (px, py) = PixelOf(cam, Place(slot));
            float a = colour.W;
            probes.Add(new Probe($"lit, {name}", px, py, img => Enc(ParticleBlend.Drawn(map, Lin(img.GetPixel(refX, refY)), a, Lin(Background(img)))), 0.02));
            slot++;
        }
        // the reference is a lit colour, not the background and not the unlit colour
        probes.Add(new Probe("the lit reference is not the background", refX, refY, Background, 0.05, true));
        return new { modes = pairs.Length };
    }

    // ---- glow: a particle's glow weight -----------------------------------------------------------------------------------------------

    private object BuildGlowScene(ParticleDrawFrame frame, Guid texture, Camera3D cam, List<Probe> probes)
    {
        // one pair, emissive white squares: the left one glows (weight 1), the right one has the same square and no glow
        var glowing = new ParticleBatchKey(texture, ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha, true, true);
        var plain = new ParticleBatchKey(texture, ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha, true, false);
        var size = new System.Numerics.Vector2(2f, 2f);
        var leftAt = new System.Numerics.Vector3(-3f, 12f, 0f);
        var rightAt = new System.Numerics.Vector3(3f, 12f, 0f);
        Single(frame, glowing).Add(QuadFacing(leftAt, size, System.Numerics.Vector4.One, glow: 1f));
        Single(frame, plain).Add(QuadFacing(rightAt, size, System.Numerics.Vector4.One));
        Color Background(Image i) => i.GetPixel(2, 2);
        // a point 0.35 m outside the square's side (the halo spreads a little further than that)
        var (lx, ly) = PixelOf(cam, leftAt + new System.Numerics.Vector3(-1.35f, 0f, 0f));
        probes.Add(new Probe("the glow's halo lies outside the glowing particle", lx, ly, Background, 0.015, true));
        var (rx, ry) = PixelOf(cam, rightAt + new System.Numerics.Vector3(1.35f, 0f, 0f));
        probes.Add(new Probe("no halo outside the particle that does not glow", rx, ry, Background, 0.006));
        var (cx, cy) = PixelOf(cam, leftAt);
        probes.Add(new Probe("the glowing particle itself shows", cx, cy, Background, 0.15, true));
        return new { glow_weight = 1f };
    }

    // ---- neighbour: a source in another region's world ----------------------------------------------------------------------------

    private NeighbourStack BuildNeighbourScene(Rig rig, List<Probe> probes, out object extra)
    {
        var east = new WorldState(new Viewer.Core.Diagnostics.CoreLog(new DiscardSink(), "test-render"));
        // the neighbour lies 20 m east of the home region's frame (a stand-in for 256 m, so the test's camera sees it); its objects are stated in its own axes and the world adds the offset
        var offset = new System.Numerics.Vector3(20f, 0f, 0f);
        east.SetOriginOffset(offset);
        var eastSim = new Viewer.Core.Session.SimRef(256256UL << 32 | 256000UL, "East");
        var eastInfo = new Viewer.Core.Session.RegionInfo("East", 1001, 1000, 256, 256, true);
        east.BeginRegion(eastSim, eastInfo);
        var local = new System.Numerics.Vector3(-10f, 12f, 0f);
        east.ApplyObject(eastSim, new PrimData(1, Guid.NewGuid(), 0, 0, local, System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One));
        var colour = new System.Numerics.Vector4(1f, 0.8f, 0.3f, 1f);
        var part = new ParticleData(ParticleFlags.Emissive, 100f, colour, colour, new System.Numerics.Vector2(2f), new System.Numerics.Vector2(2f), 0f, 0f,
            ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha);
        east.ApplyParticleSource(eastSim, 1, Guid.NewGuid(), Guid.NewGuid(), new ParticleSystemData(1, 0, ParticleFlags.PatternDrop, 0f, 0f, 0f, 0f, 1000f, 0f, 0f, 0f, 1,
            System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, Guid.Empty, Guid.Empty, part));
        var info = new Viewer.Core.Session.RegionWorld(eastSim, eastInfo, east, false, offset, east.OriginOffset);
        var stack = new NeighbourStack(rig.Scenario, rig.Root, info, Guid.Empty, null, null, null, null, null, null, 1f, (1000, 1000));
        stack.Particles.Simulator.BurstRate = 1f;
        Color Background(Image i) => i.GetPixel(2, 2);
        var (px, py) = PixelOf(rig.Camera, local + offset);
        probes.Add(new Probe("a neighbour's source is drawn where its world's offset puts it", px, py, Background, 0.15, true));
        var (mx, my) = PixelOf(rig.Camera, local);
        probes.Add(new Probe("not where the source's own axes would put it", mx, my, Background, 0.01));
        extra = new { offset = new[] { offset.X, offset.Y, offset.Z } };
        return stack;
    }

    // ---- world: sources in a world, drawn through the host's frame hook ---------------------------------------------------------------

    private ParticleHost BuildWorldScene(Rid scenario, Camera3D cam, List<Probe> probes, out object extra)
    {
        var world = new WorldState(new Viewer.Core.Diagnostics.CoreLog(new DiscardSink(), "test-render"));
        world.BeginRegion(FixtureSim, new Viewer.Core.Session.RegionInfo("particles", 1000, 1000, 256, 256, true));
        world.ApplyAvatar(FixtureSim, new(40, Guid.NewGuid(), "Wearer", new System.Numerics.Vector3(5, 6, 7), System.Numerics.Quaternion.Identity, new System.Numerics.Vector3(0.45f, 0.6f, 1.9f)));
        void Source(uint local, uint parent, int point, System.Numerics.Vector3 at, System.Numerics.Vector4 colour)
        {
            world.ApplyObject(FixtureSim, new PrimData(local, Guid.NewGuid(), parent, point, at, System.Numerics.Quaternion.Identity, System.Numerics.Vector3.One), eventIsAttachment: point != 0);
            var part = new ParticleData(ParticleFlags.Emissive, 100f, colour, colour, new System.Numerics.Vector2(2f), new System.Numerics.Vector2(2f), 0f, 0f,
                ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha);
            var sys = new ParticleSystemData(1, 0, ParticleFlags.PatternDrop, 0f, 0f, 0f, 0f, 1000f, 0f, 0f, 0f, 1,
                System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, Guid.Empty, Guid.Empty, part);
            world.ApplyParticleSource(FixtureSim, local, Guid.NewGuid(), Guid.NewGuid(), sys);
        }
        var primAt = new System.Numerics.Vector3(-3f, 12f, 0f);
        Source(1, 0, 0, primAt, new System.Numerics.Vector4(1f, 0.8f, 0.3f, 1f));
        // worn on point 5 half a metre along the point's x; the test says the point is at (3, 12, 0) in the region
        Source(2, 40, 5, new System.Numerics.Vector3(0.5f, 0f, 0f), new System.Numerics.Vector4(0.3f, 0.6f, 1f, 1f));
        var pointAt = new System.Numerics.Vector3(3f, 12f, 0f);
        var wornAt = pointAt + new System.Numerics.Vector3(0.5f, 0f, 0f);
        var host = new ParticleHost(world, scenario, textures: null, random: new ZeroRandom(), attachmentPoints: (uint wearer, int point, out System.Numerics.Matrix4x4 frame) =>
        {
            frame = System.Numerics.Matrix4x4.CreateTranslation(pointAt);
            return wearer == 40 && point == 5;
        });
        host.Simulator.BurstRate = 1f;   // every particle a burst makes is kept, whatever the random source says
        Color Background(Image i) => i.GetPixel(2, 2);
        var (px, py) = PixelOf(cam, primAt);
        probes.Add(new Probe("a prim's source is drawn", px, py, Background, 0.15, true));
        var (wx, wy) = PixelOf(cam, wornAt);
        probes.Add(new Probe("a worn object's source is drawn at its attachment point", wx, wy, Background, 0.15, true));
        var (ex, ey) = PixelOf(cam, new System.Numerics.Vector3(0f, 12f, 0f));
        probes.Add(new Probe("between them the background shows", ex, ey, Background, 0.01));
        extra = new { sources = world.ParticleSources().Count };
        return host;
    }

    // ---- sim: particles made by the simulator ---------------------------------------------------------------------------------------

    private sealed class ZeroRandom : IParticleRandom { public float NextUnit() => 0f; }

    private sealed class OneRegionScene : IParticleScene
    {
        public readonly Dictionary<uint, ParticleSourceFrame> Frames = new();
        public bool TryGetSourceFrame(uint localId, out ParticleSourceFrame frame) => Frames.TryGetValue(localId, out frame);
        public bool TryGetObjectPosition(Guid id, out System.Numerics.Vector3 position) { position = default; return false; }
    }

    private object BuildSimScene(ParticleDrawFrame frame, Guid texture, Camera3D cam, List<Probe> probes)
    {
        var sim = new ParticleSimulator(new ZeroRandom()) { BurstRate = 1f };
        var scene = new OneRegionScene();
        uint local = 1;
        void Source(System.Numerics.Vector3 at, float size, System.Numerics.Vector4 colour, uint flags, Guid image)
        {
            var part = new ParticleData(flags, 100f, colour, colour, new System.Numerics.Vector2(size), new System.Numerics.Vector2(size), 0f, 0f,
                ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha);
            var sys = new ParticleSystemData(1, 0, ParticleFlags.PatternDrop, 0f, 0f, 0f, 0f, 1000f, 0f, 0f, 0f, 1,
                System.Numerics.Vector3.Zero, System.Numerics.Vector3.Zero, image, Guid.Empty, part);
            scene.Frames[local] = new ParticleSourceFrame(at, System.Numerics.Quaternion.Identity, false);
            sim.SetSource(new ParticleSource(local, Guid.NewGuid(), Guid.NewGuid(), sys));
            local++;
        }
        // the near one is made first: the order the particles are drawn in must come from their distance, not from when they were made
        var greenAt = new System.Numerics.Vector3(0.6f, 6f, 0f);
        var redAt = new System.Numerics.Vector3(0f, 10f, 0f);
        Source(greenAt, 2f, new System.Numerics.Vector4(0f, 1f, 0f, 0.5f), ParticleFlags.Emissive, texture);
        Source(redAt, 3f, new System.Numerics.Vector4(1f, 0f, 0f, 0.5f), ParticleFlags.Emissive, texture);
        // a lit one, white, with the sun on it; one on the default picture; a big one near the edge of the view
        Source(new System.Numerics.Vector3(-4f, 9f, 2f), 2f, new System.Numerics.Vector4(1f, 1f, 1f, 1f), 0, texture);
        Source(new System.Numerics.Vector3(4f, 9f, -2f), 3f, new System.Numerics.Vector4(1f, 0.8f, 0.3f, 1f), ParticleFlags.Emissive, Guid.Empty);
        Source(new System.Numerics.Vector3(-9f, 12f, 1f), 4f, new System.Numerics.Vector4(0.3f, 0.5f, 1f, 0.8f), ParticleFlags.Emissive, texture);
        var camera = new ParticleCamera(System.Numerics.Vector3.Zero, 600f);
        for (int i = 0; i < 3; i++) sim.Update(1f / 60f, camera, scene);   // the same three frames every run
        var built = ParticleDraw.Build(sim, System.Numerics.Vector3.Zero);
        foreach (var b in built.Batches) frame.Batches.Add(b);

        // far red then near green over the background: red first, then green on it (each half transparent)
        System.Numerics.Vector3 Over(System.Numerics.Vector3 under, System.Numerics.Vector3 s, float a) => s * a + under * (1f - a);
        var overlap = PixelOf(cam, greenAt);
        probes.Add(new Probe("near over far", overlap.X, overlap.Y, i =>
        {
            var d = Lin(i.GetPixel(2, 2));
            var far = Over(d, new System.Numerics.Vector3(1, 0, 0), 0.5f);
            return Enc(Over(far, new System.Numerics.Vector3(0, 1, 0), 0.5f));
        }, 0.012));
        var onlyRed = PixelOf(cam, redAt + new System.Numerics.Vector3(-1.2f, 0, 0));
        probes.Add(new Probe("far alone", onlyRed.X, onlyRed.Y, i => Enc(Over(Lin(i.GetPixel(2, 2)), new System.Numerics.Vector3(1, 0, 0), 0.5f)), 0.012));
        // a point of the near particle beyond the far one's right edge at its own distance: green over background only
        var edge = PixelOf(cam, new System.Numerics.Vector3(1.25f, 6f, 0f));
        probes.Add(new Probe("near alone", edge.X, edge.Y, i => Enc(Over(Lin(i.GetPixel(2, 2)), new System.Numerics.Vector3(0, 1, 0), 0.5f)), 0.012));
        // the lit particle shows (not the background); the default-picture particle's middle shows its colour over the background
        var lit = PixelOf(cam, new System.Numerics.Vector3(-4f, 9f, 2f));
        probes.Add(new Probe("lit particle is not the background", lit.X, lit.Y, i => i.GetPixel(2, 2), 0.15, true));
        var soft = PixelOf(cam, new System.Numerics.Vector3(4f, 9f, -2f));
        probes.Add(new Probe("default picture middle is not the background", soft.X, soft.Y, i => i.GetPixel(2, 2), 0.15, true));
        return new { particles = sim.ParticleCount, batches = built.Batches.Count, drawn = built.Drawn };
    }

}
