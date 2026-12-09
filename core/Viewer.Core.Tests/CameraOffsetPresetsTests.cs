// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The three official camera settings, kept with the camera presets as the official preset files keep them (CameraOffsetRearView,
/// FocusOffsetRearView, CameraOffsetScale; llpresetsmanager.cpp getControlNames).</summary>
public class CameraOffsetPresetsTests
{
    private sealed class MemoryStore : ISettingsStore
    {
        public string? Text;
        public string? Read() => Text;
        public bool Write(string text) { Text = text; return true; }
    }

    [Fact]
    public void The_defaults_are_the_official_ones_and_nothing_is_stored()
    {
        var s = new SettingsService(new MemoryStore());
        Assert.False(CameraViewSettings.AnyStored(s));
        var view = CameraViewSettings.Read(s);
        Assert.Equal((CameraPresets.Rear.Offset, CameraPresets.Rear.Focus, 1f), (view.Offset, view.Focus, view.Scale));
    }

    [Fact]
    public void The_three_official_views_have_a_scale_of_one()
    {
        foreach (var view in CameraPresets.BuiltIn)
            Assert.Equal(1f, view.Scale);
    }

    [Fact]
    public void Written_values_are_read_back_and_survive_a_new_session()
    {
        var store = new MemoryStore();
        var s = new SettingsService(store);
        CameraViewSettings.Write(s, new CameraPreset("", new Vector3(-3f, 0f, 1.35f), new Vector3(1f, 0f, 1.3f), 1.5f));
        Assert.True(CameraViewSettings.AnyStored(s));
        var again = CameraViewSettings.Read(new SettingsService(store));
        Assert.Equal((new Vector3(-3f, 0f, 1.35f), new Vector3(1f, 0f, 1.3f), 1.5f), (again.Offset, again.Focus, again.Scale));
    }

    [Fact]
    public void The_scale_is_kept_within_the_official_camera_position_window_range_minus_3_to_5_and_a_number_that_is_not_one_is_refused()
    {
        // floater_preferences_view_advanced.xml: offset_scale_sld and offset_scale_ctrl, min_val -3, max_val 5
        Assert.Equal((-3.0, 5.0), (Settings.CameraScaleFloaterMin, Settings.CameraScaleFloaterMax));
        var s = new SettingsService(new MemoryStore());
        Assert.True(s.Store(Settings.CameraOffsetScale, 9.0));
        Assert.Equal(5.0, s.Get(Settings.CameraOffsetScale));
        Assert.True(s.Store(Settings.CameraOffsetScale, -9.0));
        Assert.Equal(-3.0, s.Get(Settings.CameraOffsetScale));
        Assert.True(s.Store(Settings.CameraOffsetScale, -2.0));
        Assert.Equal(-2.0, s.Get(Settings.CameraOffsetScale));
        Assert.True(s.Store(Settings.CameraOffsetScale, 4.5));
        Assert.Equal(4.5, s.Get(Settings.CameraOffsetScale));
        Assert.False(s.Store(Settings.CameraOffsetScale, double.NaN));
    }

    [Fact]
    public void A_preference_row_with_its_own_range_clamps_a_preview_too_and_the_other_real_rows_keep_their_ranges()
    {
        var s = new SettingsService(new MemoryStore());
        var scale = PreferenceCatalog.All.Single(d => d.Key == Settings.CameraOffsetScale.Key);
        Assert.True(scale.Write(s, null, 9.0, preview: true));
        Assert.Equal(3.0, scale.Read(s, null));
        foreach (var (key, max) in new[] { ("mouse_sensitivity", 15.0), ("camera_smoothing", 4.0) })
        {
            var def = PreferenceCatalog.All.Single(d => d.Key == key);
            Assert.Equal(max, def.Max);
            Assert.True(def.Write(s, null, max + 100, preview: false));
            Assert.Equal(max, def.Read(s, null));
        }
    }

    [Fact]
    public void A_saved_view_with_a_negative_scale_keeps_it_through_the_settings()
    {
        var s = new SettingsService(new MemoryStore());
        var view = new CameraPreset("behind", new Vector3(-3f, 0f, 0.75f), new Vector3(1f, 0f, 1f), -2f);
        CameraViewSettings.Write(s, view);
        Assert.Equal(-2f, CameraViewSettings.Read(s).Scale);
        var list = CameraPresets.FromText(null);
        Assert.True(list.Save("behind", view.Offset, view.Focus, -2f));
        Assert.Equal(-2f, CameraPresets.FromText(list.ToText()).Find("behind")!.Scale);
    }

    [Fact]
    public void The_preferences_distance_slider_keeps_to_0_5_to_3_through_the_catalogue()
    {
        // panel_preferences_move.xml: camera_offset_scale, min_val 0.5, max_val 3
        Assert.Equal((0.5, 3.0), (Settings.CameraScaleSliderMin, Settings.CameraScaleSliderMax));
        var def = PreferenceCatalog.All.Single(d => d.Key == Settings.CameraOffsetScale.Key);
        Assert.Equal((0.5, 3.0), (def.Min, def.Max));
        var s = new SettingsService(new MemoryStore());
        Assert.True(def.Write(s, null, 9.0, preview: false));
        Assert.Equal(3.0, def.Read(s, null));
        Assert.True(def.Write(s, null, -2.0, preview: false));
        Assert.Equal(0.5, def.Read(s, null));
        // a value typed in the camera position window, outside the slider's range, is kept as typed
        Assert.True(s.Store(Settings.CameraOffsetScale, -2.0));
        Assert.Equal(-2.0, s.Get(Settings.CameraOffsetScale));
    }

    [Fact]
    public void A_saved_view_keeps_its_scale_through_writing_and_reading()
    {
        var list = new CameraPresets();
        Assert.True(list.Save("wide", new Vector3(-3f, 0f, 1.35f), new Vector3(1f, 0f, 1.3f), 2f));
        Assert.Equal(2f, list.Find("wide")!.Scale);
        Assert.Equal(2f, CameraPresets.FromText(list.ToText()).Find("wide")!.Scale);
    }

    [Fact]
    public void A_view_saved_before_the_scale_existed_reads_with_a_scale_of_one()
    {
        var read = CameraPresets.FromText("[{\"name\":\"old\",\"offset\":[-2,0,1],\"focus\":[1,0,1]}]");
        Assert.Equal(1f, read.Find("old")!.Scale);
    }

    [Fact]
    public void A_view_with_a_scale_that_is_not_a_number_is_not_saved()
    {
        var list = new CameraPresets();
        Assert.False(list.Save("bad", new Vector3(-3f, 0f, 1f), default, float.NaN));
        Assert.False(list.Save("bad", new Vector3(-3f, 0f, 1f), default, float.PositiveInfinity));
    }

    [Fact]
    public void Only_the_three_settings_count_as_camera_view_keys()
    {
        Assert.True(CameraViewSettings.IsKey(Settings.CameraOffsetScale.Key));
        Assert.True(CameraViewSettings.IsKey(Settings.FocusOffsetZ.Key));
        Assert.False(CameraViewSettings.IsKey(Settings.CameraSmoothing.Key));
    }

    [Fact]
    public void A_session_with_nothing_kept_starts_with_the_picked_view_as_before()
    {
        var s = new SettingsService(new MemoryStore());
        var start = CameraViewSettings.StartView(s, CameraPresets.Front);
        Assert.Equal((CameraPresets.Front.Offset, CameraPresets.Front.Focus, 1f), (start.Offset, start.Focus, start.Scale));
    }

    [Fact]
    public void A_scale_set_alone_keeps_the_picked_views_offsets()
    {
        // the view was picked before the settings existed (its name only is kept), then only the distance was moved
        var s = new SettingsService(new MemoryStore());
        s.Store(Settings.CameraOffsetScale, 2.0);
        var start = CameraViewSettings.StartView(s, CameraPresets.Front);
        Assert.Equal((CameraPresets.Front.Offset, CameraPresets.Front.Focus, 2f), (start.Offset, start.Focus, start.Scale));
    }

    [Fact]
    public void Kept_offsets_win_over_the_picked_view()
    {
        var s = new SettingsService(new MemoryStore());
        CameraViewSettings.Write(s, new CameraPreset("", new Vector3(-3f, 0f, 1.35f), new Vector3(1f, 0f, 1.3f), 1.5f));
        var start = CameraViewSettings.StartView(s, CameraPresets.Front);
        Assert.Equal((new Vector3(-3f, 0f, 1.35f), new Vector3(1f, 0f, 1.3f), 1.5f), (start.Offset, start.Focus, start.Scale));
    }
}
