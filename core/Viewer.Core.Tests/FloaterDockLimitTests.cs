// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The dock limit on every path that shows or re-places a window: opening, growing to the content, restoring from minimized, the view
/// changing size and the dock appearing. A place the person dragged stays. No engine; each test makes its own manager.
/// </summary>
public class FloaterDockLimitTests
{
    private const string Id = "panel";
    private static readonly UiRect Large = new(0, 0, 1920, 1080);

    private static FloaterManager Manager(IFloaterPlaces? places = null)
    {
        var m = new FloaterManager(places ?? new MemoryFloaterPlaces());
        m.SetBounds(Large);
        m.Register(new FloaterSpec(Id, "panel.title", new UiSize(400, 300), new UiSize(200, 150)));
        return m;
    }

    private static UiRect Rect(FloaterManager m) => m.RectOf(Id)!.Value;

    private static void MinimizeAndRestore(FloaterManager m)
    {
        Assert.True(m.SetMinimized(Id, true));
        Assert.True(m.SetMinimized(Id, false));
    }

    [Fact]
    public void Restoring_a_first_place_held_above_the_dock_shows_it_as_it_was_minimized()
    {
        var m = Manager();
        m.SetDockTop(300);
        m.Open(Id);
        var before = Rect(m);
        MinimizeAndRestore(m);
        Assert.Equal(before, Rect(m));
        Assert.Equal(300, Rect(m).Bottom);
    }

    [Fact]
    public void Restoring_a_kept_window_held_above_the_dock_shows_it_as_minimized_and_its_kept_place_stays()
    {
        var places = new MemoryFloaterPlaces();
        places.Set(Id, new UiRect(100, 100, 400, 900));
        var m = Manager(places);
        m.SetDockTop(500);
        m.Open(Id);
        MinimizeAndRestore(m);
        Assert.Equal(new UiRect(100, 0, 400, 500), Rect(m));
        m.Close(Id);
        Assert.Equal(new UiRect(100, 100, 400, 900), places.Get(Id));
    }

    [Fact]
    public void Opening_holds_the_window_above_the_dock()
    {
        var m = Manager();
        m.SetDockTop(300);
        m.Open(Id);
        Assert.Equal(300, Rect(m).Bottom);
    }

    [Fact]
    public void Growing_to_the_content_holds_the_window_above_the_dock()
    {
        var m = Manager();
        m.SetDockTop(500);
        m.Open(Id);
        Assert.True(m.FitToContent(Id, 400, 2000));
        Assert.Equal(new UiRect(40, 0, 400, 500), Rect(m));
    }

    [Fact]
    public void Restoring_after_the_dock_appeared_holds_the_window_above_it()
    {
        var m = Manager();
        m.Open(Id);
        m.SetMinimized(Id, true);
        m.SetDockTop(300);
        m.SetMinimized(Id, false);
        Assert.Equal(300, Rect(m).Bottom);
    }

    [Fact]
    public void A_view_changing_size_keeps_the_window_above_the_dock()
    {
        var m = Manager();
        m.SetDockTop(300);
        m.Open(Id);
        m.SetBounds(new UiRect(0, 0, 1600, 900));
        Assert.Equal(300, Rect(m).Bottom);
    }

    [Fact]
    public void The_dock_appearing_moves_an_open_window_above_it_and_leaving_gives_the_place_back()
    {
        var m = Manager();
        m.Open(Id);
        var first = Rect(m);
        int changes = 0;
        m.Changed += () => changes++;
        m.SetDockTop(300);
        Assert.Equal(300, Rect(m).Bottom);
        Assert.Equal(1, changes);
        m.SetDockTop(null);
        Assert.Equal(first, Rect(m));
    }

    [Fact]
    public void A_dragged_place_stays_over_the_dock_on_every_later_placing()
    {
        var m = Manager();
        m.Open(Id);
        m.Move(Id, 100, 600);
        var dragged = Rect(m);
        m.SetDockTop(300);
        Assert.Equal(dragged, Rect(m));
        m.SetBounds(new UiRect(0, 0, 1600, 950));
        Assert.Equal(dragged, Rect(m));
        MinimizeAndRestore(m);
        Assert.Equal(dragged, Rect(m));
        m.SetMinimized(Id, true);
        m.SetDockTop(350);
        m.SetMinimized(Id, false);
        Assert.Equal(dragged, Rect(m));
    }

    [Fact]
    public void Chat_lines_lifting_the_dock_move_no_open_window()
    {
        var m = Manager();
        m.SetDockTop(340);
        m.Open(Id);
        var before = Rect(m);
        m.DockLift = 40;
        m.SetDockTop(300);
        Assert.Equal(before, Rect(m));
    }

    private sealed class Store : ISettingsStore
    {
        public string? Text;
        public string? Read() => Text;
        public bool Write(string text) { Text = text; return true; }
    }

    private static FloaterManager Run(Store store) => Manager(new SettingsFloaterPlaces(new SettingsService(store)));

    [Fact]
    public void Reopening_a_first_place_that_was_never_dragged_stays_above_the_dock()
    {
        var m = Manager();
        m.SetDockTop(300);
        m.Open(Id);
        Assert.Equal(300, Rect(m).Bottom);
        m.Close(Id);
        m.Open(Id);
        Assert.Equal(300, Rect(m).Bottom);
    }

    [Fact]
    public void Reopening_a_tall_window_that_was_never_dragged_stays_above_the_dock()
    {
        var m = Manager();
        m.Register(new FloaterSpec("low", "low.title", new UiSize(400, 600), new UiSize(200, 150)));
        m.SetDockTop(620);
        m.Open("low");
        var held = m.RectOf("low")!.Value;
        Assert.Equal(620, held.Bottom);
        m.Close("low");
        m.Open("low");
        Assert.Equal(held, m.RectOf("low")!.Value);
    }

    [Fact]
    public void A_saved_place_with_no_mark_is_held_above_the_dock()
    {
        var store = new Store();
        new SettingsService(store).SetText(SettingsFloaterPlaces.KeyOf(Id), "40,40,400,300");
        var m = Run(store);
        m.SetDockTop(300);
        m.Open(Id);
        Assert.Equal(300, Rect(m).Bottom);
    }

    [Fact]
    public void A_dragged_place_keeps_its_mark_between_runs_and_stays_over_the_dock()
    {
        var store = new Store();
        var m = Run(store);
        m.Open(Id);
        m.Move(Id, 100, 600);
        var dragged = Rect(m);
        m.SavePlaces();
        var again = Run(store);
        again.SetDockTop(700);
        again.Open(Id);
        Assert.Equal(dragged, Rect(again));
    }

    [Fact]
    public void A_dragged_place_returns_after_being_reopened_in_a_briefly_small_view()
    {
        var store = new Store();
        var m = Run(store);
        m.SetDockTop(700);
        m.Open(Id);
        m.Move(Id, 100, 600);
        var dragged = Rect(m);
        m.Close(Id);
        m.SetBounds(new UiRect(0, 0, 800, 400));
        m.SetDockTop(200);
        m.Open(Id);
        m.SetBounds(Large);
        m.SetDockTop(700);
        Assert.Equal(dragged, Rect(m));
    }

    [Fact]
    public void A_content_fit_does_not_change_the_persons_place()
    {
        var places = new MemoryFloaterPlaces();
        var m = Manager(places);
        m.SetDockTop(700);
        m.Open(Id);
        m.Move(Id, 100, 600);
        var dragged = Rect(m);
        Assert.True(m.FitToContent(Id, 400, 500));
        Assert.Equal(700, Rect(m).Bottom);
        m.Close(Id);
        Assert.Equal(dragged, places.Get(Id));
    }
}
