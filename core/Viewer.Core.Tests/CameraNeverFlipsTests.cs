// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Motion;
using Viewer.Shell;
using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>
/// The picture never turns over in any camera view at any zoom, with the camera posed frame by frame (60 a second), so that the
/// zoom and the offset ease as they do on screen. A turn-over is the line of sight's part along the ground reversing between two
/// frames (the camera passing straight over or under what it looks at).
/// </summary>
public sealed class CameraNeverFlipsTests
{
    private readonly ITestOutputHelper _output;
    public CameraNeverFlipsTests(ITestOutputHelper output) => _output = output;

    private static double Frame = 1.0 / 60;
    private const float ViewWidth = 2000f;
    private static readonly Vector3 Centre = new(100, 100, 30);

    private static CameraPreset View(string name) => name switch
    {
        "front" => CameraPresets.Front,
        "side" => CameraPresets.Side,
        _ => CameraPresets.Rear,
    };

    /// <summary>Counts the frames whose ground-plane sight points away from the previous frame's; returns the first such frame's note.</summary>
    private sealed class Watcher
    {
        private Vector3 _last;
        private bool _has;
        public int Flips;
        public string? First;
        public int Frames;
        public float MinHorizontal = float.MaxValue;
        public void See(AgentCamera camera, float heading, string what)
        {
            var (eye, target) = camera.Pose(Centre, heading, Frame);
            var sight = target - eye;
            float horizontal = MathF.Sqrt(sight.X * sight.X + sight.Y * sight.Y);
            MinHorizontal = MathF.Min(MinHorizontal, horizontal);
            Frames++;
            if (_has && sight.X * _last.X + sight.Y * _last.Y < 0f)
            {
                Flips++;
                First ??= $"{what}: sight {sight} after {_last}, pitch {camera.AvatarPitch * 180f / MathF.PI:F2}, distance {camera.Distance:F3}";
            }
            _last = sight;
            _has = true;
        }
    }

    private static (AgentCamera Camera, CameraControls Tool, Watcher Watch, Func<float> Heading) Start(string view)
    {
        var camera = new AgentCamera { AvatarHeight = 1.9f };   // the smoothing as it is on screen
        float heading = 0.7f;
        camera.FaceHeading += h => heading = h;
        var preset = View(view);
        camera.ApplyView(preset.Offset, preset.Focus);
        var watch = new Watcher();
        for (int i = 0; i < 120; i++) watch.See(camera, heading, "settling");
        camera.LockOnAvatarForSteering();
        var tool = new CameraControls(camera);
        tool.MouseDown(CameraMask.None, validPoint: true, mouseSteering: true);
        camera.LeftMouseDown = true;
        return (camera, tool, watch, () => heading);
    }

    [Theory]
    [InlineData("front", 8f, 0)]
    [InlineData("front", -8f, 0)]
    [InlineData("front", 8f, 7)]
    [InlineData("front", -8f, 7)]
    [InlineData("side", 8f, 0)]
    [InlineData("side", -8f, 0)]
    [InlineData("side", 8f, 7)]
    [InlineData("side", -8f, 7)]
    [InlineData("rear", 8f, 0)]
    [InlineData("rear", -8f, 0)]
    [InlineData("rear", 8f, 7)]
    [InlineData("rear", -8f, 7)]
    public void A_drag_and_then_a_zoom_in_never_turns_the_picture_over(string view, float pixelsDownPerFrame, int zoomInClicksBefore)
    {
        var (camera, tool, watch, heading) = Start(view);
        for (int k = 0; k < zoomInClicksBefore; k++)
        {
            camera.ScrollWheel(-1f);
            for (int i = 0; i < 20; i++) watch.See(camera, heading(), $"zooming before the drag, click {k}");
        }
        for (int i = 0; i < 200; i++)
        {
            tool.MouseMoveScreen(0, pixelsDownPerFrame, CameraMask.None, ViewWidth);
            watch.See(camera, heading(), $"dragging, frame {i}");
        }
        tool.MouseUp(); camera.LeftMouseDown = false;
        for (int i = 0; i < 60; i++) watch.See(camera, heading(), "after the drag");
        // then all the way in, then all the way out, a click at a time and each click left to ease
        foreach (float clicks in new[] { -1f, 1f })
            for (int k = 0; k < 12; k++)
            {
                camera.ScrollWheel(clicks);
                for (int i = 0; i < 20; i++) watch.See(camera, heading(), $"zoom {(clicks < 0 ? "in" : "out")}, click {k}, frame {i}");
            }
        _output.WriteLine($"{view} {pixelsDownPerFrame} zoom {zoomInClicksBefore}: {watch.Frames} frames, {watch.Flips} flips, least ground part of the sight {watch.MinHorizontal:F4}");
        Assert.True(watch.Flips == 0, watch.First);
    }

    [Theory]
    [InlineData("front", 8f, 1.0 / 144)]
    [InlineData("front", -8f, 1.0 / 144)]
    [InlineData("front", 8f, 1.0 / 20)]
    [InlineData("front", -8f, 1.0 / 20)]
    [InlineData("front", 8f, 1.0 / 8)]
    [InlineData("front", -8f, 1.0 / 8)]
    [InlineData("side", 8f, 1.0 / 20)]
    [InlineData("side", -8f, 1.0 / 20)]
    [InlineData("rear", 8f, 1.0 / 20)]
    [InlineData("rear", -8f, 1.0 / 20)]
    [InlineData("rear", 8f, 1.0 / 8)]
    [InlineData("rear", -8f, 1.0 / 8)]
    public void A_zoom_in_the_moment_the_button_is_released_never_turns_the_picture_over(string view, float pixelsDownPerFrame, double frame)
    {
        lock (typeof(CameraNeverFlipsTests))
        {
            Frame = frame;
            try
            {
                var (camera, tool, watch, heading) = Start(view);
                int frames = (int)(1.0 / frame * 3.3);
                for (int i = 0; i < frames; i++)
                {
                    tool.MouseMoveScreen(0, pixelsDownPerFrame, CameraMask.None, ViewWidth);
                    watch.See(camera, heading(), $"dragging, frame {i}");
                }
                tool.MouseUp(); camera.LeftMouseDown = false;
                // the zoom starts with the button, while the pitch is still coming back to level
                for (int k = 0; k < 12; k++)
                {
                    camera.ScrollWheel(-1f);
                    for (int i = 0; i < (int)(0.15 / frame) + 1; i++) watch.See(camera, heading(), $"zoom in, click {k}, frame {i}");
                }
                for (int i = 0; i < 200; i++) watch.See(camera, heading(), "settling");
                _output.WriteLine($"{view} {pixelsDownPerFrame} dt {frame:F4}: {watch.Frames} frames, {watch.Flips} flips, least ground part {watch.MinHorizontal:F4}");
                Assert.True(watch.Flips == 0, watch.First);
            }
            finally { Frame = 1.0 / 60; }
        }
    }

    [Theory]
    [InlineData("front", 8f, 1, 3, true)]
    [InlineData("front", -8f, 1, 3, true)]
    [InlineData("front", 8f, 3, 1, true)]
    [InlineData("front", -8f, 3, 1, true)]
    [InlineData("front", 8f, 1, 3, false)]
    [InlineData("front", -8f, 1, 3, false)]
    [InlineData("front", 8f, 8, 2, false)]
    [InlineData("front", -8f, 8, 2, false)]
    [InlineData("side", 8f, 1, 3, true)]
    [InlineData("side", -8f, 1, 3, true)]
    [InlineData("rear", 8f, 1, 3, true)]
    [InlineData("rear", -8f, 1, 3, true)]
    public void Zoom_clicks_in_quick_succession_over_ground_never_turn_the_picture_over(string view, float pixelsDownPerFrame, int clicksAtOnce, int framesBetween, bool ground)
    {
        var (camera, tool, watch, heading) = Start(view);
        if (ground) camera.LandHeight = (_, _) => Centre.Z - 0.95f - 0.4f;
        for (int i = 0; i < 200; i++)
        {
            tool.MouseMoveScreen(0, pixelsDownPerFrame, CameraMask.None, ViewWidth);
            watch.See(camera, heading(), $"dragging, frame {i}");
        }
        tool.MouseUp(); camera.LeftMouseDown = false;
        for (int k = 0; k < 40; k++)
        {
            camera.ScrollWheel(-clicksAtOnce);
            for (int i = 0; i < framesBetween; i++) watch.See(camera, heading(), $"zoom in, burst {k}, frame {i}");
        }
        for (int k = 0; k < 40; k++)
        {
            camera.ScrollWheel(clicksAtOnce);
            for (int i = 0; i < framesBetween; i++) watch.See(camera, heading(), $"zoom out, burst {k}, frame {i}");
        }
        _output.WriteLine($"{view} {pixelsDownPerFrame} bursts of {clicksAtOnce} every {framesBetween} ground {ground}: {watch.Frames} frames, {watch.Flips} flips, least ground part {watch.MinHorizontal:F4}");
        Assert.True(watch.Flips == 0, watch.First);
    }
}
