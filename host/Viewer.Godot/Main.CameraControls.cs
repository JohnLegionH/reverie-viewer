// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>The Camera controls window and the picked camera view. Nothing here runs from frame to frame.</summary>
public partial class Main
{
    private CameraControlsWindow? _cameraControls;

    private void InstallCameraControls()
    {
        if (_shell is null)
            return;
        _cameraControls ??= CameraControlsFeature.Install(_shell, UserSettings(null),
            view =>
            {
                _mouseLook.Leave();   // a picked view is a third-person one: the mouse is let go and the own avatar drawn again
                _follow.ApplyView(view.Offset, view.Focus, view.Scale);
            },
            () => _follow.CurrentView());
        _cameraControls.InMouseLook = () => _mouseLook.Active;
        var start = _cameraControls.StartView;
        _follow.ApplyView(start.Offset, start.Focus, start.Scale);   // the view kept last is the view of a new session
    }

    /// <summary>The camera offset scale changed outside the camera windows (Preferences > Move & View, Distance): the camera eases to the new
    /// distance, as after a wheel click (llagentcamera.cpp 1827-1828 reads the setting every frame). The camera windows apply their views
    /// themselves, so the offsets are not read here.</summary>
    private void CameraScaleSettingChanged() => _follow.OffsetScale = (float)UserSettings(null).Get(Settings.CameraOffsetScale);
}
