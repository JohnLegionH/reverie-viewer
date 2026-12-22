// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Music;
using Xunit;

namespace Viewer.Core.Tests.Music;

/// <summary>Streams that are broken or hostile: each stops the player with a fault (the plain message) and a closed connection, within the limits.</summary>
public sealed class HostileStreamTests
{
    private const string Ok = "HTTP/1.0 200 OK\r\nContent-Type: audio/mpeg\r\n\r\n";

    private static async Task Until(Func<bool> done, int seconds = 60)
    {
        var stop = DateTime.UtcNow.AddSeconds(seconds);
        while (!done() && DateTime.UtcNow < stop)
            await Task.Delay(20);
        Assert.True(done(), "the condition was not reached in time");
    }

    /// <summary>A server on this computer that answers every request with what it is given: a head, a start, and then (optionally) a block over and over.</summary>
    private sealed class Server : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private int _open, _served;
        private long _sent;

        public Server(string head, byte[] start, byte[]? repeat = null, bool close = false)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        _ = Task.Run(() => Serve(client, head, start, repeat, close));
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public int Open => Volatile.Read(ref _open);
        public int Served => Volatile.Read(ref _served);
        public long Sent => Interlocked.Read(ref _sent);
        public Uri Url => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/stream");

        private async Task Serve(TcpClient client, string head, byte[] start, byte[]? repeat, bool close)
        {
            Interlocked.Increment(ref _open);
            Interlocked.Increment(ref _served);
            try
            {
                using var _ = client;
                var s = client.GetStream();
                var request = new StringBuilder();
                var one = new byte[1];
                while (!request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    if (await s.ReadAsync(one, _stop.Token) == 0)
                        return;
                    request.Append((char)one[0]);
                }
                await s.WriteAsync(Encoding.ASCII.GetBytes(head), _stop.Token);
                await s.WriteAsync(start, _stop.Token);
                Interlocked.Add(ref _sent, start.Length);
                while (repeat is not null)
                {
                    await s.WriteAsync(repeat, _stop.Token);
                    Interlocked.Add(ref _sent, repeat.Length);
                }
                if (close)
                    return;
                while (await s.ReadAsync(one, _stop.Token) > 0) { }
            }
            catch (Exception e) when (e is IOException or SocketException or OperationCanceledException or ObjectDisposedException) { }
            finally { Interlocked.Decrement(ref _open); }
        }

        public void Dispose()
        {
            _stop.Cancel();
            _listener.Stop();
        }
    }

    private static RadioPlayer Player() => new() { AllowLocal = true };

    /// <summary>The player ends failed with a fault naming the host, the connection closes, and only one connection was made.</summary>
    private static async Task StopsWithFault(RadioPlayer player, Server server)
    {
        player.Play(server.Url);
        await Until(() => player.State == RadioState.Failed);
        Assert.Equal("127.0.0.1", player.Fault?.Host);
        await Until(() => server.Open == 0);
        Assert.Equal(1, server.Served);
    }

    private static byte[] Join(params byte[][] parts) => parts.SelectMany(p => p).ToArray();

    /// <summary>Ten MPEG-1 layer III frames of silence (128 kbit/s, 44.1 kHz, mono).</summary>
    internal static byte[] SilentMp3()
    {
        var block = new byte[4170];
        for (int i = 0; i < 10; i++)
            new byte[] { 0xFF, 0xFB, 0x90, 0xC4 }.CopyTo(block, i * 417);
        return block;
    }

    /// <summary>An ADTS header for a frame of <paramref name="length"/> bytes (AAC-LC, 44.1 kHz, mono).</summary>
    private static byte[] Adts(int length) => [0xFF, 0xF1, 0x50, (byte)(0x40 | length >> 11), (byte)(length >> 3), (byte)((length & 7) << 5 | 0x1F), 0xFC];

    [Fact]
    public async Task A_stream_that_never_ends_a_frame_is_stopped()
    {
        // one frame header that says where the next one starts, one more, and then zeros for ever: no frame is ever completed after them
        using var server = new Server("HTTP/1.0 200 OK\r\nContent-Type: audio/aac\r\n\r\n", Join(Adts(8), new byte[1], Adts(8000), new byte[100]), repeat: new byte[64 * 1024]);
        using var player = Player();
        await StopsWithFault(player, server);
        Assert.InRange(server.Sent, 0, 64L * 1024 * 1024);
    }

    [Fact]
    public async Task A_tag_that_claims_a_huge_size_is_stopped()
    {
        using var server = new Server(Ok, [(byte)'I', (byte)'D', (byte)'3', 4, 0, 0, 0x7F, 0x7F, 0x7F, 0x7F], repeat: new byte[64 * 1024]);
        using var player = Player();
        await StopsWithFault(player, server);
        Assert.InRange(server.Sent, 0, 64L * 1024 * 1024);
    }

    /// <summary>An Ogg page of one logical stream; <paramref name="continued"/> and segments of 255 make a packet that never ends.</summary>
    private static byte[] OggPage(int sequence, byte flags, byte[] body, bool packetEnds, int serial = 1234)
    {
        int segments = packetEnds ? body.Length / 255 + 1 : body.Length / 255;
        var page = new byte[27 + segments + body.Length];
        "OggS"u8.CopyTo(page);
        page[5] = flags;
        BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(14), serial);
        BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(18), sequence);
        page[26] = (byte)segments;
        for (int i = 0; i < segments; i++)
            page[27 + i] = (byte)(packetEnds && i == segments - 1 ? body.Length % 255 : 255);
        body.CopyTo(page, 27 + segments);
        uint crc = 0;
        foreach (byte b in page)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(page.AsSpan(22), crc);
        return page;
    }

    [Fact]
    public async Task A_vorbis_header_that_never_ends_is_stopped()
    {
        // the identification header, then a comment header that goes on page after page
        var id = Join([1], "vorbis"u8.ToArray(), [0, 0, 0, 0, 1, 0x44, 0xAC, 0, 0], new byte[12], [0xB8, 1]);
        var pages = new List<byte> ();
        pages.AddRange(OggPage(0, 2, id, packetEnds: true));
        for (int i = 1; i <= 1200; i++)   // some 76 MiB of one comment packet
            pages.AddRange(OggPage(i, (byte)(i == 1 ? 0 : 1), i == 1 ? Join([3], "vorbis"u8.ToArray(), new byte[255 * 255 - 7]) : new byte[255 * 255], packetEnds: false));
        using var server = new Server("HTTP/1.0 200 OK\r\nContent-Type: application/ogg\r\n\r\n", pages.ToArray());
        using var player = Player();
        await StopsWithFault(player, server);
    }

    /// <summary>Pages given as (flags, serial) read through the guard.</summary>
    private static Exception? ReadPages(params (byte Flags, int Serial)[] pages)
    {
        var bytes = pages.SelectMany((p, i) => OggPage(i, p.Flags, new byte[40], packetEnds: true, p.Serial)).ToArray();
        using var pages2 = new OggPages(new MemoryStream(bytes));
        var buffer = new byte[7];   // small reads: a header is split across them
        return Record.Exception(() => { while (pages2.Read(buffer, 0, buffer.Length) > 0) { } });
    }

    [Fact]
    public void Interleaved_ogg_streams_are_refused()
    {
        // two streams begun together, and a page of a stream that is not the one playing: the decoder would keep their pages
        Assert.IsType<StreamBroken>(ReadPages((2, 1), (2, 2)));
        Assert.IsType<StreamBroken>(ReadPages((2, 1), (0, 1), (0, 2)));
    }

    [Fact]
    public void Ogg_streams_one_after_another_pass() => Assert.Null(ReadPages((2, 1), (0, 1), (4, 1), (2, 2), (0, 2), (2, 3), (0, 3)));

    [Fact]
    public async Task A_comment_header_that_claims_a_huge_count_does_no_harm()
    {
        // a real stream whose comment header claims two thousand million comments: the decoder never sees it, and the stream plays
        var data = TestRadioServer.Data("tone.ogg");
        var (at, length) = CommentPage(data);
        int packet = data.AsSpan(at, length).IndexOf("\u0003vorbis"u8) + at;
        int vendor = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(packet + 7));
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(packet + 11 + vendor), int.MaxValue);
        Checksum(data.AsSpan(at, length));
        using var server = new Server("HTTP/1.0 200 OK\r\nContent-Type: application/ogg\r\n\r\n", data);
        using var player = Player();
        player.Play(server.Url);
        await Until(() => player.State is RadioState.Playing or RadioState.Failed);
        Assert.Equal(RadioState.Playing, player.State);
    }

    /// <summary>Where the second page of an Ogg file is, the one the comment header is on.</summary>
    private static (int At, int Length) CommentPage(byte[] data)
    {
        int at = 27 + data[26];
        for (int i = 0; i < data[26]; i++)
            at += data[27 + i];
        int length = 27 + data[at + 26];
        for (int i = 0; i < data[at + 26]; i++)
            length += data[at + 27 + i];
        return (at, length);
    }

    private static void Checksum(Span<byte> page)
    {
        page.Slice(22, 4).Clear();
        uint crc = 0;
        foreach (byte b in page)
        {
            crc ^= (uint)b << 24;
            for (int i = 0; i < 8; i++)
                crc = (crc & 0x80000000) != 0 ? crc << 1 ^ 0x04C11DB7 : crc << 1;
        }
        BinaryPrimitives.WriteUInt32LittleEndian(page[22..], crc);
    }

    [Fact]
    public void A_tag_past_the_limit_is_refused_before_the_decoder_sees_its_end()
    {
        using var guard = new GuardedStream(new MemoryStream([(byte)'x', (byte)'I', (byte)'D', (byte)'3', 3, 0, 0, 0x02, 0x40, 0, 0, 1, 2]), AudioFormat.Mp3);
        guard.BeginStep();
        Assert.IsType<StreamBroken>(Record.Exception(() => guard.Read(new byte[64], 0, 64)));
    }

    private static byte[] Passed(byte[] stream)
    {
        using var pages = new OggPages(new MemoryStream(stream));
        var output = new MemoryStream();
        pages.CopyTo(output);
        return output.ToArray();
    }

    private static byte[] Laced(int sequence, byte flags, byte[] lacing, byte[] body)
    {
        var page = Join(new byte[27], lacing, body);
        "OggS"u8.CopyTo(page);
        page[5] = flags;
        BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(14), 7);
        BinaryPrimitives.WriteInt32LittleEndian(page.AsSpan(18), sequence);
        page[26] = (byte)lacing.Length;
        Checksum(page);
        return page;
    }

    [Fact]
    public void A_comment_header_begun_on_the_first_page_does_not_reach_the_decoder()
    {
        // the identification packet and the start of the comment packet on the first page, its end and the setup packet on the second
        var comment = Join([3], "vorbis"u8.ToArray(), "claims-far-too-much"u8.ToArray(), new byte[255 - 26]);
        var first = Laced(0, 2, [30, 255], Join(new byte[30], comment));
        var second = Laced(1, 1, [10, 40], Join(new byte[10], new byte[40]));
        var passed = Passed(Join(first, second));
        Assert.Equal(-1, passed.AsSpan().IndexOf("claims-far-too-much"u8));
    }

    [Fact]
    public void A_station_past_the_stream_count_is_ended_for_a_fresh_connection_and_not_called_broken()
    {
        var pages = Enumerable.Range(1, AudioLimits.OggStreams + 5).SelectMany(n => Join(OggPage(0, 2, new byte[30], packetEnds: true, n), OggPage(1, 4, new byte[40], packetEnds: true, n))).ToArray();
        Assert.InRange(Passed(pages).Length, 1, pages.Length - 1);
    }

    [Fact]
    public async Task Metadata_that_leaves_no_room_for_sound_is_refused()
    {
        using var server = new Server("ICY 200 OK\r\nContent-Type: audio/mpeg\r\nicy-metaint: 1\r\n\r\n", [], repeat: new byte[64 * 1024]);
        using var player = Player();
        await StopsWithFault(player, server);
    }

    [Theory]
    [InlineData("tone.ogg", 50)]
    [InlineData("tone.aac", 5)]
    public async Task A_truncated_stream_stops_cleanly(string file, int bytes)
    {
        var data = TestRadioServer.Data(file);
        using var server = new Server("HTTP/1.0 200 OK\r\n\r\n", data.AsSpan(0, Math.Max(bytes, 64)).ToArray(), close: true);
        using var player = Player();
        player.Play(server.Url);
        await Until(() => player.State == RadioState.Failed);
        await Until(() => server.Open == 0);
        Assert.Equal("127.0.0.1", player.Fault?.Host);
    }

    [Fact]
    public async Task A_stream_that_just_ends_is_not_called_broken()
    {
        using var server = new Server(Ok, SilentMp3(), close: true);
        using var player = Player();
        player.Play(server.Url);
        await Until(() => player.State == RadioState.Failed);
        Assert.Null(player.Fault);
    }

    [Fact]
    public async Task A_playlist_past_its_size_limit_is_refused()
    {
        string text = "#EXTM3U\n" + new string('#', 100 * 1024) + "\n";
        using var server = new Server("HTTP/1.0 200 OK\r\nContent-Type: audio/x-mpegurl\r\n\r\n", Encoding.ASCII.GetBytes(text), close: true);
        using var player = Player();
        await StopsWithFault(player, server);
    }

    [Fact]
    public async Task A_header_past_its_size_limit_is_refused()
    {
        using var server = new Server("HTTP/1.0 200 OK\r\n", Encoding.ASCII.GetBytes("x-long: " + new string('a', 40 * 1024) + "\r\n\r\n"), close: true);
        using var player = Player();
        await StopsWithFault(player, server);
    }

    /// <summary>A decoder that does what a test says on every read.</summary>
    private sealed class Reader(Func<Stream, float[], int> read, Stream stream, int rate = 44100, int channels = 1) : IPcmReader
    {
        public int SampleRate => rate;
        public int Channels => channels;
        public int Read(float[] buffer, int count) => read(stream, buffer);
        public void Dispose() { }
    }

    private static async Task DecoderIsStopped(Func<Stream, IPcmReader> make, TimeSpan? step = null)
    {
        using var server = new Server(Ok, SilentMp3(), repeat: SilentMp3());
        using var player = Player();
        player.OpenReader = (_, stream) => make(stream);
        if (step is { } limit)
            player.StepLimit = limit;
        await StopsWithFault(player, server);
    }

    [Fact]
    public async Task A_decoding_step_past_its_time_limit_is_stopped()
    {
        using var release = new ManualResetEventSlim();
        try { await DecoderIsStopped(stream => new Reader((_, _) => { release.Wait(); return 0; }, stream), TimeSpan.FromSeconds(1)); }
        finally { release.Set(); }
    }

    [Fact]
    public async Task After_the_limit_of_stuck_decoding_threads_no_more_are_started()
    {
        using var release = new ManualResetEventSlim();
        using var server = new Server(Ok, SilentMp3(), repeat: SilentMp3());
        using var player = Player();
        player.StepLimit = TimeSpan.FromMilliseconds(300);
        int started = 0;
        player.OpenReader = (_, stream) =>
        {
            Interlocked.Increment(ref started);
            return new Reader((_, _) => { release.Wait(); return 0; }, stream);
        };
        try
        {
            for (int i = 0; i <= AudioLimits.StuckDecoders; i++)
            {
                player.Play(server.Url);
                await Until(() => player.State == RadioState.Failed);
            }
            Assert.Equal(AudioLimits.StuckDecoders, started);
            Assert.Equal("earlier streams left the decoder stuck", player.Fault?.Why);
        }
        finally { release.Set(); }
    }

    /// <summary>The start of an Ogg stream whose first packet names its codec.</summary>
    private static byte[] OggOf(params byte[] codec) =>
        Join(OggPage(0, 2, Join(codec, new byte[11]), packetEnds: true), OggPage(1, 0, new byte[200], packetEnds: true));

    public static TheoryData<string, string, byte[]> UnplayableStreams => new()
    {
        { "Ogg Opus", "application/ogg", OggOf("OpusHead"u8.ToArray()) },
        { "Ogg FLAC", "application/ogg", OggOf([0x7F, .. "FLAC"u8]) },
        { "Ogg Speex", "audio/ogg", OggOf("Speex   "u8.ToArray()) },
        { "FLAC", "audio/flac", Join("fLaC"u8.ToArray(), new byte[3000]) },
        { "WAV", "audio/wav", Join("RIFF"u8.ToArray(), new byte[4], "WAVEfmt "u8.ToArray(), new byte[3000]) },
        { "MP4", "audio/mp4", Join([0, 0, 0, 0x20], "ftypM4A "u8.ToArray(), new byte[3000]) },
        { "WebM", "audio/webm", Join([0x1A, 0x45, 0xDF, 0xA3], new byte[3000]) },
        { "Windows Media", "video/x-ms-asf", Join([0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11], new byte[3000]) },
        { "HLS", "application/vnd.apple.mpegurl", "#EXTM3U\n#EXT-X-TARGETDURATION:10\n#EXTINF:10,\na.ts\n"u8.ToArray() },
    };

    [Theory]
    [MemberData(nameof(UnplayableStreams))]
    public async Task A_stream_in_a_format_that_cannot_be_played_says_so(string format, string type, byte[] body)
    {
        using var server = new Server($"HTTP/1.0 200 OK\r\nContent-Type: {type}\r\n\r\n", body, close: true);
        using var player = Player();
        await StopsWithFault(player, server);
        Assert.True(player.Fault!.Format, format + " was called broken: " + player.Fault.Why);
    }

    public static TheoryData<string, byte[]> FirstByteSignatures => new()
    {
        { "FLAC", Join("fLaC"u8.ToArray(), new byte[3000]) },
        { "WAV", Join("RIFF"u8.ToArray(), new byte[4], "WAVEfmt "u8.ToArray(), new byte[3000]) },
        { "MP4", Join([0, 0, 0, 0x20], "ftypM4A "u8.ToArray(), new byte[3000]) },
        { "WebM or Matroska", Join([0x1A, 0x45, 0xDF, 0xA3], new byte[3000]) },
        { "Windows Media", Join([0x30, 0x26, 0xB2, 0x75, 0x8E, 0x66, 0xCF, 0x11], new byte[3000]) },
    };

    /// <summary>Stations often send a content type that names no format, so the first bytes must be enough.</summary>
    [Theory]
    [MemberData(nameof(FirstByteSignatures))]
    public async Task A_format_is_told_by_its_first_bytes_alone(string format, byte[] body)
    {
        using var server = new Server("HTTP/1.0 200 OK\r\nContent-Type: application/octet-stream\r\n\r\n", body, close: true);
        using var player = Player();
        await StopsWithFault(player, server);
        Assert.True(player.Fault!.Format, format + " was called broken: " + player.Fault.Why);
        Assert.Contains(format, player.Fault.Why);
    }

    [Fact]
    public async Task A_web_page_is_not_called_a_format()
    {
        using var server = new Server("HTTP/1.0 200 OK\r\nContent-Type: text/html\r\n\r\n", "<html><body>hello</body></html>"u8.ToArray(), close: true);
        using var player = Player();
        player.Play(server.Url);
        await Until(() => player.State == RadioState.Failed);
        Assert.Null(player.Fault);
    }

    [Fact]
    public async Task A_decoder_that_allocates_past_its_limit_is_stopped() =>
        await DecoderIsStopped(stream => new Reader((s, _) =>
        {
            var kept = new List<byte[]>();
            var one = new byte[1024];
            for (int i = 0; i < 200; i++)
            {
                kept.Add(new byte[1024 * 1024]);
                if (s.Read(one, 0, one.Length) == 0)
                    break;
            }
            return 0;
        }, stream));

    [Fact]
    public async Task A_decoder_exception_stops_the_stream_without_another_try() =>
        await DecoderIsStopped(stream => new Reader((_, _) => throw new IndexOutOfRangeException(), stream));

    [Theory]
    [InlineData(44100, 200)]
    [InlineData(2_000_000_000, 1)]
    public async Task A_format_no_station_sends_is_refused(int rate, int channels) =>
        await DecoderIsStopped(stream => new Reader((_, _) => 0, stream, rate, channels));

    [Fact]
    public async Task A_decoder_that_gives_sound_without_taking_any_in_is_stopped()
    {
        using var server = new Server(Ok, SilentMp3(), repeat: SilentMp3());
        using var player = Player();
        player.OpenReader = (_, stream) => new Reader((_, buffer) => buffer.Length, stream);
        player.Play(server.Url);
        var drain = new float[4096 * 2];
        await Until(() => { while (player.Output.Read(drain, 4096) > 0) { } return player.State == RadioState.Failed; });
        Assert.Equal("127.0.0.1", player.Fault?.Host);
        await Until(() => server.Open == 0);
        Assert.Equal(1, server.Served);
    }

    private sealed class Playback : IMusicPlayback
    {
        public int Plays, Stops;
        public MusicFault? Fault { get; set; }
        public void Play(Uri url) { Plays++; Fault = null; }
        public void Stop() => Stops++;
    }

    private sealed class Prefs : IMusicPrefs
    {
        public bool On { get; set; } = true;
        public SiteAnswer AnswerFor(string site) => SiteAnswer.Play;
        public void SetAnswer(string site, SiteAnswer answer) { }
    }

    private sealed class NoAsker : IMusicAsker
    {
        public void Ask(string site, Uri url, Action<bool> answered) { }
    }

    [Fact]
    public void A_broken_stream_is_told_once_and_not_tried_again_until_the_person_clicks()
    {
        var playback = new Playback();
        var music = new ParcelMusicController(playback, new Prefs(), new NoAsker());
        var told = new List<MusicFault>();
        music.Broken += told.Add;
        music.ParcelAddress("http://radio.example.org/live");
        Assert.Equal(1, playback.Plays);
        playback.Fault = new MusicFault("radio.example.org", "test");
        music.ParcelAddress("http://radio.example.org/live");
        music.ParcelAddress("http://radio.example.org/live");
        Assert.False(music.IsPlaying);
        Assert.Single(told);
        Assert.Equal(1, playback.Plays);
        music.Toggle();
        Assert.Equal(2, playback.Plays);
    }

    [Fact]
    public void The_viewer_says_a_format_it_cannot_play_in_plain_words()
    {
        string root = typeof(HostileStreamTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!;
        string words = File.ReadAllText(Path.Combine(root, "host", "Viewer.Shell", "Strings", "en.json"));
        Assert.Contains("\"music.stopped.format\": \"The music at {0} is in a format Reverie can't play.\"", words);
        string host = File.ReadAllText(Path.Combine(root, "host", "Viewer.Godot", "Main.Music.cs"));
        Assert.Contains("\"music.stopped.format\"", host);
    }

    [Fact]
    public void The_viewer_says_a_broken_stream_was_stopped_in_plain_words()
    {
        string root = typeof(HostileStreamTests).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyMetadataAttribute), false)
            .Cast<System.Reflection.AssemblyMetadataAttribute>().Single(a => a.Key == "RepoRoot").Value!;
        string words = File.ReadAllText(Path.Combine(root, "host", "Viewer.Shell", "Strings", "en.json"));
        Assert.Contains("\"music.stopped.broken\": \"The music at {0} was stopped because the stream is broken or too large to play safely.\"", words);
        string host = File.ReadAllText(Path.Combine(root, "host", "Viewer.Godot", "Main.Music.cs"));
        Assert.Contains("_parcelMusic.Broken +=", host);
        Assert.Contains("\"music.stopped.broken\"", host);
        Assert.Contains("=> radio.Fault;", host);
    }
}
