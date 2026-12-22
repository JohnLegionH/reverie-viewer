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
/// Ctrl+Z after a change made in the Build window puts that change back, one step per action: place, turn, size and every
/// other change by sending the old value again (stock OpenSim's own undo skips a repeated size or turn). Also shininess and bumpiness, and a texture or material
/// dropped on a face. In-memory world and a test clock; each test builds its own.
/// </summary>
public class BuildUndoJournalTests
{
    private static readonly SimRef Sim = new(256000UL << 32 | 256000UL, "Here");
    private static readonly Guid Me = Guid.Parse("2a4c6e80-1b3d-4f5a-8c7e-9d0f1a2b3c01");
    private static readonly Guid Wood = Guid.Parse("8955f4e3-71f0-4b39-9c1e-3f2a6b1d0c11");
    private static Guid G(uint n) => new((int)n, 0, 0, new byte[8]);
    private const uint Own = ObjectFlagBits.YouOwner | ObjectFlagBits.Modify | ObjectFlagBits.Move | ObjectFlagBits.Copy | ObjectFlagBits.Transfer;

    private sealed class Rig
    {
        public WorldState World = new(new CoreLog(new ListSink(), "test"));
        public List<ActionIntent> Sent = new();
        public EditController C;
        public long Now = 1000;
        public long Press;   // the press being held, 0 none

        public Rig()
        {
            World.BeginRegion(Sim, new RegionInfo("Here", 1000, 1000, 256, 256, false));
            World.ApplyAvatar(Sim, new AvatarData(500, Me, "Me", new Vector3(100, 100, 21), Quaternion.Identity, new Vector3(0.45f, 0.6f, 1.9f)));
            C = new EditController(World, i => { Sent.Add(i); return new ActionResult(ActionStatus.Sent, Sent.Count); }, () => EditLimits.Official,
                regions: () => [new RegionArea(0, 0, 256, 256)], clock: () => Now);
            C.HeldPress = () => Press;
        }

        public void Prim(uint local, Vector3 pos, uint flags = Own) =>
            World.ApplyObject(Sim, new PrimData(local, G(local), 0, 0, pos, Quaternion.Identity, new Vector3(2, 2, 2), Interaction: new PrimInteraction(0, flags)));

        public void Select(params uint[] locals)
        {
            C.ToggleBuild();
            C.SelectTool(BuildTool.Edit);
            C.SelectMany(locals, shift: false);
        }

        /// <summary>Later than the time within which changes belong to one action.</summary>
        public void Later() => Now += 1000;

        public PickResult At(float x, float y) => ObjectPicker.Pick(World, new PickRay(new Vector3(x, y, 60), new Vector3(0, 0, -1)), (_, _) => 20f, ignoreAgent: Me);
    }

    private static Rig One()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30));
        r.Select(1);
        r.Later();
        return r;
    }

    // what the region's answer to a change leaves in the world
    private static void Answer(Rig r, Vector3 pos, Quaternion turn, Vector3 size) =>
        r.World.ApplyObject(Sim, new PrimData(1, G(1), 0, 0, pos, turn, size, Interaction: new PrimInteraction(0, Own)));

    [Fact]
    public void A_size_change_is_undone_by_sending_the_old_size_and_redone()
    {
        var r = One();
        Assert.True(r.C.SetSize(new Vector3(3, 3, 3)));
        var sent = r.Sent[^1];
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(3, 3, 3));
        r.Later();
        Assert.True(r.C.Undo());
        var back = Assert.IsType<UpdateObjectIntent>(r.Sent[^1]);
        Assert.Equal((new Vector3(10, 10, 30), (Quaternion?)null, new Vector3(2, 2, 2)), (back.Position, back.Rotation, back.Scale));
        Assert.True(r.C.Redo());
        Assert.Equal(sent, r.Sent[^1]);
    }

    // stock OpenSim keeps no state for a second change of size or turn at one place, so each step's old value is the window's to keep
    [Fact]
    public void Each_of_two_size_changes_is_one_undo()
    {
        var r = One();
        Assert.True(r.C.SetSize(new Vector3(3, 2, 2)));
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(3, 2, 2));
        r.Later();
        Assert.True(r.C.SetSize(new Vector3(4, 2, 2)));
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(4, 2, 2));
        r.Later();
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(3, 2, 2), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Scale);
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(2, 2, 2), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Scale);
    }

    [Fact]
    public void A_place_and_a_turn_are_each_one_undo()
    {
        var r = One();
        Assert.True(r.C.SetPosition(new Vector3(12, 10, 30)));
        Answer(r, new Vector3(12, 10, 30), Quaternion.Identity, new Vector3(2, 2, 2));
        r.Later();
        Assert.True(r.C.SetRotation(new Vector3(0, 0, 90)));
        r.Later();
        Assert.True(r.C.Undo());
        var turn = Assert.IsType<UpdateObjectIntent>(r.Sent[^1]);
        Assert.Equal((Quaternion.Identity, (Vector3?)null), (turn.Rotation, turn.Scale));
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(10, 10, 30), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Position);
    }

    [Fact]
    public void A_handle_drag_with_a_pause_in_it_is_one_undo()
    {
        var r = One();
        r.C.SnapEnabled = false;
        Assert.True(r.C.BeginManip());
        Assert.True(r.C.ManipMove(new Vector3(1, 0, 0), letGo: false));
        r.Later();
        Assert.True(r.C.ManipMove(new Vector3(2, 0, 0), letGo: true));
        r.C.EndManip();
        r.Later();
        int before = r.Sent.Count;
        Assert.True(r.C.Undo());
        Assert.Equal(1, r.Sent.Count - before);
        Assert.Equal(new Vector3(10, 10, 30), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Position);
    }

    [Fact]
    public void A_flag_change_is_undone_by_sending_the_old_flags_and_redone()
    {
        var r = One();
        Assert.True(r.C.SetFlags(physical: false, temporary: false, phantom: true));
        r.Later();
        Assert.True(r.C.Undo());
        Assert.Equal(new SetObjectFlagsIntent(1, false, false, false), r.Sent[^1]);
        Assert.True(r.C.Redo());
        Assert.Equal(new SetObjectFlagsIntent(1, false, false, true), r.Sent[^1]);
    }

    [Fact]
    public void A_texture_change_is_undone_face_by_face()
    {
        var r = One();
        Assert.True(r.C.EditFaces(new FaceChange(TextureId: Wood)));
        r.Later();
        Assert.True(r.C.Undo());
        var back = Assert.IsType<SetObjectFacesIntent>(r.Sent[^1]);
        Assert.Equal(6, back.Faces.Count);
        Assert.All(back.Faces, f => Assert.Equal(FaceRules.DefaultTexture, f.Settings.TextureId));
    }

    [Fact]
    public void Each_action_is_one_step_newest_first()
    {
        var r = One();
        Assert.True(r.C.SetFlags(false, false, true));
        r.Later();
        Assert.True(r.C.SetSize(new Vector3(3, 3, 3)));
        r.Later();
        Assert.True(r.C.Undo());
        Assert.IsType<UpdateObjectIntent>(r.Sent[^1]);
        Assert.True(r.C.Undo());
        Assert.IsType<SetObjectFlagsIntent>(r.Sent[^1]);
    }

    [Fact]
    public void Changes_made_together_are_one_step()
    {
        var r = One();
        using (r.C.OneAction())
        {
            Assert.True(r.C.SetMaterial(4));
            Assert.True(r.C.EditFaces(new FaceChange(Fullbright: true)));
        }
        r.Later();
        int before = r.Sent.Count;
        Assert.True(r.C.Undo());
        Assert.Equal(2, r.Sent.Count - before);
        Assert.IsType<SetObjectFacesIntent>(r.Sent[before]);
        Assert.IsType<SetObjectMaterialIntent>(r.Sent[before + 1]);
    }

    // no time passes between the two edits in these tests: each is finished, so each is its own step however fast they come
    [Fact]
    public void Two_finished_edits_with_no_time_between_them_are_two_steps()
    {
        var r = One();
        Assert.True(r.C.SetSize(new Vector3(3, 2, 2)));
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(3, 2, 2));
        Assert.True(r.C.SetSize(new Vector3(4, 2, 2)));
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(4, 2, 2));
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(3, 2, 2), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Scale);
    }

    [Fact]
    public void Two_drags_with_no_time_between_them_are_two_steps()
    {
        var r = One();
        r.C.SnapEnabled = false;
        foreach (float x in new[] { 1f, 2f })
        {
            Assert.True(r.C.BeginManip());
            Assert.True(r.C.ManipMove(new Vector3(x, 0, 0), letGo: true));
            r.C.EndManip();
            Answer(r, new Vector3(10 + (x == 1f ? 1 : 3), 10, 30), Quaternion.Identity, new Vector3(2, 2, 2));
        }
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(11, 10, 30), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Position);
    }

    [Fact]
    public void A_drag_right_after_a_typed_change_is_its_own_step()
    {
        var r = One();
        r.C.SnapEnabled = false;
        Assert.True(r.C.SetFlags(false, false, true));
        Assert.True(r.C.BeginManip());
        Assert.True(r.C.ManipMove(new Vector3(1, 0, 0), letGo: true));
        r.C.EndManip();
        int before = r.Sent.Count;
        Assert.True(r.C.Undo());
        Assert.IsType<UpdateObjectIntent>(Assert.Single(r.Sent.Skip(before)));
    }

    // a held spinner or a color drag: one press, many changes
    [Fact]
    public void Changes_during_one_held_press_are_one_step_and_the_next_press_starts_another()
    {
        var r = One();
        r.Press = 1;
        Assert.True(r.C.SetSize(new Vector3(3, 2, 2)));
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(3, 2, 2));
        r.Later();
        Assert.True(r.C.SetSize(new Vector3(4, 2, 2)));
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(4, 2, 2));
        r.Press = 2;
        Assert.True(r.C.SetSize(new Vector3(5, 2, 2)));
        Answer(r, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(5, 2, 2));
        r.Press = 0;
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(4, 2, 2), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Scale);
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(2, 2, 2), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Scale);
    }

    [Fact]
    public void One_call_that_sends_a_message_for_each_object_is_one_step()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30));
        r.Prim(3, new Vector3(20, 10, 30));
        r.Select(1, 3);
        Assert.True(r.C.SetMaterial(4));
        int before = r.Sent.Count;
        Assert.True(r.C.Undo());
        Assert.Equal(2, r.Sent.Count - before);
    }

    [Theory]
    [InlineData("position")]
    [InlineData("rotation")]
    [InlineData("size")]
    public void Past_the_last_kept_step_Undo_and_Redo_send_nothing(string field)
    {
        var r = One();
        Vector3 pos = new(10, 10, 30), size = new(2, 2, 2);
        Assert.True(field switch
        {
            "position" => r.C.SetPosition(new Vector3(12, 10, 30)),
            "rotation" => r.C.SetRotation(new Vector3(0, 0, 90)),
            _ => r.C.SetSize(new Vector3(3, 3, 3)),
        });
        var sent = Assert.IsType<UpdateObjectIntent>(r.Sent[^1]);
        Answer(r, sent.Position ?? pos, sent.Rotation ?? Quaternion.Identity, sent.Scale ?? size);
        r.Later();
        int before = r.Sent.Count;
        Assert.False(r.C.Redo());   // nothing was undone yet
        Assert.Equal(before, r.Sent.Count);
        Assert.True(r.C.Undo());
        Answer(r, pos, Quaternion.Identity, size);
        r.Later();
        before = r.Sent.Count;
        Assert.False(r.C.Undo());
        Assert.False(r.C.Undo());
        Assert.Equal(before, r.Sent.Count);
        Assert.True(r.C.Redo());
        Answer(r, sent.Position ?? pos, sent.Rotation ?? Quaternion.Identity, sent.Scale ?? size);
        r.Later();
        before = r.Sent.Count;
        Assert.False(r.C.Redo());
        Assert.Equal(before, r.Sent.Count);
    }

    // a change to another object clears what could be redone; the first object's steps are still used up, not the region's to take
    [Fact]
    public void A_used_up_object_stays_with_the_window_after_another_object_changes()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30));
        r.Prim(3, new Vector3(20, 10, 30));
        r.Select(1);
        r.Later();
        r.C.SetFlags(false, false, true);
        r.Later();
        Assert.True(r.C.Undo());
        r.Later();
        r.C.SelectMany([3], shift: false);
        r.C.SetFlags(false, false, true);
        r.Later();
        r.C.SelectMany([1], shift: false);
        int before = r.Sent.Count;
        Assert.False(r.C.Undo());
        Assert.False(r.C.Redo());
        Assert.Equal(before, r.Sent.Count);
    }

    [Fact]
    public void A_drag_the_region_answers_between_moves_is_one_step()
    {
        var r = One();
        r.C.SnapEnabled = false;
        Assert.True(r.C.BeginManip());
        Assert.True(r.C.ManipMove(new Vector3(1, 0, 0), letGo: false));
        r.Later();
        Answer(r, new Vector3(11, 10, 30), Quaternion.Identity, new Vector3(2, 2, 2));
        Assert.True(r.C.ManipMove(new Vector3(2, 0, 0), letGo: true));
        r.C.EndManip();
        r.Later();
        Assert.True(r.C.Undo());
        Assert.Equal(new Vector3(10, 10, 30), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Position);
    }

    [Fact]
    public void Redo_of_a_drag_goes_to_its_end()
    {
        var r = One();
        r.C.SnapEnabled = false;
        Assert.True(r.C.BeginManip());
        Assert.True(r.C.ManipMove(new Vector3(1, 0, 0), letGo: false));
        Assert.True(r.C.ManipMove(new Vector3(2, 0, 0), letGo: true));
        r.C.EndManip();
        r.Later();
        Assert.True(r.C.Undo());
        Assert.True(r.C.Redo());
        Assert.Equal(new Vector3(12, 10, 30), Assert.IsType<UpdateObjectIntent>(r.Sent[^1]).Position);
    }

    [Fact]
    public void One_replaced_local_id_of_two_stops_the_step()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30));
        r.Prim(2, new Vector3(20, 10, 30));
        r.Select(1, 2);
        r.Later();
        r.C.SetLocked(true);
        r.Later();
        r.World.ApplyObject(Sim, new PrimData(1, G(9), 0, 0, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(2, 2, 2), Interaction: new PrimInteraction(0, Own)));
        r.C.SelectMany([1, 2], shift: false);
        int before = r.Sent.Count;
        r.C.Undo();
        Assert.DoesNotContain(r.Sent.Skip(before), i => i is SetObjectLockedIntent);
    }

    [Fact]
    public void A_change_to_another_object_is_left_alone()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30));
        r.Prim(3, new Vector3(20, 10, 30));
        r.Select(1);
        r.Later();
        r.C.SetFlags(false, false, true);
        r.Later();
        r.C.SelectMany([3], shift: false);
        Assert.True(r.C.Undo());
        Assert.Equal([G(3)], Assert.IsType<UndoObjectsIntent>(r.Sent[^1]).ObjectIds.ToArray());
    }

    [Fact]
    public void A_local_id_that_now_names_another_object_gets_none_of_the_old_values()
    {
        var r = One();
        r.C.SetFlags(false, false, true);
        r.Later();
        // another object under the same local id, as after moving to another region
        r.World.ApplyObject(Sim, new PrimData(1, G(9), 0, 0, new Vector3(10, 10, 30), Quaternion.Identity, new Vector3(2, 2, 2), Interaction: new PrimInteraction(0, Own)));
        r.C.SelectMany([1], shift: false);
        Assert.True(r.C.Undo());
        Assert.Equal([G(9)], Assert.IsType<UndoObjectsIntent>(r.Sent[^1]).ObjectIds.ToArray());
    }

    // the official viewer's face byte: shininess in the top two bits, bumpiness in the low five, full bright between them
    [Fact]
    public void Shininess_and_bumpiness_share_the_face_byte_as_the_official_viewer_packs_them()
    {
        var current = new LibreMetaverse.Primitive.TextureEntry(LibreMetaverse.UUID.Zero);
        var face = new FaceSettings(Guid.Empty, new Rgba(1, 1, 1, 1), 1, 1, 0, 0, 0, default, false, 0) { Shiny = 2, Bump = 5 };
        var packet = Viewer.Core.Protocol.LmvEdit.Image(LibreMetaverse.UUID.Zero, LibreMetaverse.UUID.Zero, 1, current, [new FaceEdit(0, face)]);
        var bytes = packet!.ObjectData[0].TextureEntry;
        var sent = new LibreMetaverse.Primitive.TextureEntry(bytes, 0, bytes.Length).FaceTextures[0]!;
        Assert.Equal(0x85, (byte)sent.Shiny | (byte)sent.Bump | (sent.Fullbright ? 0x20 : 0));
    }

    [Fact]
    public void Shininess_and_bumpiness_go_to_the_faces_and_are_undone()
    {
        var r = One();
        Assert.True(r.C.EditFaces(new FaceChange(Shininess: 3, Bumpiness: 5)));
        var sent = Assert.IsType<SetObjectFacesIntent>(r.Sent[^1]);
        Assert.All(sent.Faces, f => Assert.Equal(((byte)3, (byte)5), (f.Settings.Shiny, f.Settings.Bump)));
        r.Later();
        Assert.True(r.C.Undo());
        Assert.All(Assert.IsType<SetObjectFacesIntent>(r.Sent[^1]).Faces, f => Assert.Equal(((byte)0, (byte)0), (f.Settings.Shiny, f.Settings.Bump)));
    }

    [Fact]
    public void A_texture_dropped_on_a_face_goes_to_that_face_and_with_Shift_to_every_face()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30));
        Assert.True(r.C.DropFaceAsset(r.At(10, 10), material: false, Wood, allFaces: false));
        var one = Assert.IsType<SetObjectFacesIntent>(r.Sent[^1]);
        Assert.Equal((0, Wood), (Assert.Single(one.Faces).Face, one.Faces[0].Settings.TextureId));
        Assert.True(r.C.DropFaceAsset(r.At(10, 10), material: false, Wood, allFaces: true));
        Assert.Equal(6, Assert.IsType<SetObjectFacesIntent>(r.Sent[^1]).Faces.Count);
    }

    [Fact]
    public void A_material_dropped_on_a_face_goes_to_that_face()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30));
        Assert.True(r.C.DropFaceAsset(r.At(10, 10), material: true, Wood, allFaces: false));
        var sent = Assert.IsType<SetFaceMaterialIntent>(r.Sent[^1]);
        Assert.Equal(Wood, sent.MaterialId);
        Assert.Equal([0], sent.Faces);
    }

    [Fact]
    public void Nothing_is_dropped_on_an_object_that_may_not_be_modified_or_on_the_ground()
    {
        var r = new Rig();
        r.Prim(1, new Vector3(10, 10, 30), ObjectFlagBits.Copy);
        Assert.False(r.C.DropFaceAsset(r.At(10, 10), material: false, Wood, allFaces: true));
        Assert.False(r.C.DropFaceAsset(r.At(50, 50), material: false, Wood, allFaces: true));
        Assert.Empty(r.Sent);
    }
}
