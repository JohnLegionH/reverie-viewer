// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Avatars;

namespace Viewer.Core.Building;

/// <summary>A glTF skin turned into the viewer's terms: each joint's node on the avatar skeleton (or what the file calls it) and its inverse bind
/// matrix, and the turn that the file's positions, normals and skin share.</summary>
internal sealed record GltfSkin(string[] Names, bool[] Known, Matrix4x4[] InverseBind);

/// <summary>
/// The matrices of a glTF skin as the official viewer makes them (llgltfloader.cpp, LLGLTFLoader::populateJointsFromSkin, buildOverrideMatrix,
/// computeGltfToViewerSkeletonTransform and checkForXYrotation; behaviour only, no code copied). The positions of a skinned mesh are turned from
/// y up to z up with their node's whole transform; the bind shape is the identity. A joint the avatar skeleton has keeps only its place (and a
/// collision volume the skeleton's scale and turn): the joint's own rotation in the file drops out, so a skeleton with turned bones binds as the
/// avatar's does. One difference from the official viewer: it leaves out a collision volume's turn, which wears a mesh bound to a turned volume
/// (PELVIS, 8 degrees) off the body by centimetres and unlike the same mesh read from a .dae. Matrices are row vectors, as System.Numerics reads glTF's column-major numbers.
/// </summary>
internal static class GltfSkinMatrices
{
    /// <summary>glTF's y up to the viewer's z up: (x, y, z) to (x, -z, y).</summary>
    public static readonly Matrix4x4 ZUp = new(1, 0, 0, 0, 0, 0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1);

    /// <summary>A quarter turn about up, (x, y, z) to (-y, x, z), which the official viewer adds for a model whose shoulders show it turned.</summary>
    public static readonly Matrix4x4 Quarter = new(0, 1, 0, 0, -1, 0, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1);

    /// <summary>Whether both shoulders' inverse bind matrices against their rest transforms leave nothing near the diagonal.</summary>
    public static bool Turned(string[] names, Matrix4x4[] rest, Matrix4x4[]? inverseBind)
    {
        if (inverseBind is null) return false;
        int found = 0;
        for (int i = 0; i < names.Length; i++)
        {
            if (names[i] is not ("mShoulderLeft" or "mShoulderRight")) continue;
            if (!Matrix4x4.Invert(rest[i], out var back)) return false;
            var m = inverseBind[i] * back;
            if (!(MathF.Abs(m.M11) < 0.5f && MathF.Abs(m.M22) < 0.5f && MathF.Abs(m.M33) < 0.5f)) return false;
            found++;
        }
        return found == 2;
    }

    /// <summary>Joint <paramref name="node"/>'s inverse bind matrix for positions turned into the viewer's axes. <paramref name="rest"/> is the
    /// joint's rest transform in the file, <paramref name="given"/> the file's inverse bind matrix or null.</summary>
    public static Matrix4x4 InverseBind(AvatarRig rig, int node, Matrix4x4 rest, Matrix4x4? given, bool turned)
    {
        Matrix4x4.Invert(ZUp, out var back);
        // a name the skeleton's bones and volumes do not hold keeps the file's matrix, in the turned axes
        if (node < 0 || rig.IsAttachmentPoint(node))
            return given is { } g ? back * g : Matrix4x4.Identity;
        var at = (rest * ZUp * (turned ? Quarter : Matrix4x4.Identity)).Translation;
        var place = Matrix4x4.CreateScale(rig.DefaultScale[node]) * Matrix4x4.CreateFromQuaternion(rig.DefaultRotation[node]) * Matrix4x4.CreateTranslation(at);
        if (!Matrix4x4.Invert(place, out var inverse)) return new Matrix4x4(float.NaN, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);
        return given is { } matrix ? inverse * rest * matrix : inverse * rest * ZUp;
    }
}
