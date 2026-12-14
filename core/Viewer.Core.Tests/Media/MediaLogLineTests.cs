// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using Viewer.Core.Diagnostics;
using Viewer.Core.Media;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The viewer log's lines about an object's media: the version's number without the avatar's id, and one line for a failing fetch.</summary>
public sealed class MediaLogLineTests
{
    private sealed class Lines : ILogSink
    {
        public readonly List<LogEntry> Entries = [];
        public void Write(LogEntry entry) { lock (Entries) Entries.Add(entry); }
        public string All => string.Join("\n", Entries.Select(e => e.Format()));
    }

    private static (CoreLog Log, Lines Sink) NewLog()
    {
        var sink = new Lines();
        return (new CoreLog(sink, "test"), sink);
    }

    private const string Agent = "6b2e1c3a-0d3f-4a52-9b0e-5a1f2c3d4e5f";

    [Theory]
    [InlineData("x-mv:0000000001/" + Agent, "0000000001")]
    [InlineData("x-mv:0000000042/00000000-0000-0000-0000-000000000000", "0000000042")]
    [InlineData("x-mv:7", "7")]
    [InlineData("", "unknown")]
    [InlineData("x-mv:/" + Agent, "unknown")]
    [InlineData("x-mv:12ab/" + Agent, "unknown")]
    [InlineData("v1/" + Agent, "unknown")]
    public void The_version_is_logged_as_its_number_only(string version, string expected) =>
        Assert.Equal(expected, MediaLogLines.VersionNumber(version));

    [Fact]
    public void The_object_update_line_and_the_answer_line_carry_no_avatar_id()
    {
        var (log, sink) = NewLog();
        var id = Guid.NewGuid();
        MediaLogLines.ObjectUpdate(log, id, "x-mv:0000000003/" + Agent, 2);
        MediaLogLines.FetchAnswer(log, id, true, "x-mv:0000000003/" + Agent, 2, 1, lastAttempt: false);
        Assert.Equal(2, sink.Entries.Count);
        Assert.DoesNotContain(Agent, sink.All);
        Assert.Contains("version=0000000003", sink.Entries[0].Format());
        Assert.Contains("version=0000000003", sink.Entries[1].Format());
    }

    [Fact]
    public void A_failing_fetch_writes_one_line_for_its_last_attempt_and_a_success_writes_one()
    {
        var (log, sink) = NewLog();
        var id = Guid.NewGuid();
        for (int attempt = 1; attempt <= 4; attempt++)
            MediaLogLines.FetchAnswer(log, id, false, "", -1, 0, lastAttempt: attempt == 4);
        Assert.Single(sink.Entries);
        Assert.Contains("ok=False", sink.Entries[0].Format());
        MediaLogLines.FetchAnswer(log, id, true, "x-mv:0000000001/" + Agent, 1, 1, lastAttempt: false);
        Assert.Equal(2, sink.Entries.Count);
        Assert.Contains("ok=True", sink.Entries[1].Format());
    }

    [Fact]
    public void A_region_with_no_media_capability_writes_one_line_for_the_last_attempt()
    {
        var (log, sink) = NewLog();
        var id = Guid.NewGuid();
        for (int attempt = 1; attempt <= 4; attempt++)
            MediaLogLines.NoCapability(log, id, attempt == 4);
        Assert.Equal("media.fetch-no-capability", Assert.Single(sink.Entries).Event);
    }

    [Fact]
    public async Task The_fetcher_marks_only_the_fourth_attempt_as_the_last()
    {
        var lasts = new ConcurrentQueue<bool>();
        var done = new TaskCompletionSource();
        using var fetcher = new PrimMediaFetcher<object>(
            (_, _, last, _) => { lasts.Enqueue(last); if (lasts.Count == 4) done.TrySetResult(); return Task.FromResult<IReadOnlyList<FaceMediaEntry>?>(null); },
            (_, _, _, _) => { }, (_, _) => Task.CompletedTask);
        fetcher.Want(new object(), Guid.NewGuid(), "x-mv:0000000001/" + Agent);
        await done.Task.WaitAsync(TimeSpan.FromSeconds(30));
        Assert.Equal([false, false, false, true], lasts);
    }

    [Fact]
    public void The_transport_writes_these_lines_only_through_the_log_lines_class()
    {
        string source = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "Viewer.Core", "Protocol", "LmvTransport.cs")));
        Assert.DoesNotContain("\"media.object-update\"", source);
        Assert.DoesNotContain("\"media.fetch-answer\"", source);
        Assert.DoesNotContain("\"media.fetch-no-capability\"", source);
        Assert.Contains("MediaLogLines.ObjectUpdate(", source);
        Assert.Contains("MediaLogLines.FetchAnswer(", source);
        Assert.Contains("MediaLogLines.NoCapability(", source);
    }
}
