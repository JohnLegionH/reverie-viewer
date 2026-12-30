// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Session;

namespace Viewer.Core.Inventory;

/// <summary>A permanent delete has run its course. Only what the grid's own folder reads no longer list is reported gone.</summary>
/// <param name="Request">The number the asker gave the delete.</param>
/// <param name="GoneItems">Items confirmed gone.</param>
/// <param name="GoneFolders">Folders confirmed gone.</param>
/// <param name="Asked">How many items and folders were asked for.</param>
/// <param name="Reason">Empty when everything asked for is gone; else <c>unread</c>, <c>protected</c>, <c>changed</c>, <c>not_confirmed</c> or <c>failed</c>.</param>
/// <param name="Touched">Folders to read again.</param>
public sealed record InventoryPurgeFinished(long Request, IReadOnlyList<Guid> GoneItems, IReadOnlyList<Guid> GoneFolders, int Asked,
    string Reason, IReadOnlyList<Guid> Touched) : TransportEvent
{
    /// <summary>Entries asked for that a full read of the Trash did not find in it: not deleted, and no longer to be shown there.</summary>
    public IReadOnlyList<Guid> Missing { get; init; } = [];
}
