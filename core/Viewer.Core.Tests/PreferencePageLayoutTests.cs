// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// How the ordinary Preferences pages group and word their settings: every setting in one section, a header and (for a closed "More") a
/// one-line summary for each section, and a label short enough for the fixed label column (UI-STANDARD U1, U5, U6, U8).
/// Plain .NET; every member builds its own objects, so the class runs in parallel.
/// </summary>
public class PreferencePageLayoutTests
{
    /// <summary>The longest setting label the label column holds on one line, in characters.</summary>
    private const int LongestLabel = 32;

    private static readonly PrefPage[] LaidOutPages =
        Enum.GetValues<PrefPage>().Where(p => p != PrefPage.Sound).ToArray();

    [Fact]
    public void Every_setting_of_a_page_is_in_exactly_one_section_in_catalogue_order()
    {
        foreach (var page in LaidOutPages)
        {
            var inSections = PreferencePageLayout.For(page).SelectMany(s => s.Keys).ToList();
            Assert.Equal(PreferenceCatalog.OfPage(page).Select(d => d.Key).Order(), inSections.Order());
            Assert.Equal(inSections.Count, inSections.Distinct().Count());
            foreach (var section in PreferencePageLayout.For(page))
            {
                var keys = PreferenceCatalog.OfPage(page).Select(d => d.Key).ToList();
                Assert.Equal(section.Keys.OrderBy(keys.IndexOf), section.Keys);   // catalogue order inside a section
            }
        }
    }

    [Fact]
    public void Every_section_has_its_header_and_a_closed_more_has_a_one_line_summary()
    {
        var strings = StringTable.English();
        foreach (var page in LaidOutPages)
            foreach (var section in PreferencePageLayout.For(page))
            {
                Assert.True(strings.Has(section.TitleKey(page)), section.TitleKey(page));
                if (section.Collapsed)
                {
                    Assert.Equal("more", section.Id);
                    Assert.True(strings.Has(section.SummaryKey(page)), section.SummaryKey(page));
                    Assert.DoesNotContain('\n', strings.Get(section.SummaryKey(page), Enumerable.Repeat((object)"1", section.Keys.Count).ToArray()));
                }
            }
    }

    [Fact]
    public void A_page_has_at_most_one_more_and_it_comes_last()
    {
        foreach (var page in LaidOutPages)
        {
            var sections = PreferencePageLayout.For(page);
            Assert.True(sections.Count(s => s.Collapsed) <= 1);
            if (sections.Any(s => s.Collapsed))
                Assert.True(sections[^1].Collapsed);
        }
    }

    [Fact]
    public void Move_and_view_is_laid_out_as_the_official_move_panel_is_camera_first_and_sensitivity_with_invert_on_one_row()
    {
        // panel_preferences_move.xml: the camera block at the top, then the keyboard, then the mouse; the mouse-look sensitivity slider and
        // the Invert tick box share one row (the XML puts Invert left_pad 2, top_delta 0 beside the slider)
        var sections = PreferencePageLayout.For(PrefPage.MoveView);
        Assert.Equal(["camera", "movement", "mouselook", "more"], sections.Select(s => s.Id));
        var mouse = sections.Single(s => s.Id == "mouselook");
        Assert.Equal(Settings.InvertMouse.Key, mouse.Beside![Settings.MouseSensitivity.Key]);
        Assert.Equal(Settings.ShowCrosshairs.Key, mouse.Beside[Settings.EnableMouselook.Key]);   // not in the official page: kept short so the page fits the window
        Assert.Equal([Settings.InvertMouse.Key, Settings.ShowCrosshairs.Key], mouse.InRowOfAnother);
    }

    [Fact]
    public void The_invert_tick_box_beside_the_sensitivity_says_Invert_as_the_official_panel_does_and_the_setting_keeps_its_full_label()
    {
        var strings = StringTable.English();
        Assert.Equal("Invert", strings.Get("prefs.s.invert_mouse.beside"));
        Assert.Equal("Invert mouse-look", strings.Get(PreferenceCatalog.Find(Settings.InvertMouse.Key)!.LabelKey));
    }

    [Fact]
    public void A_tick_box_drawn_in_another_settings_row_is_a_switch_and_both_are_settings_of_the_same_section()
    {
        foreach (var page in LaidOutPages)
            foreach (var section in PreferencePageLayout.For(page).Where(s => s.Beside is not null))
                foreach (var (host, other) in section.Beside!)
                {
                    Assert.Contains(host, section.Keys);
                    Assert.Contains(other, section.Keys);
                    Assert.Equal(PrefKind.Switch, PreferenceCatalog.Find(other)!.Kind);
                }
    }

    [Fact]
    public void Every_setting_label_fits_the_label_column_on_one_line()
    {
        var strings = StringTable.English();
        foreach (var def in PreferenceCatalog.All.Where(d => d.Kind != PrefKind.Switch))   // a tick box has no label column: its label sits beside the box
        {
            string label = strings.Get(def.LabelKey);
            Assert.True(label.Length <= LongestLabel, $"{def.LabelKey} is {label.Length} characters: '{label}'");
        }
    }

    [Fact]
    public void The_sound_labels_the_mute_tooltip_and_the_cache_placeholder_are_worded()
    {
        var strings = StringTable.English();
        Assert.Equal("Money sound above", strings.Get("prefs.s.ui_sound_money_threshold"));
        Assert.Equal("Pain sound above", strings.Get("prefs.s.ui_sound_health_threshold"));
        Assert.True(strings.Has("prefs.sound.mute.tip"));
        Assert.True(strings.Has("prefs.sound.unmute.tip"));
        Assert.Equal("Default folder", strings.Get("prefs.cache.placeholder"));
        Assert.Equal("Cache folder", strings.Get("prefs.s.cache_folder"));
    }

    [Fact]
    public void The_two_speaker_icons_exist_in_the_icon_set()
    {
        Assert.Contains(LucideIcons.Volume, LucideIcons.All);
        Assert.Contains(LucideIcons.Muted, LucideIcons.All);
        Assert.NotNull(LucideIcons.Svg(LucideIcons.Volume, new UiColour(1, 1, 1)));
        Assert.NotNull(LucideIcons.Svg(LucideIcons.Muted, new UiColour(1, 1, 1)));
    }

    [Fact]
    public void The_general_updates_section_scrolls_instead_of_sizing_the_window()
    {
        // the General page keeps the size it had before the Updates section was added: the window must not reach over the dock
        var updates = PreferencePageLayout.For(PrefPage.General).Single(s => s.Id == "updates");
        Assert.True(updates.Scrolls);
        Assert.Contains(Settings.CheckForUpdatesAtStart.Key, updates.Keys);
    }

    [Fact]
    public void Only_the_general_confirmations_section_scrolls_instead_of_sizing_the_window()
    {
        // the General page opens at the size it needed before the Confirmations section was added; the section is reached by scrolling the page
        var general = PreferencePageLayout.For(PrefPage.General);
        Assert.True(general.Single(s => s.Id == "confirm").Scrolls);
        Assert.Contains(Settings.ConfirmQuit.Key, general.Single(s => s.Id == "confirm").Keys);
        foreach (var page in LaidOutPages)
        {
            var sections = PreferencePageLayout.For(page);
            foreach (var section in sections)
                if (section.Scrolls && page != PrefPage.General)
                    Assert.Fail($"{page} section {section.Id} scrolls: only sections of the General page do");
        }
    }

    [Fact]
    public void The_window_frame_leaves_a_scrolling_section_out_of_the_size_it_asks_for_and_puts_it_back()
    {
        string frame = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "FloaterFrame.cs"));
        string pages = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "PreferencePages.cs"));
        Assert.Contains("ScrollsInsteadOfSizing", pages);
        int start = frame.IndexOf("public Vector2 NeededSize()", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = frame.IndexOf("ScrollsInsteadOfSizing =", start, StringComparison.Ordinal);
        Assert.True(end > start);
        string needed = frame[start..end];   // only NeededSize's own text: the steps must come in this order inside it
        string[] steps = ["HasMeta(ScrollsInsteadOfSizing)", "Visible = false", "_pad?.GetCombinedMinimumSize()", "ScrolledAway(_pad)", "finally", "Visible = true"];
        int from = 0;
        foreach (var step in steps)
        {
            int found = needed.IndexOf(step, from, StringComparison.Ordinal);
            Assert.True(found >= 0, $"'{step}' does not come after the step before it in NeededSize");
            from = found + step.Length;
        }
    }
}
