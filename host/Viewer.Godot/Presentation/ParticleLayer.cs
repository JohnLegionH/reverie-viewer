// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Collections.Generic;
using Godot;
using Viewer.Core.Diagnostics;
using Viewer.Core.World;
using Viewer.Shell;

namespace Viewer.Godot.Presentation;

/// <summary>
/// Draws the frame's particles (<see cref="ParticleDraw"/>): one engine multi-mesh per batch (texture, blend pair, fullbright, glow), each particle one square
/// instance already turned to face the camera, with its colour as the instance colour and its glow in the instance's custom data. The squares of a batch are
/// uploaded far to near each frame, because the engine sorts transparent things as whole objects only. The blend pair is drawn by <see cref="ParticleBlend"/>'s
/// mapping: the engine's blend mode, and what the shader writes for it.
/// <para>
/// Textures come through the viewer's texture source, one engine texture per asset, kept while a batch uses it and a while after. The empty id is the default
/// particle picture (<see cref="ParticleDefaultTexture"/>). A texture still being fetched draws nothing for its batch. A texture that cannot be had, or cannot be
/// uploaded, is given up (<see cref="ParticleTextureAttempts"/>), logged once and drawn as the official viewer's flat grey.
/// </para>
/// </summary>
public sealed class ParticleLayer : IDisposable
{
    /// <summary>Floats per instance in the engine's buffer: a 3 x 4 transform, a colour and four custom values.</summary>
    private const int Stride = 12 + 4 + 4;
    /// <summary>Frames a batch or a texture goes unused before it is let go.</summary>
    private const int KeepFrames = 300;
    /// <summary>The official minimum alpha, about 1/255 (<c>MINIMUM_ALPHA</c>, lldrawpoolalpha.cpp:63): under it a fragment is dropped.</summary>
    internal const float MinimumAlpha = 0.004f;
    /// <summary>How far, in metres, the glow of a batch is taken to reach beyond its squares when asking whether it is in view.</summary>
    private const float GlowReach = 2f;

    private readonly Rid _scenario;
    private readonly TextureSource? _textures;
    private Rid _quad;   // the engine mesh of one square, handed over as every surface is (PrimLayer.HandOver)
    private readonly Dictionary<ParticleBatchKey, Batch> _batches = new();
    private readonly Dictionary<string, Shader> _shaders = new();
    private readonly Dictionary<Guid, TextureEntry> _entries = new();
    private ImageTexture? _default;
    private ImageTexture? _grey;
    private readonly ParticleTextureAttempts _attempts = new();
    private long _frame;

    private sealed class Batch
    {
        public Rid MultiMesh, Instance;
        public int Capacity;
        public float[] Buffer = Array.Empty<float>();
        public ShaderMaterial Material = null!;
        public string ShaderKey = "";
        public long LastUsed;
        public int Count;
    }

    private sealed class TextureEntry
    {
        public ImageTexture? Texture;
        public long LastUsed;
    }

    public ParticleLayer(Rid scenario, TextureSource? textures)
    {
        _scenario = scenario;
        _textures = textures;
        _attempts.Failed = (id, why) => _textures?.Log?.Warn("particles.texture.failed", CoreLog.F("asset", id), CoreLog.F("reason", why));
    }

    /// <summary>Test only (--tr-alter=noparticles): the layer draws nothing, the negative control of the render cases.</summary>
    public bool DrawNothing { get; set; }

    /// <summary>The largest side, in pixels, a particle picture is uploaded at (the user's texture resolution cap); a larger picture is scaled down first. 0: no cap.</summary>
    public int MaxTextureSize { get; set; } = 1024;

    /// <summary>New pictures uploaded in one frame at most; a picture over the limit waits for the next frame (its batch draws nothing until then).</summary>
    public int UploadsPerFrame { get; set; } = 2;
    private int _uploadsThisFrame;

    /// <summary>Batches that drew this frame, and the squares in them.</summary>
    public int BatchesDrawn { get; private set; }
    public int QuadsDrawn { get; private set; }
    /// <summary>Batches with squares that waited for their texture this frame.</summary>
    public int BatchesWaiting { get; private set; }
    /// <summary>Engine multi-meshes held (drawn or kept for reuse).</summary>
    public int BatchesHeld => _batches.Count;
    public int TexturesHeld => _entries.Count;
    /// <summary>Squares drawn this frame that glow (a glow weight above 0), and a sphere round each batch that holds one (the glow pass builds itself while one is in view).</summary>
    public int GlowQuads { get; private set; }
    public IReadOnlyList<(Vector3 Centre, float Radius)> GlowSpheres => _glowSpheres;
    private readonly List<(Vector3 Centre, float Radius)> _glowSpheres = new();

    private static Vector3 ToEngine(System.Numerics.Vector3 v) => new(v.X, v.Z, -v.Y);

    /// <summary>The frame's batches go to the engine; batches and textures nothing has used for a while are let go. Call once a frame, after <see cref="ParticleDraw.Build"/>.</summary>
    public void Present(ParticleDrawFrame frame)
    {
        _frame++;
        _uploadsThisFrame = 0;
        BatchesDrawn = QuadsDrawn = BatchesWaiting = 0;
        foreach (var b in _batches.Values) b.Count = 0;
        GlowQuads = 0;
        _glowSpheres.Clear();
        if (!DrawNothing)
            foreach (var batch in frame.Batches)
                PresentBatch(batch);
        foreach (var b in _batches.Values)
            if (b.Count == 0)
                RenderingServer.MultimeshSetVisibleInstances(b.MultiMesh, 0);
        Retire();
    }

    private void PresentBatch(ParticleBatch batch)
    {
        var tex = TextureOf(batch.Key.Texture);
        if (tex is null)
        {
            BatchesWaiting++;
            return;
        }
        var b = BatchFor(batch.Key);
        b.LastUsed = _frame;
        b.Material.SetShaderParameter("tex", tex);
        int n = batch.Quads.Count;
        if (n == 0) return;
        if (n > b.Capacity)
        {
            int cap = Math.Max(64, n + n / 2);
            RenderingServer.MultimeshAllocateData(b.MultiMesh, cap, RenderingServer.MultimeshTransformFormat.Transform3D, true, true);
            b.Capacity = cap;
            b.Buffer = new float[cap * Stride];
        }
        var buf = b.Buffer;
        for (int i = 0; i < n; i++)
        {
            var q = batch.Quads[i];
            var right = ToEngine(q.Right);
            var up = ToEngine(q.Up);
            var normal = right.Cross(up);
            normal = normal.LengthSquared() > 1e-18f ? normal.Normalized() : Vector3.Back;
            var o = ToEngine(q.Position);
            int k = i * Stride;
            // the engine's rows: each row is the matrix row (x, y, z of the three axes) and the origin's component
            buf[k + 0] = right.X; buf[k + 1] = up.X; buf[k + 2] = normal.X; buf[k + 3] = o.X;
            buf[k + 4] = right.Y; buf[k + 5] = up.Y; buf[k + 6] = normal.Y; buf[k + 7] = o.Y;
            buf[k + 8] = right.Z; buf[k + 9] = up.Z; buf[k + 10] = normal.Z; buf[k + 11] = o.Z;
            buf[k + 12] = q.Color.X; buf[k + 13] = q.Color.Y; buf[k + 14] = q.Color.Z; buf[k + 15] = q.Color.W;
            buf[k + 16] = q.Glow; buf[k + 17] = 0f; buf[k + 18] = 0f; buf[k + 19] = 0f;
        }
        RenderingServer.MultimeshSetBuffer(b.MultiMesh, buf);
        RenderingServer.MultimeshSetVisibleInstances(b.MultiMesh, n);
        var min = ToEngine(batch.Min);
        var max = ToEngine(batch.Max);
        var lo = new Vector3(Math.Min(min.X, max.X), Math.Min(min.Y, max.Y), Math.Min(min.Z, max.Z));
        var hi = new Vector3(Math.Max(min.X, max.X), Math.Max(min.Y, max.Y), Math.Max(min.Z, max.Z));
        RenderingServer.MultimeshSetCustomAabb(b.MultiMesh, new Aabb(lo, hi - lo));
        b.Count = n;
        BatchesDrawn++;
        QuadsDrawn += n;
        if (batch.Key.HasGlow)
        {
            int glowing = 0;
            for (int i = 0; i < n; i++)
                if (batch.Quads[i].Glow > 0f) glowing++;
            if (glowing > 0)
            {
                GlowQuads += glowing;
                // the halo reaches a little beyond the squares: the sphere holds the batch's box with two metres to spare
                _glowSpheres.Add(((lo + hi) * 0.5f, (hi - lo).Length() * 0.5f + GlowReach));
            }
        }
    }

    private Batch BatchFor(ParticleBatchKey key)
    {
        if (_batches.TryGetValue(key, out var b)) return b;
        var map = ParticleBlend.Map(key.BlendSource, key.BlendDest);
        string code = ShaderCode(map, key.Emissive, CutsOffFaint(key.BlendSource, key.BlendDest), key.HasGlow);
        if (!_shaders.TryGetValue(code, out var shader))
            _shaders[code] = shader = new Shader { Code = code };
        if (!_quad.IsValid) _quad = MakeQuad();
        b = new Batch { MultiMesh = Rids.MultiMeshCreate("particle batch"), ShaderKey = code, Material = new ShaderMaterial { Shader = shader } };
        RenderingServer.MultimeshSetMesh(b.MultiMesh, _quad);
        b.Instance = Rids.InstanceCreate2(b.MultiMesh, _scenario, "particle batch instance");
        // a batch that holds glowing particles is in the glow picture too (its shader draws the glow there, GlowCamera); the others are not
        RenderingServer.InstanceSetLayerMask(b.Instance, key.HasGlow ? 1u | GlowPass.InGlowPicture : GlowPass.NotInGlowLayer);
        RenderingServer.InstanceGeometrySetCastShadowsSetting(b.Instance, RenderingServer.ShadowCastingSetting.Off);
        RenderingServer.InstanceGeometrySetMaterialOverride(b.Instance, b.Material.GetRid());
        _batches[key] = b;
        return b;
    }

    /// <summary>One square two metres on a side (its corners at plus and minus one) in the engine's axes, facing +z, with its picture's corners; each instance's
    /// transform turns, sizes and places it.</summary>
    private static Rid MakeQuad()
    {
        var surface = MeshSurfaceData.Encode(
            [-1f, -1f, 0f, 1f, -1f, 0f, 1f, 1f, 0f, -1f, 1f, 0f],
            [0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f, 0f, 0f, 1f],
            [0, 1, 2, 0, 2, 3],
            [0f, 1f, 1f, 1f, 1f, 0f, 0f, 0f],
            colors: null, slAxes: false, reverseWinding: false);
        var mesh = Rids.MeshCreate("particle quad");
        PrimLayer.HandOver(mesh, surface);
        return mesh;
    }

    /// <summary>
    /// Whether a pair drops its faint fragments: the official viewer sets the minimum alpha to 0 for a draw whose blend source and destination factors are neither
    /// SOURCE_ALPHA, since such a blend may need "invisible" fragments (lldrawpoolalpha.cpp:776-783). An invalid factor draws as the default pair, which has one.
    /// </summary>
    internal static bool CutsOffFaint(byte source, byte dest)
    {
        var (s, d) = ParticleBlend.IsValid(source) && ParticleBlend.IsValid(dest) ? (source, dest) : (ParticleFlags.BlendSourceAlpha, ParticleFlags.BlendOneMinusSourceAlpha);
        return s == ParticleFlags.BlendSourceAlpha || d == ParticleFlags.BlendSourceAlpha;
    }

    /// <summary>
    /// The particle shader for one blend mapping. The picture's colour and the instance colour are multiplied as the face shaders do (as they are, then to linear
    /// light); the mapping says what the engine's blend mode is given: <see cref="ParticleBlend.ColourOf"/> and the alpha. A particle that is not fullbright is lit
    /// as a surface facing the camera (the official viewer's normal is the camera's reversed view direction, llvopartgroup.cpp:632-639).
    /// A fragment whose picture alpha times colour alpha is under <see cref="MinimumAlpha"/> is not drawn, as the official alpha pass does (alphaF.glsl:233-240),
    /// unless <paramref name="cutOffFaint"/> is false.
    /// </summary>
    internal static string ShaderCode(ParticleBlendMapping m, bool emissive, bool cutOffFaint = true, bool glow = false)
    {
        string mode = m.Mode switch { ParticleBlendMode.Mix => "blend_mix", ParticleBlendMode.Add => "blend_add", ParticleBlendMode.PremulAlpha => "blend_premul_alpha", _ => "blend_mul" };
        string colour = m.Colour switch
        {
            ParticleColourOut.Source => "lin",
            ParticleColourOut.Zero => "vec3(0.0)",
            ParticleColourOut.SourceTimesAlpha => "lin * a",
            ParticleColourOut.SourceTimesOneMinusAlpha => "lin * (1.0 - a)",
            ParticleColourOut.SourceSquared => "lin * lin",
            ParticleColourOut.SourceTimesOneMinusSource => "lin * (vec3(1.0) - lin)",
            _ => "vec3(1.0) - lin",
        };
        string alpha = m.Alpha switch { ParticleAlphaOut.One => "1.0", ParticleAlphaOut.SourceAlpha => "a", _ => "1.0 - a" };
        return "shader_type spatial;\nrender_mode " + mode + ", cull_disabled, depth_draw_never, shadows_disabled" + (emissive ? ", unshaded" : "") + @";
uniform sampler2D tex : filter_linear_mipmap, repeat_disable;
varying vec4 particle_colour;
" + (glow ? "varying float glow_w;\n" + FaceShader.GlowFunctions : "") + @"
vec3 srgb_to_linear(vec3 c) {
    return mix(c / 12.92, pow((c + 0.055) / 1.055, vec3(2.4)), step(vec3(0.04045), c));
}

void vertex() {
    particle_colour = COLOR;
" + (glow ? "    glow_w = INSTANCE_CUSTOM.x;\n" : "") + @"}

void fragment() {
    vec4 texel = texture(tex, UV);
    vec4 c = texel * particle_colour;
    vec3 lin = srgb_to_linear(c.rgb);
    float a = c.a;
" + (cutOffFaint ? "    if (a < " + MinimumAlpha.ToString("0.000", System.Globalization.CultureInfo.InvariantCulture) + ") discard;\n" : "") + @"    float out_a = " + alpha + ";\n    ALBEDO = " + colour + ";\n    ALPHA = out_a;\n" + (emissive ? "" : "    NORMAL = vec3(0.0, 0.0, 1.0);\n")
            // the glow picture (GlowPass): the particle's colour times its glow weight and its picture's alpha, as a glowing face draws it (FaceShader); the blend then
            // adds the share of the colour that out_a gives, so that is divided out. A particle with no glow weight draws nothing there.
            + (glow ? "    if (" + FaceShader.GlowCamera + ") {\n        if (glow_w <= 0.0) { discard; }\n        ALBEDO *= glow_k(ALBEDO, glow_w * texel.a) / max(out_a, 0.004);\n    }\n" : "")
            + "}\n";
    }

    // ---- textures ------------------------------------------------------------------------------------------------------------------

    /// <summary>The engine texture for an asset, or null while it is still being fetched. A texture given up is drawn as <see cref="FailedTexture"/>.</summary>
    private Texture2D? TextureOf(Guid id)
    {
        if (id == Guid.Empty) return DefaultTexture();
        if (!_entries.TryGetValue(id, out var e))
            _entries[id] = e = new TextureEntry();
        e.LastUsed = _frame;
        if (e.Texture is not null) return e.Texture;
        if (_attempts.GaveUp(id)) return FailedTexture();
        if (_textures is null) return DefaultTexture();
        if (_uploadsThisFrame >= UploadsPerFrame) return null;
        var availability = _textures.TryGetLevel(id, 0, out var d, out var prepared);
        if (availability == MeshAvailability.Pending) return null;
        if (availability == MeshAvailability.Unavailable || d is null)
        {
            _attempts.GiveUp(id, _textures.WhyUnavailable(id, 0) ?? "unavailable");
            return FailedTexture();
        }
        e.Texture = _attempts.Upload(id, () => Upload(d, prepared as PreparedUpload, MaxTextureSize));
        _uploadsThisFrame++;
        _textures.ReleaseLevel(id, 0);   // the CPU keeps no copy of what is on the GPU (as the prim layer does)
        return e.Texture ?? FailedTexture();
    }

    /// <summary>
    /// The engine texture of a decoded level, or null when there is nothing to make it from. A level prepared off the main thread (<see cref="PreparedUpload"/>)
    /// has no pixels of its own: its engine image, which the texture source owns, holds them.
    /// </summary>
    private static ImageTexture? Upload(Viewer.Core.Imaging.DecodedTexture d, PreparedUpload? prepared, int maxSide)
    {
        bool over = maxSide > 0 && Math.Max(d.Width, d.Height) > maxSide;
        if (prepared is not null && !over) return ImageTexture.CreateFromImage(prepared.Image);
        // asked of the engine without the pixels, it would print errors of its own
        if (prepared is null && d.Rgba.Length != (long)d.Width * d.Height * 4) return null;
        using var img = prepared is not null ? (Image)prepared.Image.Duplicate() : Image.CreateFromData(d.Width, d.Height, false, Image.Format.Rgba8, d.Rgba);
        if (over)
        {
            img.ClearMipmaps();
            float k = (float)maxSide / Math.Max(d.Width, d.Height);
            img.Resize(Math.Max(1, (int)(d.Width * k)), Math.Max(1, (int)(d.Height * k)), Image.Interpolation.Lanczos);
        }
        img.GenerateMipmaps();
        return ImageTexture.CreateFromImage(img);
    }

    /// <summary>What a particle whose texture cannot be had is drawn with: the official viewer binds its default image for a texture with nothing on the card
    /// (llrender.cpp:254-259), a flat grey of 0x7f (llviewertexture.cpp:383-409).</summary>
    private Texture2D FailedTexture()
    {
        if (_grey is not null) return _grey;
        using var img = Image.CreateEmpty(8, 8, false, Image.Format.Rgb8);
        img.Fill(Color.Color8(0x7f, 0x7f, 0x7f));
        img.GenerateMipmaps();
        return _grey = ImageTexture.CreateFromImage(img);
    }

    private Texture2D DefaultTexture()
    {
        if (_default is not null) return _default;
        Viewer.Core.Imaging.DecodedTexture? d = null;
        try { d = ParticleDefaultTexture.Decoded(); }
        catch (Exception) { /* a damaged build: the stand-in below is drawn instead */ }
        if (d is not null && Upload(d, null, 0) is { } made) return _default = made;
        // the bundled picture will not decode (a damaged build): a soft white dot stands in, so particles still show. Temporary, and not the official look.
        var img = Image.CreateEmpty(32, 32, true, Image.Format.Rgba8);
        for (int y = 0; y < 32; y++)
            for (int x = 0; x < 32; x++)
            {
                float dx = (x + 0.5f) / 16f - 1f, dy = (y + 0.5f) / 16f - 1f;
                float a = Math.Clamp(1f - MathF.Sqrt(dx * dx + dy * dy), 0f, 1f);
                img.SetPixel(x, y, new Color(1, 1, 1, a));
            }
        img.GenerateMipmaps();
        return _default = ImageTexture.CreateFromImage(img);
    }

    // ---- let go of what is not used -------------------------------------------------------------------------------------------------

    private void Retire()
    {
        List<ParticleBatchKey>? gone = null;
        foreach (var (key, b) in _batches)
            if (_frame - b.LastUsed > KeepFrames)
                (gone ??= new()).Add(key);
        if (gone is not null)
            foreach (var key in gone)
            {
                FreeBatch(_batches[key]);
                _batches.Remove(key);
            }
        List<Guid>? old = null;
        foreach (var (id, e) in _entries)
            if (_frame - e.LastUsed > KeepFrames)
                (old ??= new()).Add(id);
        if (old is not null)
            foreach (var id in old)
            {
                _entries[id].Texture?.Dispose();
                _entries.Remove(id);
            }
    }

    private static void FreeBatch(Batch b)
    {
        Rids.Free(b.Instance);
        Rids.Free(b.MultiMesh);
        b.Material.Dispose();
    }

    /// <summary>The engine objects the layer holds, by kind (the lifecycle checks name any that outlive the layer).</summary>
    internal IEnumerable<(string Kind, GodotObject Object)> EngineObjects()
    {
        foreach (var e in _entries.Values) if (e.Texture is not null) yield return ("particle texture", e.Texture);
        if (_default is not null) yield return ("default particle texture", _default);
        if (_grey is not null) yield return ("failed particle texture", _grey);
        foreach (var b in _batches.Values) yield return ("particle material", b.Material);
        foreach (var s in _shaders.Values) yield return ("particle shader", s);
    }

    public void Dispose()
    {
        foreach (var b in _batches.Values) FreeBatch(b);
        _batches.Clear();
        foreach (var (id, e) in _entries)
        {
            e.Texture?.Dispose();
        }
        _entries.Clear();
        _default?.Dispose();
        _default = null;
        _grey?.Dispose();
        _grey = null;
        if (_quad.IsValid) { Rids.Free(_quad); _quad = default; }
        foreach (var s in _shaders.Values) s.Dispose();
        _shaders.Clear();
    }
}
