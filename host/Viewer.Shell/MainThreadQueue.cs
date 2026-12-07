// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;

namespace Viewer.Shell;

/// <summary>Work handed from any thread to the main thread's frame: <see cref="Post"/> only queues, and <see cref="Drain"/>, called
/// from the main thread, runs what was queued. For callbacks that fire on whatever thread submitted an action and must not touch
/// main-thread state there.</summary>
public sealed class MainThreadQueue
{
    private readonly ConcurrentQueue<Action> _queue = new();

    public void Post(Action action) => _queue.Enqueue(action);

    /// <summary>Runs everything queued so far, in order, on the calling thread.</summary>
    /// <returns>How many actions ran.</returns>
    public int Drain()
    {
        int ran = 0;
        while (_queue.TryDequeue(out var action)) { action(); ran++; }
        return ran;
    }
}
