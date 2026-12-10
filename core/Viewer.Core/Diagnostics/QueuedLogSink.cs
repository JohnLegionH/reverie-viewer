// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;

namespace Viewer.Core.Diagnostics;

/// <summary>
/// A writer thread in front of the log's outputs, for lines written every frame. An output can stop taking writes (a console pipe
/// nobody reads, a busy disk); a line given to <see cref="Deferred"/> is only put in a bounded queue, so the caller never waits for
/// that. The thread starts with the first deferred line. From then on every line goes through the queue, those given to
/// <see cref="Write"/> too: lines stay in order, and no caller is the one that meets a stopped output. A session that never defers a
/// line writes everything directly. A full queue drops the line and counts it; the count is written after the next line that gets
/// through.
/// </summary>
public sealed class QueuedLogSink : ILogSink
{
    /// <summary>About a minute of one line a frame.</summary>
    public const int DefaultCapacity = 4096;

    public const string DroppedEvent = "log.dropped";

    /// <summary>How long a quit waits for the queued lines.</summary>
    public static TimeSpan QuitLimit { get; } = TimeSpan.FromMilliseconds(500);

    private readonly ILogSink _inner;
    private readonly int _capacity;
    private readonly object _sync = new();
    private readonly Queue<LogEntry> _queue = new();
    private Thread? _thread;
    private bool _closing;      // quit: the writer ends once the queue is empty
    private bool _closed;       // the writer has ended; every line is written directly
    private long _dropped;

    public QueuedLogSink(ILogSink inner, int capacity = DefaultCapacity)
    {
        _inner = inner;
        _capacity = capacity;
        Deferred = new DeferredSink(this);
    }

    /// <summary>The side that never waits for the outputs.</summary>
    public ILogSink Deferred { get; }

    public void Write(LogEntry entry)
    {
        lock (_sync)
        {
            if (_thread is not null && !_closed)
            {
                Enqueue(entry);
                return;
            }
        }
        _inner.Write(entry);
    }

    private void Post(LogEntry entry)
    {
        lock (_sync)
        {
            if (!_closed)
            {
                if (_thread is null)
                {
                    _thread = new Thread(Run) { IsBackground = true, Name = "log-writer" };
                    _thread.Start();
                }
                Enqueue(entry);
                return;
            }
        }
        _inner.Write(entry);
    }

    private void Enqueue(LogEntry entry)   // under _sync
    {
        if (_queue.Count >= _capacity)
        {
            _dropped++;
            return;
        }
        _queue.Enqueue(entry);
        Monitor.Pulse(_sync);
    }

    private void Run()
    {
        while (true)
        {
            LogEntry? entry;
            lock (_sync)
            {
                while (_queue.Count == 0 && !_closing)
                    Monitor.Wait(_sync);
                if (!_queue.TryDequeue(out entry) && _dropped == 0)
                {
                    _closed = true;
                    return;
                }
            }
            if (entry is not null)
                Output(entry);
            ReportDropped();
        }
    }

    private void ReportDropped()
    {
        long count;
        lock (_sync)
        {
            count = _dropped;
            _dropped = 0;
        }
        if (count > 0)
            Output(new LogEntry(DateTimeOffset.UtcNow, LogLevel.Warn, "viewer", DroppedEvent, [new("count", count.ToString(CultureInfo.InvariantCulture))]));
    }

    private void Output(LogEntry entry)
    {
        try { _inner.Write(entry); } catch (Exception) { /* logging never throws */ }
    }

    /// <summary>For the quit: writes what is queued, waiting at most <paramref name="limit"/>. Lines written afterwards go directly to
    /// the outputs. False when the limit ran out first: the writer goes on with what is left for as long as the process lasts, and
    /// later lines still join the queue, so no caller is held by a stopped output while the viewer shuts down.</summary>
    public bool Close(TimeSpan limit)
    {
        Thread? thread;
        lock (_sync)
        {
            _closing = true;
            thread = _thread;
            if (thread is null)
            {
                _closed = true;
                return true;
            }
            Monitor.PulseAll(_sync);
        }
        return thread.Join(limit);
    }

    private sealed class DeferredSink(QueuedLogSink owner) : ILogSink
    {
        public void Write(LogEntry entry) => owner.Post(entry);
    }
}
