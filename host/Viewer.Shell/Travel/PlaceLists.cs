// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;
using Viewer.Core.Inventory;
using Viewer.Core.Links;

namespace Viewer.Shell.Travel;

public enum PlaceRowKind { Folder, Landmark, Loading, Failed }

/// <summary>A line of the landmarks list. <paramref name="Grid"/> is the grid a landmark names, or null.</summary>
public sealed record PlaceRow(PlaceRowKind Kind, Guid Id, Guid Folder, string Name, int Depth, string? Grid = null);

/// <summary>The landmarks list: <paramref name="Complete"/> false while any folder is not here, <paramref name="Failed"/> when the grid
/// could not give one.</summary>
public sealed record LandmarkList(IReadOnlyList<PlaceRow> Rows, bool Complete, bool Failed);

public enum PlaceDayKind { Today, Yesterday, Date }

public sealed record PlaceDay(PlaceDayKind Kind, DateTime Date, IReadOnlyList<PlaceEntry> Entries);

/// <summary>
/// What the Places window lists, without the engine: the Landmarks folder and everything in it (folders first, then landmarks,
/// each by name), and the teleport history grouped by day.
/// </summary>
public static class PlaceLists
{
    private const int MaxDepth = 32;

    /// <summary>The landmarks under the Landmarks folder, filtered by name (a folder whose name matches keeps all it holds). Folders
    /// not here yet are asked for, and each has a line saying so.</summary>
    public static LandmarkList Landmarks(InventoryModel model, string filter)
    {
        var root = model.FolderOfKind(FolderKind.Landmark);
        if (root == Guid.Empty)
            return new([], model.HasSkeleton, false);
        var rows = new List<PlaceRow>();
        bool complete = true, failed = false;
        Add(model, root, 0, (filter ?? "").Trim(), false, rows, new HashSet<Guid>(), ref complete, ref failed);
        return new(rows, complete, failed);
    }

    private static void Add(InventoryModel model, Guid folder, int depth, string filter, bool all, List<PlaceRow> rows, HashSet<Guid> seen, ref bool complete, ref bool failed)
    {
        if (depth > MaxDepth || !seen.Add(folder))
            return;
        model.EnsureLoaded(folder);
        var state = model.LoadState(folder);
        foreach (var sub in model.ChildFolders(folder).OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase))
        {
            bool matches = all || (filter.Length > 0 && Contains(sub.Name, filter));
            int at = rows.Count;
            rows.Add(new PlaceRow(PlaceRowKind.Folder, sub.Id, folder, sub.Name, depth));
            Add(model, sub.Id, depth + 1, filter, matches, rows, seen, ref complete, ref failed);
            if (filter.Length > 0 && !matches && !rows.Skip(at + 1).Any(r => r.Kind == PlaceRowKind.Landmark))
                rows.RemoveRange(at, rows.Count - at);
        }
        foreach (var item in model.ChildItems(folder).Where(i => i.Kind == ItemKind.Landmark).OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase))
            if (filter.Length == 0 || all || Contains(item.Name, filter))
                rows.Add(new PlaceRow(PlaceRowKind.Landmark, item.Id, folder, item.Name, depth,
                    LandmarkAsset.GridOfName(item.Description) ?? LandmarkAsset.GridOfName(item.Name)));
        if (model.WasLoaded(folder) && state != FolderLoad.Failed)
            return;
        complete = false;
        failed |= state == FolderLoad.Failed;
        rows.Add(new PlaceRow(state == FolderLoad.Failed ? PlaceRowKind.Failed : PlaceRowKind.Loading, Guid.Empty, folder, "", depth));
    }

    /// <summary>Asks again for the folders the grid could not give.</summary>
    public static void Retry(InventoryModel model)
    {
        var root = model.FolderOfKind(FolderKind.Landmark);
        if (root == Guid.Empty)
            return;
        foreach (var folder in model.AllFolders())
            if (folder.Id == root || model.IsDescendantOf(folder.Id, root))
                model.Retry(folder.Id);
    }

    /// <summary>The history by the day of each arrival in <paramref name="now"/>'s offset, newest first, keeping the arrivals whose
    /// region or grid holds the filter.</summary>
    public static IReadOnlyList<PlaceDay> Days(IReadOnlyList<PlaceEntry> entries, string filter, DateTimeOffset now)
    {
        string wanted = (filter ?? "").Trim();
        var today = now.Date;
        return entries.Where(e => wanted.Length == 0 || Contains(e.Region, wanted) || Contains(e.Grid, wanted))
            .OrderByDescending(e => e.At)
            .GroupBy(e => e.At.ToOffset(now.Offset).Date)
            .Select(g => new PlaceDay(g.Key == today ? PlaceDayKind.Today : g.Key == today.AddDays(-1) ? PlaceDayKind.Yesterday : PlaceDayKind.Date, g.Key, g.ToList()))
            .ToList();
    }

    /// <summary>The travel address of an arrival: its region and position on its own grid.</summary>
    public static TravelAddress AddressOf(PlaceEntry entry)
    {
        int colon = entry.Grid.LastIndexOf(':');
        bool named = colon > 0 && int.TryParse(entry.Grid.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out _);
        return new TravelAddress(named ? entry.Grid[..colon] : null, named ? int.Parse(entry.Grid.AsSpan(colon + 1), CultureInfo.InvariantCulture) : null,
            entry.Region, entry.Position, 3);
    }

    private static bool Contains(string text, string part) => CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, part, CompareOptions.IgnoreCase) >= 0;
}
