// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// A window that belongs to another one (the Camera position window, opened from the Camera controls window's "Use precise controls")
/// opens next to it and not over it, unless the person has put it somewhere before, in which case it opens there. No engine; each test
/// makes its own manager, so the class runs in parallel.
/// </summary>
public class FloaterBesideTests
{
    private const string Anchor = "camera_controls", Child = "camera_position";

    private static (FloaterManager M, MemoryFloaterPlaces Places) Make(float width = 960, float height = 560)
    {
        var places = new MemoryFloaterPlaces();
        var m = new FloaterManager(places);
        m.SetBounds(new UiRect(0, 0, width, height));
        m.Register(new FloaterSpec(Anchor, "camera.title", new UiSize(360, 240), new UiSize(320, 220)));
        m.Register(new FloaterSpec(Child, "camera.position.title", new UiSize(300, 230), new UiSize(280, 210)));
        return (m, places);
    }

    private static bool Overlap(UiRect a, UiRect b) => a.X < b.X + b.W && b.X < a.X + a.W && a.Y < b.Y + b.H && b.Y < a.Y + a.H;

    [Fact]
    public void The_window_opens_beside_its_anchor_and_does_not_cover_it()
    {
        var (m, _) = Make();
        m.Open(Anchor);
        Assert.True(m.OpenBeside(Child, Anchor));
        var anchor = m.RectOf(Anchor)!.Value;
        var child = m.RectOf(Child)!.Value;
        Assert.False(Overlap(anchor, child), $"{anchor} and {child} overlap");
        Assert.Equal(anchor.X + anchor.W + FloaterManager.BesideGap, child.X);   // to the right, one gap away
        Assert.Equal(anchor.Y, child.Y);                                          // top edges level
    }

    [Fact]
    public void With_no_room_on_the_right_it_goes_below_the_anchor()
    {
        var (m, _) = Make(width: 480, height: 640);
        m.Open(Anchor);
        m.OpenBeside(Child, Anchor);
        var anchor = m.RectOf(Anchor)!.Value;
        var child = m.RectOf(Child)!.Value;
        Assert.False(Overlap(anchor, child), $"{anchor} and {child} overlap");
        Assert.Equal(anchor.Y + anchor.H + FloaterManager.BesideGap, child.Y);
    }

    [Fact]
    public void With_room_nowhere_it_covers_the_anchor_as_little_as_it_can_and_stays_inside_the_view()
    {
        var (m, _) = Make(width: 480, height: 300);
        m.Open(Anchor);
        m.OpenBeside(Child, Anchor);
        var child = m.RectOf(Child)!.Value;
        Assert.True(child.X >= 0 && child.Y >= 0 && child.X + child.W <= 480 && child.Y + child.H <= 300);
    }

    [Fact]
    public void A_place_the_person_gave_the_window_wins()
    {
        var (m, places) = Make();
        m.Open(Anchor);
        m.Open(Child);
        m.Move(Child, 500, 300);
        m.Close(Child);
        Assert.NotNull(places.Get(Child));
        Assert.True(m.OpenBeside(Child, Anchor));
        Assert.Equal(500, m.RectOf(Child)!.Value.X);
        Assert.Equal(300, m.RectOf(Child)!.Value.Y);
    }

    [Fact]
    public void An_open_window_is_only_raised_not_moved()
    {
        var (m, _) = Make();
        m.Open(Anchor);
        m.OpenBeside(Child, Anchor);
        m.Move(Child, 600, 320);
        m.OpenBeside(Child, Anchor);
        Assert.Equal(600, m.RectOf(Child)!.Value.X);
        Assert.Equal(320, m.RectOf(Child)!.Value.Y);
    }

    [Fact]
    public void With_the_anchor_closed_it_opens_where_any_window_opens()
    {
        var (m, _) = Make();
        Assert.True(m.OpenBeside(Child, Anchor));
        Assert.True(m.IsOpen(Child));
    }

    [Fact]
    public void A_place_the_code_chose_is_not_remembered_so_the_next_opening_is_beside_the_anchor_wherever_it_is_then()
    {
        var (m, places) = Make();
        m.Open(Anchor);
        m.OpenBeside(Child, Anchor);
        m.Close(Child);
        Assert.Null(places.Get(Child));
        m.Move(Anchor, 100, 150);
        m.OpenBeside(Child, Anchor);
        var anchor = m.RectOf(Anchor)!.Value;
        Assert.Equal(anchor.X + anchor.W + FloaterManager.BesideGap, m.RectOf(Child)!.Value.X);
        Assert.Equal(anchor.Y, m.RectOf(Child)!.Value.Y);
    }

    [Fact]
    public void Dragging_it_after_it_opened_is_kept_for_the_next_time()
    {
        var (m, places) = Make();
        m.Open(Anchor);
        m.OpenBeside(Child, Anchor);
        m.Move(Child, 640, 340);
        m.Close(Child);
        Assert.Equal(640, places.Get(Child)!.Value.X);
    }
}
