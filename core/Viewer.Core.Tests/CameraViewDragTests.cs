// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Motion;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Dragging your own avatar up and down in each camera view: the picture never turns over in any of them, and the press that starts the drag turns the avatar as the official viewer does (llagentcamera.cpp setFocusOnAvatar:
/// the view's own angle is taken out, so in the front view the avatar keeps facing the camera). Each test builds its own camera.
/// </summary>
public sealed class CameraViewDragTests
{
    private const double Frame = 1.0 / 60;
    private const float ViewWidth = 2000f;
    private static readonly Vector3 Centre = new(100, 100, 30);

    private static CameraPreset View(string name) => name switch
    {
        "front" => CameraPresets.Front,
        "side" => CameraPresets.Side,
        "high-front" => new CameraPreset("high-front", new Vector3(1.2f, 0f, 3f), Vector3.Zero),
        "high-rear" => new CameraPreset("high-rear", new Vector3(-1.2f, 0f, 3f), new Vector3(0f, 0f, 1f)),
        _ => CameraPresets.Rear,
    };

    /// <summary>Presses on the avatar and drags vertically far past the limit, a few pixels a frame; returns every frame's line of
    /// sight in the avatar's frame (x forward).</summary>
    private static List<Vector3> Drag(string view, float pixelsDownPerFrame) => Drag(view, pixelsDownPerFrame, out _);

    private static List<Vector3> Drag(string view, float pixelsDownPerFrame, out AgentCamera dragged)
    {
        var camera = new AgentCamera { PositionHalfLife = 0, AvatarHeight = 1.9f };
        float heading = 0.7f;
        camera.FaceHeading += h => heading = h;
        var preset = View(view);
        dragged = camera;
        camera.ApplyView(preset.Offset, preset.Focus);
        camera.Pose(Centre, heading, 10.0);
        camera.LockOnAvatarForSteering();
        var tool = new CameraControls(camera);
        tool.MouseDown(CameraMask.None, validPoint: true, mouseSteering: true);
        var sights = new List<Vector3>();
        for (int i = 0; i < 200; i++)
        {
            tool.MouseMoveScreen(0, pixelsDownPerFrame, CameraMask.None, ViewWidth);
            var (eye, target) = camera.Pose(Centre, heading, 10.0);
            sights.Add(Vector3.Transform(Vector3.Normalize(target - eye), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -heading)));
        }
        return sights;
    }

    private static float DegreesFromUp(Vector3 v) => MathF.Acos(Math.Clamp(v.Z, -1f, 1f)) * 180f / MathF.PI;

    [Theory]
    [InlineData("front", 8f)]
    [InlineData("front", -8f)]
    [InlineData("side", 8f)]
    [InlineData("side", -8f)]
    [InlineData("rear", 8f)]
    [InlineData("rear", -8f)]
    [InlineData("high-front", 8f)]
    [InlineData("high-front", -8f)]
    [InlineData("high-rear", 8f)]
    [InlineData("high-rear", -8f)]
    public void A_drag_past_the_limit_never_takes_the_camera_over_or_under_the_avatar(string view, float pixelsDownPerFrame)
    {
        var sights = Drag(view, pixelsDownPerFrame, out var camera);
        var preset = View(view);
        // the drag went all the way to a stop: the official 89 degree stop of the agent's pitch, the sight 5 degrees from straight up, or the sight 179 degrees (the deliberate stops)
        float ahead = MathF.Sign((preset.Focus - AgentCamera.DefaultHeadOffset - preset.Offset).X);   // which way along the avatar the view looks
        float end = DegreesFromUp(sights[^1]), pitched = MathF.Abs(camera.AvatarPitch) * 180f / MathF.PI;
        bool atPitchStop = MathF.Abs(pitched - 89f) < 0.01f;
        Assert.True(atPitchStop || MathF.Abs(end - 5f) < 0.01f || MathF.Abs(end - 179f) < 0.05f, $"stopped early: pitch {pitched:F2}, {end:F2} degrees from straight up");
        Assert.True((sights[0] - sights[^1]).Length() > 0.05f, "the drag did not move the camera");
        // looking back at the avatar, the sight comes nearest straight up at the 89 degree stop: the official number, with no allowance
        float highest = 4.9f;   // the official 5 degrees, less what the camera as drawn may differ by (checked call by call in CameraPitchLimitTests)
        if (ahead < 0f)
        {
            var atStop = Drag(view, 8f, out var stopped);
            if (MathF.Abs(stopped.AvatarPitch * 180f / MathF.PI - 89f) > 0.01f) atStop = Drag(view, -8f, out stopped);
            Assert.Equal(89f, stopped.AvatarPitch * 180f / MathF.PI, 2);
            highest = DegreesFromUp(atStop[^1]) - 0.01f;
        }
        for (int i = 0; i < sights.Count; i++)
        {
            float fromUp = DegreesFromUp(sights[i]);
            Assert.True(sights[i].X * ahead > 0f, $"frame {i}: the camera passed over or under the avatar (sight {sights[i]})");
            Assert.True(fromUp >= highest && fromUp <= 179.05f, $"frame {i}: {fromUp:F2} degrees from straight up (lowest allowed {highest:F2})");
        }
    }

    [Theory]
    [InlineData("front")]
    [InlineData("rear")]
    public void Both_directions_of_a_long_drag_come_to_a_stop_and_stay_there(string view)
    {
        foreach (float way in new[] { 8f, -8f })
        {
            var sights = Drag(view, way);
            Assert.True((sights[^1] - sights[^20]).Length() < 0.002f, $"{view} {way}: still moving, {sights[^20]} to {sights[^1]}");
        }
    }

    [Theory]
    [InlineData("front", 0f)]
    [InlineData("rear", 0f)]
    [InlineData("side", 35.53f)]   // the offset angle (35) turned about the camera's own up with its sight 11.31 degrees down, then flattened
    public void A_press_on_the_avatar_turns_it_by_the_official_amount(string view, float turnDegrees)
    {
        var camera = new AgentCamera { PositionHalfLife = 0, AvatarHeight = 1.9f };
        float? faced = null;
        camera.FaceHeading += h => faced = h;
        var preset = View(view);
        camera.ApplyView(preset.Offset, preset.Focus);
        camera.Pose(Centre, 0.7f, 10.0);
        camera.LockOnAvatarForSteering();
        Assert.NotNull(faced);
        Assert.Equal(0f, MathF.IEEERemainder(faced!.Value - 0.7f - turnDegrees * MathF.PI / 180f, 2 * MathF.PI), 3);
    }

    [Fact]
    public void A_view_reset_from_a_moved_camera_in_the_front_view_turns_the_avatar_to_face_the_camera()
    {
        var camera = new AgentCamera { PositionHalfLife = 0, AvatarHeight = 1.9f };
        float? faced = null;
        camera.FaceHeading += h => faced = h;
        camera.ApplyView(CameraPresets.Front.Offset, CameraPresets.Front.Focus);
        camera.Pose(Centre, 0.7f, 10.0);
        // the camera north of the avatar, looking south at it
        camera.SetCameraPosAndFocus(Centre + new Vector3(0, 3, 1), Centre + new Vector3(0, 0, 1));
        camera.Pose(Centre, 0.7f, 10.0);
        camera.ResetView(changeCamera: true);
        Assert.NotNull(faced);
        Assert.Equal(0f, MathF.IEEERemainder(faced!.Value - MathF.PI / 2, 2 * MathF.PI), 3);
    }

    private static void WithinTheLimits(string when, Vector3 sight)
    {
        float fromUp = DegreesFromUp(sight);
        Assert.True(sight.X > 0f, $"{when}: the camera passed over or under the avatar (sight {sight})");
        Assert.True(fromUp >= 4.9f && fromUp <= 179.05f, $"{when}: {fromUp:F3} degrees from straight up");
    }

    [Fact]
    public void Zooming_in_after_a_drag_to_the_stop_keeps_the_camera_short_of_straight_overhead_and_underneath()
    {
        foreach (float way in new[] { -8f, 8f })
        {
            Drag("rear", way, out var camera);
            camera.SetZoom(AgentCamera.MinZoom);
            for (int i = 0; i < 30; i++)
            {
                var (eye, target) = camera.Pose(Centre, 0.7f, 1.0 / 60);
                WithinTheLimits($"zoomed in after dragging {way}, frame {i}", Vector3.Transform(Vector3.Normalize(target - eye), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -0.7f)));
            }
        }
    }

    [Fact]
    public void A_wall_that_brings_the_camera_close_does_not_let_a_drag_take_it_past_straight_up()
    {
        var camera = new AgentCamera { PositionHalfLife = 0, AvatarHeight = 1.9f };
        camera.Pose(Centre, 0f, 10.0);
        camera.CollidePlane = new Vector4(1f, 0f, 0f, Centre.X - 0.7f);   // a wall 0.7 m behind the avatar, which faces east
        for (int i = 0; i < 200; i++)
        {
            camera.OrbitOver(-8f * 2 * MathF.PI / ViewWidth);
            var (eye, target) = camera.Pose(Centre, 0f, 10.0);
            WithinTheLimits($"frame {i}", Vector3.Normalize(target - eye));
        }
    }
}
