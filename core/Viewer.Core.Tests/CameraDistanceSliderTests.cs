// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Preferences &gt; Move &amp; View &gt; Camera distance is the official control: a slider labelled Distance, 0.5 to 3 in steps of 0.025,
/// with no number beside it (panel_preferences_move.xml, camera_offset_scale, show_text false). The stored value is unchanged.
/// </summary>
public class CameraDistanceSliderTests
{
    private sealed class MemoryStore : ISettingsStore
    {
        public string? Text;
        public string? Read() => Text;
        public bool Write(string text) { Text = text; return true; }
    }

    private static PrefDef Row() => PreferenceCatalog.All.Single(d => d.Key == Settings.CameraOffsetScale.Key);

    [Fact]
    public void The_row_is_a_slider_with_the_official_range_and_step()
    {
        var def = Row();
        Assert.Equal((0.5, 3.0, 0.025), (def.Min, def.Max, def.SliderStep));
    }

    [Fact]
    public void A_value_one_step_on_is_stored_whole_under_the_same_key_as_the_same_number()
    {
        var s = new SettingsService(new MemoryStore());
        Assert.True(Row().Write(s, null, 1.025, preview: false));
        Assert.Equal(1.025, s.Get(Settings.CameraOffsetScale), 6);
        Assert.Equal("camera_offset_scale", Row().Key);
    }

    [Fact]
    public void The_preferences_page_draws_a_slider_row_that_the_wheel_does_not_change_and_keeps_three_decimals()
    {
        string source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "PreferencePages.cs"));
        Assert.Contains("case PrefKind.Real when def.SliderStep > 0:", source);
        Assert.Contains("Step = def.SliderStep", source);
        Assert.Contains("Scrollable = false", source);
        Assert.Contains("Math.Round(v, 3)", source);
    }
}
