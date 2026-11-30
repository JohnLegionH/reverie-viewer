// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>A test viewer never holds, confines or moves the system pointer, and nothing in the viewer goes round the one place that
/// asks the engine to.</summary>
public sealed class PointerGateTests
{
    private static (PointerGate Gate, List<string> Engine, List<(string, bool)> Recorded) Make(bool testViewer)
    {
        var engine = new List<string>();
        var recorded = new List<(string, bool)>();
        var gate = new PointerGate(testViewer, on => engine.Add(on ? "capture" : "release"), (x, y) => engine.Add($"warp {x} {y}"))
        {
            Requested = (what, passed) => recorded.Add((what, passed)),
        };
        return (gate, engine, recorded);
    }

    [Fact]
    public void A_test_viewer_records_every_request_and_gives_the_engine_none()
    {
        var (gate, engine, recorded) = Make(testViewer: true);
        gate.SetCaptured(true);
        gate.Warp(10, 20);
        gate.SetCaptured(false);
        Assert.Empty(engine);
        Assert.Equal([("capture", false), ("warp", false), ("release", false)], recorded);
    }

    [Fact]
    public void Another_viewer_passes_every_request_to_the_engine()
    {
        var (gate, engine, recorded) = Make(testViewer: false);
        gate.SetCaptured(true);
        gate.Warp(10, 20);
        gate.SetCaptured(false);
        Assert.Equal(["capture", "warp 10 20", "release"], engine);
        Assert.Equal([("capture", true), ("warp", true), ("release", true)], recorded);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(true, true, false, false)]
    [InlineData(true, false, true, false)]
    [InlineData(false, true, true, false)]
    public void Only_a_test_viewer_takes_a_left_drag_from_a_number_box(bool testViewer, bool motion, bool leftHeld, bool taken) =>
        Assert.Equal(taken, Make(testViewer).Gate.TakesNumberBoxDrag(motion, leftHeld));

    [Theory]
    [InlineData(true, "", true)]
    [InlineData(true, "--automation", true)]
    [InlineData(false, "", false)]
    [InlineData(false, "--grid=http://example.org", false)]
    [InlineData(false, "--test-render", true)]
    [InlineData(false, "--s1-smoke", true)]
    [InlineData(false, "--nv-test-window=1280x720", true)]
    public void A_development_build_and_a_harness_run_are_test_viewers(bool developmentBuild, string argument, bool test) =>
        Assert.Equal(test, PointerGate.IsTestViewer(developmentBuild, argument.Length == 0 ? [] : [argument]));

    /// <summary>The engine calls that hold, confine, hide or move the system pointer, as C# and the engine's script spell them.</summary>
    private static readonly Regex PointerCall = new(@"\bMouseMode\s*=(?!=)|\bMouseSetMode\b|\bSetMouseMode\b|\bWarpMouse\b|\bmouse_mode\b|\bwarp_mouse\b|\bmouse_set_mode\b|\bMouseWarp\b|PropertyName\.MouseMode\b|\bSetCursorPos\b|\bClipCursor\b");

    private const string TheOnePlace = "host/Viewer.Godot/PointerControl.cs";

    [Fact]
    public void Nothing_but_the_one_place_sets_the_mouse_mode_or_moves_the_pointer()
    {
        var found = new List<string>();
        int read = 0;
        foreach (var top in new[] { "host", "core", "addons" })
        {
            string folder = Path.Combine(TestPaths.RepoRoot, top);
            if (!Directory.Exists(folder)) continue;
            foreach (var file in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
            {
                string name = Path.GetRelativePath(TestPaths.RepoRoot, file).Replace('\\', '/');
                if (Path.GetExtension(name) is not (".cs" or ".gd" or ".tscn" or ".godot")) continue;
                if (Regex.IsMatch(name, @"(^|/)(bin|obj|\.godot|build)/") || name.StartsWith("core/Viewer.Core.Tests/", StringComparison.Ordinal)) continue;
                read++;
                if (name == TheOnePlace) continue;
                var lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                    if (!lines[i].TrimStart().StartsWith("//", StringComparison.Ordinal) && PointerCall.IsMatch(lines[i]))
                        found.Add($"{name}:{i + 1}: {lines[i].Trim()}");
            }
        }
        Assert.True(read > 100, $"only {read} source files read");
        Assert.True(found.Count == 0, "pointer calls outside " + TheOnePlace + ":\n" + string.Join("\n", found));
    }

    [Fact]
    public void The_host_puts_the_gate_in_place_before_any_window_is_made_and_it_covers_number_boxes()
    {
        string main = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.cs"));
        int installed = main.IndexOf("PointerControl.Install(", StringComparison.Ordinal);
        Assert.True(installed >= 0, "Main does not install the pointer gate");
        Assert.True(installed < main.IndexOf("new S1Smoke()", StringComparison.Ordinal), "the gate is installed after the first mode starts");
        string control = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, TheOnePlace.Replace('/', Path.DirectorySeparatorChar)));
        Assert.Contains("NodeAdded", control);
        Assert.Contains("SpinBox", control);
        Assert.Contains("TakesNumberBoxDrag", control);
        Assert.Contains("AcceptEvent()", control);
    }
}
