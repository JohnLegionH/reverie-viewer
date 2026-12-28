// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.World;
using Viewer.Core.Session;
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

    [Fact]
    public void An_object_still_arriving_after_a_login_is_not_called_missing()
    {
        var region = new Region();
        region.Links[Link(1)] = Id(1);
        region.Attached[Id(1)] = 6;
        region.Late.Add(Id(1));
        var c = new Client(region, T0);
        Assert.False(c.Outfit().IsMissing(Id(1)));   // before the first look
        c.Run(5);
        Assert.False(c.Outfit().IsMissing(Id(1)));
        c.Show(Id(1));
        c.Run();
        Assert.True(c.Outfit().IsWorn(Id(1)));
        Assert.False(c.Outfit().IsMissing(Id(1)));
    }

    [Fact]
    public void An_object_still_arriving_after_a_region_change_is_not_called_missing()
    {
        var region = new Region();
        var c = new Client(region, T0);
        c.Outfit().Wear(Id(1));
        c.Run();
        int looks = 0;
        c.CrossTo(new SimRef(1099511628032512UL, "Other Region"), after: 0, meanwhile: () =>
        {
            Assert.False(c.Outfit().IsMissing(Id(1)));   // the world is new and nothing has looked at it
            c.Run(5);
            Assert.False(c.Outfit().IsMissing(Id(1)));
            looks++;
        });
        Assert.Equal(1, looks);
        c.Run();
        Assert.True(c.Outfit().IsWorn(Id(1)));
        Assert.False(c.Outfit().IsMissing(Id(1)));
    }

    [Fact]
    public void An_object_asked_for_again_is_not_called_missing_when_the_region_changes_before_the_answer()
    {
        var region = new Region();
        region.Links[Link(1)] = Id(1);
        region.Broken.Add(Id(1));
        var c = new Client(region, T0);
        c.Run(14);   // asked for again, with no answer yet
        var early = new List<int>();
        c.CrossTo(new SimRef(1099511628032512UL, "Other Region"), after: 0, meanwhile: () =>
        {
            for (int second = 1; second <= 19; second++)
            {
                c.Run(1);
                if (c.Outfit().IsMissing(Id(1)))
                    early.Add(second);
            }
        });
        Assert.Empty(early);
        c.Run();
        Assert.True(c.Outfit().IsMissing(Id(1)));
    }

    [Fact]
    public void An_object_that_never_arrives_is_called_missing_only_once_it_has_had_its_time()
    {
        var region = new Region();
        region.Links[Link(1)] = Id(1);
        region.Broken.Add(Id(1));
        var c = new Client(region, T0);
        var seen = new List<(int Second, bool Missing)>();
        int revision = c.Session.ArrivalRevision, changes = 0;
        for (int second = 1; second <= 45; second++)
        {
            c.Run(1);
            seen.Add((second, c.Outfit().IsMissing(Id(1))));
            if (c.Session.ArrivalRevision != revision)
                changes++;
            revision = c.Session.ArrivalRevision;
        }
        Assert.All(seen.Where(s => s.Second <= 25), s => Assert.False(s.Missing, $"missing after {s.Second} s"));
        Assert.True(seen[^1].Missing);
        Assert.True(changes > 0, "nothing told a window to draw the label");
    }
}
