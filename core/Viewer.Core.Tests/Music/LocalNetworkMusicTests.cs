// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.RegularExpressions;
using Viewer.Core.Music;
using Viewer.Shell;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Music;

/// <summary>
/// Parcel music and addresses on the person's own network: refused unless "Allow media from my own network" is on, judged on the addresses
/// the player connects to, for the parcel's own address and for every redirect and playlist entry. A refused address must leave its server
/// with no connection at all. 127.0.0.2 stands for a public address where a test needs one (the classifier is told so).
/// </summary>
public sealed class LocalNetworkMusicTests
{
    private sealed class Site : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private int _connections;

        public Site(string bind = "127.0.0.1")
        {
            _listener = new TcpListener(IPAddress.Parse(bind), 0);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        Interlocked.Increment(ref _connections);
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
                                await stream.WriteAsync(Encoding.ASCII.GetBytes(Answer), _stop.Token);
                            }
                            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
                        });
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public string Answer { get; set; } = "HTTP/1.0 404 Not Found\r\nContent-Length: 0\r\n\r\n";
        public void MovedTo(string to) => Answer = $"HTTP/1.0 302 Found\r\nLocation: {to}\r\nContent-Length: 0\r\n\r\n";
        public void Lists(string entry)
        {
            string body = $"[playlist]\r\nFile1={entry}\r\n";
            Answer = $"HTTP/1.0 200 OK\r\nContent-Type: audio/x-scpls\r\nContent-Length: {body.Length}\r\n\r\n{body}";
        }
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Connections => Volatile.Read(ref _connections);
        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }

    private static Task<IPAddress[]> Resolves(params string[] addresses) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray());
    private static bool OnlyLoopbackOneIsLocal(IPAddress ip) => ip.Equals(IPAddress.Loopback);

    /// <summary>Waits until the player has come to an end of its own: refused or failed, or asking about a site.</summary>
    private static async Task Settled(RadioPlayer player)
    {
        var stop = DateTime.UtcNow.AddSeconds(60);
        while (player.State is RadioState.Connecting or RadioState.Playing && DateTime.UtcNow < stop)
            await Task.Delay(20);
    }

    [Fact]
    public async Task A_loopback_address_is_refused_with_no_connection()
    {
        using var site = new Site();
        using var player = new RadioPlayer();
        player.Play(new Uri($"http://127.0.0.1:{site.Port}/stream"));
        await Settled(player);
        Assert.Equal(0, site.Connections);
        Assert.Equal(RadioState.Failed, player.State);
        Assert.Equal(new MusicRefusal("127.0.0.1", Stopped: false), player.Refusal);
    }

    [Fact]
    public async Task A_name_that_resolves_to_a_local_address_is_refused_with_no_connection()
    {
        using var site = new Site();
        using var player = new RadioPlayer((_, _) => Resolves("127.0.0.1"));
        player.Play(new Uri($"http://radio.example.org:{site.Port}/stream"));
        await Settled(player);
        Assert.Equal(new MusicRefusal("radio.example.org", Stopped: false), player.Refusal);
        Assert.Equal(0, site.Connections);
    }

    [Fact]
    public async Task A_name_that_resolves_to_a_public_and_a_local_address_is_refused()
    {
        using var site = new Site();
        using var player = new RadioPlayer((_, _) => Resolves("192.0.2.10", "127.0.0.1"));
        player.Play(new Uri($"http://radio.example.org:{site.Port}/stream"));
        await Settled(player);
        Assert.Equal(new MusicRefusal("radio.example.org", Stopped: false), player.Refusal);
        Assert.Equal(0, site.Connections);
    }

    [Fact]
    public async Task A_name_is_looked_up_once_and_the_player_connects_to_the_address_it_checked()
    {
        using var stand = new Site("127.0.0.2");
        int lookups = 0;
        using var player = new RadioPlayer((_, _) => Resolves(Interlocked.Increment(ref lookups) == 1 ? "127.0.0.2" : "127.0.0.1"), OnlyLoopbackOneIsLocal);
        player.Play(new Uri($"http://radio.example.org:{stand.Port}/stream"));
        await Settled(player);
        Assert.Equal(1, stand.Connections);
        Assert.Equal(1, lookups);
        Assert.Null(player.Refusal);
    }

    [Fact]
    public async Task A_redirect_on_the_same_site_to_a_name_that_has_turned_local_is_refused()
    {
        using var target = new Site();
        using var stand = new Site("127.0.0.2");
        stand.MovedTo($"http://radio.example.org:{target.Port}/inside");
        int lookups = 0;
        using var player = new RadioPlayer((_, _) => Resolves(Interlocked.Increment(ref lookups) == 1 ? "127.0.0.2" : "127.0.0.1"), OnlyLoopbackOneIsLocal);
        player.Play(new Uri($"http://radio.example.org:{stand.Port}/stream"));
        await Settled(player);
        Assert.Equal(new MusicRefusal("radio.example.org", Stopped: false), player.Refusal);
        Assert.Equal(1, stand.Connections);
        Assert.Equal(0, target.Connections);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_hand_off_from_an_allowed_site_to_an_own_network_number_is_refused(bool playlist)
    {
        using var target = new Site();
        using var stand = new Site("127.0.0.2");
        string to = $"http://127.0.0.1:{target.Port}/inside";
        if (playlist) stand.Lists(to); else stand.MovedTo(to);
        using var player = new RadioPlayer(null, OnlyLoopbackOneIsLocal);
        player.Play(new Uri($"http://{string.Join(".", 127, 0, 0, 2)}:{stand.Port}/go"), _ => true);
        await Settled(player);
        Assert.Equal(1, stand.Connections);
        Assert.Equal(0, target.Connections);
        Assert.Equal(new MusicRefusal("127.0.0.1", Stopped: false), player.Refusal);
    }

    [Fact]
    public async Task A_hand_off_to_an_https_address_written_as_own_network_numbers_is_refused_with_no_connection()
    {
        using var target = new Site();
        using var stand = new Site("127.0.0.2");
        stand.MovedTo($"https://127.0.0.1:{target.Port}/inside");
        using var player = new RadioPlayer(null, OnlyLoopbackOneIsLocal);
        player.Play(new Uri($"http://{string.Join(".", 127, 0, 0, 2)}:{stand.Port}/go"), _ => true);
        await Settled(player);
        Assert.Equal(1, stand.Connections);
        Assert.Equal(0, target.Connections);
        Assert.Equal(new MusicRefusal("127.0.0.1", Stopped: false), player.Refusal);
    }

    [Fact]
    public async Task A_hand_off_to_an_https_name_that_resolves_to_a_local_address_is_refused_with_no_connection()
    {
        using var target = new Site();
        using var stand = new Site("127.0.0.2");
        stand.MovedTo($"https://inside.example.org:{target.Port}/inside");
        using var player = new RadioPlayer((_, _) => Resolves("127.0.0.1"), OnlyLoopbackOneIsLocal);
        player.Play(new Uri($"http://{string.Join(".", 127, 0, 0, 2)}:{stand.Port}/go"), _ => true);
        await Settled(player);
        Assert.Equal(1, stand.Connections);
        Assert.Equal(0, target.Connections);
        Assert.Equal(new MusicRefusal("inside.example.org", Stopped: false), player.Refusal);
    }

    [Fact]
    public async Task With_the_switch_on_a_loopback_stream_plays()
    {
        using var server = new TestRadioServer();
        using var player = new RadioPlayer { AllowLocal = true };
        player.Play(server.Url("/mp3"));
        var stop = DateTime.UtcNow.AddSeconds(60);
        while (player.State != RadioState.Playing && DateTime.UtcNow < stop)
            await Task.Delay(20);
        Assert.Equal(RadioState.Playing, player.State);
        Assert.Null(player.Refusal);
    }

    private sealed class MemoryStore(string text) : ISettingsStore
    {
        private string _text = text;
        public string? Read() => _text;
        public bool Write(string json) { _text = json; return true; }
    }

    private sealed class Playback : IMusicPlayback
    {
        public int Plays, Stops;
        public MusicRefusal? Refusal { get; set; }
        public void Play(Uri url) => Plays++;
        public void Stop() { Stops++; Refusal = null; }
    }

    private sealed class Prefs : IMusicPrefs
    {
        public bool On { get; set; } = true;
        public SiteAnswer AnswerFor(string site) => SiteAnswer.Play;
        public void SetAnswer(string site, SiteAnswer answer) { }
    }

    private sealed class Asker : IMusicAsker
    {
        public void Ask(string site, Uri url, Action<bool> answered) { }
    }

    [Fact]
    public void A_refusal_from_the_player_stops_the_music_and_is_told_once()
    {
        var playback = new Playback();
        var controller = new ParcelMusicController(playback, new Prefs(), new Asker());
        var told = new List<MusicRefusal>();
        controller.Refused += told.Add;
        const string address = "http://radio.example.org/stream";
        controller.ParcelAddress(address);
        playback.Refusal = new MusicRefusal("radio.example.org", Stopped: false);
        controller.ParcelAddress(address);
        controller.ParcelAddress(address);
        controller.SwitchChanged();
        controller.ParcelAddress(address);
        Assert.Equal([new MusicRefusal("radio.example.org", Stopped: false)], told);
        Assert.False(controller.IsPlaying);
        Assert.Equal(1, playback.Plays);
        Assert.Equal(1, playback.Stops);
    }

    [Fact]
    public void A_click_on_the_music_control_after_a_refusal_tries_again()
    {
        var playback = new Playback();
        var controller = new ParcelMusicController(playback, new Prefs(), new Asker());
        const string address = "http://radio.example.org/stream";
        controller.ParcelAddress(address);
        playback.Refusal = new MusicRefusal("radio.example.org", Stopped: false);
        controller.ParcelAddress(address);
        Assert.False(controller.IsPlaying);
        controller.Toggle();
        Assert.True(controller.IsPlaying);
        Assert.Equal(2, playback.Plays);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_persons_switch_is_handed_to_the_player(bool on)
    {
        using var player = new RadioPlayer { AllowLocal = !on };
        var settings = new Viewer.Shell.SettingsService(new MemoryStore("{\"" + AudioLevels.MediaLocalNetwork.Key + "\":" + (on ? "true" : "false") + "}"));
        MediaLocalNetworkSwitch.Apply(player, settings);
        Assert.Equal(on, player.AllowLocal);
    }

    // the Godot host is not compiled into the tests: its two lines are pinned by reading the source
    [Fact]
    public void The_viewer_hands_the_switch_over_every_frame_and_shows_the_refusal()
    {
        string host = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.Music.cs"));
        Assert.Matches(new Regex(@"MediaLocalNetworkSwitch\.Apply\(_radio!?, settings\);"), host);
        Assert.Matches(new Regex(@"_parcelMusic\.Refused \+= "), host);
        Assert.Contains("\"music.refused.localaddress\"", host);
        string words = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Shell", "Strings", "en.json"));
        Assert.Contains("\"music.refused.localaddress\":", words);
    }
}
