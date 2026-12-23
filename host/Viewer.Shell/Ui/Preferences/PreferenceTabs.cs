// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>The categories of the Preferences window in the order shown (the reference viewer's) and the tabs of each.</summary>
public static class PreferenceTabs
{
    /// <summary>The one tab of a category that needs no tabs; its tab is labelled with the category's name.</summary>
    public const string Single = "all";

    public static IReadOnlyList<string> Categories { get; } = ["general", "chat", "interface", "graphics", "sound", "cache", "moveview", "privacy", "building"];

    /// <summary>The tabs of a category, left to right.</summary>
    public static IReadOnlyList<string> Of(string category) => category switch
    {
        "general" => ["general", "nametags"],
        "interface" => ["theme", "colors", "size"],
        "graphics" => ["general", "advanced"],
        "sound" => ["volume", "media", "viewer", "chat", "world"],
        "moveview" => ["view", "movement", "mouselook"],
        "building" => ["shape", "surface", "owner"],
        _ => [Single],
    };

    /// <summary>The string key of a tab's title (a category with one tab uses the category's name).</summary>
    public static string TitleKey(string category, string tab) => tab == Single ? "prefs.category." + category : "prefs.tab." + category + "." + tab;

    /// <summary>The category and tab a setting is on, or null.</summary>
    public static (string Category, string Tab)? Find(string key)
    {
        foreach (var page in Enum.GetValues<PrefPage>())
            if (PreferencePageLayout.For(page).FirstOrDefault(s => s.Keys.Contains(key)) is { } section)
                return (page.ToString().ToLowerInvariant(), section.Tab);
        return null;
    }

    /// <summary>The interface sounds listed on one of the Sound category's tabs, by name; empty for a tab with no list.</summary>
    public static IReadOnlyList<string> SoundSlots(string tab) => tab switch
    {
        "viewer" => ["alert", "bad_keystroke", "click", "click_release", "invalid_op", "snapshot", "typing", "window_close", "window_open"],
        "chat" => ["chat_mention", "chat_ping", "new_incoming_im_session", "start_im", "money_change_down", "money_change_up", "health_reduction_f", "health_reduction_m"],
        "world" => ["object_create", "object_delete", "object_rez_in", "object_rez_out", "restart", "teleport_out"],
        _ => [],
    };
}
