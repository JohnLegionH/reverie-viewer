// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Diagnostics;
using Viewer.Core.Net;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The opt-in update notice: the question asked once (No unless chosen), nothing requested until the answer is Yes, at most one
/// answered request a day, silence on failure, and the notice's words from the release's marker lines. No test reaches the internet: the
/// request goes to a stand-in or a server on the loopback address.
/// </summary>
public class UpdateAtStartTests
{
    private sealed class MemoryStore : ISettingsStore
    {
        public string? Text;
        public string? Read() => Text;
        public bool Write(string text) { Text = text; return true; }
    }

    private static readonly DateTimeOffset Noon = new(2026, 3, 14, 12, 0, 0, TimeSpan.Zero);

    private static string Release(string tag, string body = "", string url = "https://github.com/JohnLegionH/reverie-viewer/releases/tag/v9") =>
        System.Text.Json.JsonSerializer.Serialize(new { tag_name = tag, html_url = url, body });

    private static (Func<string, Task<(int, string?)>> Get, List<string> Asked) StandIn(int status, string? body)
    {
        var asked = new List<string>();
        return (u => { asked.Add(u); return Task.FromResult((status, body)); }, asked);
    }

    private static SettingsService Said(bool yes, MemoryStore? store = null)
    {
        var s = new SettingsService(store ?? new MemoryStore());
        UpdateAtStart.Answer(s, yes);
        return s;
    }

    [Fact]
    public void The_question_is_due_until_answered_and_the_answer_is_kept_either_way()
    {
        foreach (bool yes in new[] { true, false })
        {
            var store = new MemoryStore();
            var s = new SettingsService(store);
            Assert.True(UpdateAtStart.QuestionDue(s));
            UpdateAtStart.Answer(s, yes);
            var again = new SettingsService(store);
            Assert.False(UpdateAtStart.QuestionDue(again));
            Assert.Equal(yes, again.Get(Settings.CheckForUpdatesAtStart));
        }
    }

    [Fact]
    public void The_question_asks_in_the_agreed_words_with_No_the_default()
    {
        var d = UpdateAtStart.Question(StringTable.English());
        Assert.Contains("Check for new versions when Reverie starts?", d.Body);
        Assert.Equal("Yes", d.ConfirmLabel);
        Assert.Equal("No", d.CancelLabel);
        Assert.True(d.DefaultIsCancel);
    }

    [Fact]
    public async Task Nothing_is_requested_before_the_answer_or_after_a_No()
    {
        var (get, asked) = StandIn(200, Release("v9.0.0"));
        var unanswered = new SettingsService(new MemoryStore());
        Assert.Null(await UpdateAtStart.RunAsync(unanswered, get, "0.1.0", Noon));
        Assert.Null(await UpdateAtStart.RunAsync(Said(false), get, "0.1.0", Noon));
        Assert.Empty(asked);
    }

    [Fact]
    public async Task With_Yes_the_menu_checks_request_is_made_at_most_once_a_day_also_across_restarts()
    {
        var (get, asked) = StandIn(200, Release("v9.0.0"));
        var store = new MemoryStore();
        var s = Said(true, store);
        Assert.NotNull(await UpdateAtStart.RunAsync(s, get, "0.1.0", Noon));
        Assert.Null(await UpdateAtStart.RunAsync(new SettingsService(store), get, "0.1.0", Noon.AddHours(23)));
        Assert.Single(asked);
        Assert.NotNull(await UpdateAtStart.RunAsync(new SettingsService(store), get, "0.1.0", Noon.AddHours(24)));
        Assert.Equal([UpdateCheck.LatestReleaseApi, UpdateCheck.LatestReleaseApi], asked);
    }

    [Fact]
    public async Task A_clock_set_back_does_not_stop_the_checks()
    {
        var (get, asked) = StandIn(200, Release("v9.0.0"));
        var s = Said(true);
        await UpdateAtStart.RunAsync(s, get, "0.1.0", Noon.AddYears(5));
        await UpdateAtStart.RunAsync(s, get, "0.1.0", Noon);
        Assert.Equal(2, asked.Count);
    }

    [Theory]
    [InlineData(500, "x")]
    [InlineData(200, "not json")]
    [InlineData(0, null)]
    public async Task An_error_is_silent_and_the_next_start_tries_again(int status, string? body)
    {
        var (get, asked) = StandIn(status, body);
        var s = Said(true);
        Assert.Null(await UpdateAtStart.RunAsync(s, get, "0.1.0", Noon));
        Assert.Null(await UpdateAtStart.RunAsync(s, get, "0.1.0", Noon.AddHours(1)));
        Assert.Equal(2, asked.Count);
    }

    [Fact]
    public async Task A_request_that_threw_does_not_count_and_an_answer_after_it_does()
    {
        var s = Said(true);
        Assert.Null(await UpdateAtStart.RunAsync(s, _ => throw new HttpRequestException("offline"), "0.1.0", Noon));
        var (get, asked) = StandIn(200, Release("v0.1.0"));
        Assert.Null(await UpdateAtStart.RunAsync(s, get, "0.1.0", Noon.AddMinutes(1)));
        Assert.Null(await UpdateAtStart.RunAsync(s, get, "0.1.0", Noon.AddMinutes(2)));
        Assert.Single(asked);   // "nothing newer" is an answer, and counts for the day
    }

    [Fact]
    public async Task Offline_and_refused_requests_are_silent()
    {
        var s = Said(true);
        Assert.Null(await UpdateAtStart.RunAsync(s, _ => throw new HttpRequestException("offline"), "0.1.0", Noon));
        Assert.Null(await UpdateAtStart.RunAsync(s, _ => throw new OutboundDeniedException("refused"), "0.1.0", Noon.AddDays(2)));
        Assert.Null(await UpdateAtStart.RunAsync(s, _ => throw new InvalidOperationException("odd"), "0.1.0", Noon.AddDays(4)));
    }

    [Fact]
    public async Task No_notice_for_the_running_or_an_older_release()
    {
        Assert.Null(await UpdateAtStart.RunAsync(Said(true), StandIn(200, Release("v0.1.0")).Get, "0.1.0", Noon));
        Assert.Null(await UpdateAtStart.RunAsync(Said(true), StandIn(200, Release("v0.0.9")).Get, "0.1.0", Noon));
    }

    [Theory]
    [InlineData("Fixes.", false, false)]
    [InlineData("Fixes.\r\nSecurity-Update: yes\r\nMore.", true, false)]
    [InlineData("  security-update:  YES  ", true, false)]
    [InlineData("Video-Pack-Update: yes", false, true)]
    [InlineData("Security-Update: yes\nVideo-Pack-Update: yes", true, true)]
    [InlineData("This is not a Security-Update: yes line", false, false)]
    [InlineData("Security-Update: no", false, false)]
    public async Task The_marker_lines_of_the_release_notes_are_read(string body, bool security, bool videoPack)
    {
        var n = await UpdateAtStart.RunAsync(Said(true), StandIn(200, Release("v0.2.0", body)).Get, "0.1.0", Noon);
        Assert.NotNull(n);
        Assert.Equal("0.2.0", n!.Version);
        Assert.Equal(security, n.Security);
        Assert.Equal(videoPack, n.VideoPack);
    }

    [Theory]
    [InlineData(false, false, "Version 0.2.0 of Reverie Viewer is available.")]
    [InlineData(true, false, "Version 0.2.0 of Reverie Viewer is available. It is a security update.")]
    [InlineData(false, true, "Version 0.2.0 of Reverie Viewer is available. It also updates the video pack.")]
    [InlineData(true, true, "Version 0.2.0 of Reverie Viewer is available. It is a security update. It also updates the video pack.")]
    public void The_notice_says_the_version_and_what_the_release_holds(bool security, bool videoPack, string body)
    {
        var d = UpdateAtStart.NoticeDialog(StringTable.English(), new UpdateFound("0.2.0", new Uri("https://example.org/r"), security, videoPack));
        Assert.Equal(body, d.Body);
        Assert.Equal("New version available", d.Title);
        Assert.Equal("Open the release page", d.ConfirmLabel);
        Assert.Equal("Close", d.CancelLabel);
    }

    [Fact]
    public void The_notice_among_the_notifications_opens_only_from_its_first_button_and_says_the_same()
    {
        var found = new UpdateFound("0.2.0", new Uri("https://example.org/r"), Security: true, VideoPack: false);
        int opened = 0;
        var n = UpdateAtStart.Notice(StringTable.English(), found, () => opened++);
        Assert.Equal("Version 0.2.0 of Reverie Viewer is available. It is a security update.", n.Body.Literal);
        Assert.Equal(2, n.Buttons.Count);
        Assert.NotNull(n.UniqueKey);
        n.Responder!(new(1, ""));
        Assert.Equal(0, opened);
        n.Responder!(new(0, ""));
        Assert.Equal(1, opened);
    }

    [Theory]
    [InlineData("https://github.com/JohnLegionH/reverie-viewer/releases/tag/v0.2.0", "https://github.com/JohnLegionH/reverie-viewer/releases/tag/v0.2.0")]
    [InlineData("file:///example/program.exe", UpdateAtStart.ReleasePage)]
    [InlineData("http://github.com/x", UpdateAtStart.ReleasePage)]
    [InlineData("https://example.org/releases", UpdateAtStart.ReleasePage)]
    [InlineData("nonsense", UpdateAtStart.ReleasePage)]
    [InlineData("https://example.org/JohnLegionH/reverie-viewer/releases", UpdateAtStart.ReleasePage)]
    [InlineData("https://github.com/example/reverie-viewer/releases", UpdateAtStart.ReleasePage)]
    [InlineData("https://api.github.com/JohnLegionH/reverie-viewer/releases", UpdateAtStart.ReleasePage)]
    public async Task The_link_is_only_ever_a_page_of_the_project(string given, string expected)
    {
        var n = await UpdateAtStart.RunAsync(Said(true), StandIn(200, Release("v0.2.0", url: given)).Get, "0.1.0", Noon);
        Assert.Equal(expected, n!.Page.ToString());
    }

    [Fact]
    public void The_setting_is_on_the_General_page_and_starts_off()
    {
        var def = PreferenceCatalog.Find(Settings.CheckForUpdatesAtStart.Key);
        Assert.NotNull(def);
        Assert.Equal(PrefPage.General, def!.Page);
        Assert.False(Settings.CheckForUpdatesAtStart.Default);
        Assert.Equal("Check for new versions when Reverie starts", StringTable.English().Get(def.LabelKey));
    }

    // ---- the real request, against a server on the loopback address

    private static async Task<(int Status, string Request)> Serve(TcpListener listener, int status, string body)
    {
        using var client = await listener.AcceptTcpClientAsync();
        using var stream = client.GetStream();
        var head = new StringBuilder();
        var one = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal) && await stream.ReadAsync(one) == 1)
            head.Append((char)one[0]);
        var bytes = Encoding.UTF8.GetBytes(body);
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {status} X\r\nContent-Length: {bytes.Length}\r\nConnection: close\r\n\r\n"));
        await stream.WriteAsync(bytes);
        return (status, head.ToString());
    }

    [Fact]
    public async Task The_request_goes_through_the_outbound_client_naming_only_the_viewer()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            string url = $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}/latest";
            var served = Serve(listener, 200, Release("v0.2.0"));
            var (status, body) = await UpdateCheck.HttpGet(new OutboundPolicy(new OutboundOptions()), new CoreLog(new ListSink(), "test"))(url);
            Assert.Equal(200, status);
            Assert.Contains("v0.2.0", body);
            var (_, request) = await served.WaitAsync(TimeSpan.FromSeconds(30));
            Assert.StartsWith("GET /latest HTTP/1.1", request);
            Assert.Contains("User-Agent: ReverieViewer\r\n", request);
            Assert.DoesNotContain("Cookie", request);
            Assert.DoesNotContain("Authorization", request);
        }
        finally { listener.Stop(); }
    }

    [Fact]
    public async Task The_outbound_rules_apply_to_the_request()
    {
        var strict = new OutboundPolicy(new OutboundOptions { Policy = "strict" });
        var get = UpdateCheck.HttpGet(strict, new CoreLog(new ListSink(), "test"));
        var s = Said(true);
        // an own-network address is refused by the rules before any connection, and the check stays silent
        await Assert.ThrowsAnyAsync<Exception>(() => get("http://127.0.0.1:9/latest"));
        Assert.Null(await UpdateAtStart.RunAsync(s, _ => get("http://127.0.0.1:9/latest"), "0.1.0", Noon));
    }
}
