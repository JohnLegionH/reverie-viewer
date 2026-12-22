// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media;
using Viewer.Core.Media.Helper;

namespace Viewer.Core.Music;

/// <summary>What a person answered about a site's stream.</summary>
public enum SiteAnswer { Ask, Play, DontPlay }

/// <summary>Starts and stops the stream that plays the parcel's music.</summary>
public interface IMusicPlayback
{
    /// <summary>Plays <paramref name="url"/>, in place of any stream that plays.</summary>
    void Play(Uri url);
    void Stop();

    /// <summary>A site the stream led to (a redirect or a playlist entry) that it did not open for want of an answer; null otherwise.</summary>
    string? SiteNeeded => null;

    /// <summary>Why the stream was not opened, or was stopped, when its address leads to the person's own network and that is not allowed; null otherwise.</summary>
    MusicRefusal? Refusal => null;

    /// <summary>Why the stream was stopped, when it is broken, passes a limit or cannot be played; null otherwise.</summary>
    MusicFault? Fault => null;
}

/// <summary>What is kept between visits: whether music is on, and the answer for each site.</summary>
public interface IMusicPrefs
{
    /// <summary>The person's switch for parcel music. Off stays off until the person turns it on.</summary>
    bool On { get; set; }
    SiteAnswer AnswerFor(string site);
    void SetAnswer(string site, SiteAnswer answer);
}

/// <summary>Asks the person once about a site (Play or Don't play).</summary>
public interface IMusicAsker
{
    /// <summary>Shows the question for <paramref name="site"/>; <paramref name="answered"/> is called with true for Play and false for Don't play.</summary>
    void Ask(string site, Uri url, Action<bool> answered);

    /// <summary>The question is not wanted any more (the person left the parcel or went to another site): take it away without an answer.</summary>
    void Cancel() { }
}

/// <summary>
/// Decides what the parcel's music does. It is told the parcel's music address whenever the parcel says it (the same address again changes nothing;
/// a new one switches at once, whatever the update's sequence number was; an empty one, or leaving the parcel, stops the music), and it follows
/// the person's switch (<see cref="Toggle"/>) and the answer remembered for the site. Music plays only when the switch is on and the site's answer
/// is Play; a site not answered yet is asked once. A further site the stream leads to (a redirect or a playlist entry) needs its own answer before
/// it is opened. It works on one thread (the one that drives the interface).
/// </summary>
public sealed class ParcelMusicController
{
    /// <summary>The most further sites one address may lead to before the music is left off.</summary>
    private const int MaxFurtherSites = 5;

    private readonly IMusicPlayback _playback;
    private readonly IMusicPrefs _prefs;
    private readonly MediaConsent _consent;
    private readonly List<string> _furtherSites = [];
    private Uri? _url, _playingUrl;
    private bool _playing;
    // the address was refused, or stopped, for leading to the person's own network: it is not tried again until something changes
    private bool _localRefused;
    // the stream was stopped as broken: it is not tried again until the person clicks or the address changes
    private bool _broken;

    /// <summary>The music was not played, or was stopped, because its address leads to the person's own network.</summary>
    public event Action<MusicRefusal>? Refused;

    /// <summary>The music was stopped because its stream is broken or too large, or is in a format that cannot be played.</summary>
    public event Action<MusicFault>? Broken;

    public ParcelMusicController(IMusicPlayback playback, IMusicPrefs prefs, IMusicAsker asker)
    {
        _playback = playback;
        _prefs = prefs;
        _consent = new MediaConsent(new SoundAnswers(prefs), new SoundQuestion(asker));
    }

    /// <summary>The parcel's music answers as sound answers (a blocked site reaches here as Don't play).</summary>
    private sealed class SoundAnswers(IMusicPrefs prefs) : IMediaSiteStore
    {
        public SiteAnswer Get(MediaKind kind, string site) => prefs.AnswerFor(site);
        public void Set(MediaKind kind, string site, SiteAnswer answer) => prefs.SetAnswer(site, answer);
        public bool IsBlocked(string site) => false;
    }

    private sealed class SoundQuestion(IMusicAsker asker) : IMediaAsker
    {
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => asker.Ask(site, url, answered);
        public void Cancel(MediaKind kind) => asker.Cancel();
    }

    public bool AllowLocal
    {
        get => _allowLocal;
        set
        {
            if (_allowLocal == value)
                return;
            _allowLocal = value;
            // switched on: an address that was refused may be tried now. Switched off: the player stops what plays, and a question that is
            // open for an address on the person's own network is taken away.
            if (value && _localRefused)
            {
                _localRefused = false;
                Evaluate();
            }
            else if (!value && !_playing && !_localRefused && _url is not null && LocalAddresses.NamesOwnNetwork(_url))
                Evaluate();
        }
    }

    private bool _allowLocal;

    /// <summary>The parcel has a music address (the top bar shows its control).</summary>
    public bool HasMusic => _url is not null;

    /// <summary>The music plays now.</summary>
    public bool IsPlaying => _playing;

    /// <summary>The address the parcel has now; null when it has none, or one that is not http or https.</summary>
    public Uri? Address => _url;

    /// <summary>The parcel's music address as it stands now (empty or null: none). Called every frame.</summary>
    public void ParcelAddress(string? address)
    {
        Uri? next = RadioUrl.TryParse(address, out var uri) ? uri : null;
        if (next == _url)
        {
            if (_playing && _playback.Fault is { } fault)
            {
                Stop();
                _broken = true;
                Broken?.Invoke(fault);
            }
            else if (_playing && _playback.Refusal is { } refusal)
                RefuseLocal(refusal);
            else if (_playing && _playback.SiteNeeded is { } site)
                NeedsSite(site.ToLowerInvariant());
            return;
        }
        _url = next;
        _localRefused = false;
        _broken = false;
        _furtherSites.Clear();
        Evaluate();
    }

    /// <summary>The agent left the parcel (or the region, or the session ended): the music stops.</summary>
    public void LeftParcel() => ParcelAddress(null);

    /// <summary>The person's click on the music control: off if it plays, otherwise on (and a site that was refused is asked again).</summary>
    public void Toggle()
    {
        if (_url is null)
            return;
        if (_playing)
        {
            _prefs.On = false;
            Stop();
            return;
        }
        _prefs.On = true;
        _localRefused = false;
        _broken = false;
        _consent.AskAgain(MediaKind.Sound, _furtherSites.Prepend(RadioUrl.Site(_url)));
        Evaluate();
    }

    /// <summary>The person turned music on or off somewhere else (the Sound page): the stream follows.</summary>
    public void SwitchChanged() => Evaluate();

    private void RefuseLocal(MusicRefusal refusal)
    {
        Stop();
        _localRefused = true;
        Refused?.Invoke(refusal);
    }

    private void NeedsSite(string site)
    {
        Stop();
        if (!_furtherSites.Contains(site))
        {
            if (_furtherSites.Count >= MaxFurtherSites)
                return;
            _furtherSites.Add(site);
        }
        Evaluate();
    }

    private void Evaluate()
    {
        if (_url is null || !_prefs.On)
        {
            _localRefused = false;
            _broken = false;
            _consent.Release(MediaKind.Sound);
            Stop();
            return;
        }
        if (_localRefused || _broken)
            return;
        // an address that says by itself that it is on the person's own network cannot play, whatever the answer for its site: no question
        if (!_allowLocal && LocalAddresses.NamesOwnNetwork(_url))
        {
            _consent.Release(MediaKind.Sound);
            RefuseLocal(new MusicRefusal(_url.Host, Stopped: false));
            return;
        }
        // what plays stops before a question is put: an answer can come back before Want returns, and it must not be undone here
        if (_furtherSites.Prepend(RadioUrl.Site(_url)).Any(site => _consent.AnswerFor(MediaKind.Sound, site) != SiteAnswer.Play))
            Stop();
        if (_consent.Want(MediaKind.Sound, _url, _furtherSites, Evaluate) != MediaDecision.Allowed)
            return;
        if (!_playing || _playingUrl != _url)
        {
            _playing = true;
            _playingUrl = _url;
            _playback.Play(_url);
        }
    }

    private void Stop()
    {
        if (!_playing)
            return;
        _playing = false;
        _playback.Stop();
    }
}
