// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Session;

namespace Viewer.Core.Inventory;

/// <summary>What a paste does with each entry: a new copy, the entry itself moved (cut and paste), or a link to it.</summary>
public enum PasteKind { Copy, Move, Link }

/// <summary>One thing to paste.</summary>
/// <param name="AsLink">A copied link: it is pasted as a new link to <paramref name="Id"/>, what it pointed at.</param>
public sealed record PasteEntry(Guid Id, bool IsFolder, bool AsLink = false);

/// <summary>A paste has run its course. Nothing a paste does removes anything: an entry that failed is where it was.</summary>
/// <param name="Request">The number the asker gave the paste, so a late report of another one is not taken for it.</param>
/// <param name="Done">The entries the grid confirmed (their own ids, also for a copy or a link).</param>
/// <param name="Reason">Empty when every entry was confirmed; else <c>not_confirmed</c>, <c>incomplete_copy</c> or <c>failed</c>.</param>
/// <param name="Touched">Folders something was put in or asked to be put in; they are read again.</param>
public sealed record InventoryPasteFinished(long Request, PasteKind Kind, Guid Destination, IReadOnlyList<Guid> Done, int Asked,
    string Reason, IReadOnlyList<Guid> Touched, int LeftOut = 0) : TransportEvent;
