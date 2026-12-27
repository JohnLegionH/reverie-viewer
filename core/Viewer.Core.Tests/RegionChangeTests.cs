// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Actions;
using Viewer.Core.Diagnostics;
using Viewer.Core.Interaction;
using Viewer.Core.Session;
using Viewer.Core.World;
using Viewer.Shell;
using Viewer.Shell.Build;
using Viewer.Shell.Notifications;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The agent walks across a border: another world becomes the current one, and the same local number in it is another object.
/// What was asked, chosen or held in the region left acts on nothing there, and picking and Build read the region entered.
/// </summary>
public class RegionChangeTests
{
    private static SimRef Cell(int x, int y, string name) => new((ulong)(x * 256L) << 32 | (ulong)(y * 256L), name);

    private static readonly SimRef Home = Cell(1000, 1000, "Home");
    private static readonly SimRef East = Cell(1001, 1000, "East");

    private static Guid G(uint n) => new((int)n, 0, 0, new byte[8]);

    private sealed class Rig : IDisposable
    {
        public ViewerSession S = null!;
        public FakeTransport T = null!;
        public InteractionController C = null!;
        public EditController Edit = null!;
        public readonly List<ActionIntent> Sent = new();
        public readonly List<Notification> Asked = new();

        public static async Task<Rig> Start()
        {
            var t = new FakeTransport();
            var s = new ViewerSession(new SessionOptions { LoginUri = "http://grid.example:8002/", Neighbours = true }, t, new CoreLog(new ListSink(), "test"));
            await s.LoginAsync(new LoginCredentials("Test", "Resident", new Secret("pw", SensitiveKind.PasswordDigest)), CancellationToken.None);
            t.DriveToInWorld(Home);
            t.ConnectedSimulatorCount++;
            t.Raise(new SimConnected(East, 256, 256));   // a child circuit: East is a neighbour
            var r = new Rig { S = s, T = t };
            ActionResult Submit(ActionIntent i) { r.Sent.Add(i); return new ActionResult(ActionStatus.Sent, r.Sent.Count); }
            var hooks = new SocialHooks(_ => { }, _ => { }, _ => { }, _ => { }, () => { });
            // made as the viewer makes them: each asks for the region the agent is in
            r.C = new InteractionController(() => s.World, Submit, s.AgentId, hooks, _ => false);
            r.Edit = new EditController(() => s.World, Submit);
            r.C.ConfirmationRequested += r.Asked.Add;
            r.T.Raise(new AvatarUpdated(Home, new AvatarData(500, s.AgentId, "Test Resident", new Vector3(100, 100, 21), Quaternion.Identity, Vector3.One)));
            return r;
        }

        /// <summary>Local number 1 in a region: a different object in each.</summary>
        public void Prim(SimRef sim, uint flags) =>
            T.Raise(new ObjectUpdated(sim, new PrimData(1, sim == Home ? G(1) : G(2), 0, 0, new Vector3(50, 50, 30), Quaternion.Identity,
                new Vector3(2, 2, 2), Interaction: new PrimInteraction(0, flags)), false, null));

        /// <summary>A ray down on the spot of the agent's region where the prim is, in the scene's frame (as the camera's rays are).</summary>
        public PickResult Down() =>
            ObjectPicker.Pick(S.World, new PickRay(new Vector3(50, 50, 60) + S.World.OriginOffset, new Vector3(0, 0, -1)), (_, _) => 20f, ignoreAgent: S.AgentId);

        public void Walk()
        {
            var left = S.World;
            T.CurrentSim = East;
            T.Raise(new SimConnected(East, 256, 256));
            Assert.NotSame(left, S.World);
            Assert.Equal(left.Epoch, S.World.Epoch);   // the two regions number their visits alike, so the epoch alone does not tell them apart
        }

        public void Dispose() => S.Dispose();
    }

    private const uint Mine = ObjectFlagBits.YouOwner | ObjectFlagBits.Modify | ObjectFlagBits.Copy | ObjectFlagBits.HandleTouch;

    private static async Task<Rig> WithTheSameNumberInBoth()
    {
        var r = await Rig.Start();
        r.Prim(Home, Mine);
        r.Prim(East, Mine);
        return r;
    }

    private static void Yes(Notification question) => question.Responder!(new NotificationAnswer(Confirmations.Yes, ""));

    [Fact]
    public async Task A_replace_attachment_question_answered_after_walking_into_the_next_region_attaches_nothing()
    {
        using var r = await WithTheSameNumberInBoth();
        r.C.PointInUse = _ => true;
        r.C.RightClick(r.Down());
        Assert.True(r.C.Choose("attach/6"));
        r.Walk();
        r.Sent.Clear();
        Yes(Assert.Single(r.Asked));
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task A_replace_attachment_question_answered_in_the_same_region_attaches()
    {
        using var r = await WithTheSameNumberInBoth();
        r.C.PointInUse = _ => true;
        r.C.RightClick(r.Down());
        Assert.True(r.C.Choose("attach/6"));
        r.Sent.Clear();
        Yes(Assert.Single(r.Asked));
        Assert.Equal(1u, Assert.IsType<AttachWorldObjectIntent>(Assert.Single(r.Sent)).LocalId);
    }

    [Fact]
    public async Task A_menu_entry_chosen_after_walking_into_the_next_region_does_nothing()
    {
        using var r = await WithTheSameNumberInBoth();
        r.C.RightClick(r.Down());
        r.Walk();
        r.Sent.Clear();
        r.C.Choose("sit");
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task A_touch_held_across_a_border_releases_nothing_in_the_region_entered()
    {
        using var r = await WithTheSameNumberInBoth();
        r.C.LeftDown(r.Down());
        Assert.Single(r.Sent.OfType<GrabIntent>());
        r.Walk();
        r.Sent.Clear();
        r.C.LeftUp(r.Down());
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task A_return_question_answered_after_walking_into_the_next_region_returns_nothing_there()
    {
        using var r = await WithTheSameNumberInBoth();
        r.C.RightClick(r.Down());
        Assert.True(r.C.Choose("return"));
        r.Walk();
        r.Sent.Clear();
        Yes(Assert.Single(r.Asked));
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task A_delete_question_answered_after_walking_into_the_next_region_deletes_nothing_there()
    {
        using var r = await WithTheSameNumberInBoth();
        r.C.DeleteObjects([(1, Mine), (2, Mine)]);
        r.Walk();
        Yes(Assert.Single(r.Asked));
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task A_purchase_confirmed_after_walking_into_the_next_region_buys_nothing()
    {
        using var r = await Rig.Start();
        r.T.Raise(new ObjectUpdated(Home, new PrimData(1, G(1), 0, 0, new Vector3(50, 50, 30), Quaternion.Identity, new Vector3(2, 2, 2),
            Interaction: new PrimInteraction(ClickAction.Buy, 0)), false, null));
        r.Prim(East, Mine);
        r.C.LeftDown(r.Down());
        r.C.Receive(new ObjectPropertiesReceived(G(1), "Box", "", G(9), G(9), Guid.Empty, null, PermissionBits.Transfer | PermissionBits.Copy | PermissionBits.Modify, 0, 0, 5, true, SaleTypes.Original));
        Assert.NotNull(r.C.Offer);
        r.Walk();
        r.Sent.Clear();
        Assert.False(r.C.ConfirmBuy());
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task Leaving_a_region_drops_the_selection_and_menu_and_sends_nothing()
    {
        using var r = await WithTheSameNumberInBoth();
        r.C.RightClick(r.Down());
        Assert.NotNull(r.C.Selected);
        r.Walk();
        r.Sent.Clear();
        r.C.RegionLeft();
        r.C.Deselect();
        r.C.CloseMenu();
        Assert.Null(r.C.Selected);
        Assert.Equal(MenuKind.None, r.C.Menu);
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task A_region_is_reported_left_once_after_a_walk_and_once_after_a_teleport()
    {
        using var r = await Rig.Start();
        var watch = new RegionWatch();
        Assert.True(watch.Moved(r.S.World));
        Assert.False(watch.Moved(r.S.World));
        r.Walk();
        Assert.True(watch.Moved(r.S.World));
        Assert.False(watch.Moved(r.S.World));
        var away = Cell(1005, 1005, "Away");
        r.T.CurrentSim = away;
        r.T.Raise(new SimConnected(away, 256, 256));   // a teleport
        Assert.True(watch.Moved(r.S.World));
        Assert.False(watch.Moved(r.S.World));
    }

    private static string Host(string file)
    {
        string root = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(root, "Viewer.sln")))
            root = Path.GetDirectoryName(root)!;
        return File.ReadAllText(Path.Combine(root, "host", "Viewer.Godot", file));
    }

    [Fact]
    public void The_viewer_drops_what_both_windows_hold_on_one_path()
    {
        string host = Host("Main.Interact.cs");
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(host, @"_edit\?\.RegionLeft\(\)"));
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(host, @"\.Moved\("));
        Assert.DoesNotContain("ic.Deselect()", host);   // that would tell the region entered about an object of the region left
    }

    private const uint Movable = Mine | ObjectFlagBits.Move;

    /// <summary>Local number 1 selected in Build at home, with the same number standing for another object next door.</summary>
    private static async Task<Rig> SelectedInBuild()
    {
        var r = await Rig.Start();
        r.Prim(Home, Movable);
        r.Prim(East, Movable);
        r.Edit.SelectMany([1u], shift: false);
        Assert.Equal([1u], r.Edit.Selection);
        return r;
    }

    private static void Leave(Rig r)
    {
        r.Walk();
        r.Edit.RegionLeft();
        r.C.RegionLeft();
        r.Sent.Clear();
    }

    [Fact]
    public async Task A_handle_held_across_a_border_moves_nothing_in_the_region_entered()
    {
        using var r = await SelectedInBuild();
        Assert.True(r.Edit.BeginManip());
        Assert.True(r.Edit.ManipMove(new Vector3(1, 0, 0)));
        Leave(r);
        Assert.False(r.Edit.ManipMove(new Vector3(2, 0, 0)));
        Assert.Empty(r.Sent);
    }

    [Fact]
    public async Task A_copy_still_awaited_is_not_looked_for_in_the_region_entered()
    {
        using var r = await SelectedInBuild();
        r.Edit.ToggleBuild();   // copies are only looked for while building
        r.Edit.Duplicate();
        Assert.NotEmpty(r.Sent);
        Leave(r);
        r.Prim(East, Movable | ObjectFlagBits.CreateSelected);
        r.Edit.CopyArrived(r.S.World.Snapshot().Objects.Values.Single());
        Assert.Empty(r.Edit.Selection);
    }

    [Fact]
    public async Task A_removal_question_about_media_tells_the_two_regions_objects_apart()
    {
        using var r = await SelectedInBuild();
        string asked = r.Edit.MediaSelectionKey();
        Assert.NotEqual("", asked);
        Leave(r);
        r.Edit.SelectMany([1u], shift: false);
        Assert.NotEqual(asked, r.Edit.MediaSelectionKey());
    }

    [Fact]
    public async Task A_purchase_still_waiting_for_its_details_opens_no_window_in_the_region_entered()
    {
        using var r = await Rig.Start();
        r.T.Raise(new ObjectUpdated(Home, new PrimData(1, G(1), 0, 0, new Vector3(50, 50, 30), Quaternion.Identity, new Vector3(2, 2, 2),
            Interaction: new PrimInteraction(ClickAction.Buy, 0)), false, null));
        r.Prim(East, Mine);
        r.C.LeftDown(r.Down());
        Leave(r);
        r.C.RightClick(r.Down());
        r.C.Receive(new ObjectPropertiesReceived(G(2), "Box", "", G(9), G(9), Guid.Empty, null,
            PermissionBits.Transfer | PermissionBits.Copy | PermissionBits.Modify, 0, 0, 5, true, SaleTypes.Original));
        Assert.Null(r.C.Offer);
    }

    [Fact]
    public void A_box_asked_for_before_leaving_is_not_waited_for_after()
    {
        var tracker = new NewPrimTracker(_ => new ActionResult(ActionStatus.Sent, 1), () => Viewer.Core.Building.NewPrimDefaults.Default);
        tracker.Expect();
        tracker.Forget();
        Assert.Equal(0, tracker.Waiting);
    }

    [Fact]
    public void The_viewer_lets_go_of_the_drag_the_menu_and_the_awaited_box_on_leaving()
    {
        string host = Host("Main.Interact.cs");
        int from = host.IndexOf("private void RegionLeft(", StringComparison.Ordinal);
        string left = host[from..host.IndexOf("private void TrackText(", from, StringComparison.Ordinal)];
        foreach (var line in new[] { "_handleDrag = null;", "_heldHandleStep = null;", "_heldMoveCopyFrom = null;", "_newPrims?.Forget();", "_interactUi?.Menu.Close();" })
            Assert.Contains(line, left);
    }

    [Fact]
    public async Task Picking_and_build_use_the_region_entered_after_a_walk()
    {
        using var r = await Rig.Start();
        r.Prim(East, Mine);   // only the region entered holds an object here
        Assert.NotEqual(PickKind.Object, r.Down().Kind);
        r.Walk();
        var pick = r.Down();
        Assert.Equal(PickKind.Object, pick.Kind);
        r.C.RightClick(pick);
        Assert.Equal(MenuKind.Object, r.C.Menu);
        r.Edit.SelectMany([1u], shift: false);
        Assert.Equal([1u], r.Edit.Selection);
        // the viewer makes both controllers, and picks, with the region the agent is in
        Assert.Contains("new InteractionController(() => s.World,", Host("Main.Interact.cs"));
        Assert.Contains("new EditController(() => s.World,", Host("Main.Edit.cs"));
        Assert.Contains("var world = s.World;", Host("Main.Interact.cs"));
    }
}
