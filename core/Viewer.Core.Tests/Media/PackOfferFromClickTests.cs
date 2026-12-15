// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The video pack offered from a click on a face: the manifest built into the viewer, what a click on a face with video does for each state of
/// the manifest, and that a shipping build with no pack entry behaves exactly as it did before any offer existed.
/// </summary>
public sealed class PackOfferFromClickTests
{
    private const string Sha = "b9f6ab47000000000000000000000000000000000000000000000000000a3a42";

    private static string Manifest(params (string Platform, string Url)[] entries) =>
        "{\"packs\":[" + string.Join(",", entries.Select(e =>
            $"{{\"id\":\"video\",\"version\":\"1.0\",\"platform\":\"{e.Platform}\",\"url\":\"{e.Url}\",\"bytes\":1000,\"sha256\":\"{Sha}\"}}")) + "],\"withdrawn\":[]}";

    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([TestPaths.RepoRoot, .. parts]));

    [Fact]
    public void The_manifest_built_into_the_viewer_lists_no_pack_at_all()
    {
        // the first build to carry a pack entry changes this on purpose, together with the address and hash of the published file
        var manifest = EmbeddedPackManifest.Load("win-x64");
        Assert.Null(manifest.Offer("video"));
        Assert.False(manifest.ListsAnyPack);
        Assert.False(manifest.ListsOtherSystems);
    }

    [Fact]
    public void With_no_entry_a_click_gets_no_offer_no_hint_and_no_message()
    {
        var manifest = EmbeddedPackManifest.Load("win-x64");
        Assert.Equal(VideoPackStep.None, VideoPackPrompt.For(manifest, videoReady: false));
        Assert.Equal(VideoPackStep.None, VideoPackPrompt.For(PackManifest.Parse(null, "win-x64"), videoReady: false));
        Assert.Equal(VideoPackStep.None, VideoPackPrompt.For(PackManifest.Parse("{\"packs\":[],\"withdrawn\":[]}", "win-x64"), videoReady: false));
    }

    [Fact]
    public void An_entry_for_this_system_and_no_pack_offers_the_pack()
    {
        var manifest = PackManifest.Parse(Manifest(("win-x64", "https://downloads.example.org/video.zip")), "win-x64");
        Assert.Equal(VideoPackStep.Offer, VideoPackPrompt.For(manifest, videoReady: false));
    }

    [Fact]
    public void With_the_pack_there_is_nothing_to_offer()
    {
        var manifest = PackManifest.Parse(Manifest(("win-x64", "https://downloads.example.org/video.zip")), "win-x64");
        Assert.Equal(VideoPackStep.None, VideoPackPrompt.For(manifest, videoReady: true));
    }

    [Fact]
    public void Entries_for_other_systems_only_say_video_is_not_available_here_yet()
    {
        var manifest = PackManifest.Parse(Manifest(("win-x64", "https://downloads.example.org/video.zip")), "linux-x64");
        Assert.Null(manifest.Offer("video"));
        Assert.True(manifest.ListsOtherSystems);
        Assert.Equal(VideoPackStep.NotAvailable, VideoPackPrompt.For(manifest, videoReady: false));
    }

    [Fact]
    public void An_entry_that_is_not_complete_counts_for_no_system()
    {
        const string broken = "{\"packs\":[{\"id\":\"video\",\"version\":\"1.0\",\"platform\":\"win-x64\",\"url\":\"https://downloads.example.org/v.zip\",\"bytes\":0,\"sha256\":\"abc\"}]}";
        var manifest = PackManifest.Parse(broken, "linux-x64");
        Assert.False(manifest.ListsOtherSystems);
        Assert.Equal(VideoPackStep.None, VideoPackPrompt.For(manifest, videoReady: false));
    }

    [Fact]
    public void The_built_in_manifest_takes_plain_http_from_no_one()
    {
        // the call a shipping build makes (no loopback allowance) refuses a plain http address on this computer, and any http address
        Assert.Null(PackManifest.Parse(Manifest(("win-x64", "http://127.0.0.1:8080/video.zip")), "win-x64").Offer("video"));
        Assert.Null(PackManifest.Parse(Manifest(("win-x64", "http://downloads.example.org/video.zip")), "win-x64").Offer("video"));
        Assert.NotNull(PackManifest.Parse(Manifest(("win-x64", "https://downloads.example.org/video.zip")), "win-x64").Offer("video"));
    }

    [Theory]
    [InlineData(true, "X64", "win-x64")]
    [InlineData(true, "Arm64", "win-arm64")]
    public void The_platform_name_is_the_one_a_manifest_entry_uses(bool windows, string architecture, string expected) =>
        Assert.Equal(expected, PackPlatform.For(windows, linux: false, mac: false, Enum.Parse<System.Runtime.InteropServices.Architecture>(architecture)));

    [Fact]
    public void Other_systems_have_their_names_and_an_unknown_one_has_none()
    {
        Assert.Equal("linux-x64", PackPlatform.For(false, true, false, System.Runtime.InteropServices.Architecture.X64));
        Assert.Equal("linux-arm64", PackPlatform.For(false, true, false, System.Runtime.InteropServices.Architecture.Arm64));
        Assert.Equal("osx-arm64", PackPlatform.For(false, false, true, System.Runtime.InteropServices.Architecture.Arm64));
        Assert.Null(PackPlatform.For(false, false, false, System.Runtime.InteropServices.Architecture.X64));
        Assert.Null(PackPlatform.For(false, true, false, System.Runtime.InteropServices.Architecture.Wasm));
    }

    [Fact]
    public void Not_now_is_kept_for_the_session_and_forgotten_with_it()
    {
        var answers = new SessionPackAnswers();
        Assert.False(answers.IsRefused("video"));
        answers.SetRefused("video", true);
        Assert.True(answers.IsRefused("video"));
        Assert.False(answers.IsRefused("web"));
        answers.Clear();
        Assert.False(answers.IsRefused("video"));
    }

    [Fact]
    public void A_click_asks_once_and_a_refusal_is_not_asked_again_in_the_session()
    {
        var manifest = PackManifest.Parse(Manifest(("win-x64", "https://downloads.example.org/video.zip")), "win-x64");
        var asker = new CountingAsker();
        var answers = new SessionPackAnswers();
        var offers = new PackOffers(manifest, new PackStore(TestTemp.NewFolder("offer-click")), answers, asker);
        Assert.Equal(PackWant.Asking, offers.Want("video"));
        Assert.Equal(1, asker.Asked);
        asker.Answer!(false);   // Not now
        Assert.Equal(PackWant.Refused, offers.Want("video"));
        Assert.Equal(1, asker.Asked);
    }

    [Theory]
    [InlineData(PackInstallResult.Installed, "added")]
    [InlineData(PackInstallResult.WrongSize, "mismatch")]
    [InlineData(PackInstallResult.WrongHash, "mismatch")]
    [InlineData(PackInstallResult.DownloadFailed, "failed")]
    [InlineData(PackInstallResult.BadArchive, "failed")]
    [InlineData(PackInstallResult.WriteFailed, "failed")]
    public void The_word_after_a_download_names_a_mismatch_plainly(PackInstallResult result, string word) =>
        Assert.Equal(word, PackWords.Outcome(result));

    [Fact]
    public void The_new_words_are_in_the_catalogue_for_the_video_pack()
    {
        var strings = Source("host", "Viewer.Shell", "Strings", "en.json");
        foreach (var key in new[] { "media.hint.getpack", "media.note.novideo", "media.note.packrefused", "media.note.packbusy", "media.pack.done.mismatch.video" })
            Assert.Matches("\"" + Regex.Escape(key) + "\": \"[^\"]{10,}", strings);
        Assert.Contains("direct video links", Regex.Match(strings, "\"media.pack.ask.text.video\": \"([^\"]*)\"").Groups[1].Value);
        Assert.Contains("VLC", Regex.Match(strings, "\"media.pack.ask.text.video\": \"([^\"]*)\"").Groups[1].Value);
        Assert.Contains("not available on this system yet", Regex.Match(strings, "\"media.note.novideo\": \"([^\"]*)\"").Groups[1].Value);
        Assert.Contains("one-time download", Regex.Match(strings, "\"media.hint.getpack\": \"([^\"]*)\"").Groups[1].Value);
    }

    [Fact]
    public void The_development_manifest_variable_and_loopback_http_exist_only_inside_the_development_guard()
    {
        var source = Source("host", "Viewer.Godot", "Main.MediaPacks.cs");
        foreach (var token in new[] { "NV_MEDIA_PACK_MANIFEST", "NV_MEDIA_PACK_OFFER", "allowLoopbackHttp: true" })
            foreach (Match hit in Regex.Matches(source, Regex.Escape(token)))
            {
                int lineStart = source.LastIndexOf('\n', hit.Index) + 1;
                if (source[lineStart..hit.Index].TrimStart().StartsWith("//", StringComparison.Ordinal))
                    continue;   // a comment names it; only code can read it
                Assert.True(InsideDevelopmentGuard(source, hit.Index), $"{token} is outside #if NV_AUTOMATION");
            }
    }

    [Fact]
    public void A_shipping_build_makes_no_pack_machinery_when_the_manifest_lists_nothing()
    {
        var source = Source("host", "Viewer.Godot", "Main.MediaPacks.cs");
        // the built-in manifest is read, and with no pack in it nothing is made: no store, no offers, no folder
        int load = source.IndexOf("EmbeddedPackManifest.Load", StringComparison.Ordinal);
        Assert.True(load > 0);
        int guard = source.IndexOf("ListsAnyPack", load, StringComparison.Ordinal);
        int made = source.IndexOf("new PackStore", load, StringComparison.Ordinal);
        Assert.True(guard > 0 && made > guard, "a manifest with no pack must return before any store is made");
    }

    [Fact]
    public void The_pack_folder_a_shipping_build_plays_from_is_read_only_once_the_manifest_lists_a_pack()
    {
        var source = Source("host", "Viewer.Godot", "Main.MediaSurfaces.cs");
        int start = source.IndexOf("private string? VideoPackFolder()", StringComparison.Ordinal);
        string body = source[start..source.IndexOf("/// <summary>Every frame.</summary>", start, StringComparison.Ordinal)];
        int shipping = body.IndexOf("#else", StringComparison.Ordinal);
        Assert.True(shipping > 0);
        Assert.Contains("_packStore", body[shipping..]);   // with no store (no pack listed) this stays null, as before
        Assert.DoesNotContain("NV_VIDEO_PACK", body[shipping..]);
    }

    /// <summary>Is the character at <paramref name="at"/> inside a <c>#if NV_AUTOMATION</c> block (not past its #else or #endif)?</summary>
    private static bool InsideDevelopmentGuard(string source, int at)
    {
        int open = source.LastIndexOf("#if NV_AUTOMATION", at, StringComparison.Ordinal);
        if (open < 0)
            return false;
        int end = source.IndexOf("#endif", open, StringComparison.Ordinal);
        int otherwise = source.IndexOf("#else", open, StringComparison.Ordinal);
        int stop = otherwise >= 0 && otherwise < end ? otherwise : end;
        return at < stop;
    }

    private sealed class CountingAsker : IPackAsker
    {
        public int Asked;
        public Action<bool>? Answer;
        public void Ask(PackOffer offer, Action<bool> answered) { Asked++; Answer = answered; }
        public void Cancel() { }
    }
}
