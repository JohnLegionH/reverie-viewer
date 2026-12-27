// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Shell.Travel;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>Short stays, and a history file that cannot be read.</summary>
public sealed partial class PlacesTests
{
    [Fact]
    public void A_border_crossed_before_the_first_read_leaves_the_arrival_under_its_own_region()
    {
        var r = new Rig();
        Assert.True(r.Teleport.ToHandle(There.Handle, new Vector3(10, 20, 30)));
        r.ArriveFar();
        r.Wait(0.25);
        r.Cross("Next Region");
        r.Recorder.Crossed();
        r.Wait(10);
        Assert.Equal("Far Region", Assert.Single(r.History.Entries).Region);
    }

    [Fact]
    public void A_second_arrival_before_the_first_read_keeps_both()
    {
        var r = new Rig();
        r.Recorder.Expect();
        Assert.True(r.Teleport.ToHandle(There.Handle, new Vector3(10, 20, 30)));
        r.ArriveFar();
        r.Wait(10);
        Assert.Equal(["Far Region", "Example Region"], r.History.Entries.Select(e => e.Region));
    }

    [Fact]
    public void A_stay_that_ends_before_the_position_is_known_is_recorded_under_its_region()
    {
        var history = new PlaceHistory(null, Grid, Account);
        var name = "Example Region";
        var recorder = new ArrivalRecorder(history, () => null, () => Noon, () => new PlacePoint(name, new Vector3(128, 128, 0), Grid));
        recorder.Expect();
        name = "Next Region";
        recorder.Crossed();
        recorder.Tick();
        Assert.Equal("Example Region", Assert.Single(history.Entries).Region);
    }

    [Fact]
    public void A_history_that_could_not_be_read_is_not_overwritten_and_is_read_again()
    {
        string dir = Folder();
        new PlaceHistory(dir, Grid, Account).Add(Entry("Earlier", Noon));
        var file = new PlaceHistory(dir, Grid, Account).FilePath!;
        var before = File.ReadAllText(file);
        PlaceHistory h;
        using (new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            h = new PlaceHistory(dir, Grid, Account);
            h.Add(Entry("While held", Noon.AddMinutes(1)));
        }
        Assert.Equal(before, File.ReadAllText(file));
        h.Add(Entry("After", Noon.AddMinutes(2)));
        Assert.Equal(["After", "While held", "Earlier"], new PlaceHistory(dir, Grid, Account).Entries.Select(e => e.Region));
    }

    [Fact]
    public void A_damaged_history_is_kept_aside_under_another_name()
    {
        string dir = Folder();
        var file = new PlaceHistory(dir, Grid, Account).FilePath!;
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, "{ not a history");
        var h = new PlaceHistory(dir, Grid, Account);
        h.Add(Entry("New", Noon));
        var aside = Assert.Single(Directory.GetFiles(Path.GetDirectoryName(file)!), f => f != file);
        Assert.Equal("{ not a history", File.ReadAllText(aside));
        Assert.Equal("New", Assert.Single(new PlaceHistory(dir, Grid, Account).Entries).Region);
    }
}
