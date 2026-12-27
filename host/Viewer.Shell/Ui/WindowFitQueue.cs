// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>The windows waiting to be measured for their content, a few frames after they first show.</summary>
public sealed class WindowFitQueue
{
    public const int FramesBeforeFit = 3;

    private readonly Dictionary<string, ulong> _due = new();

    public void Schedule(string id, ulong now) => _due[id] = now + FramesBeforeFit;

    public void ScheduleUnlessWaiting(string id, ulong now) => _due.TryAdd(id, now + FramesBeforeFit);

    public void Cancel(string id) => _due.Remove(id);

    /// <summary>The windows to measure this frame.</summary>
    public IReadOnlyList<string> Take(ulong now, Func<string, bool> held, Func<string, bool> minimized)
    {
        if (_due.Count == 0)
            return [];
        var ready = new List<string>();
        foreach (var (id, due) in _due.ToArray())
        {
            if (minimized(id))
            {
                // nothing to measure as a title bar: it waits, and has its frames to lay out once it shows again
                _due[id] = now + FramesBeforeFit;
                continue;
            }
            if (now < due || held(id))
                continue;
            _due.Remove(id);
            ready.Add(id);
        }
        return ready;
    }
}
