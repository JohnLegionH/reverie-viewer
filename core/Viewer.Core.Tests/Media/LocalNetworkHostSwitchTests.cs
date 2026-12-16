// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Core.Media.Helper;
using Viewer.Shell;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The viewer's side of "Allow media from my own network": what the helper is told follows the person's setting, and the host hands the setting over in no other way.</summary>
public sealed class LocalNetworkHostSwitchTests
{
    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) { line = ""; return false; }
        public bool HasExited => false;
        public void Dispose() { }
        public IEnumerable<string> Local => Sent.Where(s => s.StartsWith("local", StringComparison.Ordinal));
    }

    private sealed class MemoryStore(string text) : ISettingsStore
    {
        private string _text = text;
        public string? Read() => _text;
        public bool Write(string json) { _text = json; return true; }
    }

    private static SettingsService Settings(bool? on) =>
        new(new MemoryStore(on is null ? "{}" : "{\"" + AudioLevels.MediaLocalNetwork.Key + "\":" + (on.Value ? "true" : "false") + "}"));

    [Theory]
    [InlineData(null)]
    [InlineData(false)]
    public void With_the_setting_off_or_never_touched_the_helper_is_not_told_to_allow_it(bool? stored)
    {
        var link = new FakeLink();
        using var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        MediaLocalNetworkSwitch.Apply(client, Settings(stored));
        Assert.False(client.AllowLocal);
        Assert.NotNull(client.Open("a", 4, 4));
        MediaLocalNetworkSwitch.Apply(client, Settings(stored));
        Assert.Empty(link.Local);
    }

    [Fact]
    public void With_the_setting_on_the_helper_is_told_to_allow_it()
    {
        var link = new FakeLink();
        using var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        Assert.NotNull(client.Open("a", 4, 4));
        MediaLocalNetworkSwitch.Apply(client, Settings(true));
        Assert.True(client.AllowLocal);
        Assert.Equal(["local 1"], link.Local);
    }

    [Fact]
    public void Turning_the_setting_off_again_tells_a_running_helper()
    {
        var link = new FakeLink();
        using var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        Assert.NotNull(client.Open("a", 4, 4));
        MediaLocalNetworkSwitch.Apply(client, Settings(true));
        MediaLocalNetworkSwitch.Apply(client, Settings(false));
        Assert.False(client.AllowLocal);
        Assert.Equal(["local 1", "local 0"], link.Local);
    }

    // The host project needs the engine and is not compiled into the tests, so its one call is read from the source.
    [Fact]
    public void The_host_hands_the_setting_over_with_that_call_on_every_plan_and_sets_it_nowhere_else()
    {
        string host = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot");
        string plan = File.ReadAllText(Path.Combine(host, "Main.MediaSurfaces.cs"));
        int start = plan.IndexOf("private void PlanMediaSurfaces(", StringComparison.Ordinal);
        Assert.True(start >= 0);
        Assert.Matches(new Regex(@"\A[^\n]*\n\s*\{\s*\n\s*var helper = media\.Helper;\s*\n\s*EnsureVideo\(media\);\s*\n(\s*//[^\n]*\n)*\s*MediaLocalNetworkSwitch\.Apply\(helper, UserSettings\(null\)\);"), plan[start..]);
        var writes = Directory.EnumerateFiles(host, "*.cs", SearchOption.AllDirectories)
            .SelectMany(f => File.ReadAllLines(f))
            .Where(l => Regex.IsMatch(l, @"\bAllowLocal\s*=(?!=)"));
        Assert.Empty(writes);
    }
}
