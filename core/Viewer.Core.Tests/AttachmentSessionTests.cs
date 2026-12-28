// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Diagnostics;
using Viewer.Core.Inventory;
using Viewer.Core.Session;
using Viewer.Core.World;
using Viewer.Shell.Outfit;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The session against a region that attaches, replaces, refuses, drops and is logged out of: the viewer's list, the current
/// outfit folder and what the region has attached end up the same. Time is the test's own; every test builds its own region
/// and session, so the class runs in parallel.
/// </summary>
public partial class AttachmentSessionTests
{
    private static readonly SimRef Here = new(1099511628032256UL, "Example Region");
    private static readonly SimRef There = new(1099511628032257UL, "Next Region");
    private static Guid Id(int n) => Guid.Parse($"40000000-0000-4000-8000-{n:x12}");
    private static readonly Guid Owner = Id(900), Root = Id(901), Cof = Id(902), Objects = Id(903), LibOwner = Id(904), LibRoot = Id(905);
    private const int Items = 5;

    /// <summary>The grid's side: what is attached and what the current outfit folder links to, kept across logins.</summary>
    private sealed class Region
    {
        public readonly Dictionary<Guid, int> Attached = new();          // item -> point
        public readonly Dictionary<Guid, Guid> Links = new();            // link -> item
        public Func<bool> RefuseAttach = () => false, RefuseDetach = () => false;
        public readonly HashSet<Guid> Broken = new();   // items this region never attaches, and never says so
        public readonly HashSet<Guid> Late = new();     // attached, and not shown to a client logging in until it asks
        public int Version = 1, NextLink = 1;
        public static int SavedPoint(Guid item) => item == Id(5) ? 2 : 6;
    }

    private sealed class Client
    {
        private readonly Region _region;
        private readonly FakeTransport _fake = new();
        private readonly Queue<ChangeOutfitCommand> _commands = new();
        private readonly Dictionary<Guid, uint> _locals = new();
        private uint _nextLocal = 100;
        private int _answered;
        private DateTime _now;
        private SimRef _here = Here;
        public readonly ViewerSession Session;
        public readonly List<AttachmentNotConfirmed> Problems = new();
        public bool RefusedHere;   // a restraint or an add-on refuses every attach in the viewer itself
        private readonly Dictionary<Guid, ObjectUpdated> _shown = new();

        /// <summary>Delivers again, late, the last update the region sent for this item's object.</summary>
        public SimRef At => _here;

        public bool Replay(Guid item)
        {
            if (!_shown.TryGetValue(item, out var update))
                return false;
            _fake.Raise(update);
            return true;
        }

        public Client(Region region, DateTime now)
        {
            _region = region;
            _now = now;
            _fake.OnCommand = c =>
            {
                if (c is ChangeOutfitCommand change)
                {
                    if (RefusedHere && change.Change.Attach.Count > 0)
                        return CommandDispatch.NotSent("test.refused");
                    _commands.Enqueue(change);
                }
                return CommandDispatch.Handed;
            };
            Session = new ViewerSession(new SessionOptions { LoginUri = "http://grid.invalid/" }, _fake, new CoreLog(new ListSink(), "test"))
            {
                AttachmentTimer = false,
                AttachmentClock = () => _now,
            };
            Session.AttachmentNotConfirmed += Problems.Add;
            Assert.True(Session.LoginAsync(new LoginCredentials("Test", "User", new Secret("pw-not-real", SensitiveKind.PasswordDigest)), CancellationToken.None).Result.Ok);
            _fake.DriveToInWorld(Here);
            _fake.Raise(new InventorySkeletonReceived(Owner, Root, LibOwner, LibRoot,
                new[]
                {
                    new InventoryFolderData(Root, Guid.Empty, "", FolderKind.Root), new InventoryFolderData(Cof, Root, "Current Outfit", FolderKind.CurrentOutfit),
                    new InventoryFolderData(Objects, Root, "Objects", FolderKind.Object),
                },
                new[] { new InventoryFolderData(LibRoot, Guid.Empty, "", FolderKind.Root) }));
            _fake.Raise(new InventoryFolderFetched(Objects, true, 2, Items, Array.Empty<InventoryFolderData>(),
                Enumerable.Range(1, Items).Select(n => new InventoryItemData(Id(n), Objects, "object " + n, ItemKind.Object, 6, 6, 0, null)).ToList()));
            _fake.Raise(new AvatarUpdated(Here, new AvatarData(1, Session.AgentId, "Test User", new Vector3(128, 128, 25), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f))));
            foreach (var item in _region.Attached.Keys.ToArray())
                if (!_region.Late.Contains(item))
                    Show(item);
            Answer();
        }

        public IReadOnlySet<Guid> Attached() => Session.World.AttachedItems(Session.AgentId);

        public OutfitActions Outfit()
        {
            Read();   // as a window does before it offers anything
            return new(Session.Inventory, Session.Actions.Submit, Attached, stillArriving: Session.StillArriving);
        }

        public void Show(Guid item)
        {
            var local = _locals.TryGetValue(item, out var had) ? had : _locals[item] = _nextLocal++;
            var update = new ObjectUpdated(_here, new PrimData(local, Guid.NewGuid(), 1, _region.Attached[item], Vector3.Zero, Quaternion.Identity, Vector3.One,
                AttachItemId: item), true, null);
            _shown[item] = update;
            _fake.Raise(update);
        }

        /// <summary>The same world is emptied for another region; its objects arrive <paramref name="after"/> seconds later.</summary>
        public void CrossTo(SimRef sim, int after, Action? meanwhile = null)
        {
            _fake.Raise(new SimConnected(sim, 256, 256));
            _fake.CurrentSim = sim;
            _fake.Raise(new MovementComplete(sim));
            _locals.Clear();
            _here = sim;
            _fake.Raise(new AvatarUpdated(_here, new AvatarData(1, Session.AgentId, "Test User", new Vector3(128, 128, 25), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f))));
            Run(after);
            meanwhile?.Invoke();
            foreach (var item in _region.Attached.Keys.ToArray())
                Show(item);
        }

        public void Hide(Guid item)
        {
            if (_locals.Remove(item, out var local))
                _fake.Raise(new ObjectsKilled(_here, [local]));
        }

        public void TakeOff(Guid item)
        {
            _region.Attached.Remove(item);
            Hide(item);
        }

        private void Carry(OutfitChange change)
        {
            // what the adapter says before it sends anything
            if (change.Attach.Count > 0 || change.Detach.Count > 0)
                _fake.Raise(new AttachmentsAsked(change.Attach.Select(a => a.ItemId).ToList(), change.Detach,
                    change.Attach.Select(a => a.ItemId).Except(change.Create.Where(l => !l.IsFolder).Select(l => l.TargetId)).ToList()));
            foreach (var link in change.RemoveLinks)
                _region.Links.Remove(link);
            foreach (var made in change.Create)
                _region.Links[Id(10000 + _region.NextLink++)] = made.TargetId;
            foreach (var a in change.Attach)
            {
                if (_region.Attached.ContainsKey(a.ItemId) || _region.Broken.Contains(a.ItemId) || _region.RefuseAttach())
                    continue;
                int point = a.Point == 0 ? Region.SavedPoint(a.ItemId) : a.Point;
                if (!a.Add)
                    foreach (var other in _region.Attached.Where(kv => kv.Value == point).Select(kv => kv.Key).ToArray())
                        TakeOff(other);
                _region.Attached[a.ItemId] = point;
                Show(a.ItemId);
            }
            foreach (var item in change.Detach)
                if (!_region.RefuseDetach())
                    TakeOff(item);
            _region.Version++;
            _fake.Raise(new OutfitCommandFinished(false, true, "", _region.Version));
        }

        public void Answer()
        {
            while (_answered < _fake.FolderRequests.Count)
            {
                if (_fake.FolderRequests[_answered++].Folder != Cof)
                    continue;
                _fake.Raise(new InventoryFolderFetched(Cof, true, _region.Version, _region.Links.Count, Array.Empty<InventoryFolderData>(),
                    _region.Links.Select(l => new InventoryItemData(l.Key, Cof, "object", ItemKind.Link, 24, 6, 0, null, l.Value)).ToList()));
            }
        }

        /// <summary>Runs the client for so many seconds of its own time.</summary>
        public DateTime Run(int seconds = 45)
        {
            for (int i = 0; i < seconds; i++)
            {
                while (_commands.Count > 0)
                    Carry(_commands.Dequeue().Change);
                Answer();
                _now = _now.AddSeconds(1);
                Session.CheckAttachments(_now);
                Answer();
            }
            return _now;
        }

        public void Read()
        {
            if (Session.Inventory.LoadState(Cof) != FolderLoad.Loaded)
                Session.Inventory.EnsureLoaded(Cof);
            Answer();
        }

        /// <param name="kept">Items that may be listed without being attached: the region did not confirm them.</param>
        public void AssertAgrees(string what, IReadOnlySet<Guid>? kept = null)
        {
            Read();
            var server = _region.Attached.Keys.Order().ToArray();
            var listed = _region.Links.Values.Where(id => _region.Attached.ContainsKey(id) || kept?.Contains(id) != true).Order().ToArray();
            Assert.True(server.SequenceEqual(listed), $"{what}: folder {Names(_region.Links.Values)} attached {Names(server)}");
            Assert.True(server.SequenceEqual(Attached().Order()), $"{what}: viewer sees {Names(Attached())} attached {Names(server)}");
            var shown = WornList.Items(Session.Inventory, Attached());
            var expected = server;   // an object the outfit links to that is not attached is not worn
            Assert.True(expected.SequenceEqual(shown.Order()), $"{what}: listed {Names(shown)} want {Names(expected)}");
        }

        public static string Names(IEnumerable<Guid> ids) => "[" + string.Join(",", ids.Select(g => g.ToString()[^2..]).Order()) + "]";
    }

    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Wearing_a_second_object_on_the_same_point_stops_listing_the_first()
    {
        var region = new Region();
        var c = new Client(region, T0);
        Assert.True(c.Outfit().Wear(Id(1)).Submitted);
        c.Run(5);
        Assert.True(c.Outfit().Wear(Id(2)).Submitted);
        c.Run(8);
        Assert.Equal(new[] { Id(2) }, region.Attached.Keys.ToArray());
        c.AssertAgrees("after wearing the second");
        Assert.False(c.Outfit().IsWorn(Id(1)));
        Assert.True(c.Outfit().CanWear(Id(1)));
        Assert.Empty(c.Problems);
    }

    [Fact]
    public void Add_keeps_both_on_one_point_also_after_a_relog()
    {
        var region = new Region();
        var c = new Client(region, T0);
        c.Outfit().Wear(Id(1));
        c.Run(5);
        c.Outfit().Add(Id(2));
        var now = c.Run(8);
        c.AssertAgrees("added");
        var again = new Client(region, now);
        again.Run();
        again.AssertAgrees("after the relog");
        Assert.Equal(2, region.Attached.Count);
    }

    [Fact]
    public void A_refused_attach_is_reported_and_not_listed()
    {
        var region = new Region { RefuseAttach = () => true };
        var c = new Client(region, T0);
        c.Outfit().Wear(Id(1));
        c.Run(15);
        c.AssertAgrees("refused");
        Assert.Empty(region.Links);
        var problem = Assert.Single(c.Problems);
        Assert.Equal((Id(1), "object 1", false), (problem.ItemId, problem.Name, problem.Detach));
    }

    [Fact]
    public void A_refused_detach_is_reported_and_the_object_listed_again()
    {
        var region = new Region();
        var c = new Client(region, T0);
        c.Outfit().Wear(Id(1));
        c.Run(5);
        region.RefuseDetach = () => true;
        c.Outfit().Detach(Id(1));
        c.Run(20);
        c.AssertAgrees("refused detach");
        Assert.Single(region.Attached);
        Assert.True(Assert.Single(c.Problems).Detach);
    }

    [Fact]
    public void A_linked_object_the_region_did_not_attach_at_login_is_attached_again()
    {
        var region = new Region();
        region.Links[Id(10001)] = Id(1);
        region.Links[Id(10002)] = Id(2);
        region.NextLink = 3;
        var c = new Client(region, T0);
        c.Run();
        c.AssertAgrees("login");
        Assert.Equal(new[] { Id(1), Id(2) }, region.Attached.Keys.Order().ToArray());   // both, on one point: added, not replaced
    }

    private static Region TwoListedOnOnePoint()
    {
        var region = new Region();
        region.Links[Id(10001)] = Id(1);
        region.Links[Id(10002)] = Id(2);
        region.NextLink = 3;
        return region;
    }

    private static Guid[] Listed(Region region) => region.Links.Values.Order().ToArray();

    [Fact]
    public void A_login_where_one_attachment_never_arrives_keeps_it_listed_and_says_so_once()
    {
        var region = TwoListedOnOnePoint();
        region.Broken.Add(Id(2));
        var c = new Client(region, T0);
        c.Run(60);
        c.CrossTo(new SimRef(1099511628032512UL, "Other Region"), after: 2);
        c.Run(60);
        Assert.Equal(new[] { Id(1), Id(2) }, Listed(region));
        Assert.Equal(new[] { Id(1) }, region.Attached.Keys.ToArray());
        Assert.Equal(Id(2), Assert.Single(c.Problems).ItemId);
    }

    [Fact]
    public void A_login_where_attachments_arrive_after_they_were_given_up_keeps_them_listed()
    {
        var region = TwoListedOnOnePoint();
        region.Broken.Add(Id(2));
        var c = new Client(region, T0);
        c.Run(60);
        region.Attached[Id(2)] = 6;
        c.Show(Id(2));
        c.Run(20);
        Assert.Equal(new[] { Id(1), Id(2) }, Listed(region));
        c.AssertAgrees("after the late arrival");
    }

    [Fact]
    public void A_login_in_a_restrained_viewer_that_may_not_attach_keeps_the_outfit_listed()
    {
        var region = TwoListedOnOnePoint();
        var c = new Client(region, T0) { RefusedHere = true };
        c.Run(60);
        Assert.Equal(new[] { Id(1), Id(2) }, Listed(region));
    }

    [Fact]
    public void A_point_with_something_on_it_is_known_to_be_in_use_HUD_places_included()
    {
        var region = new Region();
        var c = new Client(region, T0);
        c.Outfit().Wear(Id(1));
        c.Outfit().Attach(Id(2), 35, add: false);
        c.Run(8);
        var self = c.Session.AgentId;
        Assert.True(c.Session.World.AttachmentPointInUse(self, 6));
        Assert.True(c.Session.World.AttachmentPointInUse(self, 35));
        Assert.False(c.Session.World.AttachmentPointInUse(self, 2));
        Assert.False(c.Session.World.AttachmentPointInUse(self, 6, except: Id(1)));
    }

    [Fact]
    public void Double_click_wears_an_object_and_a_second_one_takes_it_off()
    {
        var region = new Region();
        var c = new Client(region, T0);
        c.Outfit().DoubleClick(Id(1));
        c.Run();
        c.AssertAgrees("after the first double-click");
        Assert.Contains(Id(1), c.Attached());
        c.Outfit().DoubleClick(Id(1));
        c.Run();
        c.AssertAgrees("after the second double-click");
        Assert.Empty(region.Attached);
        Assert.Empty(region.Links);
    }

    [Fact]
    public void A_hud_is_seen_as_worn_and_its_link_left_alone()
    {
        var region = new Region();
        var c = new Client(region, T0);
        c.Outfit().Attach(Id(1), 35, add: false);   // a HUD place
        var now = c.Run();
        Assert.Contains(Id(1), c.Attached());
        Assert.Equal(new[] { Id(1) }, region.Links.Values.ToArray());
        var again = new Client(region, now);
        again.Run();
        again.AssertAgrees("after the relog");
        Assert.Empty(c.Problems);
        Assert.Empty(again.Problems);
        again.Outfit().DoubleClick(Id(1));
        again.Run(10);
        Assert.Empty(region.Attached);
    }

    [Fact]
    public void A_region_change_that_empties_the_world_removes_no_link()
    {
        var region = new Region();
        var c = new Client(region, T0);
        c.Outfit().Wear(Id(1));
        c.Run(6);
        c.CrossTo(new SimRef(1099511628032512UL, "Other Region"), after: 6);
        Assert.Equal(new[] { Id(1) }, region.Links.Values.ToArray());
        c.Run();
        c.AssertAgrees("after the region change");
        Assert.Empty(c.Problems);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void Random_wearing_refusals_drops_and_relogs_always_end_with_the_lists_agreeing(int seed)
    {
        var random = new Random(seed);
        var region = new Region();
        region.RefuseAttach = () => random.Next(6) == 0;
        region.RefuseDetach = () => random.Next(6) == 0;
        var c = new Client(region, T0);
        var now = T0;
        var steps = new List<string>();
        var unconfirmed = new HashSet<Guid>();
        for (int step = 0; step < 30; step++)
        {
            var item = Id(1 + random.Next(Items));
            switch (random.Next(12))
            {
                case 0: steps.Add($"wear {Client.Names([item])} {c.Outfit().Wear(item).Submitted}"); break;
                case 1: steps.Add($"add {Client.Names([item])} {c.Outfit().Add(item).Submitted}"); break;
                case 2: int point = 1 + random.Next(3); steps.Add($"attach {Client.Names([item])} to {point} {c.Outfit().Attach(item, point, false).Submitted}"); break;
                case 3: steps.Add($"detach {Client.Names([item])} {c.Outfit().Detach(item).Submitted}"); break;
                case 4:
                    if (region.Attached.Count > 0)
                    {
                        var dropped = region.Attached.Keys.Order().ElementAt(random.Next(region.Attached.Count));
                        c.TakeOff(dropped);
                        steps.Add($"region drops {Client.Names([dropped])}");
                    }
                    break;
                case 5:
                    foreach (var gone in region.Attached.Keys.Order().Where(_ => random.Next(3) == 0).ToArray())
                        region.Attached.Remove(gone);
                    c = new Client(region, now);
                    steps.Add("relog");
                    break;
                case 6:   // this object's rez is delayed past every wait, or comes through again
                    if (!region.Broken.Remove(item))
                        region.Broken.Add(item);
                    steps.Add($"{(region.Broken.Contains(item) ? "delay" : "deliver")} {Client.Names([item])}");
                    break;
                case 7:   // a new login, and a double-click before the first look
                    var listed = region.Links.Values.Contains(item) && !region.Attached.ContainsKey(item);
                    c = new Client(region, now);
                    var clicked = c.Outfit().DoubleClick(item)!.Submitted;
                    now = c.Run();
                    if (listed)
                        Assert.Contains(item, region.Links.Values);   // a link there before the request is never removed
                    steps.Add($"relog, double-click {Client.Names([item])} {clicked}");
                    break;
                case 8:
                    steps.Add($"attach {Client.Names([item])} to a HUD point {c.Outfit().Attach(item, 31 + random.Next(3), false).Submitted}");
                    break;
                case 9:   // an update of an object that has left arrives late
                    if (!region.Attached.ContainsKey(item))
                        steps.Add($"late update {Client.Names([item])} {c.Replay(item)}");
                    break;
                case 10:
                    c.CrossTo(c.At == Here ? There : Here, random.Next(5));
                    steps.Add("change of region");
                    break;
                default: steps.Add("wait"); break;
            }
            now = c.Run();
            unconfirmed.UnionWith(c.Problems.Where(p => !p.Detach).Select(p => p.ItemId));
            c.AssertAgrees($"seed {seed}, after: {string.Join("; ", steps)}", unconfirmed);
        }
    }
}
