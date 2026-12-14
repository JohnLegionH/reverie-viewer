// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Linq;
using Godot;
using Viewer.Core.Diagnostics;
using Viewer.Core.Interaction;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Shell.Sound;

namespace Viewer.Godot;

/// <summary>
/// A face with media waits for the person's click (see <see cref="FaceStarts"/>). A click on such a face starts its media, or stops it while it
/// plays; hovering over it says so. The click goes on as any click does (a touch still reaches the object's script), and with the Build tools
/// open a click only selects: it never starts or stops media. It exists only where a video pack is there (see <c>EnsureVideo</c>).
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

    /// <summary>The left button went down over the world: starts or stops the media of the face under it.</summary>
    private void MediaFaceClicked(PickResult pick)
    {
        if (MediaFaceAt(pick) is not { } key || _media is not { } media)
            return;
        if (!UserSettings(null).Get(AudioLevels.MediaOn))
        {
            _mediaNotes.Enqueue(("media.note.off", 0));   // nothing would play: say so, not nothing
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
        _mediaHovered = key is not null;
        if (key is null || _media is not { } media || _shell is null)
        {
            _mediaHint?.Clear();
            return;
        }
        if (_mediaHint is null)
        {
            _mediaHint = new MediaHint();
            _shell.MainView.AddChild(_mediaHint);
        }
        bool playing = FaceStarts.HintFor(media.PlannedFaces.Contains(key), StalledFaceAddress(media, key) is not null) == FaceHint.Stop;
        string text = _shell.Shell.Strings.Get(playing ? "media.hint.stop" : "media.hint.play");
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
