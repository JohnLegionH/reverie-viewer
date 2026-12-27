// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Actions;
using Viewer.Core.World;
using Viewer.Shell.Build;
using Viewer.Shell;
using Viewer.Shell.Outfit;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A window made in one region, asked after the agent has crossed into the next one, asks the region the agent is in.</summary>
public class CurrentRegionWindowsTests
{
    private static readonly Guid Item = Guid.Parse("0a1b2c3d-0000-4000-8000-0000000000a1");

    private static ActionResult Sent(ActionIntent _) => new(ActionStatus.Sent, 1);

    [Fact]
    public void Worn_objects_are_read_from_the_region_entered_even_within_the_time_an_answer_is_kept()
    {
        var left = new WireRig();
        var entered = new WireRig();
        var current = left.World;
        var worn = new WornObjects(() => current, WireRig.Me, () => 1000);
        Assert.Empty(worn.Items());
        entered.Worn(10, 6, Item);
        current = entered.World;
        Assert.Equal([Item], worn.Items().ToArray());
    }

    [Fact]
    public void The_right_click_and_build_controllers_read_the_region_entered()
    {
        var left = new WireRig();
        var entered = new WireRig();
        var current = left.World;
        var hooks = new SocialHooks(_ => { }, _ => { }, _ => { }, _ => { }, () => { });
        var interact = new InteractionController(() => current, Sent, WireRig.Me, hooks, _ => false);
        var edit = new EditController(() => current, Sent);
        entered.Prim(20, new Vector3(110, 100, 21), new PrimInteraction(0, 1u << 5 | 1u << 2 | 1u << 3));
        entered.World.ApplyAvatar(WireRig.Sim, new AvatarData(500, WireRig.Me, "Me", new Vector3(0, 0, 1), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f), ParentLocalId: 20));
        current = entered.World;
        Assert.True(interact.Sitting);
        edit.SelectMany([20u], shift: false);
        Assert.Equal([20u], edit.Selection);
    }
}
