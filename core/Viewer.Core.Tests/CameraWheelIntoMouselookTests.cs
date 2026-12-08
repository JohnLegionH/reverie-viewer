// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Motion;
using Viewer.Shell;
using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>
/// A drag on the avatar that pushes the camera into the ground, with the region's camera plane at the ground, and then the wheel turned
/// in. The plane shortens the distance the camera eases towards, and the wheel's next zoom is worked out from that shortened distance, as
/// the official viewer does (llagentcamera.cpp handleScrollWheel 2103-2108 reads mTargetCameraDistance, which calcCameraPositionTargetGlobal
/// 1855-1886 shortens at the plane; cameraOrbitIn 991-996 enters mouse-look below the closest zoom). So a click that would stop short of
/// the closest zoom on open ground can enter mouse-look here. Mouse-look looks along the avatar, which in the front view is the other way
/// along the ground from the third-person view: that switch is not the picture turning over. These tests pose the camera frame by frame
/// and check, on every pair of third-person frames, that the camera's right-hand direction (the sight crossed with up, as the picture is
/// drawn with up kept up) never reverses, which is what a camera passing straight over or under what it looks at does.
/// </summary>
public sealed class CameraWheelIntoMouselookTests
{
    private readonly ITestOutputHelper _output;
    public CameraWheelIntoMouselookTests(ITestOutputHelper output) => _output = output;

    private static readonly Vector3 Centre = new(100, 100, 30);
    private const float GroundBelowCentre = 0.95f, ViewWidth = 2000f;

    private static CameraPreset View(string name) => name switch
    {
        "front" => CameraPresets.Front,
        "side" => CameraPresets.Side,
        _ => CameraPresets.Rear,
    };

    private sealed class Run
    {
        public readonly AgentCamera Camera = new() { AvatarHeight = 1.9f };
        public float Heading = 0.7f;
        public double Frame;
        public int Frames, TurnOvers, MouselookClicks = -1;
        public string? First;
        private Vector3 _lastRight, _lastSight;
        private bool _has;

        /// <summary>Poses one frame; a third-person frame is compared with the third-person frame before it.</summary>
        public void See(string what)
        {
            if (Camera.Mode != CameraViewMode.ThirdPerson) { _has = false; return; }
            var (eye, target) = Camera.Pose(Centre, Heading, Frame);
            var sight = Vector3.Normalize(target - eye);
            var right = Vector3.Cross(sight, Vector3.UnitZ);
            Frames++;
            if (_has && Vector3.Dot(right, _lastRight) < 0f)
            {
                TurnOvers++;
                First ??= $"{what}: sight {sight} after {_lastSight}, pitch {Camera.AvatarPitch * 180f / MathF.PI:F2}, distance {Camera.Distance:F3}";
            }
            _lastRight = right;
            _lastSight = sight;
            _has = true;
        }

        public Vector3 LastSight => _lastSight;
    }

    private static Run Start(string view, bool plane, double frame)
    {
        var run = new Run { Frame = frame };
        run.Camera.FaceHeading += h => run.Heading = h;
        run.Camera.YawAvatar = r => run.Heading += r;
        run.Camera.ApplyView(View(view).Offset, View(view).Focus);
        float land = Centre.Z - GroundBelowCentre;
        run.Camera.LandHeight = (_, _) => land;
        // the region's camera plane at the ground, the camera kept on the avatar's side of it (above)
        if (plane) run.Camera.CollidePlane = new Vector4(0f, 0f, 1f, land);
        for (int i = 0; i < (int)(2 / frame); i++) run.See("settling");
        return run;
    }

    /// <summary>Presses the avatar and drags straight up or down (and sideways by <paramref name="sideways"/> pixels a step) for
    /// <paramref name="seconds"/>, then lets go and lets the camera settle for a second.</summary>
    private static void DragToTheStop(Run run, float pixelsDownPerFrame, float sideways = 0f, double seconds = 3)
    {
        run.Camera.LockOnAvatarForSteering();
        var tool = new CameraControls(run.Camera);
        tool.MouseDown(CameraMask.None, validPoint: true, mouseSteering: true);
        run.Camera.LeftMouseDown = true;
        int steps = (int)(seconds / run.Frame);
        float perFrame = pixelsDownPerFrame * (float)(run.Frame * 60);
        for (int i = 0; i < steps; i++)
        {
            tool.MouseMoveScreen(sideways, perFrame, CameraMask.None, ViewWidth);
            run.See($"dragging, frame {i}");
        }
        tool.MouseUp();
        run.Camera.LeftMouseDown = false;
        for (int i = 0; i < (int)(1 / run.Frame); i++) run.See("after the drag");
    }

    /// <summary>Wheel clicks in, <paramref name="perBurst"/> at once, with <paramref name="secondsBetween"/> of frames between bursts,
    /// until <paramref name="clicks"/> have gone or the view left third person; records the click that entered mouse-look.</summary>
    private static void WheelIn(Run run, int clicks, int perBurst, double secondsBetween)
    {
        int sent = 0;
        while (sent < clicks && run.Camera.Mode == CameraViewMode.ThirdPerson)
        {
            for (int b = 0; b < perBurst && sent < clicks; b++, sent++)
                if (run.Camera.ScrollWheel(-1f) && run.MouselookClicks < 0) run.MouselookClicks = sent + 1;
            for (int i = 0; i < Math.Max(1, (int)(secondsBetween / run.Frame)); i++) run.See($"zoom in, {sent} clicks");
        }
    }

    [Fact]
    public void The_front_view_pushed_into_the_ground_plane_then_eight_clicks_in_enters_mouse_look_from_a_camera_that_never_turned_over()
    {
        // what a live run did: Front, mouse pushed down to the stop (the camera goes under the head and meets the ground), released,
        // then eight wheel clicks in a click at a time; on open ground eight clicks reach the closest zoom and stay in third person
        var run = Start("front", plane: true, frame: 1.0 / 60);
        DragToTheStop(run, 5f);
        WheelIn(run, clicks: 8, perBurst: 1, secondsBetween: 0.45);
        _output.WriteLine($"mouse-look at click {run.MouselookClicks}; {run.Frames} third-person frames, {run.TurnOvers} turn-overs; last sight {run.LastSight}");
        Assert.Equal(CameraViewMode.Mouselook, run.Camera.Mode);
        Assert.InRange(run.MouselookClicks, 1, 8);
        Assert.True(run.TurnOvers == 0, run.First);
        // the last third-person sight still points from the front of the avatar back at it along the ground: the camera did not pass
        // over or under the focus before the switch (the avatar faces along its heading; the front view looks the other way)
        var facing = new Vector2(MathF.Cos(run.Heading), MathF.Sin(run.Heading));
        Assert.True(Vector2.Dot(new Vector2(run.LastSight.X, run.LastSight.Y), facing) < 0f, $"last sight {run.LastSight}");
    }

    [Fact]
    public void The_same_drag_and_clicks_without_the_plane_stay_in_third_person_at_the_closest_zoom()
    {
        var run = Start("front", plane: false, frame: 1.0 / 60);
        DragToTheStop(run, 5f);
        WheelIn(run, clicks: 8, perBurst: 1, secondsBetween: 0.45);
        Assert.Equal(CameraViewMode.ThirdPerson, run.Camera.Mode);
        Assert.InRange(run.Camera.Zoom, AgentCamera.MinZoom, AgentCamera.MinZoom * 1.001f);
        Assert.True(run.TurnOvers == 0, run.First);
    }

    [Theory]
    [InlineData("front", 5f, 0f, true, 60, 1, 0.45)]
    [InlineData("front", -5f, 0f, true, 60, 1, 0.45)]
    [InlineData("front", 5f, 0f, true, 60, 3, 0.05)]
    [InlineData("front", -5f, 0f, true, 60, 3, 0.05)]
    [InlineData("front", 5f, 0f, true, 20, 8, 0.05)]
    [InlineData("front", -5f, 0f, true, 144, 8, 0.0)]
    [InlineData("front", 5f, 3f, true, 60, 2, 0.1)]
    [InlineData("front", -5f, -3f, false, 60, 2, 0.1)]
    [InlineData("front", 5f, 0f, false, 8, 2, 0.1)]
    [InlineData("side", 5f, 0f, true, 60, 1, 0.45)]
    [InlineData("side", -5f, 0f, true, 60, 1, 0.45)]
    [InlineData("side", 5f, 0f, true, 20, 3, 0.05)]
    [InlineData("side", -5f, 3f, true, 144, 8, 0.0)]
    [InlineData("side", -5f, 0f, false, 8, 2, 0.1)]
    [InlineData("rear", 5f, 0f, true, 60, 1, 0.45)]
    [InlineData("rear", -5f, 0f, true, 60, 1, 0.45)]
    [InlineData("rear", 5f, 0f, true, 20, 3, 0.05)]
    [InlineData("rear", -5f, 0f, true, 144, 8, 0.0)]
    [InlineData("rear", -5f, -3f, true, 60, 2, 0.1)]
    [InlineData("rear", 5f, 0f, false, 8, 2, 0.1)]
    public void A_drag_to_the_stop_then_wheel_bursts_never_turn_the_drawn_picture_over(string view, float pixelsDownPerFrame, float sideways, bool plane, int framesPerSecond, int perBurst, double secondsBetween)
    {
        var run = Start(view, plane, 1.0 / framesPerSecond);
        DragToTheStop(run, pixelsDownPerFrame, sideways);
        WheelIn(run, clicks: 12, perBurst, secondsBetween);
        // and back out again, if still in third person
        for (int k = 0; k < 12 && run.Camera.Mode == CameraViewMode.ThirdPerson; k++)
        {
            run.Camera.ScrollWheel(perBurst);
            for (int i = 0; i < Math.Max(1, (int)(secondsBetween / run.Frame)); i++) run.See($"zoom out, burst {k}");
        }
        _output.WriteLine($"{view} {pixelsDownPerFrame}/{sideways} plane {plane} {framesPerSecond} fps bursts of {perBurst}: {run.Frames} third-person frames, {run.TurnOvers} turn-overs, mouse-look at click {run.MouselookClicks}");
        Assert.True(run.Frames > 50, "too few third-person frames to say anything");
        Assert.True(run.TurnOvers == 0, run.First);
    }
}
