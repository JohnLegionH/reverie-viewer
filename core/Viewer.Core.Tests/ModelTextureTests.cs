// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.IO.Compression;
using System.Text;
using Viewer.Core.Building;
using Viewer.Core.Protocol;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// What a model upload does with textures: every texture either uploads or is named with a reason. Models and images are generated here.
/// The class writes only under its own temporary folder, so it runs in parallel.
/// </summary>
public class ModelTextureTests
{
    private const string Drive = "C" + ":";   // in pieces: a made-up drive path, not one of any machine
    // one triangle per material, each a face of one mesh; materials, textures and images are given as JSON array bodies
    private static byte[] Gltf(string materials, string textures, string images, string extraViews = "", bool noMaterialFace = false)
    {
        float[] pos = [0, 0, 0, 1, 0, 0, 0, 1, 0];
        float[] uv = [0, 0, 1, 0, 0, 1];
        var bin = pos.Concat(uv).SelectMany(BitConverter.GetBytes).ToArray();
        int count = System.Text.Json.JsonDocument.Parse("[" + materials + "]").RootElement.GetArrayLength();
        var prims = Enumerable.Range(0, count).Select(i => $"{{\"attributes\":{{\"POSITION\":0,\"TEXCOORD_0\":1}},\"material\":{i}}}").ToList();
        if (noMaterialFace || count == 0)
            prims.Add("{\"attributes\":{\"POSITION\":0,\"TEXCOORD_0\":1}}");
        string json = "{\"asset\":{\"version\":\"2.0\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}],\"nodes\":[{\"mesh\":0}]," +
            $"\"meshes\":[{{\"primitives\":[{string.Join(",", prims)}]}}],\"materials\":[{materials}],\"textures\":[{textures}],\"images\":[{images}]," +
            "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"},{\"bufferView\":1,\"componentType\":5126,\"count\":3,\"type\":\"VEC2\"}]," +
            $"\"bufferViews\":[{{\"buffer\":0,\"byteOffset\":0,\"byteLength\":36}},{{\"buffer\":0,\"byteOffset\":36,\"byteLength\":24}}{extraViews}]," +
            $"\"buffers\":[{{\"byteLength\":{bin.Length},\"uri\":\"data:application/octet-stream;base64,{Convert.ToBase64String(bin)}\"}}]}}";
        return Encoding.UTF8.GetBytes(json);
    }

    private static string Colour(int texture, string name = "m") => $"{{\"name\":\"{name}\",\"pbrMetallicRoughness\":{{\"baseColorTexture\":{{\"index\":{texture}}}}}}}";
    private const string FirstTexture = "{\"source\":0}";

    /// <summary>A PNG of one grey level, with any colour type, bit depth and interlacing.</summary>
    private static byte[] Png(int w, int h, int depth = 8, int colour = 2, bool interlace = false, bool pixels = true)
    {
        using var ms = new MemoryStream();
        ms.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
        static byte[] Be(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];
        void Chunk(string type, byte[] data) { ms.Write(Be(data.Length)); ms.Write(Encoding.ASCII.GetBytes(type)); ms.Write(data); ms.Write([0, 0, 0, 0]); }
        Chunk("IHDR", [.. Be(w), .. Be(h), (byte)depth, (byte)colour, 0, 0, (byte)(interlace ? 1 : 0)]);
        if (colour == 3) Chunk("PLTE", [10, 20, 30, 200, 100, 50]);
        if (pixels)
        {
            int channels = colour switch { 2 => 3, 4 => 2, 6 => 4, _ => 1 };
            using var raw = new MemoryStream();
            void Pass(int x0, int y0, int dx, int dy)
            {
                int pw = (w - x0 + dx - 1) / dx, ph = (h - y0 + dy - 1) / dy;
                if (pw <= 0 || ph <= 0) return;
                for (int y = 0; y < ph; y++)
                {
                    raw.WriteByte(0);   // no filter
                    var row = new byte[(pw * channels * depth + 7) / 8];
                    // every sample all ones: white in grey and RGB, the palette's second colour at depth 1
                    for (int bit = 0; bit < pw * channels * depth; bit++)
                        if (colour != 3 || bit % depth == depth - 1) row[bit / 8] |= (byte)(0x80 >> (bit % 8));
                    raw.Write(row);
                }
            }
            if (interlace)
                foreach (var (x0, y0, dx, dy) in new[] { (0, 0, 8, 8), (4, 0, 8, 8), (0, 4, 4, 8), (2, 0, 4, 4), (0, 2, 2, 4), (1, 0, 2, 2), (0, 1, 1, 2) })
                    Pass(x0, y0, dx, dy);
            else
                Pass(0, 0, 1, 1);
            using var z = new MemoryStream();
            using (var zs = new ZLibStream(z, CompressionLevel.Optimal, true)) zs.Write(raw.ToArray());
            Chunk("IDAT", z.ToArray());
        }
        Chunk("IEND", []);
        return ms.ToArray();
    }

    private static string Data(byte[] png) => "data:image/png;base64," + Convert.ToBase64String(png);

    private static ImportedModel Read(byte[] gltf, Func<string, byte[]?>? sibling = null)
    {
        var m = ModelImport.Read("m.gltf", gltf, sibling ?? (_ => null));
        Assert.True(m.Ok, m.Refusal);
        return m;
    }

    private static TextureReport Report(ImportedModel m, bool include = true) => ModelTextures.Check(m, include, null);

    private static ModelUploadPlan Plan(ImportedModel m) =>
        LmvModelUpload.Plan(m, new ModelSettings(), "n", "", Guid.Empty, Guid.Empty, img => LmvModelUpload.EncodeTexture(img, null));

    private static void Refused(ImportedModel m, string name, string reason)
    {
        var r = Report(m);
        Assert.Empty(r.Uploading);
        var line = Assert.Single(r.NotUploading);
        Assert.Equal((name, reason), (line.Name, line.Reason));
        Assert.Empty(Plan(m).Textures);
        Assert.True(StringTable.English().Has(reason), reason);
    }

    private static void Uploads(ImportedModel m)
    {
        var r = Report(m);
        Assert.Empty(r.NotUploading);
        Assert.Equal([0], r.Uploading);
        Assert.Single(Plan(m).Textures);
    }

    [Fact]
    public void Textures_are_included_unless_turned_off() => Assert.True(new ModelSettings().IncludeTextures);

    [Fact]
    public void Case_1_with_include_textures_off_every_texture_is_listed()
    {
        var m = Read(Gltf(Colour(0, "a") + "," + Colour(1, "b"), "{\"source\":0},{\"source\":1}",
            $"{{\"name\":\"wood\",\"uri\":\"{Data(Png(4, 4))}\"}},{{\"name\":\"stone\",\"uri\":\"{Data(Png(4, 4))}\"}}"));
        var r = Report(m, include: false);
        Assert.Empty(r.Uploading);
        Assert.Equal([new("wood", TextureReasons.Off), new("stone", TextureReasons.Off)], r.NotUploading);
        Assert.Equal([0, 1], Report(m).Uploading);
        Assert.Equal(2, Plan(m).Textures.Count);
    }

    [Fact]
    public void Case_2_materials_without_a_colour_texture_and_the_other_maps_are_listed()
    {
        string png = Data(Png(4, 4));
        var m = Read(Gltf("{\"name\":\"paint\",\"normalTexture\":{\"index\":0},\"emissiveTexture\":{\"index\":1}," +
            "\"occlusionTexture\":{\"index\":3},\"pbrMetallicRoughness\":{\"metallicRoughnessTexture\":{\"index\":2}}}",
            "{\"source\":0},{\"source\":1},{\"source\":2},{\"source\":3}",
            string.Join(",", new[] { "bumps", "lamp", "shine", "shade" }.Select(n => $"{{\"name\":\"{n}\",\"uri\":\"{png}\"}}")), noMaterialFace: true));
        var r = Report(m);
        Assert.Equal(["paint"], r.PlainMaterials);
        Assert.True(r.FacesWithoutMaterial);
        Assert.Equal([new("bumps", TextureReasons.NormalMap), new("lamp", TextureReasons.GlowMap), new("shine", TextureReasons.MetallicRoughnessMap),
            new("shade", TextureReasons.NotColour)], r.NotUploading);
    }

    [Fact]
    public void Case_3_a_texture_given_only_through_an_extension_is_listed() =>
        Refused(Read(Gltf(Colour(0), "{\"extensions\":{\"KHR_texture_basisu\":{\"source\":0}}}", "{\"name\":\"bark\",\"uri\":\"data:image/ktx2;base64,AAAA\"}")),
            "bark", TextureReasons.Extension);

    [Theory]
    [InlineData("{\"source\":7}", 0)]
    [InlineData("{\"source\":0}", 7)]
    public void Case_4_an_image_or_texture_index_out_of_range_is_listed(string textures, int texture)
    {
        var m = Read(Gltf(Colour(texture, "skin"), textures, ""));
        Refused(m, "skin", TextureReasons.BadReference);
    }

    [Fact]
    public void Case_5_an_image_in_a_subfolder_of_the_models_folder_uploads()
    {
        var folder = TestTemp.NewFolder("model");
        Directory.CreateDirectory(Path.Combine(folder, "textures", "deep"));
        File.WriteAllBytes(Path.Combine(folder, "textures", "deep", "wood grain.png"), Png(4, 4));
        Uploads(Read(Gltf(Colour(0), FirstTexture, "{\"uri\":\"textures/deep/wood%20grain.png\"}"), ModelFiles.Beside(folder)));
    }

    [Theory]
    [InlineData("../wood.png")]
    [InlineData("textures/%2e%2e/%2e%2e/wood.png")]
    [InlineData("/wood.png")]
    [InlineData(Drive + "/wood.png")]
    [InlineData("file:///" + Drive + "/wood.png")]
    [InlineData("\\\\\\\\server\\\\share\\\\wood.png")]
    public void Case_5_a_path_that_leaves_the_folder_or_is_rooted_is_listed(string uri)
    {
        var asked = new List<string>();
        var m = Read(Gltf(Colour(0), FirstTexture, $"{{\"name\":\"wood\",\"uri\":\"{uri}\"}}"), n => { asked.Add(n); return Png(4, 4); });
        Assert.Empty(asked);
        Refused(m, "wood", TextureReasons.Outside);
    }

    [Fact]
    public void Case_5_the_folder_reader_reads_nothing_outside_its_folder()
    {
        var root = TestTemp.NewFolder("model");
        var folder = Directory.CreateDirectory(Path.Combine(root, "model")).FullName;
        File.WriteAllBytes(Path.Combine(root, "secret.png"), [1]);
        File.WriteAllBytes(Path.Combine(folder, "a..b.png"), [2]);
        var read = ModelFiles.Beside(folder);
        Assert.Equal([2], read("a..b.png"));
        Assert.Null(read("../secret.png"));
        Assert.Null(read(Path.Combine(root, "secret.png")));
    }

    [Fact]
    public void Case_5_a_missing_file_and_one_over_the_size_limit_are_listed()
    {
        var folder = TestTemp.NewFolder("model");
        File.WriteAllBytes(Path.Combine(folder, "huge.png"), new byte[100]);
        var gone = Read(Gltf(Colour(0), FirstTexture, "{\"uri\":\"textures/gone.png\"}"), ModelFiles.Beside(folder));
        Refused(gone, "gone", TextureReasons.Missing);
        var huge = Read(Gltf(Colour(0), FirstTexture, "{\"uri\":\"huge.png\"}"), ModelFiles.Beside(folder, maxBytes: 50));
        Refused(huge, "huge", TextureReasons.FileTooLarge);
    }

    [Fact]
    public void Case_6_a_data_uri_that_is_not_base64_is_read()
    {
        string escaped = string.Concat(Png(4, 4).Select(b => "%" + b.ToString("X2")));
        Uploads(Read(Gltf(Colour(0), FirstTexture, $"{{\"uri\":\"data:image/png,{escaped}\"}}")));
    }

    [Fact]
    public void Case_6_a_data_uri_that_holds_no_image_is_listed() =>
        Refused(Read(Gltf(Colour(0), FirstTexture, "{\"name\":\"note\",\"uri\":\"data:image/png,hello\"}")), "note", TextureReasons.Unreadable);

    [Theory]
    [InlineData(",{\"buffer\":0,\"byteOffset\":0,\"byteLength\":100000}", 2)]
    [InlineData("", 9)]
    public void Case_7_an_embedded_image_with_an_invalid_buffer_view_is_listed(string views, int view) =>
        Refused(Read(Gltf(Colour(0), FirstTexture, $"{{\"name\":\"cut\",\"bufferView\":{view}}}", views)), "cut", TextureReasons.Damaged);

    [Fact]
    public void Case_8_an_image_that_cannot_be_decoded_is_listed() =>
        Refused(Read(Gltf(Colour(0), FirstTexture, $"{{\"name\":\"bad\",\"uri\":\"{Data([1, 2, 3, 4, 5])}\"}}")), "bad", TextureReasons.Unreadable);

    [Fact]
    public void Case_9_an_image_over_8096_pixels_on_a_side_is_listed() =>
        Refused(Read(Gltf(Colour(0), FirstTexture, $"{{\"name\":\"poster\",\"uri\":\"{Data(Png(8097, 4, pixels: false))}\"}}")), "poster", TextureReasons.TooBig);

    [Theory]
    [InlineData(8, 2, true)]    // interlaced
    [InlineData(16, 2, false)]  // 16 bits a sample
    [InlineData(16, 6, true)]
    [InlineData(1, 0, false)]   // below 8 bits
    [InlineData(2, 0, true)]
    [InlineData(4, 0, false)]
    [InlineData(1, 3, false)]
    public void Case_10_interlaced_16_bit_and_low_depth_png_images_upload(int depth, int colour, bool interlace)
    {
        var png = Png(9, 5, depth, colour, interlace);
        var px = PngDecoder.Decode(png);
        Assert.NotNull(px);
        byte[] want = colour == 3 ? [200, 100, 50, 255] : [255, 255, 255, 255];
        Assert.Equal(Enumerable.Range(0, 9 * 5).SelectMany(_ => want), px!.Value.Rgba);
        Uploads(Read(Gltf(Colour(0), FirstTexture, $"{{\"uri\":\"{Data(png)}\"}}")));
    }

    [Fact]
    public void An_image_refused_for_one_material_and_good_for_another_is_listed_as_uploading()
    {
        var m = Read(Gltf(Colour(0, "packed") + "," + Colour(1, "plain"), "{\"extensions\":{\"EXT_texture_webp\":{\"source\":0}}},{\"source\":0}",
            $"{{\"name\":\"wood\",\"uri\":\"{Data(Png(4, 4))}\"}}"));
        var r = Report(m);
        Assert.Equal([0], r.Uploading);
        Assert.Equal([new("packed", TextureReasons.Extension)], r.NotUploading);
        Assert.Single(Plan(m).Textures);
    }

    [Fact]
    public void A_file_name_the_system_cannot_take_is_listed_and_the_model_still_loads()
    {
        var m = Read(Gltf(Colour(0), FirstTexture, "{\"name\":\"odd\",\"uri\":\"a%00.png\"}"), ModelFiles.Beside(TestTemp.NewFolder("model")));
        Assert.Equal([new("odd", TextureReasons.Missing)], Report(m).NotUploading);
    }

    [Fact]
    public void A_dae_image_in_a_subfolder_uploads_and_one_that_is_nowhere_is_listed()
    {
        var folder = TestTemp.NewFolder("model");
        Directory.CreateDirectory(Path.Combine(folder, "maps"));
        File.WriteAllBytes(Path.Combine(folder, "maps", "red.png"), Png(4, 4));
        var dae = Encoding.UTF8.GetBytes(ModelUploadTests.TestModels.Dae().Replace("<init_from>red.png</init_from>", "<init_from>maps/red.png</init_from>"));
        var m = ModelImport.Read("s.dae", dae, ModelFiles.Beside(folder));
        Assert.Equal([0], Report(m).Uploading);
        var gone = ModelImport.Read("s.dae", dae, _ => null);
        Assert.Equal([new("red", TextureReasons.Missing)], Report(gone).NotUploading);
    }
}
