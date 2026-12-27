// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using OpenSimNGC.Appearance.Baking;
using Viewer.Core.Diagnostics;
using Viewer.Core.Net;
using Viewer.Core.Protocol;
using Viewer.Core.Session;
using Viewer.Core.World;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// In a region that does not bake, the look this viewer sends is relayed to everyone except its sender, so the viewer has to take it as
/// its own appearance itself. Without that it draws itself from whatever the region stored before this login.
/// </summary>
public class OwnLookTests
{
    private static (LmvTransport Transport, List<AvatarAppearanceReceived> Own) Sending()
    {
        var t = new LmvTransport(new OutboundPolicy(new OutboundOptions()), new CoreLog(new ListSink(), "test")) { LookProbe = _ => { } };
        var own = new List<AvatarAppearanceReceived>();
        t.Event += e => { if (e is AvatarAppearanceReceived a) own.Add(a); };
        return (t, own);
    }

    private static PreparedLook Look(Guid head, Guid lower) =>
        new([], [], new Dictionary<BakeChannel, Guid> { [BakeChannel.Head] = head, [BakeChannel.Lower] = lower }, [10, 20, 30], false);

    [Fact]
    public void A_sent_look_becomes_the_viewers_own_appearance()
    {
        var (transport, own) = Sending();
        using var t = transport;
        Guid head = Guid.NewGuid(), lower = Guid.NewGuid();

        Assert.True(t.SendLook(Look(head, lower)));

        var sent = Assert.Single(own).Appearance;
        var bakes = AppearanceSlots.BakesOf(sent.FaceTextures);
        Assert.Equal(2, bakes.Count);
        Assert.Equal(head, bakes["head"]);
        Assert.Equal(lower, bakes["lower"]);
        Assert.Equal(new byte[] { 10, 20, 30 }, sent.VisualParams.Raw.ToArray());
    }

    [Fact]
    public void A_sent_look_replaces_the_one_the_region_held_from_before_the_login()
    {
        var (transport, own) = Sending();
        using var t = transport;
        var self = Guid.NewGuid();
        var sim = new object();
        var world = new WorldState(new CoreLog(new ListSink(), "test"));
        world.ChooseAppearanceMode("Stock", serverBaked: false);
        Assert.True(t.SendLook(Look(Guid.NewGuid(), Guid.NewGuid())));
        var stored = Assert.Single(own).Appearance with { AgentId = self };
        world.ApplyAppearance(sim, stored, self);   // what the region said at login
        Guid head = Guid.NewGuid(), lower = Guid.NewGuid();

        own.Clear();
        Assert.True(t.SendLook(Look(head, lower)));
        world.ApplyAppearance(sim, Assert.Single(own).Appearance with { AgentId = self }, self);

        Assert.Equal(head, world.Appearance(self)!.Bakes["head"]);
        Assert.Equal(lower, world.Appearance(self)!.Bakes["lower"]);
    }

    [Fact]
    public void A_stored_look_that_arrives_after_the_one_sent_here_does_not_replace_it()
    {
        var (transport, own) = Sending();
        using var t = transport;
        var self = Guid.NewGuid();
        var sim = new object();
        var world = new WorldState(new CoreLog(new ListSink(), "test"));
        world.ChooseAppearanceMode("Stock", serverBaked: false);
        Assert.True(t.SendLook(Look(Guid.NewGuid(), Guid.NewGuid())));
        var stored = Assert.Single(own).Appearance with { AgentId = self, SentHere = false };   // what the region held at login
        Guid head = Guid.NewGuid(), lower = Guid.NewGuid();

        own.Clear();
        Assert.True(t.SendLook(Look(head, lower)));
        world.ApplyAppearance(sim, Assert.Single(own).Appearance with { AgentId = self }, self);
        world.ApplyAppearance(sim, stored, self);   // and delivers late

        Assert.Equal(head, world.Appearance(self)!.Bakes["head"]);
        Assert.Equal(lower, world.Appearance(self)!.Bakes["lower"]);
    }

    [Fact]
    public void A_region_walked_back_into_takes_the_look_sent_since()
    {
        var (transport, own) = Sending();
        using var t = transport;
        var self = Guid.NewGuid();
        var first = new WorldState(new CoreLog(new ListSink(), "test"));
        var next = new WorldState(new CoreLog(new ListSink(), "test"));
        first.ChooseAppearanceMode("Stock", serverBaked: false);
        next.ChooseAppearanceMode("Stock", serverBaked: false);
        Assert.True(t.SendLook(Look(Guid.NewGuid(), Guid.NewGuid())));
        first.ApplyAppearance(new object(), Assert.Single(own).Appearance with { AgentId = self }, self);
        next.CarryOwnLook(first, self);                  // over the border
        Guid head = Guid.NewGuid(), lower = Guid.NewGuid();
        own.Clear();
        Assert.True(t.SendLook(Look(head, lower)));      // the outfit changes there
        next.ApplyAppearance(new object(), Assert.Single(own).Appearance with { AgentId = self }, self);

        first.CarryOwnLook(next, self);                  // and back

        Assert.Equal(head, first.Appearance(self)!.Bakes["head"]);
        Assert.Equal(lower, first.Appearance(self)!.Bakes["lower"]);
    }
}
