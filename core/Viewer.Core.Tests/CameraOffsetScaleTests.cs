// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Motion;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The official camera offset settings: CameraOffsetRearView and FocusOffsetRearView (the picked view's two offsets) and CameraOffsetScale
/// (llagentcamera.cpp 1827-1828: the camera offset is the zoom fraction times the rear-view offset times the scale; 989 and 2105-2108: the
/// wheel's zoom fraction is measured against that scaled length).
/// </summary>
public class CameraOffsetScaleTests
{
    private static readonly Vector3 Avatar = new(100, 100, 30);

    private static (Vector3 Eye, Vector3 Target) PoseOf(AgentCamera camera, float heading = 0.7f) =>
        camera.Pose(Avatar, heading, 10.0);   // long enough for the easing and the smoothing to have arrived

    private static Vector3 Turned(Vector3 v, float heading) => Vector3.Transform(v, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, heading));

    [Fact]
    public void The_scale_starts_at_one_and_the_default_offsets_are_the_official_ones()
    {
        Assert.Equal(1f, new FollowCamera().OffsetScale);
        Assert.Equal(new Vector3(-3f, 0f, 0.75f), AgentCamera.CameraOffset);
        Assert.Equal(new Vector3(1f, 0f, 1f), AgentCamera.FocusOffset);
    }

    [Fact]
    public void With_nothing_set_the_camera_is_where_the_official_formula_puts_it()
    {
        // eye = avatar + head offset + (-3, 0, 0.75) turned with the avatar; focus = avatar + (1, 0, 1) turned with it
        var (eye, target) = PoseOf(new FollowCamera());
        var expectedEye = Avatar + new Vector3(0, 0, 1) + Turned(new Vector3(-3f, 0f, 0.75f), 0.7f);
        var expectedTarget = Avatar + Turned(new Vector3(1f, 0f, 1f), 0.7f);
        Assert.True((eye - expectedEye).Length() < 0.005f, $"eye {eye} against {expectedEye}");
        Assert.True((target - expectedTarget).Length() < 0.005f, $"target {target} against {expectedTarget}");
    }

    [Fact]
    public void A_scale_of_one_set_on_purpose_changes_nothing_in_any_state_of_the_camera()
    {
        foreach (var setup in new Action<AgentCamera>[]
                 {
                     _ => { },
                     c => c.SetZoom(2.2f),
                     c => c.SetOrbit(0.9f, 0.3f),
                     c => c.ApplyView(CameraPresets.Front.Offset, CameraPresets.Front.Focus),
                     c => c.ApplyView(CameraPresets.Side.Offset, CameraPresets.Side.Focus),
                     c => c.CollidePlane = new Vector4(1, 0, 0, 101f),
                 })
        {
            var plain = new FollowCamera();
            var set = new FollowCamera { OffsetScale = 1f };
            setup(plain);
            setup(set);
            var a = PoseOf(plain);
            var b = PoseOf(set);
            Assert.Equal(a.Eye, b.Eye);
            Assert.Equal(a.Target, b.Target);
            Assert.Equal(plain.TargetDistance, set.TargetDistance);
        }
    }

    [Fact]
    public void A_scale_multiplies_the_camera_offset_and_leaves_the_focus_alone()
    {
        var (eye1, target1) = PoseOf(new FollowCamera());
        var (eye2, target2) = PoseOf(new FollowCamera { OffsetScale = 2f });
        var head = Avatar + new Vector3(0, 0, 1);
        Assert.True(((eye2 - head) - (eye1 - head) * 2f).Length() < 0.005f, $"eye {eye2}");
        Assert.True((target2 - target1).Length() < 0.005f, $"target {target2} against {target1}");
    }

    [Fact]
    public void A_scale_under_one_brings_the_camera_in()
    {
        var camera = new FollowCamera { OffsetScale = 0.5f };
        PoseOf(camera);
        Assert.Equal(AgentCamera.CameraOffset.Length() * 0.5f, camera.TargetDistance, 3);
    }

    [Fact]
    public void A_negative_scale_puts_the_camera_ahead_of_the_avatar()
    {
        var (eye, _) = PoseOf(new FollowCamera { OffsetScale = -1f }, 0f);
        var head = Avatar + new Vector3(0, 0, 1);
        Assert.True((eye - (head - AgentCamera.CameraOffset)).Length() < 0.005f, $"eye {eye}");
    }

    [Fact]
    public void A_scale_that_is_not_a_number_means_one()
    {
        Assert.Equal(1f, new FollowCamera { OffsetScale = float.NaN }.OffsetScale);
        Assert.Equal(1f, new FollowCamera { OffsetScale = float.PositiveInfinity }.OffsetScale);
    }

    [Fact]
    public void The_wheel_zooms_by_the_same_fraction_whatever_the_scale()
    {
        // handleScrollWheel 2105-2108: the fraction is the target distance over the offset length times the scale
        foreach (float scale in new[] { 0.5f, 1f, 2f, 3f })
        {
            var camera = new FollowCamera { OffsetScale = scale };
            PoseOf(camera);
            camera.ScrollWheel(-2f);
            Assert.Equal(1f / MathF.Sqrt(2f), camera.Zoom, 3);
        }
    }

    [Fact]
    public void A_zoom_in_by_metres_is_measured_against_the_scaled_offset()
    {
        // cameraOrbitIn 989-996: zoom = (target distance - metres) / (offset length * scale)
        var camera = new FollowCamera { OffsetScale = 2f };
        PoseOf(camera);
        float full = AgentCamera.CameraOffset.Length() * 2f;
        camera.OrbitIn(full / 2f);
        Assert.Equal(0.5f, camera.Zoom, 3);
    }

    [Fact]
    public void A_view_taken_with_a_scale_puts_the_camera_back_where_it_was_with_the_same_scale()
    {
        var seen = new FollowCamera { OffsetScale = 2f };
        seen.SetOrbit(1.1f, 0.3f);
        seen.SetZoom(1.5f);
        var before = PoseOf(seen);
        var (offset, focus) = seen.CurrentView();

        var picked = new FollowCamera { OffsetScale = 2f };
        picked.ApplyView(offset, focus);
        var after = PoseOf(picked);
        Assert.True((before.Eye - after.Eye).Length() < 0.005f, $"eye {after.Eye} against {before.Eye}");
        Assert.True((before.Target - after.Target).Length() < 0.005f, $"target {after.Target} against {before.Target}");
    }

    [Fact]
    public void Picking_a_preset_brings_its_scale_with_it()
    {
        var camera = new FollowCamera();
        camera.ApplyView(new Vector3(-3f, 0f, 1.35f), new Vector3(1f, 0f, 1.3f), 1.5f);
        Assert.Equal(1.5f, camera.OffsetScale);
        var (eye, _) = PoseOf(camera, 0f);
        var head = Avatar + new Vector3(0, 0, 1);
        Assert.True((eye - (head + new Vector3(-3f, 0f, 1.35f) * 1.5f)).Length() < 0.005f, $"eye {eye}");
    }

    [Fact]
    public void The_two_offsets_of_one_value_are_placed_as_the_official_formulae_say()
    {
        // the camera offset (-3, 0, 1.35) and the focus offset (1, 0, 1.3), at heading 0
        var camera = new FollowCamera();
        camera.ApplyView(new Vector3(-3f, 0f, 1.35f), new Vector3(1f, 0f, 1.3f));
        var (eye, target) = PoseOf(camera, 0f);
        Assert.True((eye - (Avatar + new Vector3(-3f, 0f, 2.35f))).Length() < 0.005f, $"eye {eye}");
        Assert.True((target - (Avatar + new Vector3(1f, 0f, 1.3f))).Length() < 0.005f, $"target {target}");
    }
}
