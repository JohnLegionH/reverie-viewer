// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>Playing a plain http address on a surface: the lines, what the client sends and refuses, and (with the pack) the real thing from a local server.</summary>
public sealed class HelperUrlTests
{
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
        Assert.False(client.PlayUrl("parcel", new Uri("https://media.example.org/clip.mp4"), false));
        Assert.False(client.PlayUrl("parcel", new Uri("file:///C:/clip.mp4"), false));
        Assert.False(client.PlayUrl("parcel", new Uri("ftp://media.example.org/clip.mp4"), false));
        Assert.DoesNotContain(link.Sent, line => line.StartsWith("playurl", StringComparison.Ordinal));
        Assert.True(client.PlayUrl("parcel", new Uri("http://media.example.org/clip.mp4"), true));
        Assert.Equal("playurl 1 1 http://media.example.org/clip.mp4", link.Sent[^1]);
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

    // ---- with the pack: the real engine plays the clip from a local http server

    /// <summary>Serves one file over http on the loopback address, with byte ranges, and counts the requests.</summary>
    private sealed class ClipServer : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private readonly byte[] _file;
        private int _requests;
        public readonly ConcurrentQueue<string> Heads = new();

        public ClipServer(string path)
        {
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

        public Uri Address => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/test-clip.mp4");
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
                    header += $"Content-Type: video/mp4\r\nAccept-Ranges: bytes\r\nConnection: close\r\nContent-Length: {to - from + 1}\r\n\r\n";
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
        using var client = MediaHelperClient.ForProgram(Program)!;
        var said = new ConcurrentQueue<string>();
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
        var frame = client.Open("parcel", 320, 240)!;
        Assert.True(client.UsePack(VideoPackFactAttribute.Folder!));
        Assert.True(client.PlayUrl("parcel", server.Address, loop: false));
        var clock = Stopwatch.StartNew();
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
        Assert.InRange(reply.Frames, 45, 55);
        Assert.True(server.Requests >= 1, "the helper fetched the clip from the local server");
        Assert.True(seen.Count >= 10, $"the surface showed changing pictures ({seen.Count})");
        // the sound arrived at the viewer's side: about two seconds of 16-bit mono at 44100 Hz, with the tone's level
        Assert.InRange(soundBytes / 2, 80_000, 100_000);
        double rms = Math.Sqrt(sumOfSquares / (soundBytes / 2));
        Assert.InRange(rms, 9_000, 12_500);
        // played at the speed of the clip (two seconds), not as fast as it decodes
        Assert.True((clock.Elapsed - started!.Value).TotalSeconds >= 1.5, $"played in {(clock.Elapsed - started.Value).TotalSeconds:F2} s");
    }

    [VideoPackFact]
    public void The_helper_refuses_an_https_address_itself_and_fetches_nothing()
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
        link.Send(HelperWire.Format(new HelperCommand("open", 1, 16, 16, frame.Name)));
        Next(l => l == "opened 1");
        link.Send(HelperWire.Format(new HelperCommand("pack", Map: VideoPackFactAttribute.Folder!)));
        Next(l => l == "pack loaded");
        foreach (var address in new[] { server.Address.ToString().Replace("http://", "https://"), "file:///C:/clip.mp4", "rtsp://127.0.0.1/x" })
        {
            link.Send($"playurl 1 0 {address}");
            Assert.StartsWith("error 1 ", Next(l => l.StartsWith("error 1 ", StringComparison.Ordinal)));
        }
        Assert.Equal(0, server.Requests);
    }
}
