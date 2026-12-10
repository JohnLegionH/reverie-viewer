// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;
using System.IO.Pipes;
using Viewer.Core.Diagnostics;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The writer thread between the frame loop and the log's outputs: a frame's lines are only queued, so a console pipe or a log file
/// that stops taking writes does not stop the frame. Each test has its own sink and queue, so the class runs in parallel.
/// </summary>
public class QueuedLogSinkTests
{
    // generous: only a call that is really blocked reaches it
    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(5);

    private static LogEntry Entry(string evt, string source = "viewer") =>
        new(new DateTimeOffset(2026, 1, 2, 3, 4, 5, TimeSpan.Zero), LogLevel.Info, source, evt, []);

    /// <summary>Holds every write until <see cref="Release"/>; records what was written, in order.</summary>
    private sealed class GateSink : ILogSink
    {
        private readonly ManualResetEventSlim _open = new(false);
        private readonly List<LogEntry> _written = [];
        public readonly ManualResetEventSlim Entered = new(false);
        public void Release() => _open.Set();
        public void Write(LogEntry entry)
        {
            Entered.Set();
            _open.Wait();
            lock (_written) _written.Add(entry);
        }
        public List<LogEntry> Written { get { lock (_written) return [.. _written]; } }
        public List<string> Events => Written.Select(e => e.Event).ToList();
    }

    /// <summary>Each write takes a while, as a slow disk or a slow reader does.</summary>
    private sealed class SlowSink(int ms) : ILogSink
    {
        private int _count;
        public int Count => Volatile.Read(ref _count);
        public void Write(LogEntry entry)
        {
            Thread.Sleep(ms);
            Interlocked.Increment(ref _count);
        }
    }

    private sealed class WriterSink(TextWriter writer) : ILogSink
    {
        public void Write(LogEntry entry) => writer.WriteLine(entry.Format());
    }

    private static Thread Run(Action action)
    {
        var t = new Thread(() => action()) { IsBackground = true };
        t.Start();
        return t;
    }

    private static FrameTimeLog FrameLogOver(QueuedLogSink queue)
    {
        var log = new CoreLog(queue.Deferred, "viewer");
        return new FrameTimeLog((evt, fields) => log.Info(evt, fields), FrameTimeLogMode.Full);
    }

    [Fact]
    public void Frames_go_on_while_the_console_pipe_is_not_being_read()
    {
        using var write = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.None, 1024);
        using var read = new AnonymousPipeClientStream(PipeDirection.In, write.ClientSafePipeHandle);
        var text = new StreamWriter(write) { AutoFlush = true };
        var queue = new QueuedLogSink(new TeeLogSink(new WriterSink(text)));
        var frames = FrameLogOver(queue);
        var loop = Run(() => { for (int i = 0; i < 200; i++) frames.EndFrame(16, 0, 0); });   // far more than the pipe's buffer holds
        bool returned = loop.Join(Cap);
        var drain = Run(() => { var buffer = new byte[4096]; try { while (read.Read(buffer, 0, buffer.Length) > 0) { } } catch (Exception) { } });
        loop.Join(Cap);
        queue.Close(Cap);
        write.Dispose();
        drain.Join(Cap);
        Assert.True(returned, "the frame calls waited for the pipe's reader");
    }

    [Fact]
    public void Frames_go_on_while_the_log_file_write_is_blocked()
    {
        var console = new ListSink();
        var file = new GateSink();
        var queue = new QueuedLogSink(new TeeLogSink(console, new LevelFilterSink(file, LogLevel.Info)));
        var frames = FrameLogOver(queue);
        var loop = Run(() => { for (int i = 0; i < 20; i++) frames.EndFrame(16, 0, 0); });
        bool returned = loop.Join(Cap);
        file.Release();
        loop.Join(Cap);
        Assert.True(queue.Close(Cap));
        Assert.True(returned, "the frame calls waited for the file");
        Assert.Equal(20, file.Written.Count);
    }

    [Fact]
    public void Frames_do_not_wait_for_a_slow_output()
    {
        var slow = new SlowSink(100);
        var queue = new QueuedLogSink(slow);
        var frames = FrameLogOver(queue);
        var clock = Stopwatch.StartNew();
        for (int i = 0; i < 30; i++) frames.EndFrame(16, 0, 0);   // 3 s of writing
        var took = clock.Elapsed;
        Assert.True(took < TimeSpan.FromSeconds(1.5), "30 frames took " + took.TotalMilliseconds + " ms");
        Assert.True(queue.Close(TimeSpan.FromSeconds(30)));
        Assert.Equal(30, slow.Count);
    }

    [Fact]
    public void A_full_queue_drops_lines_and_writes_how_many_at_the_next_successful_write()
    {
        var sink = new GateSink();
        var queue = new QueuedLogSink(sink, capacity: 4);
        var post = Run(() =>
        {
            queue.Deferred.Write(Entry("first"));
            sink.Entered.Wait(Cap);   // the first line is with the writer, so the queue is empty
            for (int i = 0; i < 10; i++) queue.Deferred.Write(Entry("line" + i));
        });
        bool returned = post.Join(Cap);
        sink.Release();
        post.Join(Cap);
        Assert.True(queue.Close(Cap));
        Assert.True(returned, "a full queue made the caller wait");
        Assert.Equal(["first", QueuedLogSink.DroppedEvent, "line0", "line1", "line2", "line3"], sink.Events);
        var dropped = sink.Written[1];
        Assert.Equal(LogLevel.Warn, dropped.Level);
        Assert.Equal([new KeyValuePair<string, string>("count", "6")], dropped.Fields);
    }

    [Fact]
    public void Lines_pending_at_quit_are_written_before_close_returns()
    {
        var sink = new GateSink();
        var queue = new QueuedLogSink(sink);
        var post = Run(() => { for (int i = 0; i < 50; i++) queue.Deferred.Write(Entry("line" + i)); });
        bool returned = post.Join(Cap);
        bool closed = false;
        var close = Run(() => closed = queue.Close(TimeSpan.FromSeconds(30)));
        sink.Release();
        Assert.True(close.Join(Cap));
        post.Join(Cap);
        Assert.True(returned);
        Assert.True(closed);
        Assert.Equal(Enumerable.Range(0, 50).Select(i => "line" + i), sink.Events);
    }

    [Fact]
    public void Quit_with_a_blocked_output_gives_up_at_the_limit_and_no_later_line_blocks()
    {
        var sink = new GateSink();
        var queue = new QueuedLogSink(sink);
        bool closed = true;
        var quit = Run(() =>
        {
            for (int i = 0; i < 5; i++) queue.Deferred.Write(Entry("line" + i));
            closed = queue.Close(TimeSpan.FromMilliseconds(200));
            queue.Write(Entry("quit.stage"));
            queue.Deferred.Write(Entry("late"));
        });
        bool returned = quit.Join(Cap);
        sink.Release();
        quit.Join(Cap);
        Assert.True(returned, "the quit was held by the blocked output");
        Assert.False(closed);
    }

    [Fact]
    public void Lines_keep_their_order_and_other_lines_do_not_wait_while_the_writer_is_behind()
    {
        var sink = new GateSink();
        var queue = new QueuedLogSink(sink);
        var post = Run(() =>
        {
            queue.Deferred.Write(Entry("frame1"));
            queue.Write(Entry("other"));
            queue.Deferred.Write(Entry("frame2"));
        });
        bool returned = post.Join(Cap);
        sink.Release();
        post.Join(Cap);
        Assert.True(queue.Close(Cap));
        Assert.True(returned, "a line outside the frame log waited behind the blocked writer");
        Assert.Equal(["frame1", "other", "frame2"], sink.Events);
    }

    [Fact]
    public void With_nothing_queued_a_line_is_written_before_the_call_returns_on_the_calling_thread()
    {
        int writer = 0;
        var queue = new QueuedLogSink(new ThreadSink(() => writer = Environment.CurrentManagedThreadId));
        queue.Write(Entry("session.start"));
        Assert.Equal(Environment.CurrentManagedThreadId, writer);
    }

    private sealed class ThreadSink(Action seen) : ILogSink
    {
        public void Write(LogEntry entry) => seen();
    }

    private sealed class ListSink : ILogSink
    {
        public readonly List<LogEntry> Entries = [];
        public void Write(LogEntry entry) => Entries.Add(entry);
    }

    private static string Host(string file) => File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", file));

    [Fact]
    public void The_viewer_queues_the_frame_logs_lines_and_flushes_them_when_it_quits()
    {
        var main = Host("Main.cs");
        Assert.Contains("new QueuedLogSink(", main);
        Assert.Contains("_logQueue.Deferred", Host("Main.FrameTime.cs"));
        int exit = main.IndexOf("public override void _ExitTree()", StringComparison.Ordinal);
        int close = main.IndexOf("_logQueue?.Close(", exit, StringComparison.Ordinal);
        int firstStage = main.IndexOf("_quitWatchdog.Enter(", exit, StringComparison.Ordinal);
        Assert.True(exit >= 0 && close > exit && close < firstStage, "_ExitTree flushes the log queue before its first stage");
    }
}
