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
    /// <summary>A removal has stopped the faces and the helper and is waiting for the pack's files to be free.</summary>
    Removing,
}

/// <param name="Version">The installed version, or null.</param>
/// <param name="Bytes">The size of the installed pack's files on disk; 0 when none is installed.</param>
/// <param name="RemoveFailed">The pack is installed and the last removal could not take it away (a file was still in use).</param>
public sealed record VideoPackRowInfo(VideoPackRowState State, string? Version, long Bytes, bool RemoveFailed = false);

/// <summary>What the Preferences row for the video pack shows.</summary>
public static class VideoPackRow
{
    public static VideoPackRowInfo For(PackManifest manifest, PackStore? store, bool downloading, VideoPackRemoveStatus removal = VideoPackRemoveStatus.Idle)
    {
        if (!manifest.ListsAnyPack)
            return new(VideoPackRowState.Hidden, null, 0);
        if (removal == VideoPackRemoveStatus.Removing)
            return new(VideoPackRowState.Removing, null, 0);
        if (store?.Find("video") is { } pack)
            return new(VideoPackRowState.Installed, pack.Version, store.SizeOf(pack), removal == VideoPackRemoveStatus.Failed);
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

public enum VideoPackRemoveStatus
{
    /// <summary>No removal is under way and the last one, if any, worked.</summary>
    Idle,
    /// <summary>The faces and the helper are stopped; the pack's files are not free yet, so the removal tries again on the next frames.</summary>
    Removing,
    /// <summary>The files stayed in use for the whole wait: the pack is still there, whole.</summary>
    Failed,
}

/// <summary>
/// A removal of the video pack that never makes the window wait. The faces and the helper are stopped at once; the helper's files are free a
/// moment after its process ends, so the removal is tried again every <see cref="Interval"/> seconds, from the frame loop, for at most
/// <see cref="Patience"/> seconds. The pack is taken away whole or not at all (<see cref="PackStore.Remove"/>), so a removal that gives up
/// leaves a pack that still works.
/// </summary>
public sealed class VideoPackRemover
{
    public const double Patience = 5.0, Interval = 0.1;
    private Func<bool>? _remove;
    private double _age, _nextTry;

    public VideoPackRemoveStatus Status { get; private set; }

    /// <summary>Stops the faces and the helper and tries to remove the pack; when its files are still in use the removal goes on in <see cref="Poll"/>.</summary>
    public void Begin(Action stopFaces, Action endHelper, Func<bool> removePack)
    {
        (_remove, Status) = (null, VideoPackRemoveStatus.Idle);
        if (VideoPackRemoval.Run(stopFaces, endHelper, removePack))
            return;
        (_remove, _age, _nextTry, Status) = (removePack, 0, Interval, VideoPackRemoveStatus.Removing);
    }

    /// <summary>Every frame: <paramref name="seconds"/> is the time since the last one. True when the removal has just ended, worked or not.</summary>
    public bool Poll(double seconds)
    {
        if (Status != VideoPackRemoveStatus.Removing || _remove is null)
            return false;
        _age += seconds;
        if (_age < _nextTry)
            return false;
        _nextTry = _age + Interval;
        if (_remove())
            (_remove, Status) = (null, VideoPackRemoveStatus.Idle);
        else if (_age >= Patience)
            (_remove, Status) = (null, VideoPackRemoveStatus.Failed);
        else
            return false;
        return true;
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
