// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Where the Camera controls window opens. The official viewer's window (floater_camera.xml) has positioning "specified", right -460
/// and bottom -50: the first time, its right edge stands 460 in from the view's right edge and its bottom edge 50 above the view's
/// bottom, the view being the area above the bottom toolbar (here: above the dock). It has save_rect, so afterwards it opens where the
/// person left it. No engine; each test makes its own manager.
/// </summary>
public class CameraControlsPlaceTests
{
    private const string Controls = "camera_controls", Position = "camera_position";

    private static FloaterManager Make(IFloaterPlaces places, UiRect bounds)
    {
        var m = new FloaterManager(places);
        m.SetBounds(bounds);
        m.Register(new FloaterSpec(Controls, "camera.title", new UiSize(360, 240), new UiSize(320, 220), FromBottomRight: new CornerGap(460, 50)));
        m.Register(new FloaterSpec(Position, "camera.position.title", new UiSize(300, 230), new UiSize(280, 210), OpensTopLeft: true));
        return m;
    }

    [Theory]
    [InlineData(0, 0, 1280, 720)]
    [InlineData(0, 76, 1152, 538)]
    public void The_first_time_its_right_and_bottom_edges_stand_at_the_official_distances(float x, float y, float w, float h)
    {
        var m = Make(new MemoryFloaterPlaces(), new UiRect(x, y, w, h));
        Assert.True(m.Open(Controls));
        var r = m.RectOf(Controls)!.Value;
        Assert.Equal((x + w - 460, y + h - 50), (r.Right, r.Bottom));
    }

    [Fact]
    public void In_a_view_too_narrow_for_the_distance_it_is_brought_inside()
    {
        var m = Make(new MemoryFloaterPlaces(), new UiRect(0, 0, 700, 500));
        m.Open(Controls);
        var r = m.RectOf(Controls)!.Value;
        Assert.Equal((0f, 450f), (r.X, r.Bottom));
    }

    [Fact]
    public void Growing_to_its_content_on_the_first_opening_keeps_the_right_and_bottom_edges()
    {
        var m = Make(new MemoryFloaterPlaces(), new UiRect(0, 0, 1280, 720));
        m.Open(Controls);
        Assert.True(m.FitToContent(Controls, 420, 300));
        var r = m.RectOf(Controls)!.Value;
        Assert.Equal((420f, 300f, 820f, 670f), (r.W, r.H, r.Right, r.Bottom));
    }

    [Fact]
    public void With_both_windows_at_their_first_places_Camera_position_does_not_cover_it()
    {
        var m = Make(new MemoryFloaterPlaces(), new UiRect(0, 76, 1152, 538));
        m.Open(Controls);
        m.Open(Position);
        UiRect a = m.RectOf(Controls)!.Value, b = m.RectOf(Position)!.Value;
        Assert.False(a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom, $"{b} covers {a}");
    }

    [Fact]
    public void After_the_person_moved_it_it_opens_where_they_left_it_also_in_the_next_run()
    {
        var places = new MemoryFloaterPlaces();
        var first = Make(places, new UiRect(0, 0, 1280, 720));
        first.Open(Controls);
        first.Move(Controls, 100, 120);
        first.Close(Controls);
        var next = Make(places, new UiRect(0, 0, 1280, 720));
        next.Open(Controls);
        var r = next.RectOf(Controls)!.Value;
        Assert.Equal((100f, 120f), (r.X, r.Y));
    }

    // the view and the dock's top in a 1152 x 648 window
    private static FloaterManager WithDock(IFloaterPlaces places)
    {
        var m = Make(places, new UiRect(0, 76, 1152, 538));
        m.SetDockTop(533);
        return m;
    }

    [Fact]
    public void With_the_dock_shown_the_first_place_is_measured_from_the_docks_top()
    {
        var m = WithDock(new MemoryFloaterPlaces());
        m.Open(Controls);
        var r = m.RectOf(Controls)!.Value;
        Assert.Equal((692f, 483f), (r.Right, r.Bottom));
    }

    [Fact]
    public void Growing_to_its_content_with_the_dock_shown_stays_the_same_distance_above_it()
    {
        var m = WithDock(new MemoryFloaterPlaces());
        m.Open(Controls);
        Assert.True(m.FitToContent(Controls, 400, 260));
        Assert.Equal(483f, m.RectOf(Controls)!.Value.Bottom);
    }

    [Fact]
    public void When_the_dock_goes_the_first_place_is_measured_from_the_views_bottom_again()
    {
        var m = WithDock(new MemoryFloaterPlaces());
        m.SetDockTop(null);
        m.Open(Controls);
        Assert.Equal(564f, m.RectOf(Controls)!.Value.Bottom);
    }

    // the official viewer fits a window into its whole floater view, toolbars included (LLFloaterView::adjustToFitScreen)
    [Fact]
    public void A_kept_or_dragged_place_over_the_dock_stays_where_it_is()
    {
        var places = new MemoryFloaterPlaces();
        places.Set(Controls, new UiRect(332, 323, 360, 241));
        places.SetChosen(Controls, true);   // left there by the person
        var m = WithDock(places);
        m.Open(Controls);
        Assert.Equal(new UiRect(332, 323, 360, 241), m.RectOf(Controls)!.Value);
        m.Move(Controls, 100, 360);
        Assert.Equal(360f, m.RectOf(Controls)!.Value.Y);
    }

    [Fact]
    public void The_viewer_tells_the_windows_where_the_dock_is()
    {
        string source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "ShellRoot.cs"));
        Assert.Contains("Shell.Floaters.SetDockTop(_inWorld ? Dock.Position.Y : null);", source);
    }

    [Fact]
    public void The_viewer_registers_Camera_controls_with_the_official_distances()
    {
        string source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "CameraControlsWindow.cs"));
        Assert.Contains("FromBottomRight: new CornerGap(460, 50)", source);
    }
}
