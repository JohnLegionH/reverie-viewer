// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using LibreMetaverse;
using Viewer.Core.Diagnostics;
using Viewer.Core.Inventory;
using Viewer.Core.Session;

namespace Viewer.Core.Protocol;

/// <summary>The library's side of <see cref="PasteSequence"/>. Every wait has a limit: the grid may never answer.</summary>
internal sealed partial class LmvTransport
{
    private static readonly TimeSpan PasteReplyLimit = TimeSpan.FromSeconds(20);

    private async Task PasteAsync(PasteInventoryCommand p)
    {
        InventoryPasteFinished finished;
        try
        {
            var owner = _client.Self.AgentID.Guid;
            var sequence = new PasteSequence(new LmvPasteOps(this), i => i.Permissions?.AllowsCopyBy(owner) ?? true);
            finished = await sequence.RunAsync(p.Request, p.Kind, p.DestinationId, p.Entries, p.FolderNames).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            _log.Warn("inventory.paste-failed", CoreLog.F("error", ex.GetType().Name));
            finished = new InventoryPasteFinished(p.Request, p.Kind, p.DestinationId, [], p.Entries.Count, "failed", [p.DestinationId]);
        }
        if (!_disposed)
            Raise(finished);
    }

    private sealed class LmvPasteOps : IPasteOps
    {
        private readonly LmvTransport _t;
        public LmvPasteOps(LmvTransport t) { _t = t; }

        private bool Gone => _t._disposed || !_t._client.Network.Connected;

        public async Task<PasteRead?> ReadAsync(Guid folder)
        {
            if (Gone || _t.Stored(folder) is not InventoryFolder held)
                return null;
            var inv = _t._client.Inventory;
            List<InventoryBase>? answer = null;
            if (!await WithinAsync(async ct => answer = await inv.RequestFolderContentsAsync(held.UUID, held.OwnerID == UUID.Zero ? _t.OwnerOf(folder) : held.OwnerID,
                    true, true, InventorySortOrder.ByName, ct).ConfigureAwait(false), PasteReplyLimit).ConfigureAwait(false)
                || answer is null || inv.Store is not { } store)
                return null;
            var folders = new List<InventoryFolderData>();
            var items = new List<InventoryItemData>();
            foreach (var child in store.GetContents(held))
            {
                if (child is InventoryFolder f) folders.Add(ToFolder(f));
                else if (child is InventoryItem i && !_t._removedLinks.IsRemoved(i.UUID.Guid)) items.Add(ToItem(i));
            }
            return new PasteRead(folders, items);
        }

        public async Task<bool> CopyItemAsync(Guid item, Guid folder)
        {
            if (Gone || _t.Stored(item) is not InventoryItem source)
                return false;
            var inv = _t._client.Inventory;
            InventoryItem? made = null;
            if (!await WithinAsync(async ct => made = (InventoryItem?)await inv.RequestCopyItemAsync(source.UUID, new UUID(folder), source.Name, source.OwnerID, ct).ConfigureAwait(false),
                    PasteReplyLimit).ConfigureAwait(false))
                return false;
            return made is not null && made.UUID != UUID.Zero;
        }

        public async Task<Guid> CreateFolderAsync(Guid parent, string name)
        {
            if (Gone)
                return Guid.Empty;
            var made = Guid.Empty;
            // the save-outfit steps make a folder and wait for the grid to answer for it; a plain folder goes the same way
            await WithinAsync(async _ => made = await new LmvFolderOps(_t).CreateAsync(parent, name, FolderType.None).ConfigureAwait(false),
                PasteReplyLimit + PasteReplyLimit).ConfigureAwait(false);
            return made;
        }

        public async Task SendLinkAsync(Guid folder, PasteEntry target)
        {
            if (Gone || _t.Stored(target.Id) is not { } held)
                return;
            await WithinAsync(ct => _t._client.Inventory.CreateLinksAsync(new UUID(folder), new List<(InventoryBase, string)> { (held, "") }, null, ct), PasteReplyLimit)
                .ConfigureAwait(false);   // the read that follows says whether it was made
        }

        public Task SendMoveAsync(PasteEntry entry, Guid folder)
        {
            if (!Gone)
                _t._client.Network.SendPacket(entry.IsFolder
                    ? InventoryMovePackets.Folder(_t._client.Self.AgentID, _t._client.Self.SessionID, entry.Id, folder)
                    : InventoryMovePackets.Item(_t._client.Self.AgentID, _t._client.Self.SessionID, entry.Id, folder, ""));
            // the library's own copy keeps the old parent until a read of the destination says otherwise
            return Task.CompletedTask;
        }
    }

    /// <summary>Who a folder of the library's store belongs to, for a request for its contents.</summary>
    private UUID OwnerOf(Guid folder)
    {
        var library = _client.Network.LoginResponseData?.LibraryRoot ?? UUID.Zero;
        for (var at = Stored(folder); at is not null; at = Stored(at.ParentUUID.Guid))
        {
            if (at.UUID == library)
                return _client.Network.LoginResponseData!.LibraryOwner;
        }
        return _client.Self.AgentID;
    }
}
