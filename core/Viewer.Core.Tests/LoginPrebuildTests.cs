// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

public class LoginPrebuildTests
{
    private static (LoginPrebuild Prebuild, List<string> Built) Make(params string[] names)
    {
        var built = new List<string>();
        return (new LoginPrebuild(names.Select(n => (n, (Action)(() => built.Add(n)))).ToArray()), built);
    }

    [Fact]
    public void Every_window_is_built_during_the_login_so_none_is_left_for_the_world_frame()
    {
        var (prebuild, built) = Make("a", "b", "c");
        for (int frame = 0; frame < 3; frame++) prebuild.Frame(loginInProgress: true);
        Assert.Equal(["a", "b", "c"], built);
        Assert.True(prebuild.Done);
    }

    [Fact]
    public void The_menus_are_held_only_while_a_login_is_in_progress_and_the_world_has_not_shown()
    {
        var (prebuild, _) = Make("a", "b");
        Assert.True(prebuild.HoldsMenus(loginInProgress: true, inWorld: false));
        Assert.False(prebuild.HoldsMenus(loginInProgress: false, inWorld: false));
        // the session is there before the login stops being busy: a hold taken then would never be released
        Assert.False(prebuild.HoldsMenus(loginInProgress: true, inWorld: true));
    }

    [Fact]
    public void At_most_one_window_is_built_in_a_frame()
    {
        var (prebuild, built) = Make("a", "b");
        Assert.Equal("a", prebuild.Frame(loginInProgress: true));
        Assert.Single(built);
        Assert.False(prebuild.Done);
    }

    [Fact]
    public void Nothing_is_built_without_a_login_and_a_built_window_is_not_built_again()
    {
        var (prebuild, built) = Make("a");
        prebuild.Frame(loginInProgress: false);
        Assert.Empty(built);
        prebuild.Frame(loginInProgress: true);
        Assert.Null(prebuild.Frame(loginInProgress: true));   // a later login finds it done
        Assert.Equal(["a"], built);
    }

    [Fact]
    public void Menus_added_by_the_early_windows_stay_out_until_the_world()
    {
        static TopMenuEntryView Entry(string id, bool enabled = true) => new(id, id, id, null, null, enabled, null, null);
        TopMenuView[] before = [new("app", "app", true, [Entry("prefs")]), new("me", "me", false, [Entry("profile", false)])];
        var hold = MenuHold.Of(before);
        TopMenuView[] after = [new("app", "app", true, [Entry("prefs")]), new("me", "me", false, [Entry("profile"), Entry("appearance")]),
            new("world", "world", false, [Entry("map")])];
        var shown = hold.Apply(after);
        Assert.Equal(["app", "me"], shown.Select(m => m.Id));
        var me = Assert.Single(shown[1].Entries);
        Assert.Equal("profile", me.Id);
        Assert.True(me.Enabled);   // an entry that was there stays live
    }

    /// <summary>Every window the viewer makes when a session reaches the world is in the prebuild list, so none of that work lands on the first
    /// in-world frame. The two installed at start-up are the only others.</summary>
    [Fact]
    public void The_viewer_builds_every_in_world_window_ahead_of_the_world()
    {
        string host = Path.Combine(RepoRoot(), "host", "Viewer.Godot");
        string prebuildFile = Path.Combine(host, "Main.Prebuild.cs");
        Assert.True(File.Exists(prebuildFile), "no prebuild list: the windows are all built on the first in-world frame");
        string prebuild = File.ReadAllText(prebuildFile);
        string[] atStartup = ["PreferencesFeature", "CommandListFeature"];
        var installed = Directory.GetFiles(host, "Main*.cs")
            .Where(f => !f.EndsWith("Main.ViewChecks.cs", StringComparison.Ordinal))
            .SelectMany(f => Regex.Matches(File.ReadAllText(f), @"\b(\w+Feature)\.Install\(").Select(m => m.Groups[1].Value))
            .Distinct().Except(atStartup).ToList();
        Assert.NotEmpty(installed);
        foreach (var feature in installed)
            Assert.Contains($"\"{feature}\"", prebuild);
        Assert.Contains("(\"EditPanel\", EnsureEditPanel)", prebuild);   // the Build window is no Feature.Install, and the largest step
        string main = File.ReadAllText(Path.Combine(host, "Main.cs"));
        int process = main.IndexOf("public override void _Process", StringComparison.Ordinal);
        int tick = main.IndexOf("PrebuildFrame();", process, StringComparison.Ordinal);
        Assert.True(tick > 0 && tick < main.IndexOf("UpdateComms();", process, StringComparison.Ordinal), "the prebuild is not run each frame before the session is attached");
    }

    private static string RepoRoot()
    {
        string dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "Viewer.sln"))) dir = Path.GetDirectoryName(dir)!;
        return dir ?? throw new InvalidOperationException("repository root not found");
    }
}
