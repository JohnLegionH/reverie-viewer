// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A request made before the first look.</summary>
public partial class AttachmentSessionTests
{
    private static Guid Link(int n) => Id(10500 + n);

    [Fact]
    public void Wearing_a_listed_object_before_the_first_look_never_removes_its_link()
    {
        var region = new Region();
        region.Links[Link(1)] = Id(1);
        region.Broken.Add(Id(1));   // its rez is delayed past the wait
        var c = new Client(region, T0);
        Assert.True(c.Outfit().DoubleClick(Id(1))!.Submitted);
        c.Run();
        Assert.Contains(Id(1), region.Links.Values);
    }
}
