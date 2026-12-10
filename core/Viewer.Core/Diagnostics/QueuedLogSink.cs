// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;

namespace Viewer.Core.Diagnostics;

/// <summary>
/// A writer thread in front of the log's outputs, for lines written every frame. An output can stop taking writes (a console pipe
/// nobody reads, a busy disk); a line given to <see cref="Deferred"/> is only put in a bounded queue, so the caller never waits for
/// that. A line given to <see cref="Write"/> is written on the calling thread as without a queue, unless queued lines are still
/// waiting: then it goes behind them, which keeps the lines in order and keeps its caller from waiting for the writer. A full queue
/// drops the line and counts it; the count is written after the next line that gets through. The thread starts with the first
/// deferred line, so a session that never defers one writes everything directly.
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
    private bool _writing;      // the writer holds a line it took from the queue
    private bool _closing;      // quit: the writer ends once the queue is empty
    private bool _closed;       // the writer has ended; every line is written directly
    private bool _abandoned;    // quit gave up on a stuck output: nothing more is written by a caller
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
            if (_abandoned) return;
            if (!_closed && (_writing || _queue.Count > 0))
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
            if (_abandoned) return;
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
                _writing = false;
                while (_queue.Count == 0 && !_closing)
                    Monitor.Wait(_sync);
                if (!_queue.TryDequeue(out entry) && _dropped == 0)
                {
                    _closed = true;
                    return;
                }
                _writing = true;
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
    /// the outputs. False when the limit ran out because an output is not taking writes: the lines still queued are given up, and so
    /// is every later line, so that no caller is held by that output while the viewer shuts down.</summary>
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
        if (thread.Join(limit))
            return true;
        lock (_sync)
        {
            if (_closed) return true;
            _abandoned = true;
            return false;
        }
    }

    private sealed class DeferredSink(QueuedLogSink owner) : ILogSink
    {
        public void Write(LogEntry entry) => owner.Post(entry);
    }
}
