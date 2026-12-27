// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A region update that arrives after the object's removal.</summary>
public partial class AttachmentSessionTests
{
    [Fact]
    public void A_late_hud_update_after_its_removal_is_ignored()
    {
        var region = new Region();
        region.Attached[Id(1)] = 31;   // a HUD point
        region.Links[Link(1)] = Id(1);
        var c = new Client(region, T0);
        c.Run();
        Assert.True(c.Outfit().Detach(Id(1)).Submitted);
        c.Run();   // the link's removal and the kill have arrived, and a look has seen neither
        Assert.Empty(region.Links);
        c.Replay(Id(1));
        c.Run();
        Assert.Empty(c.Attached());
        Assert.Empty(region.Links);
    }
}
