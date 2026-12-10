// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Threading.Tasks;

namespace Viewer.Core.World;

/// <summary>
/// One piece of work at a time, built away from the thread that asks for it and taken by that thread when it is ready.
/// The asking thread never waits. A cancelled build is dropped. Not itself thread safe: one thread starts, takes and cancels.
/// </summary>
public sealed class SkyStepBuild<T>
{
    private readonly Action<Action> _run;
    private Task<T>? _task;

    /// <param name="run">Runs the work (the thread pool when null).</param>
    public SkyStepBuild(Action<Action>? run = null) => _run = run ?? (work => Task.Run(work));

    /// <summary>A build was started and has been neither taken nor cancelled.</summary>
    public bool Pending => _task is not null;

    public void Start(Func<T> build)
    {
        var done = new TaskCompletionSource<T>();
        _run(() =>
        {
            try { done.SetResult(build()); }
            catch (Exception e) { done.SetException(e); }
        });
        _task = done.Task;
    }

    /// <summary>True once, with the result, when the pending build has finished; a failed build throws here.</summary>
    public bool TryTake(out T result)
    {
        result = default!;
        if (_task is not { IsCompleted: true } done) return false;
        _task = null;
        result = done.GetAwaiter().GetResult();
        return true;
    }

    public void Cancel() => _task = null;
}
