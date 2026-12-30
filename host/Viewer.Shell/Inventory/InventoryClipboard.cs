// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Inventory;

namespace Viewer.Shell.Inventory;

/// <summary>What became of a clipboard key or menu entry: done, or refused with a string-table suffix.</summary>
public sealed record ClipboardResult(bool Done, string? Code);

/// <summary>What to tell the user when a paste has ended: null for a paste that went through.</summary>
public sealed record PasteNotice(string Key, int Done, int Asked);

/// <summary>
/// The inventory window's cut, copy and paste. Copy and cut only remember ids; nothing moves until a paste, and a cut entry
/// stays where it is (shown as cut) until the grid has confirmed the paste. The rules follow the official viewer's inventory
/// menu (llinventorybridge.cpp and llinventoryfunctions.cpp): worn items and system folders are not cut, what may not be
/// copied is only ever linked or left out, the Library is only read, and nothing goes into the Trash or into itself. The clipboard belongs to
/// one account. Used from the interface thread only.
/// </summary>
public sealed class InventoryClipboard
{
    private Guid _owner;
    private List<Guid> _ids = new();
    private long _nextRequest;
    private long _pending;      // the request on its way; 0 for none
    private int _stamp;         // moves on with each copy or cut, so a late answer does not touch a newer clipboard
    private int _pendingStamp;

    public bool IsCut { get; private set; }
    public IReadOnlyList<Guid> Ids => _ids;
    public bool IsPasting => _pending != 0;
    /// <summary>Moves on whenever what is shown as cut may have changed.</summary>
    public int Revision { get; private set; }

    /// <summary>Empties the clipboard when the inventory shown is another account's.</summary>
    public void Use(InventoryModel? model)
    {
        if (model is null || model.OwnerId == Guid.Empty || model.OwnerId == _owner)
            return;
        _owner = model.OwnerId;
        _ids = new List<Guid>();
        IsCut = false;
        _pending = 0;
        _stamp++;
        Revision++;
    }

    /// <summary>The session ended: a paste still on its way will not be reported.</summary>
    public void SessionEnded()
    {
        _pending = 0;
        Revision++;
    }

    /// <summary>Drops entries that no longer exist.</summary>
    public void Forget(IReadOnlyCollection<Guid> gone)
    {
        if (_ids.RemoveAll(gone.Contains) == 0)
            return;
        _stamp++;
        Revision++;
    }

    /// <summary>Whether the row is shown as cut: a cut entry, or anything inside a cut folder.</summary>
    public bool IsShownCut(InventoryModel model, Guid id)
    {
        if (!IsCut || model.OwnerId != _owner)
            return false;
        return _ids.Any(cut => cut == id || model.IsDescendantOf(id, cut));
    }

    // ---------------- the rules ----------------

    private static IReadOnlyList<Guid> Outermost(InventoryModel model, IReadOnlyList<Guid> ids) =>
        ids.Where(id => id != Guid.Empty).Distinct().Where(id => !ids.Any(other => other != id && model.IsDescendantOf(id, other))).ToList();

    private static bool Under(InventoryModel m, Guid id, FolderKind kind) =>
        m.FolderOfKind(kind) is var folder && folder != Guid.Empty && m.IsDescendantOf(id, folder);

    // any link the current outfit folder is known to hold counts, also before the folder has been read through
    private static bool Linked(InventoryModel m, Guid id) =>
        m.FolderOfKind(FolderKind.CurrentOutfit) is var cof && cof != Guid.Empty && m.ChildItems(cof).Any(i => i.LinkedId == id);

    internal static bool Worn(InventoryModel m, Guid id) =>
        Linked(m, id) || (m.Item(id)?.LinkedId is { } target && Linked(m, target)) || Under(m, id, FolderKind.CurrentOutfit);

    internal static IEnumerable<Guid> Below(InventoryModel m, Guid folder)
    {
        var stack = new Stack<Guid>();
        stack.Push(folder);
        int guard = 0;
        while (stack.Count > 0 && guard++ < 100_000)
        {
            var at = stack.Pop();
            foreach (var item in m.ChildItems(at))
                yield return item.Id;
            foreach (var sub in m.ChildFolders(at))
            {
                stack.Push(sub.Id);
                yield return sub.Id;
            }
        }
    }

    private static bool NoCopy(InventoryModel m, InventoryItemData item) =>
        item.Kind is not (ItemKind.Link or ItemKind.LinkFolder) && !m.IsInLibrary(item.Id) && item.Permissions is { } p && !p.AllowsCopyBy(m.OwnerId);

    public static string? WhyNotCopy(InventoryModel m, IReadOnlyList<Guid> ids)
    {
        var roots = Outermost(m, ids);
        if (roots.Count == 0)
            return "inventory.unknown";
        foreach (var id in roots)
        {
            if (m.Folder(id) is { } folder)
            {
                if (id == m.RootId || id == m.LibraryRootId || folder.Kind is FolderKind.Trash or FolderKind.CurrentOutfit)
                    return "inventory.cannot_copy";
            }
            else if (m.Item(id) is { } item)
            {
                if (!m.IsInLibrary(id) && Linked(m, item.LinkedId ?? id))
                    return "inventory.worn";
            }
            else
                return "inventory.unknown";
        }
        return null;
    }

    public static string? WhyNotCut(InventoryModel m, IReadOnlyList<Guid> ids)
    {
        var roots = Outermost(m, ids);
        if (roots.Count == 0)
            return "inventory.unknown";
        foreach (var id in roots)
        {
            bool folder = m.Folder(id) is not null;
            if (!folder && m.Item(id) is null)
                return "inventory.unknown";
            if (m.IsInLibrary(id))
                return "inventory.library";
            if (folder)
            {
                if (m.IsSystemFolder(id) || m.Folder(id)!.Kind == FolderKind.Other)
                    return "inventory.protected";
                foreach (var sub in Below(m, id))
                {
                    if (m.Folder(sub) is not null && m.IsSystemFolder(sub))
                        return "inventory.protected_inside";
                    if (m.Item(sub) is not null && Worn(m, sub))
                        return "inventory.worn";
                }
                if (Under(m, id, FolderKind.CurrentOutfit))
                    return "inventory.worn";
            }
            else if (Worn(m, id))
                return "inventory.worn";
        }
        return null;
    }

    /// <summary>The folder a paste at this row goes into: a folder row itself, an item row's folder.</summary>
    public static Guid DestinationFor(InventoryModel m, Guid row) =>
        m.Folder(row) is not null ? row : m.Item(row)?.ParentId ?? Guid.Empty;

    private static string? WhyNotInto(InventoryModel m, Guid destination)
    {
        if (m.Folder(destination) is not { } folder)
            return "inventory.unknown";
        if (m.IsInLibrary(destination))
            return "inventory.library";
        var trash = m.FolderOfKind(FolderKind.Trash);
        if (trash != Guid.Empty && (destination == trash || m.IsDescendantOf(destination, trash)))
            return "inventory.into_trash";
        if (folder.Kind is FolderKind.LostAndFound or FolderKind.MarketplaceStock or FolderKind.CurrentOutfit || Under(m, destination, FolderKind.CurrentOutfit))
            return "inventory.cannot_paste_there";
        return null;
    }

    /// <summary>Why the clipboard cannot be pasted at this row, or null.</summary>
    public string? WhyNotPaste(InventoryModel m, Guid row)
    {
        Use(m);
        if (_ids.Count == 0)
            return "inventory.nothing_to_paste";
        if (IsPasting)
            return "inventory.pasting";
        var destination = DestinationFor(m, row);
        if (WhyNotInto(m, destination) is { } why)
            return why;
        // a no-copy item may be on the clipboard, for Paste As Link; a plain paste would duplicate it
        if (!IsCut && Outermost(m, _ids).Any(id => m.Item(id) is { } item && NoCopy(m, item)))
            return "inventory.no_copy";
        if ((IsCut ? WhyNotCut(m, _ids) : WhyNotCopy(m, _ids)) is { } gone)
            return gone;
        bool favorites = m.Folder(destination)!.Kind == FolderKind.Favorites;
        foreach (var id in Outermost(m, _ids))
        {
            bool folder = m.Folder(id) is not null;
            if (folder && id == destination)
                return "inventory.into_self";
            if (folder && m.IsDescendantOf(destination, id))
                return "inventory.into_own_child";
            if (favorites && (folder || m.Item(id)!.Kind != ItemKind.Landmark))
                return "inventory.cannot_paste_there";
            if (IsCut && (m.Item(id)?.ParentId ?? m.Folder(id)!.ParentId) == destination)
                return "inventory.same_parent";
        }
        return null;
    }

    /// <summary>Why links to the clipboard's entries cannot be made at this row, or null.</summary>
    public string? WhyNotPasteLink(InventoryModel m, Guid row)
    {
        Use(m);
        if (_ids.Count == 0)
            return "inventory.nothing_to_paste";
        if (IsPasting)
            return "inventory.pasting";
        var destination = DestinationFor(m, row);
        if (WhyNotInto(m, destination) is { } why)
            return why;
        if (m.Folder(destination)!.Kind == FolderKind.Favorites)
            return "inventory.cannot_paste_there";
        foreach (var id in Outermost(m, _ids))
        {
            if (m.Folder(id) is { } folder)
            {
                if (m.IsSystemFolder(id) || folder.Kind == FolderKind.Other || m.IsInLibrary(id))
                    return "inventory.cannot_link";
                if (id == destination)
                    return "inventory.into_self";
                if (m.IsDescendantOf(destination, id))
                    return "inventory.into_own_child";
            }
            else if (m.Item(id) is not { } item || m.IsInLibrary(id))
                return "inventory.cannot_link";
            else if (item.Kind is ItemKind.Link or ItemKind.LinkFolder && item.LinkedId is null)
                return "inventory.cannot_link";
        }
        return null;
    }

    // ---------------- the changes ----------------

    public ClipboardResult Copy(InventoryModel m, IReadOnlyList<Guid> ids) => Take(m, ids, cut: false, WhyNotCopy(m, ids));

    public ClipboardResult Cut(InventoryModel m, IReadOnlyList<Guid> ids) => Take(m, ids, cut: true, WhyNotCut(m, ids));

    private ClipboardResult Take(InventoryModel m, IReadOnlyList<Guid> ids, bool cut, string? why)
    {
        Use(m);
        if (why is not null)
            return new ClipboardResult(false, why);
        _ids = Outermost(m, ids).ToList();
        IsCut = cut;
        _stamp++;
        Revision++;
        return new ClipboardResult(true, null);
    }

    public ClipboardResult Paste(InventoryModel m, Guid row, Func<ActionIntent, ActionResult> submit) =>
        WhyNotPaste(m, row) is { } why
            ? new ClipboardResult(false, why)
            : Send(m, IsCut ? PasteKind.Move : PasteKind.Copy, row, submit);

    public ClipboardResult PasteLink(InventoryModel m, Guid row, Func<ActionIntent, ActionResult> submit)
    {
        if (WhyNotPasteLink(m, row) is { } why)
            return new ClipboardResult(false, why);
        var result = Send(m, PasteKind.Link, row, submit);
        if (result.Done && IsCut)
        {
            IsCut = false;   // as the official viewer does: pasting links ends a pending cut, and nothing moves
            Revision++;
        }
        return result;
    }

    private ClipboardResult Send(InventoryModel m, PasteKind kind, Guid row, Func<ActionIntent, ActionResult> submit)
    {
        var entries = new List<PasteEntry>();
        var names = new Dictionary<Guid, string>();
        foreach (var id in Outermost(m, _ids))
        {
            if (m.Folder(id) is { } folder)
            {
                entries.Add(new PasteEntry(id, true));
                names[id] = folder.Name;
            }
            else
            {
                // a link on the clipboard is pasted as a new link to what it points at
                var item = m.Item(id)!;
                if (item.Kind is ItemKind.Link or ItemKind.LinkFolder && kind != PasteKind.Move && item.LinkedId is { } target)
                    entries.Add(new PasteEntry(target, item.Kind == ItemKind.LinkFolder, AsLink: true));
                else
                    entries.Add(new PasteEntry(id, false));
            }
        }
        long request = ++_nextRequest;
        var intent = new InventoryPasteIntent(request, kind, DestinationFor(m, row), entries, names);
        _pending = request;
        _pendingStamp = _stamp;
        var result = submit(intent);
        if (result.Status is not (ActionStatus.Sent or ActionStatus.OutcomeUnknown))
        {
            _pending = 0;
            return new ClipboardResult(false, result.Code ?? result.Status.ToString());
        }
        return new ClipboardResult(true, null);
    }

    /// <summary>The grid's side of a paste is over. Returns what to say, or null when everything went through.</summary>
    public PasteNotice? Finished(InventoryPasteFinished done)
    {
        if (done.Request != _pending)
            return null;
        _pending = 0;
        Revision++;
        if (IsCut && done.Kind == PasteKind.Move && _stamp == _pendingStamp)
        {
            if (done.Reason.Length == 0)
                IsCut = false;   // moved: pasting again makes copies, as in the official viewer
            else
                _ids = _ids.Where(id => !done.Done.Contains(id)).ToList();   // the rest stays cut, where it was
        }
        if (done.Reason.Length > 0)
            return new PasteNotice("inventory.paste." + done.Reason, done.Done.Count, done.Asked);
        return done.LeftOut > 0 ? new PasteNotice("inventory.paste.left_out", done.LeftOut, done.Asked) : null;
    }
}
