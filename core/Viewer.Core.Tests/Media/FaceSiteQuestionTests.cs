// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// Many faces on a few sites: each site is asked about at most once and its answer covers every face on it, the questions come one at a time and the
/// open one is not swapped for another site's, and the "not a video" message is shown at most once for a site (until that face is asked for again).
/// </summary>
public sealed class FaceSiteQuestionTests
{
    private sealed class Asker : IMediaAsker
    {
        public readonly List<(string Site, Action<bool> Answer)> Asked = [];
        public int Cancelled;
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => Asked.Add((site, answered));
        public void Cancel(MediaKind kind) => Cancelled++;
    }

    private sealed class Rig
    {
        public readonly Dictionary<string, string> Settings = [];
        public readonly Asker Asker = new();
        public readonly VideoPlayback Playback;
        public readonly List<(string Key, VideoAddressKind Why, string Address)> Refusals = [];

        public Rig()
        {
            var store = new MediaSiteSettings(k => Settings.GetValueOrDefault(k), (k, v) => Settings[k] = v);
            Playback = new VideoPlayback(new MediaConsent(store, Asker));
            Playback.Refused += (key, why, address) => Refusals.Add((key, why, address));
        }

        public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(IReadOnlyList<VideoWant> wanted) => Playback.Decide(wanted, () => { });
        public IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(params VideoWant[] wanted) => Decide((IReadOnlyList<VideoWant>)wanted);
    }

    private static VideoWant Face(int n, string site) => new($"face:{n}:0", $"http://{site}/page{n}", false, Judge: true);

    /// <summary>Ten faces: five on a.example.org, three on b.example.org, two on c.example.org.</summary>
    private static List<VideoWant> Ten() =>
    [
        Face(1, "a.example.org"), Face(2, "b.example.org"), Face(3, "a.example.org"), Face(4, "c.example.org"), Face(5, "a.example.org"),
        Face(6, "b.example.org"), Face(7, "a.example.org"), Face(8, "c.example.org"), Face(9, "b.example.org"), Face(10, "a.example.org"),
    ];

    [Fact]
    public void Ten_faces_on_three_sites_raise_three_questions_one_at_a_time_and_each_answer_covers_every_face_on_its_site()
    {
        var rig = new Rig();
        var wanted = Ten();
        for (int i = 0; i < 4; i++) Assert.Empty(rig.Decide(wanted));   // asked about once, however often it is planned
        Assert.Equal(["a.example.org"], rig.Asker.Asked.Select(a => a.Site));

        rig.Asker.Asked[0].Answer(true);
        Assert.Equal(5, rig.Decide(wanted).Count);   // all five faces on a, none on another site
        Assert.Equal(["a.example.org", "b.example.org"], rig.Asker.Asked.Select(a => a.Site));   // only now the next question
        for (int i = 0; i < 3; i++) rig.Decide(wanted);
        Assert.Equal(2, rig.Asker.Asked.Count);

        rig.Asker.Asked[1].Answer(false);   // Don't play for b: its three faces never ask again
        Assert.Equal(5, rig.Decide(wanted).Count);
        Assert.Equal(["a.example.org", "b.example.org", "c.example.org"], rig.Asker.Asked.Select(a => a.Site));
        rig.Asker.Asked[2].Answer(true);
        Assert.Equal(7, rig.Decide(wanted).Count);
        for (int i = 0; i < 4; i++) rig.Decide(wanted);
        Assert.Equal(3, rig.Asker.Asked.Count);
        Assert.Equal(0, rig.Asker.Cancelled);
    }

    [Fact]
    public void The_open_question_is_not_swapped_for_another_sites_when_the_order_of_the_faces_changes()
    {
        var rig = new Rig();
        var wanted = Ten();
        rig.Decide(wanted);
        Assert.Equal("a.example.org", Assert.Single(rig.Asker.Asked).Site);
        wanted.Insert(0, Face(11, "c.example.org"));   // another object arrived: a face of another site is now first
        rig.Decide(wanted);
        rig.Decide(wanted);
        Assert.Equal("a.example.org", Assert.Single(rig.Asker.Asked).Site);   // still the same one question, never taken away
        Assert.Equal(0, rig.Asker.Cancelled);
        rig.Asker.Asked[0].Answer(true);
        Assert.Equal(5, rig.Decide(wanted).Count);
    }

    [Fact]
    public void When_the_open_questions_faces_go_the_question_goes_and_another_is_asked()
    {
        var rig = new Rig();
        rig.Decide(Face(1, "a.example.org"), Face(2, "b.example.org"));
        Assert.Equal("a.example.org", Assert.Single(rig.Asker.Asked).Site);
        rig.Decide(Face(2, "b.example.org"));   // the only face on a is gone: its question is not wanted any more
        Assert.Equal(1, rig.Asker.Cancelled);
        Assert.Equal(["a.example.org", "b.example.org"], rig.Asker.Asked.Select(a => a.Site));
    }

    [Fact]
    public void The_not_a_video_message_is_shown_once_for_a_site_whatever_the_number_of_faces_on_it()
    {
        var rig = new Rig();
        var wanted = Ten();
        rig.Decide(wanted);
        rig.Asker.Asked[0].Answer(true);
        var allowed = rig.Decide(wanted);
        foreach (var key in allowed.Keys)
            rig.Playback.GateRefused(key, VideoAddressKind.NotVideo, allowed[key].Address.AbsoluteUri);
        Assert.Single(rig.Refusals);
        Assert.Equal(VideoAddressKind.NotVideo, rig.Refusals[0].Why);
        Assert.Empty(rig.Decide(wanted.Where(w => w.Address.Contains("a.example.org")).ToList()));   // all five stay stopped, none asks again
        Assert.Single(rig.Refusals);
        Assert.Single(rig.Asker.Asked, a => a.Site == "a.example.org");
    }

    [Fact]
    public void Each_site_has_its_own_not_a_video_message()
    {
        var rig = new Rig();
        rig.Playback.Decide(Ten(), () => { });
        rig.Asker.Asked[0].Answer(true);
        rig.Decide(Ten());
        rig.Asker.Asked[1].Answer(true);
        rig.Decide(Ten());
        rig.Asker.Asked[2].Answer(true);
        var allowed = rig.Decide(Ten());
        Assert.Equal(10, allowed.Count);
        foreach (var (key, want) in allowed)
            rig.Playback.GateRefused(key, VideoAddressKind.NotVideo, want.Address.AbsoluteUri);
        Assert.Equal(["a.example.org", "b.example.org", "c.example.org"], rig.Refusals.Select(r => new Uri(r.Address).Host).Order());
    }

    [Fact]
    public void A_face_asked_for_again_shows_the_site_message_again_but_a_face_that_stays_does_not()
    {
        var rig = new Rig();
        var one = Face(1, "a.example.org");
        var two = Face(2, "a.example.org");
        rig.Decide(one, two);
        rig.Asker.Asked[0].Answer(true);
        rig.Decide(one, two);
        rig.Playback.GateRefused(one.Key, VideoAddressKind.NotVideo, one.Address);
        rig.Playback.GateRefused(two.Key, VideoAddressKind.NotVideo, two.Address);
        rig.Decide(one, two);
        Assert.Single(rig.Refusals);
        rig.Decide(two);             // face one's address goes ...
        rig.Decide(one, two);        // ... and is asked for again: it is tried once more
        Assert.Contains(one.Key, rig.Decide(one, two).Keys);
        rig.Playback.GateRefused(one.Key, VideoAddressKind.NotVideo, one.Address);
        Assert.Equal(2, rig.Refusals.Count);
    }

    [Fact]
    public void A_certificate_or_downgrade_refusal_is_still_told_for_each_face()
    {
        var rig = new Rig();
        var one = Face(1, "a.example.org");
        var two = Face(2, "a.example.org");
        rig.Decide(one, two);
        rig.Asker.Asked[0].Answer(true);
        rig.Decide(one, two);
        rig.Playback.GateRefused(one.Key, VideoAddressKind.Certificate, one.Address);
        rig.Playback.GateRefused(two.Key, VideoAddressKind.Downgrade, two.Address);
        Assert.Equal(2, rig.Refusals.Count);
    }

    // ---- the host's start of a video

    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) { line = ""; return false; }
        public bool HasExited => false;
        public void Dispose() { }
    }

    [Fact]
    public void Start_hands_the_helper_the_judging_flag_of_a_face_with_no_ending_and_not_of_a_named_video()
    {
        var rig = new Rig();
        var link = new FakeLink();
        var client = new MediaHelperClient(() => link, () => TimeSpan.Zero);
        var judged = Face(1, "a.example.org");
        var named = new VideoWant("face:2:0", "http://a.example.org/clip.mp4", false);
        rig.Decide(judged, named);
        rig.Asker.Asked[0].Answer(true);
        var allowed = rig.Decide(judged, named);
        Assert.NotNull(client.Open(judged.Key, 16, 16));
        Assert.NotNull(client.Open(named.Key, 16, 16));
        Assert.True(rig.Playback.Start(client, judged.Key, allowed[judged.Key]));
        Assert.StartsWith("playjudged ", link.Sent[^1]);
        Assert.EndsWith(" http://a.example.org/page1", link.Sent[^1]);
        Assert.True(rig.Playback.Start(client, named.Key, allowed[named.Key]));
        Assert.StartsWith("playurl ", link.Sent[^1]);
        Assert.False(rig.Playback.Start(client, "face:9:9", allowed[judged.Key]));   // a surface that is not open: nothing sent
    }

    [Fact]
    public void The_host_starts_every_video_through_Start_and_never_hands_an_address_to_the_helper_itself()
    {
        string host = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot", "Main.MediaSurfaces.cs"));
        Assert.Contains("media.Video?.Start(media.Helper, key, want)", host);
        Assert.DoesNotContain(".PlayUrl(", host);
        foreach (string file in Directory.EnumerateFiles(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot"), "*.cs", SearchOption.AllDirectories))
            if (!file.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}"))
                Assert.DoesNotContain(".PlayUrl(", File.ReadAllText(file));
    }
}
