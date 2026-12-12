// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>Draws the menu bar again for a change of its entries, but never while a menu is open: a redraw replaces the bar and frees
/// its dropdowns, so an open menu would vanish under the person using it. A redraw asked for meanwhile waits and runs once, when the open
/// menu has closed. Main thread only.</summary>
public sealed class MenuRefreshGate
{
    private readonly Func<bool> _menuOpen;
    private readonly Action _refresh;

    public MenuRefreshGate(Func<bool> menuOpen, Action refresh)
    {
        _menuOpen = menuOpen;
        _refresh = refresh;
    }

    /// <summary>True while a redraw waits for the open menu to close.</summary>
    public bool Pending { get; private set; }

    /// <summary>The entries changed: redraw now, or when the open menu closes.</summary>
    public void Request()
    {
        Pending = true;
        MenuClosed();
    }

    /// <summary>A menu closed (or a request came): runs the redraw that waits, once, unless a menu is open again.</summary>
    public void MenuClosed()
    {
        if (!Pending || _menuOpen())
            return;
        Pending = false;
        _refresh();
    }

    /// <summary>Redraws now whatever is open (the world is left and the menus are put away), covering any redraw that waits.</summary>
    public void Force()
    {
        Pending = false;
        _refresh();
    }
}
