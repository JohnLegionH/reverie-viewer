// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Shell;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// The follow camera has the official near clip plane, 0.1 m (llagentcamera.cpp, LLViewerCamera near plane; llcamera.h MIN_NEAR_PLANE 0.1).
/// The region overview keeps a 1 m plane, which is applied to the live camera on the first frame in a region; with that plane left in
/// place everything within 1 m of the camera is cut away, so the near side of a close avatar is not drawn. The engine host cannot run in
/// the unit tests, so the wiring is checked in the source: the follow step sets the live camera's near plane every frame it follows.
/// </summary>
public class CameraNearPlaneWiringTests
{
    private static string FollowBody()
    {
        string text = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.cs"));
        var m = Regex.Match(text, @"private void FollowOwnAvatar\(\)\s*\{(.*?)\r?\n    \}\r?\n", RegexOptions.Singleline);
        Assert.True(m.Success, "FollowOwnAvatar was not found");
        return m.Groups[1].Value;
    }

    [Fact]
    public void The_default_near_plane_is_the_official_one()
    {
        Assert.Equal(0.1f, CameraDefaults.NearMetres);
    }

    [Fact]
    public void The_follow_step_sets_the_live_camera_near_plane_to_the_default()
    {
        Assert.Matches(@"_camera\.Near\s*=\s*CameraDefaults\.NearMetres", FollowBody());
    }

    [Fact]
    public void The_near_plane_is_set_only_where_the_camera_is_following()
    {
        // the overview (no avatar placed yet) keeps its own plane: the assignment sits after the early return for "not following"
        string body = FollowBody();
        int notFollowing = body.IndexOf("_following = false;", StringComparison.Ordinal);
        int set = body.IndexOf("_camera.Near", StringComparison.Ordinal);
        Assert.True(notFollowing >= 0 && set > notFollowing, "the near plane must be set after the not-following return");
    }
}
