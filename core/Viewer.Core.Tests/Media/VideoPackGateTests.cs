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
}
