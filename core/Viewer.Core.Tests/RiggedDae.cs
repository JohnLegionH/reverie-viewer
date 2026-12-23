// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;
using System.Numerics;
using System.Text;

namespace Viewer.Core.Tests;

/// <summary>
/// Generated rigged COLLADA files. Matrices are given here as the viewer holds them (row vectors) and written as COLLADA writes them (column
/// vectors, row by row).
/// </summary>
internal sealed class RiggedDae
{
    public string Up = "Z_UP";
    public float Meter = 1f;
    /// <summary>Transform elements of the node that instances each mesh.</summary>
    public string NodeTransform = "";
    public Matrix4x4? BindShape = Matrix4x4.Identity;
    public List<(string Name, Matrix4x4 InverseBind)> Joints = [];
    /// <summary>The joint source is an IDREF_array of node ids instead of a Name_array of sids.</summary>
    public bool IdRefs;
    /// <summary>What the joint source writes for each joint; the joint's name when null.</summary>
    public Func<string, string>? JointEntry;
    /// <summary>The library of joint nodes, when the file has one.</summary>
    public string JointNodes = "";
    public List<Mesh> Meshes = [];

    /// <summary>Positions, one normal for all, and per material its triangles; per position its (joint index, weight) list.</summary>
    public sealed record Mesh(string Name, Vector3[] Positions, Vector3[] Normals, int[][] Triangles, (int Joint, float Weight)[][] Weights);

    private static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);

    private static string M(Matrix4x4 m)
    {
        var s = new StringBuilder();
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                s.Append(F(m[c, r])).Append(' ');
        return s.ToString().Trim();
    }

    private static string V(IEnumerable<Vector3> v) => string.Join(" ", v.Select(p => $"{F(p.X)} {F(p.Y)} {F(p.Z)}"));

    public byte[] Bytes() => Encoding.UTF8.GetBytes(Text());

    public string Text()
    {
        var geo = new StringBuilder();
        var ctrl = new StringBuilder();
        var nodes = new StringBuilder();
        for (int g = 0; g < Meshes.Count; g++)
        {
            var m = Meshes[g];
            geo.Append($"""
                <geometry id="g{g}" name="{m.Name}"><mesh>
                <source id="g{g}-p"><float_array id="g{g}-pa" count="{m.Positions.Length * 3}">{V(m.Positions)}</float_array><technique_common><accessor source="#g{g}-pa" count="{m.Positions.Length}" stride="3"/></technique_common></source>
                <source id="g{g}-n"><float_array id="g{g}-na" count="{m.Normals.Length * 3}">{V(m.Normals)}</float_array><technique_common><accessor source="#g{g}-na" count="{m.Normals.Length}" stride="3"/></technique_common></source>
                <vertices id="g{g}-v"><input semantic="POSITION" source="#g{g}-p"/></vertices>
                """);
            for (int k = 0; k < m.Triangles.Length; k++)
                geo.Append($"<triangles material=\"m{k}\" count=\"{m.Triangles[k].Length / 3}\"><input semantic=\"VERTEX\" source=\"#g{g}-v\" offset=\"0\"/><input semantic=\"NORMAL\" source=\"#g{g}-n\" offset=\"1\"/><p>" +
                    string.Join(" ", m.Triangles[k].Select(i => $"{i} {(m.Normals.Length == 1 ? 0 : i)}")) + "</p></triangles>");
            geo.Append("</mesh></geometry>");

            var weights = new List<float>();
            var v = new StringBuilder();
            foreach (var list in m.Weights)
                foreach (var (joint, weight) in list)
                {
                    v.Append(joint).Append(' ').Append(weights.Count).Append(' ');
                    weights.Add(weight);
                }
            string entries = string.Join(" ", Joints.Select(j => JointEntry?.Invoke(j.Name) ?? j.Name));
            string array = IdRefs ? "IDREF_array" : "Name_array";
            string shape = BindShape is { } b ? $"<bind_shape_matrix>{M(b)}</bind_shape_matrix>" : "";
            ctrl.Append($"""
                <controller id="c{g}"><skin source="#g{g}">{shape}
                <source id="c{g}-j"><{array} id="c{g}-ja" count="{Joints.Count}">{entries}</{array}><technique_common><accessor source="#c{g}-ja" count="{Joints.Count}" stride="1"/></technique_common></source>
                <source id="c{g}-b"><float_array id="c{g}-ba" count="{Joints.Count * 16}">{string.Join(" ", Joints.Select(j => M(j.InverseBind)))}</float_array><technique_common><accessor source="#c{g}-ba" count="{Joints.Count}" stride="16"/></technique_common></source>
                <source id="c{g}-w"><float_array id="c{g}-wa" count="{weights.Count}">{string.Join(" ", weights.Select(F))}</float_array><technique_common><accessor source="#c{g}-wa" count="{weights.Count}" stride="1"/></technique_common></source>
                <joints><input semantic="JOINT" source="#c{g}-j"/><input semantic="INV_BIND_MATRIX" source="#c{g}-b"/></joints>
                <vertex_weights count="{m.Weights.Length}"><input semantic="JOINT" source="#c{g}-j" offset="0"/><input semantic="WEIGHT" source="#c{g}-w" offset="1"/>
                <vcount>{string.Join(" ", m.Weights.Select(w => w.Length))}</vcount><v>{v.ToString().Trim()}</v></vertex_weights>
                </skin></controller>
                """);
            string bound = string.Concat(Enumerable.Range(0, m.Triangles.Length).Select(k => $"<instance_material symbol=\"m{k}\" target=\"#mat{k}\"/>"));
            nodes.Append($"<node id=\"n{g}\" name=\"{m.Name}\">{NodeTransform}<instance_controller url=\"#c{g}\"><bind_material><technique_common>{bound}</technique_common></bind_material></instance_controller></node>");
        }
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <COLLADA xmlns="http://www.collada.org/2005/11/COLLADASchema" version="1.4.1">
            <asset><unit meter="{F(Meter)}"/><up_axis>{Up}</up_axis></asset>
            <library_materials><material id="mat0" name="first"/><material id="mat1" name="second"/></library_materials>
            <library_geometries>{geo}</library_geometries>
            <library_controllers>{ctrl}</library_controllers>
            <library_visual_scenes><visual_scene id="scene">{JointNodes}{nodes}</visual_scene></library_visual_scenes>
            <scene><instance_visual_scene url="#scene"/></scene>
            </COLLADA>
            """;
    }
}
