// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Motion;
using Viewer.Shell;
using Xunit;
using Xunit.Abstractions;

namespace Viewer.Core.Tests;

/// <summary>
/// The pitch of the avatar under a vertical drag against the official LLAgent::pitch (llagent.cpp lines 1431-1468), call by call.
/// The reference below is that function as written: a positive angle stops where the agent's at axis is 179 degrees from up; a
/// negative one stops where the line from the drawn camera to the focus is 5 degrees from up, and from inside 5 degrees it pushes
/// back out to 5 (the angle then has the other sign); the reference up is the world's, or while seated the world's turned by the
/// inverse of the seat's rotation (getReferenceUpVector). There is one deliberate difference: in a view that looks back at the
/// avatar (the front views) a negative angle raises the camera towards and over the avatar's head, where the official viewer has
/// no stop; there it is also cut at 89 degrees of the agent's pitch and at 179 degrees of the sight from straight up, so the
/// picture never turns over. Where those cuts do not bind, the move is exactly the official one.
/// </summary>
public sealed class CameraPitchLimitTests
{
    private readonly ITestOutputHelper _output;
    public CameraPitchLimitTests(ITestOutputHelper output) => _output = output;

    private const float Degree = MathF.PI / 180f;
    private static readonly Vector3 Centre = new(100, 100, 30);

    private static CameraPreset View(string name) => name switch
    {
        "front" => CameraPresets.Front,
        "side" => CameraPresets.Side,
        "high-front" => new CameraPreset("high-front", new Vector3(1.2f, 0f, 3f), Vector3.Zero),
        "high-rear" => new CameraPreset("high-rear", new Vector3(-1.2f, 0f, 3f), new Vector3(0f, 0f, 1f)),
        "under" => new CameraPreset("under", new Vector3(-0.1f, 0f, -3f), new Vector3(0f, 0f, 1f)),
        _ => CameraPresets.Rear,
    };

    private static bool LooksBack(string view) => (View(view).Focus - AgentCamera.DefaultHeadOffset - View(view).Offset).X < 0f;

    private static float AngleBetween(Vector3 a, Vector3 b) =>
        MathF.Acos(Math.Clamp(Vector3.Dot(Vector3.Normalize(a), Vector3.Normalize(b)), -1f, 1f));

    /// <summary>LLAgent::pitch: the angle that is applied, from the drawn camera, the drawn focus, the agent's at axis and the reference up.</summary>
    private static float Official(float angle, Vector3 eye, Vector3 focus, float atFromUp, Vector3 up)
    {
        if (angle >= 0f)
        {
            if (atFromUp + angle > 179f * Degree) angle = 179f * Degree - atFromUp;
        }
        else
        {
            float fromUp = AngleBetween(focus - eye, up);
            if (fromUp + angle < 5f * Degree) angle = 5f * Degree - fromUp;
        }
        return angle;
    }

    private static AgentCamera Posed(string view, float zoom, Quaternion? seat, bool ground)
    {
        // the button held, as in a drag: the pitch is not levelled between frames
        var camera = new AgentCamera { PositionHalfLife = 0, AvatarHeight = 1.9f, SeatRotation = seat, LeftMouseDown = true };
        if (ground) camera.LandHeight = (_, _) => Centre.Z - 0.95f - 0.4f;
        var preset = View(view);
        camera.ApplyView(preset.Offset, preset.Focus);
        camera.SetZoom(zoom);
        camera.Pose(Centre, 0.7f, 10.0);
        return camera;
    }

    /// <summary>Whether a move ended where the back view's own cuts say: 89 degrees of the agent's pitch, or the sight 179 degrees from up.</summary>
    private static bool AtABackViewStop(AgentCamera camera)
    {
        var (eye, focus) = camera.Pose(Centre, 0.7f, 10.0);
        return MathF.Abs(camera.AvatarPitch / Degree + 89f) < 0.01f || MathF.Abs(AngleBetween(focus - eye, Vector3.UnitZ) / Degree - 179f) < 0.05f;
    }

    /// <summary>Drags one way and then the other in steps of <paramref name="step"/> radians, posing before each, and checks every call.</summary>
    private static void Check(string view, float zoom, Quaternion? seat, bool ground, float step)
    {
        var camera = Posed(view, zoom, seat, ground);
        float? turned = null;
        camera.PitchAvatar = r => turned = r;
        var up = seat is { } s ? Vector3.Transform(Vector3.UnitZ, Quaternion.Inverse(s)) : Vector3.UnitZ;
        bool looksBack = LooksBack(view);
        foreach (float angle in new[] { step, -step, -step, step })
        {
            for (int i = 0; i < 60; i++)
            {
                var (eye, focus) = camera.Pose(Centre, 0.7f, 10.0);
                float atFromUp = 90f * Degree + (seat is null ? camera.AvatarPitch : 0f);
                float official = Official(angle, eye, focus, atFromUp, up);
                turned = null;
                camera.OrbitOver(angle);
                float applied = turned ?? 0f;
                string what = $"{view} zoom {zoom} seat {seat is not null} ground {ground}: step {i} of {angle / Degree:F2}: applied {applied / Degree:F3}, official {official / Degree:F3} degrees";
                if (looksBack && angle < 0f && seat is null && MathF.Abs(applied - official) > 0.0006f)
                {
                    Assert.True(applied > official, what);   // a shorter move
                    Assert.True(AtABackViewStop(camera), $"{what}: not at a stop of the back view");
                }
                else Assert.True(MathF.Abs(applied - official) < 0.0006f, what);
            }
        }
    }

    [Theory]
    [InlineData("rear")]
    [InlineData("side")]
    [InlineData("front")]
    [InlineData("high-front")]
    [InlineData("high-rear")]
    public void Every_pitch_on_the_avatar_is_the_official_one_at_each_zoom(string view)
    {
        foreach (float zoom in new[] { 0.25f, 0.5f, 1f, 2f, 5f })
            foreach (float step in new[] { 0.5f * Degree, 4f * Degree })
                Check(view, zoom, null, ground: false, step);
    }

    [Theory]
    [InlineData("rear")]
    [InlineData("side")]
    [InlineData("high-rear")]
    public void Every_pitch_is_the_official_one_with_the_camera_held_up_by_the_ground(string view)
    {
        foreach (float zoom in new[] { 0.5f, 1f, 3f })
            Check(view, zoom, null, ground: true, 3f * Degree);
    }

    [Fact]
    public void A_negative_pitch_from_inside_5_degrees_of_straight_up_is_pushed_back_out_to_5_degrees()
    {
        // llagent.cpp 1458-1461: the view from almost straight underneath what it looks at (about 1.9 degrees from up)
        var camera = Posed("under", 1f, null, ground: false);
        var (eye, focus) = camera.Pose(Centre, 0.7f, 10.0);
        float fromUp = AngleBetween(focus - eye, Vector3.UnitZ);
        Assert.True(fromUp < 4f * Degree, $"the view is {fromUp / Degree:F2} degrees from up");
        float? turned = null;
        camera.PitchAvatar = r => turned = r;
        camera.OrbitOver(-0.01f);
        Assert.NotNull(turned);
        Assert.Equal(5f * Degree - fromUp, turned!.Value, 3);
    }

    [Fact]
    public void On_a_seat_the_5_degrees_are_measured_from_the_world_up_turned_by_the_inverse_of_the_seats_rotation()
    {
        Check("rear", 1f, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 20f * Degree), ground: false, 3f * Degree);
        Check("side", 2f, Quaternion.CreateFromAxisAngle(Vector3.UnitX, -25f * Degree), ground: false, 3f * Degree);
    }

    [Fact]
    public void The_5_degrees_are_measured_from_the_camera_as_drawn_not_as_it_is_going_to_be()
    {
        // pulled in to the closest zoom, the camera is drawn part of the way: farther than the distance asked for
        var camera = Posed("rear", 1f, null, ground: false);
        camera.SetZoom(AgentCamera.MinZoom);
        var (eye, focus) = camera.Pose(Centre, 0.7f, 0.01);
        Assert.True(camera.Distance > camera.TargetDistance + 0.5f);
        float fromUp = AngleBetween(focus - eye, Vector3.UnitZ);
        float? turned = null;
        camera.PitchAvatar = r => turned = r;
        camera.OrbitOver(-3f);
        Assert.Equal(5f * Degree - fromUp, turned!.Value, 3);
    }

    [Fact]
    public void A_zoom_takes_the_pitch_back_only_as_far_as_the_sight_needs_and_never_past_level()
    {
        // the second deliberate difference: the official viewer never takes a pitch back, but a zoom that brings the camera closer turns the
        // sight past straight up; without this step the picture turns over (seen in live drags)
        var camera = Posed("rear", 1f, null, ground: false);
        for (int i = 0; i < 120; i++)
        {
            camera.Pose(Centre, 0.7f, 10.0);
            camera.OrbitOver(-4f * Degree);
        }
        camera.Pose(Centre, 0.7f, 10.0);
        float held = camera.AvatarPitch;
        Assert.True(held < -60f * Degree, $"pitch {held / Degree:F1}");
        camera.SetZoom(AgentCamera.MinZoom);
        var (eye, focus) = camera.Pose(Centre, 0.7f, 10.0);
        Assert.True(camera.AvatarPitch >= held && camera.AvatarPitch <= 0f, $"{held / Degree:F2} became {camera.AvatarPitch / Degree:F2}");
        Assert.True(AngleBetween(focus - eye, Vector3.UnitZ) >= 5f * Degree - 1e-3f);
        Assert.True(Vector3.Dot(Vector3.Normalize(new Vector3(focus.X - eye.X, focus.Y - eye.Y, 0f)), new Vector3(MathF.Cos(0.7f), MathF.Sin(0.7f), 0f)) > 0f, "the camera passed under the avatar");
    }

    /// <summary>The stops reached by dragging far each way, as a table: view, distance, direction, the camera's pitch, the sight from straight up.</summary>
    [Fact]
    public void The_stops_at_several_distances_are_the_official_ones()
    {
        var lines = new List<string> { "view\tzoom\tdirection\tofficial_pitch\tcamera_pitch\tcamera_from_up" };
        foreach (string view in new[] { "rear", "side", "front" })
            foreach (float zoom in new[] { 0.25f, 0.5f, 1f, 2f, 4f })
                foreach (float angle in new[] { 1f * Degree, -1f * Degree })
                {
                    var camera = Posed(view, zoom, null, ground: false);
                    bool looksBack = LooksBack(view);
                    float official = 0f;
                    for (int i = 0; i < 400; i++)
                    {
                        var (eye, focus) = camera.Pose(Centre, 0.7f, 10.0);
                        float applied = Official(angle, eye, focus, 90f * Degree + official, Vector3.UnitZ);
                        camera.OrbitOver(angle);
                        if (looksBack && angle < 0f) applied = camera.AvatarPitch - official;   // the deliberate difference: checked below
                        if (MathF.Abs(applied) > 1e-4f) official += applied;   // as in LLAgent::pitch, a smaller angle turns nothing
                    }
                    var (e2, f2) = camera.Pose(Centre, 0.7f, 10.0);
                    float fromUp = AngleBetween(f2 - e2, Vector3.UnitZ) / Degree;
                    lines.Add(string.Join('\t', view, zoom, angle > 0 ? "down" : "up", (official / Degree).ToString("F3"), (camera.AvatarPitch / Degree).ToString("F3"), fromUp.ToString("F3")));
                    if (looksBack && angle < 0f) Assert.True(AtABackViewStop(camera), $"{view} {zoom}: pitch {camera.AvatarPitch / Degree:F2}, sight {fromUp:F2} from up");
                    else Assert.True(MathF.Abs(camera.AvatarPitch) <= MathF.Abs(official) + 0.001f, $"{view} zoom {zoom} {(angle > 0 ? "down" : "up")}: official {official / Degree:F3}, camera {camera.AvatarPitch / Degree:F3} (the camera may come back from the official figure, never go past it)");
                }
        foreach (var line in lines) _output.WriteLine(line);
    }
}
