// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Core.Media.Packs;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// What is kept of a click on a face with video while the video pack is not there: a video starts only for a click that still stands, a
/// click during a removal does nothing, and a click never ends in silence.
/// </summary>
public sealed class PackClickTests
{
    private const string Face = "face:1:0";

    private static string Host(string file) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", file));

    [Fact]
    public void A_click_answered_with_download_starts_that_face_when_the_pack_is_in()
    {
        var click = new PackClickMemory();
        click.Clicked(Face);
        click.Answered(true);
        Assert.True(click.Finished(installed: true));
        Assert.Equal(Face, click.Resume);
    }

    [Fact]
    public void After_Not_now_a_later_download_starts_nothing()
    {
        var click = new PackClickMemory();
        click.Clicked(Face);
        click.Answered(false);
        Assert.Null(click.Waiting);
        Assert.False(click.Finished(installed: true));
        Assert.Null(click.Resume);
    }

    [Fact]
    public void A_failed_download_forgets_the_click()
    {
        var click = new PackClickMemory();
        click.Clicked(Face);
        Assert.Equal(Face, click.Waiting);
        Assert.False(click.Finished(installed: false));
        Assert.False(click.Finished(installed: true));
        Assert.Null(click.Resume);
    }

    [Fact]
    public void Forgetting_drops_both_the_waiting_click_and_the_face_about_to_start()
    {
        var click = new PackClickMemory();
        click.Ready(Face);
        Assert.Equal(Face, click.Resume);
        click.Forget();
        Assert.Null(click.Resume);
        click.Clicked(Face);
        click.Forget();
        Assert.False(click.Finished(installed: true));
    }

    [Theory]
    [InlineData(false, false, PackResume.Wait)]
    [InlineData(true, false, PackResume.NoPlayer)]
    [InlineData(true, true, PackResume.Start)]
    public void A_waiting_face_starts_or_is_told_there_is_no_player(bool helperLooked, bool player, PackResume expected) =>
        Assert.Equal(expected, PackClickMemory.Step(helperLooked, player));

    // ---- the Godot host is not compiled into the tests: what it must hand to core is read from its source

    [Fact]
    public void The_host_keeps_the_click_in_core_and_drops_it_on_an_answer_a_cancel_and_a_removal()
    {
        string packs = Host("Main.MediaPacks.cs");
        Assert.Contains("_packClick.Answered(yes);", packs);
        Assert.Matches(new Regex(@"private void CancelPackAsk\(\)\s*\{\s*_packClick\.Forget\(\);"), packs);
        Assert.Matches(new Regex(@"private bool RemoveVideoPack\(\)[\s\S]*?_packClick\.Forget\(\);"), packs);
        Assert.Contains("PackClickMemory.Step(", packs);
        Assert.Matches(new Regex(@"EnsureVideo\(made\);[\s\S]*?PackClickMemory\.Step\("), packs);
        Assert.DoesNotContain("_packClickFace", packs + Host("Main.MediaClick.cs"));
    }
}
