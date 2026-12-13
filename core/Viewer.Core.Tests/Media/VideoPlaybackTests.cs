// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media;
using Viewer.Core.Media.Video;
using Viewer.Core.Music;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>Which videos may play: nothing before the person allows the site, one question at a time, plain http only.</summary>
public sealed class VideoPlaybackTests
{
    private sealed class Asker : IMediaAsker
    {
        public List<(MediaKind Kind, string Site, Action<bool> Answer)> Asked { get; } = [];
        public int Cancelled;
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => Asked.Add((kind, site, answered));
        public void Cancel(MediaKind kind) => Cancelled++;
    }

    private sealed class Rig
    {
        public readonly Dictionary<string, string> Settings = [];
        public readonly MediaSiteSettings Store;
        public readonly Asker Asker = new();
        public readonly VideoPlayback Playback;
        public int Changed;
        public readonly List<(string Key, VideoAddressKind Why, string Address)> Refusals = [];

        public Rig()
        {
            Store = new MediaSiteSettings(k => Settings.GetValueOrDefault(k), (k, v) => Settings[k] = v);
            Playback = new VideoPlayback(new MediaConsent(Store, Asker));
            Playback.Refused += (key, why, address) => Refusals.Add((key, why, address));
        }

        public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(params VideoWant[] wanted) => Playback.Decide(wanted, () => Changed++);
    }

    private static VideoWant Want(string key, string address, bool loop = false) => new(key, address, loop);

    [Fact]
    public void Nothing_is_allowed_and_one_question_is_asked_before_the_person_answers()
    {
        var rig = new Rig();
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));   // a second frame does not ask again
        var asked = Assert.Single(rig.Asker.Asked);
        Assert.Equal((MediaKind.Video, "media.example.org"), (asked.Kind, asked.Site));
        Assert.True(rig.Playback.Waiting);
    }

    [Fact]
    public void Allow_lets_the_video_play_and_is_remembered_for_the_site()
    {
        var rig = new Rig();
        rig.Decide(Want("parcel", "http://media.example.org/clip.mp4", loop: true));
        rig.Asker.Asked[0].Answer(true);
        Assert.Equal(1, rig.Changed);
        var allowed = rig.Decide(Want("parcel", "http://media.example.org/clip.mp4", loop: true));
        var (address, loop) = Assert.Single(allowed).Value;
        Assert.Equal(("http://media.example.org/clip.mp4", true), (address.ToString(), loop));
        // another surface of the same site is not asked about again
        Assert.Equal(2, rig.Decide(Want("parcel", "http://media.example.org/clip.mp4"), Want("face:1:0", "http://media.example.org/other.mp4")).Count);
        Assert.Single(rig.Asker.Asked);
        Assert.False(rig.Playback.Waiting);
    }

    [Fact]
    public void Dont_play_allows_nothing_and_is_not_asked_again()
    {
        var rig = new Rig();
        rig.Decide(Want("parcel", "http://media.example.org/clip.mp4"));
        rig.Asker.Asked[0].Answer(false);
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));
        Assert.Single(rig.Asker.Asked);
    }

    [Theory]
    [InlineData("https://[2001:db8::1]/clip.mp4", VideoAddressKind.NotHttp)]
    [InlineData("https://media.example.org:80/clip.mp4", VideoAddressKind.NotHttp)]
    [InlineData("file:///clip.mp4", VideoAddressKind.NotHttp)]
    [InlineData("rtsp://media.example.org/live", VideoAddressKind.NotHttp)]
    [InlineData("ftp://media.example.org/clip.mp4", VideoAddressKind.NotHttp)]
    [InlineData("clip.mp4", VideoAddressKind.NotHttp)]
    [InlineData("", VideoAddressKind.Empty)]
    public void An_address_that_cannot_be_played_is_refused_told_once_and_never_asked_about(string address, VideoAddressKind why)
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);   // even an allowed site does not make it playable
        for (int i = 0; i < 3; i++)
            Assert.Empty(rig.Decide(Want("parcel", address)));
        Assert.Empty(rig.Asker.Asked);
        if (why == VideoAddressKind.Empty)
            Assert.Empty(rig.Refusals);   // no address is not a refusal
        else
            Assert.Equal([("parcel", why, address)], rig.Refusals);
    }

    [Fact]
    public void A_refusal_is_told_again_when_the_address_changes()
    {
        var rig = new Rig();
        rig.Decide(Want("parcel", "ftp://a.example.org/x.mp4"));
        rig.Decide(Want("parcel", "ftp://b.example.org/x.mp4"));
        Assert.Equal(2, rig.Refusals.Count);
    }

    [Fact]
    public void A_blocked_site_is_refused_without_a_question()
    {
        var rig = new Rig();
        rig.Store.SetBlocked("media.example.org", true);
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));
        Assert.Empty(rig.Asker.Asked);
    }

    [Fact]
    public void With_the_switch_off_nothing_plays_nothing_is_asked_and_an_open_question_is_taken_away()
    {
        var rig = new Rig();
        rig.Decide(Want("parcel", "http://media.example.org/clip.mp4"));
        rig.Playback.On = false;
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));
        Assert.Equal(1, rig.Asker.Cancelled);
        Assert.Single(rig.Asker.Asked);
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));   // an allowed site plays nothing while off
    }

    [Fact]
    public void Two_sites_are_asked_one_after_the_other_and_the_first_question_is_not_taken_away_for_the_second()
    {
        var rig = new Rig();
        var wants = new[] { Want("parcel", "http://one.example.org/a.mp4"), Want("face:1:0", "http://two.example.org/b.mp4") };
        rig.Decide(wants);
        rig.Decide(wants);
        Assert.Equal(["one.example.org"], rig.Asker.Asked.Select(a => a.Site));
        Assert.Equal(0, rig.Asker.Cancelled);
        rig.Asker.Asked[0].Answer(true);
        Assert.Equal(["parcel"], rig.Decide(wants).Keys);
        Assert.Equal(["one.example.org", "two.example.org"], rig.Asker.Asked.Select(a => a.Site));
        Assert.Equal(0, rig.Asker.Cancelled);
    }

    [Fact]
    public void An_answered_site_plays_while_another_site_is_still_being_asked()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "one.example.org", SiteAnswer.Play);
        var wants = new[] { Want("parcel", "http://one.example.org/a.mp4"), Want("face:1:0", "http://two.example.org/b.mp4") };
        Assert.Equal(["parcel"], rig.Decide(wants).Keys);
        Assert.Equal(["two.example.org"], rig.Asker.Asked.Select(a => a.Site));
        Assert.Equal(["parcel"], rig.Decide(wants).Keys);   // the open question was not taken away by the allowed site
        Assert.Equal(0, rig.Asker.Cancelled);
    }

    [Fact]
    public void When_nothing_is_wanted_any_more_the_open_question_goes()
    {
        var rig = new Rig();
        rig.Decide(Want("parcel", "http://media.example.org/clip.mp4"));
        Assert.Empty(rig.Decide());
        Assert.Equal(1, rig.Asker.Cancelled);
        Assert.False(rig.Playback.Waiting);
    }

    [Theory]
    [InlineData("http://media.example.org/clip.mp4", true)]
    [InlineData("http://media.example.org/a/clip.WEBM?x=1.html", true)]
    [InlineData("https://media.example.org/clip.mkv", true)]
    [InlineData("http://media.example.org/page.html", false)]
    [InlineData("http://media.example.org/", false)]
    [InlineData("http://media.example.org/clip.mp4.html", false)]
    [InlineData("clip.mp4", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public void Only_an_address_that_names_a_video_file_is_taken_for_a_face_video(string? address, bool expected) =>
        Assert.Equal(expected, VideoAddress.LooksLikeVideo(address));

    [Fact]
    public void A_sound_answer_does_not_allow_video_from_the_same_site()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Sound, "media.example.org", SiteAnswer.Play);
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));
        Assert.Single(rig.Asker.Asked);
    }

    [Fact]
    public void A_site_named_by_a_redirect_is_asked_about_and_the_surface_does_not_play_until_it_is_allowed()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        var want = Want("parcel", "http://media.example.org/clip.mp4");
        Assert.Single(rig.Decide(want));
        rig.Playback.NeedSite("parcel", new Uri("http://cdn.example.org/real.mp4"));
        Assert.Empty(rig.Decide(want));   // the surface closes, so the helper stops
        var asked = Assert.Single(rig.Asker.Asked);
        Assert.Equal((MediaKind.Video, "cdn.example.org"), (asked.Kind, asked.Site));
        Assert.Empty(rig.Decide(want));   // still waiting, not asked again
        Assert.Single(rig.Asker.Asked);
        asked.Answer(true);
        Assert.Single(rig.Decide(want));
        Assert.Equal(["cdn.example.org"], rig.Playback.ExtraSites("parcel"));
    }

    [Fact]
    public void A_refusal_for_the_redirect_site_ends_playback_and_is_not_asked_again()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        var want = Want("parcel", "http://media.example.org/clip.mp4");
        rig.Decide(want);
        rig.Playback.NeedSite("parcel", new Uri("http://cdn.example.org/real.mp4"));
        rig.Decide(want);
        rig.Asker.Asked[0].Answer(false);
        Assert.Empty(rig.Decide(want));
        Assert.Empty(rig.Decide(want));
        Assert.Single(rig.Asker.Asked);
        Assert.Empty(rig.Playback.ExtraSites("parcel"));
    }

    [Fact]
    public void A_new_address_for_the_surface_forgets_what_the_old_one_led_to()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        rig.Decide(Want("parcel", "http://media.example.org/clip.mp4"));
        rig.Playback.NeedSite("parcel", new Uri("http://cdn.example.org/real.mp4"));
        Assert.Empty(rig.Decide(Want("parcel", "http://media.example.org/clip.mp4")));
        Assert.Single(rig.Decide(Want("parcel", "http://media.example.org/other.mp4")));
        Assert.Single(rig.Asker.Asked);
    }

    [Theory]
    [InlineData("https://media.example.org/clip.mp4")]
    [InlineData("HTTPS://MEDIA.example.org/clip.mp4")]
    public void An_https_address_is_asked_about_for_its_site_like_an_http_one_and_plays_once_allowed(string address)
    {
        var rig = new Rig();
        Assert.Empty(rig.Decide(Want("parcel", address)));
        var asked = Assert.Single(rig.Asker.Asked);
        Assert.Equal((MediaKind.Video, "media.example.org"), (asked.Kind, asked.Site));
        asked.Answer(true);
        var allowed = Assert.Single(rig.Decide(Want("parcel", address)));
        Assert.Equal("https", allowed.Value.Address.Scheme);
        Assert.Empty(rig.Refusals);
    }

    [Fact]
    public void A_site_allowed_for_http_is_allowed_for_https_too_and_a_refused_site_is_refused_for_both()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        Assert.Single(rig.Decide(Want("parcel", "https://media.example.org/clip.mp4")));
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.DontPlay);
        Assert.Empty(rig.Decide(Want("parcel", "https://media.example.org/clip.mp4")));
        Assert.Empty(rig.Asker.Asked);
    }

    [Fact]
    public void A_redirect_to_https_on_another_site_is_asked_about_like_any_site()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        var want = Want("parcel", "http://media.example.org/clip.mp4");
        rig.Decide(want);
        rig.Playback.NeedSite("parcel", new Uri("https://cdn.example.org/real.mp4"));
        Assert.Empty(rig.Decide(want));
        Assert.Equal("cdn.example.org", Assert.Single(rig.Asker.Asked).Site);
        Assert.Empty(rig.Refusals);
    }

    [Theory]
    [InlineData(VideoAddressKind.Certificate, "https://media.example.org/clip.mp4")]
    [InlineData(VideoAddressKind.Downgrade, "http://media.example.org/clip.mp4")]
    public void A_refusal_by_the_gate_is_told_once_and_ends_that_video_without_a_question(VideoAddressKind why, string seen)
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        var want = Want("parcel", "https://media.example.org/clip.mp4");
        Assert.Single(rig.Decide(want));
        rig.Playback.GateRefused("parcel", why, seen);
        rig.Playback.GateRefused("parcel", why, seen);   // the helper says it once; a second line does not make a second box
        rig.Decide(want);
        rig.Playback.GateRefused("parcel", why, seen);   // even after a decision in between
        Assert.Empty(rig.Decide(want));
        Assert.Empty(rig.Decide(want));
        Assert.Empty(rig.Asker.Asked);
        Assert.Equal([("parcel", why, seen)], rig.Refusals);
        // another address on the same surface plays again
        Assert.Single(rig.Decide(Want("parcel", "https://media.example.org/other.mp4")));
    }

    [Fact]
    public void A_redirect_site_that_was_allowed_before_keeps_the_surface_allowed_and_is_named_for_the_helper()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        rig.Store.Set(MediaKind.Video, "cdn.example.org", SiteAnswer.Play);
        var want = Want("parcel", "http://media.example.org/clip.mp4");
        rig.Decide(want);
        rig.Playback.NeedSite("parcel", new Uri("http://cdn.example.org/real.mp4"));
        Assert.Single(rig.Decide(want));
        Assert.Empty(rig.Asker.Asked);
        Assert.Equal(["cdn.example.org"], rig.Playback.ExtraSites("parcel"));
    }
}
