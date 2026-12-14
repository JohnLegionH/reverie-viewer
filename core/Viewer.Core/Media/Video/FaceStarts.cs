// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Helper;

namespace Viewer.Core.Media.Video;

/// <summary>What a click on a face with media did.</summary>
public enum FaceClick
{
    /// <summary>The face was waiting and now plays (its site is asked about first when it is not yet allowed).</summary>
    Started,
    /// <summary>The face was playing and was stopped by the person; it stays stopped, even where its own Auto Play flag is set.</summary>
    Stopped,
    /// <summary>The face was waiting but as many faces as the viewer plays at once are already on: nothing changed.</summary>
    Full,
}

/// <summary>What a click on a face with media would do now, as the note beside the pointer says it.</summary>
public enum FaceHint { Play, Stop }

/// <summary>
/// Which faces with media play: a face waits for the person's click, as the official viewer documents. A face the person started plays; a
/// face whose own Auto Play flag is set plays by itself only while the person's setting "Allow media to auto-play" is on (off by default);
/// a face the person stopped stays stopped until it is clicked again. This only decides what is wanted: the site question, the video
/// engine and the helper come after, for what is wanted here. Used from one thread (the viewer's main thread).
/// </summary>
public sealed class FaceStarts
{
    private readonly HashSet<string> _started = new(StringComparer.Ordinal);
    private readonly HashSet<string> _stopped = new(StringComparer.Ordinal);

    /// <summary>The person's setting: a face whose own Auto Play flag is set starts by itself. Off by default.</summary>
    public bool AutoPlay { get; set; }

    /// <summary>Whether the face is wanted now: started by the person, or auto-played (the setting is on and the face's flag is set) and not stopped by the person.</summary>
    public bool Wants(string key, bool faceAutoPlayFlag) =>
        !_stopped.Contains(key) && (_started.Contains(key) || (AutoPlay && faceAutoPlayFlag));

    /// <summary>Whether the person started this face by a click (such faces come first when more are wanted than may play).</summary>
    public bool IsStarted(string key) => _started.Contains(key);

    /// <summary>
    /// The person clicked a face with media. <paramref name="playing"/>: the face is one of those playing or waiting for its site's answer now.
    /// <paramref name="active"/>: how many of the faces playing or waiting now the person started by a click (faces that auto-play started do not
    /// count: the plan puts clicked faces first, so a click takes the place of an auto-played face). A playing face is stopped; a waiting one starts
    /// unless <see cref="MediaSurfacePlan.MaxFaces"/> clicked faces are already on.
    /// </summary>
    public FaceClick Click(string key, bool playing, int active)
    {
        if (playing)
        {
            _started.Remove(key);
            _stopped.Add(key);
            return FaceClick.Stopped;
        }
        if (active >= MediaSurfacePlan.MaxFaces)
            return FaceClick.Full;
        _stopped.Remove(key);
        _started.Add(key);
        return FaceClick.Started;
    }

    /// <summary>The click on a face, given the faces that are planned now (playing or waiting for their site's answer); the faces auto-play started do not stop a click from starting a face.</summary>
    public FaceClick Click(string key, IReadOnlySet<string> planned) => Click(key, planned.Contains(key), planned.Count(IsStarted));

    /// <summary>What the note beside the pointer says about a face: a click plays it, or stops it.</summary>
    public static FaceHint HintFor(bool planned, bool stalled) => planned && !stalled ? FaceHint.Stop : FaceHint.Play;

    /// <summary>What a change of the auto-play setting did to the faces on: how many the person did not click were on before (they are the ones auto-play started), and how many clicked faces are on after.</summary>
    public static (int AutoPlayedBefore, int ClickedAfter) AutoPlayChange(IReadOnlySet<string> before, IReadOnlySet<string> after, FaceStarts starts) => (before.Count(k => !starts.IsStarted(k)), after.Count(starts.IsStarted));

    /// <summary>Forgets the faces that are gone (their object left or their media was removed), so a face that comes back waits for a click again.</summary>
    public void Forget(IReadOnlySet<string> present)
    {
        _started.IntersectWith(present);
        _stopped.IntersectWith(present);
    }
}
