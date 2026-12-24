// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Addons;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The overrider's one window: the switch and the set list above two tabs, one animation state at a time on the first and the
/// sets, importing and reading again on the second; every control of the earlier two windows is still there.
/// </summary>
public partial class AoEditorTests
{
    private static AddonTabs Tabs(Rig r) => Assert.Single(r.Editor.Controls.OfType<AddonTabs>());

    private static string[] PageIds(Rig r, string page) => Flat(Tabs(r).Pages.Single(p => p.Id == page).Controls).Select(c => c.Id).ToArray();

    private static void PickState(Rig r, string name)
    {
        var show = r.Control<AddonChoice>("show");
        r.Run(() => show.Choose(show.Items.ToList().FindIndex(i => i.StartsWith(name + ":", StringComparison.Ordinal))));
    }

    [Fact]
    public void The_AO_is_one_window_with_the_switch_and_the_set_list_above_two_tabs()
    {
        var r = new Rig();
        Assert.Single(r.Host.Windows, w => w.AddonId == "ao");
        Assert.Equal(["use", "sets", "status", "editor_status", "tabs"], r.Editor.Controls.Select(c => c.Id));
        Assert.Equal(["Animations", "Sets"], Tabs(r).Pages.Select(p => p.Title));
        Assert.Equal(["set_label", "show", "state_Standing", "anims_Standing", "anim_0", "order_row", "options_row", "cycle", "random", "cycle_time", "stand_row"], PageIds(r, "animations"));
        Assert.Equal(["edit_set", "set_row", "default_set", "sit_override", "mouselook_stand", "drop", "reload"], PageIds(r, "sets"));
    }

    [Fact]
    public void Cycle_and_random_order_share_one_row_and_every_option_is_there_once()
    {
        var r = new Rig();
        var row = Assert.Single(Flat(r.Editor.Controls).OfType<AddonRow>());
        Assert.Equal(["cycle", "random"], row.Controls.Select(c => c.Id));
        foreach (var id in new[] { "use", "sets", "show", "order_row", "cycle", "random", "cycle_time", "stand_row", "default_set", "sit_override", "mouselook_stand", "drop", "reload" })
            Assert.Single(Flat(r.Editor.Controls), c => c.Id == id);
    }

    [Fact]
    public void Every_control_of_the_earlier_AO_windows_is_in_the_new_window()
    {
        var r = new Rig();
        var seen = new HashSet<string>();
        void Look() { foreach (var c in Flat(r.Editor.Controls)) seen.Add(c.Id); }
        Look();
        foreach (var state in Enum.GetValues<Viewer.Overrider.AoStateId>())
        {
            var show = r.Control<AddonChoice>("show");
            r.Run(() => show.Choose((int)Array.IndexOf(Enum.GetValues<Viewer.Overrider.AoStateId>(), state)));
            Look();
        }
        r.PressInRow("set_row", "set_new");
        Look();
        r.PressInRow("new_set_row", "new_set_cancel");
        r.PressInRow("set_row", "set_remove");
        Look();
        r.PressInRow("confirm_row", "confirm_no");
        r.Run(() => r.Control<AddonDropZone>("drop").Drop([new AddonDropped(r.Bought, true, "Bought AO")]));
        Look();

        // "edit" and "switch_window" only opened the other of the two windows, which is now this one
        string[] earlier =
        [
            "use", "sets", "stand_row", "reload", "status",
            "new_set_name", "new_set_row", "edit_set", "set_label", "set_row", "editor_status", "confirm_text", "confirm_row",
            "drop", "review_note", "review_0", "review_row", "show", "anim_0",
            .. Enum.GetValues<Viewer.Overrider.AoStateId>().Select(s => "state_" + s),
        ];
        Assert.Empty(earlier.Except(seen));
    }

    [Fact]
    public void One_state_is_shown_at_a_time_picked_from_a_list_of_every_state_with_its_count()
    {
        var r = new Rig();
        var show = r.Control<AddonChoice>("show");
        Assert.Equal(Enum.GetValues<Viewer.Overrider.AoStateId>().Length, show.Items.Count);
        Assert.Equal("Standing: 1", show.Items[show.Selected]);
        PickState(r, "Walking");
        Assert.Equal(["state_Walking"], Flat(r.Editor.Controls).Select(c => c.Id).Where(i => i.StartsWith("state_", StringComparison.Ordinal)));
        Assert.DoesNotContain(Flat(r.Editor.Controls), c => c.Id.StartsWith("anim_", StringComparison.Ordinal));
    }

    [Fact]
    public void A_states_animations_are_listed_in_their_play_order()
    {
        var r = new Rig();
        var walking = r.Inv.Folder(r.MainSet, "Walking");
        r.Inv.Link(walking, r.Dance, "1");
        r.Inv.Link(walking, r.WalkF, "0");
        r.Settle();
        PickState(r, "Walking");
        Assert.Equal(["▶ walk f", "▶ Dance"],
            Flat(r.Editor.Controls).OfType<AddonButtonRow>().Where(c => c.Id.StartsWith("anim_", StringComparison.Ordinal)).Select(c => c.Buttons[0].Text));
    }

    [Fact]
    public void A_link_without_a_number_keeps_the_place_the_engine_plays_it_in()
    {
        var r = new Rig();
        var walking = r.Inv.Folder(r.MainSet, "Walking");
        r.Inv.Link(walking, r.Dance, "");
        r.Inv.Link(walking, r.WalkF, "0");
        r.Settle();
        PickState(r, "Walking");
        Assert.Equal(["▶ Dance", "▶ walk f"],
            Flat(r.Editor.Controls).OfType<AddonButtonRow>().Where(c => c.Id.StartsWith("anim_", StringComparison.Ordinal)).Select(c => c.Buttons[0].Text));
    }

    [Fact]
    public void Automation_can_pick_the_state_whose_drop_area_it_wants()
    {
        var r = new Rig();
        r.Host.Diagnose("ao", "pick_state", "Walking");
        Assert.Contains(Flat(r.Editor.Controls), c => c.Id == "state_Walking");
    }

    [Fact]
    public void The_tab_and_the_state_picked_are_there_again_when_the_add_on_starts_again()
    {
        var r = new Rig();
        r.Run(() => Tabs(r).Choose(1));
        PickState(r, "Walking");
        Assert.True(r.Host.SetEnabled("ao", false));
        Assert.True(r.Host.SetEnabled("ao", true));
        r.Settle();
        Assert.Equal(1, Tabs(r).Selected);
        var show = r.Control<AddonChoice>("show");
        Assert.StartsWith("Walking:", show.Items[show.Selected]);
    }
}
