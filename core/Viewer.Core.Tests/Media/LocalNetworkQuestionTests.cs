// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Viewer.Core.Media;
using Viewer.Core.Media.Video;
using Viewer.Core.Music;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// With "Allow media from my own network" off, an address that says by itself that it leads to the person's own network (numbers, or localhost)
/// is refused before any site question is asked, for video and for parcel music. Any other name says nothing until it is looked up, and it is
/// not looked up before the person has answered.
/// </summary>
public sealed class LocalNetworkQuestionTests
{
    public static TheoryData<string> OwnNetwork => new()
    {
        "http://127.0.0.1:8000/clip.mp4", "https://127.0.0.1/clip.mp4", "http://2130706433/clip.mp4", "http://" + string.Join(".", 127, 1) + "/clip.mp4",
        "http://" + string.Join(".", 10, 0, 0, 5) + "/clip.mp4", "http://" + string.Join(".", 192, 168, 1, 20) + ":8080/clip.mp4", "http://" + string.Join(".", 169, 254, 7, 7) + "/clip.mp4",
        "http://localhost:8000/clip.mp4", "http://LOCALHOST./clip.mp4", "http://" + "media.localhost" + "/clip.mp4",
    };

    private sealed class Sites(SiteAnswer answer) : IMediaSiteStore
    {
        public SiteAnswer Get(MediaKind kind, string site) => answer;
        public void Set(MediaKind kind, string site, SiteAnswer value) { }
        public bool IsBlocked(string site) => false;
    }

    private sealed class Asker : IMediaAsker, IMusicAsker
    {
        public readonly List<string> Asked = [];
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => Asked.Add(site);
        public void Cancel(MediaKind kind) { }
        public void Ask(string site, Uri url, Action<bool> answered) => Asked.Add(site);
        public void Cancel() { }
    }

    private static (VideoPlayback Video, Asker Asker, List<VideoAddressKind> Told) Video(bool allowLocal, SiteAnswer answer = SiteAnswer.Ask)
    {
        var asker = new Asker();
        var video = new VideoPlayback(new MediaConsent(new Sites(answer), asker)) { AllowLocal = allowLocal };
        var told = new List<VideoAddressKind>();
        video.Refused += (_, why, _) => told.Add(why);
        return (video, asker, told);
    }

    private static IReadOnlyDictionary<string, (Uri Address, bool Loop)> Want(VideoPlayback video, string address) =>
        video.Decide([new VideoWant("face", address, false)], () => { });

    [Theory]
    [MemberData(nameof(OwnNetwork))]
    public void A_video_on_the_own_network_is_refused_with_no_question(string address)
    {
        var (video, asker, told) = Video(allowLocal: false);
        Assert.Empty(Want(video, address));
        Assert.Empty(asker.Asked);
        Assert.False(video.Waiting);
        Assert.Equal([VideoAddressKind.LocalAddress], told);
        Want(video, address);
        Assert.Single(told);
    }

    [Fact]
    public void An_earlier_yes_for_the_site_does_not_let_the_video_start()
    {
        var (video, _, told) = Video(allowLocal: false, SiteAnswer.Play);
        Assert.Empty(Want(video, "http://127.0.0.1:8000/clip.mp4"));
        Assert.Equal([VideoAddressKind.LocalAddress], told);
    }

    [Fact]
    public void With_the_switch_on_the_video_site_is_asked_about()
    {
        var (video, asker, told) = Video(allowLocal: true);
        Want(video, "http://127.0.0.1:8000/clip.mp4");
        Assert.Equal(["127.0.0.1"], asker.Asked);
        Assert.Empty(told);
    }

    [Theory]
    [InlineData("http://media.example.org/clip.mp4", "media.example.org")]
    [InlineData("http://192.0.2.10/clip.mp4", "192.0.2.10")]
    [InlineData("http://notlocalhost.example.org/clip.mp4", "notlocalhost.example.org")]
    public void A_video_address_that_does_not_say_it_is_local_is_asked_about(string address, string site)
    {
        var (video, asker, told) = Video(allowLocal: false);
        Want(video, address);
        Assert.Equal([site], asker.Asked);
        Assert.Empty(told);
    }

    [Fact]
    public void A_click_on_the_refused_face_tells_it_again_and_still_asks_nothing()
    {
        const string address = "http://127.0.0.1:8000/clip.mp4";
        var (video, asker, told) = Video(allowLocal: false);
        Want(video, address);
        Assert.True(video.Stalled("face", address));
        video.Retry("face", address);
        Want(video, address);
        Assert.Equal([VideoAddressKind.LocalAddress, VideoAddressKind.LocalAddress], told);
        Assert.Empty(asker.Asked);
    }

    [Fact]
    public void Switching_on_does_not_start_a_refused_face_by_itself_and_the_next_click_plays_it()
    {
        const string address = "http://127.0.0.1:8000/clip.mp4";
        var (video, _, told) = Video(allowLocal: false, SiteAnswer.Play);
        Assert.Empty(Want(video, address));
        video.AllowLocal = true;
        Assert.Empty(Want(video, address));
        Assert.True(video.Stalled("face", address));   // so a click on it is a retry, not a stop
        video.Retry("face", address);
        Assert.Single(Want(video, address));
        Assert.Equal([VideoAddressKind.LocalAddress], told);
    }

    [Fact]
    public void A_further_site_on_the_own_network_is_not_asked_about()
    {
        const string address = "http://media.example.org/clip.mp4";
        var asker = new Asker();
        var sites = new AllowOne("media.example.org");
        var video = new VideoPlayback(new MediaConsent(sites, asker));
        var told = new List<VideoAddressKind>();
        video.Refused += (_, why, _) => told.Add(why);
        Assert.Single(Want(video, address));
        video.NeedSite("face", new Uri("http://127.0.0.1:9000/list"));
        Assert.Empty(Want(video, address));
        Assert.Empty(asker.Asked);
        Assert.Equal([VideoAddressKind.LocalAddress], told);
    }

    private sealed class AllowOne(string site) : IMediaSiteStore
    {
        public SiteAnswer Get(MediaKind kind, string asked) => asked == site ? SiteAnswer.Play : SiteAnswer.Ask;
        public void Set(MediaKind kind, string asked, SiteAnswer value) { }
        public bool IsBlocked(string asked) => false;
    }

    private sealed class Playback : IMusicPlayback
    {
        public int Plays;
        public void Play(Uri url) => Plays++;
        public void Stop() { }
    }

    private sealed class Prefs(SiteAnswer answer) : IMusicPrefs
    {
        public bool On { get; set; } = true;
        public SiteAnswer AnswerFor(string site) => answer;
        public void SetAnswer(string site, SiteAnswer value) { }
    }

    private static (ParcelMusicController Music, Playback Played, Asker Asker, List<MusicRefusal> Told) Music(bool allowLocal, SiteAnswer answer = SiteAnswer.Ask)
    {
        var asker = new Asker();
        var played = new Playback();
        var music = new ParcelMusicController(played, new Prefs(answer), asker) { AllowLocal = allowLocal };
        var told = new List<MusicRefusal>();
        music.Refused += told.Add;
        return (music, played, asker, told);
    }

    [Theory]
    [MemberData(nameof(OwnNetwork))]
    public void Music_on_the_own_network_is_refused_with_no_question(string address)
    {
        var (music, played, asker, told) = Music(allowLocal: false);
        music.ParcelAddress(address);
        Assert.Empty(asker.Asked);
        Assert.Equal(0, played.Plays);
        Assert.Equal(new Uri(address).Host, Assert.Single(told).Host);
        Assert.False(told[0].Stopped);
        music.ParcelAddress(address);
        music.SwitchChanged();
        Assert.Single(told);
    }

    [Fact]
    public void An_earlier_yes_for_the_site_does_not_let_the_music_start()
    {
        var (music, played, _, told) = Music(allowLocal: false, SiteAnswer.Play);
        music.ParcelAddress("http://127.0.0.1:8000/stream");
        Assert.Equal(0, played.Plays);
        Assert.Single(told);
    }

    [Fact]
    public void With_the_switch_on_the_music_site_is_asked_about()
    {
        var (music, _, asker, told) = Music(allowLocal: true);
        music.ParcelAddress("http://127.0.0.1:8000/stream");
        Assert.Equal(["127.0.0.1"], asker.Asked);
        Assert.Empty(told);
    }

    [Fact]
    public void Switching_it_on_after_the_refusal_brings_the_question()
    {
        var (music, _, asker, _) = Music(allowLocal: false);
        music.ParcelAddress("http://127.0.0.1:8000/stream");
        music.AllowLocal = true;
        Assert.Equal(["127.0.0.1"], asker.Asked);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_hand_off_to_own_network_numbers_on_another_site_is_refused_and_not_asked_about(bool playlist)
    {
        var listener = new TcpListener(IPAddress.Parse("127.0.0.2"), 0);
        listener.Start();
        try
        {
            string to = "http://127.0.0.1:9/inside";
            string body = $"[playlist]\r\nFile1={to}\r\n";
            string answer = playlist
                ? $"HTTP/1.0 200 OK\r\nContent-Type: audio/x-scpls\r\nContent-Length: {body.Length}\r\n\r\n{body}"
                : $"HTTP/1.0 302 Found\r\nLocation: {to}\r\nContent-Length: 0\r\n\r\n";
            _ = Task.Run(async () =>
            {
                using var client = await listener.AcceptTcpClientAsync();
                var stream = client.GetStream();
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                    if (await stream.ReadAsync(one) == 0) return; else head.Append((char)one[0]);
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer));
            });
            using var player = new RadioPlayer(null, ip => ip.Equals(IPAddress.Loopback));
            // no other site is allowed yet: without the check this would end in a question about 127.0.0.1
            player.Play(new Uri($"http://{string.Join(".", 127, 0, 0, 2)}:{((IPEndPoint)listener.LocalEndpoint).Port}/go"), _ => false);
            var stop = DateTime.UtcNow.AddSeconds(60);
            while (player.State is RadioState.Connecting && DateTime.UtcNow < stop)
                await Task.Delay(20);
            Assert.Null(player.SiteNeeded);
            Assert.Equal(new MusicRefusal("127.0.0.1", Stopped: false), player.Refusal);
        }
        finally { listener.Stop(); }
    }

    // the Godot host is not compiled into the tests: its lines are pinned by reading the source
    [Fact]
    public void The_viewer_hands_the_switch_to_both_places_that_ask()
    {
        string host = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot");
        Assert.Matches(new Regex(@"MediaLocalNetworkSwitch\.Apply\(_parcelMusic, settings\);[^\n]*\n\s*_parcelMusic\.ParcelAddress\("), File.ReadAllText(Path.Combine(host, "Main.Music.cs")));
        Assert.Matches(new Regex(@"MediaLocalNetworkSwitch\.Apply\(video, UserSettings\(null\)\);[\s\S]*?video\.Decide\("), File.ReadAllText(Path.Combine(host, "Main.MediaSurfaces.cs")));
    }
}
