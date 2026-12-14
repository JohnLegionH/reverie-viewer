// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// A face with media waits for the person's click (as the official viewer documents); auto-play is a setting, off by default, and only
/// for a face whose own Auto Play flag is set. A face nobody started raises no question, makes no request and plays nothing.
/// </summary>
public sealed class FaceClickPlayTests
{
    private sealed class Asker : IMediaAsker
    {
        public readonly List<(string Site, Action<bool> Answer)> Asked = [];
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => Asked.Add((site, answered));
        public void Cancel(MediaKind kind) { }
    }

    private static readonly Guid Parcel = Guid.Empty;

    private static (Guid Id, IReadOnlyList<FaceMediaEntry> Faces) Prim(int n, string url, bool autoPlay = false, int faces = 1) =>
        (new Guid(n, 0, 0, [0, 0, 0, 0, 0, 0, 0, 1]), Enumerable.Range(0, faces).Select(f => new FaceMediaEntry(f, url, url, AutoPlay: autoPlay)).ToList());

    /// <summary>Ten faces on three sites, none with the flag.</summary>
    private static List<(Guid, IReadOnlyList<FaceMediaEntry>)> Ten(bool autoPlay = false) =>
        Enumerable.Range(1, 10).Select(n => Prim(n, $"http://{"abc"[n % 3]}.example.org/clip{n}.mp4", autoPlay)).ToList();

    private static IReadOnlyList<string> Plan(IEnumerable<(Guid, IReadOnlyList<FaceMediaEntry>)> objects, FaceStarts starts) =>
        MediaSurfacePlan.Wanted(ParcelMediaInfo.None, objects.Select(o => (o.Item1, o.Item2)), null, starts);

    private static string Key((Guid, IReadOnlyList<FaceMediaEntry>) o, int face = 0) => MediaSurfacePlan.FaceKey(o.Item1, face);

    private static (VideoPlayback Playback, Asker Asker) Playback()
    {
        var settings = new Dictionary<string, string>();
        var asker = new Asker();
        return (new VideoPlayback(new MediaConsent(new MediaSiteSettings(k => settings.GetValueOrDefault(k), (k, v) => settings[k] = v), asker)), asker);
    }

    private static IReadOnlyDictionary<string, (Uri Address, bool Loop)> Decide(VideoPlayback playback, IReadOnlyList<(Guid, IReadOnlyList<FaceMediaEntry>)> objects, IReadOnlyList<string> plan) =>
        playback.Decide(VideoWants.For(ParcelMediaInfo.None, objects.Select(o => (o.Item1, o.Item2)), plan), () => { });

    [Fact]
    public void Ten_faces_nobody_started_are_not_planned_so_nothing_is_asked_or_played()
    {
        var starts = new FaceStarts();
        var objects = Ten(autoPlay: true);   // even with the face's own flag set: the setting is off
        var plan = Plan(objects, starts);
        Assert.Empty(plan);
        var (playback, asker) = Playback();
        for (int i = 0; i < 3; i++)
            Assert.Empty(Decide(playback, objects, plan));
        Assert.Empty(asker.Asked);
        Assert.False(playback.Waiting);
    }

    [Fact]
    public void One_click_starts_that_face_and_its_site_is_asked_about_before_it_plays()
    {
        var starts = new FaceStarts();
        var objects = Ten();
        Assert.Equal(FaceClick.Started, starts.Click(Key(objects[2]), playing: false, active: 0));
        var plan = Plan(objects, starts);
        Assert.Equal([Key(objects[2])], plan);
        var (playback, asker) = Playback();
        Assert.Empty(Decide(playback, objects, plan));   // nothing plays before the answer
        Assert.Single(asker.Asked);
        asker.Asked[0].Answer(true);
        Assert.Equal([Key(objects[2])], Decide(playback, objects, plan).Keys);
        Assert.Single(asker.Asked);
    }

    [Fact]
    public void A_click_on_a_playing_face_stops_it_and_a_second_click_starts_it_again()
    {
        var starts = new FaceStarts();
        var objects = Ten();
        string key = Key(objects[0]);
        starts.Click(key, false, 0);
        Assert.Equal(FaceClick.Stopped, starts.Click(key, playing: Plan(objects, starts).Contains(key), active: 1));
        Assert.Empty(Plan(objects, starts));
        Assert.Equal(FaceClick.Started, starts.Click(key, false, 0));
        Assert.Equal([key], Plan(objects, starts));
    }

    [Fact]
    public void A_click_beyond_the_cap_changes_nothing_and_says_so()
    {
        var starts = new FaceStarts();
        var objects = Ten();
        for (int i = 0; i < MediaSurfacePlan.MaxFaces; i++)
            Assert.Equal(FaceClick.Started, starts.Click(Key(objects[i]), false, i));
        Assert.Equal(FaceClick.Full, starts.Click(Key(objects[5]), false, MediaSurfacePlan.MaxFaces));
        Assert.Equal(MediaSurfacePlan.MaxFaces, Plan(objects, starts).Count);
        Assert.DoesNotContain(Key(objects[5]), Plan(objects, starts));
        // stopping one makes room for the next
        starts.Click(Key(objects[0]), true, MediaSurfacePlan.MaxFaces);
        Assert.Equal(FaceClick.Started, starts.Click(Key(objects[5]), false, MediaSurfacePlan.MaxFaces - 1));
        Assert.Contains(Key(objects[5]), Plan(objects, starts));
    }

    [Fact]
    public void A_face_beyond_the_first_four_in_the_list_can_be_started_by_a_click()
    {
        var starts = new FaceStarts();
        var objects = Ten();
        starts.Click(Key(objects[9]), false, 0);
        Assert.Equal([Key(objects[9])], Plan(objects, starts));
    }

    [Fact]
    public void Auto_play_starts_only_faces_whose_own_flag_is_set_and_only_while_the_setting_is_on()
    {
        var objects = new List<(Guid, IReadOnlyList<FaceMediaEntry>)> { Prim(1, "http://a.example.org/x.mp4", autoPlay: true), Prim(2, "http://a.example.org/y.mp4", autoPlay: false) };
        var starts = new FaceStarts { AutoPlay = false };
        Assert.Empty(Plan(objects, starts));
        starts.AutoPlay = true;
        Assert.Equal([Key(objects[0])], Plan(objects, starts));
        var (playback, asker) = Playback();
        Assert.Empty(Decide(playback, objects, Plan(objects, starts)));   // still after the site question
        Assert.Single(asker.Asked);
        asker.Asked[0].Answer(true);
        Assert.Equal([Key(objects[0])], Decide(playback, objects, Plan(objects, starts)).Keys);
        starts.AutoPlay = false;
        Assert.Empty(Plan(objects, starts));
    }

    [Fact]
    public void A_face_the_person_stopped_stays_stopped_under_auto_play_until_it_is_clicked_again()
    {
        var objects = new List<(Guid, IReadOnlyList<FaceMediaEntry>)> { Prim(1, "http://a.example.org/x.mp4", autoPlay: true) };
        var starts = new FaceStarts { AutoPlay = true };
        string key = Key(objects[0]);
        Assert.Equal([key], Plan(objects, starts));
        Assert.Equal(FaceClick.Stopped, starts.Click(key, true, 1));
        Assert.Empty(Plan(objects, starts));
        Assert.Equal(FaceClick.Started, starts.Click(key, false, 0));
        Assert.Equal([key], Plan(objects, starts));
    }

    [Fact]
    public void Faces_the_person_started_come_before_auto_played_ones_when_more_are_wanted_than_may_play()
    {
        var objects = Enumerable.Range(1, 6).Select(n => Prim(n, $"http://a.example.org/{n}.mp4", autoPlay: true)).ToList();
        var starts = new FaceStarts { AutoPlay = true };
        starts.Click(Key(objects[5]), false, 0);
        var plan = Plan(objects, starts);
        Assert.Equal(MediaSurfacePlan.MaxFaces, plan.Count);
        Assert.Equal(Key(objects[5]), plan[0]);
    }

    [Fact]
    public void A_face_that_is_gone_and_comes_back_waits_for_a_click_again()
    {
        var objects = Ten();
        var starts = new FaceStarts();
        starts.Click(Key(objects[0]), false, 0);
        starts.Forget(objects.Skip(1).Select(o => Key(o)).ToHashSet());   // its object left
        Assert.Empty(Plan(objects, starts));
    }

    [Fact]
    public void The_parcels_media_is_not_changed_by_the_setting_or_by_clicks()
    {
        var parcel = new ParcelMediaInfo(Url: "http://a.example.org/p.mp4", TextureId: Guid.NewGuid(), Type: "video/mp4");
        foreach (bool auto in new[] { false, true })
            Assert.Equal([MediaSurfacePlan.ParcelKey], MediaSurfacePlan.Wanted(parcel, [], null, new FaceStarts { AutoPlay = auto }));
    }
}

/// <summary>The setting "Allow media to auto-play": a Preferences switch on the Sound page, off by default.</summary>
public sealed class MediaAutoPlaySettingTests
{
    [Fact]
    public void The_setting_is_off_by_default_and_is_a_live_switch_on_the_sound_page()
    {
        Assert.False(Viewer.Shell.Sound.AudioLevels.MediaAutoPlay.Default);
        Assert.Equal("audio_media_autoplay", Viewer.Shell.Sound.AudioLevels.MediaAutoPlay.Key);
        var def = Assert.Single(Viewer.Shell.PreferenceCatalog.OfPage(Viewer.Shell.PrefPage.Sound), d => d.Key == "audio_media_autoplay");
        Assert.Equal(Viewer.Shell.PrefKind.Switch, def.Kind);
        Assert.Contains(Viewer.Shell.Sound.AudioLevels.MediaAutoPlay.Key, Viewer.Shell.Sound.AudioLevels.Keys);
    }

    [Fact]
    public void The_setting_has_its_label_in_the_strings()
    {
        string json = File.ReadAllText(Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "host", "Viewer.Shell", "Strings", "en.json")));
        Assert.Contains("\"prefs.s.audio_media_autoplay\": \"Allow media to auto-play\"", json);
    }
}

public sealed class FacePlayableTests
{
    private static (Guid, IReadOnlyList<FaceMediaEntry>) Prim(Guid id, params FaceMediaEntry[] faces) => (id, faces);

    [Fact]
    public void A_face_with_a_playable_address_has_a_key_and_a_page_a_picture_or_an_empty_address_has_none()
    {
        var id = Guid.NewGuid();
        var objects = new[]
        {
            Prim(id, new FaceMediaEntry(0, "http://a.example.org/clip.mp4", ""), new FaceMediaEntry(1, "http://a.example.org/stream", ""), new FaceMediaEntry(2, "http://a.example.org/index.html", ""),
                new FaceMediaEntry(3, "http://a.example.org/pic.png", ""), new FaceMediaEntry(4, "", ""), new FaceMediaEntry(5, "", "http://a.example.org/home.webm")),
        };
        Assert.Equal(MediaSurfacePlan.FaceKey(id, 0), VideoWants.PlayableFaceKey(objects, id, 0));
        Assert.Equal(MediaSurfacePlan.FaceKey(id, 1), VideoWants.PlayableFaceKey(objects, id, 1));
        Assert.Null(VideoWants.PlayableFaceKey(objects, id, 2));
        Assert.Null(VideoWants.PlayableFaceKey(objects, id, 3));
        Assert.Null(VideoWants.PlayableFaceKey(objects, id, 4));
        Assert.Equal(MediaSurfacePlan.FaceKey(id, 5), VideoWants.PlayableFaceKey(objects, id, 5));
        Assert.Null(VideoWants.PlayableFaceKey(objects, id, 9));
        Assert.Null(VideoWants.PlayableFaceKey(objects, Guid.NewGuid(), 0));
    }
}
