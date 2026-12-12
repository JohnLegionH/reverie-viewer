// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Music;

namespace Viewer.Core.Media.Video;

/// <summary>One surface that wants a video: its key (see <see cref="Helper.MediaSurfacePlan"/>), the address, and whether it repeats.</summary>
public sealed record VideoWant(string Key, string Address, bool Loop);

/// <summary>
/// Which of the wanted videos may play now. Nothing is allowed until the person has answered the question for the video's site (asked once
/// per site, one question at a time); a refused site, an address that is not plain http and a switch that is off allow nothing and ask
/// nothing. It only decides: opening the helper and the address is the caller's, and only for what is allowed here. Used from one thread.
/// </summary>
public sealed class VideoPlayback(MediaConsent consent)
{
    private static readonly IReadOnlyDictionary<string, (Uri Address, bool Loop)> Nothing = new Dictionary<string, (Uri, bool)>();

    private readonly HashSet<string> _told = new(StringComparer.Ordinal);

    /// <summary>The person's switch. Off allows nothing and takes an open question away.</summary>
    public bool On { get; set; } = true;

    /// <summary>An address was refused for its kind (told once for each surface and address): the surface's key, why, and the address.</summary>
    public event Action<string, VideoAddressKind, string>? Refused;

    /// <summary>True while a question is open.</summary>
    public bool Waiting { get; private set; }

    public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(IReadOnlyList<VideoWant> wanted, Action changed)
    {
        Waiting = false;
        if (!On || wanted.Count == 0)
        {
            // off, or nothing wanted: nothing to decide, nothing allocated, and an open question goes
            consent.Release(MediaKind.Video);
            _told.Clear();
            return Nothing;
        }
        var allowed = new Dictionary<string, (Uri, bool)>(StringComparer.Ordinal);
        var here = new HashSet<string>(StringComparer.Ordinal);
        Uri? toAsk = null;
        foreach (var want in wanted)
        {
            var kind = VideoAddress.Check(want.Address, out var uri);
            if (kind == VideoAddressKind.Empty)
                continue;
            string told = want.Key + "\n" + want.Address;
            if (kind != VideoAddressKind.Ok)
            {
                here.Add(told);
                if (_told.Add(told))
                    Refused?.Invoke(want.Key, kind, want.Address);
                continue;
            }
            if (!On)
                continue;
            switch (consent.AnswerFor(MediaKind.Video, RadioUrl.Site(uri)))
            {
                case SiteAnswer.Play:
                    allowed[want.Key] = (uri, want.Loop);
                    break;
                case SiteAnswer.Ask:
                    toAsk ??= uri;
                    break;
            }
        }
        // a refusal is told again if the address comes back after it was gone
        _told.IntersectWith(here);
        if (toAsk is not null)
        {
            // only the first unanswered site is asked about: asking about a second one would take the open question away
            consent.Want(MediaKind.Video, toAsk, [], changed);
            Waiting = true;
        }
        else
            consent.Release(MediaKind.Video);
        return allowed;
    }
}
