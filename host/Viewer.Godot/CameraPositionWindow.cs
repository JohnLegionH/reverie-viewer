// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using Godot;
using Viewer.Shell;

namespace Viewer.Godot;

/// <summary>
/// The camera offset, the focus offset and the camera offset scale as numbers: the official viewer's CAMERA POSITION window
/// (floater_preferences_view_advanced.xml; llfloaterpreferenceviewadvanced.cpp writes CameraOffsetRearView, FocusOffsetRearView and
/// CameraOffsetScale when a number is committed). X is forward from the avatar. It does no work from frame to frame: the numbers follow
/// the settings when they change.
/// </summary>
public sealed partial class CameraPositionWindow : VBoxContainer
{
    public const string FloaterId = "camera_position";

    private readonly SettingsService _settings;
    private readonly CameraControlsWindow _controls;
    private readonly SpinBox[] _offset = new SpinBox[3], _focus = new SpinBox[3];
    private readonly SpinBox _scale;
    private bool _filling;

    public SpinBox[] Offset => _offset;
    public SpinBox[] Focus => _focus;
    public SpinBox ScaleBox => _scale;

    public CameraPositionWindow(StringTable strings, SettingsService settings, CameraControlsWindow controls)
    {
        _settings = settings;
        _controls = controls;
        Name = "camera_position";
        AccessibilityName = strings.Get("camera.position.title");
        AddRow(strings.Get("camera.position.offset"), "offset", _offset, 0.01);
        AddRow(strings.Get("camera.position.focus"), "focus", _focus, 0.01);
        var scaleRow = new HBoxContainer { Name = "scale_row" };
        scaleRow.AddChild(new Label { Text = strings.Get("camera.position.scale") });
        // the official window's scale spinner runs from -3 to 5 (floater_preferences_view_advanced.xml, offset_scale_ctrl), in steps of 0.1
        _scale = new SpinBox { Name = "camera_offset_scale", MinValue = Settings.CameraScaleFloaterMin, MaxValue = Settings.CameraScaleFloaterMax, Step = 0.1, AccessibilityName = strings.Get("camera.position.scale"), SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _scale.ValueChanged += _ => Commit();
        scaleRow.AddChild(_scale);
        AddChild(scaleRow);
        Fill();
        settings.Changed += key => { if (CameraViewSettings.IsKey(key)) Fill(); };
    }

    private void AddRow(string label, string name, SpinBox[] boxes, double step)
    {
        AddChild(new Label { Text = label });
        var row = new HBoxContainer { Name = name + "_row" };
        string[] axes = ["X", "Y", "Z"];
        for (int i = 0; i < 3; i++)
        {
            row.AddChild(new Label { Text = axes[i] });
            // the official spinners run from -1e7 to 1e7
            var box = new SpinBox { Name = $"{name}_{axes[i].ToLowerInvariant()}", MinValue = -1e7, MaxValue = 1e7, Step = step, SizeFlagsHorizontal = SizeFlags.ExpandFill, AccessibilityName = label + " " + axes[i] };
            box.ValueChanged += _ => Commit();
            boxes[i] = box;
            row.AddChild(box);
        }
        AddChild(row);
    }

    /// <summary>Shows the three settings.</summary>
    private void Fill()
    {
        var v = CameraViewSettings.Read(_settings);
        _filling = true;
        try
        {
            (float x, float y, float z)[] o = [(v.Offset.X, v.Offset.Y, v.Offset.Z), (v.Focus.X, v.Focus.Y, v.Focus.Z)];
            float[] a = [o[0].x, o[0].y, o[0].z], b = [o[1].x, o[1].y, o[1].z];
            for (int i = 0; i < 3; i++)
            {
                _offset[i].SetValueNoSignal(Math.Round(a[i], 4));
                _focus[i].SetValueNoSignal(Math.Round(b[i], 4));
            }
            _scale.SetValueNoSignal(Math.Round(v.Scale, 4));
        }
        finally { _filling = false; }
    }

    /// <summary>A number was committed: all three settings are written from the boxes, and no preset is the picked one any more.</summary>
    private void Commit()
    {
        if (_filling)
            return;
        var view = new CameraPreset("",
            new System.Numerics.Vector3((float)_offset[0].Value, (float)_offset[1].Value, (float)_offset[2].Value),
            new System.Numerics.Vector3((float)_focus[0].Value, (float)_focus[1].Value, (float)_focus[2].Value),
            (float)_scale.Value);
        _controls.SetByHand(view);
    }
}
