// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Inventory;

namespace Viewer.Core.Protocol;

/// <summary>The grid-facing steps of a permanent delete.</summary>
internal interface IPurgeOps
{
    /// <summary>The folder's direct contents from the grid; null when it did not answer.</summary>
    Task<PasteRead?> ReadAsync(Guid folder);

    /// <summary>Asks for items, or for empty folders, to be deleted for good. The answer is not taken as proof.</summary>
    Task SendRemoveAsync(IReadOnlyList<Guid> items, IReadOnlyList<Guid> folders);

    /// <summary>The grid no longer lists this entry.</summary>
    void Gone(Guid id, bool folder);
}

/// <summary>
/// One permanent delete. The whole Trash is read from the grid first; only what that read finds in the Trash, and the asker
/// named, is deleted: items first, then folders from the deepest up, each only once a read shows it empty, so nothing that
/// arrived after the question goes with it. No folder is purged as a whole. An entry is gone only once a read of its folder
/// no longer lists it; the first delete the grid does not confirm ends the run.
/// </summary>
internal sealed class PurgeSequence
{
    private const int MaxDepth = 32;
    /// <summary>How many entries one request names.</summary>
    internal const int Batch = 40;

    private readonly IPurgeOps _grid;
    private readonly Func<TimeSpan, Task> _delay;
    private readonly Action<Exception>? _onError;

    public PurgeSequence(IPurgeOps ops, Func<TimeSpan, Task>? delay = null, Action<Exception>? onError = null)
    {
        _grid = ops;
        _delay = delay ?? Task.Delay;
        _onError = onError;
    }

    private sealed record Found(Guid Parent, int Depth, FolderKind Kind);

    public async Task<InventoryPurgeFinished> RunAsync(long request, Guid trash, IReadOnlyList<Guid> ids)
    {
        var goneItems = new List<Guid>();
        var goneFolders = new List<Guid>();
        var touched = new List<Guid> { trash };
        InventoryPurgeFinished End(string reason) => new(request, goneItems, goneFolders, ids.Count, reason, touched);
        try
        {
            var folders = new Dictionary<Guid, Found>();
            var items = new Dictionary<Guid, Guid>();   // item -> the folder in the Trash it lives in
            if (!await ReadTreeAsync(trash, 0, folders, items).ConfigureAwait(false))
                return End("unread");
            var wanted = ids.Where(id => id != trash).ToHashSet();
            var targetFolders = wanted.Where(folders.ContainsKey).ToList();
            var targetItems = wanted.Where(items.ContainsKey).ToList();
            if (targetFolders.Any(id => InventoryModel.IsProtected(folders[id].Kind)))
                return End("protected");
            bool left = targetFolders.Count + targetItems.Count < wanted.Count;   // gone or moved out since: not ours to touch

            foreach (var batch in targetItems.Chunk(Batch))
            {
                touched.AddRange(batch.Select(id => items[id]).Where(p => !touched.Contains(p)).Distinct().ToList());
                await _grid.SendRemoveAsync(batch, []).ConfigureAwait(false);
                bool all = true;
                foreach (var group in batch.GroupBy(id => items[id]))
                {
                    var still = await StillListed(group.Key, group.ToList(), folder: false).ConfigureAwait(false);
                    foreach (var id in group.Where(id => !still.Contains(id)))
                    {
                        goneItems.Add(id);
                        _grid.Gone(id, false);
                    }
                    all &= still.Count == 0;
                }
                if (!all)
                    return End("not_confirmed");
            }

            foreach (var id in targetFolders.OrderByDescending(id => folders[id].Depth))
            {
                if (await _grid.ReadAsync(id).ConfigureAwait(false) is not { } now)
                    return End("not_confirmed");
                if (now.Listed > 0)
                {
                    left = true;   // something is in it that was not asked for: it stays
                    continue;
                }
                var parent = folders[id].Parent;
                if (!touched.Contains(parent))
                    touched.Add(parent);
                await _grid.SendRemoveAsync([], [id]).ConfigureAwait(false);
                if ((await StillListed(parent, [id], folder: true).ConfigureAwait(false)).Count > 0)
                    return End("not_confirmed");
                goneFolders.Add(id);
                _grid.Gone(id, true);
            }
            return End(left ? "changed" : "");
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _onError?.Invoke(ex);
            return End("failed");   // what was confirmed before this stays reported
        }
    }

    private async Task<bool> ReadTreeAsync(Guid folder, int depth, Dictionary<Guid, Found> folders, Dictionary<Guid, Guid> items)
    {
        if (depth > MaxDepth || await _grid.ReadAsync(folder).ConfigureAwait(false) is not { } read)
            return false;
        foreach (var item in read.Items)
            items[item.Id] = folder;
        foreach (var sub in read.Folders)
        {
            folders[sub.Id] = new Found(folder, depth + 1, sub.Kind);
            if (!await ReadTreeAsync(sub.Id, depth + 1, folders, items).ConfigureAwait(false))
                return false;
        }
        return true;
    }

    /// <summary>Which of the ids the folder still lists, read until none are or the reads run out. A folder that does not answer
    /// confirms nothing.</summary>
    private async Task<HashSet<Guid>> StillListed(Guid parent, IReadOnlyList<Guid> ids, bool folder)
    {
        var still = ids.ToHashSet();
        for (int read = 0, unanswered = 0; read < PasteSequence.Reads && unanswered < 3 && still.Count > 0; read++)
        {
            var now = await _grid.ReadAsync(parent).ConfigureAwait(false);
            if (now is not null)
                still.IntersectWith(folder ? now.Folders.Select(f => f.Id) : now.Items.Select(i => i.Id));
            unanswered = now is null ? unanswered + 1 : 0;
            if (still.Count > 0)
                await _delay(PasteSequence.ReadSpacing).ConfigureAwait(false);
        }
        return still;
    }
}
