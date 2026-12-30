// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Actions;
using Viewer.Core.Inventory;
using Viewer.Shell;

namespace Viewer.Shell.Inventory;

/// <summary>Where a permanent delete stands: nothing asked, the Trash being read, the question up, or the grid at work.</summary>
public enum TrashStage { None, Reading, Asking, Deleting }

/// <summary>
/// Empty Trash and Delete, for good. The behaviour follows the official viewer (llinventorybridge.cpp's Empty Trash entry,
/// llinventorymodel.cpp's emptyFolderType, llinventorypanel.cpp's purgeSelectedItems): a question with the number of items and
/// folders, then the delete. Stricter here: the Trash is read again before the question, a system folder, a worn item or a
/// pending cut inside refuses it, and only what the question counted is asked of the grid. Used from the interface thread only.
/// </summary>
public sealed class TrashPurge
{
    private readonly HashSet<Guid> _read = new();   // folders asked for again since the menu was chosen
    private HashSet<Guid> _shown = new();           // what the question is about
    private long _nextRequest;
    private long _pending;
    private DateTimeOffset _since;

    /// <summary>How long the Trash may take to be read before it counts as not read.</summary>
    public static readonly TimeSpan ReadLimit = TimeSpan.FromSeconds(60);
    private readonly Func<DateTimeOffset> _clock;

    public TrashPurge(Func<DateTimeOffset>? clock = null) => _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public TrashStage Stage { get; private set; }
    /// <summary>How many items and folders the question is about.</summary>
    public int Count => _shown.Count;
    /// <summary>The question to show: how many items and folders go, and that it cannot be undone.</summary>
    public string Question(StringTable strings, InventoryModel m)
    {
        int folders = _shown.Count(id => m.Folder(id) is not null);
        var items = new Counted("count.items", _shown.Count - folders);
        var within = new Counted("count.folders", folders);
        return Whole
            ? strings.Get("inventory.confirm.empty_trash", items, within)
            : strings.Get("inventory.confirm.delete", m.Folder(One)?.Name ?? m.Item(One)?.Name ?? "", items, within);
    }

    /// <summary>Whether it is the whole Trash.</summary>
    public bool Whole => One == Guid.Empty;
    /// <summary>The one thing asked about; empty for the whole Trash.</summary>
    public Guid One { get; private set; }

    private static Guid TrashOf(InventoryModel m) => m.FolderOfKind(FolderKind.Trash);

    private static List<Guid> Scope(InventoryModel m, Guid? one)
    {
        var ids = new List<Guid>();
        if (one is { } id)
        {
            ids.Add(id);
            if (m.Folder(id) is not null)
                ids.AddRange(InventoryClipboard.Below(m, id));
        }
        else
            ids.AddRange(InventoryClipboard.Below(m, TrashOf(m)));
        return ids;
    }

    private static string? WhyNotHere(InventoryModel m, Guid? one, InventoryClipboard clipboard)
    {
        var trash = TrashOf(m);
        if (trash == Guid.Empty)
            return "inventory.no_trash";
        if (clipboard.IsPasting)
            return "inventory.pasting";
        if (one is { } id && !m.IsDescendantOf(id, trash))
            return "inventory.not_in_trash";
        return null;
    }

    /// <summary>Why this may not be deleted for good, judged on a Trash that has been read through; null when it may.</summary>
    /// <param name="one">One thing in the Trash, or null for all of it.</param>
    /// <param name="worn">Items known to be worn, besides what the current outfit folder links.</param>
    public static string? WhyNot(InventoryModel m, Guid? one, InventoryClipboard clipboard, IReadOnlySet<Guid> worn)
    {
        if (WhyNotHere(m, one, clipboard) is { } here)
            return here;
        var trash = TrashOf(m);
        if (m.LoadState(trash) != FolderLoad.Loaded
            || InventoryClipboard.Below(m, trash).Any(id => m.Folder(id) is not null && m.LoadState(id) != FolderLoad.Loaded))
            return "inventory.trash_unread";
        if (m.FolderOfKind(FolderKind.CurrentOutfit) is var cof && cof != Guid.Empty && m.LoadState(cof) != FolderLoad.Loaded)
            return "inventory.worn_unknown";
        var scope = Scope(m, one);
        if (scope.Count == 0)
            return "inventory.trash_empty";
        foreach (var id in scope)
        {
            if (m.Folder(id) is not null && m.IsSystemFolder(id))
                return "inventory.protected_inside";
            if (worn.Contains(id) || (m.Item(id) is not null && InventoryClipboard.Worn(m, id)))
                return "inventory.worn";
        }
        if (clipboard.IsCut)
        {
            var named = clipboard.Ids.ToHashSet();
            if (scope.Any(named.Contains) || named.Contains(trash))
                return "inventory.cut_pending";
        }
        return null;
    }

    /// <summary>A menu entry was chosen: the Trash is read again, and <see cref="Poll"/> puts the question once it is here.</summary>
    public ClipboardResult Begin(InventoryModel m, Guid? one, InventoryClipboard clipboard)
    {
        if (Stage == TrashStage.Deleting)
            return new ClipboardResult(false, "inventory.deleting");
        Cancel();
        if (WhyNotHere(m, one, clipboard) is { } why)
            return new ClipboardResult(false, why);
        One = one ?? Guid.Empty;
        Stage = TrashStage.Reading;
        _since = _clock();
        var cof = m.FolderOfKind(FolderKind.CurrentOutfit);
        foreach (var folder in new[] { TrashOf(m), cof })
            if (folder != Guid.Empty && _read.Add(folder))
                m.Invalidate(folder);
        return new ClipboardResult(true, null);
    }

    /// <summary>Call while reading. Returns why it was refused, or null while it reads on and once the question is up.</summary>
    public string? Poll(InventoryModel m, InventoryClipboard clipboard, IReadOnlySet<Guid> worn)
    {
        if (Stage != TrashStage.Reading)
            return null;
        var trash = TrashOf(m);
        bool waiting = false;
        foreach (var id in InventoryClipboard.Below(m, trash).Where(id => m.Folder(id) is not null).ToList())
            if (_read.Add(id))
            {
                m.Invalidate(id);
                waiting = true;
            }
        foreach (var id in _read)
        {
            var state = m.LoadState(id);
            if (state == FolderLoad.Failed)
                return Refuse("inventory.trash_unread");
            waiting |= state == FolderLoad.Loading;
        }
        if (waiting)
            return _clock() - _since > ReadLimit ? Refuse("inventory.trash_unread") : null;
        Guid? one = Whole ? null : One;
        if (WhyNot(m, one, clipboard, worn) is { } why)
            return Refuse(why);
        _shown = Scope(m, one).ToHashSet();
        Stage = TrashStage.Asking;
        return null;
    }

    private string Refuse(string why)
    {
        Cancel();
        return why;
    }

    /// <summary>The answer was yes: what is in the Trash now is judged again and asked of the grid. When it is no longer what the
    /// question counted, nothing is sent and the question stays up with the new number (code <c>inventory.trash_changed</c>).</summary>
    public ClipboardResult Confirm(InventoryModel m, InventoryClipboard clipboard, IReadOnlySet<Guid> worn, Func<ActionIntent, ActionResult> submit)
    {
        if (Stage != TrashStage.Asking)
            return new ClipboardResult(false, "inventory.not_confirmed");
        Guid? one = Whole ? null : One;
        if (WhyNot(m, one, clipboard, worn) is { } why)
            return new ClipboardResult(false, Refuse(why));
        var now = Scope(m, one);
        if (!_shown.SetEquals(now))
        {
            _shown = now.ToHashSet();
            return new ClipboardResult(false, "inventory.trash_changed");
        }
        long request = ++_nextRequest;
        _pending = request;
        Stage = TrashStage.Deleting;
        var result = submit(new InventoryPurgeIntent(request, TrashOf(m), now, Confirmed: true));
        if (result.Status is not (ActionStatus.Sent or ActionStatus.OutcomeUnknown))
        {
            _pending = 0;
            Stage = TrashStage.None;
            return new ClipboardResult(false, result.Code ?? result.Status.ToString());
        }
        return new ClipboardResult(true, null);
    }

    /// <summary>Cancel, or anything that takes the question away. A delete already sent runs on.</summary>
    public void Cancel()
    {
        if (Stage == TrashStage.Deleting)
            return;
        Stage = TrashStage.None;
        _read.Clear();
        _shown = new HashSet<Guid>();
    }

    /// <summary>The session ended: a delete still on its way will not be reported.</summary>
    public void SessionEnded()
    {
        _pending = 0;
        Stage = TrashStage.None;
        Cancel();
    }

    /// <summary>The grid's side is over. Returns what to say, or null when everything asked for is gone.</summary>
    public PasteNotice? Finished(InventoryPurgeFinished done)
    {
        if (done.Request != _pending)
            return null;
        _pending = 0;
        Stage = TrashStage.None;
        Cancel();
        return done.Reason.Length == 0 ? null
            : new PasteNotice("inventory.purge." + done.Reason, done.GoneItems.Count + done.GoneFolders.Count, done.Asked);
    }
}
