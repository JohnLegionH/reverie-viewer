// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Session;
using Viewer.Core.Actions;
using Viewer.Core.Inventory;
using Viewer.Core.Protocol;
using Viewer.Shell.Inventory;
using Xunit;
using static Viewer.Core.Tests.InventoryModelTests;

namespace Viewer.Core.Tests;

/// <summary>The grid in memory also deletes for good. A read lists a link's target beside the link, as stock OpenSim does.</summary>
internal sealed partial class PasteGrid : IPurgeOps
{
    /// <summary>Every id the grid has deleted for good.</summary>
    public readonly HashSet<Guid> Purged = new();
    /// <summary>Anything deleted while it was not in the Trash (must stay empty).</summary>
    public readonly List<Guid> PurgedOutside = new();
    /// <summary>A folder whose read gets no answer.</summary>
    public Guid Silent;
    public int Removes;

    public bool InTrash(Guid parent)
    {
        for (int depth = 0; depth < 64 && Folders.TryGetValue(parent, out var f); depth++, parent = f.ParentId)
            if (parent == Trash)
                return true;
        return false;
    }

    Task<PasteRead?> IPurgeOps.ReadAsync(Guid folder)
    {
        if (folder == Silent || !Folders.ContainsKey(folder))
            return Task.FromResult<PasteRead?>(null);
        var items = Items.Values.Where(i => i.ParentId == folder).ToList();
        var targets = items.Where(i => i.LinkedId is { } t && Items.ContainsKey(t)).Select(i => Items[i.LinkedId!.Value]).ToList();
        return Task.FromResult<PasteRead?>(PasteRead.From(folder, Folders.Values.Where(f => f.ParentId == folder && f.Id != folder).ToList(), items.Concat(targets).ToList()));
    }

    public Task SendRemoveAsync(IReadOnlyList<Guid> items, IReadOnlyList<Guid> folders)
    {
        Removes++;
        Apply("remove", () =>
        {
            foreach (var id in items)
                if (Items.TryGetValue(id, out var item))
                {
                    if (!InTrash(item.ParentId))
                        PurgedOutside.Add(id);
                    Items.Remove(id);
                    Purged.Add(id);
                }
            foreach (var id in folders)
                if (Folders.TryGetValue(id, out var folder))
                    DropFolder(id, InTrash(folder.ParentId));
        });
        return Task.CompletedTask;
    }

    // as a grid does it: the folder goes with whatever it holds by then
    private void DropFolder(Guid id, bool inTrash)
    {
        if (!inTrash)
            PurgedOutside.Add(id);
        foreach (var sub in Folders.Values.Where(f => f.ParentId == id).Select(f => f.Id).ToList())
            DropFolder(sub, inTrash);
        foreach (var item in Items.Values.Where(i => i.ParentId == id).Select(i => i.Id).ToList())
        {
            Items.Remove(item);
            Purged.Add(item);
        }
        Folders.Remove(id);
        Purged.Add(id);
    }

    public void Gone(Guid id, bool folder) { }
    public void NotInTrash(Guid id) { }
}

/// <summary>Empty Trash and Delete: what is refused, what the question says, what is asked of the grid and what is believed.
/// Every member builds its own objects, so the class runs in parallel; the waits are replaced.</summary>
public class InventoryPurgeTests
{
    private static readonly Guid Cof = Guid.Parse("00000000-0000-4000-8000-0000000000c1");
    private static readonly Guid Old = Guid.Parse("00000000-0000-4000-8000-0000000000d1");
    private static readonly Guid OldSub = Guid.Parse("00000000-0000-4000-8000-0000000000d2");
    private static readonly HashSet<Guid> None = new();

    private sealed class Rig
    {
        public readonly PasteGrid Grid = new();
        public InventoryModel Model;
        public readonly InventoryClipboard Clipboard = new();
        public readonly TrashPurge Purge = new();
        public readonly List<ActionIntent> Submitted = new();
        public readonly List<Guid> Asked = new();
        public InventoryItemData Outside = I(1, Mine, "Kept");
        public InventoryItemData Binned = I(2, Trash, "Binned");
        public InventoryItemData Deep = I(3, OldSub, "Deep");

        public Rig()
        {
            Grid.Folder(Root, Guid.Empty, "My Inventory", FolderKind.Root);
            Grid.Folder(Trash, Root, "Trash", FolderKind.Trash);
            Grid.Folder(Cof, Root, "Current Outfit", FolderKind.CurrentOutfit);
            Grid.Folder(Mine, Root, "Mine");
            Grid.Folder(Old, Trash, "Old");
            Grid.Folder(OldSub, Old, "Older");
            Grid.Item(Outside);
            Grid.Item(Binned);
            Grid.Item(Deep);
            Model = new InventoryModel((f, _) => Asked.Add(f));
            Model.Apply(new InventorySkeletonReceived(Owner, Root, LibOwner, LibRoot, Grid.Folders.Values.ToList(),
                new[] { F(LibRoot, Guid.Empty, "Library", FolderKind.Root) }));
        }

        /// <summary>Answers every folder the viewer has asked for.</summary>
        public void Answer()
        {
            for (int guard = 0; Asked.Count > 0 && guard < 200; guard++)
            {
                var id = Asked[0];
                Asked.RemoveAt(0);
                Model.Apply(new InventoryFolderFetched(id, id != Grid.Silent, 2, -1,
                    Grid.Folders.Values.Where(f => f.ParentId == id).ToList(), Grid.Items.Values.Where(i => i.ParentId == id).ToList()));
            }
        }

        public void ReadAll()
        {
            foreach (var folder in Grid.Folders.Keys.ToList())
                Model.EnsureLoaded(folder);
            Answer();
        }

        public string? Ask(Guid? one = null, IReadOnlySet<Guid>? worn = null)
        {
            var begun = Purge.Begin(Model, one, Clipboard);
            if (!begun.Done)
                return begun.Code;
            for (int n = 0; n < 8 && Purge.Stage == TrashStage.Reading; n++)
            {
                Answer();
                if (Purge.Poll(Model, Clipboard, worn ?? None) is { } why)
                    return why;
            }
            return null;
        }

        public ClipboardResult Yes() => Purge.Confirm(Model, Clipboard, None, intent =>
        {
            Submitted.Add(intent);
            return new ActionResult(ActionStatus.Sent, 1, null);
        });

        public InventoryPurgeIntent Sent => Assert.IsType<InventoryPurgeIntent>(Assert.Single(Submitted));

        public Task<InventoryPurgeFinished> Run(params Guid[] ids) =>
            new PurgeSequence(Grid, _ => Task.CompletedTask).RunAsync(1, Trash, ids);
    }

    private static Guid[] Everything(Rig r) => [r.Binned.Id, r.Deep.Id, Old, OldSub];

    // ---------------- the question ----------------

    [Fact]
    public void The_grid_adapter_runs_the_delete_command()
    {
        Assert.True(LmvTransport.IsKnownCommand(new PurgeInventoryCommand(1, Trash, [Guid.NewGuid()])));
    }

    [Fact]
    public void The_question_names_items_and_folders_in_the_right_form()
    {
        var r = new Rig();
        Assert.Null(r.Ask());
        Assert.Equal("2 items and 2 folders will be deleted from your Trash for good. This cannot be undone.",
            r.Purge.Question(Viewer.Shell.StringTable.English(), r.Model));
    }

    [Fact]
    public void Empty_Trash_reads_the_Trash_then_asks_with_the_count_and_sends_exactly_that_on_yes()
    {
        var r = new Rig();
        Assert.Null(r.Ask());
        Assert.Equal(TrashStage.Asking, r.Purge.Stage);
        Assert.Equal(4, r.Purge.Count);
        Assert.Empty(r.Submitted);
        Assert.True(r.Yes().Done);
        Assert.True(r.Sent.Confirmed);
        Assert.Equal(Everything(r).Order(), r.Sent.Ids.Order());
    }

    [Fact]
    public void Cancel_sends_nothing()
    {
        var r = new Rig();
        r.Ask();
        r.Purge.Cancel();
        Assert.False(r.Yes().Done);
        Assert.Empty(r.Submitted);
    }

    [Fact]
    public void A_Trash_that_changed_since_the_question_is_asked_about_again()
    {
        var r = new Rig();
        r.Ask();
        r.Model.Apply(new InventoryChanged(Array.Empty<InventoryFolderData>(), new[] { I(9, Trash, "Late") }, Array.Empty<Guid>(), Array.Empty<Guid>()));
        Assert.False(r.Yes().Done);
        Assert.Empty(r.Submitted);
        Assert.Equal(TrashStage.Asking, r.Purge.Stage);
        Assert.Equal(5, r.Purge.Count);
    }

    [Fact]
    public void Delete_takes_one_thing_in_the_Trash_and_what_it_holds_and_nothing_outside()
    {
        var r = new Rig();
        Assert.Equal("inventory.not_in_trash", r.Ask(r.Outside.Id));
        Assert.Equal("inventory.not_in_trash", r.Ask(Trash));
        Assert.Null(r.Ask(Old));
        Assert.Equal(3, r.Purge.Count);
        Assert.True(r.Yes().Done);
        Assert.Equal(new[] { Old, OldSub, r.Deep.Id }.Order(), r.Sent.Ids.Order());
    }

    [Fact]
    public void A_system_folder_inside_is_refused()
    {
        var r = new Rig();
        r.Grid.Folder(OldSub, Old, "Textures", FolderKind.Texture);
        r.Model.Apply(new InventoryChanged(new[] { r.Grid.Folders[OldSub] }, Array.Empty<InventoryItemData>(), Array.Empty<Guid>(), Array.Empty<Guid>()));
        Assert.Equal("inventory.protected_inside", r.Ask());
        Assert.Equal("inventory.protected_inside", r.Ask(Old));
    }

    [Fact]
    public void A_worn_item_inside_is_refused()
    {
        var r = new Rig();
        Assert.Equal("inventory.worn", r.Ask(worn: new HashSet<Guid> { r.Deep.Id }));
        r.Grid.Item(I(7, Cof, "Deep", ItemKind.Link, link: r.Deep.Id));
        Assert.Equal("inventory.worn", r.Ask());
    }

    [Fact]
    public void Something_a_pending_cut_names_is_refused()
    {
        var r = new Rig();
        r.ReadAll();
        Assert.True(r.Clipboard.Cut(r.Model, [r.Deep.Id]).Done);
        Assert.Equal("inventory.cut_pending", r.Ask());
        Assert.Equal(TrashStage.None, r.Purge.Stage);
    }

    [Fact]
    public void A_Trash_that_cannot_be_read_in_full_is_refused()
    {
        var r = new Rig();
        r.Grid.Silent = OldSub;
        Assert.Equal("inventory.trash_unread", r.Ask());
        Assert.False(r.Yes().Done);
    }

    [Fact]
    public void An_unconfirmed_delete_stays_shown_and_is_said()
    {
        var r = new Rig();
        r.Ask();
        r.Yes();
        var done = new InventoryPurgeFinished(r.Sent.Request, [r.Binned.Id], [], 4, "not_confirmed", [Trash]);
        r.Model.ApplyPurge(done);
        var notice = r.Purge.Finished(done);
        Assert.Equal(new PasteNotice("inventory.purge.not_confirmed", 1, 4), notice);
        Assert.Null(r.Model.Item(r.Binned.Id));
        Assert.NotNull(r.Model.Item(r.Deep.Id));
        Assert.NotNull(r.Model.Folder(Old));
        Assert.Equal(TrashStage.None, r.Purge.Stage);
    }

    [Fact]
    public void The_intent_needs_the_confirmation_and_something_to_delete()
    {
        Assert.NotEmpty(new InventoryPurgeIntent(1, Trash, [Old], false).Validate());
        Assert.NotEmpty(new InventoryPurgeIntent(1, Trash, [], true).Validate());
        Assert.NotEmpty(new InventoryPurgeIntent(1, Trash, [Trash], true).Validate());
        Assert.NotEmpty(new InventoryPurgeIntent(1, Guid.Empty, [Old], true).Validate());
        Assert.Empty(new InventoryPurgeIntent(1, Trash, [Old], true).Validate());
    }

    // ---------------- the grid's side ----------------

    [Fact]
    public async Task Everything_asked_for_is_deleted_and_nothing_else()
    {
        var r = new Rig();
        var done = await r.Run(Everything(r));
        Assert.Equal("", done.Reason);
        Assert.Equal(Everything(r).Order(), r.Grid.Purged.Order());
        Assert.Equal(Everything(r).Order(), done.GoneItems.Concat(done.GoneFolders).Order());
        Assert.True(r.Grid.Items.ContainsKey(r.Outside.Id));
    }

    [Fact]
    public async Task A_folder_the_grid_will_not_list_means_nothing_is_sent()
    {
        var r = new Rig();
        r.Grid.Silent = OldSub;
        var done = await r.Run(Everything(r));
        Assert.Equal("unread", done.Reason);
        Assert.Equal(0, r.Grid.Removes);
    }

    [Fact]
    public async Task What_has_left_the_Trash_is_not_deleted()
    {
        var r = new Rig();
        r.Grid.Items[r.Binned.Id] = r.Binned with { ParentId = Mine };
        var done = await r.Run(r.Binned.Id, r.Deep.Id);
        Assert.Equal("changed", done.Reason);
        Assert.Equal(new[] { r.Deep.Id }, done.GoneItems);
        Assert.True(r.Grid.Items.ContainsKey(r.Binned.Id));
    }

    [Fact]
    public async Task A_links_target_listed_with_the_link_is_never_deleted()
    {
        var r = new Rig();
        var link = I(8, Trash, "link", ItemKind.Link, link: r.Outside.Id);
        r.Grid.Item(link);
        var done = await r.Run(link.Id, r.Outside.Id);
        Assert.Empty(r.Grid.PurgedOutside);
        Assert.True(r.Grid.Items.ContainsKey(r.Outside.Id));
        Assert.Equal(new[] { link.Id }, done.GoneItems);
    }

    [Fact]
    public async Task A_system_folder_the_grid_lists_stops_everything()
    {
        var r = new Rig();
        r.Grid.Folder(OldSub, Old, "Textures", FolderKind.Texture);
        var done = await r.Run(Everything(r));
        Assert.Equal("protected", done.Reason);
        Assert.Equal(0, r.Grid.Removes);
    }

    [Fact]
    public async Task A_delete_the_grid_does_not_carry_out_is_not_reported_gone()
    {
        var r = new Rig();
        r.Grid.Next = () => "refuse";
        var done = await r.Run(Everything(r));
        Assert.Equal("not_confirmed", done.Reason);
        Assert.Empty(done.GoneItems);
        Assert.Empty(done.GoneFolders);
        Assert.Equal(1, r.Grid.Removes);
    }

    [Fact]
    public async Task A_folder_holding_something_new_is_left_where_it_is()
    {
        var r = new Rig();
        r.Grid.Item(I(9, OldSub, "Late"));
        var done = await r.Run(Everything(r));
        Assert.Equal("changed", done.Reason);
        Assert.Equal(new[] { r.Binned.Id, r.Deep.Id }.Order(), r.Grid.Purged.Order());
        Assert.True(r.Grid.Folders.ContainsKey(OldSub));
    }

    [Fact]
    public async Task An_item_moved_out_while_the_delete_runs_is_not_deleted()
    {
        var r = new Rig();
        // the grid is read again before each request, so a move made between two requests is seen
        int sends = 0;
        r.Grid.Next = () =>
        {
            if (++sends == 1)
                r.Grid.Items[r.Deep.Id] = r.Deep with { ParentId = Mine };
            return "do";
        };
        var done = await r.Run(r.Binned.Id, r.Deep.Id);
        Assert.Empty(r.Grid.PurgedOutside);
        Assert.True(r.Grid.Items.ContainsKey(r.Deep.Id));
        Assert.Equal("changed", done.Reason);
    }

    [Fact]
    public async Task What_is_in_a_folder_moved_out_while_the_delete_runs_is_not_deleted()
    {
        var r = new Rig();
        int sends = 0;
        r.Grid.Next = () =>
        {
            if (++sends == 1)
                r.Grid.Folders[Old] = r.Grid.Folders[Old] with { ParentId = Mine };
            return "do";
        };
        var done = await r.Run(Everything(r));
        Assert.Empty(r.Grid.PurgedOutside);
        Assert.True(r.Grid.Items.ContainsKey(r.Deep.Id));
        Assert.True(r.Grid.Folders.ContainsKey(OldSub));
        Assert.Equal("changed", done.Reason);
    }

    [Fact]
    public async Task What_the_Trash_no_longer_holds_leaves_the_view()
    {
        var r = new Rig();
        r.ReadAll();
        r.Grid.Items.Remove(r.Binned.Id);
        var done = await r.Run(Everything(r));
        Assert.Equal(new[] { r.Binned.Id }, done.Missing);
        r.Model.ApplyPurge(done);
        Assert.Null(r.Model.Item(r.Binned.Id));
    }

    [Fact]
    public void A_Trash_that_never_answers_is_given_up()
    {
        var r = new Rig();
        var now = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        var purge = new TrashPurge(() => now);
        Assert.True(purge.Begin(r.Model, null, r.Clipboard).Done);
        Assert.Null(purge.Poll(r.Model, r.Clipboard, None));
        now += TrashPurge.ReadLimit + TimeSpan.FromSeconds(1);
        Assert.Equal("inventory.trash_unread", purge.Poll(r.Model, r.Clipboard, None));
        Assert.Equal(TrashStage.None, purge.Stage);
    }

    [Fact]
    public void A_moved_folder_the_library_still_files_elsewhere_is_listed_where_the_grid_lists_it()
    {
        var moved = F(Old, Root, "Old");   // the answer lists it under Mine; the library's store still says it is under the root
        var read = PasteRead.From(Mine, [moved], []);
        Assert.Equal(Mine, Assert.Single(read.Folders).ParentId);
    }

    [Fact]
    public void A_folder_links_target_listed_with_the_link_is_not_this_folders()
    {
        var link = I(1, Mine, "link", ItemKind.LinkFolder, link: Old);
        var read = PasteRead.From(Mine, [F(Old, Root, "Old")], [link]);
        Assert.Empty(read.Folders);
        Assert.Equal(2, read.Listed);
    }

    // ---------------- copying what may not be copied ----------------

    private static ItemPermissions NoCopy => new(0, ItemPermissions.Modify, 0, 0, 0, Owner, Owner, Guid.Empty, false, 0, 0);

    [Fact]
    public void A_copied_no_copy_item_can_be_linked_but_not_pasted()
    {
        var r = new Rig();
        r.Grid.Items[r.Outside.Id] = r.Outside with { Permissions = NoCopy };
        r.ReadAll();
        Assert.True(r.Clipboard.Copy(r.Model, [r.Outside.Id]).Done);
        Assert.Equal("inventory.no_copy", r.Clipboard.WhyNotPaste(r.Model, Root));
        Assert.Null(r.Clipboard.WhyNotPasteLink(r.Model, Root));
    }

    [Fact]
    public async Task A_folder_copy_leaves_out_what_may_not_be_copied_and_says_how_many()
    {
        var r = new Rig();
        var held = I(10, Mine, "Held") with { Permissions = NoCopy };
        r.Grid.Item(held);
        r.ReadAll();
        Assert.True(r.Clipboard.Copy(r.Model, [Mine]).Done);
        InventoryPasteIntent? asked = null;
        Assert.True(r.Clipboard.Paste(r.Model, Root, i => { asked = (InventoryPasteIntent)i; return new ActionResult(ActionStatus.Sent, 1, null); }).Done);
        var done = await new PasteSequence(r.Grid, i => PasteSequence.MayCopy(i, Owner, LibOwner), _ => Task.CompletedTask)
            .RunAsync(asked!.Request, asked.PasteKind, asked.DestinationId, asked.Entries, asked.FolderNames);
        Assert.Equal("", done.Reason);
        Assert.Equal(1, done.LeftOut);
        Assert.Single(r.Grid.Origin, o => o.Value == held.Id);
        Assert.Equal(new PasteNotice("inventory.paste.left_out", 1, 1), r.Clipboard.Finished(done));
    }

    [Fact]
    public void A_folders_answer_lists_only_what_lives_in_it()
    {
        var here = I(1, Mine, "Here");
        var read = PasteRead.From(Mine, [], [here, I(2, Root, "Elsewhere")]);
        Assert.Equal(new[] { here }, read.Items);
        Assert.Equal(2, read.Listed);
    }
}
