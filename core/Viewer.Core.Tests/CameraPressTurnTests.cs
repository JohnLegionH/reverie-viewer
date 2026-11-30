// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Motion;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// A press on your own avatar turns it as the official viewer would from the same camera, at every tilt and zoom, and a view
/// saved after a tilt by dragging does not spin it. Also the two pitch limits that the camera as drawn decides: the lowering
/// side of a view that looks back at the avatar, and a camera held up by the ground. Each test builds its own camera.
/// </summary>
public sealed class CameraPressTurnTests
{
    private const double Frame = 1.0 / 60;
    private const float ViewWidth = 1152f, StartHeading = 0.7f;
    private static readonly Vector3 Centre = new(100, 100, 30);

    private static CameraPreset View(string name) => name switch { "front" => CameraPresets.Front, "side" => CameraPresets.Side, _ => CameraPresets.Rear };

    private sealed class Rig
    {
        public readonly AgentCamera Camera = new() { AvatarHeight = 1.9f };
        public float Heading = StartHeading;
        public Vector3 Eye, Target;
        public CameraPreset Preset;

        public Rig(CameraPreset preset)
        {
            Preset = preset;
            Camera.FaceHeading += h => Heading = h;
            Camera.ApplyView(preset.Offset, preset.Focus);
            Settle();
        }

        public void Settle()
        {
            for (int i = 0; i < 120; i++) (Eye, Target) = Camera.Pose(Centre, Heading, Frame);
        }

        public void Drag(float pixelsDownPerFrame)
        {
            var tool = new CameraControls(Camera);
            tool.MouseDown(CameraMask.None, validPoint: true, mouseSteering: true);
            for (int i = 0; i < 200; i++)
            {
                tool.MouseMoveScreen(0, pixelsDownPerFrame, CameraMask.None, ViewWidth);
                (Eye, Target) = Camera.Pose(Centre, Heading, Frame);
            }
            tool.MouseUp();
            Settle();
        }

        /// <summary>The official heading after a press, from the camera as last drawn: the camera's frame turned about its own up
        /// axis by 180 degrees less the picked view's offset angle, its at axis then flattened (llagentcamera.cpp
        /// setFocusOnAvatar, lines 2719-2730; llcoordframe.cpp yaw, lines 352-355).</summary>
        public float OfficialHeading()
        {
            var at = Vector3.Normalize(Target - Eye);
            var left = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, at));
            float angle = MathF.PI - MathF.Atan2(Preset.Offset.Y, Preset.Offset.X);
            var turned = MathF.Cos(angle) * at + MathF.Sin(angle) * left;
            return MathF.Atan2(turned.Y, turned.X);
        }

        /// <summary>Presses once; returns the turn made and how far it is from the official one, both in degrees.</summary>
        public (float Turn, float Off) Press()
        {
            float before = Heading, official = OfficialHeading();
            Camera.LockOnAvatarForSteering();
            return (Degrees(Heading - before), Degrees(Heading - official));
        }
    }

    private static float Degrees(float radians) => MathF.IEEERemainder(radians, 2 * MathF.PI) * 180f / MathF.PI;

    public static TheoryData<string, int, float> PressCases()
    {
        var cases = new TheoryData<string, int, float>();
        foreach (var view in new[] { "front", "side", "rear" })
            foreach (int clicks in new[] { 0, 8 })
                foreach (float drag in new[] { 0f, 8f, -8f })
                    cases.Add(view, clicks, drag);
        return cases;
    }

    [Theory]
    [MemberData(nameof(PressCases))]
    public void Every_press_turns_the_avatar_as_the_official_viewer_would_from_the_same_camera(string view, int zoomClicks, float drag)
    {
        var rig = new Rig(View(view));
        for (int i = 0; i < zoomClicks; i++) rig.Camera.ScrollWheel(-1);
        rig.Settle();
        for (int press = 1; press <= 5; press++)
        {
            var (turn, off) = rig.Press();
            Assert.True(MathF.Abs(off) < 0.1f, $"press {press}: turned {turn:F1} degrees, {off:F1} from the official turn");
            if (drag != 0f) rig.Drag(drag);
            else rig.Settle();
        }
    }

    [Theory]
    [InlineData(40f)]
    [InlineData(70f)]
    [InlineData(81f)]
    [InlineData(89f)]
    public void A_view_saved_after_a_tilt_by_dragging_does_not_spin_the_avatar(float tiltDegrees)
    {
        var rig = new Rig(CameraPresets.Rear);
        rig.Press();
        rig.Camera.OrbitOver(tiltDegrees * MathF.PI / 180f);
        rig.Settle();
        Assert.True(rig.Camera.AvatarPitch > (tiltDegrees - 1f) * MathF.PI / 180f, "the tilt did not happen");
        var list = new CameraPresets();
        var (offset, focus) = rig.Camera.CurrentView();
        Assert.True(list.Save("steep", offset, focus));
        var saved = CameraPresets.FromText(list.ToText()).Find("steep")!;
        // saved as the official viewer saves it: the picked view's offset times the zoom, without the drag's tilt
        // (llfloatersavecamerapreset.cpp, lines 118-122)
        Assert.True((saved.Offset - CameraPresets.Rear.Offset).Length() < 0.001f && (saved.Focus - CameraPresets.Rear.Focus).Length() < 0.001f, $"saved {saved.Offset} {saved.Focus}");
        rig.Camera.ApplyView(CameraPresets.Rear.Offset, CameraPresets.Rear.Focus);
        rig.Settle();
        rig.Preset = saved;
        rig.Camera.ApplyView(saved.Offset, saved.Focus);
        rig.Settle();
        for (int press = 1; press <= 3; press++)
        {
            var (turn, off) = rig.Press();
            Assert.True(MathF.Abs(turn) < 0.5f && MathF.Abs(off) < 0.1f, $"press {press}: turned {turn:F1} degrees, {off:F1} from the official turn");
            rig.Settle();
        }
    }

    [Theory]
    [InlineData(40f)]
    [InlineData(81f)]
    [InlineData(89f)]
    public void A_view_saved_with_the_focus_off_the_avatar_after_a_tilt_does_not_spin_it_either(float tiltDegrees)
    {
        var rig = new Rig(CameraPresets.Rear);
        rig.Press();
        rig.Camera.OrbitOver(tiltDegrees * MathF.PI / 180f);
        rig.Settle();
        rig.Camera.UnlockView();   // an Alt-click or a camera key: the focus leaves the avatar and the tilt stays on the agent
        rig.Settle();
        var (offset, focus) = rig.Camera.CurrentView();
        // taken back through the agent's whole rotation, its pitch included, as the official viewer does (llagentcamera.cpp
        // getCurrentCameraOffset and getCurrentAvatarRotation), so the tilt cancels out of the saved offset
        Assert.True((offset - CameraPresets.Rear.Offset).Length() < 0.01f, $"saved offset {offset}");
        rig.Preset = new CameraPreset("unlocked", offset, focus);
        rig.Camera.ApplyView(offset, focus);
        rig.Settle();
        for (int press = 1; press <= 3; press++)
        {
            var (turn, off) = rig.Press();
            Assert.True(MathF.Abs(turn) < 0.5f && MathF.Abs(off) < 0.1f, $"press {press}: turned {turn:F1} degrees, {off:F1} from the official turn");
            rig.Settle();
        }
    }

    [Fact]
    public void In_a_view_looking_back_the_lowering_drag_goes_on_to_the_official_pitch_stop()
    {
        var rig = new Rig(CameraPresets.Front);
        rig.Press();
        rig.Drag(-8f);
        var down = new Rig(CameraPresets.Front);
        down.Press();
        down.Drag(8f);
        // one of the two directions lowers the camera: the positive pitch, which the official viewer stops at 89 degrees of the
        // agent's pitch and nowhere sooner (llagent.cpp pitch, lines 1442-1450)
        float lowered = MathF.Max(rig.Camera.AvatarPitch, down.Camera.AvatarPitch) * 180f / MathF.PI;
        Assert.Equal(89f, lowered, 1);
        foreach (var r in new[] { rig, down })
            Assert.True(Vector3.Transform(r.Target - r.Eye, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -r.Heading)).X < 0f, "the picture turned over");
    }

    [Fact]
    public void With_the_ground_holding_the_camera_up_the_upward_stop_is_still_five_degrees_of_the_drawn_sight()
    {
        var rig = new Rig(CameraPresets.Rear);
        rig.Camera.LandHeight = (_, _) => Centre.Z - 0.95f;
        rig.Settle();
        rig.Press();
        float least = 180f, pitch = 0f;
        foreach (float way in new[] { 8f, -8f })
        {
            var r = new Rig(CameraPresets.Rear);
            r.Camera.LandHeight = rig.Camera.LandHeight;
            r.Settle();
            r.Press();
            r.Drag(way);
            float fromUp = MathF.Acos(Math.Clamp(Vector3.Normalize(r.Target - r.Eye).Z, -1f, 1f)) * 180f / MathF.PI;
            if (fromUp < least) (least, pitch) = (fromUp, r.Camera.AvatarPitch);
            Assert.True(Vector3.Transform(r.Target - r.Eye, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -r.Heading)).X > 0f, "the picture turned over");
        }
        // the official limit is measured on the camera as it stands, ground included (llagent.cpp pitch, lines 1451-1462); where
        // the ground keeps the sight from ever reaching it, the pitch stops at 89 degrees so the frame cannot turn over
        float agent = MathF.Abs(pitch) * 180f / MathF.PI;
        Assert.True(MathF.Abs(least - 5f) < 0.6f || MathF.Abs(agent - 89f) < 0.6f, $"stopped {least:F1} degrees from straight up at a pitch of {agent:F1}");
    }
}
