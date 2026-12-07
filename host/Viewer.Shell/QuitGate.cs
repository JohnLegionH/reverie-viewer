// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;

namespace Viewer.Shell;

/// <summary>The time a quit may be held by background work still calling into the engine. Every <see cref="QuitGate"/> closed
/// during one quit is given the same instance, and each takes what it waited out of it, so their waits together never pass the
/// limit. Used from the thread that closes the gates (the main thread).</summary>
public sealed class QuitWait(TimeSpan limit)
{
    /// <summary>An engine call from another thread takes milliseconds; the limit only keeps a stuck one from holding the quit.</summary>
    public static TimeSpan Limit { get; } = TimeSpan.FromSeconds(2);

    public TimeSpan Left { get; private set; } = limit;

    internal void Take(TimeSpan waited) => Left = waited < Left ? Left - waited : TimeSpan.Zero;
}

/// <summary>
/// Another thread may call into the engine only while its gate is open. The engine's shutdown follows the viewer's cleanup at once:
/// in Godot 4.7.2 Main::cleanup (main/main.cpp) runs ScriptServer::finish_languages, whose CSharpLanguage::finalize
/// (modules/mono/csharp_script.cpp) releases and clears every instance binding without the lock a new object's binding is made
/// under. A call from another thread at that moment can end the process with an access violation. So the cleanup closes the gate:
/// once <see cref="Close"/> returns no call is running or will start, unless the wait ran out.
/// </summary>
public sealed class QuitGate
{
    // calls running now, and whether the door is closed on new ones (both under _lock)
    private readonly object _lock = new();
    private int _running;
    private bool _closed;

    /// <summary>False once closed: the caller must not call into the engine. After true, <see cref="Leave"/> must follow.</summary>
    public bool TryEnter()
    {
        lock (_lock)
        {
            if (_closed) return false;
            _running++;
            return true;
        }
    }

    public void Leave()
    {
        lock (_lock)
            if (--_running == 0) Monitor.PulseAll(_lock);
    }

    /// <summary>The action, made to run only while the gate is open. A call queued for the main thread while the gate was open can
    /// still be waiting when the viewer quits; the engine then runs it with the tree already freed, so it is skipped.</summary>
    public Action Guard(Action action) => () =>
    {
        lock (_lock)
            if (_closed) return;
        action();
    };

    /// <summary>Runs <paramref name="call"/> inside the gate; false, without running it, once the gate is closed.</summary>
    public bool Run(Action call)
    {
        if (!TryEnter()) return false;
        try { call(); }
        finally { Leave(); }
        return true;
    }

    /// <summary>Closes the gate and waits for the calls already running, at most what <paramref name="wait"/> has left.</summary>
    /// <returns>The calls still running when the wait ran out; 0 when all finished.</returns>
    public int Close(QuitWait wait)
    {
        lock (_lock)
        {
            _closed = true;
            var clock = Stopwatch.StartNew();
            while (_running > 0)
            {
                var left = wait.Left - clock.Elapsed;
                if (left <= TimeSpan.Zero) break;
                Monitor.Wait(_lock, left);
            }
            wait.Take(clock.Elapsed);
            return _running;
        }
    }
}
