// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.Json;
using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The words of the video pack offer, its hover note, the mismatch messages and the Preferences row, word for word.</summary>
public sealed class VideoPackWordingTests
{
    private static readonly Dictionary<string, string> Strings = JsonSerializer.Deserialize<Dictionary<string, string>>(
        File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Shell", "Strings", "en.json")))!;

    [Fact]
    public void The_offer_says_what_is_downloaded_who_sees_the_address_and_that_no_installer_runs() =>
        Assert.Equal("Video needs a one-time download: about {0} from {1}. It adds the VLC media player's video engine, which is free software. "
            + "Its licenses and source address come with it. Only direct video links play, not live streams or playlists. "
            + "{1}, and any site it passes the download to, will see your internet address. No installer runs.", Strings["media.pack.ask.text.video"]);

    [Fact]
    public void The_offer_has_its_title_and_the_two_buttons()
    {
        Assert.Equal("Video download", Strings["media.pack.title.video"]);
        Assert.Equal("Download", Strings["media.pack.ask.yes"]);
        Assert.Equal("Not now", Strings["media.pack.ask.no"]);
    }

    [Fact]
    public void The_hover_note_says_the_face_has_video_and_that_a_click_downloads_the_pack() =>
        Assert.Equal("Has video. Click to download the video pack.", Strings["media.hint.getpack"]);

    [Fact]
    public void A_mismatch_is_said_plainly_for_both_packs()
    {
        Assert.Equal("The video pack download didn't match what Reverie expects, so it was discarded. Nothing was added.", Strings["media.pack.done.mismatch.video"]);
        Assert.Equal("The web pages pack download didn't match what Reverie expects, so it was discarded. Nothing was added.", Strings["media.pack.done.mismatch.web"]);
    }

    [Fact]
    public void The_note_that_the_offer_comes_again_at_the_next_login_is_gone()
    {
        Assert.False(Strings.ContainsKey("media.note.packrefused"));
        Assert.DoesNotContain("next time you log in", Strings["media.pack.ask.text.video"]);
        Assert.DoesNotContain("Nothing is downloaded unless", Strings["media.pack.ask.text.video"]);
    }

    [Fact]
    public void The_preferences_row_has_its_words()
    {
        foreach (var key in new[] { "prefs.sound.videopack.label", "prefs.sound.videopack.installed", "prefs.sound.videopack.none", "prefs.sound.videopack.downloading",
                     "prefs.sound.videopack.unavailable", "prefs.sound.videopack.download", "prefs.sound.videopack.remove", "prefs.sound.videopack.tip" })
            Assert.True(Strings.TryGetValue(key, out var text) && text.Length >= 3, key);
        Assert.Contains("{0}", Strings["prefs.sound.videopack.installed"]);
        Assert.Contains("{1}", Strings["prefs.sound.videopack.installed"]);
    }

    [Theory]
    [InlineData(52_000_000L, "52")]
    [InlineData(1_000L, "1")]
    [InlineData(150_500_000L, "151")]
    public void The_size_never_has_a_breaking_space_before_its_unit(long bytes, string number)
    {
        string size = Viewer.Core.Media.Packs.PackSize.Text(bytes);
        Assert.StartsWith(number, size);
        Assert.EndsWith("MB", size);
        Assert.DoesNotContain(' ', size);          // no ordinary space
        Assert.Contains(PackSize.Joiner, size);     // the pair is joined by characters that forbid a break
    }
}
