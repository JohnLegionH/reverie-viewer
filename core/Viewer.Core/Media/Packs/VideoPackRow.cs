// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media.Packs;

public enum VideoPackRowState
{
    /// <summary>The list names no video pack for any system: no row.</summary>
    Hidden,
    /// <summary>The list names a video pack for other systems only.</summary>
    NotAvailableHere,
    NotInstalled,
    Downloading,
    Installed,
}

/// <param name="Version">The installed version, or null.</param>
/// <param name="Bytes">The size of the installed pack's files on disk; 0 when none is installed.</param>
public sealed record VideoPackRowInfo(VideoPackRowState State, string? Version, long Bytes);

/// <summary>What the Preferences row for the video pack shows.</summary>
public static class VideoPackRow
{
    public static VideoPackRowInfo For(PackManifest manifest, PackStore? store, bool downloading)
    {
        if (!manifest.ListsAnyPack)
            return new(VideoPackRowState.Hidden, null, 0);
        if (store?.Find("video") is { } pack)
            return new(VideoPackRowState.Installed, pack.Version, store.SizeOf(pack));
        if (downloading)
            return new(VideoPackRowState.Downloading, null, 0);
        return new(manifest.Offer("video") is null ? VideoPackRowState.NotAvailableHere : VideoPackRowState.NotInstalled, null, 0);
    }
}

/// <summary>Removing the video pack: what holds its files is stopped first, because the helper keeps the engine's library open (Windows cannot remove it then).</summary>
public static class VideoPackRemoval
{
    /// <summary>Stops every playing face, then the helper, then removes the pack. A step that throws stops the rest: the pack stays.</summary>
    public static bool Run(Action stopFaces, Action endHelper, Func<bool> removePack)
    {
        stopFaces();
        endHelper();
        return removePack();
    }
}

/// <summary>A pack's download size written for a person: whole megabytes, rounded up, the number and unit kept on one line.</summary>
public static class PackSize
{
    /// <summary>Between the number and its unit: a no-break space with a word joiner on each side, so no line break is allowed there.</summary>
    public const string Joiner = "⁠ ⁠";

    public static string Text(long bytes) =>
        Math.Max(1, (bytes + 999_999) / 1_000_000).ToString(System.Globalization.CultureInfo.CurrentCulture) + Joiner + "MB";
}
