// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.IO.Compression;
using System.Numerics;
using System.Text.Json.Nodes;
using Viewer.Core.Building;
using Viewer.Core.Protocol;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>Opening a model uses a bounded amount of memory for its pictures, however many times the file names them.</summary>
public class ModelPicturesTests
{
    /// <summary>A solid PNG.</summary>
    private static byte[] Png(int w, int h, byte shade = 90)
    {
        var raw = new MemoryStream();
        using (var z = new ZLibStream(raw, CompressionLevel.Fastest, leaveOpen: true))
        {
            var line = new byte[1 + w * 4];
            Array.Fill(line, shade);
            line[0] = 0;
            for (int y = 0; y < h; y++) z.Write(line);
        }
        var png = new MemoryStream();
        png.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        void Chunk(string type, byte[] data)
        {
            png.Write(BitConverter.GetBytes(data.Length).Reverse().ToArray());
            png.Write(System.Text.Encoding.ASCII.GetBytes(type));
            png.Write(data);
            png.Write(new byte[4]);
        }
        var head = new byte[13];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head, w);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32BigEndian(head.AsSpan(4), h);
        head[8] = 8; head[9] = 6;
        Chunk("IHDR", head);
        Chunk("IDAT", raw.ToArray());
        Chunk("IEND", []);
        return png.ToArray();
    }

    /// <summary>A triangle and 128 image entries over one view of one picture; <paramref name="used"/> materials each take one of them.</summary>
    private static ImportedModel Model(byte[] png, int used)
    {
        var glb = new GlbKit();
        int view = glb.View(png);
        int position = glb.Vectors([Vector3.Zero, Vector3.UnitX, Vector3.UnitY]);
        var images = new JsonArray(Enumerable.Range(0, 128).Select(_ => (JsonNode)new JsonObject { ["bufferView"] = view, ["mimeType"] = "image/png" }).ToArray());
        var textures = new JsonArray(Enumerable.Range(0, 128).Select(i => (JsonNode)new JsonObject { ["source"] = i }).ToArray());
        var materials = new JsonArray(Enumerable.Range(0, Math.Max(1, used)).Select(i => (JsonNode)(used == 0 ? new JsonObject()
            : new JsonObject { ["pbrMetallicRoughness"] = new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = i } } })).ToArray());
        // eight faces a mesh at most: as many meshes as the materials need
        var meshes = new JsonArray();
        var nodes = new JsonArray();
        for (int at = 0; at < Math.Max(1, used); at += 8)
        {
            meshes.Add(new JsonObject
            {
                ["primitives"] = new JsonArray(Enumerable.Range(at, Math.Min(8, Math.Max(1, used) - at))
                    .Select(m => (JsonNode)new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = position }, ["material"] = m }).ToArray()),
            });
            nodes.Add(new JsonObject { ["mesh"] = meshes.Count - 1 });
        }
        var model = ModelImport.Read("m.glb", glb.Build(new JsonObject
        {
            ["nodes"] = nodes, ["meshes"] = meshes, ["materials"] = materials, ["textures"] = textures, ["images"] = images,
        }), _ => null);
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        Assert.Equal(128, model.Images.Count);
        return model;
    }

    [Fact]
    public void Pictures_no_material_uses_are_not_opened()
    {
        var pictures = new ModelPictures(null);
        var report = ModelTextures.CheckWith(Model(Png(4096, 4096), used: 0), true, pictures);
        Assert.Empty(report.Uploading);
        Assert.Equal(128, report.NotUploading.Count);
        Assert.Equal(0, pictures.Decodes);
    }

    [Fact]
    public void The_same_picture_is_opened_once_and_the_preview_keeps_a_small_copy()
    {
        var model = Model(Png(4096, 4096), used: 128);
        var pictures = new ModelPictures(null);
        var report = ModelTextures.CheckWith(model, true, pictures);
        Assert.Equal(128, report.Uploading.Count);
        var small = report.Uploading.Select(i => pictures.Small(model.Images[i])!.Value).ToArray();
        Assert.Equal(1, pictures.Decodes);
        Assert.All(small, s => Assert.True(s.Width <= ModelPictures.PreviewSide && s.Height <= ModelPictures.PreviewSide, $"{s.Width}x{s.Height}"));
        Assert.Single(small.Select(s => s.Rgba).Distinct());
    }

    [Fact]
    public void The_upload_encodes_the_full_picture_once_and_sends_it_once()
    {
        var model = Model(Png(1024, 1024), used: 16);
        var pictures = new ModelPictures(null);
        ModelTextures.CheckWith(model, true, pictures);
        int encoded = 0;
        var plan = LmvModelUpload.Plan(model, new ModelSettings(), "m", "", Guid.Empty, Guid.Empty, img => pictures.Encode(img, b => { encoded++; return null; }));
        var texture = Assert.Single(plan.Textures);
        Assert.Equal(LmvModelUpload.EncodeTexture(model.Images[0], null), texture);
        Assert.All(plan.Instances.SelectMany(i => i.Faces), f => Assert.Equal(0, f.Image));
        Assert.Equal(0, encoded);   // a PNG is read here, without the engine
    }

    [Fact]
    public void Past_the_total_limit_a_picture_is_left_out_and_the_window_is_told_why()
    {
        var glb = new GlbKit();
        int position = glb.Vectors([Vector3.Zero, Vector3.UnitX, Vector3.UnitY]);
        var images = new JsonArray(Enumerable.Range(0, 3).Select(i => (JsonNode)new JsonObject { ["name"] = $"p{i}", ["bufferView"] = glb.View(Png(64, 64, (byte)i)) }).ToArray());
        var model = ModelImport.Read("m.glb", glb.Build(new JsonObject
        {
            ["nodes"] = new JsonArray(new JsonObject { ["mesh"] = 0 }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["primitives"] = new JsonArray(Enumerable.Range(0, 3).Select(m => (JsonNode)new JsonObject { ["attributes"] = new JsonObject { ["POSITION"] = position }, ["material"] = m }).ToArray()),
            }),
            ["materials"] = new JsonArray(Enumerable.Range(0, 3).Select(i => (JsonNode)new JsonObject { ["pbrMetallicRoughness"] = new JsonObject { ["baseColorTexture"] = new JsonObject { ["index"] = i } } }).ToArray()),
            ["textures"] = new JsonArray(Enumerable.Range(0, 3).Select(i => (JsonNode)new JsonObject { ["source"] = i }).ToArray()),
            ["images"] = images,
        }), _ => null);
        Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var pictures = new ModelPictures(null, limit: 2 * 64 * 64 * 4);
        var report = ModelTextures.CheckWith(model, true, pictures);
        Assert.Equal([0, 1], report.Uploading);
        Assert.Equal(new TextureRefusal("p2", TextureReasons.OverTotal), Assert.Single(report.NotUploading));
        Assert.Equal(2, pictures.Decodes);
        Assert.Null(pictures.Encode(model.Images[2], null));
    }

    [Theory]
    [InlineData("jpeg")]
    [InlineData("webp-lossy")]
    [InlineData("webp-lossless")]
    [InlineData("webp-extended")]
    public void A_picture_over_the_total_limit_is_not_decoded_whatever_its_format(string format)
    {
        // 4000 x 3000 stated in the header alone
        byte[] file = format switch
        {
            "jpeg" => [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 0, 0, 0xFF, 0xC0, 0, 11, 8, 0x0B, 0xB8, 0x0F, 0xA0, 1, 1, 0x11, 0],
            "webp-lossy" => [.. "RIFF"u8, 30, 0, 0, 0, .. "WEBPVP8 "u8, 18, 0, 0, 0, 0, 0, 0, 0x9D, 0x01, 0x2A, 0xA0, 0x0F, 0xB8, 0x0B, 0, 0, 0, 0],
            "webp-lossless" => [.. "RIFF"u8, 22, 0, 0, 0, .. "WEBPVP8L"u8, 10, 0, 0, 0, 0x2F, 0x9F, 0xCF, 0xED, 0x02, 0, 0, 0, 0, 0],
            _ => [.. "RIFF"u8, 22, 0, 0, 0, .. "WEBPVP8X"u8, 10, 0, 0, 0, 0, 0, 0, 0, 0x9F, 0x0F, 0, 0xB7, 0x0B, 0],
        };
        int asked = 0;
        var pictures = new ModelPictures(_ => { asked++; return null; }, limit: 4000L * 3000 * 4 - 1);
        Assert.Equal(TextureReasons.OverTotal, pictures.Problem(new ModelImage("p", file)));
        Assert.Equal(0, asked);
    }

    [Fact]
    public void The_upload_window_reads_pictures_only_through_the_bounded_reader()
    {
        string panel = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "ModelPanels.cs"));
        Assert.DoesNotContain("PngDecoder.Decode", panel);
        Assert.DoesNotContain("row.Model.Images.Count; i++", panel);
    }
}
