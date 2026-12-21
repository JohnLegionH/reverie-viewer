// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// A window is made large enough for its content every time it opens, not only the first time: a remembered size smaller than the
/// content needs is grown in width and height, a larger one stays, and a window opened in a small view does not lose its remembered
/// size for good. Pure, runs in parallel.
/// </summary>
public class FloaterFitTests
{
    private static readonly FloaterSpec Panel = new("panel", "panel.title", new UiSize(400, 300), new UiSize(200, 150));
    private static readonly UiRect Large = new(0, 0, 1920, 1080);

    private static FloaterManager Manager(IFloaterPlaces places, UiRect bounds)
    {
        var m = new FloaterManager(places);
        m.SetBounds(bounds);
        m.Register(Panel);
        return m;
    }

    private static UiSize Size(FloaterManager m) => new(m.RectOf("panel")!.Value.W, m.RectOf("panel")!.Value.H);

    [Fact]
    public void A_remembered_size_smaller_than_the_content_is_grown_each_time_the_window_opens()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(100, 100, 300, 250));
        var m = Manager(places, Large);
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 500, 700));
        Assert.Equal(new UiSize(500, 700), Size(m));
        m.Resize("panel", 320, 260);   // the person makes it small again
        m.Close("panel");
        m.Open("panel");
        Assert.Equal(new UiSize(320, 260), Size(m));
        Assert.True(m.FitToContent("panel", 500, 700));   // the next opening is fitted again
        Assert.Equal(new UiSize(500, 700), Size(m));
    }

    [Fact]
    public void A_remembered_size_larger_than_the_content_stays()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(100, 100, 900, 800));
        var m = Manager(places, Large);
        m.Open("panel");
        Assert.False(m.FitToContent("panel", 500, 700));
        Assert.Equal(new UiSize(900, 800), Size(m));
    }

    [Fact]
    public void Content_that_needs_nearly_the_whole_view_height_is_not_cut_short_at_85_percent()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 500, 1000));
        Assert.Equal(1000, Size(m).H);
    }

    [Fact]
    public void Opening_in_a_small_view_does_not_shrink_the_remembered_size_for_good()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(100, 100, 900, 800));
        var small = Manager(places, new UiRect(0, 0, 500, 400));
        small.Open("panel");
        Assert.Equal(new UiSize(500, 400), Size(small));   // fitted to the view for now
        small.FitToContent("panel", 700, 700);
        small.Close("panel");
        var large = Manager(places, Large);
        large.Open("panel");
        Assert.Equal(new UiSize(900, 800), Size(large));
    }

    [Fact]
    public void A_fit_that_grows_the_window_in_a_small_view_keeps_the_larger_remembered_width()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(0, 0, 900, 250));
        var m = Manager(places, new UiRect(0, 0, 500, 400));
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 450, 380));
        m.Close("panel");
        Assert.Equal(900, places.Get("panel")!.Value.W);
        Assert.Equal(380, places.Get("panel")!.Value.H);
    }

    [Fact]
    public void A_fit_that_grows_the_window_in_a_small_view_keeps_the_larger_remembered_height()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(0, 0, 250, 900));
        var m = Manager(places, new UiRect(0, 0, 500, 400));
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 450, 380));
        m.Close("panel");
        Assert.Equal(900, places.Get("panel")!.Value.H);
        Assert.Equal(450, places.Get("panel")!.Value.W);
    }

    [Fact]
    public void A_view_that_grows_again_gives_the_remembered_size_back_after_a_fit_in_the_small_one()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(0, 0, 900, 800));
        var m = Manager(places, new UiRect(0, 0, 500, 400));
        m.Open("panel");
        m.FitToContent("panel", 450, 380);
        m.SetBounds(Large);
        Assert.Equal(new UiSize(900, 800), Size(m));
    }

    [Fact]
    public void A_window_the_person_resized_in_a_small_view_keeps_that_size()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(0, 0, 900, 800));
        var m = Manager(places, new UiRect(0, 0, 500, 400));
        m.Open("panel");
        m.Resize("panel", 300, 250);
        m.Close("panel");
        Assert.Equal(new UiRect(0, 0, 300, 250), places.Get("panel"));
    }

    [Fact]
    public void With_the_dock_shown_a_window_grows_only_to_the_space_above_it()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.SetDockTop(1000);
        m.Open("panel");
        Assert.Equal(1000, m.FitHeight);
        Assert.True(m.FitToContent("panel", 500, 5000));
        Assert.Equal(1000, m.RectOf("panel")!.Value.Bottom);
        m.SetDockTop(null);
        Assert.Equal(1080, m.FitHeight);
    }
}
