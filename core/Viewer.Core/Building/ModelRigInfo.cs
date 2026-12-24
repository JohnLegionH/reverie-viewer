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

    /// <summary>The most warnings a window lists before it counts the rest, and the most characters of one warning's detail: a file
    /// decides how many meshes it has and what they are called.</summary>
    public const int WarningsShown = 50, WarningDetailShown = 200;

    /// <summary>The warnings a window lists, each with its detail cut to a length that can be read, and how many more there are.</summary>
    public static (IReadOnlyList<(string Key, string Detail)> Shown, int More) WarningLines(IReadOnlyList<(string Key, string? Detail)> warnings) =>
        (warnings.Take(WarningsShown).Select(w => (w.Key, Cut(w.Detail ?? ""))).ToArray(), Math.Max(0, warnings.Count - WarningsShown));

    /// <summary>The most characters of one joint name that are shown.</summary>
    private const int NameShown = 64;

    /// <summary>Text from a file, short enough to lay out: names in a model file have no length limit of their own.</summary>
    internal static string Cut(string text, int most = WarningDetailShown) => text.Length <= most ? text
        : text[..(char.IsHighSurrogate(text[most - 1]) ? most - 1 : most)] + "\u2026";

    /// <summary>The most meshes the avatar view builds: a linkset's worth.</summary>
    public const int PiecesShown = 256;

    public static bool TooManyForAvatarView(ImportedModel model) => model.Meshes.Count(m => m.Skin is not null) > PiecesShown;

    /// <summary>The first few names, and how many more there are.</summary>
    public static (string Shown, int More) FirstNames(IReadOnlyList<string> names) =>
        (string.Join(", ", names.Take(NamesShown).Select(n => Cut(n, NameShown))), Math.Max(0, names.Count - NamesShown));
}

/// <summary>Why the upload window's Upload button is off.</summary>
public static class ModelUploadButton
{
    /// <summary>The string-table key of the reason Upload is off, or null while it can be pressed.</summary>
    /// <param name="models">The files shown.</param>
    /// <param name="readable">Those of them that were read.</param>
    /// <param name="priced">Those the grid has stated a fee for.</param>
    public static string? OffReason(int models, int readable, bool sending, bool done, bool noService, bool noPermission, bool feesKnown, int priced) =>
        models == 0 ? "model.off.empty"
        : sending ? "model.off.sending"
        : done ? "model.off.done"
        : readable == 0 ? "model.none"
        : noPermission ? ModelRefusals.NoPermission
        : noService ? "upload.cost.no_service"
        : !feesKnown ? "model.fee.checking"
        : priced == 0 ? "model.off.refused"
        : null;
}
