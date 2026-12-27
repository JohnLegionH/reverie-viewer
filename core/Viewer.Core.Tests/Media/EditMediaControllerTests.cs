// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Numerics;
using Viewer.Core.Actions;
using Viewer.Core.Building;
using Viewer.Core.Diagnostics;
using Viewer.Core.Interaction;
using Viewer.Core.Media;
using Viewer.Core.Session;
using Viewer.Core.World;
using Viewer.Shell.Build;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The Build window's media controls on the selected faces: what the row shows, when Add, Edit and Remove are enabled, and what
/// is sent. No engine and no grid.</summary>
public sealed class EditMediaControllerTests
{
    private static readonly SimRef Sim = new(256000UL << 32 | 256000UL, "Here");
    private const uint Own = ObjectFlagBits.YouOwner | ObjectFlagBits.Modify | ObjectFlagBits.Move | ObjectFlagBits.Copy | ObjectFlagBits.Transfer;
    private const uint NotMine = ObjectFlagBits.Copy;
    private static readonly Guid BoxId = new(7, 0, 0, new byte[8]);

    private sealed class Rig
    {
        public required EditController C;
        public List<ActionIntent> Sent = [];
        public List<FaceMediaEntry> Media = [];
        public bool Service = true;
    }

    private static Rig Make(uint flags = Own, bool service = true, int visits = 1)
    {
        var world = new WorldState(new CoreLog(new ListSink(), "test"));
        for (int i = 1; i < visits; i++)
            world.BeginRegion(new SimRef(257000UL << 32 | 256000UL, "There"), new RegionInfo("There", 1001, 1000, 256, 256, false));
        world.BeginRegion(Sim, new RegionInfo("Here", 1000, 1000, 256, 256, false));
        world.ApplyObject(Sim, new PrimData(7, BoxId, 0, 0, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(1, 1, 1), Interaction: new PrimInteraction(0, flags)));
        var rig = new Rig { C = null!, Service = service };
        rig.C = new EditController(world, i => { rig.Sent.Add(i); return new ActionResult(ActionStatus.Sent, rig.Sent.Count); }, () => EditLimits.Official)
        {
            MediaOf = id => id == BoxId ? rig.Media : [],
            MediaServiceAvailable = () => rig.Service,
        };
        rig.C.SelectTool(BuildTool.Edit);
        rig.C.SelectMany([7u], shift: false);
        rig.Sent.Clear();
        return rig;
    }

    [Fact]
    public void The_same_local_number_in_another_region_is_not_the_selection_a_question_was_about()
    {
        var here = Make();
        var there = Make(visits: 2);   // the next region: the same local number, another object
        here.C.SelectFaceIndexes([1]);
        there.C.SelectFaceIndexes([1]);
        Assert.NotEqual("", here.C.MediaSelectionKey());
        Assert.NotEqual(here.C.MediaSelectionKey(), there.C.MediaSelectionKey());
    }

    [Fact]
    public void A_box_you_own_in_a_region_with_media_has_the_controls_enabled_and_no_media()
    {
        var r = Make();
        r.C.SelectFaceIndexes([1]);
        var v = r.C.MediaState();
        Assert.True(v.Editable);
        Assert.Equal(MediaRowKind.None, v.Row.Kind);
        Assert.False(PrimMediaEdit.CanRemove(v.Editable, v.Row));
    }

    [Fact]
    public void An_object_you_may_not_modify_has_the_controls_disabled_and_nothing_is_sent()
    {
        var r = Make(NotMine);
        r.C.SelectFaceIndexes([1]);
        Assert.False(r.C.MediaState().Editable);
        Assert.False(r.C.SetMedia(new MediaPatch(HomeUrl: "http://media.example.org/a")));
        Assert.Empty(r.Sent);
        Assert.Equal("edit.media.cannot", r.C.MediaRefusal);
    }

    [Fact]
    public void A_region_without_the_media_capability_disables_the_controls_and_sends_nothing()
    {
        var r = Make(service: false);
        r.C.SelectFaceIndexes([1]);
        Assert.False(r.C.MediaState().Editable);
        Assert.False(r.C.SetMedia(new MediaPatch(HomeUrl: "http://media.example.org/a")));
        Assert.Empty(r.Sent);
    }

    [Fact]
    public void Adding_media_to_one_face_sends_that_face_only_with_the_address_and_options()
    {
        var r = Make();
        r.C.SelectFaceIndexes([1]);
        Assert.True(r.C.SetMedia(new MediaPatch(HomeUrl: "http://media.example.org/a", AutoPlay: true)));
        var m = Assert.Single(r.Sent.OfType<SetObjectMediaIntent>());
        Assert.Equal(7u, m.LocalId);
        Assert.Equal(BoxId, m.ObjectId);
        Assert.Equal([1], m.ChangedFaces);
        Assert.Equal(6, m.Faces.Count);
        Assert.Equal("http://media.example.org/a", m.Faces[1]!.HomeUrl);
        Assert.True(m.Faces[1]!.AutoPlay);
        Assert.All(m.Faces.Where((_, i) => i != 1), f => Assert.Null(f));
    }

    [Fact]
    public void Editing_keeps_the_media_of_the_other_faces_in_what_is_sent()
    {
        var r = Make();
        r.Media = [PrimMediaEdit.Default(0) with { HomeUrl = "http://other.example.org/" }, PrimMediaEdit.Default(2) with { HomeUrl = "http://old.example.org/" }];
        r.C.SelectFaceIndexes([2]);
        Assert.True(r.C.SetMedia(new MediaPatch(HomeUrl: "http://new.example.org/")));
        var m = Assert.Single(r.Sent.OfType<SetObjectMediaIntent>());
        Assert.Equal([2], m.ChangedFaces);
        Assert.Equal("http://other.example.org/", m.Faces[0]!.HomeUrl);
        Assert.Equal("http://new.example.org/", m.Faces[2]!.HomeUrl);
    }

    [Fact]
    public void Remove_takes_the_selected_face_off_and_keeps_the_rest()
    {
        var r = Make();
        r.Media = [PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" }, PrimMediaEdit.Default(3) with { HomeUrl = "http://b.example.org/" }];
        r.C.SelectFaceIndexes([3]);
        Assert.True(r.C.RemoveMedia());
        var m = Assert.Single(r.Sent.OfType<SetObjectMediaIntent>());
        Assert.Equal([3], m.ChangedFaces);
        Assert.Null(m.Faces[3]);
        Assert.NotNull(m.Faces[0]);
    }

    [Fact]
    public void Several_faces_with_different_media_show_multiple_and_a_change_leaves_what_differs_alone()
    {
        var r = Make();
        r.Media = [PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" }, PrimMediaEdit.Default(1) with { HomeUrl = "http://b.example.org/" }];
        r.C.SelectFaceIndexes([0, 1]);
        Assert.Equal(MediaRowKind.Mixed, r.C.MediaState().Row.Kind);
        Assert.True(r.C.MultipleFacesSelected);
        Assert.True(r.C.SetMedia(new MediaPatch(AutoLoop: true)));   // no address named: each face keeps its own
        var m = Assert.Single(r.Sent.OfType<SetObjectMediaIntent>());
        Assert.Equal("http://a.example.org/", m.Faces[0]!.HomeUrl);
        Assert.Equal("http://b.example.org/", m.Faces[1]!.HomeUrl);
        Assert.True(m.Faces[0]!.AutoLoop && m.Faces[1]!.AutoLoop);
    }

    [Fact]
    public void The_row_follows_the_regions_list_when_another_person_changes_the_face()
    {
        var r = Make();
        r.C.SelectFaceIndexes([1]);
        Assert.Equal(MediaRowKind.None, r.C.MediaState().Row.Kind);
        r.Media = [PrimMediaEdit.Default(1) with { HomeUrl = "http://theirs.example.org/" }];
        var v = r.C.MediaState();
        Assert.Equal(MediaRowKind.One, v.Row.Kind);
        Assert.Equal("http://theirs.example.org/", v.Row.Entry!.HomeUrl);
        Assert.True(PrimMediaEdit.CanRemove(v.Editable, v.Row));
    }

    [Fact]
    public void A_patch_without_an_address_puts_no_media_on_a_face_that_has_none()
    {
        var r = Make();
        r.C.SelectFaceIndexes([1]);
        Assert.False(r.C.SetMedia(new MediaPatch(AutoPlay: true)));
        Assert.Empty(r.Sent);
    }

    [Fact]
    public void Remove_waits_for_the_region_and_the_media_stays_shown_until_it_says_it_is_gone()
    {
        var r = Make();
        long now = 1000;
        r.C.NowMs = () => now;
        r.Media = [PrimMediaEdit.Default(3) with { HomeUrl = "http://b.example.org/" }];
        r.C.SelectFaceIndexes([3]);
        Assert.True(r.C.RemoveMedia());
        Assert.Equal(EditController.MediaRemoveOutcome.Waiting, r.C.RemoveOutcome());
        Assert.Equal(MediaRowKind.One, r.C.MediaState().Row.Kind);   // still shown: the region has not answered
        r.Media = [];                                                  // the region's update arrives
        Assert.Equal(EditController.MediaRemoveOutcome.Done, r.C.RemoveOutcome());
        Assert.Equal(EditController.MediaRemoveOutcome.None, r.C.RemoveOutcome());
    }

    [Fact]
    public void Remove_that_the_region_never_answers_says_so_and_the_media_stays_shown()
    {
        var r = Make();
        long now = 1000;
        r.C.NowMs = () => now;
        r.Media = [PrimMediaEdit.Default(3) with { HomeUrl = "http://b.example.org/" }];
        r.C.SelectFaceIndexes([3]);
        Assert.True(r.C.RemoveMedia());
        now += r.C.RemoveWaitMs - 1;
        Assert.Equal(EditController.MediaRemoveOutcome.Waiting, r.C.RemoveOutcome());
        now += 1;
        Assert.Equal(EditController.MediaRemoveOutcome.Failed, r.C.RemoveOutcome());
        Assert.Equal("edit.media.remove_failed", r.C.MediaRefusal);
        Assert.Equal(MediaRowKind.One, r.C.MediaState().Row.Kind);
    }

    [Fact]
    public void Remove_that_could_not_be_sent_is_not_pending_and_says_why()
    {
        var r = Make(service: false);
        r.Media = [PrimMediaEdit.Default(3) with { HomeUrl = "http://b.example.org/" }];
        r.C.SelectFaceIndexes([3]);
        Assert.False(r.C.RemoveMedia());
        Assert.Equal(EditController.MediaRemoveOutcome.None, r.C.RemoveOutcome());
        Assert.NotNull(r.C.MediaRefusal);
    }

    [Fact]
    public void A_pending_Remove_is_dropped_when_the_selection_moves_to_other_faces()
    {
        var r = Make();
        r.Media = [PrimMediaEdit.Default(3) with { HomeUrl = "http://b.example.org/" }];
        r.C.SelectFaceIndexes([3]);
        Assert.True(r.C.RemoveMedia());
        r.C.SelectFaceIndexes([1]);
        r.Media = [];
        Assert.Equal(EditController.MediaRemoveOutcome.None, r.C.RemoveOutcome());
    }

    [Fact]
    public void Adding_media_back_while_a_Remove_waits_does_not_end_in_a_false_failure()
    {
        var r = Make();
        long now = 1000;
        r.C.NowMs = () => now;
        r.Media = [PrimMediaEdit.Default(3) with { HomeUrl = "http://b.example.org/" }];
        r.C.SelectFaceIndexes([3]);
        Assert.True(r.C.RemoveMedia());
        Assert.True(r.C.SetMedia(new MediaPatch(HomeUrl: "http://c.example.org/")));
        now += r.C.RemoveWaitMs + 1;
        Assert.Equal(EditController.MediaRemoveOutcome.None, r.C.RemoveOutcome());
    }

    [Fact]
    public void An_empty_address_does_not_put_media_on_a_face_without_it()
    {
        var r = Make();
        r.C.SelectFaceIndexes([2]);
        Assert.False(r.C.SetMedia(new MediaPatch(HomeUrl: "")));
        Assert.False(r.C.SetMedia(new MediaPatch(HomeUrl: "   ")));
        Assert.Empty(r.Sent);
    }
}
