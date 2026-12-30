// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Inventory;
using Viewer.Core.Protocol;
using Xunit;
using static Viewer.Core.Tests.InventoryModelTests;

namespace Viewer.Core.Tests;

/// <summary>A grid held in memory that does what a paste asks, refuses it (does nothing, says nothing) or does it late.</summary>
internal sealed partial class PasteGrid : IPasteOps
{
    public readonly Dictionary<Guid, InventoryFolderData> Folders = new();
    public readonly Dictionary<Guid, InventoryItemData> Items = new();
    /// <summary>Which first item each item is a copy of (itself for the first).</summary>
    public readonly Dictionary<Guid, Guid> Origin = new();
    public readonly Dictionary<Guid, int> Copies = new();
    public readonly List<Action> Late = new();
    public readonly List<string> Asked = new();
    /// <summary>What happens to the next change asked for: "do", "refuse" (nothing happens) or "late" (it happens when <see cref="Arrive"/> runs).</summary>
    public Func<string> Next = () => "do";
    private int _made;
    /// <summary>Set to make the grid's side throw when this entry is moved.</summary>
    public Guid Breaks;
    public readonly List<Guid> Moved = new();

    private Guid NewId() => Guid.Parse($"00000000-0000-4000-9000-{++_made:x12}");

    public void Folder(Guid id, Guid parent, string name, FolderKind kind = FolderKind.None) => Folders[id] = F(id, parent, name, kind);

    public void Item(InventoryItemData item)
    {
        Items[item.Id] = item;
        Origin[item.Id] = item.Id;
    }

    public void Arrive()
    {
        foreach (var change in Late.ToList())
        {
            try { change(); }
            catch (KeyNotFoundException) { }   // a grid does nothing with a request about something deleted since
        }
        Late.Clear();
    }

    private bool Apply(string what, Action change)
    {
        Asked.Add(what);
        switch (Next())
        {
            case "do": change(); return true;
            case "late": Late.Add(change); return false;
            default: return false;
        }
    }

    public Task<PasteRead?> ReadAsync(Guid folder) => Task.FromResult(Folders.ContainsKey(folder)
        ? new PasteRead(Folders.Values.Where(f => f.ParentId == folder && f.Id != folder).ToList(), Items.Values.Where(i => i.ParentId == folder).ToList())
        : null);

    public Task<bool> CopyItemAsync(Guid item, Guid folder) => Task.FromResult(Apply($"copy {item} {folder}", () =>
    {
        var id = NewId();
        Items[id] = Items[item] with { Id = id, ParentId = folder };
        Origin[id] = Origin[item];
        Copies[Origin[item]] = Copies.GetValueOrDefault(Origin[item]) + 1;
    }));

    public Task<Guid> CreateFolderAsync(Guid parent, string name)
    {
        var id = NewId();
        return Task.FromResult(Apply("folder", () => Folders[id] = F(id, parent, name)) ? id : Guid.Empty);
    }

    public Task SendLinkAsync(Guid folder, PasteEntry target)
    {
        var id = NewId();
        Apply("link", () => Items[id] = I(0, folder, "link", target.IsFolder ? ItemKind.LinkFolder : ItemKind.Link, link: target.Id) with { Id = id });
        return Task.CompletedTask;
    }

    public void Confirmed(PasteEntry entry, Guid folder) => Moved.Add(entry.Id);

    public Task SendMoveAsync(PasteEntry entry, Guid folder)
    {
        if (entry.Id == Breaks)
            throw new InvalidOperationException("broken");
        // a grid refuses to put a folder into its own contents
        Apply("move", () =>
        {
            if (entry.IsFolder)
            {
                for (var at = folder; Folders.TryGetValue(at, out var up); at = up.ParentId)
                    if (at == entry.Id)
                        return;
                Folders[entry.Id] = Folders[entry.Id] with { ParentId = folder };
            }
            else
                Items[entry.Id] = Items[entry.Id] with { ParentId = folder };
        });
        return Task.CompletedTask;
    }
}

/// <summary>The order a paste runs in and what a grid that refuses or answers late leads to. Every member builds its own grid and
/// the waits are replaced, so the class runs in parallel and takes no time.</summary>
public class InventoryPasteSequenceTests
{
    private static PasteGrid Grid()
    {
        var g = new PasteGrid();
        g.Folder(Root, Guid.Empty, "My Inventory", FolderKind.Root);
        g.Folder(Mine, Root, "Mine");
        g.Folder(MineSub, Mine, "Sub");
        g.Folder(Textures, Root, "Textures", FolderKind.Texture);
        g.Item(I(1, Mine, "One"));
        g.Item(I(2, MineSub, "Two"));
        g.Item(I(3, MineSub, "Link", ItemKind.Link, link: I(1, Mine, "One").Id));
        return g;
    }

    private static Task<InventoryPasteFinished> Run(PasteGrid g, PasteKind kind, Guid into, params PasteEntry[] entries) =>
        new PasteSequence(g, _ => true, _ => Task.CompletedTask).RunAsync(9, kind, into, entries, new Dictionary<Guid, string> { [Mine] = "Mine" });

    private static readonly PasteEntry One = new(I(1, Mine, "One").Id, false);

    [Fact]
    public async Task A_move_is_confirmed_by_reading_the_destination()
    {
        var g = Grid();
        var done = await Run(g, PasteKind.Move, Textures, One, new PasteEntry(MineSub, true));
        Assert.Equal("", done.Reason);
        Assert.Equal(new[] { One.Id, MineSub }, done.Done.ToArray());
        Assert.Equal(Textures, g.Items[One.Id].ParentId);
        Assert.Equal(Textures, g.Folders[MineSub].ParentId);
        Assert.Equal(9, done.Request);
        Assert.Equal(new[] { One.Id, MineSub }, g.Moved.ToArray());
    }

    [Theory]
    [InlineData("refuse")]
    [InlineData("late")]
    public async Task A_move_the_grid_does_not_confirm_is_reported_and_the_rest_is_not_sent(string what)
    {
        var g = Grid();
        g.Next = () => what;
        var done = await Run(g, PasteKind.Move, Textures, One, new PasteEntry(MineSub, true));
        Assert.Equal("not_confirmed", done.Reason);
        Assert.Empty(done.Done);
        Assert.Equal(2, done.Asked);
        Assert.Equal(new[] { "move" }, g.Asked.ToArray());
        Assert.Equal(Mine, g.Items[One.Id].ParentId);
        Assert.Contains(Textures, done.Touched);
    }

    [Fact]
    public async Task A_folder_is_copied_with_everything_in_it_and_its_links_linked_again()
    {
        var g = Grid();
        var done = await Run(g, PasteKind.Copy, Textures, new PasteEntry(Mine, true));
        Assert.Equal("", done.Reason);
        var copy = Assert.Single(g.Folders.Values, f => f.ParentId == Textures);
        Assert.Equal("Mine", copy.Name);
        var sub = Assert.Single(g.Folders.Values, f => f.ParentId == copy.Id);
        Assert.Equal("Sub", sub.Name);
        Assert.Equal("One", Assert.Single(g.Items.Values, i => i.ParentId == copy.Id).Name);
        Assert.Equal(2, g.Items.Values.Count(i => i.ParentId == sub.Id));
        Assert.Single(g.Items.Values, i => i.ParentId == sub.Id && i.LinkedId == One.Id);
        Assert.Equal(Mine, g.Folders[MineSub].ParentId);
        Assert.Contains(copy.Id, done.Touched);
    }

    [Fact]
    public async Task A_folder_copy_the_grid_stops_answering_is_reported_as_not_complete()
    {
        var g = Grid();
        int step = 0;
        g.Next = () => step++ == 0 ? "do" : "refuse";
        var done = await Run(g, PasteKind.Copy, Textures, new PasteEntry(Mine, true));
        Assert.Equal("incomplete_copy", done.Reason);
        Assert.Empty(done.Done);
        Assert.Equal(Mine, g.Items[One.Id].ParentId);
    }

    [Fact]
    public async Task A_step_that_throws_partway_keeps_what_was_already_confirmed()
    {
        var g = Grid();
        g.Breaks = MineSub;
        var done = await Run(g, PasteKind.Move, Textures, One, new PasteEntry(MineSub, true));
        Assert.Equal("failed", done.Reason);
        Assert.Equal(new[] { One.Id }, done.Done.ToArray());
        Assert.Equal(2, done.Asked);
    }

    [Fact]
    public void A_folder_copy_takes_library_items_whatever_their_rights_say()
    {
        var library = Guid.Parse("00000000-0000-4000-8000-0000000000f1");
        var item = I(4, Mine, "Theirs") with { Permissions = new ItemPermissions(0, 0, 0, 0, 0, library, library, Guid.Empty, false, 0, 0) };
        Assert.True(PasteSequence.MayCopy(item, Owner, library));
        Assert.False(PasteSequence.MayCopy(item, Owner, Guid.Empty));
    }

    [Fact]
    public async Task A_link_is_confirmed_only_by_a_new_link()
    {
        var g = Grid();
        Assert.Equal("", (await Run(g, PasteKind.Link, MineSub, new PasteEntry(Textures, true))).Reason);
        g.Next = () => "refuse";
        // Sub already holds a link to One: that one must not count
        Assert.Equal("not_confirmed", (await Run(g, PasteKind.Link, MineSub, One)).Reason);
    }
}
