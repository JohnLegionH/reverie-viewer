// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Core.Music;
using Viewer.Core.Tests.Music;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// Media that started on the person's own network and went on to a public address: switching "Allow media from my own network" off leaves
/// it playing, since where it plays from now is not their network.
/// </summary>
public sealed class OwnNetworkHandOffTests
{
    private static async Task<bool> Until(Func<bool> done, int seconds = 30)
    {
        var stop = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < stop)
            await Task.Delay(20);
        return done();
    }

    // every server here is on loopback: the classifier calls only this second address local, so a name that also resolves to it stands for a
    // host at home and one that does not for a public one
    private static readonly IPAddress Home = IPAddress.Parse("192.0.2.1");

    private static Task<IPAddress[]> Resolve(string name, CancellationToken token) =>
        Task.FromResult(name == "home.example.org" ? new[] { IPAddress.Loopback, Home } : [IPAddress.Loopback]);

    [Fact]
    public async Task Music_handed_from_the_own_network_to_a_public_address_plays_on()
    {
        using var server = new TestRadioServer();
        using var player = new RadioPlayer(Resolve, Home.Equals) { AllowLocal = true };
        // the playlist is at home; the stream it names is not
        player.Play(new Uri($"http://home.example.org:{server.Port}/list.pls"), _ => true);
        Assert.True(await Until(() => player.State == RadioState.Playing, 60));
        player.AllowLocal = false;
        Assert.Equal(RadioState.Playing, player.State);
        Assert.Null(player.Refusal);
    }

    // ---- video: the gate

    /// <summary>/go answers with a redirect to <see cref="To"/>; /moving does too and then, like /live, sends bytes for as long as the connection
    /// lasts; /403 and /404 answer with that status; anything else a short video.</summary>
    private sealed class Site : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public Site()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        _ = Task.Run(() => Serve(client));
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public string To = "";
        /// <summary>/slow sends its whole short video and then keeps the connection until this is set.</summary>
        public readonly TaskCompletionSource Close = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

        private async Task Serve(TcpClient client)
        {
            try
            {
                using var c = client;
                var stream = client.GetStream();
                var head = new StringBuilder();
                var one = new byte[1];
                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                    if (await stream.ReadAsync(one, _stop.Token) == 0) return; else head.Append((char)one[0]);
                string[] asked = head.ToString().Split(' ');
                string path = asked[1];
                string answer = path is "/go" or "/held" ? $"HTTP/1.1 302 Found\r\nLocation: {To}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
                    : path == "/moving" ? $"HTTP/1.1 300 Multiple Choices\r\nLocation: {To}\r\nConnection: close\r\n\r\n"
                    : path is "/403" or "/404" ? $"HTTP/1.1 {path[1..]} No\r\nContent-Type: text/html\r\nContent-Length: 4\r\nConnection: close\r\n\r\ngone"
                    : "HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nConnection: close\r\n" + (path == "/live" ? "\r\n" : "Content-Length: 4\r\n\r\n" + (asked[0] == "HEAD" ? "" : "clip"));
                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer), _stop.Token);
                if (path is "/slow" or "/held")
                    await Close.Task.WaitAsync(_stop.Token);
                while (path is "/live" or "/moving")
                {
                    await stream.WriteAsync(new byte[512], _stop.Token);
                    await Task.Delay(30, _stop.Token);
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
        }

        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }

    private sealed class Rig : IDisposable
    {
        public readonly ConcurrentQueue<GateRefusal> Refused = new();
        public volatile bool AllowLocal = true;
        public int Left;
        public readonly SiteGate Gate;
        public readonly HttpClient Client;

        public Rig()
        {
            Gate = new SiteGate(_ => true, _ => { }, TestGate.Token, refused: (_, why) => Refused.Enqueue(why), allowLocal: () => AllowLocal, resolver: Resolve, isLocal: Home.Equals)
            {
                LeftOwnNetwork = () => Interlocked.Increment(ref Left),
            };
            Client = new HttpClient(new HttpClientHandler { Proxy = TestGate.Proxy(Gate), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(30) };
        }

        public void Dispose() { Client.Dispose(); Gate.Dispose(); }
    }

    [Fact]
    public async Task A_video_redirected_from_the_own_network_to_a_public_address_is_not_stopped()
    {
        using var site = new Site();
        site.To = $"http://media.example.org:{site.Port}/live";
        using var rig = new Rig();
        using (var moved = await rig.Client.GetAsync($"http://home.example.org:{site.Port}/go"))
            Assert.Equal(HttpStatusCode.Found, moved.StatusCode);
        using var reply = await rig.Client.GetAsync(site.To, HttpCompletionOption.ResponseHeadersRead);
        using var body = await reply.Content.ReadAsStreamAsync();
        Assert.True(await body.ReadAsync(new byte[256]) > 0);
        Assert.True(await Until(() => Volatile.Read(ref rig.Left) == 1, 15), "the gate did not say the video left the own network");
        rig.AllowLocal = false;
        // proving that something does not happen: a real wait, many times the gate's own look at the switch
        var until = DateTime.UtcNow.AddSeconds(2);
        while (DateTime.UtcNow < until)
            Assert.True(await body.ReadAsync(new byte[512]) > 0);
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task A_stream_still_open_to_the_own_network_is_cut_even_after_a_public_fetch()
    {
        using var site = new Site();
        using var rig = new Rig();
        using var reply = await rig.Client.GetAsync($"http://home.example.org:{site.Port}/live", HttpCompletionOption.ResponseHeadersRead);
        using var body = await reply.Content.ReadAsStreamAsync();
        Assert.True(await body.ReadAsync(new byte[256]) > 0);
        Assert.Equal("clip", await rig.Client.GetStringAsync($"http://media.example.org:{site.Port}/clip.mp4"));
        rig.AllowLocal = false;
        Assert.True(await Until(() => !rig.Refused.IsEmpty, 15), "nothing was reported");
        Assert.Equal(GateRefusal.LocalStopped, Assert.Single(rig.Refused));
        Assert.Equal(0, rig.Left);
    }

    [Fact]
    public async Task A_home_server_that_is_slow_to_close_does_not_keep_the_public_video_at_home()
    {
        using var site = new Site();
        using var rig = new Rig();
        // the short answer is whole, but the home server has not closed when the public address is fetched
        using var first = await rig.Client.GetAsync($"http://home.example.org:{site.Port}/slow", HttpCompletionOption.ResponseHeadersRead);
        using var body = await first.Content.ReadAsStreamAsync();
        await body.ReadExactlyAsync(new byte[4]);
        Assert.Equal("clip", await rig.Client.GetStringAsync($"http://media.example.org:{site.Port}/clip.mp4"));
        site.Close.SetResult();
        Assert.True(await Until(() => Volatile.Read(ref rig.Left) == 1, 15), "the gate did not say the video left the own network");
        rig.AllowLocal = false;
        await Task.Delay(TimeSpan.FromSeconds(2));   // proving that something does not happen
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task A_home_redirect_whose_public_target_has_not_answered_yet_is_not_reported_as_stopped()
    {
        using var site = new Site();
        site.To = $"http://media.example.org:{site.Port}/clip.mp4";
        using var rig = new Rig();
        using (var moved = await rig.Client.GetAsync($"http://home.example.org:{site.Port}/go"))
            Assert.Equal(HttpStatusCode.Found, moved.StatusCode);
        rig.AllowLocal = false;
        await Task.Delay(TimeSpan.FromSeconds(2));   // proving that something does not happen
        Assert.Empty(rig.Refused);
    }

    /// <summary>Reads a stream until it ends or breaks; true when it did inside the time.</summary>
    private static async Task<bool> Ends(Stream body, int seconds = 15)
    {
        var read = Task.Run(async () =>
        {
            try { while (await body.ReadAsync(new byte[512]) > 0) { } }
            catch (Exception e) when (e is IOException or HttpRequestException or ObjectDisposedException) { }
        });
        return await Task.WhenAny(read, Task.Delay(TimeSpan.FromSeconds(seconds))) == read;
    }

    [Fact]
    public async Task A_redirect_from_the_own_network_that_keeps_sending_is_cut_at_switch_off()
    {
        using var site = new Site();
        site.To = $"http://media.example.org:{site.Port}/clip.mp4";
        using var rig = new Rig();
        using var reply = await rig.Client.GetAsync($"http://home.example.org:{site.Port}/moving", HttpCompletionOption.ResponseHeadersRead);
        using var body = await reply.Content.ReadAsStreamAsync();
        Assert.True(await body.ReadAsync(new byte[256]) > 0);
        rig.AllowLocal = false;
        Assert.True(await Ends(body), "the home server's bytes still arrive");
        Assert.Equal(GateRefusal.LocalStopped, Assert.Single(rig.Refused));
    }

    [Theory]
    [InlineData("GET", "/403")]
    [InlineData("GET", "/404")]
    [InlineData("HEAD", "/clip.mp4")]
    public async Task A_public_answer_that_brings_no_media_does_not_leave_the_own_network(string method, string path)
    {
        using var site = new Site();
        using var rig = new Rig();
        Assert.Equal("clip", await rig.Client.GetStringAsync($"http://home.example.org:{site.Port}/clip.mp4"));
        using (var request = new HttpRequestMessage(new HttpMethod(method), $"http://media.example.org:{site.Port}{path}"))
        using (var answer = await rig.Client.SendAsync(request))
            await answer.Content.ReadAsByteArrayAsync();
        rig.AllowLocal = false;
        Assert.True(await Until(() => !rig.Refused.IsEmpty, 15), "nothing was reported");
        Assert.Equal(GateRefusal.LocalStopped, Assert.Single(rig.Refused));
        Assert.Equal(0, rig.Left);
    }

    [Fact]
    public async Task A_home_redirect_that_is_slow_to_close_does_not_keep_the_public_video_at_home()
    {
        using var site = new Site();
        site.To = $"http://media.example.org:{site.Port}/clip.mp4";
        using var rig = new Rig();
        using (var moved = await rig.Client.GetAsync($"http://home.example.org:{site.Port}/held"))
            Assert.Equal(HttpStatusCode.Found, moved.StatusCode);
        Assert.Equal("clip", await rig.Client.GetStringAsync(site.To));
        Assert.Equal(0, Volatile.Read(ref rig.Left));
        site.Close.SetResult();
        Assert.True(await Until(() => Volatile.Read(ref rig.Left) == 1, 15), "the gate did not say the video left the own network");
    }

    [Fact]
    public async Task A_stream_still_open_to_the_own_network_is_cut_after_a_later_redirect_from_it()
    {
        using var site = new Site();
        site.To = $"http://media.example.org:{site.Port}/clip.mp4";
        using var rig = new Rig();
        using var reply = await rig.Client.GetAsync($"http://home.example.org:{site.Port}/live", HttpCompletionOption.ResponseHeadersRead);
        using var body = await reply.Content.ReadAsStreamAsync();
        Assert.True(await body.ReadAsync(new byte[256]) > 0);
        // the redirect is read to the end of its connection: by then the gate is done with it
        using (var engine = new TcpClient())
        {
            await engine.ConnectAsync(IPAddress.Loopback, rig.Gate.Proxy.Port);
            var stream = engine.GetStream();
            await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET http://home.example.org:{site.Port}/go HTTP/1.1\r\nHost: home.example.org\r\n{TestGate.Header}\r\n"));
            Assert.True(await Ends(stream));
        }
        rig.AllowLocal = false;
        Assert.True(await Ends(body), "the home stream was not cut");
        Assert.Equal(GateRefusal.LocalStopped, Assert.Single(rig.Refused));
    }

    // ---- video: what the viewer decides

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

    private const string AtHome = "http://127.0.0.1:8000/clip.mp4";
    private static readonly VideoWant[] Wanted = [new("face", AtHome, true)];

    [Fact]
    public void A_video_asked_at_own_network_numbers_that_has_left_it_is_not_stopped_by_the_switch()
    {
        var video = new VideoPlayback(new MediaConsent(new Sites(), new Asker())) { AllowLocal = true };
        var told = new List<VideoAddressKind>();
        video.Refused += (_, why, _) => told.Add(why);
        Assert.Single(video.Decide(Wanted, () => { }));
        video.LeftOwnNetwork("face");
        video.AllowLocal = false;
        Assert.Single(video.Decide(Wanted, () => { }));
        Assert.False(video.Stalled("face", AtHome));
        Assert.Empty(told);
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
    public void A_video_started_again_is_at_its_asked_address_again()
    {
        var link = new Link();
        using var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        Assert.NotNull(client.Open("face", 16, 16));
        var video = new VideoPlayback(new MediaConsent(new Sites(), new Asker())) { AllowLocal = true };
        var play = video.Decide(Wanted, () => { })["face"];
        video.LeftOwnNetwork("face");
        Assert.True(video.Start(client, "face", play));
        video.AllowLocal = false;
        Assert.Empty(video.Decide(Wanted, () => { }));
    }

    [Fact]
    public void The_helpers_word_that_a_video_left_the_own_network_reaches_the_viewer()
    {
        var link = new Link();
        using var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        Assert.NotNull(client.Open("face", 16, 16));
        var left = new List<string>();
        client.LeftOwnNetwork += left.Add;
        link.Lines.Enqueue("left 1");
        link.Lines.Enqueue("left 7");
        client.Poll();
        Assert.Equal(["face"], left);
    }

    // the helper program and the Godot host are not compiled into the tests: the two ends of that word are read from their source
    [Fact]
    public void The_helper_says_it_and_the_viewer_hears_it()
    {
        string Read(params string[] parts) => File.ReadAllText(Path.Combine([TestPaths.RepoRoot, "host", .. parts]));
        Assert.Contains("Console.WriteLine($\"left {id}\")", Read("Viewer.MediaHelper", "Program.cs"));
        Assert.Contains("_sites.LeftOwnNetwork = leftOwnNetwork;", Read("Viewer.MediaHelper", "VlcEngine.cs"));
        Assert.Contains("media.Helper.LeftOwnNetwork += key => media.Video?.LeftOwnNetwork(key);", Read("Viewer.Godot", "Main.MediaSurfaces.cs"));
    }
}
