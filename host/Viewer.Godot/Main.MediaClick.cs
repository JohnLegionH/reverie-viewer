// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Linq;
using Godot;
using Viewer.Core.Diagnostics;
using Viewer.Core.Interaction;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Packs;
using Viewer.Core.Media.Video;
using Viewer.Shell.Sound;

namespace Viewer.Godot;

/// <summary>
/// A face with media waits for the person's click (see <see cref="FaceStarts"/>). A click on such a face starts its media, or stops it while it
/// plays; hovering over it says so. The click goes on as any click does (a touch still reaches the object's script), and with the Build tools
/// open a click only selects: it never starts or stops media. It exists only where a video pack is there (see <c>EnsureVideo</c>). Where the
/// viewer's built-in list names a video pack for this system and it is not there yet, a face with video says so when the pointer is over it,
/// and a click raises the offer to download it (see <c>Main.MediaPacks.cs</c>); where the list names packs for other systems only, a click says
/// video is not available on this system yet; with no pack listed at all, nothing here is shown or said.
/// </summary>
public partial class Main
{
    private MediaHint? _mediaHint;
    private bool _mediaHovered;
    private readonly System.Collections.Generic.Queue<(string Key, int Faces)> _mediaNotes = new();

    /// <summary>The key of the face with playable media under a pick, or null (nothing there, no video pack, or the Build tools are open).</summary>
    private string? MediaFaceAt(PickResult pick)
    {
        if (_media is not { Video: not null } || _interactFor is not { } session || _edit is { BuildMode: true } || pick is not { Kind: PickKind.Object, Hit: { } hit })
            return null;
        return VideoWants.PlayableFaceKey(session.ObjectsWithMedia(), hit.FullId, hit.Face);
    }

    /// <summary>
    /// The key of the face with video under a pick while the video pack is not there, with what core says hovering and clicking it do; null when
    /// there is nothing to say or do (no pack is listed, or no face with video is there).
    /// </summary>
    private (string Key, VideoPackFaceResponse Response)? PackFaceAt(PickResult pick)
    {
        if (_media is { Video: not null } || _interactFor is not { } session || _edit is { BuildMode: true } || pick is not { Kind: PickKind.Object, Hit: { } hit })
            return null;
        string? key = VideoWants.PlayableFaceKey(session.ObjectsWithMedia(), hit.FullId, hit.Face);
        var response = PackResponse(faceHasVideo: key is not null);
        return key is null || response == VideoPackFaceResponse.Nothing ? null : (key, response);
    }

    /// <summary>What a face with video does while the pack is not there: core's rule, which says nothing when the built-in list names no pack.</summary>
    private VideoPackFaceResponse PackResponse(bool faceHasVideo)
    {
        if (!_packsLooked)
            LookForPacks();
        return VideoPackPrompt.Respond(_packManifest, videoReady: _media is { Video: not null }, faceHasVideo,
            removing: _packRemover.Status == VideoPackRemoveStatus.Removing);
    }

    /// <summary>The left button went down over the world: starts or stops the media of the face under it.</summary>
    private void MediaFaceClicked(PickResult pick)
    {
        if (MediaFaceAt(pick) is { } key && _media is { } media)
            StartMediaFace(media, key);
        else if (PackFaceAt(pick) is { } pack)
            PackFaceClicked(pack.Key, pack.Response);
    }

    /// <summary>A click on a face with video while the video pack is not there: the offer, or the word that this system has none yet.</summary>
    private void PackFaceClicked(string key, VideoPackFaceResponse response)
    {
        if (!UserSettings(null).Get(AudioLevels.MediaOn))
        {
            _mediaNotes.Enqueue(("media.note.off", 0));
            return;
        }
        if (response.Click == VideoPackClick.NotAvailable)
        {
            Log.Info("media.pack.click", CoreLog.F("surface", key), CoreLog.F("result", "NotAvailable"));
            _mediaNotes.Enqueue(("media.note.novideo", 0));
            return;
        }
        _packClick.Clicked(key);   // the video goes on from here once the pack is in
        var want = WantPack("video", again: true);   // a click always raises the offer again after Not now
        Log.Info("media.pack.click", CoreLog.F("surface", key), CoreLog.F("result", want.ToString()));
        switch (want)
        {
            case PackWant.Asking:
                break;   // the question is on its way to the screen
            case PackWant.Downloading:
                _mediaNotes.Enqueue(("media.note.packbusy", 0));
                break;
            case PackWant.Ready:
                // the pack is in, the player is not yet made: the face starts when it is
                _packClick.Ready(key);
                if (_media is null)
                    _mediaHelperLooked = false;
                break;
            default:
                _packClick.Forget();
                break;
        }
    }

    /// <summary>Starts or stops the media of a face the person clicked (or whose pack arrived after the click).</summary>
    private void StartMediaFace(MediaSurfaces media, string key)
    {
        if (!UserSettings(null).Get(AudioLevels.MediaOn))
        {
            _mediaNotes.Enqueue(("media.note.off", 0));   // nothing would play: say so, not nothing
            return;
        }
        if (media.Helper.CannotStart)
        {
            _mediaNotes.Enqueue(("media.note.refused", 0));
            return;
        }
        if (media.Helper.GaveUp)
        {
            _mediaNotes.Enqueue(("media.note.noplayer", 0));
            return;
        }
        // a face whose site was refused (or whose address the gate stopped) plays nothing: a click on it asks about the site again, it does not stop it
        if (media.PlannedFaces.Contains(key) && StalledFaceAddress(media, key) is { } stalled)
        {
            media.Video!.Retry(key, stalled);
            Log.Info("media.face.click", CoreLog.F("surface", key), CoreLog.F("result", "Retry"));
            media.PlannedAt = 0;
            return;
        }
        // faces that auto-play started do not count against the cap: the plan puts the faces the person clicked first, so a click takes an auto-played face's place
        var result = media.Starts.Click(key, media.PlannedFaces);
        Log.Info("media.face.click", CoreLog.F("surface", key), CoreLog.F("result", result.ToString()));
        if (result == FaceClick.Full)
            _mediaNotes.Enqueue(("media.note.full", MediaSurfacePlan.MaxFaces));
        media.PlannedAt = 0;   // planned again at once
    }

    /// <summary>The address of a face that plays nothing because its site was refused or the gate stopped its address; null for any other face.</summary>
    private string? StalledFaceAddress(MediaSurfaces media, string key)
    {
        if (media.Video is null || _interactFor is not { } session || VideoWants.FaceAddress(session.ObjectsWithMedia(), key) is not { } address)
            return null;
        return media.Video.Stalled(key, address) ? address : null;
    }

    /// <summary>The pointer moved over the world: the note beside it says what a click on a face with media does.</summary>
    private void MediaFaceHovered(PickResult pick, Vector2 at)
    {
        string? key = MediaFaceAt(pick);
        if (key is null && _shell is not null && PackFaceAt(pick) is { Response.Hint: true })
        {
            // video would play here, but needs the one-time download first
            _mediaHovered = true;
            ShowMediaHint(_shell.Shell.Strings.Get("media.hint.getpack"), at);
            return;
        }
        _mediaHovered = key is not null;
        if (key is null || _media is not { } media || _shell is null)
        {
            _mediaHint?.Clear();
            return;
        }
        bool playing = FaceStarts.HintFor(media.PlannedFaces.Contains(key), StalledFaceAddress(media, key) is not null) == FaceHint.Stop;
        string text = _shell.Shell.Strings.Get(playing ? "media.hint.stop" : "media.hint.play");
        ShowMediaHint(text, at);
    }

    private void ShowMediaHint(string text, Vector2 at)
    {
        if (_shell is null)
            return;
        if (_mediaHint is null)
        {
            _mediaHint = new MediaHint();
            _shell.MainView.AddChild(_mediaHint);
        }
        _mediaHint.ShowAt(text, at, GetViewport().GetVisibleRect().Size);
    }

    /// <summary>The pointer left the world or the session ended: no note.</summary>
    private void MediaHintClear()
    {
        _mediaHovered = false;
        _mediaHint?.Clear();
    }

    /// <summary>The plain words for a click that did not start media, shown in the one box at a time the media messages use.</summary>
    internal static void ShowMediaNote(ConfirmationDialog dialog, Viewer.Shell.StringTable strings, string key, int faces)
    {
        dialog.Title = strings.Get("media.note.title");
        dialog.DialogText = strings.Get(key, faces.ToString(System.Globalization.CultureInfo.InvariantCulture));
        PopupQuestion(dialog, MusicAskWidth);
    }
}
