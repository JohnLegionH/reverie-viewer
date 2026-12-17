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

/// <summary>What a click on a face with video does while the video pack is not there.</summary>
public enum VideoPackClick
{
    /// <summary>Nothing: no note, no offer.</summary>
    None,
    /// <summary>The offer to download the pack is raised.</summary>
    Offer,
    /// <summary>The note that video is not available on this system yet.</summary>
    NotAvailable,
}

/// <summary>What a face with video shows and does while the video pack is not there: the note beside the pointer and what a click does.</summary>
public readonly record struct VideoPackFaceResponse(bool Hint, VideoPackClick Click)
{
    /// <summary>No hint, no offer and no message.</summary>
    public static VideoPackFaceResponse Nothing => new(false, VideoPackClick.None);
}

public static class VideoPackPrompt
{
    public static VideoPackStep For(PackManifest manifest, bool videoReady) =>
        videoReady ? VideoPackStep.None
        : manifest.Offer("video") is not null ? VideoPackStep.Offer
        : manifest.ListsOtherSystemsFor("video") ? VideoPackStep.NotAvailable
        : VideoPackStep.None;

    /// <summary>
    /// The one place that decides what hovering over, and clicking, a face with video does while the pack is not there. With no pack entry in the
    /// list it is <see cref="VideoPackFaceResponse.Nothing"/>, however the host asks: no offer, no hint
    /// and no message. The same while the pack is being removed: it still looks installed then, and a click must not start the helper again,
    /// which would keep the removal from finishing.
    /// </summary>
    public static VideoPackFaceResponse Respond(PackManifest manifest, bool videoReady, bool faceHasVideo, bool removing = false)
    {
        if (!faceHasVideo || removing)
            return VideoPackFaceResponse.Nothing;
        return For(manifest, videoReady) switch
        {
            VideoPackStep.Offer => new VideoPackFaceResponse(true, VideoPackClick.Offer),
            VideoPackStep.NotAvailable => new VideoPackFaceResponse(false, VideoPackClick.NotAvailable),
            _ => VideoPackFaceResponse.Nothing,
        };
    }

    /// <summary>
    /// Makes what the offers need, or nothing: with no pack in the list there is no store, no offers and no folder (<paramref name="packsFolder"/>
    /// is not even called), as before any offer existed. Returns null then.
    /// </summary>
    public static PackOffers? Open(PackManifest manifest, Func<string> packsFolder, bool allowLoopbackHttp, IPackAnswers answers, IPackAsker asker, out PackStore? store)
    {
        store = null;
        if (!manifest.ListsAnyPack)
            return null;
        store = new PackStore(packsFolder(), allowLoopbackHttp);
        return new PackOffers(manifest, store, answers, asker);
    }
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
