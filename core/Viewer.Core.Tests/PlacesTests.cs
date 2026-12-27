// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using Viewer.Core.Actions;
using Viewer.Core.Diagnostics;
using Viewer.Core.Inventory;
using Viewer.Core.Session;
using Viewer.Core.Social;
using Viewer.Shell.Travel;
using Xunit;
using static Viewer.Core.Tests.InventoryModelTests;

namespace Viewer.Core.Tests;

/// <summary>
/// The Places window without the engine: the teleport history (one entry for each arrival, however the teleport started, none for a
/// region crossing or a failure), how it is kept between logins, the landmarks list, the history's day groups, the landmark form that
/// has no region handle, and showing a place on the map. Every member builds its own objects and its own folder, so the class runs
/// in parallel.
/// </summary>
public sealed partial class PlacesTests
{
    private static readonly SimRef Here = new(1099511628032256UL, "Example Region");
    private static readonly SimRef There = new(300000UL * 256 << 32 | 300000UL * 256, "Far Region");
    private static readonly Guid Account = Guid.Parse("11111111-2222-3333-4444-555555555555");
    private const string Grid = "grid.example.org:8002";
    private static readonly DateTimeOffset Noon = new(2026, 1, 10, 12, 0, 0, TimeSpan.Zero);

    private static string Folder() => Directory.CreateTempSubdirectory("nv-places").FullName;

    private static PlaceEntry Entry(string region, DateTimeOffset at, string grid = Grid) => new(region, new Vector3(10, 20, 30), grid, at);

    // ---------------- one entry for each arrival ----------------

    private sealed class Rig
    {
        public DateTimeOffset Now = Noon;
        public PlacePoint? Where = new("Example Region", new Vector3(128, 128, 25), Grid);
        public readonly TeleportModel Teleport;
        public readonly PlaceHistory History = new(null, Grid, Account);
        public readonly ArrivalRecorder Recorder;

        public Rig()
        {
            var transport = new FakeTransport();
            var pipeline = new ActionPipeline(() => transport, () => true, new CoreLog(new ListSink(), "test"));
            Teleport = new TeleportModel(Account, new NameCache(), pipeline.Submit, () => Now, () => (Here.Handle, Here.Name));
            Recorder = new ArrivalRecorder(History, () => Where, () => Now);
            Teleport.Arrived += Recorder.Expect;
        }

        public void Raise(TeleportPhase phase) => Teleport.Receive(new TeleportProgressed(phase, "", true));

        public void Wait(double seconds)
        {
            for (double t = 0; t < seconds; t += 0.25)
            {
                Now += TimeSpan.FromSeconds(0.25);
                Teleport.Tick();
                Recorder.Tick();
            }
        }

        public void Cross(string region)
        {
            Where = new(region, new Vector3(1, 1, 25), Grid);
            Teleport.Receive(new SimConnected(There, 256, 256));
            Teleport.Receive(new MovementComplete(There));
        }

        public void ArriveFar()
        {
            Where = new("Far Region", new Vector3(10, 20, 30), Grid);
            Teleport.Receive(new SimConnected(There, 256, 256));
            Raise(TeleportPhase.Finished);
            Teleport.Receive(new MovementComplete(There));
        }
    }

    public static TheoryData<string> Ways => ["location", "map", "landmark", "home", "offer", "script"];

    [Theory]
    [MemberData(nameof(Ways))]
    public void Every_way_of_teleporting_is_one_entry(string way)
    {
        var r = new Rig();
        switch (way)
        {
            case "location": Assert.True(r.Teleport.ToRegion("Far Region", new Vector3(10, 20, 30))); break;
            case "map": Assert.True(r.Teleport.ToHandle(There.Handle, new Vector3(10, 20, 30))); break;
            case "landmark": Assert.True(r.Teleport.ToLandmark(Guid.NewGuid())); break;
            case "home": Assert.True(r.Teleport.Home()); break;
            case "offer":
                r.Teleport.Receive(new TeleportOffered(Guid.NewGuid(), "Test User", Guid.NewGuid(), new MessageBody("come", MessageChannel.Lure)));
                Assert.True(r.Teleport.Accept(r.Teleport.Offers[0].From));
                break;
        }
        r.Raise(TeleportPhase.Started);
        r.ArriveFar();
        r.Raise(TeleportPhase.Finished);   // a second finish is the same arrival
        r.Wait(10);
        var entry = Assert.Single(r.History.Entries);
        Assert.Equal("Far Region", entry.Region);
        Assert.Equal(new Vector3(10, 20, 30), entry.Position);
        Assert.Equal(Grid, entry.Grid);
        Assert.Equal(Noon, entry.At);
    }

    [Fact]
    public void The_row_menus_of_Places_and_its_Delete_and_F2_keys()
    {
        Assert.Equal(["teleport", "map", "rename", "trash"], PlaceLists.LandmarkMenu(PlaceRowKind.Landmark, true, true).Select(e => e.Id));
        Assert.Equal(["rename", "trash"], PlaceLists.LandmarkMenu(PlaceRowKind.Folder, true, true).Select(e => e.Id));
        Assert.Empty(PlaceLists.LandmarkMenu(PlaceRowKind.Loading, true, true));
        Assert.Equal([false, false], PlaceLists.LandmarkMenu(PlaceRowKind.Folder, false, false).Select(e => e.Enabled));
        Assert.Equal([("teleport", true), ("map", false)], PlaceLists.HistoryMenu(false).Select(e => (e.Id, e.Enabled)));
        Assert.Equal("trash", PlaceLists.KeyCommand(PlaceRowKind.Landmark, delete: true, f2: false));
        Assert.Equal("rename", PlaceLists.KeyCommand(PlaceRowKind.Folder, delete: false, f2: true));
        Assert.Null(PlaceLists.KeyCommand(null, delete: true, f2: false));
        Assert.Null(PlaceLists.KeyCommand(PlaceRowKind.Landmark, delete: false, f2: false));
    }

    [Fact]
    public void A_teleport_inside_the_region_is_one_entry()
    {
        var r = new Rig();
        Assert.True(r.Teleport.ToRegion("Example Region", new Vector3(50, 60, 25)));
        r.Raise(TeleportPhase.Started);
        r.Where = new("Example Region", new Vector3(50, 60, 25), Grid);
        r.Raise(TeleportPhase.Local);
        r.Wait(10);
        Assert.Equal(new Vector3(50, 60, 25), Assert.Single(r.History.Entries).Position);
    }

    [Fact]
    public void Logging_in_is_one_entry_once_the_place_is_known()
    {
        var r = new Rig { Where = null };
        r.Recorder.Expect();
        r.Wait(8);
        Assert.Empty(r.History.Entries);
        r.Where = new("Example Region", new Vector3(128, 128, 25), Grid);
        r.Wait(8);
        Assert.Equal("Example Region", Assert.Single(r.History.Entries).Region);
    }

    [Fact]
    public void Walking_over_a_border_is_not_recorded()
    {
        var r = new Rig();
        r.Cross("Next Region");
        r.Wait(10);
        Assert.Empty(r.History.Entries);
    }

    [Fact]
    public void A_border_crossed_just_after_arriving_leaves_the_arrival_as_it_was()
    {
        var r = new Rig();
        Assert.True(r.Teleport.ToHandle(There.Handle, new Vector3(10, 20, 30)));
        r.ArriveFar();
        r.Wait(1);
        r.Where = new("Next Region", new Vector3(1, 1, 25), Grid);
        r.Wait(10);
        Assert.Equal("Far Region", Assert.Single(r.History.Entries).Region);
    }

    [Fact]
    public void A_failed_or_cancelled_teleport_is_not_recorded()
    {
        var r = new Rig();
        Assert.True(r.Teleport.ToRegion("Far Region", new Vector3(10, 20, 30)));
        r.Raise(TeleportPhase.Failed);
        r.Teleport.Dismiss();
        Assert.True(r.Teleport.ToRegion("Far Region", new Vector3(10, 20, 30)));
        Assert.True(r.Teleport.Cancel());
        r.Wait(30);
        Assert.Empty(r.History.Entries);
    }

    [Fact]
    public void Two_arrivals_are_two_entries_newest_first()
    {
        var r = new Rig();
        r.Recorder.Expect();
        r.Wait(5);
        Assert.True(r.Teleport.ToHandle(There.Handle, new Vector3(10, 20, 30)));
        r.ArriveFar();
        r.Wait(5);
        Assert.Equal(["Far Region", "Example Region"], r.History.Entries.Select(e => e.Region));
    }

    [Fact]
    public void An_arrival_still_being_placed_is_kept_when_the_session_ends()
    {
        var r = new Rig();
        r.Recorder.Expect();
        r.Wait(1);
        r.Recorder.Flush();
        Assert.Single(r.History.Entries);
    }

    // ---------------- kept between logins ----------------

    [Fact]
    public void The_history_is_kept_for_its_account_and_grid()
    {
        string dir = Folder();
        var first = new PlaceHistory(dir, Grid, Account);
        first.Add(Entry("One", Noon));
        first.Add(Entry("Two", Noon.AddMinutes(1), "other.example.org:9000"));
        var again = new PlaceHistory(dir, Grid, Account);
        Assert.Equal(first.Entries, again.Entries);
        Assert.Equal("Two", again.Entries[0].Region);
        Assert.Empty(new PlaceHistory(dir, "other.example.org:9000", Account).Entries);
        Assert.Empty(new PlaceHistory(dir, Grid, Guid.NewGuid()).Entries);
    }

    [Fact]
    public void The_history_keeps_the_newest_five_hundred()
    {
        var h = new PlaceHistory(null, Grid, Account);
        for (int i = 0; i < PlaceHistory.Limit + 3; i++)
            h.Add(Entry("R" + i, Noon.AddSeconds(i)));
        Assert.Equal(500, PlaceHistory.Limit);
        Assert.Equal(PlaceHistory.Limit, h.Entries.Count);
        Assert.Equal("R502", h.Entries[0].Region);
        Assert.Equal("R3", h.Entries[^1].Region);
    }

    [Fact]
    public void Clearing_the_history_clears_the_file()
    {
        string dir = Folder();
        var h = new PlaceHistory(dir, Grid, Account);
        h.Add(Entry("One", Noon));
        int changed = 0;
        h.Changed += () => changed++;
        h.Clear();
        Assert.Empty(h.Entries);
        Assert.Equal(1, changed);
        Assert.Empty(new PlaceHistory(dir, Grid, Account).Entries);
    }

    [Fact]
    public void A_damaged_history_file_is_an_empty_history()
    {
        string dir = Folder();
        var h = new PlaceHistory(dir, Grid, Account);
        h.Add(Entry("One", Noon));
        File.WriteAllText(h.FilePath!, "not json {");
        Assert.Empty(new PlaceHistory(dir, Grid, Account).Entries);
    }

    // ---------------- the history list ----------------

    [Fact]
    public void The_history_is_grouped_by_day_newest_first_and_filtered()
    {
        var entries = new[]
        {
            Entry("Alpha", Noon), Entry("Beta", Noon.AddHours(-1)), Entry("Gamma", Noon.AddDays(-1)),
            Entry("Delta", Noon.AddDays(-8), "other.example.org:9000"),
        };
        var days = PlaceLists.Days(entries, "", Noon);
        Assert.Equal([PlaceDayKind.Today, PlaceDayKind.Yesterday, PlaceDayKind.Date], days.Select(d => d.Kind));
        Assert.Equal(["Alpha", "Beta"], days[0].Entries.Select(e => e.Region));
        Assert.Equal(new DateTime(2026, 1, 2), days[2].Date);
        Assert.Equal("Gamma", Assert.Single(Assert.Single(PlaceLists.Days(entries, "gam", Noon)).Entries).Region);
        Assert.Equal("Delta", Assert.Single(Assert.Single(PlaceLists.Days(entries, "other.example", Noon)).Entries).Region);
        Assert.Empty(PlaceLists.Days(entries, "nothing", Noon));
    }

    // ---------------- the landmarks list ----------------

    private static readonly Guid Marks = Guid.Parse("00000000-0000-4000-8000-2000000000aa");
    private static readonly Guid Shops = Guid.Parse("00000000-0000-4000-8000-2000000000bb");

    private static (InventoryModel Model, List<Guid> Asked) Landmarks()
    {
        var asked = new List<Guid>();
        var model = new InventoryModel((f, _) => asked.Add(f), 8);
        var skeleton = Skeleton();
        model.Apply(skeleton with
        {
            Folders = [.. skeleton.Folders,
                new InventoryFolderData(Marks, Root, "Landmarks", FolderKind.Landmark, 1),
                new InventoryFolderData(Shops, Marks, "Shops", FolderKind.None, 1)],
        });
        return (model, asked);
    }

    private static InventoryItemData Mark(string name, Guid parent, string description = "") =>
        new(Guid.NewGuid(), parent, name, ItemKind.Landmark, 3, 3, 0, Noon, null, description, Guid.NewGuid());

    // a folder's answer lists its subfolders too, or the model takes them to be gone
    private static InventoryFolderFetched Contents(Guid folder, params InventoryItemData[] items)
    {
        InventoryFolderData[] folders = folder == Marks ? [new(Shops, Marks, "Shops", FolderKind.None, 1)] : [];
        return new(folder, true, 2, folders.Length + items.Length, folders, items);
    }

    [Fact]
    public void Folders_not_yet_loaded_are_asked_for_and_say_so()
    {
        var (model, asked) = Landmarks();
        var list = PlaceLists.Landmarks(model, "");
        Assert.Equal([Marks, Shops], asked);
        Assert.False(list.Complete);
        Assert.False(list.Failed);
        Assert.Contains(list.Rows, row => row.Kind == PlaceRowKind.Loading && row.Folder == Marks);
        Assert.Contains(list.Rows, row => row.Kind == PlaceRowKind.Folder && row.Name == "Shops");
        model.Apply(Contents(Marks, Mark("Beach", Marks)));
        Assert.False(PlaceLists.Landmarks(model, "").Complete);   // Shops is still on its way
        model.Apply(Contents(Shops, Mark("Hats", Shops, "Far Region (1, 2, 3) @ http://other.example.org:9000")));
        list = PlaceLists.Landmarks(model, "");
        Assert.True(list.Complete);
        Assert.Equal([(PlaceRowKind.Folder, "Shops", 0), (PlaceRowKind.Landmark, "Hats", 1), (PlaceRowKind.Landmark, "Beach", 0)],
            list.Rows.Select(row => (row.Kind, row.Name, row.Depth)));
        Assert.Equal("other.example.org:9000", list.Rows[1].Grid);
        Assert.Null(list.Rows[2].Grid);
    }

    [Fact]
    public void A_folder_the_grid_could_not_give_is_said_and_can_be_asked_again()
    {
        var (model, asked) = Landmarks();
        PlaceLists.Landmarks(model, "");
        model.Apply(Contents(Marks));
        model.Apply(new InventoryFolderFetched(Shops, false, -1, -1, [], []));
        var list = PlaceLists.Landmarks(model, "");
        Assert.False(list.Complete);
        Assert.True(list.Failed);
        Assert.Contains(list.Rows, row => row.Kind == PlaceRowKind.Failed && row.Folder == Shops);
        PlaceLists.Retry(model);
        Assert.Equal(2, asked.Count(f => f == Shops));
    }

    [Fact]
    public void The_filter_keeps_matching_landmarks_with_their_folders()
    {
        var (model, _) = Landmarks();
        PlaceLists.Landmarks(model, "");
        model.Apply(Contents(Marks, Mark("Beach", Marks)));
        model.Apply(Contents(Shops, Mark("Hats", Shops), Mark("Shoes", Shops)));
        Assert.Equal(["Shops", "Hats"], PlaceLists.Landmarks(model, "hat").Rows.Select(r => r.Name));
        Assert.Equal(["Shops", "Hats", "Shoes"], PlaceLists.Landmarks(model, "shop").Rows.Select(r => r.Name));
        Assert.Empty(PlaceLists.Landmarks(model, "zzz").Rows);
    }

    [Fact]
    public void Before_the_inventory_arrives_the_list_is_not_complete()
    {
        var list = PlaceLists.Landmarks(new InventoryModel(), "");
        Assert.False(list.Complete);
        Assert.Empty(list.Rows);
    }

    // ---------------- the landmark without a region handle ----------------

    [Fact]
    public void A_landmark_with_no_region_handle_is_read()
    {
        var region = Guid.NewGuid();
        var lm = LandmarkAsset.Parse(Encoding.UTF8.GetBytes($"Landmark version 2\nregion_id {region}\nlocal_pos 1 2 3\n"));
        Assert.NotNull(lm);
        Assert.Equal(region, lm!.RegionId);
        Assert.Equal(new Vector3(1, 2, 3), lm.Position);
        Assert.Equal(0UL, lm.RegionHandle);
    }

    [Fact]
    public void A_landmark_with_a_bad_region_handle_is_not_read() =>
        Assert.Null(LandmarkAsset.Parse(Encoding.UTF8.GetBytes($"Landmark version 2\nregion_id {Guid.NewGuid()}\nlocal_pos 1 2 3\nregion_handle soon\n")));

    // ---------------- show on map ----------------

    [Fact]
    public void A_known_handle_is_chosen_on_the_map()
    {
        var map = new WorldMapModel(new MapLinks());
        map.ShowSpot(There.Handle, new Vector3(10, 20, 30));
        Assert.Equal(There.Handle, map.Selected?.Handle);
        Assert.Equal(new Vector3(10, 20, 30), map.Selected?.Local);
        Assert.Equal(300000 * 256.0 + 10, map.CentreX);
    }

    [Fact]
    public void A_region_known_only_by_its_id_is_asked_for_and_then_chosen()
    {
        var asked = new List<Guid>();
        var map = new WorldMapModel(new MapLinks { RequestHandle = asked.Add });
        var region = Guid.NewGuid();
        map.ShowRegionId(region, new Vector3(10, 20, 30));
        Assert.Equal([region], asked);
        Assert.Null(map.Selected);
        map.Receive(new RegionHandleFound(Guid.NewGuid(), There.Handle));   // somebody else's answer
        Assert.Null(map.Selected);
        map.Receive(new RegionHandleFound(region, There.Handle));
        Assert.Equal(There.Handle, map.Selected?.Handle);
    }

    [Fact]
    public void A_late_answer_does_not_move_the_map_off_a_place_chosen_since()
    {
        var map = new WorldMapModel(new MapLinks());
        var region = Guid.NewGuid();
        map.ShowRegionId(region, new Vector3(10, 20, 30));
        map.ShowSpot(Here.Handle, new Vector3(1, 2, 3));
        map.ShowRegionId(region, new Vector3(10, 20, 30));
        map.ShowDestination("Somewhere", new Vector3(5, 5, 5));
        map.Receive(new RegionHandleFound(region, There.Handle));
        Assert.Equal(Here.Handle, map.Selected?.Handle);
    }

    [Fact]
    public void A_region_the_grid_does_not_place_is_said()
    {
        var now = Noon;
        var map = new WorldMapModel(new MapLinks(), clock: () => now);
        var region = Guid.NewGuid();
        map.ShowRegionId(region, Vector3.Zero);
        map.Receive(new RegionHandleFound(region, 0));
        Assert.Equal("map.place_not_found", map.Status?.Key);
        map.ShowRegionId(region, Vector3.Zero);
        Assert.Null(map.Status);
        now += WorldMapModel.SearchTimeout;
        map.Update(800, 600);
        Assert.Equal("map.place_not_found", map.Status?.Key);
    }
}
