// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>The in-world windows built ahead of the world, one a frame, while a login is in progress. Without this they are all built on the
/// first in-world frame, which then takes about a second.</summary>
public sealed class LoginPrebuild
{
    private readonly (string Name, Action Build)[] _steps;

    public LoginPrebuild(params (string Name, Action Build)[] steps) => _steps = steps;

    private int _next;

    public bool Done => _next >= _steps.Length;

    /// <summary>Called once a frame. Builds the next window while <paramref name="loginInProgress"/>; returns its name, or null.</summary>
    public string? Frame(bool loginInProgress)
    {
        if (!loginInProgress || Done)
            return null;
        var (name, build) = _steps[_next++];
        build();
        return name;
    }

    /// <summary>Whether the login screen's menus are held as they are this frame.</summary>
    public bool HoldsMenus(bool loginInProgress, bool inWorld) => loginInProgress && !inWorld && !Done;
}
