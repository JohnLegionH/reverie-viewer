// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text;
using Viewer.Core.Building;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A model file is measured before it is taken apart: one whose lists are huge is refused without the memory being used.</summary>
public class ModelMeasureTests
{
    private const long Allowed = 16 * 1024 * 1024;

    private static byte[] Repeated(string head, string unit, int times, string tail)
    {
        var h = Encoding.UTF8.GetBytes(head);
        var u = Encoding.UTF8.GetBytes(unit);
        var t = Encoding.UTF8.GetBytes(tail);
        var file = new byte[h.Length + (long)u.Length * times + t.Length];
        h.CopyTo(file, 0);
        for (int i = 0; i < times; i++) u.CopyTo(file, h.Length + i * u.Length);
        t.CopyTo(file, file.Length - t.Length);
        return file;
    }

    private static (ImportedModel Model, long Allocated) Measured(string path, byte[] file)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var model = ModelImport.Read(path, file, _ => null);
        return (model, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    private const string DaeHead = "<COLLADA><library_geometries><geometry id=\"g\"><mesh><source id=\"p\"><float_array id=\"a\">";
    private const string DaeTail = "</float_array></source><vertices id=\"v\"><input semantic=\"POSITION\" source=\"#p\"/></vertices>"
        + "<triangles><input semantic=\"VERTEX\" source=\"#v\" offset=\"0\"/><p>0 1 2</p></triangles></mesh></geometry></library_geometries>"
        + "<library_visual_scenes><visual_scene id=\"s\"><node><instance_geometry url=\"#g\"/></node></visual_scene></library_visual_scenes></COLLADA>";

    [Theory]
    [InlineData("1 ", 100_000_000)]
    [InlineData("1\u00a0", 40_000_000)]   // a space that is not ASCII separates numbers too
    public void A_dae_number_list_far_past_the_limit_is_refused_before_it_is_read(string unit, int times)
    {
        var (model, allocated) = Measured("m.dae", Repeated(DaeHead, unit, times, DaeTail));
        Assert.Equal(ModelRefusals.TooLarge, model.Refusal);
        Assert.True(allocated < Allowed, $"{allocated / (1024 * 1024)} MB allocated");
    }

    [Fact]
    public void A_dae_number_list_in_a_cdata_section_is_counted_too()
    {
        var (model, allocated) = Measured("m.dae", Repeated(DaeHead + "<![CDATA[", "1 ", 40_000_000, "]]>" + DaeTail));
        Assert.Equal(ModelRefusals.TooLarge, model.Refusal);
        Assert.True(allocated < Allowed, $"{allocated / (1024 * 1024)} MB allocated");
    }

    [Theory]
    [InlineData("<a/>", 10_000_000)]                 // elements with no text at all
    [InlineData("<a b=\">\" c=\"\"/>", 3_000_000)]   // attributes, one of them holding a tag's end
    [InlineData("<!---->", 8_000_000)]
    public void A_dae_of_millions_of_nodes_is_refused_before_it_is_read(string unit, int times)
    {
        var (model, allocated) = Measured("m.dae", Repeated("<COLLADA>", unit, times, "</COLLADA>"));
        Assert.Equal(ModelRefusals.TooLarge, model.Refusal);
        Assert.True(allocated < Allowed, $"{allocated / (1024 * 1024)} MB allocated");
    }

    private const string GltfHead = "{\"asset\":{\"version\":\"2.0\"},\"extras\":[0";
    private const string GltfTail = "]}";

    [Fact]
    public void A_gltf_whose_json_holds_a_huge_list_is_refused_before_it_is_parsed()
    {
        var (model, allocated) = Measured("m.gltf", Repeated(GltfHead, ",0", 40_000_000, GltfTail));
        Assert.Equal(ModelRefusals.TooLarge, model.Refusal);
        Assert.True(allocated < Allowed, $"{allocated / (1024 * 1024)} MB allocated");
    }

    [Fact]
    public void A_glb_whose_json_holds_a_huge_list_is_refused_before_it_is_parsed()
    {
        var (model, allocated) = Measured("m.glb", RiggedGlb.Glb(Encoding.UTF8.GetString(Repeated(GltfHead, ",0", 40_000_000, GltfTail)), []));
        Assert.Equal(ModelRefusals.TooLarge, model.Refusal);
        Assert.True(allocated < Allowed, $"{allocated / (1024 * 1024)} MB allocated");
    }

    [Fact]
    public void Commas_inside_json_strings_are_not_values()
    {
        var model = ModelImport.Read("m.gltf", Repeated("{\"asset\":{\"version\":\"2.0\"},\"extras\":\"\\\"", ",", 40_000_000, "\"}"), _ => null);
        Assert.Equal(ModelRefusals.NoGeometry, model.Refusal);
    }
}
