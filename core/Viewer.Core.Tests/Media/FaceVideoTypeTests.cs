// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Core.Music;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// A face's address that names no video file: it is asked about like any video address, requested only once the person has allowed its site, and
/// played only when the site's own answer says it is a video. A page, an unknown type and a missing type are told in plain words and nothing
/// of the answer reaches the video engine. Local servers only.
/// </summary>
public sealed class FaceVideoTypeTests
{
    // ---- what an address says about itself

    [Theory]
    [InlineData("http://media.example.org/clip.mp4", VideoGuess.Video)]
    [InlineData("https://media.example.org/a/clip.WEBM?x=1.html", VideoGuess.Video)]
    [InlineData("http://media.example.org/stream", VideoGuess.Unknown)]
    [InlineData("http://media.example.org/", VideoGuess.Unknown)]
    [InlineData("http://media.example.org", VideoGuess.Unknown)]
    [InlineData("https://media.example.org/watch?v=abc", VideoGuess.Unknown)]
    [InlineData("http://media.example.org/live.m3u8", VideoGuess.Unknown)]
    [InlineData("http://media.example.org/video.php?id=3", VideoGuess.NotVideo)]
    [InlineData("http://media.example.org/page.html", VideoGuess.NotVideo)]
    [InlineData("http://media.example.org/page.HTM", VideoGuess.NotVideo)]
    [InlineData("http://media.example.org/picture.jpg", VideoGuess.NotVideo)]
    [InlineData("http://media.example.org/clip.mp4.html", VideoGuess.NotVideo)]
    [InlineData("clip.mp4", VideoGuess.NotVideo)]
    [InlineData("ftp://media.example.org/stream", VideoGuess.NotVideo)]
    [InlineData("ftp://media.example.org/clip.mp4", VideoGuess.Video)]
    [InlineData("file:///clip.mp4", VideoGuess.Video)]
    [InlineData("", VideoGuess.NotVideo)]
    [InlineData(null, VideoGuess.NotVideo)]
    public void A_face_address_is_a_video_by_its_ending_not_a_video_by_a_page_or_picture_ending_and_otherwise_the_site_decides(string? address, VideoGuess expected) =>
        Assert.Equal(expected, VideoAddress.FaceGuess(address));

    private static readonly Guid Thing = new("6c1c52a0-2f0e-4d6b-8f0b-6a3f1d2b9e11");

    private static (ParcelMediaInfo Parcel, (Guid, IReadOnlyList<FaceMediaEntry>)[] Objects, string[] Keys) Scene(string faceAddress, string parcelAddress = "", string parcelType = "")
    {
        var parcel = new ParcelMediaInfo(parcelAddress, Guid.NewGuid(), Type: parcelType);
        IReadOnlyList<FaceMediaEntry> faces = [new FaceMediaEntry(0, faceAddress, "")];
        return (parcel, [(Thing, faces)], [MediaSurfacePlan.FaceKey(Thing, 0)]);
    }

    [Fact]
    public void A_face_with_no_file_ending_is_wanted_and_marked_for_the_site_to_judge()
    {
        var (parcel, objects, keys) = Scene("http://media.example.org/stream");
        Assert.Equal([new VideoWant(keys[0], "http://media.example.org/stream", false, Judge: true)], VideoWants.For(parcel, objects, keys));
    }

    [Fact]
    public void A_face_that_names_a_video_file_is_wanted_as_before_and_not_judged()
    {
        var (parcel, objects, keys) = Scene("https://media.example.org/clip.mp4");
        Assert.Equal([new VideoWant(keys[0], "https://media.example.org/clip.mp4", false, Judge: false)], VideoWants.For(parcel, objects, keys));
    }

    [Fact]
    public void A_face_that_names_a_page_or_a_picture_is_not_wanted_and_so_never_asked_about()
    {
        foreach (var address in new[] { "http://media.example.org/page.html", "http://media.example.org/a.png", "", "not an address" })
        {
            var (parcel, objects, keys) = Scene(address);
            Assert.Empty(VideoWants.For(parcel, objects, keys));
        }
    }

    [Fact]
    public void The_parcels_own_media_is_wanted_as_before_by_its_type_or_its_ending_and_is_not_judged()
    {
        var (parcel, objects, _) = Scene("", "http://media.example.org/stream", "video/mp4");
        Assert.Equal([new VideoWant(MediaSurfacePlan.ParcelKey, "http://media.example.org/stream", false, Judge: false)], VideoWants.For(parcel, objects, [MediaSurfacePlan.ParcelKey]));
        (parcel, objects, _) = Scene("", "http://media.example.org/stream", "text/html");
        Assert.Empty(VideoWants.For(parcel, objects, [MediaSurfacePlan.ParcelKey]));
    }

    // ---- the decision: asked first, and the judging flag follows the surface

    private sealed class Asker : IMediaAsker
    {
        public List<(MediaKind Kind, string Site, Action<bool> Answer)> Asked { get; } = [];
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => Asked.Add((kind, site, answered));
        public void Cancel(MediaKind kind) { }
    }

    private sealed class Rig
    {
        public readonly Dictionary<string, string> Settings = [];
        public readonly MediaSiteSettings Store;
        public readonly Asker Asker = new();
        public readonly VideoPlayback Playback;
        public readonly List<(string Key, VideoAddressKind Why, string Address)> Refusals = [];

        public Rig()
        {
            Store = new MediaSiteSettings(k => Settings.GetValueOrDefault(k), (k, v) => Settings[k] = v);
            Playback = new VideoPlayback(new MediaConsent(Store, Asker)) { AllowLocal = true };   // served from loopback: the person's switch for their own network is on
            Playback.Refused += (key, why, address) => Refusals.Add((key, why, address));
        }

        public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(params VideoWant[] wanted) => Playback.Decide(wanted, () => { });
    }

    [Fact]
    public void A_face_with_no_file_ending_plays_nothing_and_asks_one_question_before_the_person_answers_then_is_marked_for_judging()
    {
        var rig = new Rig();
        var want = new VideoWant("face:1:0", "http://media.example.org/stream", false, Judge: true);
        Assert.Empty(rig.Decide(want));
        Assert.Empty(rig.Decide(want));
        Assert.Equal("media.example.org", Assert.Single(rig.Asker.Asked).Site);
        rig.Asker.Asked[0].Answer(true);
        Assert.Contains("face:1:0", rig.Decide(want).Keys);
        Assert.True(rig.Playback.Judged("face:1:0"));
        Assert.False(rig.Playback.Judged("face:1:1"));
    }

    [Fact]
    public void A_face_that_names_a_video_file_is_not_marked_for_judging()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        Assert.Contains("face:1:0", rig.Decide(new VideoWant("face:1:0", "http://media.example.org/clip.mp4", false)).Keys);
        Assert.False(rig.Playback.Judged("face:1:0"));
    }

    [Fact]
    public void Dont_play_for_a_face_with_no_file_ending_allows_nothing_and_is_not_asked_again()
    {
        var rig = new Rig();
        var want = new VideoWant("face:1:0", "http://media.example.org/stream", false, Judge: true);
        rig.Decide(want);
        rig.Asker.Asked[0].Answer(false);
        Assert.Empty(rig.Decide(want));
        Assert.Empty(rig.Decide(want));
        Assert.Single(rig.Asker.Asked);
        Assert.False(rig.Playback.Judged("face:1:0"));
    }

    [Fact]
    public void A_site_that_answered_not_a_video_is_told_in_plain_words_once_and_that_video_stays_stopped()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        var want = new VideoWant("face:1:0", "http://media.example.org/stream", false, Judge: true);
        Assert.Single(rig.Decide(want));
        rig.Playback.GateRefused("face:1:0", VideoAddressKind.NotVideo, "http://media.example.org/stream");
        rig.Playback.GateRefused("face:1:0", VideoAddressKind.NotVideo, "http://media.example.org/stream");
        Assert.Empty(rig.Decide(want));
        Assert.Equal([("face:1:0", VideoAddressKind.NotVideo, "http://media.example.org/stream")], rig.Refusals);
        Assert.Empty(rig.Asker.Asked);
    }

    [Theory]
    [InlineData(VideoAddressKind.Certificate)]
    [InlineData(VideoAddressKind.Downgrade)]
    [InlineData(VideoAddressKind.NotVideo)]
    public void A_refusal_for_the_same_address_shows_its_message_every_time_the_address_comes_back(VideoAddressKind why)
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        var want = new VideoWant("face:1:0", "http://media.example.org/stream", false, Judge: true);
        for (int round = 1; round <= 3; round++)
        {
            Assert.Single(rig.Decide(want));
            rig.Playback.GateRefused("face:1:0", why, "http://media.example.org/stream");
            Assert.Empty(rig.Decide(want));   // stopped, and not told a second time while it stays
            Assert.Equal(round, rig.Refusals.Count);
            Assert.Empty(rig.Decide());       // the address leaves ...
        }
        Assert.All(rig.Refusals, r => Assert.Equal((why, "http://media.example.org/stream"), (r.Why, r.Address)));
    }

    [Fact]
    public void A_refusal_is_shown_again_when_another_surface_or_a_changed_address_comes_back_but_not_while_it_stays()
    {
        var rig = new Rig();
        rig.Store.Set(MediaKind.Video, "media.example.org", SiteAnswer.Play);
        var first = new VideoWant("face:1:0", "http://media.example.org/stream", false, Judge: true);
        var other = new VideoWant("face:1:1", "http://media.example.org/stream", false, Judge: true);
        rig.Decide(first, other);
        rig.Playback.GateRefused("face:1:0", VideoAddressKind.Certificate, first.Address);
        rig.Playback.GateRefused("face:1:1", VideoAddressKind.Certificate, other.Address);
        rig.Decide(first, other);
        Assert.Equal(2, rig.Refusals.Count);   // one each surface, the same address
        rig.Decide(other);                     // the first surface's address is gone ...
        rig.Decide(first, other);              // ... and back: it plays again, and a new refusal is shown
        rig.Playback.GateRefused("face:1:0", VideoAddressKind.Certificate, first.Address);
        Assert.Equal(3, rig.Refusals.Count);
    }

    // ---- the wire and the client

    [Fact]
    public void A_judged_play_command_crosses_the_wire_and_a_plain_one_is_unchanged()
    {
        foreach (bool loop in new[] { false, true })
        {
            var judged = new HelperCommand("playurl", 4, Map: "http://media.example.org/stream?x=1", Loop: loop, Judge: true);
            Assert.Equal($"playjudged 4 {(loop ? 1 : 0)} http://media.example.org/stream?x=1", HelperWire.Format(judged));
            Assert.Equal(judged, HelperWire.Parse(HelperWire.Format(judged)));
        }
        Assert.Equal("playurl 4 1 http://media.example.org/clip.mp4", HelperWire.Format(new HelperCommand("playurl", 4, Map: "http://media.example.org/clip.mp4", Loop: true)));
    }

    [Theory]
    [InlineData("playjudged")]
    [InlineData("playjudged 4")]
    [InlineData("playjudged 4 1")]
    [InlineData("playjudged 4 2 http://media.example.org/")]
    [InlineData("playjudged x 1 http://media.example.org/")]
    public void A_judged_play_line_that_is_not_well_formed_is_not_read(string line) => Assert.Null(HelperWire.Parse(line));

    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public readonly Queue<string> Replies = new();
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) => Replies.TryDequeue(out line!);
        public bool HasExited => false;
        public void Dispose() { }
    }

    [Fact]
    public void The_client_sends_a_judged_play_command_only_when_asked_to_and_refuses_what_it_never_carries()
    {
        var link = new FakeLink();
        var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        Assert.NotNull(client.Open("face:1:0", 16, 16));
        Assert.True(client.PlayUrl("face:1:0", new Uri("http://media.example.org/stream"), false, judge: true));
        Assert.Equal("playjudged 1 0 http://media.example.org/stream", link.Sent[^1]);
        Assert.True(client.PlayUrl("face:1:0", new Uri("https://media.example.org/stream"), true, judge: true));
        Assert.Equal("playjudged 1 1 https://media.example.org/stream", link.Sent[^1]);
        Assert.True(client.PlayUrl("face:1:0", new Uri("http://media.example.org/clip.mp4"), false));
        Assert.Equal("playurl 1 0 http://media.example.org/clip.mp4", link.Sent[^1]);
        int sent = link.Sent.Count;
        Assert.False(client.PlayUrl("face:1:0", new Uri("ftp://media.example.org/stream"), false, judge: true));
        Assert.False(client.PlayUrl("face:1:0", new Uri("https://[2001:db8::1]/stream"), false, judge: true));
        Assert.Equal(sent, link.Sent.Count);
    }

    [Fact]
    public void A_not_a_video_reply_crosses_the_wire_and_reaches_the_event_with_its_kind()
    {
        Assert.Equal(new HelperReply("refused", 4, Detail: "notvideo http://media.example.org/stream?token=1"), HelperWire.ParseReply("refused 4 notvideo http://media.example.org/stream?token=1"));
        Assert.Null(HelperWire.ParseReply("refused 4 notvideo "));
        var link = new FakeLink();
        var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        client.Open("face:1:0", 16, 16);
        var told = new List<(string Key, VideoAddressKind Why, Uri Address)>();
        client.Refused += (key, why, address) => told.Add((key, why, address));
        link.Replies.Enqueue("refused 1 notvideo http://media.example.org/stream?token=1");
        client.Poll();
        Assert.Equal([("face:1:0", VideoAddressKind.NotVideo, new Uri("http://media.example.org/stream?token=1"))], told);
    }

    // ---- the gate, judging the answer (local servers)

    /// <summary>A small http server on the loopback address: <c>answer</c> gives the whole reply for each path; counts requests.</summary>
    private sealed class Site : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private int _requests;

        public Site(Func<string, string> answer)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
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
                                Interlocked.Increment(ref _requests);
                                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer(head.ToString().Split(' ')[1])), _stop.Token);
                            }
                            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
                        });
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Requests => Volatile.Read(ref _requests);
        public Uri At(string host, string path) => new($"http://{host}:{Port}{path}");
        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }

    private const string Body = "VIDEOBYTES-0123456789";

    private static string Answer(string? type, string body = Body, string status = "200 OK") =>
        $"HTTP/1.1 {status}\r\n{(type is null ? "" : $"Content-Type: {type}\r\n")}Connection: close\r\nContent-Length: {body.Length}\r\n\r\n{body}";

    private static HttpClient Through(SiteGate gate) =>
        new(new HttpClientHandler { Proxy = TestGate.Proxy(gate), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    private sealed class Gated : IDisposable
    {
        public readonly List<(Uri Address, GateRefusal Why)> Refused = [];
        public readonly List<Uri> Blocked = [];
        public readonly SiteGate Gate;
        public readonly HttpClient Client;

        public Gated(Func<string, bool> allowed, bool judge, System.Security.Cryptography.X509Certificates.X509Certificate2Collection? roots = null)
        {
            Gate = new SiteGate(allowed, a => { lock (Blocked) Blocked.Add(a); }, TestGate.Token, refused: (a, why) => { lock (Refused) Refused.Add((a, why)); }, testRoots: roots, judgeType: judge, allowLocal: () => true);
            Client = Through(Gate);
        }

        public void Dispose() { Client.Dispose(); Gate.Dispose(); }
    }

    [Theory]
    [InlineData("video/mp4")]
    [InlineData("VIDEO/WebM")]
    [InlineData("video/mp4; codecs=\"avc1.42E01E\"")]
    [InlineData("video/x-matroska")]
    [InlineData("application/ogg")]
    [InlineData("application/mp4")]
    public async Task A_judged_answer_that_says_video_is_passed_on_whole(string type)
    {
        using var site = new Site(_ => Answer(type));
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal(Body, await reply.Content.ReadAsStringAsync());
        Assert.Empty(gated.Refused);
    }

    [Theory]
    [InlineData("text/html")]
    [InlineData("text/html; charset=utf-8")]
    [InlineData("TEXT/PLAIN")]
    [InlineData("application/xhtml+xml")]
    [InlineData("application/json")]
    [InlineData("image/png")]
    [InlineData("application/vnd.apple.mpegurl")]
    [InlineData("application/octet-stream")]
    [InlineData("binary/octet-stream")]
    [InlineData("")]
    [InlineData(null)]
    public async Task A_judged_answer_that_does_not_say_video_is_refused_and_not_one_byte_of_it_is_passed_on(string? type)
    {
        using var site = new Site(_ => Answer(type));
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Empty(await reply.Content.ReadAsByteArrayAsync());
        Assert.Equal([(site.At("127.0.0.1", "/stream"), GateRefusal.NotVideo)], gated.Refused);
        Assert.Equal(1, site.Requests);
        Assert.Empty(gated.Blocked);
    }

    [Fact]
    public async Task A_gate_that_is_not_asked_to_judge_passes_a_page_on_as_it_always_did()
    {
        using var site = new Site(_ => Answer("text/html"));
        using var gated = new Gated(s => s == "127.0.0.1", judge: false);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/clip.mp4"));
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal(Body, await reply.Content.ReadAsStringAsync());
        Assert.Empty(gated.Refused);
    }

    [Fact]
    public async Task A_judged_gate_passes_a_partial_answer_that_says_video_and_a_redirect_that_names_where_it_goes()
    {
        using var site = new Site(path => path switch
        {
            "/part" => Answer("video/mp4", "ABC", "206 Partial Content"),
            "/start" => "HTTP/1.1 302 Found\r\nLocation: /end\r\nContent-Type: text/html\r\nConnection: close\r\nContent-Length: 0\r\n\r\n",
            _ => Answer("video/mp4"),
        });
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var part = await gated.Client.GetAsync(site.At("127.0.0.1", "/part"));
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        using var start = await gated.Client.GetAsync(site.At("127.0.0.1", "/start"));
        Assert.Equal(HttpStatusCode.Found, start.StatusCode);
        using var end = await gated.Client.GetAsync(site.At("127.0.0.1", "/end"));
        Assert.Equal(Body, await end.Content.ReadAsStringAsync());
        Assert.Empty(gated.Refused);
    }

    [Theory]
    [InlineData("400 Bad Request")]
    [InlineData("401 Unauthorized")]
    [InlineData("403 Forbidden")]
    [InlineData("404 Not Found")]
    [InlineData("410 Gone")]
    [InlineData("429 Too Many Requests")]
    [InlineData("500 Internal Server Error")]
    [InlineData("503 Service Unavailable")]
    public async Task A_judged_error_answer_is_refused_as_an_error_answer_not_as_not_a_video_and_not_one_byte_of_it_is_passed_on(string status)
    {
        using var site = new Site(_ => Answer("video/mp4", status: status));   // even one that says video
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Empty(await reply.Content.ReadAsByteArrayAsync());
        Assert.Equal([(site.At("127.0.0.1", "/stream"), GateRefusal.ErrorAnswer)], gated.Refused);
        Assert.Equal(1, site.Requests);
    }

    [Theory]
    [InlineData("300 Multiple Choices")]
    [InlineData("301 Moved Permanently")]
    [InlineData("302 Found")]
    [InlineData("304 Not Modified")]
    [InlineData("307 Temporary Redirect")]
    public async Task A_judged_redirect_with_no_location_is_refused_and_not_one_byte_of_it_is_passed_on(string status)
    {
        using var site = new Site(_ => Answer("video/mp4", status: status));
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Empty(await reply.Content.ReadAsByteArrayAsync());
        Assert.Equal([(site.At("127.0.0.1", "/stream"), GateRefusal.ErrorAnswer)], gated.Refused);
    }

    [Theory]
    [InlineData("404 Not Found")]
    [InlineData("302 Found")]
    public async Task A_gate_that_is_not_asked_to_judge_still_passes_an_error_or_a_bare_redirect_on(string status)
    {
        using var site = new Site(_ => Answer("text/html", status: status));
        using var gated = new Gated(s => s == "127.0.0.1", judge: false);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/clip.mp4"));
        Assert.Equal(int.Parse(status[..3]), (int)reply.StatusCode);
        Assert.Equal(Body, await reply.Content.ReadAsStringAsync());
        Assert.Empty(gated.Refused);
    }

    [Theory]
    [InlineData("video/mp4, text/html")]
    [InlineData("video/mp4,text/html")]
    [InlineData("text/html, video/mp4")]
    [InlineData("video/mp4; codecs=avc1, text/html")]
    [InlineData("video/mp4, video/mp4")]
    public async Task A_judged_answer_with_a_comma_joined_content_type_is_refused_like_a_repeated_one(string type)
    {
        using var site = new Site(_ => Answer(type));
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Empty(await reply.Content.ReadAsByteArrayAsync());
        Assert.Equal([(site.At("127.0.0.1", "/stream"), GateRefusal.NotVideo)], gated.Refused);
    }

    [Fact]
    public async Task A_comma_inside_a_quoted_parameter_is_not_a_second_type()
    {
        using var site = new Site(_ => Answer("video/mp4; codecs=\"avc1.42E01E,mp4a.40.2\""));
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal(Body, await reply.Content.ReadAsStringAsync());
        Assert.Empty(gated.Refused);
    }

    [Theory]
    [InlineData("203 Non-Authoritative Information")]
    [InlineData("205 Reset Content")]
    [InlineData("226 IM Used")]
    public async Task A_judged_answer_with_any_success_status_that_does_not_say_video_is_refused_not_only_200_and_206(string status)
    {
        using var site = new Site(_ => Answer("text/html", status: status));
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Empty(await reply.Content.ReadAsByteArrayAsync());
        Assert.Equal([(site.At("127.0.0.1", "/stream"), GateRefusal.NotVideo)], gated.Refused);
    }

    [Theory]
    [InlineData("Content-Type: video/mp4\r\nContent-Type: text/html\r\n")]
    [InlineData("Content-Type: text/html\r\nContent-Type: video/mp4\r\n")]
    [InlineData("Content-Type: video/mp4\r\nContent-Type: video/mp4\r\n")]
    public async Task A_judged_answer_with_more_than_one_content_type_is_refused_whatever_they_say(string headers)
    {
        using var site = new Site(_ => $"HTTP/1.1 200 OK\r\n{headers}Connection: close\r\nContent-Length: {Body.Length}\r\n\r\n{Body}");
        using var gated = new Gated(s => s == "127.0.0.1", judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Empty(await reply.Content.ReadAsByteArrayAsync());
        Assert.Equal([(site.At("127.0.0.1", "/stream"), GateRefusal.NotVideo)], gated.Refused);
    }

    [Fact]
    public async Task A_judged_gate_asks_nothing_of_a_site_that_is_not_allowed()
    {
        using var site = new Site(_ => Answer("video/mp4"));
        using var gated = new Gated(s => false, judge: true);
        using var reply = await gated.Client.GetAsync(site.At("127.0.0.1", "/stream"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, site.Requests);
        Assert.Empty(gated.Refused);
        Assert.Single(gated.Blocked);
    }

    [Fact]
    public async Task A_judged_https_answer_is_judged_the_same_way()
    {
        using var root = TestCertificates.Root();
        var now = DateTimeOffset.UtcNow;
        using var page = new TlsSite(TestCertificates.Leaf(root, ["localhost"], now.AddDays(-1), now.AddDays(30)), _ => Answer("text/html"));
        using var video = new TlsSite(TestCertificates.Leaf(root, ["localhost"], now.AddDays(-1), now.AddDays(30)), _ => Answer("video/mp4"));
        using var gated = new Gated(s => s == "localhost", judge: true, TestCertificates.Trusting(root));
        using var played = await gated.Client.GetAsync(SiteGate.ForEngine(video.At("localhost", "/stream")));
        Assert.Equal(Body, await played.Content.ReadAsStringAsync());
        using var refused = await gated.Client.GetAsync(SiteGate.ForEngine(page.At("localhost", "/stream")));
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Empty(await refused.Content.ReadAsByteArrayAsync());
        Assert.Equal([(page.At("localhost", "/stream"), GateRefusal.NotVideo)], gated.Refused);
    }

    // ---- with the pack: the real helper and engine

    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Viewer.MediaHelper.exe" : "Viewer.MediaHelper");
    private static readonly string ClipFile = Path.Combine(TestPaths.RepoRoot, "fixtures", "media", "test-clip.mp4");
    private static readonly byte[] Page = Encoding.ASCII.GetBytes("<html><body>not a video</body></html>");

    private sealed class Helper : IDisposable
    {
        public readonly List<string> Lines = [];
        public readonly HelperProcessLink Link;
        public readonly SharedFrame Frame = SharedFrame.Create(64, 64);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly string? _rootFile;

        public Helper(System.Security.Cryptography.X509Certificates.X509Certificate2? root = null)
        {
            if (root is not null)
            {
                _rootFile = TestTemp.NewFilePath("face-type-root", ".pem");
                File.WriteAllText(_rootFile, root.ExportCertificatePem());
            }
            Link = _rootFile is null ? HelperProcessLink.Start(Program) : HelperProcessLink.Start(Program, "--test-trust-root", _rootFile);
            Link.Send("local 1");   // served from loopback: the person's switch for their own network is on
            Link.Send(HelperWire.Format(new HelperCommand("open", 1, 64, 64, Frame.Name)));
            Next(l => l == "opened 1");
            Link.Send(HelperWire.Format(new HelperCommand("pack", Map: VideoPackFactAttribute.Folder!)));
            Next(l => l == "pack loaded");
        }

        public string Next(Func<string, bool> match)
        {
            while (_clock.Elapsed < TimeSpan.FromSeconds(90))
            {
                while (Link.TryReceive(out var line))
                {
                    if (!line.StartsWith("sound ", StringComparison.Ordinal)) Lines.Add(line);
                    if (match(line)) return line;
                }
                Thread.Sleep(10);
            }
            throw new TimeoutException(string.Join(" | ", Lines));
        }

        public string Play(Uri address, bool judged)
        {
            Link.Send(HelperWire.Format(new HelperCommand("playurl", 1, Map: address.AbsoluteUri, Judge: judged)));
            return Next(l => l.StartsWith("ended 1 ", StringComparison.Ordinal) || l.StartsWith("refused 1 ", StringComparison.Ordinal)
                          || l.StartsWith("needsite 1 ", StringComparison.Ordinal) || l.StartsWith("error 1 ", StringComparison.Ordinal));
        }

        public void Dispose()
        {
            Link.Dispose();
            Frame.Dispose();
            if (_rootFile is not null) TestTemp.Delete(_rootFile);
        }
    }

    [VideoPackFact]
    public void The_helper_plays_a_clip_served_at_an_http_address_with_no_file_ending_when_the_answer_says_video()
    {
        using var server = new HelperUrlTests.ClipServer(ClipFile);
        using var helper = new Helper();
        string result = helper.Play(server.At("127.0.0.1", "/stream"), judged: true);
        Assert.True(result.StartsWith("ended 1 ", StringComparison.Ordinal), $"the clip played to its end; the helper said: {string.Join(" | ", helper.Lines)}");
        var reply = HelperWire.ParseReply(result)!;
        Assert.True(reply.Frames > 0 && reply.Samples > 0, $"the engine decoded the clip: {reply.Frames} pictures, {reply.Samples} samples");
        Assert.DoesNotContain(helper.Lines, l => l.StartsWith("refused", StringComparison.Ordinal) || l.StartsWith("error", StringComparison.Ordinal));
    }

    [VideoPackFact]
    public void The_helper_plays_a_clip_served_at_an_https_address_with_no_file_ending_when_the_answer_says_video()
    {
        using var root = TestCertificates.Root();
        var now = DateTimeOffset.UtcNow;
        var file = File.ReadAllBytes(ClipFile);
        using var site = new TlsSite(TestCertificates.Leaf(root, ["localhost"], now.AddDays(-1), now.AddDays(30)), head => HttpsPlayClip.Answer(file, head), bytes: true);
        using var helper = new Helper(root);
        string result = helper.Play(site.At("localhost", "/stream"), judged: true);
        Assert.True(result.StartsWith("ended 1 ", StringComparison.Ordinal), $"the clip played to its end; the helper said: {string.Join(" | ", helper.Lines)}");
        var reply = HelperWire.ParseReply(result)!;
        Assert.True(reply.Frames > 0 && reply.Samples > 0);
        Assert.True(site.Requests >= 1);
    }

    [VideoPackFact]
    public void A_web_page_at_an_http_address_with_no_file_ending_is_told_not_a_video_and_nothing_is_decoded()
    {
        using var server = new HelperUrlTests.ClipServer(ClipFile, page: _ => Page, pageType: "text/html; charset=utf-8");
        using var helper = new Helper();
        var address = server.At("127.0.0.1", "/stream");
        Assert.Equal($"refused 1 notvideo {address.AbsoluteUri}", helper.Play(address, judged: true));
        Assert.DoesNotContain(helper.Lines, l => l.StartsWith("ended", StringComparison.Ordinal));
        Assert.Contains("playing 1", helper.Lines);
    }

    [VideoPackFact]
    public void A_web_page_at_an_https_address_with_no_file_ending_is_told_not_a_video()
    {
        using var root = TestCertificates.Root();
        var now = DateTimeOffset.UtcNow;
        using var site = new TlsSite(TestCertificates.Leaf(root, ["localhost"], now.AddDays(-1), now.AddDays(30)), _ => Answer("text/html"));
        using var helper = new Helper(root);
        var address = site.At("localhost", "/stream");
        Assert.Equal($"refused 1 notvideo {address.AbsoluteUri}", helper.Play(address, judged: true));
        Assert.DoesNotContain(helper.Lines, l => l.StartsWith("ended", StringComparison.Ordinal));
    }

    [VideoPackTheory]
    [InlineData("application/octet-stream")]
    [InlineData(null)]
    public void An_unknown_or_missing_type_is_told_not_a_video_even_when_the_bytes_are_one(string? type)
    {
        using var server = new HelperUrlTests.ClipServer(ClipFile, clipType: type);
        using var helper = new Helper();
        var address = server.At("127.0.0.1", "/stream");
        Assert.Equal($"refused 1 notvideo {address.AbsoluteUri}", helper.Play(address, judged: true));
        Assert.DoesNotContain(helper.Lines, l => l.StartsWith("ended", StringComparison.Ordinal));
    }

    [VideoPackFact]
    public void An_address_that_names_a_video_file_still_plays_whatever_type_the_site_gives_it()
    {
        using var server = new HelperUrlTests.ClipServer(ClipFile, clipType: "application/octet-stream");
        using var helper = new Helper();
        string result = helper.Play(server.At("127.0.0.1", "/test-clip.mp4"), judged: false);
        Assert.True(result.StartsWith("ended 1 ", StringComparison.Ordinal), $"the helper said: {string.Join(" | ", helper.Lines)}");
        Assert.True(HelperWire.ParseReply(result)!.Frames > 0);
    }

    [VideoPackFact]
    public void Nothing_connects_before_Allow_then_the_clip_at_an_address_with_no_file_ending_plays_through_the_viewers_own_decision_and_client()
    {
        using var server = new HelperUrlTests.ClipServer(ClipFile);
        var address = server.At("localhost", "/stream");
        var (parcel, objects, keys) = Scene(address.AbsoluteUri);
        var rig = new Rig();
        var clock = Stopwatch.StartNew();
        using var client = new MediaHelperClient(() => HelperProcessLink.Start(Program), () => clock.Elapsed);
        client.AllowLocal = true;   // served from loopback: the person's switch for their own network is on
        var said = new ConcurrentQueue<string>();
        client.Said += said.Enqueue;
        Assert.True(client.UsePack(VideoPackFactAttribute.Folder!));
        var wants = VideoWants.For(parcel, objects, keys);

        // the person has not answered: the question is asked, no surface is opened, no helper runs, and the server is never reached
        var allowed = rig.Playback.Decide(wants, () => { });
        Assert.Empty(allowed);
        client.Show([.. keys.Where(allowed.ContainsKey)], 64);
        for (var until = clock.Elapsed + TimeSpan.FromMilliseconds(600); clock.Elapsed < until;) { client.Poll(); Thread.Sleep(20); }
        Assert.False(client.Running);
        Assert.Equal(0, server.Requests);
        Assert.Equal("localhost", Assert.Single(rig.Asker.Asked).Site);

        // Play: the surface opens, the address goes to the helper marked for judging, and the clip plays
        rig.Asker.Asked[0].Answer(true);
        allowed = rig.Playback.Decide(wants, () => { });
        Assert.Contains(keys[0], allowed.Keys);
        client.Show([.. keys.Where(allowed.ContainsKey)], 64);
        Assert.True(client.PlayUrl(keys[0], allowed[keys[0]].Address, allowed[keys[0]].Loop, rig.Playback.Judged(keys[0])));
        string? ended = null;
        for (var cap = clock.Elapsed + TimeSpan.FromSeconds(90); ended is null && clock.Elapsed < cap;)
        {
            client.Poll();
            while (said.TryDequeue(out var line)) if (line.StartsWith("ended 1 ", StringComparison.Ordinal) || line.StartsWith("refused", StringComparison.Ordinal) || line.StartsWith("error", StringComparison.Ordinal)) ended = line;
            Thread.Sleep(20);
        }
        Assert.True(ended?.StartsWith("ended 1 ", StringComparison.Ordinal) == true, $"the helper said: {ended}");
        Assert.True(HelperWire.ParseReply(ended!)!.Frames > 0);
        Assert.True(server.Requests >= 1);
    }
}

/// <summary>The answer to a request for a clip with byte ranges, as the engine asks (the same as the https play tests give).</summary>
internal static class HttpsPlayClip
{
    public static byte[] Answer(byte[] file, string head)
    {
        long from = 0, to = file.Length - 1;
        bool ranged = false;
        foreach (var line in head.Split("\r\n"))
            if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
            {
                var bounds = line["Range: bytes=".Length..].Split('-');
                from = long.Parse(bounds[0]);
                if (bounds.Length > 1 && bounds[1].Length > 0) to = Math.Min(to, long.Parse(bounds[1]));
                ranged = true;
            }
        string header = ranged ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{to}/{file.Length}\r\n" : "HTTP/1.1 200 OK\r\n";
        header += $"Content-Type: video/mp4\r\nAccept-Ranges: bytes\r\nConnection: close\r\nContent-Length: {to - from + 1}\r\n\r\n";
        return [.. Encoding.ASCII.GetBytes(header), .. file.AsSpan((int)from, (int)(to - from + 1))];
    }
}
