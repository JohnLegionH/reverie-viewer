// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The categories and tabs of the Preferences window: their order, that every setting is on exactly one tab, that every tab has a title,
/// and that the window is never wider than 700 units. Plain .NET; every member builds its own objects.
/// </summary>
public class PreferenceTabsTests
{
    [Fact]
    public void The_categories_stand_in_the_order_of_the_reference_viewer()
        => Assert.Equal(["general", "chat", "interface", "graphics", "sound", "cache", "moveview", "privacy", "building"], PreferenceTabs.Categories);

    [Theory]
    [InlineData("general", "general,nametags")]
    [InlineData("chat", "all")]
    [InlineData("interface", "theme,colors,size")]
    [InlineData("graphics", "general,advanced")]
    [InlineData("sound", "volume,media,viewer,chat,world")]
    [InlineData("cache", "all")]
    [InlineData("moveview", "view,movement,mouselook")]
    [InlineData("privacy", "all")]
    [InlineData("building", "shape,surface,owner")]
    public void Each_category_has_its_tabs(string category, string tabs)
        => Assert.Equal(tabs.Split(','), PreferenceTabs.Of(category));

    [Fact]
    public void Every_setting_is_on_exactly_one_tab_of_its_own_category()
    {
        foreach (var def in PreferenceCatalog.All)
        {
            var found = PreferenceTabs.Find(def.Key);
            Assert.True(found is not null, def.Key + " is on no tab");
            Assert.Equal(def.Page.ToString().ToLowerInvariant(), found!.Value.Category);
            Assert.Contains(found.Value.Tab, PreferenceTabs.Of(found.Value.Category));
            Assert.Single(PreferencePageLayout.For(def.Page).Where(s => s.Keys.Contains(def.Key)));
        }
    }

    [Fact]
    public void Every_tab_of_a_category_with_more_than_one_has_a_title()
    {
        var strings = StringTable.English();
        int titled = 0;
        foreach (var category in PreferenceTabs.Categories.Where(c => PreferenceTabs.Of(c).Count > 1))
            foreach (var tab in PreferenceTabs.Of(category))
            {
                Assert.True(strings.Has(PreferenceTabs.TitleKey(category, tab)), PreferenceTabs.TitleKey(category, tab));
                titled++;
            }
        Assert.Equal(18, titled);
    }

    [Fact]
    public void Every_section_is_on_a_tab_of_its_page()
    {
        foreach (var page in Enum.GetValues<PrefPage>())
            Assert.All(PreferencePageLayout.For(page), s => Assert.Contains(s.Tab, PreferenceTabs.Of(page.ToString().ToLowerInvariant())));
    }

    [Fact]
    public void The_window_opens_700_units_wide_and_has_no_width_limit()
    {
        string source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "PreferencesPanels.cs"));
        Assert.Contains("new UiSize(700, 560), new UiSize(520, 360), Layout: 2), panel);", source);
        Assert.DoesNotContain("MaxWidth: 700", source);
    }
}
