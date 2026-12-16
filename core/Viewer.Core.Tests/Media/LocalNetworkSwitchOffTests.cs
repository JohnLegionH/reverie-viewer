// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Core.Music;
using Viewer.Core.Tests.Music;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>Switching "Allow media from my own network" off stops video and parcel music that are already playing from an address on the person's own network, and nothing else.</summary>
public sealed class LocalNetworkSwitchOffTests
{
    private static async Task<bool> Until(Func<bool> done, int seconds = 30)
    {
        var stop = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < stop)
            await Task.Delay(20);
        return done();
    }

    // ---- music

    [Fact]
    public async Task Music_playing_from_the_own_network_stops_when_the_switch_goes_off()
    {
        using var server = new TestRadioServer();
        using var player = new RadioPlayer { AllowLocal = true };
        player.Play(server.Url("/mp3"));
        Assert.True(await Until(() => player.State == RadioState.Playing, 60));
        player.AllowLocal = false;
        Assert.Equal(RadioState.Failed, player.State);
        Assert.Equal(new MusicRefusal("127.0.0.1", Stopped: true), player.Refusal);
        Assert.True(await Until(() => server.Open == 0), "the connection was not closed");
        Assert.True(await Until(() => player.Output.Read(new float[2], 1) == 0), "decoded music was left to play out");
    }

    [Fact]
    public async Task Music_from_a_name_that_resolves_to_the_own_network_stops_too()
    {
        using var server = new TestRadioServer();
        using var player = new RadioPlayer((_, _) => Task.FromResult(new[] { IPAddress.Loopback })) { AllowLocal = true };
        player.Play(new Uri($"http://radio.example.org:{server.Port}/mp3"));
        Assert.True(await Until(() => player.State == RadioState.Playing, 60));
        player.AllowLocal = false;
        Assert.Equal(new MusicRefusal("radio.example.org", Stopped: true), player.Refusal);
        Assert.True(await Until(() => server.Open == 0), "the connection was not closed");
    }

    [Fact]
    public async Task Music_from_a_public_address_plays_on_when_the_switch_goes_off()
    {
        // the classifier is told that nothing is local, so the loopback server stands for a public station
        using var server = new TestRadioServer();
        using var player = new RadioPlayer(null, _ => false) { AllowLocal = true };
        player.Play(server.Url("/mp3"));
        Assert.True(await Until(() => player.State == RadioState.Playing, 60));
        player.AllowLocal = false;
        Assert.Equal(RadioState.Playing, player.State);
        Assert.Null(player.Refusal);
    }

    private sealed class Playback(RadioPlayer radio) : IMusicPlayback
    {
        public void Play(Uri url) => radio.Play(url);
        public void Stop() => radio.Stop();
        public string? SiteNeeded => radio.SiteNeeded;
        public MusicRefusal? Refusal => radio.Refusal;
    }

    private sealed class Prefs : IMusicPrefs
    {
        public bool On { get; set; } = true;
        public SiteAnswer AnswerFor(string site) => SiteAnswer.Play;
        public void SetAnswer(string site, SiteAnswer value) { }
    }

    private sealed class NoAsker : IMusicAsker
    {
        public void Ask(string site, Uri url, Action<bool> answered) { }
    }

    [Fact]
    public async Task The_person_is_told_once_that_the_music_was_stopped_and_switching_back_on_plays_it_again()
    {
        using var server = new TestRadioServer();
        using var player = new RadioPlayer();
        var music = new ParcelMusicController(new Playback(player), new Prefs(), new NoAsker());
        var told = new List<MusicRefusal>();
        music.Refused += told.Add;
        string address = server.Url("/mp3").ToString();
        // the order of a frame in the viewer: the switch to the player, the switch to the controller, then the address
        async Task<bool> Frames(bool on, Func<bool> done) => await Until(() =>
        {
            player.AllowLocal = on;
            music.AllowLocal = on;
            music.ParcelAddress(address);
            return done();
        }, 60);
        Assert.True(await Frames(true, () => player.State == RadioState.Playing));
        Assert.True(await Frames(false, () => told.Count > 0));
        music.ParcelAddress(address);
        Assert.Equal([new MusicRefusal("127.0.0.1", Stopped: true)], told);
        Assert.False(music.IsPlaying);
        Assert.True(await Until(() => server.Open == 0));
        Assert.True(await Frames(true, () => player.State == RadioState.Playing), "the music did not come back");
    }

    // ---- video: the gate

    /// <summary>A server on loopback that answers with a video head and then either a short whole body or bytes for as long as the connection lasts.</summary>
    private sealed class Site : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private int _open;

        public Site(bool endless)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        Interlocked.Increment(ref _open);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var c = client;
                                var stream = c.GetStream();
                                var head = new StringBuilder();
                                var one = new byte[1];
                                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                                    if (await stream.ReadAsync(one, _stop.Token) == 0) return; else head.Append((char)one[0]);
                                await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nConnection: close\r\n" + (endless ? "\r\n" : "Content-Length: 4\r\n\r\nclip")), _stop.Token);
                                while (endless)
                                {
                                    await stream.WriteAsync(new byte[512], _stop.Token);
                                    await Task.Delay(30, _stop.Token);
                                }
                            }
                            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
                            finally { Interlocked.Decrement(ref _open); }
                        });
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Open => Volatile.Read(ref _open);
        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }

    private sealed class Rig : IDisposable
    {
        public readonly ConcurrentQueue<(Uri Address, GateRefusal Why)> Refused = new();
        public volatile bool AllowLocal = true;
        public readonly SiteGate Gate;
        public readonly HttpClient Client;

        public Rig(Func<IPAddress, bool>? isLocal = null)
        {
            Gate = new SiteGate(_ => true, _ => { }, refused: (a, why) => Refused.Enqueue((a, why)), allowLocal: () => AllowLocal,
                resolver: (_, _) => Task.FromResult(new[] { IPAddress.Loopback }), isLocal: isLocal);
            Client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy(Gate.Proxy), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        }

        public void Dispose() { Client.Dispose(); Gate.Dispose(); }
    }

    [Theory]
    [InlineData("127.0.0.1")]
    [InlineData("media.example.org")]
    public async Task A_video_connection_to_the_own_network_is_cut_and_reported_when_the_switch_goes_off(string host)
    {
        using var site = new Site(endless: true);
        using var rig = new Rig();
        using var reply = await rig.Client.GetAsync($"http://{host}:{site.Port}/clip.mp4", HttpCompletionOption.ResponseHeadersRead);
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        using var body = await reply.Content.ReadAsStreamAsync();
        Assert.True(await body.ReadAsync(new byte[256]) > 0);
        rig.AllowLocal = false;
        bool ended = false;
        _ = Task.Run(async () =>
        {
            try { while (await body.ReadAsync(new byte[4096]) > 0) { } }
            catch (Exception e) when (e is IOException or HttpRequestException or ObjectDisposedException or OperationCanceledException) { }
            Volatile.Write(ref ended, true);
        });
        Assert.True(await Until(() => Volatile.Read(ref ended), 15), "the engine's connection was not cut");
        Assert.True(await Until(() => site.Open == 0, 15), "the connection to the server was not cut");
        var (address, why) = Assert.Single(rig.Refused);
        Assert.Equal(GateRefusal.LocalStopped, why);
        Assert.Equal(host, address.Host);
    }

    [Fact]
    public async Task A_clip_from_the_own_network_that_was_already_fetched_whole_is_reported_too()
    {
        // the engine may be playing from what it buffered, with no connection open
        using var site = new Site(endless: false);
        using var rig = new Rig();
        Assert.Equal("clip", await rig.Client.GetStringAsync($"http://127.0.0.1:{site.Port}/clip.mp4"));
        rig.AllowLocal = false;
        Assert.True(await Until(() => !rig.Refused.IsEmpty, 15), "nothing was reported");
        Assert.Equal(GateRefusal.LocalStopped, Assert.Single(rig.Refused).Why);
    }

    [Fact]
    public async Task A_video_from_a_public_address_plays_on_when_the_switch_goes_off()
    {
        using var site = new Site(endless: true);
        using var rig = new Rig(isLocal: _ => false);
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{site.Port}/clip.mp4", HttpCompletionOption.ResponseHeadersRead);
        using var body = await reply.Content.ReadAsStreamAsync();
        rig.AllowLocal = false;
        // proving that something does not happen: a real wait, many times the gate's own look at the switch
        var until = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < until)
            Assert.True(await body.ReadAsync(new byte[512]) > 0);
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task A_switch_turned_off_while_the_gate_is_looking_a_name_up_stops_that_request_before_it_connects()
    {
        using var site = new Site(endless: false);
        var asked = new TaskCompletionSource();
        var answer = new TaskCompletionSource<IPAddress[]>();
        bool allow = true;
        using var gate = new SiteGate(_ => true, _ => { }, allowLocal: () => Volatile.Read(ref allow),
            resolver: (_, _) => { asked.TrySetResult(); return answer.Task; });
        using var client = new HttpClient(new HttpClientHandler { Proxy = new WebProxy(gate.Proxy), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        var request = client.GetAsync($"http://media.example.org:{site.Port}/clip.mp4");
        await asked.Task;
        Volatile.Write(ref allow, false);
        answer.SetResult([IPAddress.Loopback]);
        using var reply = await request;
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
    }

    [Fact]
    public void Switching_off_while_the_music_question_for_own_network_numbers_is_open_takes_the_question_away()
    {
        var asker = new OpenAsker();
        var music = new ParcelMusicController(new Idle(), new Unanswered(), asker) { AllowLocal = true };
        var told = new List<MusicRefusal>();
        music.Refused += told.Add;
        music.ParcelAddress("http://127.0.0.1:8000/stream");
        Assert.True(asker.Open);
        music.AllowLocal = false;
        Assert.False(asker.Open);
        Assert.Equal([new MusicRefusal("127.0.0.1", Stopped: false)], told);
    }

    [Fact]
    public void Music_turned_off_and_on_again_in_Preferences_tells_the_refusal_again()
    {
        var prefs = new Unanswered();
        var music = new ParcelMusicController(new Idle(), prefs, new OpenAsker());
        var told = new List<MusicRefusal>();
        music.Refused += told.Add;
        music.ParcelAddress("http://127.0.0.1:8000/stream");
        Assert.Single(told);
        prefs.On = false;
        music.SwitchChanged();
        prefs.On = true;
        music.SwitchChanged();
        Assert.Equal(2, told.Count);
    }

    private sealed class OpenAsker : IMusicAsker
    {
        public bool Open;
        public void Ask(string site, Uri url, Action<bool> answered) => Open = true;
        public void Cancel() => Open = false;
    }

    private sealed class Unanswered : IMusicPrefs
    {
        public bool On { get; set; } = true;
        public SiteAnswer AnswerFor(string site) => SiteAnswer.Ask;
        public void SetAnswer(string site, SiteAnswer value) { }
    }

    private sealed class Idle : IMusicPlayback
    {
        public void Play(Uri url) { }
        public void Stop() { }
    }

    // a stream or clip may have been requested from there and never have played: the words must be true then too
    [Theory]
    [InlineData("media.refused.localstopped", "video")]
    [InlineData("music.refused.localstopped", "music")]
    public void The_words_for_a_stop_do_not_claim_that_anything_was_playing(string key, string what)
    {
        string words = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Shell", "Strings", "en.json"));
        var line = Regex.Match(words, "\"" + Regex.Escape(key) + "\": \"((?:[^\"\\\\]|\\\\.)*)\"").Groups[1].Value.Replace("\\\"", "\"");
        Assert.Equal($"The {what} at {{0}} was stopped. Its address leads to your own network (this computer, your home or office network, or another local address), and \"Allow media from my own network\" in Preferences > Sound has been switched off.", line);
    }

    // ---- video: what the person is told

    private sealed class Sites : IMediaSiteStore
    {
        public SiteAnswer Get(MediaKind kind, string site) => SiteAnswer.Play;
        public void Set(MediaKind kind, string site, SiteAnswer value) { }
        public bool IsBlocked(string site) => false;
    }

    private sealed class Asker : IMediaAsker
    {
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) { }
        public void Cancel(MediaKind kind) { }
    }

    [Fact]
    public void A_playing_video_at_own_network_numbers_is_told_as_stopped_and_not_as_never_requested()
    {
        var video = new VideoPlayback(new MediaConsent(new Sites(), new Asker())) { AllowLocal = true };
        var told = new List<VideoAddressKind>();
        video.Refused += (_, why, _) => told.Add(why);
        VideoWant[] want = [new("face", "http://127.0.0.1:8000/clip.mp4", true)];
        Assert.Single(video.Decide(want, () => { }));
        video.AllowLocal = false;
        Assert.Empty(video.Decide(want, () => { }));
        video.Decide(want, () => { });
        Assert.Equal([VideoAddressKind.LocalStopped], told);
    }

    private sealed class Link : IHelperLink
    {
        public readonly Queue<string> Lines = new();
        public void Send(string line) { }
        public bool TryReceive(out string line) => Lines.TryDequeue(out line!);
        public bool HasExited => false;
        public void Dispose() { }
    }

    [Fact]
    public void The_helpers_word_for_a_stopped_video_reaches_the_viewer()
    {
        var link = new Link();
        using var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        Assert.NotNull(client.Open("face", 16, 16));
        var told = new List<VideoAddressKind>();
        client.Refused += (_, why, _) => told.Add(why);
        link.Lines.Enqueue("refused 1 localstopped http://media.example.org/clip.mp4");
        client.Poll();
        Assert.Equal([VideoAddressKind.LocalStopped], told);
    }

    // the helper program's line and the Godot host's choice of words are not compiled into the tests: pinned by reading the source
    [Fact]
    public void The_helper_says_it_and_the_viewer_has_the_words_for_it()
    {
        string program = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.MediaHelper", "Program.cs"));
        Assert.Contains("GateRefusal.LocalStopped => \"localstopped\"", program);
        string host = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.MediaVideo.cs"));
        Assert.Matches(new Regex(@"VideoAddressKind\.LocalStopped => ""media\.refused\.localstopped"","), host);
        string words = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Shell", "Strings", "en.json"));
        Assert.Contains("\"media.refused.localstopped\":", words);
        Assert.Contains("\"music.refused.localstopped\":", words);
    }
}
