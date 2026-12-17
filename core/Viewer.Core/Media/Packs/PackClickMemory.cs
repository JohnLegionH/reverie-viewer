// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Core.Media.Packs;

/// <summary>What happens to a face that waits for the video player.</summary>
public enum PackResume { Wait, Start, NoPlayer }

/// <summary>
/// The click on a face with video that the video pack's offer came from. The video starts by itself only while that click still stands: a
/// Not now, a question taken away, a removal or a new session drops it, so a download asked for later from somewhere else starts nothing.
/// </summary>
public sealed class PackClickMemory
{
    /// <summary>The face whose click raised the offer, or waits for the download it asked for.</summary>
    public string? Waiting { get; private set; }

    /// <summary>The pack is there for this face's click: it starts as soon as the video player is ready.</summary>
    public string? Resume { get; private set; }

    public void Clicked(string face) => Waiting = face;

    /// <summary>A click that found the pack already in.</summary>
    public void Ready(string face) => (Waiting, Resume) = (null, face);

    /// <summary>The person answered the offer.</summary>
    public void Answered(bool download)
    {
        if (!download)
            Waiting = null;
    }

    /// <summary>A download ended. True when a click is waiting for it: that face goes on to start.</summary>
    public bool Finished(bool installed)
    {
        var clicked = Waiting;
        Waiting = null;
        if (!installed || clicked is null)
            return false;
        Resume = clicked;
        return true;
    }

    public void Forget() => (Waiting, Resume) = (null, null);

    /// <summary>The face started, or was told it cannot: nothing waits for the player any more.</summary>
    public void Done() => Resume = null;

    /// <summary>
    /// What a face that waits for the player does: it starts when there is one, waits while the helper has not been looked for, and is otherwise
    /// told that there is none. The host makes the player from the helper it has before asking.
    /// </summary>
    public static PackResume Step(bool helperLooked, bool player) =>
        player ? PackResume.Start : helperLooked ? PackResume.NoPlayer : PackResume.Wait;
}
