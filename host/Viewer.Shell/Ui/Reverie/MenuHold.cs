// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>The menus as they were at one moment. While windows are made ahead of the world, the entries they add stay out of the menu bar
/// and out of reach of their shortcuts, so the login screen reads as it did; the entries that were there stay live.</summary>
public sealed class MenuHold
{
    private readonly HashSet<string> _menus = new();
    private readonly HashSet<(string Menu, string Entry)> _entries = new();

    private MenuHold() { }

    public static MenuHold Of(IReadOnlyList<TopMenuView> now)
    {
        var hold = new MenuHold();
        foreach (var menu in now)
        {
            hold._menus.Add(menu.Id);
            hold.Keep(menu.Id, menu.Entries);
        }
        return hold;
    }

    private void Keep(string menu, IReadOnlyList<TopMenuEntryView> entries)
    {
        foreach (var entry in entries)
        {
            _entries.Add((menu, entry.Id));
            if (entry.Children is { } children)
                Keep(menu, children);
        }
    }

    /// <summary>The menus without what was added since the hold; what is left reads as it does now.</summary>
    public IReadOnlyList<TopMenuView> Apply(IReadOnlyList<TopMenuView> views) =>
        views.Where(m => _menus.Contains(m.Id)).Select(m => m with { Entries = Filter(m.Id, m.Entries) }).ToArray();

    private IReadOnlyList<TopMenuEntryView> Filter(string menu, IReadOnlyList<TopMenuEntryView> entries) =>
        entries.Where(e => _entries.Contains((menu, e.Id))).Select(e => e.Children is { } c ? e with { Children = Filter(menu, c) } : e).ToArray();
}
