// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Actions;
using Viewer.Core.Building;
using Viewer.Core.Diagnostics;
using Viewer.Core.Interaction;
using Viewer.Core.Session;
using Viewer.Core.World;
using Viewer.Shell.Build;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>
/// Select Face by face number, the way the live driver does it for the Texture tab: the selection it leaves is the one a click leaves,
/// so an edit (glow, say) goes to the named faces only, and to every face when Select Face is off. No engine and no grid.
/// </summary>
public class FaceSelectByIndexTests
{
    private static readonly SimRef Sim = new(256000UL << 32 | 256000UL, "Here");
    private const uint Own = ObjectFlagBits.YouOwner | ObjectFlagBits.Modify | ObjectFlagBits.Move | ObjectFlagBits.Copy | ObjectFlagBits.Transfer;

    private static (EditController C, List<ActionIntent> Sent) Rig(bool withBox = true)
    {
        var world = new WorldState(new CoreLog(new ListSink(), "test"));
        world.BeginRegion(Sim, new RegionInfo("Here", 1000, 1000, 256, 256, false));
        if (withBox)
            world.ApplyObject(Sim, new PrimData(7, new Guid(7, 0, 0, new byte[8]), 0, 0, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(1, 1, 1),
                Interaction: new PrimInteraction(0, Own)));
        var sent = new List<ActionIntent>();
        var c = new EditController(world, i => { sent.Add(i); return new ActionResult(ActionStatus.Sent, sent.Count); }, () => EditLimits.Official);
        c.SelectTool(BuildTool.Edit);
        c.SelectMany([7u], shift: false);
        sent.Clear();
        return (c, sent);
    }

    [Fact]
    public void A_glow_edit_after_selecting_face_0_goes_to_face_0_only()
    {
        var (c, sent) = Rig();
        Assert.True(c.SelectFaceIndexes([0]));
        Assert.True(c.SelectFaces);
        Assert.Equal([(7u, 0)], c.SelectedFaces);
        Assert.True(c.EditFaces(new FaceChange(Glow: 0.5f)));
        var msg = Assert.Single(sent.OfType<SetObjectFacesIntent>());
        var face = Assert.Single(msg.Faces);
        Assert.Equal(0, face.Face);
        Assert.Equal(0.5f, face.Settings.Glow, 3);
    }

    [Fact]
    public void Without_Select_Face_the_same_edit_goes_to_every_face_of_the_box()
    {
        var (c, sent) = Rig();
        Assert.True(c.EditFaces(new FaceChange(Glow: 0.5f)));
        var msg = Assert.Single(sent.OfType<SetObjectFacesIntent>());
        Assert.Equal([0, 1, 2, 3, 4, 5], msg.Faces.Select(f => f.Face).OrderBy(f => f));
    }

    [Fact]
    public void Several_faces_repeats_and_faces_the_prim_lacks_are_handled()
    {
        var (c, _) = Rig();
        Assert.True(c.SelectFaceIndexes([2, 2, 4, 9, -1]));
        Assert.Equal([(7u, 2), (7u, 4)], c.SelectedFaces);
        Assert.False(c.SelectFaceIndexes([9, 12]));            // none of them exist: nothing changes
        Assert.Equal([(7u, 2), (7u, 4)], c.SelectedFaces);
    }

    [Fact]
    public void With_no_selected_prim_nothing_is_selected_and_Select_Face_stays_off()
    {
        var (c, _) = Rig(withBox: false);
        Assert.False(c.SelectFaceIndexes([0]));
        Assert.False(c.SelectFaces);
        Assert.Empty(c.SelectedFaces);
    }

    [Fact]
    public void Turning_Select_Face_off_clears_the_faces()
    {
        var (c, _) = Rig();
        c.SelectFaceIndexes([1]);
        c.SelectFaces = false;
        Assert.Empty(c.SelectedFaces);
    }
}
