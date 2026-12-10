// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>A file read and parsed ahead of the frame that needs it: <see cref="Prepare"/> starts the work on a thread of its own, and
/// <see cref="Get"/> hands over the result, waiting for it or doing the work itself when it was not prepared. The official viewer reads
/// such files while it starts the world, behind the progress screen (llstartup.cpp, LLAvatarAppearance::initClass).</summary>
public sealed class PreparedFile<T>(Func<string, T> read) where T : class
{
    private string? _path;
    private Task<T>? _task;

    /// <summary>Starts reading <paramref name="path"/> unless it is already being read or has been.</summary>
    public void Prepare(string path)
    {
        if (_path == path && _task is not null) return;
        _path = path;
        _task = Task.Factory.StartNew(() => read(path), CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);   // a thread of its own: waiting never runs it here
    }

    /// <summary>The file's content. A failed read throws here as itself and is forgotten, so the next ask reads again.</summary>
    public T Get(string path)
    {
        Prepare(path);
        var task = _task!;
        try { return task.GetAwaiter().GetResult(); }
        catch
        {
            _task = null;
            throw;
        }
    }
}
