// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media.Packs;

/// <summary>What a click on a face with video does while the video pack is not there.</summary>
public enum VideoPackStep
{
    /// <summary>Nothing: the manifest lists no video pack at all, or the pack is there. No offer, no hint, no message.</summary>
    None,
    /// <summary>The manifest has a video pack for this system: the face says video needs a one-time download, and a click offers it.</summary>
    Offer,
    /// <summary>The manifest has video packs for other systems only: a click says video is not available on this system yet.</summary>
    NotAvailable,
}

public static class VideoPackPrompt
{
    public static VideoPackStep For(PackManifest manifest, bool videoReady) =>
        videoReady ? VideoPackStep.None
        : manifest.Offer("video") is not null ? VideoPackStep.Offer
        : manifest.ListsOtherSystemsFor("video") ? VideoPackStep.NotAvailable
        : VideoPackStep.None;
}

/// <summary>What is kept about the answers to an offer: for the session only. A no is forgotten when the person logs in again.</summary>
public sealed class SessionPackAnswers : IPackAnswers
{
    private readonly HashSet<string> _refused = new(StringComparer.Ordinal);
    public bool IsRefused(string id) => _refused.Contains(id);
    public void SetRefused(string id, bool refused)
    {
        if (refused)
            _refused.Add(id);
        else
            _refused.Remove(id);
    }
    public void Clear() => _refused.Clear();
}

/// <summary>The words that say how a download ended.</summary>
public static class PackWords
{
    /// <summary>"added", "mismatch" (what came down was not the file the list names: its size or hash differed) or "failed" (anything else).</summary>
    public static string Outcome(PackInstallResult result) => result switch
    {
        PackInstallResult.Installed => "added",
        PackInstallResult.WrongSize or PackInstallResult.WrongHash => "mismatch",
        _ => "failed",
    };
}
