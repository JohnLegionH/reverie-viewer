// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The "Always" state plays beside whatever the avatar is doing, so a timed change has to end the step it leaves:
/// nothing else ever would.</summary>
public partial class AnimationOverriderTests
{
    [Fact]
    public void A_timed_change_of_the_Always_step_stops_the_one_before_it()
    {
        var w = new World();
        var set = w.Inventory.Folder(w.Inventory.AoFolder(), "City:**");
        var always = w.Inventory.Folder(set, "Always:CT20.00:CY");
        var first = w.Inventory.Link(always, "breathe one", "0");
        var second = w.Inventory.Link(always, "breathe two", "1");
        w.Load(useAo: true);
        var (began, started) = Assert.Single(w.Take());   // which of the two plays first is the engine's choice
        Assert.True(started);
        var next = began == first ? second : first;

        w.Now += 21;
        w.Engine.Tick();

        var sent = w.Take();
        Assert.Contains(Start(next), sent);
        Assert.Contains(Stop(began), sent);
    }
}
