// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The person's click comes before everything the viewer starts by itself: a click takes the place of an auto-played face when the cap is
/// reached, a face whose site was refused says it has media (and a click asks about the site again), and unticking auto-play stops only the
/// faces auto-play started.
/// </summary>
public sealed class FaceClickRulesTests
{
    private sealed class Asker : IMediaAsker
    {
        public readonly List<(string Site, Action<bool> Answer)> Asked = [];
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => Asked.Add((site, answered));
        public void Cancel(MediaKind kind) { }
    }

    private static (Guid Id, IReadOnlyList<FaceMediaEntry> Faces) Prim(int n, string url, bool autoPlay) =>
        (new Guid(n, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]), [new FaceMediaEntry(0, url, url, AutoPlay: autoPlay)]);

    private static List<(Guid, IReadOnlyList<FaceMediaEntry>)> Faces(int count, bool autoPlay) =>
        Enumerable.Range(1, count).Select(n => Prim(n, $"http://a.example.org/clip{n}.mp4", autoPlay)).Select(p => (p.Id, p.Faces)).ToList();

    private static string Key((Guid, IReadOnlyList<FaceMediaEntry>) o) => MediaSurfacePlan.FaceKey(o.Item1, 0);

    private static IReadOnlySet<string> Plan(IEnumerable<(Guid, IReadOnlyList<FaceMediaEntry>)> objects, FaceStarts starts) =>
        MediaSurfacePlan.Wanted(ParcelMediaInfo.None, objects.Select(o => (o.Item1, o.Item2)), null, starts).ToHashSet(StringComparer.Ordinal);

    // ---- a click wins over auto-play

    [Fact]
    public void A_click_starts_a_face_when_the_cap_is_filled_by_auto_played_faces_and_one_of_them_gives_way()
    {
        var objects = Faces(6, autoPlay: true);
        var starts = new FaceStarts { AutoPlay = true };
        var planned = Plan(objects, starts);
        Assert.Equal(MediaSurfacePlan.MaxFaces, planned.Count);   // four auto-played faces are on
        string fifth = Key(objects[4]);
        Assert.DoesNotContain(fifth, planned);

        Assert.Equal(FaceClick.Started, starts.Click(fifth, planned));

        var after = Plan(objects, starts);
        Assert.Equal(MediaSurfacePlan.MaxFaces, after.Count);
        Assert.Contains(fifth, after);
        Assert.Equal(MediaSurfacePlan.MaxFaces - 1, after.Count(k => k != fifth && planned.Contains(k)));   // exactly one auto-played face gave way
    }

    [Fact]
    public void A_click_when_the_cap_is_filled_by_faces_the_person_clicked_still_says_the_cap_is_reached()
    {
        var objects = Faces(6, autoPlay: false);
        var starts = new FaceStarts();
        for (int i = 0; i < MediaSurfacePlan.MaxFaces; i++)
            Assert.Equal(FaceClick.Started, starts.Click(Key(objects[i]), Plan(objects, starts)));
        var planned = Plan(objects, starts);
        Assert.Equal(FaceClick.Full, starts.Click(Key(objects[5]), planned));
        Assert.DoesNotContain(Key(objects[5]), Plan(objects, starts));
    }

    [Fact]
    public void A_cap_filled_by_three_clicked_and_one_auto_played_face_gives_way_to_a_fourth_click_but_not_a_fifth()
    {
        var objects = Faces(8, autoPlay: true);
        var starts = new FaceStarts { AutoPlay = true };
        starts.Click(Key(objects[4]), Plan(objects, starts));
        starts.Click(Key(objects[5]), Plan(objects, starts));
        starts.Click(Key(objects[6]), Plan(objects, starts));
        Assert.Equal(FaceClick.Started, starts.Click(Key(objects[7]), Plan(objects, starts)));   // the last auto-played face gives way
        Assert.Equal(MediaSurfacePlan.MaxFaces, Plan(objects, starts).Count);
        Assert.All(Enumerable.Range(4, 4), i => Assert.Contains(Key(objects[i]), Plan(objects, starts)));
        Assert.Equal(FaceClick.Full, starts.Click(Key(objects[0]), Plan(objects, starts)));
    }

    [Fact]
    public void A_click_on_a_playing_auto_played_face_still_stops_it()
    {
        var objects = Faces(2, autoPlay: true);
        var starts = new FaceStarts { AutoPlay = true };
        var planned = Plan(objects, starts);
        Assert.Equal(FaceClick.Stopped, starts.Click(Key(objects[0]), planned));
        Assert.DoesNotContain(Key(objects[0]), Plan(objects, starts));
    }

    // ---- a face whose site was refused says it has media, and a click asks again

    private sealed class Rig
    {
        public readonly Dictionary<string, string> Settings = [];
        public readonly Asker Asker = new();
        public readonly VideoPlayback Playback;
        public readonly List<(string Key, VideoAddressKind Why, string Address)> Refusals = [];

        public Rig()
        {
            Playback = new VideoPlayback(new MediaConsent(new MediaSiteSettings(k => Settings.GetValueOrDefault(k), (k, v) => Settings[k] = v), Asker));
            Playback.Refused += (key, why, address) => Refusals.Add((key, why, address));
        }

        public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(params VideoWant[] wanted) => Playback.Decide(wanted, () => { });
    }

    private static readonly VideoWant Clip = new("face:1:0", "http://media.example.org/clip.mp4", false);

    [Fact]
    public void A_face_whose_site_was_refused_is_stalled_and_says_it_has_media_never_click_to_stop()
    {
        var rig = new Rig();
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
        rig.Decide(Clip);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));   // waiting for the answer is not stalled
        rig.Asker.Asked[0].Answer(false);
        Assert.Empty(rig.Decide(Clip));
        Assert.True(rig.Playback.Stalled(Clip.Key, Clip.Address));
        Assert.Equal(FaceHint.Play, FaceStarts.HintFor(planned: true, stalled: true));
        Assert.Equal(FaceHint.Stop, FaceStarts.HintFor(planned: true, stalled: false));
        Assert.Equal(FaceHint.Play, FaceStarts.HintFor(planned: false, stalled: false));
    }

    [Fact]
    public void A_click_on_a_stalled_face_asks_about_the_site_again_and_the_answer_plays_it()
    {
        var rig = new Rig();
        rig.Decide(Clip);
        rig.Asker.Asked[0].Answer(false);
        Assert.Empty(rig.Decide(Clip));
        Assert.Single(rig.Asker.Asked);

        rig.Playback.Retry(Clip.Key, Clip.Address);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
        Assert.Empty(rig.Decide(Clip));
        Assert.Equal(2, rig.Asker.Asked.Count);   // asked about the site again
        rig.Asker.Asked[1].Answer(true);
        Assert.Equal([Clip.Key], rig.Decide(Clip).Keys);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
    }

    [Fact]
    public void A_face_the_gate_stopped_is_stalled_and_a_click_lifts_the_stop()
    {
        var rig = new Rig();
        rig.Settings.Clear();
        new MediaSiteSettings(k => rig.Settings.GetValueOrDefault(k), (k, v) => rig.Settings[k] = v).Set(MediaKind.Video, "media.example.org", Viewer.Core.Music.SiteAnswer.Play);
        Assert.Single(rig.Decide(Clip));
        rig.Playback.GateRefused(Clip.Key, VideoAddressKind.Certificate, Clip.Address);
        Assert.Empty(rig.Decide(Clip));
        Assert.True(rig.Playback.Stalled(Clip.Key, Clip.Address));
        rig.Playback.Retry(Clip.Key, Clip.Address);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
        Assert.Single(rig.Decide(Clip));   // sent to the helper again
    }

    [Fact]
    public void A_local_address_refusal_is_told_once_with_its_own_kind_and_stalls_the_face_until_a_click()
    {
        var rig = new Rig();
        new MediaSiteSettings(k => rig.Settings.GetValueOrDefault(k), (k, v) => rig.Settings[k] = v).Set(MediaKind.Video, "media.example.org", Viewer.Core.Music.SiteAnswer.Play);
        Assert.Single(rig.Decide(Clip));
        rig.Playback.GateRefused(Clip.Key, VideoAddressKind.LocalAddress, Clip.Address);
        rig.Playback.GateRefused(Clip.Key, VideoAddressKind.LocalAddress, Clip.Address);
        Assert.Equal(VideoAddressKind.LocalAddress, Assert.Single(rig.Refusals).Why);
        Assert.True(rig.Playback.Stalled(Clip.Key, Clip.Address));
        Assert.Empty(rig.Decide(Clip));
        rig.Playback.Retry(Clip.Key, Clip.Address);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
    }

    private static readonly Uri FurtherSite = new("http://cdn.example.org/clip.mp4");

    /// <summary>A face whose own site is allowed and whose video led (a redirect or a playlist entry) to another site, which was refused.</summary>
    private static Rig RigWithRefusedFurtherSite()
    {
        var rig = new Rig();
        new MediaSiteSettings(k => rig.Settings.GetValueOrDefault(k), (k, v) => rig.Settings[k] = v).Set(MediaKind.Video, "media.example.org", Viewer.Core.Music.SiteAnswer.Play);
        Assert.Single(rig.Decide(Clip));
        rig.Playback.NeedSite(Clip.Key, FurtherSite);       // the helper stopped it: the video leads to cdn.example.org
        Assert.Empty(rig.Decide(Clip));
        Assert.Single(rig.Asker.Asked);                      // the further site is asked about
        rig.Asker.Asked[0].Answer(false);
        Assert.Empty(rig.Decide(Clip));
        return rig;
    }

    [Fact]
    public void A_face_whose_video_leads_to_a_further_site_that_was_refused_is_stalled_and_says_it_has_media_never_click_to_stop()
    {
        var rig = new Rig();
        new MediaSiteSettings(k => rig.Settings.GetValueOrDefault(k), (k, v) => rig.Settings[k] = v).Set(MediaKind.Video, "media.example.org", Viewer.Core.Music.SiteAnswer.Play);
        Assert.Single(rig.Decide(Clip));
        rig.Playback.NeedSite(Clip.Key, FurtherSite);
        Assert.Empty(rig.Decide(Clip));
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));   // the question about the further site is open: waiting is not stalled
        rig.Asker.Asked[0].Answer(false);
        Assert.Empty(rig.Decide(Clip));
        Assert.True(rig.Playback.Stalled(Clip.Key, Clip.Address));
        Assert.Equal(FaceHint.Play, FaceStarts.HintFor(planned: true, stalled: rig.Playback.Stalled(Clip.Key, Clip.Address)));
        Assert.False(rig.Playback.Stalled(Clip.Key, "http://media.example.org/other.mp4"));   // another video on the face does not inherit the stop
        Assert.False(rig.Playback.Stalled("face:2:0", Clip.Address));
    }

    [Fact]
    public void A_click_on_a_face_stalled_by_a_further_site_asks_about_that_site_again_and_the_answer_plays_it()
    {
        var rig = RigWithRefusedFurtherSite();
        rig.Playback.Retry(Clip.Key, Clip.Address);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
        Assert.Empty(rig.Decide(Clip));
        Assert.Equal(2, rig.Asker.Asked.Count);               // cdn.example.org is asked about again
        rig.Asker.Asked[1].Answer(true);
        Assert.Equal([Clip.Key], rig.Decide(Clip).Keys);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
    }

    [Fact]
    public void A_playing_face_is_not_stalled_and_another_sites_refusal_does_not_stall_it()
    {
        var rig = new Rig();
        var other = new VideoWant("face:2:0", "http://other.example.org/clip.mp4", false);
        new MediaSiteSettings(k => rig.Settings.GetValueOrDefault(k), (k, v) => rig.Settings[k] = v).Set(MediaKind.Video, "media.example.org", Viewer.Core.Music.SiteAnswer.Play);
        rig.Decide(Clip, other);
        rig.Asker.Asked[0].Answer(false);   // other.example.org refused
        Assert.Equal([Clip.Key], rig.Decide(Clip, other).Keys);
        Assert.False(rig.Playback.Stalled(Clip.Key, Clip.Address));
        Assert.True(rig.Playback.Stalled(other.Key, other.Address));
    }

    [Fact]
    public void A_faces_address_is_its_current_one_else_its_home_one()
    {
        var id = Guid.NewGuid();
        var objects = new (Guid, IReadOnlyList<FaceMediaEntry>)[] { (id, [new FaceMediaEntry(0, "http://a.example.org/now.mp4", "http://a.example.org/home.mp4"), new FaceMediaEntry(1, "", "http://a.example.org/home.mp4")]) };
        Assert.Equal("http://a.example.org/now.mp4", VideoWants.FaceAddress(objects, MediaSurfacePlan.FaceKey(id, 0)));
        Assert.Equal("http://a.example.org/home.mp4", VideoWants.FaceAddress(objects, MediaSurfacePlan.FaceKey(id, 1)));
        Assert.Null(VideoWants.FaceAddress(objects, MediaSurfacePlan.FaceKey(id, 2)));
    }

    // ---- unticking auto-play stops the faces auto-play started and leaves the clicked ones

    [Fact]
    public void Unticking_auto_play_stops_the_faces_it_started_and_leaves_the_faces_the_person_clicked()
    {
        var objects = Faces(4, autoPlay: true);
        var starts = new FaceStarts { AutoPlay = true };
        Assert.Equal(4, Plan(objects, starts).Count);
        // the person clicks nothing yet; they start the face that is not on... all four are on, so stop one and start it again by click
        string clicked = Key(objects[2]);
        starts.Click(clicked, Plan(objects, starts));          // stops it (it was auto-played)
        Assert.Equal(FaceClick.Started, starts.Click(clicked, Plan(objects, starts)));   // the person starts it
        Assert.Equal(4, Plan(objects, starts).Count);

        starts.AutoPlay = false;
        Assert.Equal([clicked], Plan(objects, starts));

        starts.AutoPlay = true;   // ticked again: the auto-played ones come back, the clicked one stays
        Assert.Equal(4, Plan(objects, starts).Count);
        Assert.Contains(clicked, Plan(objects, starts));
    }

    [Fact]
    public void Unticking_auto_play_with_only_auto_played_faces_on_stops_all_of_them()
    {
        var objects = Faces(3, autoPlay: true);
        var starts = new FaceStarts { AutoPlay = true };
        Assert.Equal(3, Plan(objects, starts).Count);
        starts.AutoPlay = false;
        Assert.Empty(Plan(objects, starts));
    }

    [Fact]
    public void The_counts_of_a_change_of_the_setting_say_which_faces_it_stopped_and_which_it_left()
    {
        var objects = Faces(4, autoPlay: true);
        var starts = new FaceStarts { AutoPlay = true };
        starts.Click(Key(objects[0]), Plan(objects, starts));
        starts.Click(Key(objects[0]), Plan(objects, starts));
        var before = Plan(objects, starts);
        starts.AutoPlay = false;
        var after = Plan(objects, starts);
        Assert.Equal((3, 1), FaceStarts.AutoPlayChange(before, after, starts));
    }

    // ---- an error answer has its own kind and wording

    [Fact]
    public void An_error_answer_reply_crosses_the_wire_and_reaches_the_event_with_its_own_kind()
    {
        Assert.Equal(new HelperReply("refused", 4, Detail: "erroranswer http://media.example.org/gone"), HelperWire.ParseReply("refused 4 erroranswer http://media.example.org/gone"));
        var client = new MediaHelperClient(() => new Link(), () => TimeSpan.Zero);
        client.Open("face:1:0", 16, 16);
        var told = new List<(string Key, VideoAddressKind Why, Uri Address)>();
        client.Refused += (key, why, address) => told.Add((key, why, address));
        Link.Last!.Replies.Enqueue("refused 1 erroranswer http://media.example.org/gone");
        client.Poll();
        Assert.Equal([("face:1:0", VideoAddressKind.ErrorAnswer, new Uri("http://media.example.org/gone"))], told);
    }

    [Fact]
    public void An_error_answer_is_told_once_for_a_surface_and_address_and_again_when_the_address_comes_back()
    {
        var rig = new Rig();
        new MediaSiteSettings(k => rig.Settings.GetValueOrDefault(k), (k, v) => rig.Settings[k] = v).Set(MediaKind.Video, "media.example.org", Viewer.Core.Music.SiteAnswer.Play);
        var want = new VideoWant("face:1:0", "http://media.example.org/gone", false, Judge: true);
        for (int round = 1; round <= 2; round++)
        {
            Assert.Single(rig.Decide(want));
            rig.Playback.GateRefused(want.Key, VideoAddressKind.ErrorAnswer, want.Address);
            rig.Playback.GateRefused(want.Key, VideoAddressKind.ErrorAnswer, want.Address);
            Assert.Empty(rig.Decide(want));
            Assert.Equal(round, rig.Refusals.Count);
            Assert.Equal(VideoAddressKind.ErrorAnswer, rig.Refusals[^1].Why);
            Assert.Empty(rig.Decide());
        }
    }

    [Fact]
    public void The_not_a_video_message_of_a_site_does_not_hide_its_error_answer_message_nor_the_other_way_round()
    {
        var rig = new Rig();
        new MediaSiteSettings(k => rig.Settings.GetValueOrDefault(k), (k, v) => rig.Settings[k] = v).Set(MediaKind.Video, "media.example.org", Viewer.Core.Music.SiteAnswer.Play);
        var page = new VideoWant("face:1:0", "http://media.example.org/page", false, Judge: true);
        var gone = new VideoWant("face:2:0", "http://media.example.org/gone", false, Judge: true);
        rig.Decide(page, gone);
        rig.Playback.GateRefused(page.Key, VideoAddressKind.NotVideo, page.Address);
        rig.Playback.GateRefused(gone.Key, VideoAddressKind.ErrorAnswer, gone.Address);
        Assert.Equal([VideoAddressKind.NotVideo, VideoAddressKind.ErrorAnswer], rig.Refusals.Select(r => r.Why));
    }

    [Fact]
    public void The_error_answer_message_is_worded_plainly_and_does_not_say_not_a_video()
    {
        string json = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "host", "Viewer.Shell", "Strings", "en.json")));
        var line = json.Split('\n').Single(l => l.Contains("\"media.refused.erroranswer\""));
        Assert.Contains("{0}", line);
        Assert.Contains("error", line, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("did not say that it is a video", line);
        Assert.DoesNotContain("not a video", line, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void The_host_names_the_error_answer_message_for_the_error_answer_kind()
    {
        string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string host = File.ReadAllText(Path.Combine(root, "host", "Viewer.Godot", "Main.MediaVideo.cs"));
        Assert.Contains("VideoAddressKind.ErrorAnswer => \"media.refused.erroranswer\"", host);
        string helper = File.ReadAllText(Path.Combine(root, "host", "Viewer.MediaHelper", "Program.cs"));
        Assert.Contains("GateRefusal.ErrorAnswer => \"erroranswer\"", helper);
    }

    private sealed class Link : IHelperLink
    {
        public static Link? Last;
        public readonly Queue<string> Replies = new();
        public readonly List<string> Sent = [];
        public Link() => Last = this;
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) => Replies.TryDequeue(out line!);
        public bool HasExited => false;
        public void Dispose() { }
    }
}
