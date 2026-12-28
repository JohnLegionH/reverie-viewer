// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;
using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Viewer.Core.Building;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>Waits for a model read under a limit that only a read that never ends reaches.</summary>
internal static class ReadLimit
{
    public static readonly TimeSpan Endless = TimeSpan.FromMinutes(10);

    /// <summary>Runs the read on a thread of its own (a busy thread pool cannot hold up its start) and returns what it gave.</summary>
    public static T Ends<T>(Func<T> read, TimeSpan? limit = null)
    {
        var task = Task.Factory.StartNew(read, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        Assert.True(Task.WaitAny([task], limit ?? Endless) == 0, "the read did not end");
        return task.GetAwaiter().GetResult();
    }

    public static void Ends(Action read, TimeSpan? limit = null) => Ends(() => { read(); return 0; }, limit);
}

/// <summary>Small generated model files: a .glb built accessor by accessor, and plain .dae text.</summary>
internal sealed class GlbKit
{
    private readonly MemoryStream _bin = new();
    private readonly JsonArray _views = [], _accessors = [];

    public int View(byte[] data)
    {
        while (_bin.Length % 4 != 0) _bin.WriteByte(0);
        _views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)_bin.Length, ["byteLength"] = data.Length });
        _bin.Write(data);
        return _views.Count - 1;
    }

    private int Accessor(byte[] data, int componentType, int count, string shape)
    {
        _accessors.Add(new JsonObject { ["bufferView"] = View(data), ["componentType"] = componentType, ["count"] = count, ["type"] = shape });
        return _accessors.Count - 1;
    }

    public int Floats(string shape, params float[] values) =>
        Accessor(values.SelectMany(BitConverter.GetBytes).ToArray(), 5126, values.Length / (shape == "VEC2" ? 2 : shape == "VEC3" ? 3 : shape == "VEC4" ? 4 : 16), shape);

    public int Vectors(IEnumerable<Vector3> v) => Floats("VEC3", v.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray());

    public int Bytes4(params byte[] values) => Accessor(values, 5121, values.Length / 4, "VEC4");

    public int Indices(params int[] values) => Accessor(values.SelectMany(i => BitConverter.GetBytes((ushort)i)).ToArray(), 5123, values.Length, "SCALAR");

    public byte[] Build(JsonObject document)
    {
        var binary = _bin.ToArray();
        document["asset"] = new JsonObject { ["version"] = "2.0" };
        document["accessors"] = _accessors.DeepClone();
        document["bufferViews"] = _views.DeepClone();
        document["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = binary.Length });
        return RiggedGlb.Glb(document.ToJsonString(), binary);
    }

    /// <summary>One node showing one mesh of the primitives given.</summary>
    public byte[] OneMesh(params JsonObject[] primitives) => Build(new JsonObject
    {
        ["nodes"] = new JsonArray(new JsonObject { ["name"] = "thing", ["mesh"] = 0 }),
        ["meshes"] = new JsonArray(new JsonObject { ["primitives"] = new JsonArray(primitives.Cast<JsonNode>().ToArray()) }),
    });
}

internal static class DaeKit
{
    public static string Numbers(IEnumerable<float> v) => string.Join(" ", v.Select(f => f.ToString("R", CultureInfo.InvariantCulture)));

    /// <summary>A source of <paramref name="values"/>; the accessor's offset and stride as given.</summary>
    public static string Source(string id, IReadOnlyCollection<float> values, int stride, int offset = 0, int? count = null) =>
        $"<source id=\"{id}\"><float_array id=\"{id}-a\" count=\"{values.Count}\">{Numbers(values)}</float_array><technique_common>"
        + $"<accessor source=\"#{id}-a\" count=\"{count ?? (values.Count - offset) / stride}\" offset=\"{offset}\" stride=\"{stride}\"/></technique_common></source>";

    public static byte[] File(string meshBody) => Encoding.UTF8.GetBytes($"""
        <?xml version="1.0" encoding="utf-8"?>
        <COLLADA xmlns="http://www.collada.org/2005/11/COLLADASchema" version="1.4.1">
        <asset><unit meter="1"/><up_axis>Z_UP</up_axis></asset>
        <library_geometries><geometry id="g"><mesh>{meshBody}</mesh></geometry></library_geometries>
        <library_visual_scenes><visual_scene id="scene"><node name="thing"><instance_geometry url="#g"/></node></visual_scene></library_visual_scenes>
        <scene><instance_visual_scene url="#scene"/></scene>
        </COLLADA>
        """);

    public static ImportedModel Read(byte[] file) => ModelImport.Read("m.dae", file, _ => null);

    /// <summary>One triangle's corner as the model holds it.</summary>
    public sealed record Corner(Vector3 P, Vector3 N, Vector2 T);

    /// <summary>The model's triangles, each as its three corners in winding order.</summary>
    public static List<Corner[]> Triangles(ImportedModel model)
    {
        Xunit.Assert.True(model.Ok, $"{model.Refusal} {model.Detail}");
        var result = new List<Corner[]>();
        foreach (var f in model.Meshes.SelectMany(m => m.Faces))
            for (int t = 0; t < f.Indices.Length; t += 3)
                result.Add(Enumerable.Range(t, 3).Select(i => f.Indices[i]).Select(v => new Corner(
                    new Vector3(f.Positions[v * 3], f.Positions[v * 3 + 1], f.Positions[v * 3 + 2]),
                    new Vector3(f.Normals[v * 3], f.Normals[v * 3 + 1], f.Normals[v * 3 + 2]),
                    new Vector2(f.Uvs[v * 2], f.Uvs[v * 2 + 1]))).ToArray());
        return result;
    }
}
