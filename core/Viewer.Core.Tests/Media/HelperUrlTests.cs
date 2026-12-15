// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests.Media;

/// <summary>Playing a plain http address on a surface: the lines, what the client sends and refuses, and (with the pack) the real thing from a local server.</summary>
public sealed class HelperUrlTests
{
    private readonly ITestOutputHelper _out;
    public HelperUrlTests(ITestOutputHelper output) => _out = output;

    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public readonly Queue<string> Replies = new();
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) => Replies.TryDequeue(out line!);
        public bool HasExited => false;
        public void Dispose() { }
    }

    private static (MediaHelperClient Client, FakeLink Link) Rig()
    {
        var link = new FakeLink();
        return (new MediaHelperClient(() => link, () => TimeSpan.Zero), link);
    }

    [Fact]
    public void A_play_url_command_crosses_the_wire_with_its_loop_flag()
    {
        foreach (bool loop in new[] { false, true })
        {
            var command = new HelperCommand("playurl", 4, Map: "http://media.example.org:8080/a b/clip.mp4?x=1", Loop: loop);
            Assert.Equal(command, HelperWire.Parse(HelperWire.Format(command)));
        }
        Assert.Equal("playurl 4 1 http://media.example.org/clip.mp4", HelperWire.Format(new HelperCommand("playurl", 4, Map: "http://media.example.org/clip.mp4", Loop: true)));
    }

    [Theory]
    [InlineData("playurl")]
    [InlineData("playurl 4")]
    [InlineData("playurl 4 1")]
    [InlineData("playurl 4 2 http://media.example.org/")]
    [InlineData("playurl x 1 http://media.example.org/")]
    [InlineData("playurl -4 1 http://media.example.org/")]
    public void A_play_url_line_that_is_not_well_formed_is_not_read(string line) => Assert.Null(HelperWire.Parse(line));

    [Fact]
    public void A_sound_block_is_read_as_a_reply_with_its_surface_and_data()
    {
        Assert.Equal(new HelperReply("sound", 3, Detail: "AAECAw=="), HelperWire.ParseReply("sound 3 AAECAw=="));
        foreach (var line in new[] { "sound", "sound 3", "sound x AAEC", "sound 3 " })
            Assert.Null(HelperWire.ParseReply(line));
    }

    [Fact]
    public void The_client_sends_a_plain_http_address_to_an_open_surface_and_nothing_else()
    {
        var (client, link) = Rig();
        Assert.False(client.PlayUrl("parcel", new Uri("http://media.example.org/clip.mp4"), false));   // no surface yet, no helper
        Assert.NotNull(client.Open("parcel", 16, 16));
        Assert.False(client.PlayUrl("other", new Uri("http://media.example.org/clip.mp4"), false));
        Assert.False(client.PlayUrl("parcel", new Uri("https://[2001:db8::1]/clip.mp4"), false));   // no way to carry it through the gate
        Assert.False(client.PlayUrl("parcel", new Uri("file:///clip.mp4"), false));
        Assert.False(client.PlayUrl("parcel", new Uri("ftp://media.example.org/clip.mp4"), false));
        Assert.DoesNotContain(link.Sent, line => line.StartsWith("playurl", StringComparison.Ordinal));
        Assert.True(client.PlayUrl("parcel", new Uri("http://media.example.org/clip.mp4"), true));
        Assert.Equal("playurl 1 1 http://media.example.org/clip.mp4", link.Sent[^1]);
        // an https address goes as it is: the helper has the gate fetch it
        Assert.True(client.PlayUrl("parcel", new Uri("https://media.example.org/clip.mp4"), false));
        Assert.Equal("playurl 1 0 https://media.example.org/clip.mp4", link.Sent[^1]);
    }

    [Fact]
    public void A_refused_reply_crosses_the_wire_and_reaches_the_event_by_surface_key()
    {
        Assert.Equal(new HelperReply("refused", 4, Detail: "certificate https://media.example.org/a.mp4?token=1"), HelperWire.ParseReply("refused 4 certificate https://media.example.org/a.mp4?token=1"));
        Assert.Equal(new HelperReply("refused", 4, Detail: "downgrade http://media.example.org/a.mp4"), HelperWire.ParseReply("refused 4 downgrade http://media.example.org/a.mp4"));
        foreach (var line in new[] { "refused", "refused 4", "refused 4 certificate", "refused x certificate http://a/", "refused 4 other http://a/", "refused 4 certificate " })
            Assert.Null(HelperWire.ParseReply(line));
        var (client, link) = Rig();
        client.Open("parcel", 16, 16);
        client.Open("face:1:0", 16, 16);
        var told = new List<(string Key, VideoAddressKind Why, Uri Address)>();
        client.Refused += (key, why, address) => told.Add((key, why, address));
        link.Replies.Enqueue("refused 2 certificate https://media.example.org/b.mp4?token=1");
        link.Replies.Enqueue("refused 9 certificate https://media.example.org/b.mp4");   // a surface that is not open
        link.Replies.Enqueue("refused 1 downgrade http://media.example.org/c.mp4");
        client.Poll();
        Assert.Equal([("face:1:0", VideoAddressKind.Certificate, new Uri("https://media.example.org/b.mp4?token=1")), ("parcel", VideoAddressKind.Downgrade, new Uri("http://media.example.org/c.mp4"))], told);
    }

    [Fact]
    public void Sound_blocks_reach_the_sound_event_by_surface_key_and_are_neither_logged_nor_said()
    {
        var (client, link) = Rig();
        client.Open("parcel", 16, 16);
        client.Open("face:1:0", 16, 16);
        var heard = new List<(string Key, byte[] Data)>();
        var said = new List<string>();
        client.Sound += (key, data) => heard.Add((key, data.ToArray()));
        client.Said += said.Add;
        link.Replies.Enqueue("sound 2 AAECAw==");
        link.Replies.Enqueue("playing 1");
        link.Replies.Enqueue("sound 9 AAECAw==");     // a surface that is not open: dropped
        link.Replies.Enqueue("sound 1 !!not-base64"); // damaged: dropped, the helper is not harmed
        client.Poll();
        var one = Assert.Single(heard);
        Assert.Equal("face:1:0", one.Key);
        Assert.Equal(new byte[] { 0, 1, 2, 3 }, one.Data);
        Assert.Equal(["playing 1"], said);
    }

    [Fact]
    public void An_allow_command_and_a_need_site_reply_cross_the_wire()
    {
        var allow = new HelperCommand("allow", 4, Map: "cdn.example.org");
        Assert.Equal("allow 4 cdn.example.org", HelperWire.Format(allow));
        Assert.Equal(allow, HelperWire.Parse("allow 4 cdn.example.org"));
        foreach (var line in new[] { "allow", "allow 4", "allow x cdn.example.org", "allow 4 two words", "allow -1 cdn.example.org" })
            Assert.Null(HelperWire.Parse(line));
        Assert.Equal(new HelperReply("needsite", 4, Detail: "http://cdn.example.org:8080/a/b.mp4?x=1"), HelperWire.ParseReply("needsite 4 http://cdn.example.org:8080/a/b.mp4?x=1"));
        foreach (var line in new[] { "needsite", "needsite 4", "needsite x http://a/", "needsite 4 " })
            Assert.Null(HelperWire.ParseReply(line));
    }

    [Fact]
    public void The_client_tells_the_helper_a_site_only_for_an_open_surface_and_a_plain_host_name()
    {
        var (client, link) = Rig();
        Assert.False(client.AllowSite("parcel", "cdn.example.org"));
        client.Open("parcel", 16, 16);
        Assert.False(client.AllowSite("other", "cdn.example.org"));
        foreach (var bad in new[] { "", "a b", "cdn.example.org\nquit", "http://cdn.example.org", "cdn.example.org/x", "a\rb", "cdn.example.org:80", "[::1]:80" })
            Assert.False(client.AllowSite("parcel", bad), bad);
        Assert.DoesNotContain(link.Sent, line => line.StartsWith("allow", StringComparison.Ordinal));
        Assert.True(client.AllowSite("parcel", "CDN.example.org"));
        Assert.Equal("allow 1 cdn.example.org", link.Sent[^1]);
    }

    [Fact]
    public void A_need_site_reply_reaches_the_event_by_surface_key_and_is_logged_without_its_address()
    {
        var (client, link) = Rig();
        client.Open("parcel", 16, 16);
        client.Open("face:1:0", 16, 16);
        var needed = new List<(string Key, Uri Address)>();
        client.NeedSite += (key, address) => needed.Add((key, address));
        link.Replies.Enqueue("needsite 2 http://cdn.example.org/b.mp4?token=1");
        link.Replies.Enqueue("needsite 9 http://cdn.example.org/b.mp4");   // a surface that is not open
        link.Replies.Enqueue("needsite 1 not an address");
        client.Poll();
        Assert.Equal([("face:1:0", new Uri("http://cdn.example.org/b.mp4?token=1"))], needed);
    }

    // ---- with the pack: the real engine plays the clip from a local http server

    /// <summary>Serves one file over http on the loopback address, with byte ranges, and counts the requests.</summary>
    internal sealed class ClipServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _file;
        private int _requests;
        public readonly ConcurrentQueue<string> Heads = new();

        private readonly Func<string, Uri?>? _redirect;
        private readonly Func<string, byte[]?>? _page;
        private readonly bool _earlyHints;
        private readonly string? _clipType;
        private readonly string _pageType;

        /// <param name="redirect">For a path, the address to send the engine to instead (a 302), or null to serve the clip.</param>
        /// <param name="page">For a path, a text page (a playlist) to serve instead of the clip, or null to serve the clip.</param>
        /// <param name="earlyHints">Send a 103 Early Hints answer before the final one.</param>
        /// <param name="clipType">The Content-Type the clip is served with; null leaves the header out.</param>
        /// <param name="pageType">The Content-Type a served page has.</param>
        public ClipServer(string path, Func<string, Uri?>? redirect = null, Func<string, byte[]?>? page = null, bool earlyHints = false,
            string? clipType = "video/mp4", string pageType = "audio/x-mpegurl")
        {
            (_clipType, _pageType) = (clipType, pageType);
            _earlyHints = earlyHints;
            _redirect = redirect;
            _page = page;
            _file = File.ReadAllBytes(path);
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

        public Uri Address => At("127.0.0.1", "/test-clip.mp4");
        public Uri At(string host, string path) => new($"http://{host}:{((IPEndPoint)_listener.LocalEndpoint).Port}{path}");
        public int Requests => Volatile.Read(ref _requests);

        private async Task Serve(TcpClient client)
        {
            try
            {
                using var _ = client;
                var stream = client.GetStream();
                while (!_stop.IsCancellationRequested)
                {
                    var head = new StringBuilder();
                    var one = new byte[1];
                    while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                        if (await stream.ReadAsync(one, _stop.Token) == 0) return; else head.Append((char)one[0]);
                    Interlocked.Increment(ref _requests);
                    Heads.Enqueue(head.ToString().Replace("\r\n", " / "));
                    if (_redirect?.Invoke(head.ToString().Split(' ')[1]) is { } elsewhere)
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 302 Found\r\nLocation: {elsewhere}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), _stop.Token);
                        return;
                    }
                    if (_page?.Invoke(head.ToString().Split(' ')[1]) is { } text)
                    {
                        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: {_pageType}\r\nConnection: close\r\nContent-Length: {text.Length}\r\n\r\n"), _stop.Token);
                        await stream.WriteAsync(text, _stop.Token);
                        return;
                    }
                    if (_earlyHints) await stream.WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 103 Early Hints\r\nLink: </style.css>; rel=preload\r\n\r\n"), _stop.Token);
                    long from = 0, to = _file.Length - 1;
                    bool ranged = false;
                    foreach (var line in head.ToString().Split("\r\n"))
                        if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
                        {
                            var bounds = line["Range: bytes=".Length..].Split('-');
                            from = long.Parse(bounds[0]);
                            if (bounds.Length > 1 && bounds[1].Length > 0) to = Math.Min(to, long.Parse(bounds[1]));
                            ranged = true;
                        }
                    var header = ranged
                        ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{to}/{_file.Length}\r\n"
                        : "HTTP/1.1 200 OK\r\n";
                    header += $"{(_clipType is null ? "" : $"Content-Type: {_clipType}\r\n")}Accept-Ranges: bytes\r\nConnection: close\r\nContent-Length: {to - from + 1}\r\n\r\n";
                    await stream.WriteAsync(Encoding.ASCII.GetBytes(header), _stop.Token);
                    await stream.WriteAsync(_file.AsMemory((int)from, (int)(to - from + 1)), _stop.Token);
                    return;   // one answer per connection, as the engine asks (HTTP/1.0)
                }
            }
            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Viewer.MediaHelper.exe" : "Viewer.MediaHelper");
    private static readonly string ClipFile = Path.Combine(TestPaths.RepoRoot, "fixtures", "media", "test-clip.mp4");

    [VideoPackFact]
    public void The_helper_plays_the_clip_from_a_local_http_address_with_pictures_and_sound_in_real_time()
    {
        using var server = new ClipServer(ClipFile);
        var said = new ConcurrentQueue<string>();
        // when each block of sound arrived, taken on the pipe's reading thread, not when this test got round to polling for it
        var clock = Stopwatch.StartNew();
        TimeSpan? firstSound = null, lastSound = null;
        using var client = new MediaHelperClient(() =>
        {
            var started = HelperProcessLink.Start(Program);
            started.LineArrived += line =>
            {
                if (!line.StartsWith("sound ", StringComparison.Ordinal)) return;
                var now = clock.Elapsed;
                lock (said) { firstSound ??= now; lastSound = now; }
            };
            return started;
        }, () => clock.Elapsed);
        long soundBytes = 0;
        double sumOfSquares = 0;
        client.Said += said.Enqueue;
        client.Sound += (_, data) =>
        {
            var span = data.Span;
            for (int i = 0; i + 1 < span.Length; i += 2)
            {
                short v = (short)(span[i] | span[i + 1] << 8);
                sumOfSquares += (double)v * v;
            }
            soundBytes += span.Length;
        };
        client.AllowLocal = true;   // served from loopback: the person's switch for their own network is on
        var frame = client.Open("parcel", 320, 240)!;
        Assert.True(client.UsePack(VideoPackFactAttribute.Folder!));
        Assert.True(client.PlayUrl("parcel", server.Address, loop: false));
        TimeSpan? started = null;
        string? ended = null;
        var seen = new List<byte[]>();
        var buffer = new byte[320 * 240 * 4];
        while (ended is null && clock.Elapsed < TimeSpan.FromSeconds(60))
        {
            client.Poll();
            if (frame.TryRead(buffer) && (seen.Count == 0 || !seen[^1].AsSpan().SequenceEqual(buffer))) seen.Add((byte[])buffer.Clone());
            if (started is null && said.Any(l => l.StartsWith("playing ", StringComparison.Ordinal))) started = clock.Elapsed;
            ended = said.FirstOrDefault(l => l.StartsWith("ended ", StringComparison.Ordinal));
            Thread.Sleep(5);
        }
        Assert.True(ended is not null, $"no 'ended' line; the helper said: {string.Join(" | ", said)}; requests {server.Requests} [{string.Join(" ;; ", server.Heads)}]; sound bytes {soundBytes}; pictures {seen.Count}");
        var reply = HelperWire.ParseReply(ended)!;
        Assert.True(server.Requests >= 1, "the helper fetched the clip from the local server");
        Assert.True(seen.Count >= 10, $"the surface showed changing pictures ({seen.Count})");
        // What the engine decodes of the two seconds (pictures and sound samples) and how fast it does so depend on how busy the machine is: they are
        // reported, not gated. What is gated is that nothing is lost between the helper and the viewer's side: every sound sample the helper
        // decoded arrived, and the last picture it wrote is the last one the viewer's side holds.
        frame.TryRead(buffer);
        Assert.True(reply.Frames > 0 && reply.Samples > 0, $"the engine decoded nothing: {reply.Frames} pictures, {reply.Samples} samples");
        Assert.True(soundBytes / 2 == reply.Samples, $"the pipe lost sound: the helper decoded {reply.Samples} samples, the viewer's side received {soundBytes / 2}");
        Assert.True(frame.FrameNumber == reply.Frames, $"a picture was lost: the helper wrote {reply.Frames}, the last one the viewer's side holds is number {frame.FrameNumber}");
        // the sound's level is the tone's whatever the count
        double rms = Math.Sqrt(sumOfSquares / (soundBytes / 2));
        Assert.InRange(rms, 9_000, 12_500);
        // the real-time ratio: seconds of sound decoded per second of wall clock from the first picture to the end (1.0 is real time; the clip is two seconds)
        double wall = (clock.Elapsed - started!.Value).TotalSeconds;
        // The lower bound: sound is never delivered faster than real time. The engine hands its first sound over in a burst (about 0.7 s of it) and the
        // helper holds everything after that to the clock, so the sound of a clip of known length arrives over most of that length: from the first block
        // to the last takes at least the length less a margin of 0.45 s. A busy machine only spreads the blocks out further (the arrival times are taken
        // as the lines come in, not when this test polls), so load cannot break the bound; a helper that sends the sound as fast as it decodes it does.
        double length = reply.Samples / (double)HelperWire.SoundRate;
        double span;
        lock (said) span = (lastSound!.Value - firstSound!.Value).TotalSeconds;
        _out.WriteLine($"sound arrived over {span:F2} s for {length:F2} s of sound");
        Assert.True(span >= length - 0.45, $"the sound of {length:F2} s arrived over {span:F2} s: faster than real time");
        _out.WriteLine($"real-time ratio {reply.Samples / (double)HelperWire.SoundRate / wall:F3}: {reply.Samples} samples ({reply.Samples / (double)HelperWire.SoundRate:F2} s of sound) and {reply.Frames} pictures in {wall:F2} s");
    }

    [VideoPackFact]
    public void A_103_early_hints_answer_before_the_final_one_does_not_end_playback_or_count_as_another_site()
    {
        using var server = new ClipServer(ClipFile, earlyHints: true);
        var lines = new List<string>();
        var (link, next, frame) = StartHelper(lines);
        using var _ = link;
        using var __ = frame;
        link.Send($"playurl 1 0 {server.Address}");
        string ended = next(l => l.StartsWith("ended 1 ", StringComparison.Ordinal) || l.StartsWith("needsite ", StringComparison.Ordinal) || l.StartsWith("error ", StringComparison.Ordinal));
        Assert.True(ended.StartsWith("ended 1 ", StringComparison.Ordinal), $"playback went on to its end; the helper said: {string.Join(" | ", lines.Where(l => !l.StartsWith("sound ", StringComparison.Ordinal)))}");
        Assert.True(HelperWire.ParseReply(ended)!.Frames > 0, "the clip drew pictures");
        Assert.DoesNotContain(lines, l => l.StartsWith("needsite", StringComparison.Ordinal));
        Assert.True(server.Requests >= 1);
    }

    [VideoPackFact]
    public void The_helper_refuses_other_schemes_itself_and_fetches_nothing()
    {
        using var server = new ClipServer(ClipFile);
        using var link = HelperProcessLink.Start(Program);
        var lines = new List<string>();
        var clock = Stopwatch.StartNew();
        string Next(Func<string, bool> match)
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(60))
            {
                while (link.TryReceive(out var line))
                {
                    lines.Add(line);
                    if (match(line)) return line;
                }
                Thread.Sleep(10);
            }
            throw new TimeoutException(string.Join("|", lines));
        }
        using var frame = SharedFrame.Create(16, 16);
        link.Send("local 1");   // served from loopback: the person's switch for their own network is on
        link.Send(HelperWire.Format(new HelperCommand("open", 1, 16, 16, frame.Name)));
        Next(l => l == "opened 1");
        link.Send(HelperWire.Format(new HelperCommand("pack", Map: VideoPackFactAttribute.Folder!)));
        Next(l => l == "pack loaded");
        foreach (var address in new[] { "ftp://127.0.0.1/clip.mp4", "file:///clip.mp4", "rtsp://127.0.0.1/x" })
        {
            link.Send($"playurl 1 0 {address}");
            Assert.StartsWith("error 1 ", Next(l => l.StartsWith("error 1 ", StringComparison.Ordinal)));
        }
        Assert.Equal(0, server.Requests);
    }

    /// <summary>Starts the real helper with the pack and one open surface; returns the link and a way to wait for a line.</summary>
    private static (HelperProcessLink Link, Func<Func<string, bool>, string> Next, SharedFrame Frame) StartHelper(List<string> lines)
    {
        var link = HelperProcessLink.Start(Program);
        var clock = Stopwatch.StartNew();
        string Next(Func<string, bool> match)
        {
            while (clock.Elapsed < TimeSpan.FromSeconds(90))
            {
                while (link.TryReceive(out var line))
                {
                    lines.Add(line);
                    if (match(line)) return line;
                }
                Thread.Sleep(10);
            }
            throw new TimeoutException(string.Join("|", lines));
        }
        var frame = SharedFrame.Create(64, 64);
        link.Send("local 1");   // served from loopback: the person's switch for their own network is on
        link.Send(HelperWire.Format(new HelperCommand("open", 1, 64, 64, frame.Name)));
        Next(l => l == "opened 1");
        link.Send(HelperWire.Format(new HelperCommand("pack", Map: VideoPackFactAttribute.Folder!)));
        Next(l => l == "pack loaded");
        return (link, Next, frame);
    }

    [VideoPackFact]
    public void A_redirect_to_another_site_stops_the_helper_with_no_request_to_that_site_until_the_person_allows_it()
    {
        using var second = new ClipServer(ClipFile);   // the second site, "localhost", serves the real clip
        using var first = new ClipServer(ClipFile, path => path == "/go" ? second.At("localhost", "/test-clip.mp4") : null);
        var lines = new List<string>();
        var (link, next, frame) = StartHelper(lines);
        using var _ = link;
        using var __ = frame;
        link.Send($"playurl 1 0 {first.At("127.0.0.1", "/go")}");
        string asked = next(l => l.StartsWith("needsite 1 ", StringComparison.Ordinal));
        Assert.Equal($"needsite 1 {second.At("localhost", "/test-clip.mp4")}", asked);
        Assert.True(first.Requests >= 1, "the first site was fetched (it is the allowed one)");
        Thread.Sleep(500);   // nothing may arrive late: the engine had nothing to follow
        Assert.Equal(0, second.Requests);
        Assert.DoesNotContain(lines, l => l.StartsWith("ended ", StringComparison.Ordinal));
        // refusal: the viewer sends nothing more; the second site never sees a request
        // allowance: the viewer tells the helper and plays again, and now the redirect is followed
        link.Send("allow 1 localhost");
        link.Send($"playurl 1 0 {first.At("127.0.0.1", "/go")}");
        string ended = next(l => l.StartsWith("ended 1 ", StringComparison.Ordinal));
        Assert.True(HelperWire.ParseReply(ended)!.Frames > 0, "the redirected clip drew pictures");
        Assert.True(second.Requests >= 1, "after the answer the second site was fetched");
    }

    [VideoPackFact]
    public void The_helper_refuses_an_address_on_the_persons_own_network_until_the_switch_is_on_and_the_clip_then_plays()
    {
        using var server = new ClipServer(ClipFile);
        var lines = new List<string>();
        var (link, next, frame) = StartHelper(lines);   // the other tests of this class start it with the switch on
        using var _ = link;
        using var __ = frame;
        link.Send("local 0");
        link.Send($"playurl 1 0 {server.At("127.0.0.1", "/test-clip.mp4")}");
        string refused = next(l => l.StartsWith("refused 1 ", StringComparison.Ordinal) || l.StartsWith("ended ", StringComparison.Ordinal));
        Assert.Equal($"refused 1 localaddress {server.At("127.0.0.1", "/test-clip.mp4")}", refused);
        Assert.Equal(0, server.Requests);
        link.Send("local 1");
        link.Send($"playurl 1 0 {server.At("127.0.0.1", "/test-clip.mp4")}");
        string ended = next(l => l.StartsWith("ended 1 ", StringComparison.Ordinal) || l.StartsWith("error ", StringComparison.Ordinal));
        Assert.True(HelperWire.ParseReply(ended)!.Frames > 0, "with the switch on the clip drew pictures");
    }

    [VideoPackFact]
    public void A_redirect_inside_the_same_site_is_followed_by_the_helper_without_asking()
    {
        var lines = new List<string>();
        var (link, next, frame) = StartHelper(lines);
        using var _ = link;
        using var __ = frame;
        // the same server redirects /go to its own clip, by the same host name
        using var one = new ClipServer(ClipFile, path => path == "/go" ? new Uri("/test-clip.mp4", UriKind.Relative) : null);
        link.Send($"playurl 1 0 {one.At("127.0.0.1", "/go")}");
        string ended = next(l => l.StartsWith("ended 1 ", StringComparison.Ordinal) || l.StartsWith("needsite ", StringComparison.Ordinal) || l.StartsWith("error ", StringComparison.Ordinal));
        Assert.StartsWith("ended 1 ", ended);
        Assert.DoesNotContain(lines, l => l.StartsWith("needsite", StringComparison.Ordinal));
        Assert.True(one.Requests >= 2, "the redirect and then the clip");
    }

    /// <summary>Counts the connections made to a loopback port and the datagrams sent to a loopback UDP port.</summary>
    private sealed class Listeners : IDisposable
    {
        private readonly TcpListener _tcpA = new(IPAddress.Loopback, 0), _tcpB = new(IPAddress.Loopback, 0);
        private readonly UdpClient _udp = new(new IPEndPoint(IPAddress.Loopback, 0));
        private int _connections, _datagrams;
        private readonly CancellationTokenSource _stop = new();

        public Listeners()
        {
            foreach (var l in new[] { _tcpA, _tcpB })
            {
                l.Start();
                _ = Task.Run(async () =>
                {
                    try { while (true) { using var c = await l.AcceptTcpClientAsync(_stop.Token); Interlocked.Increment(ref _connections); } }
                    catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
                });
            }
            _ = Task.Run(async () =>
            {
                try { while (true) { await _udp.ReceiveAsync(_stop.Token); Interlocked.Increment(ref _datagrams); } }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public int PortA => ((IPEndPoint)_tcpA.LocalEndpoint).Port;
        public int PortB => ((IPEndPoint)_tcpB.LocalEndpoint).Port;
        public int UdpPort => ((IPEndPoint)_udp.Client.LocalEndPoint!).Port;
        public int Connections => Volatile.Read(ref _connections);
        public int Datagrams => Volatile.Read(ref _datagrams);

        public void Dispose()
        {
            _stop.Cancel();
            _tcpA.Stop();
            _tcpB.Stop();
            _udp.Dispose();
        }
    }

    [VideoPackFact]
    public void The_pack_holds_no_access_module_but_http()
    {
        var access = Directory.GetFiles(Path.Combine(VideoPackFactAttribute.Folder!, "plugins", "access")).Select(Path.GetFileName).ToList();
        Assert.Equal(["libhttp_plugin.dll"], access);
    }

    [VideoPackFact]
    public void A_playlist_that_names_a_local_file_and_other_schemes_opens_and_requests_nothing_and_playback_ends_with_a_plain_message()
    {
        // Two separate reasons nothing local opens: the pack has no local-file access plugin (the test above), and the helper hands the engine only http
        // addresses. A real clip in a folder of its own: if the engine opened it by any entry below, it would decode and the helper would report its pictures
        string folder = TestTemp.NewFolder("scheme-gate");
        string canary = Path.Combine(folder, "canary.mp4");
        File.Copy(ClipFile, canary);
        using var listeners = new Listeners();
        string uriOfCanary = new Uri(canary).AbsoluteUri;
        string playlist = string.Join("\n",
            "#EXTM3U",
            canary,                                            // a drive path
            uriOfCanary,                                       // file:
            $"ftp://127.0.0.1:{listeners.PortA}/clip.mp4",
            $"rtsp://127.0.0.1:{listeners.PortB}/clip",
            $"udp://@127.0.0.1:{listeners.UdpPort}",
            "smb://127.0.0.1/share/clip.mp4") + "\n";
        using var server = new ClipServer(ClipFile, page: path => path == "/list.m3u" ? Encoding.ASCII.GetBytes(playlist) : null);
        var lines = new List<string>();
        var (link, next, frame) = StartHelper(lines);
        using var _ = link;
        using var __ = frame;
        link.Send($"playurl 1 0 {server.At("127.0.0.1", "/list.m3u")}");
        string last = next(l => l.StartsWith("ended ", StringComparison.Ordinal) || l.StartsWith("error 1 ", StringComparison.Ordinal) || l.StartsWith("needsite ", StringComparison.Ordinal));
        Thread.Sleep(500);   // nothing may arrive late
        // nothing was requested from any of the other schemes' addresses, and nothing of the local file was played
        Assert.Equal(0, listeners.Connections);
        Assert.Equal(0, listeners.Datagrams);
        Assert.DoesNotContain(lines, l => l.StartsWith("ended ", StringComparison.Ordinal));
        Assert.True(last.StartsWith("error 1 ", StringComparison.Ordinal), $"playback ends with a plain message, not '{last}'; the helper said: {string.Join(" | ", lines)}");
        Assert.Contains("nothing was played", last, StringComparison.Ordinal);
    }
}
