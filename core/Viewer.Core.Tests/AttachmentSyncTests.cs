// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Inventory;
using Xunit;

namespace Viewer.Core.Tests;

/// <summary>The rules that keep the current outfit folder equal to what is attached. Time is passed in; every test has its own state.</summary>
public class AttachmentSyncTests
{
    private static Guid Id(int n) => Guid.Parse($"30000000-0000-4000-8000-{n:x12}");
    private static readonly DateTime T0 = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static DateTime At(double seconds) => T0.AddSeconds(seconds);
    private static HashSet<Guid> Set(params int[] n) => n.Select(Id).ToHashSet();
    private static bool Known(Guid _) => true;

    [Fact]
    public void An_object_the_region_takes_off_loses_its_link_once_the_difference_has_lasted()
    {
        var s = new AttachmentSync();
        Assert.True(s.Look(At(0), Set(1), Set(1), Known).IsEmpty);
        s.Asked([Id(2)], [], At(1));                                       // wear 2, which replaces 1
        Assert.True(s.Look(At(2), Set(2), Set(1, 2), Known).IsEmpty);      // 1 has only just gone
        var d = s.Look(At(5.5), Set(2), Set(1, 2), Known);
        Assert.Equal(new[] { Id(1) }, d.Unlink);
        Assert.Empty(d.Reattach);
        Assert.Empty(d.NotAttached);
    }

    [Fact]
    public void An_object_the_region_never_confirms_is_reported_and_unlinked()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(), Set(), Known);
        s.Asked([Id(1)], [], At(1));
        Assert.True(s.Look(At(8), Set(), Set(1), Known).IsEmpty);
        var d = s.Look(At(9.5), Set(), Set(1), Known);
        Assert.Equal(new[] { Id(1) }, d.NotAttached);
        Assert.Equal(new[] { Id(1) }, d.Unlink);
    }

    [Fact]
    public void A_detach_the_region_does_not_make_is_reported_and_the_link_comes_back()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(1), Set(1), Known);
        s.Asked([], [Id(1)], At(1));
        Assert.True(s.Look(At(5), Set(1), Set(), Known).IsEmpty);          // not linked again while the detach is awaited
        Assert.Equal(new[] { Id(1) }, s.Look(At(9.5), Set(1), Set(), Known).NotDetached);
        Assert.True(s.Look(At(10), Set(1), Set(), Known).IsEmpty);
        Assert.Equal(new[] { Id(1) }, s.Look(At(13.5), Set(1), Set(), Known).Link);
    }

    [Fact]
    public void A_linked_object_the_region_did_not_attach_at_arrival_is_asked_for_again_then_given_up()
    {
        var s = new AttachmentSync();
        Assert.True(s.Look(At(0), Set(), Set(1), Known).IsEmpty);
        Assert.True(s.Look(At(9), Set(), Set(1), Known).IsEmpty);
        Assert.Equal(new[] { Id(1) }, s.Look(At(10.5), Set(), Set(1), Known).Reattach);
        Assert.True(s.Look(At(11), Set(), Set(1), Known).IsEmpty);          // waiting for it
        Assert.True(s.Look(At(25), Set(), Set(1), Known).IsEmpty);          // a region just arrived in gets longer than a click does
        var d = s.Look(At(31), Set(), Set(1), Known);
        Assert.Equal(new[] { Id(1) }, d.NotAttached);
        Assert.Empty(d.Unlink);   // nobody took it off: what the folder listed before stays listed
    }

    [Fact]
    public void A_new_attach_not_yet_confirmed_when_the_region_changes_stays_listed()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(), Set(), Known);
        s.Asked([Id(1)], [], At(1));
        s.Away();                                                            // a teleport before the region confirmed it
        Assert.True(s.Look(At(2), Set(), Set(1), Known).IsEmpty);
        Assert.True(s.Look(At(12), Set(), Set(1), Known).IsEmpty);           // a region just arrived in gets longer
        var d = s.Look(At(25), Set(), Set(1), Known);
        Assert.Equal(new[] { Id(1) }, d.NotAttached);
        Assert.Empty(d.Unlink);
    }

    [Fact]
    public void A_later_attach_by_the_user_is_reported_even_when_the_viewers_own_re_attach_was_never_announced()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(), Set(1), Known);
        Assert.Equal(new[] { Id(1) }, s.Look(At(10.5), Set(), Set(1), Known).Reattach);
        Assert.Equal(new[] { Id(1) }, s.Look(At(31), Set(), Set(1), Known).NotAttached);   // the adapter never sent it
        s.Asked([Id(1)], [], At(40));
        Assert.Equal(new[] { Id(1) }, s.Look(At(49), Set(), Set(1), Known).NotAttached);
    }

    [Fact]
    public void A_linked_object_that_shows_after_it_was_given_up_stays_listed()
    {
        var s = new AttachmentSync();
        var linked = Set(1);
        foreach (var t in new[] { 0, 11, 32, 40 })
            linked.ExceptWith(s.Look(At(t), Set(), linked, Known).Unlink);
        foreach (var t in new[] { 41, 50, 90 })
            linked.ExceptWith(s.Look(At(t), Set(1), linked, Known).Unlink);
        Assert.Equal(Set(1), linked);
    }

    [Fact]
    public void Wearing_a_listed_object_the_region_will_not_attach_leaves_it_listed()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(), Set(1), Known);
        s.Asked([Id(1)], [], At(1));
        var d = s.Look(At(10), Set(), Set(1), Known);
        Assert.Equal(new[] { Id(1) }, d.NotAttached);
        Assert.Empty(d.Unlink);
    }

    [Fact]
    public void An_object_that_never_arrives_is_reported_once_however_many_regions_are_entered()
    {
        var s = new AttachmentSync();
        var reports = 0;
        for (int region = 0; region < 3; region++)
        {
            s.Away();
            for (int t = 0; t <= 40; t++)
                reports += s.Look(At(region * 100 + t), Set(), Set(1), Known).NotAttached.Count;
        }
        Assert.Equal(1, reports);
    }

    [Fact]
    public void An_item_not_yet_known_is_not_asked_for_or_unlinked()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(), Set(1), _ => false);
        Assert.True(s.Look(At(60), Set(), Set(1), _ => false).IsEmpty);
    }

    [Fact]
    public void An_attached_object_with_no_link_is_linked_once()
    {
        var s = new AttachmentSync();
        Assert.True(s.Look(At(0), Set(1), Set(), Known).IsEmpty);
        Assert.Equal(new[] { Id(1) }, s.Look(At(3.5), Set(1), Set(), Known).Link);
        Assert.True(s.Look(At(4), Set(1), Set(), Known).IsEmpty);           // the link is on its way
    }

    [Fact]
    public void Leaving_a_region_forgets_what_was_seen_so_a_slow_arrival_is_asked_for_and_not_unlinked()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(1), Set(1), Known);
        s.Away();
        Assert.True(s.Look(At(5), Set(), Set(1), Known).IsEmpty);
        Assert.True(s.Look(At(9), Set(), Set(1), Known).IsEmpty);
        Assert.True(s.Look(At(10), Set(1), Set(1), Known).IsEmpty);
        Assert.True(s.Look(At(60), Set(1), Set(1), Known).IsEmpty);
    }

    [Fact]
    public void A_removal_the_folder_never_shows_is_asked_once_and_never_turns_into_attaching_again()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(1), Set(1), Known);
        var asked = Enumerable.Range(1, 90).Select(t => s.Look(At(t), Set(), Set(1), Known)).ToList();
        Assert.Single(asked, d => d.Unlink.Count > 0);
        Assert.DoesNotContain(asked, d => d.Reattach.Count > 0 || d.NotAttached.Count > 0);
    }

    [Fact]
    public void A_link_the_folder_never_gets_is_asked_once()
    {
        var s = new AttachmentSync();
        var asked = Enumerable.Range(0, 90).Select(t => s.Look(At(t), Set(1), Set(), Known)).ToList();
        Assert.Single(asked, d => d.Link.Count > 0);
    }

    [Fact]
    public void While_objects_are_still_arriving_nothing_is_asked_for_again()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(), Set(1, 2, 3), Known);
        Assert.True(s.Look(At(8), Set(1), Set(1, 2, 3), Known).IsEmpty);
        Assert.True(s.Look(At(16), Set(1, 2), Set(1, 2, 3), Known).IsEmpty);
        Assert.True(s.Look(At(25), Set(1, 2), Set(1, 2, 3), Known).IsEmpty);
        Assert.Equal(new[] { Id(3) }, s.Look(At(26.5), Set(1, 2), Set(1, 2, 3), Known).Reattach);
    }

    [Fact]
    public void A_request_the_viewer_could_not_send_is_not_reported_as_the_regions_refusal()
    {
        var s = new AttachmentSync();
        s.Look(At(0), Set(), Set(1), Known);
        Assert.Equal(new[] { Id(1) }, s.Look(At(11), Set(), Set(1), Known).Reattach);
        s.NotSent([Id(1)]);
        Assert.All(Enumerable.Range(12, 60), t => Assert.True(s.Look(At(t), Set(), Set(1), Known).IsEmpty));
    }
}
