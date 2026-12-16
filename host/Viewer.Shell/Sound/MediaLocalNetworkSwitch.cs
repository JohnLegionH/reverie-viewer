// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media.Helper;

namespace Viewer.Shell.Sound;

/// <summary>Hands the person's "Allow media from my own network" setting to the media helper's client (which tells the helper when it starts and at every change) and to the parcel music's player.</summary>
public static class MediaLocalNetworkSwitch
{
    public static void Apply(MediaHelperClient helper, SettingsService settings) =>
        helper.AllowLocal = settings.Get(AudioLevels.MediaLocalNetwork);

    public static void Apply(Viewer.Core.Music.ParcelMusicController music, SettingsService settings) =>
        music.AllowLocal = settings.Get(AudioLevels.MediaLocalNetwork);

    public static void Apply(Viewer.Core.Media.Video.VideoPlayback video, SettingsService settings) =>
        video.AllowLocal = settings.Get(AudioLevels.MediaLocalNetwork);

    public static void Apply(Viewer.Core.Music.RadioPlayer player, SettingsService settings) =>
        player.AllowLocal = settings.Get(AudioLevels.MediaLocalNetwork);
}
