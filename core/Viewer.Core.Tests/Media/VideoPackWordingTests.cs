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
    public void A_removal_that_waits_and_one_that_could_not_take_the_pack_away_say_so_plainly()
    {
        Assert.Equal("Removing...", Strings["prefs.sound.videopack.removing"]);
        Assert.Equal("Couldn't remove the video pack: a file is in use. Try again.", Strings["prefs.sound.videopack.removefailed"]);
    }

    [Fact]
    public void The_preferences_row_shows_those_words_for_those_states_and_the_host_removes_through_the_remover()
    {
        string sound = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "PreferencePages.Sound.cs"));
        Assert.Contains("VideoPackRowState.Installed when info.RemoveFailed => (_strings.Get(\"prefs.sound.videopack.removefailed\"), _strings.Get(\"prefs.sound.videopack.remove\"), true)", sound);
        Assert.Contains("VideoPackRowState.Removing => (_strings.Get(\"prefs.sound.videopack.removing\"), \"\", false)", sound);
        string packs = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.MediaPacks.cs"));
        Assert.Contains("_packRemover.Begin(StopMediaFaces,", packs);
        Assert.Contains("_packRemover.Poll(seconds)", packs);                       // tried again from the frame loop, never waited for
        Assert.Contains("VideoPackRow.For(_packManifest, _packStore, _packs?.IsDownloading(\"video\") ?? false, _packRemover.Status)", packs);
        Assert.DoesNotContain("Thread.Sleep", packs);
        string surfaces = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.MediaSurfaces.cs"));
        Assert.DoesNotContain("WaitForExit", surfaces);
    }

    [Fact]
    public void The_preferences_row_has_its_words()
    {
        foreach (var key in new[] { "prefs.sound.videopack.label", "prefs.sound.videopack.installed", "prefs.sound.videopack.none", "prefs.sound.videopack.downloading",
                     "prefs.sound.videopack.unavailable", "prefs.sound.videopack.removing", "prefs.sound.videopack.removefailed", "prefs.sound.videopack.download", "prefs.sound.videopack.remove", "prefs.sound.videopack.tip" })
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

    [Fact]
    public void The_joiner_is_a_word_joiner_a_no_break_space_and_a_word_joiner()
    {
        Assert.Equal("\u2060\u00A0\u2060", PackSize.Joiner);
        Assert.Equal("52\u2060\u00A0\u2060MB", PackSize.Text(52_000_000));
    }

    [Theory]
    [InlineData(1L)]
    [InlineData(52_000_000L)]
    [InlineData(1_073_741_824L)]
    public void No_character_of_the_size_text_allows_a_line_break(long bytes)
    {
        string size = PackSize.Text(bytes);
        // the only characters between the digits and the unit are the two that forbid a break; a hyphen, a dash or any breaking space would allow one
        string between = size[..^2].TrimStart("0123456789".ToCharArray());
        Assert.Equal(PackSize.Joiner, between);
        Assert.All(size, c => Assert.False(c != '\u00A0' && char.IsWhiteSpace(c) || c is '-' or '\u2010' or '\u2011' or '\u2012' or '\u2013' or '\u2014' or '\u200B', $"U+{(int)c:X4}"));
    }

    [Fact]
    public void The_installed_row_puts_the_pack_size_in_its_second_place_and_the_host_gives_it_the_joined_size()
    {
        string template = Strings["prefs.sound.videopack.installed"];
        Assert.Equal("Installed: version {0}, {1}", template);
        string shown = string.Format(template, "3.0.24", PackSize.Text(15_122_525));
        Assert.Equal("Installed: version 3.0.24, 16\u2060\u00A0\u2060MB", shown);
        string host = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "PreferencePages.Sound.cs"));
        Assert.Contains("_strings.Get(\"prefs.sound.videopack.installed\", info.Version ?? \"\", PackSize.Text(info.Bytes))", host);   // the row shows the joined size, never a plain "N MB"
    }

    [Fact]
    public void The_offer_text_is_given_the_joined_size()
    {
        Assert.Equal(PackSize.Text(52_000_000), Viewer.Shell.Sound.MediaPackSettings.SizeText(52_000_000));
        string host = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.MediaPacks.cs"));
        Assert.Contains("strings.Get($\"media.pack.ask.text.{id}\", MediaPackSettings.SizeText(bytes), site)", host);
    }
}
