// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Addons;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The controls for a state's cycle, time and random order, for moving an animation up or down, and for a set's own options,
/// driven as the user drives them.
/// </summary>
public partial class AoEditorTests
{
    private static AddonControl Only(Rig r, string id) => Assert.Single(Flat(r.Editor.Controls), c => c.Id == id);

    private static AddonToggle Switch(Rig r, string id) => Assert.IsType<AddonToggle>(Only(r, id));

    private static Guid SetNamed(Rig r, string start) =>
        r.Inv.Folders(r.Inv.Path("#Firestorm", "#AO")).Single(f => f.Name.Split(':')[0] == start).Id;

    private static string NameOf(Rig r, Guid folder) => r.Inv.FolderById[folder].Name;

    private static void Turn(Rig r, string id, bool on)
    {
        var toggle = Switch(r, id);
        r.Run(() => toggle.Turn(on));
        r.Settle();
    }

    private static string[] Listed(Rig r) =>
        [.. Flat(r.Editor.Controls).OfType<AddonButtonRow>().Where(c => c.Id.StartsWith("anim_", StringComparison.Ordinal)).Select(c => c.Buttons[0].Text)];

    [Fact]
    public void The_animations_tab_has_cycle_time_random_and_move_controls_and_the_sets_tab_the_set_options()
    {
        var r = new Rig();
        Assert.Equal(["set_label", "show", "state_Standing", "anims_Standing", "anim_0", "order_row", "options_row", "cycle", "random", "cycle_time", "stand_row"], PageIds(r, "animations"));
        Assert.Equal(["edit_set", "set_row", "default_set", "sit_override", "mouselook_stand", "drop", "reload"], PageIds(r, "sets"));
        Assert.Equal("Set to edit:", r.Control<AddonChoice>("edit_set").Text);
    }

    [Fact]
    public void Cycle_random_and_the_time_are_written_in_the_state_folders_name_and_shown_again()
    {
        var r = new Rig();
        var standing = r.Inv.Path("#Firestorm", "#AO", "Main:**", "Standing");
        Turn(r, "cycle", true);
        Assert.Equal("Standing:CY", NameOf(r, standing));
        var time = Assert.IsType<AddonTextField>(Only(r, "cycle_time"));
        r.Run(() => { time.Type("7,5"); time.Submit(); });
        r.Settle();
        Assert.Equal("Standing:CT7.50:CY", NameOf(r, standing));
        Turn(r, "random", true);
        Assert.Equal("Standing:CT7.50:CY:RN", NameOf(r, standing));
        Assert.True(Switch(r, "cycle").On);
        Assert.True(Switch(r, "random").On);
        Assert.Equal("7.5", Assert.IsType<AddonTextField>(Only(r, "cycle_time")).Value);
        PickState(r, "Walking");
        Assert.False(Switch(r, "cycle").On);
        Assert.Equal("0", Assert.IsType<AddonTextField>(Only(r, "cycle_time")).Value);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("1000")]
    [InlineData("soon")]
    public void A_time_outside_0_to_999_seconds_changes_nothing(string typed)
    {
        var r = new Rig();
        var time = Assert.IsType<AddonTextField>(Only(r, "cycle_time"));
        int writes = r.Inv.Writes;
        r.Run(() => { time.Type(typed); time.Submit(); });
        Assert.Equal(writes, r.Inv.Writes);
        Assert.Contains("0 to 999", r.Control<AddonLabel>("editor_status").Text);
    }

    [Fact]
    public void Leaving_the_time_box_saves_the_time_as_Enter_does()
    {
        var r = new Rig();
        var standing = r.Inv.Path("#Firestorm", "#AO", "Main:**", "Standing");
        var time = Assert.IsType<AddonTextField>(Only(r, "cycle_time"));
        r.Run(() => { time.Type("8"); time.Leave(); });
        r.Settle();
        Assert.Equal("Standing:CT8.00", NameOf(r, standing));
    }

    [Fact]
    public void The_time_box_writes_only_a_time_that_differs_from_the_saved_one()
    {
        var r = new Rig();
        var time = Assert.IsType<AddonTextField>(Only(r, "cycle_time"));
        int before = r.Inv.Writes;
        r.Run(() => time.Leave());
        r.Settle();
        Assert.Equal(before, r.Inv.Writes);
        r.Run(() => { time.Type("8"); time.Submit(); });
        r.Settle();
        int saved = r.Inv.Writes;
        Assert.True(saved > before);
        r.Run(() => time.Leave());
        r.Settle();
        Assert.Equal(saved, r.Inv.Writes);
    }

    [Theory]
    [InlineData("-1", true)]
    [InlineData("soon", true)]
    [InlineData("1000", false)]
    [InlineData("", false)]
    public void A_time_that_is_not_valid_goes_back_to_the_last_good_one(string typed, bool enter)
    {
        var r = new Rig();
        var time = Assert.IsType<AddonTextField>(Only(r, "cycle_time"));
        r.Run(() => { time.Type("7.5"); time.Submit(); });
        r.Settle();
        int writes = r.Inv.Writes;
        r.Run(() => { time.Type(typed); if (enter) time.Submit(); else time.Leave(); });
        r.Settle();
        Assert.Equal(writes, r.Inv.Writes);
        Assert.Equal("7.5", Assert.IsType<AddonTextField>(Only(r, "cycle_time")).Value);
        Assert.Contains("0 to 999", r.Control<AddonLabel>("editor_status").Text);
    }

    [Fact]
    public void Playback_follows_the_cycle_and_the_time_set_here()
    {
        var r = new Rig();
        var standing = r.Inv.Path("#Firestorm", "#AO", "Main:**", "Standing");
        var second = Guid.NewGuid();
        r.Inv.Link(standing, r.Inv.Animation(r.Bought, "stand two", second), "1");
        r.Press("reload");
        r.Settle();
        Turn(r, "cycle", true);
        var time = Assert.IsType<AddonTextField>(Only(r, "cycle_time"));
        r.Run(() => { time.Type("10"); time.Submit(); });
        r.Settle();
        r.Services.Sent.Clear();
        r.Services.Clock += 11;
        r.Host.Frame();
        Assert.Contains(r.Services.Sent, s => s.Start && (s.Animation == second || s.Animation == r.SetStand));
    }

    [Fact]
    public void The_chosen_animation_moves_up_and_down_and_stays_chosen()
    {
        var r = new Rig();
        var walking = r.Inv.Folder(r.MainSet, "Walking");
        r.Inv.Link(walking, r.WalkF, "0");
        r.Inv.Link(walking, r.Dance, "1");
        r.Settle();
        PickState(r, "Walking");
        var buttons = Assert.IsType<AddonButtonRow>(Only(r, "order_row")).Buttons;
        Assert.Equal(["Move up", "Move down"], buttons.Select(b => b.Text));
        Assert.All(buttons, b => Assert.False(b.Enabled));   // nothing chosen
        r.PressInRow("anim_1", "anim_1_play");
        buttons = Assert.IsType<AddonButtonRow>(Only(r, "order_row")).Buttons;
        Assert.True(buttons[0].Enabled);
        Assert.False(buttons[1].Enabled);                     // already last
        r.PressInRow("order_row", "move_up");
        r.Settle();
        Assert.Equal(["• ▶ Dance", "▶ walk f"], Listed(r));
        r.PressInRow("order_row", "move_down");
        r.Settle();
        Assert.Equal(["▶ walk f", "• ▶ Dance"], Listed(r));
    }

    [Fact]
    public void The_set_options_are_written_in_the_set_folders_name()
    {
        var r = new Rig();
        var main = r.MainSet;
        Assert.True(Switch(r, "default_set").On);
        Turn(r, "sit_override", true);
        Turn(r, "mouselook_stand", true);
        Assert.Equal("Main:SO:DM:**", NameOf(r, main));
        Turn(r, "default_set", false);
        Assert.Equal("Main:SO:DM", NameOf(r, main));
        Assert.True(Switch(r, "sit_override").On);
        Assert.False(Switch(r, "default_set").On);
    }

    [Fact]
    public void A_state_with_no_folder_yet_gets_its_options_while_the_new_folder_is_still_on_its_way()
    {
        var r = new Rig();
        r.Inv.Lag = true;
        PickState(r, "Walking");
        Turn(r, "cycle", true);
        r.Inv.Arrive();
        Assert.Equal("Walking:CY", NameOf(r, r.Inv.FolderById.Single(f => f.Value.Parent == r.MainSet && f.Value.Name.StartsWith("Walking", StringComparison.Ordinal)).Key));
    }
}
