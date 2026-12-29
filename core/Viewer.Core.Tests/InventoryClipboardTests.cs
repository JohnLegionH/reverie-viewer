// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Inventory;
using Viewer.Shell.Inventory;
using Xunit;
using static Viewer.Core.Tests.InventoryModelTests;

namespace Viewer.Core.Tests;

/// <summary>The inventory clipboard: what may be cut, copied and pasted, what a paste asks for, what a cut looks like until the
/// grid has answered, and whose clipboard it is. Every member builds its own objects, so the class runs in parallel.</summary>
public class InventoryClipboardTests
{
    private static readonly Guid Cof = Guid.Parse("00000000-0000-4000-8000-0000000000c1");
    private static readonly Guid Favorites = Guid.Parse("00000000-0000-4000-8000-0000000000c2");

    private static ItemPermissions Rights(bool copy) =>
        new(0, copy ? ItemPermissions.Copy : ItemPermissions.Modify, 0, 0, 0, Owner, Owner, Guid.Empty, false, 0, 0);

    private sealed class Rig
    {
        public List<ActionIntent> Submitted = new();
        public ActionStatus Answer = ActionStatus.Sent;
        public InventoryModel Model;
        public InventoryClipboard Clipboard = new();
        public InventoryItemData Free = I(1, Mine, "Free") with { Permissions = Rights(true) };
        public InventoryItemData NoCopy = I(2, MineSub, "NoCopy") with { Permissions = Rights(false) };
        public InventoryItemData Shirt = I(3, Clothing, "Shirt", ItemKind.Clothing) with { Permissions = Rights(true) };
        public InventoryItemData InLibrary = I(4, LibObjects, "Box", ItemKind.Object);

        public Rig(Guid? owner = null)
        {
            Model = new InventoryModel((_, _) => { });
            Load(owner ?? Owner);
            Put(Free, NoCopy, Shirt, InLibrary, I(5, Cof, "Shirt", ItemKind.Link, link: Shirt.Id));
        }

        public void Load(Guid owner)
        {
            Model.Apply(new InventorySkeletonReceived(owner, Root, LibOwner, LibRoot,
                new[]
                {
                    F(Root, Guid.Empty, "My Inventory", FolderKind.Root), F(Textures, Root, "Textures", FolderKind.Texture), F(Trash, Root, "Trash", FolderKind.Trash),
                    F(Clothing, Root, "Clothing", FolderKind.Clothing), F(Cof, Root, "Current Outfit", FolderKind.CurrentOutfit),
                    F(Favorites, Root, "Favorites", FolderKind.Favorites), F(Mine, Root, "Mine"), F(MineSub, Mine, "Sub"),
                },
                new[] { F(LibRoot, Guid.Empty, "Library", FolderKind.Root), F(LibObjects, LibRoot, "Objects", FolderKind.Object) }));
        }

        public void Put(params InventoryItemData[] items) =>
            Model.Apply(new InventoryChanged(Array.Empty<InventoryFolderData>(), items, Array.Empty<Guid>(), Array.Empty<Guid>()));

        public ActionResult Submit(ActionIntent intent)
        {
            Submitted.Add(intent);
            return new ActionResult(Answer, 1, null);
        }

        public InventoryPasteIntent Last => Assert.IsType<InventoryPasteIntent>(Submitted[^1]);

        public PasteNotice? Finish(string reason = "", int done = -1)
        {
            var asked = Last;
            var moved = asked.Entries.Select(e => e.Id).Take(done < 0 ? (reason.Length == 0 ? asked.Entries.Count : 0) : done).ToList();
            var finished = new InventoryPasteFinished(asked.Request, asked.PasteKind, asked.DestinationId, moved, asked.Entries.Count, reason, new[] { asked.DestinationId });
            Model.ApplyPaste(finished);
            return Clipboard.Finished(finished);
        }
    }

    // ---------------- what is allowed ----------------

    [Fact]
    public void A_no_copy_item_can_be_cut_but_not_copied()
    {
        var r = new Rig();
        Assert.Equal("inventory.no_copy", InventoryClipboard.WhyNotCopy(r.Model, [r.NoCopy.Id]));
        Assert.Null(InventoryClipboard.WhyNotCut(r.Model, [r.NoCopy.Id]));
        Assert.Equal("inventory.no_copy_inside", InventoryClipboard.WhyNotCopy(r.Model, [Mine]));
        Assert.Null(InventoryClipboard.WhyNotCut(r.Model, [Mine]));
        Assert.False(r.Clipboard.Copy(r.Model, [r.NoCopy.Id]).Done);
        Assert.Empty(r.Clipboard.Ids);
    }

    [Theory]
    [InlineData("00000000-0000-4000-8000-000000000001")]   // My Inventory
    [InlineData("00000000-0000-4000-8000-000000000002")]   // Textures
    [InlineData("00000000-0000-4000-8000-000000000003")]   // Trash
    public void A_system_folder_cannot_be_cut(string folder)
    {
        var r = new Rig();
        Assert.Equal("inventory.protected", InventoryClipboard.WhyNotCut(r.Model, [Guid.Parse(folder)]));
        Assert.False(r.Clipboard.Cut(r.Model, [Guid.Parse(folder)]).Done);
    }

    [Fact]
    public void A_worn_item_its_link_and_a_folder_holding_it_cannot_be_cut()
    {
        var r = new Rig();
        Assert.Equal("inventory.worn", InventoryClipboard.WhyNotCut(r.Model, [r.Shirt.Id]));
        Assert.Equal("inventory.worn", InventoryClipboard.WhyNotCut(r.Model, [r.Model.ChildItems(Cof)[0].Id]));
        r.Put(r.Shirt with { ParentId = MineSub });
        Assert.Equal("inventory.worn", InventoryClipboard.WhyNotCut(r.Model, [Mine]));
        Assert.Equal("inventory.worn", InventoryClipboard.WhyNotCopy(r.Model, [r.Shirt.Id]));
    }

    [Fact]
    public void The_library_is_copied_from_and_never_changed()
    {
        var r = new Rig();
        Assert.Equal("inventory.library", InventoryClipboard.WhyNotCut(r.Model, [r.InLibrary.Id]));
        Assert.True(r.Clipboard.Copy(r.Model, [r.InLibrary.Id]).Done);
        Assert.Null(r.Clipboard.WhyNotPaste(r.Model, Mine));
        Assert.Equal("inventory.library", r.Clipboard.WhyNotPaste(r.Model, LibObjects));
        Assert.Equal("inventory.cannot_link", r.Clipboard.WhyNotPasteLink(r.Model, Mine));
    }

    [Fact]
    public void Nothing_goes_into_the_trash_into_itself_or_into_the_current_outfit()
    {
        var r = new Rig();
        r.Model.Apply(new InventoryChanged(new[] { F(Guid.Parse("00000000-0000-4000-8000-0000000000c3"), Trash, "Old") }, Array.Empty<InventoryItemData>(), Array.Empty<Guid>(), Array.Empty<Guid>()));
        Assert.True(r.Clipboard.Copy(r.Model, [r.Free.Id]).Done);
        Assert.Equal("inventory.into_trash", r.Clipboard.WhyNotPaste(r.Model, Trash));
        Assert.Equal("inventory.into_trash", r.Clipboard.WhyNotPaste(r.Model, Guid.Parse("00000000-0000-4000-8000-0000000000c3")));
        Assert.Equal("inventory.into_trash", r.Clipboard.WhyNotPasteLink(r.Model, Trash));
        Assert.Equal("inventory.cannot_paste_there", r.Clipboard.WhyNotPaste(r.Model, Cof));
        Assert.Equal("inventory.cannot_paste_there", r.Clipboard.WhyNotPaste(r.Model, Favorites));
        r.Put(r.NoCopy with { Permissions = Rights(true) });
        Assert.True(r.Clipboard.Copy(r.Model, [Mine]).Done);
        Assert.Equal("inventory.into_self", r.Clipboard.WhyNotPaste(r.Model, Mine));
        Assert.Equal("inventory.into_own_child", r.Clipboard.WhyNotPaste(r.Model, MineSub));
        Assert.False(r.Clipboard.Paste(r.Model, MineSub, r.Submit).Done);
        Assert.Empty(r.Submitted);
    }

    // ---------------- what a paste asks for ----------------

    [Fact]
    public void Every_selected_row_is_taken_and_a_row_inside_a_selected_folder_goes_with_its_folder()
    {
        var r = new Rig();
        r.Put(r.NoCopy with { Permissions = Rights(true) });
        Assert.True(r.Clipboard.Copy(r.Model, [Mine, r.Free.Id, r.InLibrary.Id]).Done);
        Assert.True(r.Clipboard.Paste(r.Model, Textures, r.Submit).Done);
        Assert.Equal(PasteKind.Copy, r.Last.PasteKind);
        Assert.Equal(Textures, r.Last.DestinationId);
        Assert.Equal(new[] { new PasteEntry(Mine, true), new PasteEntry(r.InLibrary.Id, false) }, r.Last.Entries.ToArray());
        Assert.Equal("Mine", r.Last.FolderNames[Mine]);
    }

    [Fact]
    public void A_paste_at_an_item_goes_into_its_folder_and_a_copied_link_is_pasted_as_a_link()
    {
        var r = new Rig();
        var link = I(6, Mine, "Link", ItemKind.Link, link: r.Free.Id);
        r.Put(link);
        Assert.True(r.Clipboard.Copy(r.Model, [link.Id]).Done);
        Assert.True(r.Clipboard.Paste(r.Model, r.Shirt.Id, r.Submit).Done);
        Assert.Equal(Clothing, r.Last.DestinationId);
        Assert.Equal(new[] { new PasteEntry(r.Free.Id, false, AsLink: true) }, r.Last.Entries.ToArray());
    }

    [Fact]
    public void A_cut_stays_and_shows_as_cut_until_the_grid_confirms_and_then_pasting_again_copies()
    {
        var r = new Rig();
        r.Put(r.NoCopy with { Permissions = Rights(true) });
        Assert.True(r.Clipboard.Cut(r.Model, [Mine]).Done);
        Assert.True(r.Clipboard.IsShownCut(r.Model, Mine));
        Assert.True(r.Clipboard.IsShownCut(r.Model, r.Free.Id));
        Assert.True(r.Clipboard.Paste(r.Model, Textures, r.Submit).Done);
        Assert.Equal(PasteKind.Move, r.Last.PasteKind);
        Assert.True(r.Clipboard.IsPasting);
        Assert.Equal(Root, r.Model.Folder(Mine)!.ParentId);
        Assert.Equal("inventory.pasting", r.Clipboard.WhyNotPaste(r.Model, Clothing));
        Assert.Null(r.Finish());
        Assert.Equal(Textures, r.Model.Folder(Mine)!.ParentId);
        Assert.False(r.Clipboard.IsShownCut(r.Model, Mine));
        Assert.True(r.Clipboard.Paste(r.Model, Clothing, r.Submit).Done);
        Assert.Equal(PasteKind.Copy, r.Last.PasteKind);
    }

    [Fact]
    public void A_paste_the_grid_does_not_confirm_leaves_everything_as_it_was_and_says_so()
    {
        var r = new Rig();
        Assert.True(r.Clipboard.Cut(r.Model, [r.Free.Id]).Done);
        Assert.True(r.Clipboard.Paste(r.Model, Textures, r.Submit).Done);
        var notice = r.Finish("not_confirmed");
        Assert.Equal(new PasteNotice("inventory.paste.not_confirmed", 0, 1), notice);
        Assert.Equal(Mine, r.Model.Item(r.Free.Id)!.ParentId);
        Assert.True(r.Clipboard.IsShownCut(r.Model, r.Free.Id));
        Assert.False(r.Clipboard.IsPasting);
    }

    [Fact]
    public void A_paste_the_viewer_cannot_send_is_refused_and_the_cut_stands()
    {
        var r = new Rig { Answer = ActionStatus.Unavailable };
        Assert.True(r.Clipboard.Cut(r.Model, [r.Free.Id]).Done);
        Assert.False(r.Clipboard.Paste(r.Model, Textures, r.Submit).Done);
        Assert.False(r.Clipboard.IsPasting);
        Assert.True(r.Clipboard.IsCut);
    }

    [Fact]
    public void An_item_worn_after_it_was_cut_is_not_moved()
    {
        var r = new Rig();
        Assert.True(r.Clipboard.Cut(r.Model, [r.Free.Id]).Done);
        r.Put(I(7, Cof, "Free", ItemKind.Link, link: r.Free.Id));
        Assert.Equal("inventory.worn", r.Clipboard.WhyNotPaste(r.Model, Textures));
    }

    [Fact]
    public void Pasting_links_ends_a_pending_cut_and_asks_for_links()
    {
        var r = new Rig();
        Assert.True(r.Clipboard.Cut(r.Model, [r.Free.Id]).Done);
        Assert.True(r.Clipboard.IsCut);
        Assert.True(r.Clipboard.PasteLink(r.Model, Textures, r.Submit).Done);
        Assert.Equal(PasteKind.Link, r.Last.PasteKind);
        Assert.False(r.Clipboard.IsCut);
    }

    // ---------------- whose clipboard ----------------

    [Fact]
    public void The_clipboard_stays_for_the_same_account_and_empties_for_another()
    {
        var r = new Rig();
        Assert.True(r.Clipboard.Cut(r.Model, [r.Free.Id]).Done);
        r.Clipboard.SessionEnded();
        r.Clipboard.Use(new Rig().Model);
        Assert.Single(r.Clipboard.Ids);
        var other = new Rig(Guid.Parse("22222222-2222-3333-4444-555555555555"));
        r.Clipboard.Use(other.Model);
        Assert.Empty(r.Clipboard.Ids);
        Assert.False(r.Clipboard.IsCut);
        Assert.Equal("inventory.nothing_to_paste", r.Clipboard.WhyNotPaste(other.Model, Textures));
    }

    [Fact]
    public void A_late_report_of_an_earlier_session_changes_nothing()
    {
        var r = new Rig();
        Assert.True(r.Clipboard.Cut(r.Model, [r.Free.Id]).Done);
        Assert.True(r.Clipboard.Paste(r.Model, Textures, r.Submit).Done);
        r.Clipboard.SessionEnded();
        Assert.Null(r.Clipboard.Finished(new InventoryPasteFinished(r.Last.Request, PasteKind.Move, Textures, [r.Free.Id], 1, "", [])));
        Assert.True(r.Clipboard.IsCut);
    }
}
