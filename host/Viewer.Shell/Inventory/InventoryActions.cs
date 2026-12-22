// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Inventory;

namespace Viewer.Shell.Inventory;

/// <summary>
/// What a drag in the inventory tree carries: every selected row when the row the drag started on is one of them (Ctrl and
/// Shift add rows to the selection, as in the official inventory), otherwise just that row. The ids travel as one text.
/// </summary>
public static class InventoryDragSet
{
    public static IReadOnlyList<Guid> For(Guid dragged, IReadOnlyList<Guid> selected)
    {
        if (dragged == Guid.Empty)
            return Array.Empty<Guid>();
        return selected.Contains(dragged) ? selected.Where(id => id != Guid.Empty).Distinct().ToList() : new[] { dragged };
    }

    public static string Encode(IReadOnlyList<Guid> ids) => string.Join(",", ids);

    public static IReadOnlyList<Guid> Decode(string? text)
    {
        if (string.IsNullOrEmpty(text))
            return Array.Empty<Guid>();
        var ids = new List<Guid>();
        foreach (var part in text.Split(','))
            if (Guid.TryParse(part, out var id) && id != Guid.Empty && !ids.Contains(id))
                ids.Add(id);
        return ids;
    }
}

/// <summary>What became of a request to change the inventory: refused here (nothing submitted), or submitted to the pipeline.</summary>
/// <param name="Code">The refusal's code (a string-table suffix) when refused; the pipeline's code otherwise (may be null).</param>
public sealed record InventoryActionResult(bool Submitted, string? Code, ActionResult? Pipeline);

/// <summary>
/// The folder actions of the inventory window: new folder, rename, move (drag and drop) and move to Trash. Each is checked
/// against the rules the official viewer applies before it is offered (system folders are never renamed, moved or trashed;
/// nothing goes into or out of the Library; a folder does not go into itself or its own contents; Lost And Found and Stock
/// folders take no drops; Favorites takes landmarks only), then submitted through the action pipeline. A move is shown at once
/// and not read back, as the official viewer does; a new folder or a rename reads its folder again so the grid's answer settles it. Nothing here purges or empties the Trash.
/// </summary>
public sealed class InventoryActions
{
    private readonly InventoryModel _model;
    private readonly Func<ActionIntent, ActionResult> _submit;

    public InventoryActions(InventoryModel model, Func<ActionIntent, ActionResult> submit)
    {
        _model = model;
        _submit = submit;
    }

    // ---------------- the rules ----------------

    /// <summary>The folder a new folder would go in: the selection if a folder, an item's folder, or My Inventory.</summary>
    private Guid ParentFor(Guid selected) =>
        selected == Guid.Empty ? _model.RootId : _model.Folder(selected) is not null ? selected : _model.Item(selected)?.ParentId ?? Guid.Empty;

    public string? WhyNotCreate(Guid selected)
    {
        var parent = ParentFor(selected);
        if (parent == Guid.Empty || _model.Folder(parent) is null)
            return "inventory.unknown";
        return _model.IsInLibrary(parent) ? "inventory.library" : null;
    }

    public string? WhyNotRename(Guid id)
    {
        var folder = _model.Folder(id);
        var item = folder is null ? _model.Item(id) : null;
        if (folder is null && item is null)
            return "inventory.unknown";
        if (_model.IsInLibrary(id))
            return "inventory.library";
        if (folder is not null)
            return _model.IsSystemFolder(id) || folder.Kind == FolderKind.Other ? "inventory.protected" : null;
        if (item!.Kind == ItemKind.CallingCard)
            return "inventory.not_renameable";
        // LLItemBridge::isItemRenameable: only an item the agent may modify (a link is the agent's own, whatever it points to)
        if (item.Permissions is { } rights && item.Kind is not (ItemKind.Link or ItemKind.LinkFolder) && !rights.AllowsModifyBy(_model.OwnerId))
            return "inventory.no_modify";
        return null;
    }

    public string? WhyNotMove(Guid id, Guid newParent)
    {
        var folder = _model.Folder(id);
        var item = folder is null ? _model.Item(id) : null;
        if (folder is null && item is null)
            return "inventory.unknown";
        var dest = _model.Folder(newParent);
        if (dest is null)
            return _model.Item(newParent) is not null ? "inventory.bad_destination" : "inventory.unknown";
        if (_model.IsInLibrary(id) || _model.IsInLibrary(newParent))
            return "inventory.library";
        if (dest.Kind is FolderKind.LostAndFound or FolderKind.MarketplaceStock)
            return "inventory.bad_destination";
        if (folder is not null)
        {
            if (id == newParent)
                return "inventory.into_self";
            if (_model.IsSystemFolder(id))
                return "inventory.protected";
            if (_model.IsDescendantOf(newParent, id))
                return "inventory.into_own_child";
            if (folder.ParentId == newParent)
                return "inventory.same_parent";
            if (dest.Kind == FolderKind.Favorites)
                return "inventory.bad_destination";
            return HasSystemFolderInside(id) ? "inventory.protected_inside" : null;
        }
        if (item!.ParentId == newParent)
            return "inventory.same_parent";
        if (dest.Kind == FolderKind.Favorites && item.Kind != ItemKind.Landmark)
            return "inventory.bad_destination";
        return null;
    }

    public string? WhyNotTrash(Guid id)
    {
        var folder = _model.Folder(id);
        var item = folder is null ? _model.Item(id) : null;
        if (folder is null && item is null)
            return "inventory.unknown";
        if (_model.IsInLibrary(id))
            return "inventory.library";
        if (folder is not null && (_model.IsSystemFolder(id) || folder.Kind == FolderKind.Other))
            return "inventory.protected";
        // a worn item stays where it is until it is taken off, and nothing in the current outfit folder is deleted by hand
        if (item is not null && (OutfitPlanner.IsWorn(_model, id) || _model.IsDescendantOf(id, _model.FolderOfKind(FolderKind.CurrentOutfit))))
            return "inventory.worn";
        var trash = _model.FolderOfKind(FolderKind.Trash);
        if (trash == Guid.Empty)
            return "inventory.no_trash";
        if (_model.IsDescendantOf(id, trash))
            return "inventory.already_trash";
        return folder is not null && HasSystemFolderInside(id) ? "inventory.protected_inside" : null;
    }

    /// <summary>True when any folder known below <paramref name="id"/> is a system folder.</summary>
    private bool HasSystemFolderInside(Guid id)
    {
        var stack = new Stack<Guid>();
        stack.Push(id);
        int guard = 0;
        while (stack.Count > 0 && guard++ < 100_000)
            foreach (var sub in _model.ChildFolders(stack.Pop()))
            {
                if (_model.IsSystemFolder(sub.Id))
                    return true;
                stack.Push(sub.Id);
            }
        return false;
    }

    // ---------------- the changes ----------------

    /// <summary>Saves an item's properties.</summary>
    /// <remarks>The whole item is rebuilt from the one the model holds (<see cref="ItemEdit.Apply"/>); with nothing to change nothing is
    /// sent. A sent change is shown at once and the folder is not read again, as a read can be answered before the grid applied it.</remarks>
    public InventoryActionResult SaveProperties(Guid id, ItemEditRequest wanted)
    {
        if (_model.Item(id) is not { } item)
            return Refused("inventory.unknown");
        var changed = ItemEdit.Apply(_model, item, wanted);
        if (changed == item)
            return new InventoryActionResult(false, null, null);
        var result = _submit(new InventoryItemUpdateIntent(changed));
        bool sent = result.Status is ActionStatus.Sent or ActionStatus.OutcomeUnknown;
        if (sent)
            _model.Apply(new InventoryChanged([], [changed], [], []));
        return new InventoryActionResult(sent, result.Code ?? (result.Issues is { Count: > 0 } issues ? issues[0].Code : null), result);
    }

    private static InventoryActionResult Refused(string code) => new(false, code, null);

    public InventoryActionResult NewFolder(Guid selected, string name)
    {
        if (WhyNotCreate(selected) is { } why)
            return Refused(why);
        var parent = ParentFor(selected);
        return Run(new InventoryFolderCreateIntent(parent, name), parent);
    }

    public InventoryActionResult Rename(Guid id, string newName)
    {
        if (WhyNotRename(id) is { } why)
            return Refused(why);
        if (_model.Folder(id) is { } f)
            return Run(new InventoryFolderRenameIntent(id, f.ParentId, (int)f.Kind, newName), f.ParentId);
        var item = _model.Item(id)!;
        // the official viewer renames an item by updating the whole item; an item whose rights the grid did not describe goes by a move that names it
        return item.Permissions is not null
            ? Run(new InventoryItemUpdateIntent(item with { Name = newName }), item.ParentId)
            : Run(new InventoryMoveIntent(id, item.ParentId, newName), item.ParentId);
    }

    /// <summary>Renames a folder and shows the new name at once without reading the parent again, for a caller whose next change
    /// is built from the name: a read sent straight after the rename can be answered before the grid has applied it.</summary>
    public InventoryActionResult RenameFolderShown(Guid id, string newName)
    {
        if (WhyNotRename(id) is { } why)
            return Refused(why);
        if (_model.Folder(id) is not { } folder)
            return Refused("inventory.not_found");
        var intent = new InventoryFolderRenameIntent(id, folder.ParentId, (int)folder.Kind, newName);
        var result = _submit(intent);
        bool sent = result.Status is ActionStatus.Sent or ActionStatus.OutcomeUnknown;
        if (sent)
            _model.ShowLocally(new InventoryChanged([folder with { Name = newName.Replace('|', ' ').Trim() }], [], [], []));
        return new InventoryActionResult(sent, result.Code ?? (result.Issues is { Count: > 0 } issues ? issues[0].Code : null), result);
    }

    public InventoryActionResult Move(Guid id, Guid newParent)
    {
        if (WhyNotMove(id, newParent) is { } why)
            return Refused(why);
        return _model.Folder(id) is not null
            ? RunMove(new InventoryFolderMoveIntent(id, newParent), id, newParent)
            : RunMove(new InventoryMoveIntent(id, newParent), id, newParent);
    }

    /// <summary>Moves several items or folders into one folder: each is checked and sent on its own, as the official viewer
    /// sends one move per item, so one the rules refuse stays where it is and the others still move.</summary>
    public IReadOnlyList<InventoryActionResult> MoveMany(IReadOnlyList<Guid> ids, Guid newParent) =>
        ids.Distinct().Select(id => Move(id, newParent)).ToList();

    /// <summary>Moves to the Trash folder (it never purges). Asks for the user's confirmation first: <paramref name="confirmed"/>.</summary>
    public InventoryActionResult Trash(Guid id, bool confirmed)
    {
        if (WhyNotTrash(id) is { } why)
            return Refused(why);
        if (!confirmed)
            return Refused("inventory.not_confirmed");
        var trash = _model.FolderOfKind(FolderKind.Trash);
        return _model.Folder(id) is not null
            ? RunMove(new InventoryFolderTrashIntent(id, trash, true), id, trash)
            : RunMove(new InventoryTrashIntent(id, trash, true), id, trash);
    }

    /// <summary>Submits a move (a drop or a move to Trash); when it was sent (or may have been), the move is shown at once and
    /// neither folder is read again, as the official viewer does (LLInventoryModel::changeItemParent). A read straight after
    /// the move can be answered before the grid has applied it, and would put the item back on screen.</summary>
    private InventoryActionResult RunMove(ActionIntent intent, Guid id, Guid newParent)
    {
        var result = _submit(intent);
        bool sent = result.Status is ActionStatus.Sent or ActionStatus.OutcomeUnknown;
        if (sent)
            _model.MoveLocally(id, newParent);
        return new InventoryActionResult(sent, result.Code ?? (result.Issues is { Count: > 0 } issues ? issues[0].Code : null), result);
    }

    /// <summary>Submits one intent; when it was sent (or may have been), the folders it touches are read again.</summary>
    private InventoryActionResult Run(ActionIntent intent, params Guid[] touched)
    {
        var result = _submit(intent);
        bool sent = result.Status is ActionStatus.Sent or ActionStatus.OutcomeUnknown;
        if (sent)
            foreach (var folder in touched.Distinct())
                if (_model.LoadState(folder) is FolderLoad.Loaded or FolderLoad.Loading)
                    _model.Invalidate(folder);
        return new InventoryActionResult(sent, result.Code ?? (result.Issues is { Count: > 0 } issues ? issues[0].Code : null), result);
    }
}
