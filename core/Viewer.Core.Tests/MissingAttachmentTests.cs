// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell.Outfit;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>An object of the outfit that the region never attached.</summary>
public partial class AttachmentSessionTests
{
    [Fact]
    public void An_object_of_the_outfit_that_did_not_arrive_is_not_worn_and_can_be_asked_for_again()
    {
        var region = new Region();
        region.Links[Link(1)] = Id(1);
        region.Broken.Add(Id(1));
        var c = new Client(region, T0);
        c.Run();   // asked for again after arrival, then given up
        var outfit = c.Outfit();
        Assert.DoesNotContain(Id(1), WornList.Items(c.Session.Inventory, c.Attached()));
        Assert.False(outfit.IsWorn(Id(1)));
        Assert.True(outfit.IsMissing(Id(1)));
        region.Broken.Clear();
        Assert.True(outfit.DoubleClick(Id(1))!.Submitted);
        c.Run();
        outfit = c.Outfit();
        Assert.True(outfit.IsWorn(Id(1)));
        Assert.False(outfit.IsMissing(Id(1)));
        Assert.Contains(Id(1), WornList.Items(c.Session.Inventory, c.Attached()));
    }
}
