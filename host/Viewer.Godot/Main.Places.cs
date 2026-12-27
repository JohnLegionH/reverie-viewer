// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System;
using Viewer.Core.Inventory;
using Viewer.Core.Links;
using Viewer.Core.Map;
using Viewer.Core.Session;
using Viewer.Shell;
using Viewer.Shell.Inventory;
using Viewer.Shell.Travel;

namespace Viewer.Godot;

/// <summary>The Places window and the teleport history in the running viewer. Main thread only.</summary>
public partial class Main
{
    private ArrivalRecorder? _arrivals;

    /// <summary>A new session: its history (kept per account and login grid) starts with the arrival at login, then every
    /// teleport that ends adds one.</summary>
    private void AttachPlaces(ViewerSession s, TravelHub hub)
    {
        string? settingsDir = null;
        try { settingsDir = Viewer.Core.Platform.DataDirectories.ForCurrentUser().Settings; }
        catch (Exception ex) when (ex is InvalidOperationException or ArgumentException) { }   // the history lasts for this session
        var history = new PlaceHistory(settingsDir, s.HomeGrid, s.AgentId);
        var recorder = _arrivals = new ArrivalRecorder(history, () => PlaceOf(s), () => DateTimeOffset.Now,
            () => s.Region is { Name.Length: > 0 } r ? new PlacePoint(r.Name, new System.Numerics.Vector3(128, 128, 0), s.CurrentGrid) : null);
        s.WorldsChanged += change => { if (change.Kind == RegionWorldChangeKind.Crossed) recorder.Crossed(); };
        hub.Teleport.Arrived += recorder.Expect;
        recorder.Expect();
        _travelPanels?.Places.Bind(new PlacesSource
        {
            Model = s.Inventory,
            Actions = new InventoryActions(s.Inventory, s.Actions.Submit),
            History = history,
            Grid = () => s.CurrentGrid,
            Teleport = item => ReadLandmark(s, item, (asset, lm) => TeleportByLandmark(item, asset, lm)),
            ShowOnMap = item => ReadLandmark(s, item, (_, lm) => ShowLandmarkOnMap(item, lm)),
            TeleportTo = entry => SayIfRefused(_travel?.Teleport.ToAddress(PlaceLists.AddressOf(entry), s.CurrentGrid)),
            ShowEntryOnMap = entry =>
            {
                _shell?.Shell.Floaters.Open(TravelFeature.MapId);
                _travel?.WorldMap.ShowDestination(entry.Region, entry.Position);
            },
        });
    }

    private void DetachPlaces()
    {
        _arrivals?.Flush();
        _arrivals = null;
        _travelPanels?.Places.Bind(null);
    }

    private static PlacePoint? PlaceOf(ViewerSession s) =>
        s.Region is { Name.Length: > 0 } r && s.World.LastSelfMotion is { } m ? new PlacePoint(r.Name, m.Motion.Position - s.World.OriginOffset, s.CurrentGrid) : null;

    private static string? GridOf(InventoryItemData item, LandmarkAsset? lm) =>
        lm?.Grid ?? LandmarkAsset.GridOfName(item.Description) ?? LandmarkAsset.GridOfName(item.Name);

    private void TeleportByLandmark(InventoryItemData item, Guid asset, LandmarkAsset? lm)
    {
        if (asset == Guid.Empty)
            _shell?.ShowNotice((_strings ?? StringTable.English()).Get("landmark.info.unreadable"));
        else
            SayIfRefused(_travel?.Teleport.ToLandmark(asset, GridOf(item, lm)));
    }

    private void ShowLandmarkOnMap(InventoryItemData item, LandmarkAsset? lm)
    {
        var strings = _strings ?? StringTable.English();
        if (_travel is not { } hub || _travelFor is not { } s)
            return;
        if (lm is null)
        {
            _shell?.ShowNotice(strings.Get("landmark.info.unreadable"));
            return;
        }
        if (GridOf(item, lm) is { } grid && !string.Equals(grid, s.CurrentGrid, StringComparison.OrdinalIgnoreCase))
        {
            _shell?.ShowNotice(strings.Get("places.other_grid"));
            return;
        }
        _shell?.Shell.Floaters.Open(TravelFeature.MapId);
        if (lm.RegionHandle != 0)
            hub.WorldMap.ShowSpot(lm.RegionHandle, lm.Position);
        else
            hub.WorldMap.ShowRegionId(lm.RegionId, lm.Position);
    }

    /// <summary>A teleport the viewer would not start (one is going on, or a rule forbids it) says why here, whether or not the
    /// Teleport window is open.</summary>
    private void SayIfRefused(bool? sent)
    {
        if (sent == false && _travel?.Teleport.Status is { } status)
            _shell?.ShowNotice(TravelText.Words(_strings ?? StringTable.English(), status));
    }
}
