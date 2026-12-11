// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>
/// A logout the person asked for, held while a window still has unsaved changes. Behaviour as the official viewer's quit
/// (llappviewer.cpp requestQuit, idleShutdown, abortQuit): every such window is brought up with its own "Save Changes?"
/// question, the logout goes once they have all closed (saved, or not), and keeping any one of them calls it off. The
/// other windows stay open until the world is left. Main thread only.
/// </summary>
public sealed class UnsavedLogout
{
    private readonly FloaterManager _floaters;
    private readonly HashSet<string> _asked = new();
    private Action? _logOut;

    public UnsavedLogout(FloaterManager floaters)
    {
        _floaters = floaters;
        floaters.Closed += OnClosed;
        floaters.CloseCalledOff += _ => Forget();
    }

    /// <summary>True while a logout waits for the answers.</summary>
    public bool Pending => _logOut is not null;

    /// <summary>The person asked to log out: it goes at once when nothing is unsaved, else after the questions.</summary>
    public void Request(Action logOut)
    {
        Forget();
        var unsaved = _floaters.Unsaved();
        if (unsaved.Count == 0)
        {
            logOut();
            return;
        }
        _logOut = logOut;
        _asked.UnionWith(unsaved);
        foreach (var id in unsaved)
        {
            _floaters.Open(id);    // a minimized window comes back whole, in front
            _floaters.Close(id);   // the window's close guard shows the question and keeps it open
        }
    }

    private void Forget()
    {
        _logOut = null;
        _asked.Clear();
    }

    private void OnClosed(string id)
    {
        if (_floaters.ClosingAll)
        {
            Forget();   // the world was left by other means (the grid ended the session)
            return;
        }
        if (_logOut is not { } logOut || !_asked.Remove(id) || _asked.Count > 0)
            return;
        Request(logOut);   // text typed in another window while the questions showed is asked about too
    }
}
