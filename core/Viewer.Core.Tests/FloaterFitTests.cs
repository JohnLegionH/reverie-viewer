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
    public void A_remembered_size_without_the_mark_is_grown_and_a_dragged_one_is_left()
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
        Assert.False(m.FitToContent("panel", 500, 700));   // that size is the person's: the next opening leaves it
        Assert.Equal(new UiSize(320, 260), Size(m));
    }

    [Fact]
    public void A_remembered_size_larger_than_the_content_stays()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(100, 100, 900, 800));
        places.SetChosen("panel", true);
        places.SetSized("panel", true);   // the person dragged it to that size
        var m = Manager(places, Large);
        m.Open("panel");
        Assert.False(m.FitToContent("panel", 500, 700));
        Assert.Equal(new UiSize(900, 800), Size(m));
    }

    [Fact]
    public void A_window_the_person_has_not_sized_opens_no_higher_than_its_content()
    {
        var places = new MemoryFloaterPlaces();
        var m = Manager(places, Large);
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 380, 200));
        Assert.Equal(new UiSize(400, 200), Size(m));   // the width stays: wrapped text is laid to it
        m.Close("panel");
        Assert.Equal(200, places.Get("panel")!.Value.H);
    }

    [Fact]
    public void A_too_tall_size_the_viewer_saved_is_put_right_at_the_next_opening()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(100, 100, 900, 800));
        var m = Manager(places, Large);
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 500, 700));
        Assert.Equal(new UiSize(900, 700), Size(m));
        Assert.Equal((100f, 100f), (m.RectOf("panel")!.Value.X, m.RectOf("panel")!.Value.Y));
    }

    [Fact]
    public void A_window_the_person_only_moved_opens_at_its_content_height_where_they_left_it()
    {
        var places = new MemoryFloaterPlaces();
        var m = Manager(places, Large);
        m.Open("panel");
        m.Move("panel", 600, 300);
        m.Close("panel");
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 380, 200));
        Assert.Equal(new UiRect(600, 300, 400, 200), m.RectOf("panel"));
        m.Close("panel");
        Assert.Equal(new UiRect(600, 300, 400, 200), places.Get("panel"));
    }

    [Fact]
    public void A_mark_on_the_first_open_size_is_not_a_size_the_person_chose()
    {
        // an earlier version marked a window that had only been moved as if its size were the person's
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(100, 100, 400, 300));
        places.SetChosen("panel", true);
        var m = Manager(places, Large);
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 380, 200));
        Assert.Equal(new UiSize(400, 200), Size(m));
    }

    [Fact]
    public void Only_the_first_measurement_of_an_opening_lowers_a_window()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.FitToContent("panel", 380, 260);
        Assert.False(m.FitToContent("panel", 380, 200));   // content that goes while it is open does not pull the window in
        Assert.Equal(260, Size(m).H);
        Assert.True(m.FitToContent("panel", 380, 350));
        Assert.Equal(350, Size(m).H);
    }

    [Fact]
    public void A_few_units_of_room_are_not_worth_moving_a_window_for()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        Assert.False(m.FitToContent("panel", 380, 298));
        Assert.Equal(300, Size(m).H);
    }

    [Fact]
    public void A_window_is_not_lowered_under_its_smallest_height()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.FitToContent("panel", 380, 90);
        Assert.Equal(150, Size(m).H);
    }

    [Fact]
    public void A_window_meant_to_have_room_keeps_its_height()
    {
        var m = new FloaterManager(new MemoryFloaterPlaces());
        m.SetBounds(Large);
        m.Register(new FloaterSpec("inventory", "inventory.title", new UiSize(420, 520), new UiSize(300, 320)));
        m.Open("inventory");
        var opened = m.RectOf("inventory");
        Assert.False(m.FitToContent("inventory", 300, 350));
        Assert.Equal(opened, m.RectOf("inventory"));
        Assert.NotNull(RoomyWindows.ReasonFor("inventory"));
        Assert.Null(RoomyWindows.ReasonFor("about"));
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
        small.FitToContent("panel", 700, 900);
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
        Assert.True(m.FitToContent("panel", 450, 950));
        m.Close("panel");
        Assert.Equal(900, places.Get("panel")!.Value.H);
        Assert.Equal(450, places.Get("panel")!.Value.W);
    }

    [Fact]
    public void A_view_that_grows_again_gives_the_remembered_size_back_after_a_fit_in_the_small_one()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(0, 0, 900, 800));
        places.SetChosen("panel", true);
        places.SetSized("panel", true);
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

    [Fact]
    public void With_the_dock_shown_a_first_place_that_would_reach_past_it_ends_at_it()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.SetDockTop(300);
        m.Open("panel");
        Assert.Equal(300, m.RectOf("panel")!.Value.Bottom);
        Assert.Equal(300, m.RectOf("panel")!.Value.H);
    }

    [Fact]
    public void A_window_whose_minimum_is_taller_than_the_space_above_the_dock_is_held_to_that_space()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Register(new FloaterSpec("tall", "tall.title", new UiSize(400, 500), new UiSize(200, 400)));
        m.SetDockTop(250);   // less than the window's minimum height of 400
        m.Open("tall");
        Assert.Equal(0, m.RectOf("tall")!.Value.Y);
        Assert.Equal(250, m.RectOf("tall")!.Value.H);
        m.FitToContent("tall", 500, 700);
        Assert.Equal(250, m.RectOf("tall")!.Value.H);
    }

    [Fact]
    public void Where_hardly_anything_is_left_above_the_dock_a_window_keeps_a_usable_height()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.SetDockTop(76);
        m.Open("panel");
        Assert.Equal(new UiRect(40, 0, 400, 240), m.RectOf("panel"));
    }

    [Fact]
    public void A_kept_window_taller_than_the_space_above_the_dock_is_held_to_it_and_its_kept_size_stays()
    {
        var places = new MemoryFloaterPlaces();
        places.Set("panel", new UiRect(100, 100, 400, 900));
        var m = Manager(places, Large);
        m.SetDockTop(500);
        m.Open("panel");
        Assert.Equal(new UiRect(100, 0, 400, 500), m.RectOf("panel"));
        m.Close("panel");
        Assert.Equal(new UiRect(100, 100, 400, 900), places.Get("panel"));
    }

    [Fact]
    public void A_sized_window_moved_while_the_view_is_short_gets_its_size_back_when_there_is_room()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.Resize("panel", 500, 700);
        m.SetBounds(new UiRect(0, 0, 1920, 400));
        Assert.Equal(new UiSize(500, 400), Size(m));
        m.Move("panel", 60, 0);
        m.SetBounds(Large);
        Assert.Equal(new UiRect(60, 0, 500, 700), m.RectOf("panel"));
    }

    [Fact]
    public void An_edge_dragged_while_the_view_is_short_leaves_the_size_along_the_other_axis()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.Resize("panel", 500, 700);
        m.SetBounds(new UiRect(0, 0, 1920, 400));
        m.ResizeBy("panel", ResizeEdges.Right, m.RectOf("panel")!.Value, 100, 0);
        Assert.Equal(new UiSize(600, 400), Size(m));
        m.SetBounds(Large);
        Assert.Equal(new UiSize(600, 700), Size(m));
    }

    [Fact]
    public void An_edge_dragged_along_the_squeezed_axis_sets_that_size()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.Resize("panel", 500, 700);
        m.SetBounds(new UiRect(0, 0, 1920, 400));
        m.ResizeBy("panel", ResizeEdges.Bottom, m.RectOf("panel")!.Value, 0, -100);
        m.SetBounds(Large);
        Assert.Equal(new UiSize(500, 300), Size(m));
    }

    [Fact]
    public void A_placed_window_the_viewer_sized_gets_that_size_back_after_a_move_in_a_short_view()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.FitToContent("panel", 500, 700);
        m.SetBounds(new UiRect(0, 0, 1920, 400));
        m.Move("panel", 60, 0);
        m.SetBounds(Large);
        Assert.Equal(new UiRect(60, 0, 500, 700), m.RectOf("panel"));
    }

    [Fact]
    public void A_window_the_viewer_placed_restored_after_the_view_grew_shows_everything()
    {
        var m = Manager(new MemoryFloaterPlaces(), new UiRect(0, 0, 1920, 400));
        m.Open("panel");
        m.FitToContent("panel", 500, 700);
        m.SetMinimized("panel", true);
        m.SetBounds(Large);
        m.SetMinimized("panel", false);
        Assert.Equal(new UiSize(500, 700), Size(m));
    }

    [Fact]
    public void The_places_kept_in_memory_remember_that_a_dragged_size_left_something_out()
    {
        var places = new MemoryFloaterPlaces();
        var m = Manager(places, Large);
        m.Open("panel");
        m.FitToContent("panel", 500, 700);
        m.Resize("panel", 320, 260);   // something no longer shows
        m.Close("panel");
        m.Open("panel");
        Assert.False(m.FitToContent("panel", 500, 700));
        Assert.Equal(new UiSize(320, 260), Size(m));
    }

    [Fact]
    public void A_corner_dragged_sideways_while_the_view_is_short_leaves_the_height()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.Resize("panel", 500, 700);
        m.SetBounds(new UiRect(0, 0, 1920, 400));
        m.ResizeBy("panel", ResizeEdges.Right | ResizeEdges.Bottom, m.RectOf("panel")!.Value, 100, 0);
        m.SetBounds(Large);
        Assert.Equal(new UiSize(600, 700), Size(m));
    }

    [Fact]
    public void A_placed_window_widened_while_the_view_holds_it_higher_gets_its_place_back()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.Move("panel", 100, 600);
        m.SetBounds(new UiRect(0, 0, 1920, 400));
        m.ResizeBy("panel", ResizeEdges.Right, m.RectOf("panel")!.Value, 100, 0);
        m.SetBounds(Large);
        Assert.Equal(new UiRect(100, 600, 500, 300), m.RectOf("panel"));
    }

    [Fact]
    public void While_a_button_is_held_the_dock_moves_no_window_and_on_release_it_does()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        var before = m.RectOf("panel");
        m.Held = true;
        m.SetDockTop(300);
        Assert.Equal(before, m.RectOf("panel"));
        m.Held = false;
        Assert.Equal(300, m.RectOf("panel")!.Value.Bottom);
    }

    [Fact]
    public void Whether_everything_showed_is_judged_by_what_the_window_needs_at_its_new_width()
    {
        var m = Manager(new MemoryFloaterPlaces(), Large);
        m.Open("panel");
        m.FitToContent("panel", 500, 700);
        m.Resize("panel", 800, 500);        // wider: the text unwraps and everything now fits in 480
        m.MeasuredAfterResize("panel", 500, 480);
        m.Close("panel");
        m.Open("panel");
        Assert.True(m.FitToContent("panel", 800, 900));
    }
}
