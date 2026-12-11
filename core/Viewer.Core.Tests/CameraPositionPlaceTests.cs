// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Where the Camera position window opens. The official viewer's window (floater_preferences_view_advanced.xml) names no place, so it
/// opens at the top-left corner of the view the first time (LLFloater::initFloaterXML, indra/llui/llfloater.cpp), and it has save_rect,
/// so afterwards it opens where the person left it. No engine; each test makes its own manager, so the class runs in parallel.
/// </summary>
public class CameraPositionPlaceTests
{
    private const string Controls = "camera_controls", Position = "camera_position";

    private static FloaterManager Make(IFloaterPlaces places, UiRect? bounds = null)
    {
        var m = new FloaterManager(places);
        m.SetBounds(bounds ?? new UiRect(0, 0, 960, 560));
        m.Register(new FloaterSpec(Controls, "camera.title", new UiSize(360, 240), new UiSize(320, 220)));
        m.Register(new FloaterSpec(Position, "camera.position.title", new UiSize(300, 230), new UiSize(280, 210), OpensTopLeft: true));
        return m;
    }

    private static (float X, float Y) PlaceOf(FloaterManager m, string id) => (m.RectOf(id)!.Value.X, m.RectOf(id)!.Value.Y);

    [Fact]
    public void The_first_time_it_opens_at_the_top_left_corner_of_the_view_not_beside_Camera_controls()
    {
        var m = Make(new MemoryFloaterPlaces());
        m.Open(Controls);
        Assert.True(m.Open(Position));
        Assert.Equal((0f, 0f), PlaceOf(m, Position));
    }

    [Fact]
    public void The_corner_is_the_views_own_where_the_view_does_not_start_at_the_screens()
    {
        var m = Make(new MemoryFloaterPlaces(), new UiRect(12, 48, 960, 560));
        m.Open(Position);
        Assert.Equal((12f, 48f), PlaceOf(m, Position));
    }

    [Fact]
    public void A_window_without_the_flag_still_cascades()
    {
        var m = Make(new MemoryFloaterPlaces());
        m.Open(Controls);
        Assert.Equal((40f, 40f), PlaceOf(m, Controls));
    }

    [Fact]
    public void After_the_person_moved_it_it_opens_where_they_left_it_also_in_the_next_run()
    {
        var places = new MemoryFloaterPlaces();
        var first = Make(places);
        first.Open(Position);
        first.Move(Position, 500, 300);
        first.Close(Position);
        first.Open(Position);
        Assert.Equal((500f, 300f), PlaceOf(first, Position));

        var next = Make(places);
        next.Open(Position);
        Assert.Equal((500f, 300f), PlaceOf(next, Position));
    }

    [Fact]
    public void A_kept_place_off_the_screen_is_brought_onto_it()
    {
        var places = new MemoryFloaterPlaces();
        places.Set(Position, new UiRect(5000, -900, 300, 230));
        var m = Make(places);
        m.Open(Position);
        var r = m.RectOf(Position)!.Value;
        Assert.True(r.X >= 0 && r.Y >= 0 && r.X + r.W <= 960 && r.Y + r.H <= 560, $"{r} is not inside the view");
    }

    [Fact]
    public void The_Camera_controls_button_opens_it_by_the_plain_open_with_the_corner_as_its_first_place()
    {
        string source = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "CameraControlsWindow.cs"));
        Assert.Contains("OpensTopLeft: true", source);
        Assert.Contains("window.OpenPrecise = () => s.Floaters.Open(CameraPositionWindow.FloaterId);", source);
    }
}
