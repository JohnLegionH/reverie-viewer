// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Addons;
using Viewer.Core.Inventory;
using Viewer.Overrider;
using Xunit;
using static Viewer.Core.Tests.InventoryModelTests;

namespace Viewer.Core.Tests;

/// <summary>Ways a change to a set could hit the wrong set, lose a link or lose a setting, driven through the editor.</summary>
public partial class AoEditorTests
{
    private static Guid SecondSet(Rig r, string name = "Other")
    {
        var ao = r.Inv.Path("#Firestorm", "#AO");
        var set = r.Inv.Folder(ao, name);
        r.Inv.Link(r.Inv.Folder(set, "Standing"), r.Dance, "0");
        r.Press("reload");
        r.Settle();
        return set;
    }

    private static void EditSet(Rig r, string name)
    {
        var choice = r.Control<AddonChoice>("edit_set");
        r.Run(() => choice.Choose(choice.Items.ToList().IndexOf(name)));
    }

    private static string Said(Rig r) => r.Control<AddonLabel>("editor_status").Text;

    private static void CopyAs(Rig r, string name)
    {
        r.PressInRow("set_row", "set_copy");
        var asked = r.Control<AddonTextField>("new_set_name");
        r.Run(() => { asked.Type(name); asked.Submit(); });
        r.Settle();
    }

    [Fact]
    public void The_remove_question_names_the_set_it_will_remove_after_another_set_is_picked()
    {
        var r = new Rig();
        SecondSet(r);
        EditSet(r, "Main");
        var main = r.MainSet;
        r.PressInRow("set_row", "set_remove");
        EditSet(r, "Other");
        Assert.Contains("\"Main\"", r.Control<AddonLabel>("confirm_text").Text);
        r.PressInRow("confirm_row", "confirm_yes");
        r.Settle();
        Assert.Equal([main], r.Inv.Trashed);
    }

    [Fact]
    public void A_copy_whose_name_and_options_pass_63_characters_is_refused_and_writes_nothing()
    {
        var r = new Rig();
        Turn(r, "sit_override", true);
        int writes = r.Inv.Writes;
        CopyAs(r, new string('a', 58));   // 58 and ":SO" are 61
        Assert.True(r.Inv.Writes > writes);
        writes = r.Inv.Writes;
        EditSet(r, "Main");
        CopyAs(r, new string('b', 61));   // 61 and ":SO" are 64: the grid would cut the option off
        Assert.Equal(writes, r.Inv.Writes);
        Assert.Contains("63", Said(r));
    }

    [Fact]
    public void A_new_set_name_longer_than_63_characters_is_refused()
    {
        var r = new Rig();
        r.PressInRow("set_row", "set_new");
        var asked = r.Control<AddonTextField>("new_set_name");
        r.Run(() => { asked.Type(new string('c', 64)); asked.Submit(); });
        r.Settle();
        Assert.Equal(0, r.Inv.Writes);
    }

    [Fact]
    public void A_set_still_loading_is_not_copied_short()
    {
        var r = new Rig();
        var unsorted = r.Inv.Folder(r.MainSet, "Unsorted");
        r.Inv.Incomplete.Add(unsorted);
        int writes = r.Inv.Writes;
        CopyAs(r, "Copy");
        Assert.Equal(writes, r.Inv.Writes);
        Assert.DoesNotContain("Set copied", Said(r));
    }

    [Fact]
    public void A_copy_that_lost_a_link_says_so()
    {
        var r = new Rig();
        r.Inv.Refuses = what => what == "link";
        CopyAs(r, "Copy");
        Assert.DoesNotContain("Set copied as", Said(r));
        Assert.Contains("not all", Said(r));
    }

    [Fact]
    public void A_default_mark_the_grid_refuses_leaves_the_old_default_marked()
    {
        var r = new Rig();
        var other = SecondSet(r);
        EditSet(r, "Other");
        var main = r.Inv.Path("#Firestorm", "#AO", "Main:**");
        r.Inv.Refuses = name => name == "Other:**";
        Turn(r, "default_set", true);
        Assert.Equal("Main:**", NameOf(r, main));
        Assert.Equal("Other", NameOf(r, other));
    }

    [Fact]
    public void An_option_that_only_starts_like_a_cycle_time_is_kept()
    {
        var r = new Rig();
        var standing = r.Inv.Path("#Firestorm", "#AO", "Main:**", "Standing");
        r.Inv.FolderById[standing] = (r.MainSet, "Standing:CTX1");
        Turn(r, "cycle", true);
        Assert.Equal("Standing:CY:CTX1", NameOf(r, standing));
    }

    [Fact]
    public void Turning_cycle_off_takes_it_off_every_folder_of_the_state()
    {
        var r = new Rig();
        var standing = r.Inv.Path("#Firestorm", "#AO", "Main:**", "Standing");
        var again = r.Inv.Folder(r.MainSet, "Standing:CY");
        r.Press("reload");
        r.Settle();
        Turn(r, "cycle", true);
        Turn(r, "cycle", false);
        Assert.Equal("Standing", NameOf(r, standing));
        Assert.Equal("Standing", NameOf(r, again));
    }

    [Fact]
    public void A_move_that_would_not_fit_a_group_folders_name_writes_nothing()
    {
        var r = new Rig();
        var walking = r.Inv.Folder(r.MainSet, "Walking");
        r.Inv.Link(walking, r.WalkF, "0");
        var group = r.Inv.Folder(walking, new string('g', 61));
        r.Inv.Link(group, r.Dance, "0");
        r.Settle();
        PickState(r, "Walking");
        r.PressInRow("anim_0", "anim_0_play");
        int writes = r.Inv.Writes;
        r.PressInRow("order_row", "move_down");
        r.Settle();
        Assert.Equal(writes, r.Inv.Writes);
    }

    [Fact]
    public void Renaming_a_set_that_is_not_in_use_does_not_change_the_set_in_use()
    {
        var r = new Rig();
        SecondSet(r);
        Turn(r, "default_set", false);          // with a default set, login picks it whatever was in use
        var sets = r.Control<AddonChoice>("sets");
        r.Run(() => sets.Choose(sets.Items.ToList().IndexOf("Other")));
        r.Settle();
        EditSet(r, "Main");                     // "Other" is in use, Main is the one renamed
        r.PressInRow("set_row", "set_rename");
        var asked = r.Control<AddonTextField>("new_set_name");
        r.Run(() => { asked.Type("Renamed"); asked.Submit(); });
        r.Settle();
        r.Host.LoggedOut();
        r.Host.LoggedIn();
        r.Settle();
        r.Settle();
        sets = r.Control<AddonChoice>("sets");
        Assert.Equal("Other", sets.Items[sets.Selected]);
    }

    [Fact]
    public void Two_changes_stay_on_the_set_being_edited_while_the_set_list_is_read_again()
    {
        var r = new Rig();
        var other = SecondSet(r);
        var sets = r.Control<AddonChoice>("sets");
        r.Run(() => sets.Choose(sets.Items.ToList().IndexOf("Other")));
        r.Settle();
        r.Inv.Incomplete.Add(r.Inv.Path("#Firestorm", "#AO"));
        Turn(r, "sit_override", true);
        Turn(r, "mouselook_stand", true);
        Assert.Equal("Other:SO:DM", NameOf(r, other));
    }

    [Fact]
    public void A_second_change_made_before_the_sets_are_read_again_stays_on_the_same_set()
    {
        var r = new Rig();
        var other = SecondSet(r);
        var main = r.MainSet;
        r.Inv.FolderById[main] = (r.Inv.FolderById[main].Parent, "Main");
        r.Inv.FolderById[other] = (r.Inv.FolderById[other].Parent, "Other:**");   // the set in use, not the first listed
        r.Host.LoggedOut();
        r.Host.LoggedIn();
        r.Settle();
        r.Settle();
        Assert.Contains("\"Other\"", r.Control<AddonLabel>("set_label").Text);
        r.Inv.Incomplete.Add(r.Inv.Path("#Firestorm", "#AO"));   // as on a grid: the engine is still reading after the change
        var sits = Switch(r, "sit_override");
        r.Run(() => sits.Turn(true));
        var mouselook = Switch(r, "mouselook_stand");
        r.Run(() => mouselook.Turn(true));
        Assert.Equal("Other:SO:DM:**", NameOf(r, other));
        Assert.Equal("Main", NameOf(r, main));
    }

    [Fact]
    public void A_change_leaves_the_set_in_use_in_use_though_another_set_is_the_default()
    {
        var r = new Rig();
        var other = SecondSet(r);
        r.Inv.FolderById[other] = (r.Inv.FolderById[other].Parent, "Other:**");
        r.Host.LoggedOut();
        r.Host.LoggedIn();
        r.Settle();
        r.Settle();
        var sets = r.Control<AddonChoice>("sets");
        r.Run(() => sets.Choose(sets.Items.ToList().IndexOf("Main")));
        var sits = Switch(r, "sit_override");
        r.Run(() => sits.Turn(true));
        r.Settle();
        r.Settle();
        sets = r.Control<AddonChoice>("sets");
        Assert.Equal("Main", sets.Items[sets.Selected]);
    }

    [Fact]
    public void A_new_name_shown_at_once_is_not_undone_by_a_read_already_on_its_way()
    {
        var requests = new List<Guid>();
        var model = new InventoryModel((folder, _) => requests.Add(folder));
        model.Apply(new InventorySkeletonReceived(Owner, Root, LibOwner, LibRoot,
            [F(Root, Guid.Empty, "My Inventory", FolderKind.Root), F(Mine, Root, "Mine"), F(MineSub, Mine, "Standing")],
            [F(LibRoot, Guid.Empty, "Library", FolderKind.Root)]));
        model.EnsureLoaded(Mine);
        model.ShowLocally(new InventoryChanged([model.Folder(MineSub)! with { Name = "Standing:CY" }], [], [], []));
        // the answer to the read sent before the rename
        model.Apply(new InventoryFolderFetched(Mine, true, 2, 0, [F(MineSub, Mine, "Standing")], []));
        Assert.Equal("Standing:CY", model.Folder(MineSub)!.Name);
        Assert.Equal(2, requests.Count(f => f == Mine));   // asked again, so the grid still has the last word
    }
}
