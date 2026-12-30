// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using LibreMetaverse;
using LibreMetaverse.Packets;
using Viewer.Core.Diagnostics;
using Viewer.Core.Inventory;
using Viewer.Core.Session;

namespace Viewer.Core.Protocol;

/// <summary>
/// The library's side of <see cref="PurgeSequence"/>. As the official viewer does (llviewerinventory.cpp,
/// remove_inventory_item and remove_inventory_category), a grid with the inventory capability is asked over it; a grid without
/// one is sent the RemoveInventoryObjects message. The library's own remove calls are not used: they take the entry out of its
/// store before the grid has answered.
/// </summary>
internal sealed partial class LmvTransport
{
    private async Task PurgeAsync(PurgeInventoryCommand p)
    {
        InventoryPurgeFinished finished;
        try
        {
            var sequence = new PurgeSequence(new LmvPurgeOps(this),
                onError: ex => _log.Warn("inventory.purge-step-failed", CoreLog.F("error", ex.GetType().Name)));
            finished = await sequence.RunAsync(p.Request, p.TrashFolderId, p.Ids).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn("inventory.purge-failed", CoreLog.F("error", ex.GetType().Name));
            finished = new InventoryPurgeFinished(p.Request, [], [], p.Ids.Count, "failed", [p.TrashFolderId]);
        }
        _log.Info("inventory.purge", CoreLog.F("asked", finished.Asked), CoreLog.F("items", finished.GoneItems.Count),
            CoreLog.F("folders", finished.GoneFolders.Count), CoreLog.F("reason", finished.Reason));
        if (!_disposed)
            Raise(finished);
    }

    private sealed class LmvPurgeOps : IPurgeOps
    {
        private readonly LmvTransport _t;
        private readonly LmvPasteOps _reader;
        public LmvPurgeOps(LmvTransport t) { _t = t; _reader = new LmvPasteOps(t); }

        public Task<PasteRead?> ReadAsync(Guid folder) => _reader.ReadAsync(folder);

        public async Task SendRemoveAsync(IReadOnlyList<Guid> items, IReadOnlyList<Guid> folders)
        {
            var client = _t._client;
            if (_t._disposed || !client.Network.Connected)
                return;
            if (client.AisClient.IsAvailable)
            {
                // the reads that follow say what became of each request
                foreach (var id in items)
                    await WithinAsync(async ct => await client.AisClient.RemoveItemAsync(new UUID(id), ct).ConfigureAwait(false), PasteReplyLimit).ConfigureAwait(false);
                foreach (var id in folders)
                    await WithinAsync(async ct => await client.AisClient.RemoveCategoryAsync(new UUID(id), ct).ConfigureAwait(false), PasteReplyLimit).ConfigureAwait(false);
                return;
            }
            // an unused list is one block of zero, as the official protocol's senders fill it
            var p = new RemoveInventoryObjectsPacket
            {
                AgentData = { AgentID = client.Self.AgentID, SessionID = client.Self.SessionID },
                ItemData = (items.Count == 0 ? [Guid.Empty] : items).Select(id => new RemoveInventoryObjectsPacket.ItemDataBlock { ItemID = new UUID(id) }).ToArray(),
                FolderData = (folders.Count == 0 ? [Guid.Empty] : folders).Select(id => new RemoveInventoryObjectsPacket.FolderDataBlock { FolderID = new UUID(id) }).ToArray(),
            };
            p.Header.Reliable = true;
            client.Network.SendPacket(p);
        }

        public void NotInTrash(Guid id)
        {
            // it may have been moved elsewhere, so it is only dropped from where the store has it; reading there brings it back
            if (_t._client.Inventory.Store is { } store && store.TryGetValue(new UUID(id), out var held) && held is not null)
                store.RemoveNodeFor(held);
        }

        public void Gone(Guid id, bool folder)
        {
            // the library's store still holds it, and a later folder read is taken from that store
            if (!folder)
                _t._removedLinks.Removed(id);
            if (_t._client.Inventory.Store is { } store && store.TryGetValue(new UUID(id), out var held) && held is not null)
                store.RemoveNodeFor(held);
        }
    }
}
