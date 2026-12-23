// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Avatars;

namespace Viewer.Core.Building;

/// <summary>What the upload window says about a model's skin: whether it has one, how many different joints its meshes use, and whether
/// the file puts any of them somewhere other than where the avatar has it (joint positions, which are not read into the upload).</summary>
public sealed record ModelRigInfo(bool Rigged, int Joints, bool HasJointPositions)
{
    /// <summary>A joint farther than this from its place, measured against the skin's first joint, is a joint position (metres).</summary>
    public const float JointPositionTolerance = 0.005f;

    /// <summary>The most joint names a message lists before it counts the rest.</summary>
    public const int NamesShown = 5;

    public static ModelRigInfo Of(ImportedModel model, AvatarRig rig)
    {
        var names = new HashSet<string>(StringComparer.Ordinal);
        bool moved = false;
        var rest = new Matrix4x4[rig.NodeCount];
        JointWorlds.Rest(rig, rest);
        foreach (var mesh in model.Meshes)
        {
            if (mesh.Skin is not { } skin) continue;
            Vector3? first = null;
            for (int i = 0; i < skin.JointNames.Count; i++)
            {
                names.Add(skin.JointNames[i]);
                int node = rig.Find(skin.JointNames[i]);
                if (node == AvatarRig.Unknown || i >= skin.InverseBind.Count || !Matrix4x4.Invert(skin.InverseBind[i], out var bound)) continue;
                var away = bound.Translation - JointWorlds.Of(node, rest).Translation;
                first ??= away;
                moved |= Vector3.Distance(away, first.Value) > JointPositionTolerance;
            }
        }
        return new ModelRigInfo(model.Meshes.Any(m => m.Skin is not null), names.Count, moved);
    }

    /// <summary>The first few names, and how many more there are.</summary>
    public static (string Shown, int More) FirstNames(IReadOnlyList<string> names) =>
        (string.Join(", ", names.Take(NamesShown)), Math.Max(0, names.Count - NamesShown));
}
