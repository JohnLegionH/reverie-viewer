// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell.Notifications;

/// <summary>
/// When the question before a quit is asked. The official viewer asks it from LLAppViewer::userQuit (indra/newview/llappviewer.cpp:4193-4207)
/// unless it is disconnected, has no window or the progress screen is up (login, teleport); a person who ticked "Don't show me this again"
/// is not asked (the notification's ignore setting, answered with its default button, Quit: indra/llui/llnotifications.cpp:119-146).
/// </summary>
public static class QuitQuestion
{
    /// <summary>True when the question is to be asked: in world, no progress screen, no quit already under way, and the setting on.</summary>
    public static bool Due(bool inWorld, bool progressVisible, bool quitting, SettingsService settings) =>
        inWorld && !progressVisible && !quitting && settings.Get(Settings.ConfirmQuit);

    /// <summary>The tick box was ticked: later quits ask nothing (Preferences, General, turns the question back on).</summary>
    public static void SkipNextTime(SettingsService settings) => settings.Set(Settings.ConfirmQuit, false);
}
