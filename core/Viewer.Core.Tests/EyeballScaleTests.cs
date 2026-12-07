// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using System.Text;
using Viewer.Core.Avatars;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The system eyeball is drawn without its eye joint's own scale; a rigged mesh on the same joint still gets it. The official viewer
/// composes a joint's world matrix from its own scale (xform.cpp:69-93) and draws the system eyeball as a joint mesh whose own scale is 1
/// (llviewerjointmesh.cpp:300), while a rigged mesh's palette is the joint's world matrix times its inverse bind (llskinningutil.cpp:152).
/// A large Head Size gives the eye joints a scale above one (1.0358 here).
/// </summary>
[Collection(nameof(AvatarTests))]
public class EyeballScaleTests
{
    private const string SkeletonXml = """
        <linden_skeleton num_bones="3" num_collision_volumes="0" version="2.0">
          <bone name="mPelvis" pos="0 0 1" rot="0 0 0" scale="1 1 1" support="base">
            <bone name="mHead" pos="0 0 0.6" rot="0 0 0" scale="1 1 1" support="base">
              <bone name="mEyeLeft" pos="0.098 0.036 0.079" rot="0 0 0" scale="1 1 1" support="base"/>
            </bone>
          </bone>
        </linden_skeleton>
        """;

    private const string DefinitionXml = """
        <linden_avatar version="2.0">
          <skeleton file_name="avatar_skeleton.xml"/>
        </linden_avatar>
        """;

    private const float EyeScale = 1.0358f;
    private const float Front = 0.02f;   // the eyeball's front, 20 mm ahead of the joint, in the joint's own frame

    private static CharacterSkeleton Skeleton() => CharacterSkeleton.Parse(Encoding.UTF8.GetBytes(SkeletonXml), Encoding.UTF8.GetBytes(DefinitionXml));

    /// <summary>An eyeball (unweighted, in the eye joint's frame) and a rigged eye (weighted to the same joint, in the default pose's frame),
    /// each one vertex at the front of the eye.</summary>
    private static (AvatarBody Body, int Eyeball, int Rigged) Body()
    {
        var s = Skeleton();
        var eye = s.IndexOf("mEyeLeft");
        var eyeball = LlmMesh.Parse(AvatarTests.Llm([new Vector3(Front, 0, 0)], [0, 0, 0], null, [], detail: false));
        var atEye = Vector3.Transform(new Vector3(Front, 0, 0), s.DefaultWorld[eye]);
        var rigged = LlmMesh.Parse(AvatarTests.Llm([atEye], [0, 0, 0], [1f], ["mEyeLeft"], detail: false));
        var body = AvatarBody.Build(s, [("eyeBallLeftMesh", "eyes", "mEyeLeft", eyeball), ("upperBodyMesh", "upper", null, rigged)]);
        return (body, 0, 1);
    }

    private static Vector3 Drawn(AvatarBody body, int part, Matrix4x4[] skin)
    {
        var p = body.Parts[part];
        return Vector3.Lerp(Vector3.Transform(p.Positions[0], skin[p.BoneA[0]]), Vector3.Transform(p.Positions[0], skin[p.BoneB[0]]), p.WeightB[0]);
    }

    private static Matrix4x4[] Pose(AvatarBody body, float eyeScale)
    {
        var rig = new AvatarRig(body.Skeleton);
        var shape = AvatarShape.Neutral(rig);
        shape.Scale[body.Skeleton.IndexOf("mEyeLeft")] = new Vector3(eyeScale);
        var skin = new Matrix4x4[body.Palette.Length];
        new AvatarPose(body, null).Evaluate(0, skin, shape, null);
        return skin;
    }

    [Fact]
    public void The_system_eyeball_is_drawn_at_the_same_place_whatever_its_eye_joints_scale()
    {
        var (body, eyeball, _) = Body();
        var plain = Drawn(body, eyeball, Pose(body, 1f));
        var scaled = Drawn(body, eyeball, Pose(body, EyeScale));
        Assert.True(Vector3.Distance(plain, scaled) < 1e-6f, $"the eyeball moved {Vector3.Distance(plain, scaled) * 1000f} mm with the eye joint's scale ({plain} -> {scaled})");
    }

    [Fact]
    public void A_rigged_mesh_on_the_eye_joint_still_gets_the_joints_scale()
    {
        var (body, _, rigged) = Body();
        var plain = Drawn(body, rigged, Pose(body, 1f));
        var scaled = Drawn(body, rigged, Pose(body, EyeScale));
        Assert.Equal(Front * (EyeScale - 1f), Vector3.Distance(plain, scaled), 1e-6f);
    }

    [Fact]
    public void The_eye_joint_serves_the_eyeball_and_a_rigged_mesh_with_one_entry_each()
    {
        var (body, eyeball, rigged) = Body();
        int eye = body.Skeleton.IndexOf("mEyeLeft");
        Assert.Equal(2, body.Palette.Count(j => j == eye));
        Assert.True(body.PaletteUnscaled[body.Parts[eyeball].BoneA[0]]);
        Assert.False(body.PaletteUnscaled[body.Parts[rigged].BoneA[0]]);
        Assert.NotEqual(body.Parts[eyeball].BoneA[0], body.Parts[rigged].BoneA[0]);
    }

    [Fact]
    public void Without_a_shape_the_eyeball_and_the_rigged_mesh_sit_together()
    {
        var (body, eyeball, rigged) = Body();
        var skin = new Matrix4x4[body.Palette.Length];
        new AvatarPose(body, null).Evaluate(0, skin);
        Assert.True(Vector3.Distance(Drawn(body, eyeball, skin), Drawn(body, rigged, skin)) < 1e-5f);
    }
}
