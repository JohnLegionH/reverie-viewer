// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The Back button's places: they belong to one session, and only a trip that was asked for moves them.</summary>
public class BackAcrossSessionsTests
{
    private static readonly LocationAddress Private = new("Example Home", new Vector3(10, 20, 30), "grid.example.org:8002");
    private static readonly LocationAddress Public = new("Example Plaza", new Vector3(128, 128, 25), "grid.example.org:8002");
    private readonly List<LocationAddress> _asked = new();

    private bool Sent(LocationAddress to)
    {
        _asked.Add(to);
        return true;
    }

    [Fact]
    public void The_next_session_cannot_go_back_to_where_the_last_one_was()
    {
        var back = new TeleportHistory();
        back.BelongsTo(new object());
        back.Go(Public, Private, Sent);       // the first account leaves a private place
        back.BelongsTo(null);                 // logs out
        back.BelongsTo(new object());         // the second account logs in
        back.GoBack(Sent);                    // and presses Back before going anywhere
        Assert.Equal([Public], _asked);
        Assert.Equal(0, back.Count);
    }

    [Fact]
    public void A_refused_back_trip_keeps_its_place()
    {
        var back = new TeleportHistory();
        back.Go(Public, Private, Sent);
        back.GoBack(_ => false);
        back.GoBack(Sent);
        Assert.Equal([Public, Private], _asked);
    }

    [Fact]
    public void A_refused_trip_from_the_location_field_adds_no_place()
    {
        var back = new TeleportHistory();
        back.Go(Public, Private, _ => false);
        Assert.Equal(0, back.Count);
    }

    [Fact]
    public void A_trip_the_grid_refuses_afterwards_leaves_the_list_as_it_was()
    {
        var back = new TeleportHistory();
        back.Go(Public, Private, Sent);
        back.GoBack(Sent);
        back.Refused();                    // the way back was refused
        Assert.Equal(Private, back.Peek);
        back.Go(Public, Public, Sent);
        back.Refused();                    // and so was a trip from the location field
        Assert.Equal(1, back.Count);
        Assert.Equal(Private, back.Peek);
    }
}
