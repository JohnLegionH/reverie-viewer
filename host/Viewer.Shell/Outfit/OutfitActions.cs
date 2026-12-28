// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Inventory;

namespace Viewer.Shell.Outfit;

/// <summary>What became of a request to change what is worn: refused here (nothing submitted), or submitted to the pipeline.</summary>
/// <param name="Code">The refusal's code (a string-table suffix after <c>outfit.notice.</c>) when refused; the pipeline's code otherwise (may be null).</param>
public sealed record OutfitActionResult(bool Submitted, string? Code);

/// <summary>
/// The wear, add, take off, attach, wear-outfit and save-outfit actions of the inventory and outfit windows. Each is planned
/// from the inventory by <see cref="OutfitPlanner"/> (which holds the official viewer's rules), refused with a reason when it
/// breaks one, and otherwise submitted through the action pipeline. When a change is sent, the current outfit folder is read
/// again so the grid's answer settles what is worn.
/// </summary>
public sealed class OutfitActions
{
    private readonly InventoryModel _model;
    private readonly Func<ActionIntent, ActionResult> _submit;

    private readonly Func<IReadOnlySet<Guid>>? _attached;

    /// <summary>Whether a worn object may be taken off now (restraints may lock one); null: every one may.</summary>
    private readonly Func<Guid, bool>? _canDetach;

    /// <summary>Whether an object the outfit links to may only be late (<c>ViewerSession.StillArriving</c>); null: none is.</summary>
    private readonly Func<Guid, bool>? _stillArriving;

    public OutfitActions(InventoryModel model, Func<ActionIntent, ActionResult> submit, Func<IReadOnlySet<Guid>>? attached = null, Func<Guid, bool>? canDetach = null,
        Func<Guid, bool>? stillArriving = null)
    {
        _model = model;
        _submit = submit;
        _attached = attached;
        _canDetach = canDetach;
        _stillArriving = stillArriving;
    }

    private bool Unlocked(Guid id) => _canDetach?.Invoke(id) ?? true;

    /// <summary>Worn now: an object is when it is on the avatar (when the window can tell); anything else when the current outfit links
    /// to it.</summary>
    public bool IsWorn(Guid itemId) => _model.Item(itemId) is { Kind: ItemKind.Object } ? IsWornNow(itemId)
        : OutfitPlanner.IsWorn(_model, itemId) || Attached().Contains(itemId);

    private IReadOnlySet<Guid> Attached() => _attached?.Invoke() ?? new HashSet<Guid>();

    /// <summary>An object the current outfit links to that is not on the avatar and has had its time to arrive.</summary>
    public bool IsMissing(Guid itemId) =>
        _model.Item(itemId) is { Kind: ItemKind.Object } && OutfitPlanner.IsWorn(_model, itemId) && !IsWornNow(itemId)
        && !(_stillArriving?.Invoke(itemId) ?? false);

    // ---------------- what the menus offer ----------------

    public bool CanWear(Guid id) => OutfitPlanner.Wear(_model, id, add: false, Known()).Ok;

    /// <summary>Add stacks a clothing layer or an object; a body part has no layers, so it is not offered (the official viewer's rule).</summary>
    public bool CanAdd(Guid id)
    {
        var item = _model.Item(id);
        if (item?.LinkedId is { } t && item.Kind == ItemKind.Link)
            item = _model.Item(t);
        return item is { Kind: not ItemKind.Bodypart } && OutfitPlanner.Wear(_model, id, add: true, Known()).Ok;
    }

    public bool CanTakeOff(Guid id) => OutfitPlanner.TakeOff(_model, id).Ok;

    public bool CanAttach(Guid id) => OutfitPlanner.Attach(_model, id, 0, add: false, Known()).Ok;

    public bool CanWearOutfit(Guid folderId) => OutfitPlanner.WearOutfit(_model, folderId, Known()).Ok;

    /// <summary>What is on the avatar, when the window can tell (null: the current outfit folder is all there is to go by).</summary>
    private IReadOnlySet<Guid>? Known() => _attached?.Invoke();

    // ---------------- the changes ----------------

    /// <summary>A double-click on a clothing item, body part or object, as the official viewer handles one (attachOrDetach and the
    /// wearable double-click in llinventorybridge.cpp): worn, it comes off; not worn, it is worn, replacing. Null when the item is
    /// none of those.</summary>
    public OutfitActionResult? DoubleClick(Guid id)
    {
        var item = _model.Item(id);
        if (item?.LinkedId is { } t && item.Kind == ItemKind.Link)
            item = _model.Item(t);
        if (item is not { Kind: ItemKind.Clothing or ItemKind.Bodypart or ItemKind.Object })
            return null;
        if (item.Kind == ItemKind.Object)
            return IsWornNow(item.Id) ? Detach(item.Id) : Wear(item.Id);
        return OutfitPlanner.IsWorn(_model, item.Id) ? TakeOff(item.Id) : Wear(item.Id);
    }

    /// <summary>On the avatar when the window can tell, else linked in the current outfit.</summary>
    private bool IsWornNow(Guid itemId) => Known()?.Contains(itemId) ?? OutfitPlanner.IsWorn(_model, itemId);

    public OutfitActionResult Wear(Guid id) => Run(OutfitPlanner.Wear(_model, id, add: false, Known()));

    public OutfitActionResult Add(Guid id) =>
        CanAddKind(id) ? Run(OutfitPlanner.Wear(_model, id, add: true, Known())) : new(false, "outfit.not_wearable");

    private bool CanAddKind(Guid id)
    {
        var item = _model.Item(id);
        if (item?.LinkedId is { } t && item.Kind == ItemKind.Link)
            item = _model.Item(t);
        return item is not null && item.Kind != ItemKind.Bodypart;
    }

    /// <summary>Whether the item is an object the avatar wears and can be taken off with Detach.</summary>
    public bool CanDetach(Guid id) => Unlocked(id) && OutfitPlanner.Detach(_model, id, Attached()).Ok;

    public OutfitActionResult Detach(Guid id) => Unlocked(id) ? Run(OutfitPlanner.Detach(_model, id, Attached())) : new(false, "rlv.detach");

    /// <summary>Takes off every worn object (the own menu's Detach All); a locked one stays on.</summary>
    public OutfitActionResult DetachAll()
    {
        var plan = OutfitPlanner.DetachAll(_model, Attached());
        if (_canDetach is null || plan.Change is not { } change)
            return Run(plan);
        // a locked object keeps its link in the current outfit folder and stays attached
        var kept = change with
        {
            Detach = change.Detach.Where(Unlocked).ToList(),
            RemoveLinks = change.RemoveLinks.Where(link => _model.Item(link)?.LinkedId is not { } target || Unlocked(target)).ToList(),
        };
        return kept.IsEmpty ? new(false, "rlv.detach") : Run(plan with { Change = kept });
    }

    public OutfitActionResult TakeOff(Guid id) => Run(OutfitPlanner.TakeOff(_model, id));

    public OutfitActionResult TakeOffAllClothes() => Run(OutfitPlanner.TakeOffAllClothes(_model));

    public OutfitActionResult Attach(Guid id, int point, bool add) => Run(OutfitPlanner.Attach(_model, id, point, add, Known()));

    /// <summary>Attach To a chosen point. A point that already holds something else is asked about first, as the official viewer
    /// does; <paramref name="done"/> gets the outcome once the attach is sent or refused, and is not called when the person says no.</summary>
    public void AttachTo(Guid id, int point, Func<int, Guid, bool>? inUse, Action<Viewer.Shell.Notifications.Notification>? ask, Action<OutfitActionResult> done)
    {
        // point 0 is the object's own saved place; an attach that would be refused anyway is refused without a question
        if (point != 0 && ask is not null && inUse?.Invoke(point, id) == true && CanAttach(id))
            ask(Viewer.Shell.Notifications.Confirmations.ReplaceAttachment(() => done(Attach(id, point, add: false))));
        else
            done(Attach(id, point, add: false));
    }

    public OutfitActionResult WearOutfit(Guid folderId)
    {
        var plan = OutfitPlanner.WearOutfit(_model, folderId, Known());
        if (plan.Refusal == "outfit.not_loaded")
            if (!_model.EnsureLoaded(folderId))
                _model.Retry(folderId);   // ask for it (again); the user tries once more when it has arrived
        return Run(plan);
    }

    public OutfitActionResult SaveOutfit(string name)
    {
        var (plan, refusal) = OutfitPlanner.SaveOutfit(_model, name);
        if (plan is null)
            return new(false, refusal);
        return Submit(new OutfitSaveIntent(plan.CofId, plan.MyOutfitsId, plan.Name, plan.RootId), plan.CofId, plan.MyOutfitsId == Guid.Empty ? plan.RootId : plan.MyOutfitsId);
    }

    private OutfitActionResult Run(OutfitPlan plan) =>
        plan.Change is { } change ? Submit(new OutfitChangeIntent(change), change.CofId) : new(false, plan.Refusal);

    private OutfitActionResult Submit(ActionIntent intent, params Guid[] touched)
    {
        var result = _submit(intent);
        bool sent = result.Status is ActionStatus.Sent or ActionStatus.OutcomeUnknown;
        if (sent)
            foreach (var folder in touched.Distinct())
                if (_model.LoadState(folder) is FolderLoad.Loaded or FolderLoad.Loading)
                    _model.Invalidate(folder);
        return new OutfitActionResult(sent, result.Code ?? (result.Issues is { Count: > 0 } issues ? issues[0].Code : null));
    }
}
