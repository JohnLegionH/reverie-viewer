// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A window that was only moved keeps showing everything when the view changes, and one minimized before it was measured is
/// measured when it is restored.</summary>
public class FloaterGrowthAfterViewTests
{
    private static readonly FloaterSpec Spec = new("w", "w.title", new UiSize(360, 600), new UiSize(200, 150), OpensAtDefault: true);

    private static FloaterManager Run()
    {
        var m = new FloaterManager();
        m.SetBounds(new UiRect(0, 0, 1600, 900));
        m.Register(Spec);
        m.Open("w");
        return m;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_moved_window_keeps_its_growth_when_the_view_changes(bool movedFirst)
    {
        var m = Run();
        if (movedFirst) m.Move("w", 100, 40);
        m.FitToContent("w", 360, 800);
        if (!movedFirst) m.Move("w", 100, 40);
        m.SetBounds(new UiRect(0, 0, 1620, 910));
        var r = m.RectOf("w")!.Value;
        Assert.Equal(new UiRect(100, 40, 360, 800), r);
    }

    [Fact]
    public void A_moved_window_squeezed_by_a_small_view_is_whole_again_in_a_large_one()
    {
        var m = Run();
        m.Move("w", 100, 40);
        m.FitToContent("w", 360, 800);
        m.SetBounds(new UiRect(0, 0, 1600, 500));
        m.SetBounds(new UiRect(0, 0, 1600, 900));
        Assert.Equal(new UiRect(100, 40, 360, 800), m.RectOf("w")!.Value);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_moved_window_minimized_over_a_view_change_is_whole_on_restore(bool viewFirst)
    {
        var m = Run();
        m.Move("w", 100, 40);
        m.FitToContent("w", 360, 800);
        m.SetMinimized("w", true);
        if (viewFirst)
        {
            m.SetBounds(new UiRect(0, 0, 1620, 910));
            m.SetMinimized("w", false);
        }
        else
        {
            m.SetMinimized("w", false);
            m.SetBounds(new UiRect(0, 0, 1620, 910));
        }
        Assert.Equal(new UiRect(100, 40, 360, 800), m.RectOf("w")!.Value);
    }

    /// <summary>The shell's frames, one at a time: what is due is measured.</summary>
    private static List<string> Frames(WindowFitQueue queue, ref ulong now, int count, Func<string, bool> minimized, bool held = false)
    {
        var measured = new List<string>();
        while (count-- > 0)
            measured.AddRange(queue.Take(++now, _ => held, minimized));
        return measured;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_window_minimized_before_its_first_measuring_is_measured_when_restored(bool minimizedFirst)
    {
        var queue = new WindowFitQueue();
        ulong now = 10;
        bool minimized = false;
        queue.Schedule("w", now);
        if (minimizedFirst)
        {
            minimized = true;
            Assert.Empty(Frames(queue, ref now, 60, _ => minimized));
            minimized = false;
            // measured a few frames after it shows again, once its content has laid out
            Assert.Empty(Frames(queue, ref now, WindowFitQueue.FramesBeforeFit - 1, _ => minimized));
            Assert.Equal(["w"], Frames(queue, ref now, 2, _ => minimized));
        }
        else
        {
            Assert.Equal(["w"], Frames(queue, ref now, 4, _ => minimized));
            minimized = true;
        }
        Assert.Empty(Frames(queue, ref now, 10, _ => minimized));
    }

    [Fact]
    public void Whatever_the_order_of_opening_minimizing_and_restoring_each_opening_is_measured_once_while_it_shows()
    {
        for (int seed = 0; seed < 300; seed++)
        {
            var random = new Random(seed);
            var queue = new WindowFitQueue();
            ulong now = 0, shownSince = 0;
            bool minimized = false, waiting = false;
            for (int step = 0; step < 100; step++)
            {
                switch (random.Next(6))
                {
                    case 0 when !waiting: queue.Schedule("w", now); waiting = true; break;
                    case 1: minimized = true; break;
                    case 2: if (minimized) shownSince = now; minimized = false; break;
                    default:
                        var measured = queue.Take(++now, _ => false, _ => minimized);
                        if (measured.Count == 0) break;
                        Assert.True(waiting && !minimized && now >= shownSince + 1, $"seed {seed} step {step}: measured");
                        waiting = false;
                        break;
                }
            }
            minimized = false;
            var rest = Frames(queue, ref now, WindowFitQueue.FramesBeforeFit + 1, _ => false);
            Assert.True(rest.Count == (waiting ? 1 : 0), $"seed {seed}: left waiting {waiting}, measured {rest.Count}");
        }
    }

    [Fact]
    public void A_window_with_a_button_down_on_it_waits()
    {
        var queue = new WindowFitQueue();
        ulong now = 0;
        queue.Schedule("w", now);
        Assert.Empty(Frames(queue, ref now, 20, _ => false, held: true));
        Assert.Equal(["w"], Frames(queue, ref now, 1, _ => false));
    }

    [Fact]
    public void The_shell_uses_the_queue()
    {
        string shell = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "ShellRoot.cs"));
        Assert.Contains("WindowFitQueue", shell);
        Assert.DoesNotContain("_fitDue.Remove", shell);
    }
}
