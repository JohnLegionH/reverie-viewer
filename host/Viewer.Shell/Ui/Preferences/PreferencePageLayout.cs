// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

namespace Viewer.Shell;

/// <summary>One group of settings on one tab of a Preferences page: a flat header over its rows. <paramref name="Beside"/> names a tick box
/// that shares the row of another setting of the section (the setting's key, then the tick box's key) instead of having a row of its own.</summary>
public sealed record PrefSection(string Tab, string Id, IReadOnlyList<string> Keys, IReadOnlyDictionary<string, string>? Beside = null)
{
    /// <summary>The settings that are drawn in another setting's row, not in a row of their own.</summary>
    public IReadOnlyCollection<string> InRowOfAnother => Beside?.Values.ToArray() ?? [];

    /// <summary>The string key of the section's header text.</summary>
    public string TitleKey(PrefPage page) => "prefs.section." + page.ToString().ToLowerInvariant() + "." + Id;

}

/// <summary>
/// How each Preferences page groups its settings: tabs, and on each tab the settings under flat headers. The Sound page's sliders and
/// tables and the Interface page are drawn by their own code. Every setting the catalogue lists for a page is in exactly one section, in
/// catalogue order within it (tested).
/// </summary>
public static class PreferencePageLayout
{
    private static PrefSection S(string tab, string id, params string[] keys) => new(tab, id, keys);
    private static PrefSection Paired(string tab, string id, IReadOnlyDictionary<string, string> beside, params string[] keys) => new(tab, id, keys, beside);

    /// <summary>The sections of a page, tab by tab and top to bottom; empty for a page drawn by its own code.</summary>
    public static IReadOnlyList<PrefSection> For(PrefPage page) => page switch
    {
        PrefPage.General =>
        [
            S("general", "language", Settings.UiLanguageKey),
            S("general", "login", Settings.LoginStartLocationKey),
            S("general", "updates", Settings.CheckForUpdatesAtStart.Key),
            S("general", "confirm", Settings.ConfirmQuit.Key),
            S("nametags", "nametags", Settings.NameTagMode.Key, Settings.NameTagShowSelf.Key, Settings.NameTagGroupTitles.Key, Settings.NameTagDisplayNames.Key,
                Settings.NameTagUserNames.Key, Settings.NameTagFriends.Key),
        ],
        PrefPage.Graphics =>
        [
            S("general", "quality", Settings.GraphicsPresetKey, Settings.DrawDistance.Key, Settings.MaxTextureResolution.Key, Settings.CloudsEnabled.Key,
                Settings.NeighbourRegions.Key),
            S("general", "display", Settings.Vsync.Key, Settings.WindowModeKey),
            S("advanced", "advanced", Settings.FpsLimit.Key, Settings.EnvironmentPersistAcrossLogin.Key, Settings.SwitchToSharedEnvAfterTeleport.Key, Settings.GraphicsBackendKey),
        ],
        PrefPage.Sound =>
        [
            S("volume", "volume", Sound.AudioLevels.Master.Key, Sound.AudioLevels.MuteMaster.Key, Sound.AudioLevels.Sounds.Key, Sound.AudioLevels.MuteSounds.Key,
                Sound.AudioLevels.Ambient.Key, Sound.AudioLevels.MuteAmbient.Key, Sound.AudioLevels.Music.Key, Sound.AudioLevels.MuteMusic.Key,
                Sound.UiSoundSettings.Volume.Key, Sound.UiSoundSettings.MuteAll.Key),
            S("volume", "options", Sound.AudioLevels.Mono.Key, Sound.AudioLevels.CollisionSounds.Key, Sound.AudioLevels.GestureSounds.Key, Sound.UiSoundSettings.MuteWhenMinimized.Key),
            S("media", "media", Sound.AudioLevels.MediaAutoPlay.Key, Sound.AudioLevels.MediaLocalNetwork.Key),
            S("chat", "thresholds", Sound.UiSoundSettings.MoneyThreshold.Key, Sound.UiSoundSettings.HealthThreshold.Key),
        ],
        PrefPage.Chat =>
        [
            S(PreferenceTabs.Single, "text", Settings.ChatFontSize.Key, Settings.ChatOverlaySeconds.Key, Settings.ChatTimestamps.Key),
            S(PreferenceTabs.Single, "notices", Settings.FriendOnlineNotices.Key, Settings.FriendOnlineInChat.Key),
        ],
        // panel_preferences_move.xml order: the view first, then the keyboard, then the mouse; its mouse-look sensitivity and Invert share a row.
        // The official page has no mouse-look switch or crosshair; those two share a row too.
        PrefPage.MoveView =>
        [
            S("view", "camera", Settings.CameraOffsetScale.Key),
            S("view", "feel", Settings.CameraSmoothing.Key, Settings.DisableCameraConstraints.Key),
            S("movement", "movement", Settings.DoubleTapRun.Key, Settings.AutomaticFly.Key, Settings.ArrowKeysAlwaysMove.Key),
            Paired("mouselook", "mouselook", new Dictionary<string, string> { [Settings.MouseSensitivity.Key] = Settings.InvertMouse.Key, [Settings.EnableMouselook.Key] = Settings.ShowCrosshairs.Key },
                Settings.MouseSensitivity.Key, Settings.InvertMouse.Key, Settings.EnableMouselook.Key, Settings.ShowCrosshairs.Key, Settings.MouseSmooth.Key),
        ],
        PrefPage.Privacy =>
        [
            S(PreferenceTabs.Single, "login", Settings.LoginRememberName.Key),
            S(PreferenceTabs.Single, "status", Settings.ShareOnlineStatus.Key),
        ],
        PrefPage.Cache => [S(PreferenceTabs.Single, "cache", Settings.CacheFolderKey, Settings.CacheSizeMb.Key)],
        PrefPage.Building =>
        [
            S("shape", "size", NewPrimSettings.SizeX.Key, NewPrimSettings.SizeY.Key, NewPrimSettings.SizeZ.Key),
            S("shape", "material", NewPrimSettings.MaterialKey),
            S("shape", "state", NewPrimSettings.Physical.Key, NewPrimSettings.Temporary.Key, NewPrimSettings.Phantom.Key),
            S("surface", "look", NewPrimSettings.Red.Key, NewPrimSettings.Green.Key, NewPrimSettings.Blue.Key,
                NewPrimSettings.Transparency.Key, NewPrimSettings.Glow.Key, NewPrimSettings.FullBright.Key, NewPrimSettings.TextureKey),
            S("owner", "nextowner", NewPrimSettings.NextOwnerCopy.Key, NewPrimSettings.NextOwnerModify.Key, NewPrimSettings.NextOwnerTransfer.Key),
        ],
        _ => [],
    };
}
