// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Helper;

namespace Viewer.Shell.Sound;

/// <summary>Hands the person's "Allow media from my own network" setting to the media helper's client, which tells the helper when it starts and at every change.</summary>
public static class MediaLocalNetworkSwitch
{
    public static void Apply(MediaHelperClient helper, SettingsService settings) =>
        helper.AllowLocal = settings.Get(AudioLevels.MediaLocalNetwork);
}
