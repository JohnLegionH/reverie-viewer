// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using System.Linq;
using System.Numerics;
using Viewer.Core.Inventory;
using Viewer.Shell.Inventory;
using Viewer.Shell.Travel;

namespace Viewer.Godot;

/// <summary>The Places window with example content, for its pictures and for the window-fit and click checks.</summary>
public partial class TestRender
{
    /// <summary>Binds the window to example landmarks and history (or to empty ones) with fixed dates, and picks the first of each.</summary>
    private static void ExamplePlaces(PlacesPanel panel, bool full)
    {
        static Guid Id(int n) => Guid.Parse($"00000000-0000-4000-8000-4000000000{n:x2}");
        Guid root = Id(1), marks = Id(2), shops = Id(3), sailing = Id(4);
        var model = new InventoryModel((_, _) => { });
        InventoryFolderData F(Guid id, Guid parent, string name, FolderKind kind) => new(id, parent, name, kind, 1);
        InventoryFolderData[] subfolders = full ? [F(shops, marks, "Shops", FolderKind.None), F(sailing, marks, "Sailing", FolderKind.None)] : [];
        model.Apply(new InventorySkeletonReceived(Id(90), root, Id(91), Id(92),
            [F(root, Guid.Empty, "My Inventory", FolderKind.Root), F(Id(5), root, "Trash", FolderKind.Trash), F(marks, root, "Landmarks", FolderKind.Landmark), .. subfolders],
            [F(Id(92), Guid.Empty, "Library", FolderKind.Root)]));
        var at = new DateTimeOffset(2026, 1, 10, 14, 30, 0, TimeSpan.Zero);
        int next = 10;
        InventoryItemData L(Guid parent, string name, string description = "") => new(Id(next++), parent, name, ItemKind.Landmark, 3, 3, 0, at, null, description, Id(next++));
        void Fill(Guid folder, InventoryFolderData[] folders, params InventoryItemData[] items)
        {
            model.EnsureLoaded(folder);
            model.Apply(new InventoryFolderFetched(folder, true, 2, folders.Length + items.Length, folders, items));
        }
        Fill(marks, subfolders, full ? [L(marks, "Example Region, the landing point"), L(marks, "Far Region, the long pier with a much longer name than usual", "Far Region (1, 2, 3) @ http://other.example.org:9000")] : []);
        if (full)
        {
            Fill(shops, [], L(shops, "Hat shop"), L(shops, "Shoe shop"));
            Fill(sailing, [], L(sailing, "Jetty"));
        }
        var history = new PlaceHistory(null, "grid.example.org:8002", Id(90));
        if (full)
        {
            foreach (var (region, grid, when) in new[]
            {
                ("Old Mill", "grid.example.org:8002", at.AddDays(-12)), ("Far Region", "other.example.org:9000", at.AddDays(-1).AddHours(-2)),
                ("Sandbox", "grid.example.org:8002", at.AddDays(-1)), ("Hat Market", "grid.example.org:8002", at.AddHours(-3)),
                ("Example Region", "grid.example.org:8002", at.AddMinutes(-5)),
            })
                history.Add(new PlaceEntry(region, new Vector3(128, 128, 25), grid, when));
        }
        panel.Bind(new PlacesSource
        {
            Model = model,
            Actions = new InventoryActions(model, _ => default!),
            History = history,
            Grid = () => "grid.example.org:8002",
            Clock = () => at,
        });
        panel.SelectFirst();
    }
}
