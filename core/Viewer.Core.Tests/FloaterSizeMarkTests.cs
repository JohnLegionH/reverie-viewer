// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A size the person set by dragging is theirs and stays; anything else is grown to hold the window's contents.</summary>
public class FloaterSizeMarkTests
{
    private sealed class Store : ISettingsStore
    {
        private string? _text;
        public string? Read() => _text;
        public bool Write(string text) { _text = text; return true; }
    }

    private readonly Store _store = new();
    private static readonly FloaterSpec Spec = new("w", "w.title", new UiSize(360, 600), new UiSize(200, 150));

    private FloaterManager Run()
    {
        var m = new FloaterManager(new SettingsFloaterPlaces(new SettingsService(_store)));
        m.SetBounds(new UiRect(0, 0, 1920, 1080));
        m.Register(Spec);
        m.Open("w");
        return m;
    }

    private static void DragSmaller(FloaterManager m) =>
        m.ResizeBy("w", ResizeEdges.Right | ResizeEdges.Bottom, m.RectOf("w")!.Value, -60, -300);

    [Fact]
    public void A_size_dragged_smaller_than_the_contents_is_not_grown()
    {
        var m = Run();
        DragSmaller(m);
        var left = m.RectOf("w")!.Value;
        Assert.False(m.FitToContent("w", 400, 800));
        Assert.Equal(left, m.RectOf("w"));
    }

    [Fact]
    public void A_dragged_size_reopens_as_it_was_left_also_in_a_later_run()
    {
        var m = Run();
        DragSmaller(m);
        var left = m.RectOf("w")!.Value;
        m.Close("w");
        var later = Run();
        later.FitToContent("w", 400, 800);
        Assert.Equal(left, later.RectOf("w"));
    }

    [Fact]
    public void A_window_only_moved_is_still_grown_to_its_contents()
    {
        var m = Run();
        m.Move("w", 100, 50);
        m.Close("w");
        var later = Run();
        Assert.True(later.FitToContent("w", 400, 800));
        Assert.Equal(new UiSize(400, 800), new UiSize(later.RectOf("w")!.Value.W, later.RectOf("w")!.Value.H));
    }

    [Fact]
    public void A_marked_place_saved_without_the_note_counts_as_everything_showed_and_is_grown()
    {
        var settings = new SettingsService(_store);
        settings.SetText("floater_w_rect", "40,80,366,598");
        settings.SetText("floater_w_rect_own", "40,80,366,598");
        var m = Run();
        Assert.True(m.FitToContent("w", 366, 708));
        Assert.Equal(new UiSize(366, 708), Size(m));
    }

    [Fact]
    public void A_dragged_size_that_showed_everything_grows_when_the_contents_grow()
    {
        var m = Run();
        m.FitToContent("w", 360, 600);
        m.ResizeBy("w", ResizeEdges.Right | ResizeEdges.Bottom, m.RectOf("w")!.Value, 140, 100);
        m.Close("w");
        var later = Run();
        Assert.True(later.FitToContent("w", 400, 900));
        Assert.Equal(new UiSize(500, 900), Size(later));
    }

    [Fact]
    public void A_dragged_size_that_cut_something_off_reopens_as_left_in_every_later_run()
    {
        var m = Run();
        m.FitToContent("w", 360, 600);
        DragSmaller(m);
        var left = m.RectOf("w")!.Value;
        m.Close("w");
        Run().Close("w");
        var later = Run();
        Assert.False(later.FitToContent("w", 360, 600));
        Assert.Equal(left, later.RectOf("w"));
    }

    [Fact]
    public void A_window_resized_since_it_opened_is_not_grown_by_late_contents()
    {
        var m = Run();
        m.FitToContent("w", 360, 600);
        m.ResizeBy("w", ResizeEdges.Right | ResizeEdges.Bottom, m.RectOf("w")!.Value, 140, 100);
        Assert.False(m.FitToContent("w", 400, 900));
        Assert.Equal(new UiSize(500, 700), Size(m));
    }

    [Fact]
    public void In_a_view_too_short_a_window_dragged_to_the_views_height_with_nothing_cut_off_showed_everything()
    {
        var m = Run();
        m.SetBounds(new UiRect(0, 0, 1920, 500));
        m.FitToContent("w", 360, 900, least: 450);
        m.ResizeBy("w", ResizeEdges.Bottom, m.RectOf("w")!.Value, 0, -200);
        m.ResizeBy("w", ResizeEdges.Bottom, m.RectOf("w")!.Value, 0, 400);   // back to the view's height
        m.Close("w");
        var later = Run();
        Assert.True(later.FitToContent("w", 360, 900, least: 450));
        Assert.Equal(900, later.RectOf("w")!.Value.H);
    }

    [Fact]
    public void A_window_fitted_in_a_view_too_short_grows_when_the_view_does()
    {
        var m = Run();
        m.SetBounds(new UiRect(0, 0, 1920, 500));
        m.FitToContent("w", 360, 900);
        m.SetBounds(new UiRect(0, 0, 1920, 1080));
        Assert.Equal(new UiSize(360, 900), Size(m));
    }

    private static UiSize Size(FloaterManager m) => new(m.RectOf("w")!.Value.W, m.RectOf("w")!.Value.H);

    [Fact]
    public void A_saved_size_without_the_mark_is_grown()
    {
        new SettingsService(_store).SetText("floater_w_rect", "40,78,300,200");
        var m = Run();
        Assert.True(m.FitToContent("w", 400, 800));
        Assert.Equal(800, m.RectOf("w")!.Value.H);
    }
}
