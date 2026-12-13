// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using LibreMetaverse;
using Viewer.Core.Actions;
using Viewer.Core.Media;
using Viewer.Core.Protocol;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>Setting, changing and removing media on faces: the rules the official viewer follows (llpanelface.cpp refreshMedia,
/// llselectmgr.cpp selectionSetMedia, llmediadataclient.cpp RequestUpdate) and what is put on the wire.</summary>
public sealed class PrimMediaEditTests
{
    private static readonly Guid Object = new("2f1c8e3a-7b94-4d60-a5e1-0c9d8b7a6f54");

    [Fact]
    public void A_new_faces_media_starts_from_the_official_defaults()
    {
        var d = PrimMediaEdit.Default(2);
        Assert.Equal(2, d.Face);
        Assert.Equal("", d.HomeUrl);
        Assert.False(d.AutoPlay || d.AutoLoop || d.AutoScale || d.AutoZoom || d.FirstClickInteract || d.WhitelistEnabled);
        Assert.Equal(0, d.Controls);
        Assert.Equal(MediaPerm.All, d.InteractPermissions);
        Assert.Equal(MediaPerm.All, d.ControlPermissions);
    }

    [Fact]
    public void Adding_media_puts_the_address_on_the_chosen_face_only_and_keeps_the_rest_of_the_list()
    {
        var other = PrimMediaEdit.Default(3) with { HomeUrl = "http://other.example.org/" };
        var list = PrimMediaEdit.Apply([other], 6, [1], new MediaPatch(HomeUrl: "http://media.example.org/a", AutoPlay: true), out var changed);
        Assert.Equal(6, list.Length);
        Assert.Equal([1], changed);
        Assert.Equal("http://media.example.org/a", list[1]!.HomeUrl);
        Assert.True(list[1]!.AutoPlay);
        Assert.Equal("http://other.example.org/", list[3]!.HomeUrl);
        Assert.Null(list[0]);
        Assert.Null(list[2]);
    }

    [Fact]
    public void A_face_without_media_is_not_given_media_unless_the_patch_names_an_address()
    {
        var list = PrimMediaEdit.Apply([], 6, [0, 1], new MediaPatch(AutoPlay: true), out var changed);
        Assert.Empty(changed);
        Assert.All(list, e => Assert.Null(e));
    }

    [Fact]
    public void Changing_a_field_keeps_every_other_field_of_the_face()
    {
        var had = PrimMediaEdit.Default(0) with { HomeUrl = "http://media.example.org/a", AutoLoop = true, Width = 640, Height = 480, Whitelist = ["example.org/*"], WhitelistEnabled = true };
        var list = PrimMediaEdit.Apply([had], 1, [0], new MediaPatch(AutoPlay: true), out var changed);
        Assert.Equal([0], changed);
        Assert.True(list[0]!.AutoPlay);
        Assert.True(list[0]!.AutoLoop);
        Assert.Equal(640, list[0]!.Width);
        Assert.Equal(["example.org/*"], list[0]!.Whitelist);
        Assert.True(list[0]!.WhitelistEnabled);
        Assert.Equal("http://media.example.org/a", list[0]!.HomeUrl);
    }

    [Fact]
    public void A_patch_that_changes_nothing_marks_no_face_changed()
    {
        var had = PrimMediaEdit.Default(0) with { HomeUrl = "http://media.example.org/a" };
        PrimMediaEdit.Apply([had], 1, [0], new MediaPatch(HomeUrl: "http://media.example.org/a"), out var changed);
        Assert.Empty(changed);
    }

    [Fact]
    public void Permissions_are_kept_to_the_three_bits()
    {
        var list = PrimMediaEdit.Apply([], 1, [0], new MediaPatch(HomeUrl: "http://media.example.org/a", InteractPermissions: 0xFF, ControlPermissions: MediaPerm.Owner), out _);
        Assert.Equal(MediaPerm.All, list[0]!.InteractPermissions);
        Assert.Equal(MediaPerm.Owner, list[0]!.ControlPermissions);
    }

    [Fact]
    public void Removing_takes_the_chosen_faces_off_and_leaves_the_others()
    {
        var a = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" };
        var b = PrimMediaEdit.Default(1) with { HomeUrl = "http://b.example.org/" };
        var list = PrimMediaEdit.Remove([a, b], 4, [0, 2], out var changed);
        Assert.Equal([0], changed);   // face 2 had none: nothing to change
        Assert.Null(list[0]);
        Assert.Equal("http://b.example.org/", list[1]!.HomeUrl);
    }

    [Fact]
    public void The_row_says_none_one_or_multiple_as_the_official_panel_does()
    {
        var a = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" };
        var a2 = a with { Face = 1 };
        var b = a with { Face = 2, HomeUrl = "http://b.example.org/" };
        Assert.Equal(MediaRowKind.None, PrimMediaEdit.Summarize([null, null]).Kind);
        var one = PrimMediaEdit.Summarize([a, a2]);
        Assert.Equal(MediaRowKind.One, one.Kind);
        Assert.Equal("http://a.example.org/", one.Entry!.HomeUrl);
        Assert.Equal(MediaRowKind.Mixed, PrimMediaEdit.Summarize([a, b]).Kind);
        var some = PrimMediaEdit.Summarize([a, null]);
        Assert.Equal(MediaRowKind.Mixed, some.Kind);
        Assert.True(some.AnyHasMedia);
        Assert.False(some.AllHaveMedia);
    }

    [Theory]
    [InlineData(true, true, true, true)]
    [InlineData(false, true, true, false)]   // no ObjectMedia capability: the region cannot take media
    [InlineData(true, false, true, false)]   // the first selected object may not be modified
    [InlineData(true, true, false, false)]   // another selected object may not be modified
    public void The_controls_are_enabled_only_where_the_official_viewer_enables_them(bool cap, bool first, bool all, bool expected) =>
        Assert.Equal(expected, PrimMediaEdit.Editable(cap, first, all));

    [Fact]
    public void Remove_is_enabled_only_where_a_selected_face_has_media_and_the_selection_is_editable()
    {
        var a = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" };
        Assert.True(PrimMediaEdit.CanRemove(true, PrimMediaEdit.Summarize([a])));
        Assert.False(PrimMediaEdit.CanRemove(true, PrimMediaEdit.Summarize([null])));
        Assert.False(PrimMediaEdit.CanRemove(false, PrimMediaEdit.Summarize([a])));
    }

    [Fact]
    public void The_intent_refuses_a_missing_object_no_changed_face_and_a_too_long_address()
    {
        var ok = new SetObjectMediaIntent(Object, 5, [PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" }], [0]);
        Assert.Empty(ok.Validate());
        Assert.NotEmpty(new SetObjectMediaIntent(Object, 0, ok.Faces, [0]).Validate());
        Assert.NotEmpty(new SetObjectMediaIntent(Guid.Empty, 5, ok.Faces, [0]).Validate());
        Assert.NotEmpty(new SetObjectMediaIntent(Object, 5, ok.Faces, []).Validate());
        Assert.NotEmpty(new SetObjectMediaIntent(Object, 5, ok.Faces, [3]).Validate());
        var tooLong = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/" + new string('x', PrimMediaEdit.MaxUrlLength) };
        Assert.Contains(new SetObjectMediaIntent(Object, 5, [tooLong], [0]).Validate(), i => i.Code == "edit.media_url_too_long");
    }

    [Fact]
    public void The_texture_entry_sent_carries_the_media_flag_of_each_changed_face_and_no_other()
    {
        var te = new Primitive.TextureEntry(UUID.Random());
        var packet = LmvEdit.Image(UUID.Random(), UUID.Random(), 9, te, [], new Dictionary<int, bool> { [2] = true })!;
        var back = new Primitive.TextureEntry(packet.ObjectData[0].TextureEntry, 0, packet.ObjectData[0].TextureEntry.Length);
        Assert.True(back.GetFace(2).MediaFlags);
        Assert.False(back.GetFace(0).MediaFlags);
        Assert.False(back.GetFace(1).MediaFlags);
        // and a flag set on a prim before is cleared when its media is taken off
        var withMedia = new Primitive.TextureEntry(packet.ObjectData[0].TextureEntry, 0, packet.ObjectData[0].TextureEntry.Length);
        var cleared = LmvEdit.Image(UUID.Random(), UUID.Random(), 9, withMedia, [], new Dictionary<int, bool> { [2] = false })!;
        var after = new Primitive.TextureEntry(cleared.ObjectData[0].TextureEntry, 0, cleared.ObjectData[0].TextureEntry.Length);
        Assert.False(after.GetFace(2).MediaFlags);
    }

    [Fact]
    public void Setting_or_clearing_one_faces_media_flag_keeps_the_other_faces_flags_and_the_default_rotation()
    {
        var te = new Primitive.TextureEntry(UUID.Random());
        te.CreateFace(0).MediaFlags = true;
        te.CreateFace(5).MediaFlags = true;
        te.DefaultTexture.Rotation = 270f * (float)Math.PI / 180f;
        var set = LmvEdit.Image(UUID.Random(), UUID.Random(), 9, te, [], new Dictionary<int, bool> { [2] = true })!;
        var afterSet = new Primitive.TextureEntry(set.ObjectData[0].TextureEntry, 0, set.ObjectData[0].TextureEntry.Length);
        Assert.True(afterSet.GetFace(0).MediaFlags);
        Assert.True(afterSet.GetFace(2).MediaFlags);
        Assert.True(afterSet.GetFace(5).MediaFlags);
        Assert.Equal(TextureEntryBytes.StoredRotationShort(te.DefaultTexture.Rotation), TextureEntryBytes.StoredRotationShort(afterSet.GetFace(2).Rotation));
        var clear = LmvEdit.Image(UUID.Random(), UUID.Random(), 9, afterSet, [], new Dictionary<int, bool> { [2] = false })!;
        var afterClear = new Primitive.TextureEntry(clear.ObjectData[0].TextureEntry, 0, clear.ObjectData[0].TextureEntry.Length);
        Assert.False(afterClear.GetFace(2).MediaFlags);
        Assert.True(afterClear.GetFace(0).MediaFlags);
        Assert.True(afterClear.GetFace(5).MediaFlags);
    }

    [Fact]
    public void The_intent_refuses_a_size_or_a_list_of_sites_the_region_would_not_take()
    {
        var big = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/", Width = PrimMediaEdit.MaxPixels + 1 };
        Assert.Contains(new SetObjectMediaIntent(Object, 5, [big], [0]).Validate(), i => i.Code == "edit.media_too_large");
        var many = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/", Whitelist = [.. Enumerable.Range(0, PrimMediaEdit.MaxSites + 1).Select(n => $"s{n}.example.org/*")] };
        Assert.Contains(new SetObjectMediaIntent(Object, 5, [many], [0]).Validate(), i => i.Code == "edit.media_too_many_sites");
        var fine = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/", Width = PrimMediaEdit.MaxPixels, Whitelist = ["a.example.org/*"] };
        Assert.Empty(new SetObjectMediaIntent(Object, 5, [fine], [0]).Validate());
    }

    [Fact]
    public void A_control_style_the_region_does_not_define_is_kept_to_the_two_it_does()
    {
        var odd = PrimMediaEdit.Default(0) with { HomeUrl = "http://a.example.org/", Controls = 7 };
        var list = PrimMediaEdit.Apply([odd], 1, [0], new MediaPatch { AutoLoop = true }, out _);
        Assert.InRange(list[0]!.Controls, 0, 1);
    }

    [Fact]
    public void The_library_entries_carry_every_field_and_a_face_without_media_is_null()
    {
        var e = new FaceMediaEntry(1, "http://media.example.org/now", "http://media.example.org/home", true, true, true, true, true, 640, 480, 1,
            MediaPerm.Owner | MediaPerm.Group, MediaPerm.Anyone, true, ["example.org/*", "media.example.org/*"]);
        var sent = LmvTransport.ToLibraryMedia([null, e]);
        Assert.Equal(2, sent.Length);
        Assert.Null(sent[0]);
        var m = sent[1]!;
        Assert.Equal("http://media.example.org/home", m.HomeURL);
        Assert.True(m.AutoPlay && m.AutoLoop && m.AutoScale && m.AutoZoom && m.InteractOnFirstClick && m.EnableWhiteList);
        Assert.Equal(640, m.Width);
        Assert.Equal(480, m.Height);
        Assert.Equal(1, (int)m.Controls);
        Assert.Equal(3, (int)m.ControlPermissions);
        Assert.Equal(4, (int)m.InteractPermissions);
        Assert.Equal(["example.org/*", "media.example.org/*"], m.WhiteList);
        // what the region would read back is what was set
        var back = LmvTransport.ToFaceMedia(sent).Single();
        Assert.True(PrimMediaEdit.Same(e, back));
        Assert.Equal(e.CurrentUrl, back.CurrentUrl);
    }
}
