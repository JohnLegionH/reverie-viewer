// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Avatars;
using Viewer.Core.Meshing;

namespace Viewer.Core.Building;

/// <summary>
/// The skin of a rigged mesh to upload: the joints it binds to, in the order the vertex joint indices refer to, one inverse bind matrix per joint,
/// and the bind shape matrix. Row-vector convention, as <see cref="MeshSkinBlock"/>: p * BindShape * InverseBind[j] * world(j), with p a position as
/// the mesh's faces hold it, is the posed position in the viewer's axes and metres. A reader that converted axes or units or applied a node's
/// transform to the positions gives the matrices to match (<see cref="DaeReader"/>, <see cref="GltfSkinMatrices"/>).
/// The last three values are the optional joint position overrides of the mesh format, written only when the alternate matrices are given.
/// </summary>
public sealed record ModelSkin(IReadOnlyList<string> JointNames, IReadOnlyList<Matrix4x4> InverseBind, Matrix4x4 BindShape)
{
    public IReadOnlyList<Matrix4x4> AlternateInverseBind { get; init; } = [];
    public float PelvisOffset { get; init; }
    public bool LockScaleIfJointPosition { get; init; }
    /// <summary>Where the positions go when the mesh is uploaded without its skin, when that is not where the bind shape puts them.</summary>
    public Matrix4x4? Plain { get; init; }
}

/// <summary>A face's weights: <see cref="PerVertex"/> slots per vertex (joint index into the skin's names, weight; an unused slot is 0, 0).
/// A vertex's weights add up to 1, or are all 0 when the model gave it none.</summary>
public sealed record ModelWeights(byte[] Joints, float[] Weights)
{
    public const int PerVertex = 4;

    public int Vertices => Weights.Length / PerVertex;

    /// <summary>The vertices without any weight. They are reported, never given one.</summary>
    public IReadOnlyList<int> Unweighted =>
        Enumerable.Range(0, Vertices).Where(v => !(Weights[v * 4] > 0 || Weights[v * 4 + 1] > 0 || Weights[v * 4 + 2] > 0 || Weights[v * 4 + 3] > 0)).ToArray();

    /// <summary>
    /// From each vertex's influences as a model file lists them: those that are no weight (zero, negative, not a number) or name no joint (a
    /// negative index, COLLADA's binding to the bind shape) are left out; of more than four the four largest stay; what stays is made to add up to 1,
    /// as the official viewer's importers do (lldaeloader.cpp and llgltfloader.cpp; behaviour only). A joint index over 255 becomes 255, which
    /// <see cref="ModelSkins.Check"/> refuses since a skin has at most <see cref="ModelSkins.MaxJoints"/> joints.
    /// </summary>
    public static ModelWeights From(IReadOnlyList<IReadOnlyList<(int Joint, float Weight)>> vertices)
    {
        var joints = new byte[vertices.Count * PerVertex];
        var weights = new float[vertices.Count * PerVertex];
        for (int v = 0; v < vertices.Count; v++)
        {
            var kept = vertices[v].Where(i => i.Joint >= 0 && i.Weight > 0 && float.IsFinite(i.Weight)).ToList();
            if (kept.Count > PerVertex)
                kept = kept.OrderByDescending(i => i.Weight).Take(PerVertex).ToList();
            double sum = kept.Sum(i => (double)i.Weight);
            for (int k = 0; k < kept.Count; k++)
            {
                joints[v * PerVertex + k] = (byte)Math.Min(kept[k].Joint, byte.MaxValue);
                weights[v * PerVertex + k] = (float)(kept[k].Weight / sum);
            }
        }
        return new ModelWeights(joints, weights);
    }
}

/// <summary>Matching a skin's joint names to the avatar skeleton, and the limits a rigged mesh meets before upload.</summary>
public static class ModelSkins
{
    /// <summary>The most joints one mesh may use (the official viewer's LL_MAX_JOINTS_PER_MESH_OBJECT, llcharacter/lljoint.h).</summary>
    public const int MaxJoints = MeshSkinBlock.MaxJoints;

    /// <summary>
    /// The skin with each joint name the skeleton accepts written as the skeleton's own, and the names it does not accept, as the file has them.
    /// Accepted, as the official viewer's importers accept them (LLAvatarAppearance::getJointAliases and LLModelPreview::getJointAliases;
    /// behaviour only): bone names and their aliases from avatar_skeleton.xml, collision volume names (fitted mesh), attachment point names, and
    /// those with underscores for spaces. Names are compared as written (case matters); mRoot is not a joint a mesh binds to.
    /// </summary>
    public static (ModelSkin Skin, IReadOnlyList<string> Unknown) Match(ModelSkin skin, AvatarRig rig)
    {
        var names = new string[skin.JointNames.Count];
        var unknown = new List<string>();
        for (int i = 0; i < names.Length; i++)
        {
            int node = rig.Find(skin.JointNames[i]);
            names[i] = node >= 0 ? rig.NodeName(node) : skin.JointNames[i];
            if (node < 0) unknown.Add(skin.JointNames[i]);
        }
        return (skin with { JointNames = names }, unknown);
    }

    /// <summary>Why a rigged mesh cannot be uploaded (a string-table key and a detail), or null; always null for a mesh without a skin. Joint names
    /// are checked only when the skeleton is given. The face and vertex limits are those of every model (<see cref="ModelImport.Validate"/>).</summary>
    public static (string Key, string? Detail)? Check(ModelMesh mesh, AvatarRig? rig = null)
    {
        if (mesh.Skin is not { } skin)
            return null;
        int joints = skin.JointNames.Count;
        if (joints == 0 || skin.InverseBind.Count != joints || (skin.AlternateInverseBind.Count != 0 && skin.AlternateInverseBind.Count != joints)
            || !float.IsFinite(skin.PelvisOffset) || !Finite(skin.BindShape) || !skin.InverseBind.All(Finite) || !skin.AlternateInverseBind.All(Finite))
            return (ModelRefusals.SkinInvalid, mesh.Name);
        if (joints > MaxJoints)
            return (ModelRefusals.SkinTooManyJoints, $"{mesh.Name}: {joints} ({MaxJoints})");
        if (rig is not null && Match(skin, rig).Unknown is { Count: > 0 } unknown)
            return (ModelRefusals.SkinUnknownJoints, // each name is cut before they are put together: a file may list one huge name a hundred times
            $"{mesh.Name}: {string.Join(", ", unknown.Take(8).Select(n => ModelRigInfo.Cut(n, 64)))}");
        int unweighted = 0;
        foreach (var f in mesh.Faces)
        {
            if (f.Weights is not { } w) { unweighted += f.Vertices; continue; }
            if (w.Vertices != f.Vertices || w.Joints.Length != w.Weights.Length)
                return (ModelRefusals.SkinInvalid, mesh.Name);
            for (int i = 0; i < w.Weights.Length; i++)
                if (w.Weights[i] > 0 && w.Joints[i] >= joints)
                    return (ModelRefusals.SkinInvalid, mesh.Name);
        }
        // finite matrices and positions can still multiply past what a float holds, and into a view or an upload
        foreach (var f in mesh.Faces)
            for (int i = 0; i + 2 < f.Positions.Length; i += 3)
            {
                var p = new Vector3(f.Positions[i], f.Positions[i + 1], f.Positions[i + 2]);
                if (!Measurable(p) || !Measurable(Vector3.Transform(p, skin.BindShape)) || !Measurable(Vector3.Transform(p, skin.Plain ?? skin.BindShape)))
                    return (ModelRefusals.SkinInvalid, mesh.Name);
            }
        // a vertex without a weight is warned about (<see cref="Warnings"/>); a face that was given none at all cannot be written
        return unweighted > 0 ? (ModelRefusals.SkinUnweighted, $"{mesh.Name}: {unweighted}") : null;
    }

    /// <summary>A worn mesh longer than this in its longest direction, or shorter than <see cref="SmallestWorn"/>, is far from the avatar's size
    /// (metres): matrices written in centimetres or the like.</summary>
    public const float LargestWorn = 5f, SmallestWorn = 0.01f;

    /// <summary>What to tell the user about rigged meshes that are read all the same: vertices without a weight (kept empty, as the official
    /// viewer's .dae importer keeps them, which wears them on the skin's first joint) and a mesh worn far larger or smaller than the avatar.</summary>
    public static IEnumerable<(string Key, string? Detail)> Warnings(IReadOnlyList<ModelMesh> meshes, AvatarRig rig)
    {
        var rest = new Matrix4x4[rig.NodeCount];
        JointWorlds.Rest(rig, rest);
        foreach (var mesh in meshes)
        {
            if (mesh.Skin is not { } skin) continue;
            int unweighted = mesh.Faces.Sum(f => f.Weights?.Unweighted.Count ?? 0);
            if (unweighted > 0)
                yield return (ModelWarnings.SkinUnweightedFirstJoint, $"{mesh.Name}: {unweighted}");
            // where the rest pose puts each vertex
            var bound = skin.JointNames.Select((n, j) => skin.BindShape * skin.InverseBind[j] * JointWorlds.Of(rig.Find(n), rest)).ToArray();
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            foreach (var f in mesh.Faces)
            {
                if (f.Weights is not { } w) continue;
                for (int v = 0; v < f.Vertices; v++)
                {
                    var p = new Vector3(f.Positions[v * 3], f.Positions[v * 3 + 1], f.Positions[v * 3 + 2]);
                    var worn = Vector3.Zero;
                    float sum = 0;
                    for (int i = v * 4; i < v * 4 + 4; i++)
                        if (w.Weights[i] > 0) { worn += Vector3.Transform(p, bound[w.Joints[i]]) * w.Weights[i]; sum += w.Weights[i]; }
                    worn = sum > 0 ? worn / sum : Vector3.Transform(p, bound[0]);
                    min = Vector3.Min(min, worn); max = Vector3.Max(max, worn);
                }
            }
            var size = max - min;
            float longest = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
            if (longest > LargestWorn || !float.IsFinite(longest))
                yield return (ModelWarnings.SkinWornLarge, $"{mesh.Name}: {longest.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} m");
            else if (longest >= 0 && longest < SmallestWorn)
                yield return (ModelWarnings.SkinWornSmall, $"{mesh.Name}: {(longest * 1000).ToString("0.#", System.Globalization.CultureInfo.InvariantCulture)} mm");
        }
    }

    /// <summary>
    /// The skin for positions that were scaled by <paramref name="scale"/>, centred on <paramref name="centre"/> and divided by
    /// <paramref name="size"/>: the bind shape first takes a stored position back to where the model had it. So a worn mesh has the model's own
    /// size and place whatever the upload scale, which sizes only the object; the official viewer does the same (lldaeloader.cpp multiplies the
    /// normalisation into the bind shape, llmodelpreview.cpp applies the import scale to the instance alone; behaviour only).
    /// </summary>
    public static ModelSkin Normalised(ModelSkin skin, Vector3 size, Vector3 centre, float scale) =>
        skin with { BindShape = Matrix4x4.CreateScale(size / scale) * Matrix4x4.CreateTranslation(centre / scale) * skin.BindShape };

    /// <summary>Farther out than any model (metres, or a file's own units): past it a position is damage.</summary>
    private const float Farthest = 1e7f;

    private static bool Measurable(Vector3 p) => MathF.Abs(p.X) <= Farthest && MathF.Abs(p.Y) <= Farthest && MathF.Abs(p.Z) <= Farthest;

    /// <summary>A rigged mesh as a plain one, for an upload without skin weights, and no skin: positions and normals where
    /// <see cref="ModelSkin.Plain"/> puts them, or without it where the bind shape does. A .dae sets it to the placement the file would have
    /// without its skin (node, unit and up axis, the bind shape unused), as the official viewer places it (lldaeloader.cpp; behaviour only).
    /// A matrix that mirrors turns the triangles round, so they are wound the other way. An unrigged mesh is returned as it is.</summary>
    public static ModelMesh Unrigged(ModelMesh mesh)
    {
        if (mesh.Skin is not { } skin)
            return mesh;
        var bind = skin.Plain ?? skin.BindShape;
        var forNormals = Matrix4x4.Invert(bind, out var inverse) ? Matrix4x4.Transpose(inverse) : Matrix4x4.Identity;
        bool mirrored = bind.GetDeterminant() < 0;
        var faces = mesh.Faces.Select(f =>
        {
            var positions = new float[f.Positions.Length];
            var normals = new float[f.Normals.Length];
            for (int i = 0; i + 2 < positions.Length; i += 3)
            {
                var p = Vector3.Transform(new Vector3(f.Positions[i], f.Positions[i + 1], f.Positions[i + 2]), bind);
                positions[i] = p.X; positions[i + 1] = p.Y; positions[i + 2] = p.Z;
            }
            for (int i = 0; i + 2 < normals.Length; i += 3)
            {
                var n = Vector3.TransformNormal(new Vector3(f.Normals[i], f.Normals[i + 1], f.Normals[i + 2]), forNormals);
                float length = n.Length();
                n = length > 0 && float.IsFinite(length) ? n / length : Vector3.Zero;
                normals[i] = n.X; normals[i + 1] = n.Y; normals[i + 2] = n.Z;
            }
            var indices = (int[])f.Indices.Clone();
            if (mirrored)
                for (int t = 0; t + 2 < indices.Length; t += 3)
                    (indices[t + 1], indices[t + 2]) = (indices[t + 2], indices[t + 1]);
            return f with { Positions = positions, Normals = normals, Indices = indices, Weights = null };
        }).ToArray();
        return new ModelMesh(mesh.Name, faces);
    }

    private static bool Finite(Matrix4x4 m)
    {
        for (int r = 0; r < 4; r++)
            for (int c = 0; c < 4; c++)
                if (!float.IsFinite(m[r, c])) return false;
        return true;
    }
}
