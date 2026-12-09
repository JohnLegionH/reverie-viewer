// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Godot;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The batch worker of the render harness takes a case's request file (read, then move aside). Another process can have the file open at
/// that moment, and Windows then refuses with a sharing violation: the worker must wait and try again, and when the file stays
/// locked fail only that case, not end the process (an exit 2 that the launcher blamed on the case it was about to run).
/// The holder here is this test: it opens the request with no sharing, as the other process did, and lets go after a counted number of
/// pauses, so nothing depends on how long a wait really takes.
/// </summary>
public sealed class ServeRequestTakerTests
{
    private static string NewRequest(out string folder, string tag = "case-a-vulkan")
    {
        folder = TestTemp.NewFolder("serve-take");
        string request = Path.Combine(folder, tag + ".request");
        File.WriteAllLines(request, new[] { "timeout=60", "--test-render", "--tr-tag=" + tag });
        return request;
    }

    /// <summary>A pause that records the wait and calls <paramref name="onPause"/> with the number of pauses so far.</summary>
    private static Func<int, Task> Pauses(List<int> waits, Action<int> onPause) => ms => { waits.Add(ms); onPause(waits.Count); return Task.CompletedTask; };

    [Fact]
    public async Task A_request_held_open_with_no_sharing_is_taken_once_the_holder_lets_go()
    {
        string request = NewRequest(out string folder);
        var hold = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.None);
        var waits = new List<int>();
        try
        {
            var r = await ServeRequestTaker.TakeAsync(request, Pauses(waits, n => { if (n == 3) { hold.Dispose(); } }));
            Assert.True(r.Taken, "the request was not taken after the holder let go: " + r.Error);
            Assert.Equal(new[] { "timeout=60", "--test-render", "--tr-tag=case-a-vulkan" }, r.Lines);
            Assert.Equal(3, waits.Count);
            Assert.Equal(4, r.Attempts);
            Assert.True(File.Exists(request + ".taken"));
            Assert.False(File.Exists(request));
        }
        finally { hold.Dispose(); }
    }

    [Fact]
    public async Task A_request_that_can_be_read_but_not_moved_is_retried_on_the_move()
    {
        string request = NewRequest(out _);
        // read and write allowed to others, delete not: ReadAllLines works, File.Move is refused
        var hold = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        var waits = new List<int>();
        try
        {
            var r = await ServeRequestTaker.TakeAsync(request, Pauses(waits, n => { if (n == 2) hold.Dispose(); }));
            Assert.True(r.Taken, "not taken: " + r.Error);
            Assert.Equal(2, waits.Count);
            Assert.True(File.Exists(request + ".taken"));
        }
        finally { hold.Dispose(); }
    }

    [Fact]
    public async Task A_request_that_stays_locked_fails_with_the_step_and_the_exception_after_about_two_seconds_of_waiting()
    {
        string request = NewRequest(out _);
        using var hold = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.None);
        var waits = new List<int>();
        var r = await ServeRequestTaker.TakeAsync(request, Pauses(waits, _ => { }));
        Assert.False(r.Taken);
        Assert.Equal(TakeStep.Read, r.FailedStep);
        Assert.IsType<IOException>(r.Error);
        Assert.InRange(waits.Sum(), 1900, 2100);   // bounded: about two seconds in all
        Assert.Equal(waits.Count + 1, r.Attempts);
        Assert.True(File.Exists(request), "the request was moved although it could not be taken");
    }

    [Fact]
    public async Task An_exception_that_is_not_a_sharing_error_is_not_swallowed()
    {
        string folder = TestTemp.NewFolder("serve-take-missing");
        await Assert.ThrowsAsync<FileNotFoundException>(() => ServeRequestTaker.TakeAsync(Path.Combine(folder, "gone.request"), _ => Task.CompletedTask));
    }

    [Fact]
    public async Task Failing_a_case_writes_the_harness_error_and_a_done_file_with_the_harness_exit_code()
    {
        string request = NewRequest(out string folder, "case-b-d3d12");
        var failed = new TakeResult(null, TakeStep.Move, new IOException("The process cannot access the file because it is being used by another process."), 8);
        bool moved = await ServeRequestTaker.FailCaseAsync(folder, request, failed, _ => Task.CompletedTask);
        Assert.True(moved);
        Assert.Equal(ServeRequestTaker.HarnessErrorExit.ToString(), File.ReadAllText(Path.Combine(folder, "case-b-d3d12.done")));
        string text = File.ReadAllText(Path.Combine(folder, "case-b-d3d12.harness-error"));
        Assert.Contains("step=move", text);
        Assert.Contains("attempts=8", text);
        Assert.Contains("IOException: The process cannot access the file", text);
        Assert.True(File.Exists(request + ".failed"));
        Assert.False(File.Exists(request));
    }

    [Fact]
    public async Task Failing_a_case_whose_request_cannot_be_moved_says_so_and_still_writes_the_result()
    {
        string request = NewRequest(out string folder, "case-c-vulkan");
        using var hold = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.None);
        bool moved = await ServeRequestTaker.FailCaseAsync(folder, request, new TakeResult(null, TakeStep.Read, new IOException("in use"), 8), _ => Task.CompletedTask);
        Assert.False(moved);   // the loop must not pick this request up again
        Assert.True(File.Exists(Path.Combine(folder, "case-c-vulkan.done")));
        Assert.True(File.Exists(Path.Combine(folder, "case-c-vulkan.harness-error")));
    }

    [Fact]
    public async Task A_request_that_stays_unmovable_fails_at_the_move_step()
    {
        string request = NewRequest(out _);
        using var hold = new FileStream(request, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);   // readable, not movable
        var r = await ServeRequestTaker.TakeAsync(request, _ => Task.CompletedTask);
        Assert.False(r.Taken);
        Assert.Equal(TakeStep.Move, r.FailedStep);
        Assert.Equal(ServeRequestTaker.BackoffMs.Length + 1, r.Attempts);
    }

    [Fact]
    public async Task The_files_a_failed_case_writes_are_retried_when_they_are_locked_too()
    {
        string request = NewRequest(out string folder, "case-d-vulkan");
        string done = Path.Combine(folder, "case-d-vulkan.done.tmp");
        var hold = new FileStream(done, FileMode.Create, FileAccess.Write, FileShare.None);   // the scanner has the done file's temporary open
        var waits = new List<int>();
        try
        {
            bool moved = await ServeRequestTaker.FailCaseAsync(folder, request, new TakeResult(null, TakeStep.Read, new IOException("in use"), 8), Pauses(waits, n => { if (n == 2) hold.Dispose(); }));
            Assert.True(moved);
            Assert.Equal(2, waits.Count);
            Assert.Equal("97", File.ReadAllText(Path.Combine(folder, "case-d-vulkan.done")));
        }
        finally { hold.Dispose(); }
    }

    [Fact]
    public void A_request_that_could_not_be_moved_aside_is_not_offered_again_until_it_is_replaced()
    {
        string request = NewRequest(out string folder, "case-e-vulkan");
        var stuck = new HashSet<string>();
        Assert.Equal(request, ServeRequestTaker.NextRequest(folder, stuck));
        stuck.Add(ServeRequestTaker.StuckKey(request));
        Assert.Null(ServeRequestTaker.NextRequest(folder, stuck));
        File.WriteAllLines(request, new[] { "timeout=60", "--tr-tag=case-e-vulkan" });
        File.SetLastWriteTimeUtc(request, DateTime.UtcNow.AddMinutes(1));   // the launcher wrote a new request of the same name
        Assert.Equal(request, ServeRequestTaker.NextRequest(folder, stuck));
    }

    // ---- the serving loop itself (it needs the engine, so it is checked by what its source does) ----

    private static string ServeLoopSource()
    {
        string path = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "TestRender.Serve.cs");
        if (Environment.GetEnvironmentVariable("NV_RENDER_HOST_UNDER_TEST") is { Length: > 0 } other) path = Path.Combine(other, "TestRender.Serve.cs");
        string text = File.ReadAllText(path);
        int start = text.IndexOf("private async Task ServeLoop", StringComparison.Ordinal);
        Assert.True(start >= 0, "ServeLoop not found");
        return text[start..];
    }

    [Fact]
    public void The_serving_loop_takes_a_request_only_through_the_retrying_taker()
    {
        string loop = ServeLoopSource();
        Assert.Contains("ServeRequestTaker.TakeAsync(", loop);
        Assert.DoesNotMatch(new Regex(@"File\.ReadAllLines\(\s*request"), loop);
        Assert.DoesNotMatch(new Regex(@"File\.Move\(\s*request"), loop);
    }

    [Fact]
    public void The_serving_loop_fails_only_the_case_when_the_take_fails_and_logs_the_step_and_the_exception()
    {
        string loop = ServeLoopSource();
        Assert.Matches(new Regex(@"FailCaseAsync\([^;]*stuck\.Add\([^;]*;\s*failedCases\+\+;\s*continue;", RegexOptions.Singleline), loop);   // a failed case that stays in place is remembered, and the loop moves on
        Assert.Contains("NextRequest(folder, stuck)", loop);
        Assert.Contains("take failed", loop);
        Assert.Matches(new Regex(@"take failed.*FailedStep.*Error", RegexOptions.Singleline), loop);
    }

    [Fact]
    public void An_exception_that_is_not_a_sharing_error_still_stops_the_worker_with_exit_2()
    {
        string loop = ServeLoopSource();
        Assert.Contains("stopped by", loop);
        Assert.Matches(new Regex(@"catch \(Exception e\)\s*\{[^}]*stopped by[^}]*exit = 2;", RegexOptions.Singleline), loop);
    }
}
