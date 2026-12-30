// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Inventory;

namespace Viewer.Core.Protocol;

/// <summary>A folder as the grid answered for it just now.</summary>
internal sealed record PasteRead(IReadOnlyList<InventoryFolderData> Folders, IReadOnlyList<InventoryItemData> Items)
{
    /// <summary>How many entries the grid's answer listed, those that live elsewhere included.</summary>
    public int Listed { get; init; } = Folders.Count + Items.Count;

    /// <summary>A folder's contents from the grid's answer.</summary>
    public static PasteRead From(Guid folder, IReadOnlyList<InventoryFolderData> folders, IReadOnlyList<InventoryItemData> items)
    {
        // A grid may list a link's target beside the link (stock OpenSim does); it lives elsewhere and is not this folder's.
        // An item says where it lives. A folder's parent comes from the library's store, which keeps the old one after a move,
        // so a folder is left out only when a folder link listed here names it.
        var linked = items.Where(i => i.Kind == ItemKind.LinkFolder && i.LinkedId is not null).Select(i => i.LinkedId!.Value).ToHashSet();
        return new(folders.Where(f => f.ParentId == folder || !linked.Contains(f.Id)).Select(f => f with { ParentId = folder }).ToList(),
            items.Where(i => i.ParentId == folder).ToList())
        {
            Listed = folders.Count + items.Count,
        };
    }
}

/// <summary>The grid-facing steps of a paste, so their order and what a silent grid leads to can be tested without one.
/// Nothing here can remove anything.</summary>
internal interface IPasteOps
{
    /// <summary>The folder's direct contents from the grid; null when it did not answer.</summary>
    Task<PasteRead?> ReadAsync(Guid folder);

    /// <summary>Copies an item into a folder; false when the grid did not confirm it.</summary>
    Task<bool> CopyItemAsync(Guid item, Guid folder);

    /// <summary>Makes a plain folder; <see cref="Guid.Empty"/> when the grid did not confirm it.</summary>
    Task<Guid> CreateFolderAsync(Guid parent, string name);

    /// <summary>Asks for a link in <paramref name="folder"/> to an item or a folder.</summary>
    Task SendLinkAsync(Guid folder, PasteEntry target);

    /// <summary>Asks for an item or a folder to be moved. The grid sends no answer.</summary>
    Task SendMoveAsync(PasteEntry entry, Guid folder);

    /// <summary>The grid has listed a moved entry in its destination.</summary>
    void Confirmed(PasteEntry entry, Guid folder);
}

/// <summary>
/// One paste, entry by entry. A move or a link is believed only once a read of the destination shows it; a copy once the
/// grid answers with it. The first entry the grid does not confirm ends the paste: what was confirmed stays, the rest is
/// where it was. A folder is copied as the official viewer copies one (a new folder, then each thing in it; links are linked
/// again, items that may not be copied are left out), from a read of the source made first.
/// </summary>
internal sealed class PasteSequence
{
    /// <summary>How many times the destination is read for a move or a link before it counts as not confirmed.</summary>
    internal const int Reads = 20;
    /// <summary>The spacing between those reads.</summary>
    internal static readonly TimeSpan ReadSpacing = TimeSpan.FromMilliseconds(500);
    private const int MaxDepth = 32;

    private readonly IPasteOps _grid;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly Func<InventoryItemData, bool> _mayCopy;
    private readonly Action<Exception>? _onError;
    private int _leftOut;   // items a folder copy passed over because they may not be copied

    public PasteSequence(IPasteOps ops, Func<InventoryItemData, bool> mayCopy, Func<TimeSpan, Task>? delay = null, Action<Exception>? onError = null)
    {
        _onError = onError;
        _grid = ops;
        _mayCopy = mayCopy;
        _delay = delay ?? Task.Delay;
    }

    /// <summary>Whether a folder copy takes this item: the Library is there to be copied from; anything else needs the copy right.</summary>
    internal static bool MayCopy(InventoryItemData item, Guid agent, Guid libraryOwner) =>
        item.Permissions is not { } rights || (libraryOwner != Guid.Empty && rights.OwnerId == libraryOwner) || rights.AllowsCopyBy(agent);

    public async Task<InventoryPasteFinished> RunAsync(long request, PasteKind kind, Guid destination, IReadOnlyList<PasteEntry> entries, IReadOnlyDictionary<Guid, string> folderNames)
    {
        var done = new List<Guid>();
        _leftOut = 0;
        var touched = new List<Guid> { destination };
        string reason = "";
        foreach (var entry in entries)
        {
            try
            {
                reason = kind switch
                {
                    PasteKind.Move => await MoveAsync(entry, destination).ConfigureAwait(false),
                    PasteKind.Link => await LinkAsync(entry, destination).ConfigureAwait(false),
                    _ when entry.AsLink => await LinkAsync(entry, destination).ConfigureAwait(false),
                    _ => await CopyAsync(entry, destination, folderNames.GetValueOrDefault(entry.Id, ""), touched).ConfigureAwait(false),
                };
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                _onError?.Invoke(ex);
                reason = "failed";   // what was confirmed before this stays reported
            }
            if (reason.Length > 0)
                break;
            done.Add(entry.Id);
        }
        return new InventoryPasteFinished(request, kind, destination, done, entries.Count, reason, touched, _leftOut);
    }

    private async Task<string> MoveAsync(PasteEntry entry, Guid destination)
    {
        await _grid.SendMoveAsync(entry, destination).ConfigureAwait(false);
        var reason = await Confirm(destination, read => entry.IsFolder ? read.Folders.Any(f => f.Id == entry.Id) : read.Items.Any(i => i.Id == entry.Id)).ConfigureAwait(false);
        if (reason.Length == 0)
            _grid.Confirmed(entry, destination);
        return reason;
    }

    private async Task<string> LinkAsync(PasteEntry entry, Guid destination)
    {
        var before = await _grid.ReadAsync(destination).ConfigureAwait(false);
        if (before is null)
            return "not_confirmed";   // without it a link already there would be taken for the new one
        var had = before.Items.Select(i => i.Id).ToHashSet();
        await _grid.SendLinkAsync(destination, entry).ConfigureAwait(false);
        return await Confirm(destination, read => read.Items.Any(i => i.LinkedId == entry.Id && !had.Contains(i.Id))).ConfigureAwait(false);
    }

    private async Task<string> Confirm(Guid folder, Func<PasteRead, bool> there)
    {
        for (int read = 0, unanswered = 0; read < Reads && unanswered < 3; read++)
        {
            var now = await _grid.ReadAsync(folder).ConfigureAwait(false);
            if (now is not null && there(now))
                return "";
            unanswered = now is null ? unanswered + 1 : 0;   // a grid that does not answer at all is not waited for twenty times over
            await _delay(ReadSpacing).ConfigureAwait(false);
        }
        return "not_confirmed";
    }

    private async Task<string> CopyAsync(PasteEntry entry, Guid destination, string name, List<Guid> touched)
    {
        if (!entry.IsFolder)
            return await _grid.CopyItemAsync(entry.Id, destination).ConfigureAwait(false) ? "" : "not_confirmed";

        // The whole source is read before anything is made, so a copy into a place that turns out to be inside it ends.
        var tree = await ReadTreeAsync(entry.Id, 0).ConfigureAwait(false);
        if (tree is null || tree.Holds(destination))
            return tree is null ? "not_confirmed" : "failed";
        var made = await _grid.CreateFolderAsync(destination, name).ConfigureAwait(false);
        if (made == Guid.Empty)
            return "not_confirmed";
        touched.Add(made);
        return await FillAsync(tree, made, touched).ConfigureAwait(false) ? "" : "incomplete_copy";
    }

    private sealed record Tree(Guid Id, PasteRead Read, IReadOnlyList<(string Name, Tree Sub)> Subfolders)
    {
        public bool Holds(Guid folder) => Id == folder || Subfolders.Any(s => s.Sub.Holds(folder));
    }

    private async Task<Tree?> ReadTreeAsync(Guid folder, int depth)
    {
        if (depth > MaxDepth || await _grid.ReadAsync(folder).ConfigureAwait(false) is not { } read)
            return null;
        var subs = new List<(string, Tree)>();
        foreach (var sub in read.Folders)
        {
            if (await ReadTreeAsync(sub.Id, depth + 1).ConfigureAwait(false) is not { } tree)
                return null;
            subs.Add((sub.Name, tree));
        }
        return new Tree(folder, read, subs);
    }

    private async Task<bool> FillAsync(Tree source, Guid into, List<Guid> touched)
    {
        foreach (var item in source.Read.Items)
        {
            if (item.Kind is ItemKind.Link or ItemKind.LinkFolder)
            {
                if (item.LinkedId is { } target
                    && (await LinkAsync(new PasteEntry(target, item.Kind == ItemKind.LinkFolder), into).ConfigureAwait(false)).Length > 0)
                    return false;
            }
            else if (!_mayCopy(item))
                _leftOut++;
            else if (!await _grid.CopyItemAsync(item.Id, into).ConfigureAwait(false))
                return false;
        }
        foreach (var (name, sub) in source.Subfolders)
        {
            var made = await _grid.CreateFolderAsync(into, name).ConfigureAwait(false);
            if (made == Guid.Empty)
                return false;
            touched.Add(made);
            if (!await FillAsync(sub, made, touched).ConfigureAwait(false))
                return false;
        }
        return true;
    }
}
