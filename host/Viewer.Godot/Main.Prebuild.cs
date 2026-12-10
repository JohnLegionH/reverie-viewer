// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Diagnostics;
using Viewer.Shell;
using CoreLog = Viewer.Core.Diagnostics.CoreLog;

namespace Viewer.Godot;

/// <summary>The in-world windows made while a login is in progress, as the official viewer makes its own behind the progress screen
/// (llstartup.cpp, initWorldUI), so the first in-world frames have none of that work to do.</summary>
public partial class Main
{
    private LoginPrebuild? _prebuild;

    /// <summary>The windows in the order a session attaches them, so the menus read the same. Each step makes its window once; the
    /// attach that follows finds it made, and makes whatever is left if the world arrived first.</summary>
    private LoginPrebuild NewPrebuild() => new(
        ("ChatFeature", EnsureChatPanels),
        ("PeopleFeature", EnsurePeoplePanel),
        ("TravelFeature", EnsureTravelPanels),
        ("PersonalLightingFeature", InstallEnvironmentMenu),
        ("SnapshotFeature", InstallSnapshot),
        ("CameraControlsFeature", InstallCameraControls),
        ("HoverHeightFeature", EnsureHoverWindow),
        ("InventoryFeature", EnsureInventoryPanel),
        ("ItemPropertiesFeature", EnsureItemProperties),
        ("OutfitFeature", EnsureOutfitPanel),
        ("AppearanceFeature", EnsureAppearancePanel),
        ("GesturesFeature", InstallGestureList),
        ("InteractFeature", EnsureInteractUi),
        ("EditPanel", EnsureEditPanel),
        ("BuildFeature", EnsureBuildWindows),
        ("ModelFeature", EnsureModelWindows),
        ("NotificationFeature", EnsureNotePanels));

    /// <summary>One window a frame while a login is in progress.</summary>
    private void PrebuildFrame()
    {
        if (_shell is null || Model is not { } model)
            return;
        _prebuild ??= NewPrebuild();
        if (model.Busy && !_prebuild.Done)
            _shell.HoldMenus();   // the login screen's menu bar stays as it was; the new entries come with the world
        long from = Stopwatch.GetTimestamp();
        if (_prebuild.Frame(model.Busy) is { } window)
            Log.Info("ui.prebuild", CoreLog.F("window", window), CoreLog.F("ms", Math.Round(Stopwatch.GetElapsedTime(from).TotalMilliseconds, 1)));
    }
}
