// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A window laid out anew since its size was saved drops that size once, so everything in the new layout shows; its place is kept.</summary>
public class FloaterLayoutChangeTests
{
    private sealed class Store : ISettingsStore
    {
        private string? _text;
        public string? Read() => _text;
        public bool Write(string text) { _text = text; return true; }
    }

    private readonly Store _store = new();
    private static readonly FloaterSpec Before = new("w", "w.title", new UiSize(440, 600), new UiSize(200, 150));
    private static readonly FloaterSpec After = new("w", "w.title", new UiSize(700, 560), new UiSize(200, 150), Layout: 2);

    private FloaterManager Run(FloaterSpec spec)
    {
        var m = new FloaterManager(new SettingsFloaterPlaces(new SettingsService(_store)));
        m.SetBounds(new UiRect(0, 0, 1920, 1080));
        m.Register(spec);
        m.Open("w");
        return m;
    }

    /// <summary>A window moved and sized by the person, then closed, under the layout before the change.</summary>
    private UiRect SavedBefore()
    {
        var m = Run(Before);
        m.Move("w", 120, 70);
        m.ResizeBy("w", ResizeEdges.Right | ResizeEdges.Bottom, m.RectOf("w")!.Value, -40, -100);
        var left = m.RectOf("w")!.Value;
        m.Close("w");
        return left;
    }

    private static UiSize Size(FloaterManager m) => new(m.RectOf("w")!.Value.W, m.RectOf("w")!.Value.H);

    [Fact]
    public void A_size_saved_for_the_old_layout_is_dropped_and_the_place_kept()
    {
        var left = SavedBefore();
        var later = Run(After);
        var now = later.RectOf("w")!.Value;
        Assert.Equal((left.X, left.Y), (now.X, now.Y));
        Assert.Equal(new UiSize(700, 560), Size(later));
    }

    [Fact]
    public void After_the_drop_the_window_is_grown_to_everything_in_it()
    {
        SavedBefore();
        var later = Run(After);
        Assert.True(later.FitToContent("w", 720, 640));
        Assert.Equal(new UiSize(720, 640), Size(later));
    }

    [Fact]
    public void The_old_size_does_not_come_back_when_the_window_was_never_closed()
    {
        var left = SavedBefore();
        Run(After);   // the viewer ends with the window open and nothing more saved
        var again = Run(After);
        Assert.Equal(new UiRect(left.X, left.Y, 700, 560), again.RectOf("w"));
    }

    [Fact]
    public void It_is_dropped_once_so_a_size_chosen_in_the_new_layout_stays()
    {
        SavedBefore();
        var later = Run(After);
        later.ResizeBy("w", ResizeEdges.Right | ResizeEdges.Bottom, later.RectOf("w")!.Value, -50, -60);
        var chosen = later.RectOf("w")!.Value;
        later.Close("w");
        Assert.Equal(chosen, Run(After).RectOf("w"));
    }

    [Fact]
    public void The_build_window_that_now_keeps_room_for_its_message_lines_counts_a_new_layout() =>
        Assert.Equal(2, Viewer.Shell.Build.BuildWindow.Spec.Layout);

    [Fact]
    public void A_window_whose_layout_did_not_change_keeps_its_saved_size()
    {
        var left = SavedBefore();
        Assert.Equal(left, Run(Before).RectOf("w"));
    }

    [Fact]
    public void A_window_first_opened_in_the_new_layout_keeps_what_the_person_then_chooses()
    {
        var first = Run(After);
        first.ResizeBy("w", ResizeEdges.Right | ResizeEdges.Bottom, first.RectOf("w")!.Value, -50, -60);
        var chosen = first.RectOf("w")!.Value;
        first.Close("w");
        Assert.Equal(chosen, Run(After).RectOf("w"));
    }
}
