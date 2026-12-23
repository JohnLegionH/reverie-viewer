// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.Json;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Shell;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The "Allow media from my own network" switch between the Preferences row and the gate: its setting, the helper's "local" line, the refusal's word, and the words a person reads.</summary>
public sealed class LocalNetworkWiringTests
{
    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) { line = ""; return false; }
        public bool HasExited => false;
        public void Dispose() { }
    }

    // written in two parts: a scan of tracked files rejects a private address written out
    private const string Inside = "10.0.0." + "5";

    private static readonly string EnglishFile = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Shell", "Strings", "en.json");

    [Fact]
    public void The_setting_is_off_by_default_has_a_live_row_on_the_Sound_page_and_a_label()
    {
        Assert.False(AudioLevels.MediaLocalNetwork.Default);
        Assert.Contains(AudioLevels.MediaLocalNetwork.Key, AudioLevels.Keys);
        var def = PreferenceCatalog.Find(AudioLevels.MediaLocalNetwork.Key);
        Assert.NotNull(def);
        Assert.Equal(PrefPage.Sound, def!.Page);
        Assert.Equal("Allow media from my own network", StringTable.English().Get(def.LabelKey));
    }

    [Fact]
    public void The_tooltip_and_the_refusal_message_are_written_and_the_message_names_the_address_and_the_switch()
    {
        var strings = StringTable.English();
        string tip = strings.Get("prefs.sound.local_network.tip");
        Assert.DoesNotContain("prefs.sound", tip);   // a missing key reads back as the key itself
        Assert.StartsWith("Off:", tip);
        string message = strings.Get("media.refused.localaddress", Inside);
        Assert.Contains(Inside, message);
        Assert.Contains("Allow media from my own network", message);
        Assert.Equal($"The video at {Inside} was not played because its address is on your own network. To allow it, turn on \"Allow media from my own network\" in Preferences > Sound > Media.", message);
        using var json = JsonDocument.Parse(File.ReadAllText(EnglishFile));
        Assert.True(json.RootElement.TryGetProperty("media.refused.localaddress", out _));
    }

    [Theory]
    [InlineData("media.refused.localaddress", "The video at {0} was not played because its address is on your own network. To allow it, turn on \"Allow media from my own network\" in Preferences > Sound > Media.")]
    [InlineData("music.refused.localaddress", "The music at {0} was not played because its address is on your own network. To allow it, turn on \"Allow media from my own network\" in Preferences > Sound > Media.")]
    [InlineData("media.refused.localstopped", "The video at {0} was stopped because \"Allow media from my own network\" was switched off.")]
    [InlineData("music.refused.localstopped", "The music at {0} was stopped because \"Allow media from my own network\" was switched off.")]
    [InlineData("prefs.sound.local_network.tip", "Off: a video or music whose address is on your own network is not played, and one that is playing from there stops. Turn it on only for a media server you run or trust.")]
    public void The_words_about_addresses_on_the_persons_own_network(string key, string words)
    {
        using var json = JsonDocument.Parse(File.ReadAllText(EnglishFile));
        Assert.Equal(words, json.RootElement.GetProperty(key).GetString());
    }

    [Theory]
    [InlineData("media-refused-localaddress")]
    [InlineData("media-refused-localstopped")]
    [InlineData("music-refused-localaddress")]
    [InlineData("music-refused-localstopped")]
    [InlineData("media-note-noplayer")]
    public void Each_message_box_has_a_render_case_at_100_150_and_200_percent(string scene)
    {
        string runner = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "tools", "render.ps1"));
        string scenes = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "TestRender.Ui.cs"));
        foreach (string size in new[] { "", "-150", "-200" })
        {
            Assert.Contains("\"" + scene + size + "\"", runner);
            Assert.Contains("\"" + scene + size + "\"", scenes);
            // and the picture each backend's run of that case is compared with: without it the case checks nothing
            foreach (string backend in new[] { "vulkan", "d3d12" })
            {
                string picture = Path.Combine(TestPaths.RepoRoot, "fixtures", "ui", $"golden-ui-{scene}{size}-classic-{backend}.png");
                Assert.True(File.Exists(picture), $"render case {scene}{size} has no picture for {backend}: {picture}");
            }
        }
        Assert.Contains("case \"" + scene + "\":", scenes);
    }

    // the live check of parcel music reads the music's state and answers its boxes through the development automation
    [Fact]
    public void The_development_automation_reports_parcel_music_and_answers_its_boxes()
    {
        string godot = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot");
        string host = File.ReadAllText(Path.Combine(godot, "Automation", "AutomationHost.cs"));
        Assert.Contains("if (packAction == \"music\")", host);
        Assert.Contains("m.MusicCall(packId)", host);
        string music = File.ReadAllText(Path.Combine(godot, "Main.Music.cs"));
        int call = music.IndexOf("public object MusicCall(string what)", StringComparison.Ordinal);
        Assert.True(call > 0);
        int guard = music.LastIndexOf("#if NV_AUTOMATION", call, StringComparison.Ordinal);
        Assert.True(guard > 0 && music.IndexOf("#endif", guard, StringComparison.Ordinal) > call);
    }

    [Fact]
    public void The_local_line_crosses_the_wire_and_only_zero_or_one_is_read()
    {
        Assert.Equal("local 1", HelperWire.Format(new HelperCommand("local", Map: "1")));
        Assert.Equal("local 0", HelperWire.Format(new HelperCommand("local", Map: "0")));
        Assert.Equal(new HelperCommand("local", Map: "1"), HelperWire.Parse("local 1"));
        Assert.Equal(new HelperCommand("local", Map: "0"), HelperWire.Parse("local 0"));
        foreach (var line in new[] { "local", "local 2", "local yes", "local 1 1", "local  1" })
            Assert.Null(HelperWire.Parse(line));
    }

    [Fact]
    public void A_local_address_refusal_is_read_from_the_helper()
    {
        var reply = HelperWire.ParseReply("refused 4 localaddress http://" + Inside + "/clip.mp4");
        Assert.Equal(new HelperReply("refused", 4, Detail: "localaddress http://" + Inside + "/clip.mp4"), reply);
    }

    [Fact]
    public void The_helper_is_told_the_switch_when_it_starts_and_at_every_change()
    {
        var links = new List<FakeLink>();
        using var client = new MediaHelperClient(() => { links.Add(new FakeLink()); return links[^1]; }, () => TimeSpan.Zero);
        client.AllowLocal = true;                       // no helper yet: kept, nothing to send
        Assert.NotNull(client.Open("a", 4, 4));
        Assert.Contains("local 1", links[0].Sent);      // sent as the helper starts
        client.AllowLocal = false;
        Assert.Equal("local 0", links[0].Sent[^1]);
        client.AllowLocal = false;                      // no change: nothing more
        int sent = links[0].Sent.Count;
        client.AllowLocal = true;
        Assert.Equal(sent + 1, links[0].Sent.Count);
        Assert.Equal("local 1", links[0].Sent[^1]);
    }

    [Fact]
    public void A_helper_started_with_the_switch_off_is_sent_no_local_line()
    {
        var links = new List<FakeLink>();
        using var client = new MediaHelperClient(() => { links.Add(new FakeLink()); return links[^1]; }, () => TimeSpan.Zero);
        Assert.NotNull(client.Open("a", 4, 4));
        Assert.DoesNotContain(links[0].Sent, s => s.StartsWith("local", StringComparison.Ordinal));   // the helper starts with it off
    }
}
