// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>What the shell does when the world is left (a logout or a drop), before the login screen comes back.</summary>
public sealed class WorldExit
{
    private MenuHold? _loginMenus;

    /// <summary>The hold for a login in progress. The first one taken remembers the menus as the login screen showed them; later ones are
    /// that same hold, since by then the bar has every menu the windows added.</summary>
    public MenuHold LoginMenus(IReadOnlyList<TopMenuView> now) => _loginMenus ??= MenuHold.Of(now);

    /// <summary>Leaves the world: every open window closes, past a window's close guard (the session it would save to has ended) and
    /// without a close sound, as the official viewer hides them. Returns the menus to hold for the login screen, or null when no login
    /// was seen.</summary>
    public MenuHold? Leave(FloaterManager floaters)
    {
        floaters.CloseAll();
        return _loginMenus;
    }
}
