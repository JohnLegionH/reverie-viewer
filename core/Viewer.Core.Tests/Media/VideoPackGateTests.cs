// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The rule that a viewer whose built-in list names no video pack says nothing about video and makes nothing for it, for hover, click and notes
/// alike, held in core with the real built-in list (it was only in the host before, where no test runs it).
/// </summary>
public sealed class VideoPackGateTests
{
    private const string Sha = "b9f6ab47000000000000000000000000000000000000000000000000000a3a42";

    private static string Manifest(params string[] platforms) =>
        "{\"packs\":[" + string.Join(",", platforms.Select(p =>
            $"{{\"id\":\"video\",\"version\":\"1.0\",\"platform\":\"{p}\",\"url\":\"https://downloads.example.org/video.zip\",\"bytes\":1000,\"sha256\":\"{Sha}\"}}")) + "],\"withdrawn\":[]}";

    private sealed class CountingAsker : IPackAsker
    {
        public int Asked;
        public Action<bool>? Answer;
        public void Ask(PackOffer offer, Action<bool> answered) { Asked++; Answer = answered; }
        public void Cancel() { }
    }

    [Theory]
    [InlineData("win-x64")]
    [InlineData("win-arm64")]
    [InlineData("linux-x64")]
    [InlineData("linux-arm64")]
    [InlineData("osx-arm64")]
    [InlineData(null)]
    public void With_no_pack_entry_the_built_in_list_gives_no_hint_no_offer_and_no_message(string? platform)
    {
        var manifest = PackManifest.Parse("{\"packs\":[],\"withdrawn\":[]}", platform ?? "");
        foreach (bool ready in new[] { false, true })
            foreach (bool faceHasVideo in new[] { false, true })
                Assert.Equal(VideoPackFaceResponse.Nothing, VideoPackPrompt.Respond(manifest, ready, faceHasVideo));
    }

    [Fact]
    public void With_no_pack_entry_nothing_is_made_and_no_folder_is_asked_for()
    {
        int folderAsked = 0;
        var offers = VideoPackPrompt.Open(PackManifest.Parse("{\"packs\":[],\"withdrawn\":[]}", "win-x64"), () => { folderAsked++; return TestTemp.NewFolder("gate-none"); },
            allowLoopbackHttp: false, new SessionPackAnswers(), new CountingAsker(), out var store);
        Assert.Null(offers);
        Assert.Null(store);
        Assert.Equal(0, folderAsked);
    }

    [Fact]
    public void An_entry_for_this_system_hints_on_a_face_with_video_and_offers_on_a_click()
    {
        var manifest = PackManifest.Parse(Manifest("win-x64"), "win-x64");
        var response = VideoPackPrompt.Respond(manifest, videoReady: false, faceHasVideo: true);
        Assert.True(response.Hint);
        Assert.Equal(VideoPackClick.Offer, response.Click);
        Assert.Equal(VideoPackFaceResponse.Nothing, VideoPackPrompt.Respond(manifest, videoReady: false, faceHasVideo: false));   // a face with no video: nothing
        Assert.Equal(VideoPackFaceResponse.Nothing, VideoPackPrompt.Respond(manifest, videoReady: true, faceHasVideo: true));   // the pack is there: the usual play hint
    }

    [Fact]
    public void Entries_for_other_systems_only_give_no_hint_and_a_click_says_it_is_not_available()
    {
        var manifest = PackManifest.Parse(Manifest("win-x64"), "linux-x64");
        var response = VideoPackPrompt.Respond(manifest, videoReady: false, faceHasVideo: true);
        Assert.False(response.Hint);
        Assert.Equal(VideoPackClick.NotAvailable, response.Click);
    }

    [Fact]
    public void An_entry_makes_the_store_and_the_offers_and_asks_for_the_folder_once()
    {
        int folderAsked = 0;
        var manifest = PackManifest.Parse(Manifest("win-x64"), "win-x64");
        var offers = VideoPackPrompt.Open(manifest, () => { folderAsked++; return TestTemp.NewFolder("gate-entry"); }, allowLoopbackHttp: false,
            new SessionPackAnswers(), new CountingAsker(), out var store);
        Assert.NotNull(offers);
        Assert.NotNull(store);
        Assert.Equal(1, folderAsked);
    }

    [Fact]
    public void A_click_after_Not_now_offers_the_pack_again_every_time()
    {
        var manifest = PackManifest.Parse(Manifest("win-x64"), "win-x64");
        var asker = new CountingAsker();
        var offers = VideoPackPrompt.Open(manifest, () => TestTemp.NewFolder("gate-again"), false, new SessionPackAnswers(), asker, out _)!;
        for (int click = 1; click <= 3; click++)
        {
            Assert.Equal(PackWant.Asking, offers.AskAgain("video"));
            Assert.Equal(click, asker.Asked);
            asker.Answer!(false);   // Not now
        }
    }

    [Fact]
    public void The_host_raises_the_offer_again_on_a_click_and_no_longer_has_the_refused_note()
    {
        var click = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.MediaClick.cs"));
        Assert.Contains("WantPack(\"video\", again: true)", click);
        Assert.DoesNotContain("PackWant.Refused", click);
        Assert.DoesNotContain("packrefused", click);
        Assert.Contains("VideoPackPrompt.Respond(", click);   // hover and click both ask core's rule
        Assert.DoesNotContain("VideoPackStep.None", click);
    }

    // ---- the gate through Open: plain http from this computer only when the caller says so

    private sealed class ConnectionCounter : IDisposable
    {
        private readonly System.Net.Sockets.TcpListener _listener = new(System.Net.IPAddress.Loopback, 0);
        private int _connections;

        public ConnectionCounter()
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync();
                        Interlocked.Increment(ref _connections);   // counted, then closed without an answer
                    }
                }
                catch (Exception e) when (e is ObjectDisposedException or System.Net.Sockets.SocketException) { }
            });
        }

        public int Connections => Volatile.Read(ref _connections);
        public string Url => $"http://127.0.0.1:{((System.Net.IPEndPoint)_listener.LocalEndpoint).Port}/video.zip";
        public void Dispose() => _listener.Stop();
    }

    private static string LoopbackManifest(string url) =>
        $"{{\"packs\":[{{\"id\":\"video\",\"version\":\"1.0\",\"platform\":\"win-x64\",\"url\":\"{url}\",\"bytes\":1000,\"sha256\":\"{Sha}\"}}],\"withdrawn\":[]}}";

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Open_hands_the_loopback_choice_to_the_store_so_http_from_this_computer_is_fetched_only_when_allowed(bool allow, bool contacted)
    {
        using var server = new ConnectionCounter();
        var manifest = PackManifest.Parse(LoopbackManifest(server.Url), "win-x64", allowLoopbackHttp: true);   // the manifest allows it in both cases: the store must decide too
        Assert.NotNull(manifest.Offer("video"));
        Assert.NotNull(VideoPackPrompt.Open(manifest, () => TestTemp.NewFolder("gate-loopback"), allow, new SessionPackAnswers(), new CountingAsker(), out var store));
        var result = await store!.InstallAsync(manifest.Offer("video")!);
        Assert.Equal(PackInstallResult.DownloadFailed, result);   // the server hangs up without a reply
        Assert.Equal(contacted ? 1 : 0, server.Connections);
    }

    [Fact]
    public void An_entry_for_other_systems_only_still_makes_the_store_and_the_offers_for_the_row()
    {
        var manifest = PackManifest.Parse(Manifest("win-x64"), "linux-x64");
        Assert.True(manifest.ListsAnyPack);
        Assert.True(manifest.ListsOtherSystems);
        Assert.Null(manifest.Offer("video"));
        Assert.NotNull(VideoPackPrompt.Open(manifest, () => TestTemp.NewFolder("gate-other"), false, new SessionPackAnswers(), new CountingAsker(), out var store));
        Assert.NotNull(store);
    }

    [Fact]
    public void Other_systems_are_listed_only_for_the_pack_that_has_no_entry_for_this_one()
    {
        var other = PackManifest.Parse(Manifest("win-x64"), "linux-x64");
        Assert.True(other.ListsOtherSystemsFor("video"));
        Assert.False(other.ListsOtherSystemsFor("web"));                     // another pack: not listed at all
        var both = PackManifest.Parse(Manifest("win-x64", "linux-x64"), "linux-x64");
        Assert.NotNull(both.Offer("video"));
        Assert.True(both.ListsOtherSystems);                                  // an entry for another system is there ...
        Assert.False(both.ListsOtherSystemsFor("video"));                     // ... but this system has its own, so nothing is "not available"
        Assert.Equal(VideoPackStep.Offer, VideoPackPrompt.For(both, videoReady: false));
        Assert.Equal(VideoPackStep.None, VideoPackPrompt.For(PackManifest.Empty, videoReady: false));
        Assert.Equal(VideoPackStep.NotAvailable, VideoPackPrompt.For(other, videoReady: false));
        Assert.Equal(VideoPackStep.None, VideoPackPrompt.For(other, videoReady: true));
        Assert.False(PackManifest.Empty.ListsAnyPack);
    }

    // ---- what the manifest accepts

    private static string Entry(string url = "https://downloads.example.org/video.zip", string bytes = "1000", string? sha = null, string platform = "win-x64") =>
        $"{{\"packs\":[{{\"id\":\"video\",\"version\":\"1.0\",\"platform\":\"{platform}\",\"url\":\"{url}\",\"bytes\":{bytes},\"sha256\":\"{sha ?? Sha}\"}}],\"withdrawn\":[]}}";

    [Theory]
    [InlineData("bytes", "0")]
    [InlineData("bytes", "-5")]
    [InlineData("bytes", "1073741825")]            // one more than the largest download
    [InlineData("bytes", "\"1000\"")]               // text, not a number
    [InlineData("bytes", "1000.5")]
    [InlineData("sha", "b9f6ab47000000000000000000000000000000000000000000000000000a3a4")]      // 63 characters
    [InlineData("sha", "b9f6ab47000000000000000000000000000000000000000000000000000a3a420")]    // 65 characters
    [InlineData("sha", "g9f6ab47000000000000000000000000000000000000000000000000000a3a42")]     // not hexadecimal
    [InlineData("url", "http://downloads.example.org/video.zip")]       // plain http from another computer
    [InlineData("url", "http://127.0.0.1:8000/video.zip")]              // plain http from this computer, not allowed by default
    [InlineData("url", "https://user:secret@downloads.example.org/video.zip")]
    [InlineData("url", "ftp://downloads.example.org/video.zip")]
    [InlineData("url", "/video.zip")]
    public void An_entry_that_breaks_a_gate_is_left_out_for_this_system_and_for_the_others(string field, string value)
    {
        string json = field switch
        {
            "bytes" => Entry(bytes: value),
            "sha" => Entry(sha: value),
            _ => Entry(url: value),
        };
        foreach (var platform in new[] { "win-x64", "linux-x64" })   // the same gates before it is sorted into "this system" or "another"
        {
            var manifest = PackManifest.Parse(json, platform);
            Assert.Null(manifest.Offer("video"));
            Assert.False(manifest.ListsAnyPack);
        }
    }

    [Fact]
    public void An_entry_at_the_edge_of_every_gate_is_accepted()
    {
        Assert.Equal(1073741824L, PackManifest.Parse(Entry(bytes: "1073741824"), "win-x64").Offer("video")!.Bytes);
        Assert.Equal(1L, PackManifest.Parse(Entry(bytes: "1"), "win-x64").Offer("video")!.Bytes);
        Assert.Equal(Sha.ToLowerInvariant(), PackManifest.Parse(Entry(sha: Sha.ToUpperInvariant()), "win-x64").Offer("video")!.Sha256);
        Assert.NotNull(PackManifest.Parse(Entry(url: "http://127.0.0.1:8000/video.zip"), "win-x64", allowLoopbackHttp: true).Offer("video"));
        Assert.Null(PackManifest.Parse(Entry(url: "http://downloads.example.org/video.zip"), "win-x64", allowLoopbackHttp: true).Offer("video"));   // allowed from this computer only
        Assert.Null(PackManifest.Parse(Entry(url: "ftp://127.0.0.1/video.zip"), "win-x64", allowLoopbackHttp: true).Offer("video"));              // and only as http
    }

    // ---- a click that asks again, and what it leaves alone

    private static string TwoPacks() =>
        "{\"packs\":[" + string.Join(",", new[] { "video", "web" }.Select(id =>
            $"{{\"id\":\"{id}\",\"version\":\"1.0\",\"platform\":\"win-x64\",\"url\":\"https://downloads.example.org/{id}.zip\",\"bytes\":1000,\"sha256\":\"{Sha}\"}}")) + "],\"withdrawn\":[]}";

    [Fact]
    public void Asking_again_forgets_a_no_only_while_nothing_else_is_being_asked_or_downloaded()
    {
        var manifest = PackManifest.Parse(TwoPacks(), "win-x64");
        var answers = new SessionPackAnswers();
        var asker = new CountingAsker();
        var offers = new PackOffers(manifest, new PackStore(TestTemp.NewFolder("gate-again-other")), answers, asker);
        answers.SetRefused("web", true);
        Assert.Equal(PackWant.Asking, offers.Want("video"));                   // the video question is open
        Assert.Equal(PackWant.Refused, offers.AskAgain("web"));               // another pack's question is open: web's no stays
        Assert.True(answers.IsRefused("web"));
        Assert.Equal(PackWant.Asking, offers.AskAgain("video"));              // its own question: the same one
        Assert.Equal(1, asker.Asked);
        Assert.Equal(PackWant.Unavailable, offers.AskAgain("unknown"));       // no such pack: nothing changes
        var single = new PackOffers(PackManifest.Parse(Manifest("win-x64"), "win-x64"), new PackStore(TestTemp.NewFolder("gate-again-none")), answers, asker);
        answers.SetRefused("web", true);                                       // a pack this list has no entry for: its no is not touched either
        Assert.Equal(PackWant.Unavailable, single.AskAgain("web"));
        Assert.True(answers.IsRefused("web"));
    }

    [Fact]
    public void Asking_again_while_a_download_runs_leaves_every_no_in_place()
    {
        var manifest = PackManifest.Parse(TwoPacks(), "win-x64");
        var answers = new SessionPackAnswers();
        var asker = new CountingAsker();
        var gate = new TaskCompletionSource<PackInstallResult>();
        var store = new PackStore(TestTemp.NewFolder("gate-again-run"));
        var offers = new PackOffers(manifest, store, answers, asker, (_, _) => gate.Task);
        answers.SetRefused("web", true);
        Assert.Equal(PackWant.Asking, offers.Want("video"));
        asker.Answer!(true);                                                   // yes: video downloads
        Assert.True(offers.IsDownloading("video"));
        Assert.Equal(PackWant.Unavailable, offers.AskAgain("web"));
        Assert.True(answers.IsRefused("web"));                                // a download runs: the no stays
        gate.SetResult(PackInstallResult.DownloadFailed);
    }

    // ---- the host lines that choose between asking and asking again (the host cannot be built in this project: these read its text)

    [Fact]
    public void The_host_asks_again_on_a_click_and_on_Download_from_Preferences_and_only_there()
    {
        string packs = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.MediaPacks.cs"));
        Assert.Contains("again ? packs.AskAgain(id) : packs.Want(id)", packs);
        Assert.Contains("new(VideoPackRowNow, () => WantPack(\"video\", again: true), RemoveVideoPack)", packs);   // Download in Preferences
        Assert.Contains("\"ask_again\" => WantPack(id, again: true)", packs);
        Assert.Contains("\"want\" => WantPack(id).ToString()", packs);
        Assert.Equal(1, System.Text.RegularExpressions.Regex.Matches(packs, @"WantPack\([^)]*again: true\)").Count(m => m.Value.Contains("\"video\"")));   // one Preferences callback
    }
}
