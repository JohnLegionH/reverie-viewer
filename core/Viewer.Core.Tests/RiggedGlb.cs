// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;

namespace Viewer.Core.Tests;

/// <summary>
/// Generated rigged glTF files (.glb). Positions, joint places and transforms are given in the viewer's axes (z up) and written in glTF's
/// (y up). Every joint is a child of one armature node unless it names another joint as its parent.
/// </summary>
internal sealed class RiggedGlb
{
    public sealed record Joint(string Name, Vector3 At, Quaternion? Turn = null, string? Parent = null);

    public sealed record Mesh(string Name, Vector3[] Positions, int[][] Triangles, (int Joint, float Weight)[][] Weights);

    public List<Joint> Joints = [];
    public List<Mesh> Meshes = [];
    /// <summary>The joint indices are 16-bit, and the weights 8 or 16-bit normalised (5121, 5123) or floats (5126).</summary>
    public bool ShortJoints;
    public int WeightType = 5126;
    public bool InverseBinds = true;
    /// <summary>The armature node's transform and each mesh node's, as glTF holds them (row vectors, glTF axes).</summary>
    public Matrix4x4 Armature = Matrix4x4.Identity, MeshNode = Matrix4x4.Identity;
    /// <summary>A change to the JSON before it is written, for damaged and hostile files.</summary>
    public Action<JsonObject>? Change;

    public static Vector3 FromViewer(Vector3 v) => new(v.X, v.Z, -v.Y);

    /// <summary>A joint's rest transform in glTF's axes, without the armature.</summary>
    private static Matrix4x4 Global(Joint j) => Matrix4x4.CreateFromQuaternion(j.Turn ?? Quaternion.Identity) * Matrix4x4.CreateTranslation(FromViewer(j.At));

    private static JsonArray Numbers(Matrix4x4 m)
    {
        var a = new JsonArray();
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                a.Add(m[r, c]);
        return a;
    }

    private readonly MemoryStream _bin = new();
    private readonly JsonArray _views = [], _accessors = [];

    private int Accessor(byte[] data, int type, int count, string shape, bool normalized = false)
    {
        while (_bin.Length % 4 != 0) _bin.WriteByte(0);
        _views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = (int)_bin.Length, ["byteLength"] = data.Length });
        _bin.Write(data);
        var a = new JsonObject { ["bufferView"] = _views.Count - 1, ["componentType"] = type, ["count"] = count, ["type"] = shape };
        if (normalized) a["normalized"] = true;
        _accessors.Add(a);
        return _accessors.Count - 1;
    }

    private static byte[] Floats(IEnumerable<float> v) => v.SelectMany(BitConverter.GetBytes).ToArray();

    public JsonObject Document(out byte[] binary)
    {
        _bin.SetLength(0);
        _views.Clear();
        _accessors.Clear();
        var nodes = new JsonArray();
        var armatureChildren = new JsonArray();
        var armature = new JsonObject { ["name"] = "Armature", ["matrix"] = Numbers(Armature), ["children"] = armatureChildren };
        nodes.Add(armature);
        for (int i = 0; i < Joints.Count; i++)
        {
            var j = Joints[i];
            var local = Global(j);
            if (j.Parent is { } p)
            {
                Matrix4x4.Invert(Global(Joints.First(x => x.Name == p)), out var inverse);
                local *= inverse;
            }
            nodes.Add(new JsonObject { ["name"] = j.Name, ["matrix"] = Numbers(local) });
        }
        for (int i = 0; i < Joints.Count; i++)
        {
            if (Joints[i].Parent is not { } p) { armatureChildren.Add(i + 1); continue; }
            var parent = (JsonObject)nodes[1 + Joints.FindIndex(x => x.Name == p)]!;
            if (parent["children"] is not JsonArray c) parent["children"] = c = [];
            c.Add(i + 1);
        }

        var skin = new JsonObject { ["joints"] = new JsonArray(Enumerable.Range(1, Joints.Count).Select(i => (JsonNode)i).ToArray()) };
        if (InverseBinds)
        {
            var bytes = Floats(Joints.SelectMany(j =>
            {
                Matrix4x4.Invert(Global(j) * Armature, out var inverse);
                return Numbers(inverse).Select(n => (float)n!.GetValue<float>());
            }));
            skin["inverseBindMatrices"] = Accessor(bytes, 5126, Joints.Count, "MAT4");
        }

        var meshes = new JsonArray();
        foreach (var m in Meshes)
        {
            int n = m.Positions.Length;
            int position = Accessor(Floats(m.Positions.Select(FromViewer).SelectMany(p => new[] { p.X, p.Y, p.Z })), 5126, n, "VEC3");
            var joints = new List<byte>();
            var weights = new List<byte>();
            for (int v = 0; v < n; v++)
                for (int k = 0; k < 4; k++)
                {
                    var (joint, weight) = v < m.Weights.Length && k < m.Weights[v].Length ? m.Weights[v][k] : (0, 0f);
                    if (ShortJoints) joints.AddRange(BitConverter.GetBytes((ushort)joint)); else joints.Add((byte)joint);
                    if (WeightType == 5121) weights.Add((byte)Math.Round(weight * 255));
                    else if (WeightType == 5123) weights.AddRange(BitConverter.GetBytes((ushort)Math.Round(weight * 65535)));
                    else weights.AddRange(BitConverter.GetBytes(weight));
                }
            int j0 = Accessor(joints.ToArray(), ShortJoints ? 5123 : 5121, n, "VEC4");
            int w0 = Accessor(weights.ToArray(), WeightType, n, "VEC4", WeightType != 5126);
            var primitives = new JsonArray();
            for (int t = 0; t < m.Triangles.Length; t++)
            {
                int indices = Accessor(m.Triangles[t].SelectMany(i => BitConverter.GetBytes((ushort)i)).ToArray(), 5123, m.Triangles[t].Length, "SCALAR");
                primitives.Add(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = position, ["JOINTS_0"] = j0, ["WEIGHTS_0"] = w0 },
                    ["indices"] = indices,
                    ["material"] = t,
                });
            }
            meshes.Add(new JsonObject { ["name"] = m.Name, ["primitives"] = primitives });
            nodes.Add(new JsonObject { ["name"] = m.Name, ["mesh"] = meshes.Count - 1, ["skin"] = 0, ["matrix"] = Numbers(MeshNode) });
            armatureChildren.Add(nodes.Count - 1);
        }
        binary = _bin.ToArray();
        return new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = nodes,
            ["skins"] = new JsonArray(skin),
            ["meshes"] = meshes,
            ["materials"] = new JsonArray(new JsonObject { ["name"] = "first" }, new JsonObject { ["name"] = "second" }),
            ["accessors"] = _accessors.DeepClone(),
            ["bufferViews"] = _views.DeepClone(),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = binary.Length }),
        };
    }

    public static byte[] Glb(string json, byte[] binary)
    {
        var j = Encoding.UTF8.GetBytes(json);
        j = [.. j, .. Enumerable.Repeat((byte)' ', (4 - j.Length % 4) % 4)];
        byte[] b = [.. binary, .. new byte[(4 - binary.Length % 4) % 4]];
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        w.Write(0x46546C67u); w.Write(2u); w.Write(12 + 8 + j.Length + 8 + b.Length);
        w.Write(j.Length); w.Write(0x4E4F534Au); w.Write(j);
        w.Write(b.Length); w.Write(0x004E4942u); w.Write(b);
        return ms.ToArray();
    }

    public byte[] Bytes()
    {
        var doc = Document(out var binary);
        Change?.Invoke(doc);
        return Glb(doc.ToJsonString(), binary);
    }
}
