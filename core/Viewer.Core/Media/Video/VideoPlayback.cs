// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Music;

namespace Viewer.Core.Media.Video;

/// <summary>One surface that wants a video: its key (see <see cref="Helper.MediaSurfacePlan"/>), the address, whether it repeats, and whether the site's answer must say it is a video.</summary>
public sealed record VideoWant(string Key, string Address, bool Loop, bool Judge = false);

/// <summary>
/// Which of the wanted videos may play now. Nothing is allowed until the person has answered the question for the video's site (asked once
/// per site, one question at a time); a refused site, an address that is not plain http and a switch that is off allow nothing and ask
/// nothing. It only decides: opening the helper and the address is the caller's, and only for what is allowed here. Used from one thread.
/// </summary>
public sealed class VideoPlayback(MediaConsent consent)
{
    private static readonly IReadOnlyDictionary<string, (Uri Address, bool Loop)> Nothing = new Dictionary<string, (Uri, bool)>();

    private readonly HashSet<string> _told = new(StringComparer.Ordinal);
    // surface and wanted address of what the gate refused (as in _ended): kept apart from _told, and trimmed to the wanted addresses the same way,
    // so an address that leaves and comes back is told again
    private readonly HashSet<string> _gateTold = new(StringComparer.Ordinal);
    // surfaces whose wanted address says nothing about being a video: the helper plays them only if the site's answer says video
    private readonly HashSet<string> _judged = new(StringComparer.Ordinal);
    // surface and address of what the last decision allowed to an address that says it is on the person's own network: it may be playing
    private readonly HashSet<string> _playingLocal = new(StringComparer.Ordinal);

    // surface and address of what the helper said has gone on to a public address: the switch no longer concerns it
    private readonly HashSet<string> _elsewhere = new(StringComparer.Ordinal);

    /// <summary>The person's switch "Allow media from my own network". While it is off, an address that says by itself that it is on the person's own network is refused without a question.</summary>
    public bool AllowLocal { get; set; }

    /// <summary>The person's switch. Off allows nothing and takes an open question away.</summary>
    public bool On { get; set; } = true;

    /// <summary>An address was refused for its kind (told once for each surface and address): the surface's key, why, and the address.</summary>
    public event Action<string, VideoAddressKind, string>? Refused;

    /// <summary>True while a question is open.</summary>
    public bool Waiting { get; private set; }

    // for each surface: the address it asked for when the helper stopped it, and the further sites that address led to (a redirect, a playlist)
    private readonly Dictionary<string, (string Address, List<Uri> Sites)> _further = new(StringComparer.Ordinal);
    // surface and address (as in _told) whose video led somewhere that is never played (https): it stays stopped
    private readonly HashSet<string> _ended = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _lastAddress = new(StringComparer.Ordinal);

    /// <summary>
    /// The helper stopped the surface because its video leads to another site (a redirect, or a playlist or manifest naming one). Nothing was
    /// requested from that site. It is asked about like any site; until it is allowed the surface plays nothing, and a refusal ends playback.
    /// A site that is not plain http is refused with the plain message instead of being asked about.
    /// </summary>
    public void NeedSite(string key, Uri address)
    {
        var kind = VideoAddress.Check(address.AbsoluteUri, out _);
        if (kind != VideoAddressKind.Ok)
        {
            if (_told.Add(key + "\n" + address.AbsoluteUri)) Refused?.Invoke(key, kind, address.AbsoluteUri);
            _ended.Add(key + "\n" + _lastAddress.GetValueOrDefault(key, ""));
            return;
        }
        if (!AllowLocal && Helper.LocalAddresses.NamesOwnNetwork(address))
        {
            GateRefused(key, VideoAddressKind.LocalAddress, address.AbsoluteUri);
            return;
        }
        string asked = _lastAddress.GetValueOrDefault(key, "");
        if (!_further.TryGetValue(key, out var known) || known.Address != asked) _further[key] = known = (asked, []);
        if (!known.Sites.Any(u => RadioUrl.Site(u) == RadioUrl.Site(address))) known.Sites.Add(address);
    }

    /// <summary>
    /// The helper's gate refused to go on with an address: the certificate of an https site failed the platform's checks, or an https answer pointed
    /// down to plain http on the same site. The person is told once, with the plain message (never asked: no answer could change it), and that video
    /// stays stopped until its surface asks for another address.
    /// </summary>
    public void GateRefused(string key, VideoAddressKind why, string address)
    {
        string asked = key + "\n" + _lastAddress.GetValueOrDefault(key, "");
        if (_gateTold.Add(asked) && (why is not (VideoAddressKind.NotVideo or VideoAddressKind.ErrorAnswer) || SiteMessageNew(asked, address, why))) Refused?.Invoke(key, why, address);
        _ended.Add(asked);
    }

    /// <summary>
    /// Whether a wanted face is waiting for nothing and playing nothing because its site was refused, a further site its video led to was refused,
    /// or its address was stopped by the gate.
    /// </summary>
    public bool Stalled(string key, string address) =>
        _ended.Contains(key + "\n" + address)
        || !AllowLocal && !_elsewhere.Contains(key + "\n" + address) && Uri.TryCreate(address, UriKind.Absolute, out var named) && named.Host.Length > 0 && Helper.LocalAddresses.NamesOwnNetwork(named)
        || Uri.TryCreate(address, UriKind.Absolute, out var uri) && consent.AnswerFor(MediaKind.Video, RadioUrl.Site(uri)) == SiteAnswer.DontPlay
        || RefusedFurtherSites(key, address).Any();

    /// <summary>The sites this address led to (a redirect, a playlist entry) that the person refused.</summary>
    private IEnumerable<string> RefusedFurtherSites(string key, string address) =>
        _further.TryGetValue(key, out var known) && known.Address == address
            ? known.Sites.Select(RadioUrl.Site).Where(site => consent.AnswerFor(MediaKind.Video, site) == SiteAnswer.DontPlay)
            : [];

    /// <summary>A click on a stalled face: its site is asked about again and the stop the gate made is lifted.</summary>
    public void Retry(string key, string address)
    {
        string told = key + "\n" + address;
        _ended.Remove(told);
        _gateTold.Remove(told);
        _told.Remove(told);
        if (_notVideoBy.Remove(told, out var site))
            _notVideoSites.Remove(site);
        var sites = RefusedFurtherSites(key, address).ToList();   // read before the answers change
        if (Uri.TryCreate(address, UriKind.Absolute, out var uri))
            sites.Add(RadioUrl.Site(uri));
        consent.AskAgain(MediaKind.Video, sites);
    }

    // the not-a-video message (and the error-answer message) is told once for a site, however many faces on it were refused: the site, by the surface and address that told it
    private readonly HashSet<string> _notVideoSites = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _notVideoBy = new(StringComparer.Ordinal);

    // the same holds for the error-answer message, kept apart so that one of the two never hides the other
    private bool SiteMessageNew(string asked, string address, VideoAddressKind why)
    {
        string site = (why == VideoAddressKind.ErrorAnswer ? "error:" : "") + (Uri.TryCreate(address, UriKind.Absolute, out var uri) ? RadioUrl.Site(uri) : address);
        _notVideoBy[asked] = site;
        return _notVideoSites.Add(site);
    }

    /// <summary>Whether the surface's allowed video must be played with the site's answer judged (its address did not say it is a video; see <see cref="VideoWant.Judge"/>).</summary>
    public bool Judged(string key) => _judged.Contains(key);

    /// <summary>
    /// Starts an allowed video on its open surface: the helper is told the further sites the person allowed for it, then the address, with the
    /// site's answer to be judged when the address named no video file (<see cref="Judged"/>). The viewer starts every video through here.
    /// </summary>
    public bool Start(Helper.MediaHelperClient helper, string key, (Uri Address, bool Loop) want)
    {
        _elsewhere.Remove(key + "\n" + _lastAddress.GetValueOrDefault(key, ""));   // a new start begins at the asked address again
        foreach (var site in ExtraSites(key))
            helper.AllowSite(key, site);
        return helper.PlayUrl(key, want.Address, want.Loop, Judged(key));
    }

    /// <summary>The helper says what plays on the surface now comes from a public address, though the address asked for was on the person's own
    /// network: switching that off leaves it playing.</summary>
    public void LeftOwnNetwork(string key)
    {
        if (_lastAddress.TryGetValue(key, out var asked))
            _elsewhere.Add(key + "\n" + asked);
    }

    /// <summary>The further sites of a surface the person has allowed: the helper is told them before the video starts again.</summary>
    public IReadOnlyList<string> ExtraSites(string key) =>
        _further.TryGetValue(key, out var known) ? known.Sites.Select(RadioUrl.Site).Where(site => consent.AnswerFor(MediaKind.Video, site) == SiteAnswer.Play).ToList() : [];

    // kept out of Decide: a lambda over its parameter would make the compiler allocate a closure on every call, also the early ones that return at once
    private void ForgetGone(IReadOnlyList<VideoWant> wanted)
    {
        _ended.IntersectWith(wanted.Select(w => w.Key + "\n" + w.Address));
        _gateTold.IntersectWith(wanted.Select(w => w.Key + "\n" + w.Address));
        _judged.IntersectWith(wanted.Where(w => w.Judge).Select(w => w.Key));
        if (_elsewhere.Count > 0) _elsewhere.IntersectWith(wanted.Select(w => w.Key + "\n" + w.Address));
        if (_playingLocal.Count > 0) _playingLocal.IntersectWith(wanted.Select(w => w.Key + "\n" + w.Address));
        // a face that is asked for again (its surface or address was gone and is back) may tell its site's message again
        var wantedNow = wanted.Select(w => w.Key + "\n" + w.Address).ToHashSet(StringComparer.Ordinal);
        foreach (var gone in _notVideoBy.Keys.Where(k => !wantedNow.Contains(k)).ToList())
        {
            _notVideoSites.Remove(_notVideoBy[gone]);
            _notVideoBy.Remove(gone);
        }
        foreach (var gone in _further.Keys.Where(k => !wanted.Any(w => w.Key == k)).ToList()) _further.Remove(gone);
        foreach (var gone in _lastAddress.Keys.Where(k => !wanted.Any(w => w.Key == k)).ToList()) _lastAddress.Remove(gone);
    }

    private void ForgetRedirects()
    {
        _further.Clear();
        _lastAddress.Clear();
        _ended.Clear();
    }

    public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(IReadOnlyList<VideoWant> wanted, Action changed)
    {
        Waiting = false;
        if (!On || wanted.Count == 0)
        {
            // off, or nothing wanted: nothing to decide, nothing allocated, and an open question goes
            consent.Release(MediaKind.Video);
            _told.Clear();
            _gateTold.Clear();
            _notVideoSites.Clear();
            _notVideoBy.Clear();
            _judged.Clear();
            _playingLocal.Clear();
            _elsewhere.Clear();
            if (_further.Count > 0 || _lastAddress.Count > 0 || _ended.Count > 0)
                ForgetRedirects();
            return Nothing;
        }
        var allowed = new Dictionary<string, (Uri, bool)>(StringComparer.Ordinal);
        var here = new HashSet<string>(StringComparer.Ordinal);
        Uri? toAsk = null, openAsk = null;
        string? openSite = consent.AskingSite(MediaKind.Video);   // the site whose question is open: it stays the question while any face still waits for it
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
            if (!AllowLocal && !_elsewhere.Contains(told) && Helper.LocalAddresses.NamesOwnNetwork(uri))
            {
                _ended.Add(told);   // as after a refusal by the gate: it stays stopped until a click asks for it again, also once the switch is on
                here.Add(told);
                if (_told.Add(told))
                    Refused?.Invoke(want.Key, _playingLocal.Remove(told) ? VideoAddressKind.LocalStopped : VideoAddressKind.LocalAddress, want.Address);
                continue;
            }
            _lastAddress[want.Key] = want.Address;
            _judged.Remove(want.Key);   // set again below only for what is allowed
            if (_ended.Contains(told))
                continue;
            if (_further.TryGetValue(want.Key, out var known) && known.Address != want.Address) _further.Remove(want.Key);   // another video: what the old one led to is forgotten
            switch (consent.AnswerFor(MediaKind.Video, RadioUrl.Site(uri)))
            {
                case SiteAnswer.Play:
                    // every site the video led to must be allowed too; one refused ends it, one not yet answered is asked about
                    var more = _further.TryGetValue(want.Key, out var leads) ? leads.Sites : [];
                    if (more.Any(u => consent.AnswerFor(MediaKind.Video, RadioUrl.Site(u)) == SiteAnswer.DontPlay)) break;
                    if (more.FirstOrDefault(u => consent.AnswerFor(MediaKind.Video, RadioUrl.Site(u)) == SiteAnswer.Ask) is { } unanswered) { toAsk ??= unanswered; openAsk ??= RadioUrl.Site(unanswered) == openSite ? unanswered : null; break; }
                    allowed[want.Key] = (uri, want.Loop);
                    if (AllowLocal && Helper.LocalAddresses.NamesOwnNetwork(uri)) _playingLocal.Add(told);
                    if (want.Judge) _judged.Add(want.Key);
                    break;
                case SiteAnswer.Ask:
                    toAsk ??= uri;
                    openAsk ??= RadioUrl.Site(uri) == openSite ? uri : null;
                    break;
            }
        }
        // a refusal is told again if the address comes back after it was gone
        _told.IntersectWith(here);
        ForgetGone(wanted);
        if (toAsk is not null)
        {
            // only the first unanswered site is asked about: asking about a second one would take the open question away
            consent.Want(MediaKind.Video, openAsk ?? toAsk, [], changed);
            Waiting = true;
        }
        else
            consent.Release(MediaKind.Video);
        return allowed;
    }
}
