// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Text.RegularExpressions;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Viewer.Core.Media.Video;
using Viewer.Shell.Sound;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// With no video pack, or with media switched off, video costs nothing: no helper process, no engine, no allocation in a frame, no
/// control in the top bar and no sound player. The parts a unit test can reach are measured; the parts that are Godot nodes are shown by the
/// source, since they are made in one place only, behind the same test.
/// </summary>
public sealed class VideoOffCostsNothingTests
{
    private sealed class NoAsker : IMediaAsker
    {
        public int Asked;
        public void Ask(MediaKind kind, string site, Uri url, Action<bool> answered) => Asked++;
        public void Cancel(MediaKind kind) { }
    }

    private static string Source(params string[] parts) => File.ReadAllText(Path.Combine([TestPaths.RepoRoot, .. parts]));

    [Fact]
    public void With_no_helper_program_there_is_no_client_and_no_process()
    {
        Assert.Null(MediaHelperClient.ForProgram(null));
        Assert.Null(MediaHelperClient.ForProgram(""));
        // a client that exists but has no surface starts nothing
        int started = 0;
        using var client = new MediaHelperClient(() => { started++; throw new InvalidOperationException("must not start"); }, () => TimeSpan.Zero);
        client.Poll();
        client.Show([], 256);
        Assert.Equal(0, started);
        Assert.False(client.Running);
    }

    [Fact]
    public void A_frame_with_the_switch_off_or_nothing_wanted_or_no_sound_allocates_nothing()
    {
        var asker = new NoAsker();
        var store = new MediaSiteSettings(_ => null, (_, _) => { });
        var off = new VideoPlayback(new MediaConsent(store, asker)) { On = false };
        var empty = new VideoPlayback(new MediaConsent(store, asker));
        var mixer = new MediaSoundMixer();
        VideoWant[] wanted = [new("parcel", "http://media.example.org/clip.mp4", false)];
        Action changed = () => { };
        var into = new float[512];
        int wrong = 0;
        void Frame()
        {
            off.Decide(wanted, changed);
            empty.Decide([], changed);
            if (mixer.Mix(into, 1f) != 0) wrong++;
            if (mixer.HasSound) wrong++;
        }
        for (int i = 0; i < 100; i++) Frame();   // warm up: the first calls compile and fill caches
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 1000; i++) Frame();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
        Assert.Equal(0, asker.Asked);   // and nothing was asked of the person
        Assert.Equal(0, wrong);
    }

    [Fact]
    public void The_viewer_makes_the_video_parts_only_behind_a_video_pack()
    {
        string surfaces = Source("host", "Viewer.Godot", "Main.MediaSurfaces.cs");
        string video = Source("host", "Viewer.Godot", "Main.MediaVideo.cs");
        string topBar = Source("host", "Viewer.Godot", "Reverie", "TopBar.cs");

        // a frame with no helper: one test of a field, then back
        Assert.Matches(new Regex(@"UpdateMediaSurfaces\(ViewerSession\? session\)\s*\{\s*if \(!_mediaHelperLooked\)\s*LookForMediaHelper\(\);\s*if \(_media is not \{ \} media\)\s*return;"), surfaces);
        // the video's frame work runs only when a video pack made the decision's holder
        Assert.Matches(new Regex(@"if \(media\.Video is not null\)\s*UpdateMediaVideo\("), surfaces);
        Assert.Single(Regex.Matches(surfaces, @"UpdateMediaVideo\("));
        // the holder is made only when a pack folder is named; a build with no automation names one only from the pack store, which exists only
        // when the viewer's built-in list names a pack for this system (it names the video pack for Windows x64: EmbeddedPackManifestTests)
        Assert.Matches(new Regex(@"if \(media\.Video is not null \|\| VideoPackFolder\(\) is not \{ \} pack"), surfaces);
        Assert.Matches(new Regex(@"#else[^#]*return _packStore is \{ \} store && store\.State\(""video"", _packManifest\) == PackState\.Ready \? store\.Find\(""video""\)\?\.Folder : null;\s*#endif"), surfaces);
        // the sound player and its generator are made on the first sound, never before
        Assert.Matches(new Regex(@"if \(_mediaPlayer is null\)\s*\{\s*if \(!_mediaMixer\.HasSound\)\s*return;\s*_mediaPlayer = new AudioStreamPlayer"), video);
        Assert.Single(Regex.Matches(video, @"new AudioStreamPlayer"));
        // the question and the refusal box are made when first shown
        // (the two builders are shared with the render scenes; the viewer calls each one only when its box is first shown)
        Assert.Matches(new Regex(@"if \(_mediaAsk is null\)\s*\{\s*_mediaAsk = BuildMediaAsk\(strings\);"), video);
        Assert.Matches(new Regex(@"if \(_mediaRefusal is null\)\s*\{\s*_mediaRefusal = BuildMediaRefusal\(strings\);"), video);
        Assert.Equal(2, Regex.Matches(video, @"new ConfirmationDialog|BuildMedia(Ask|Refusal)\(Viewer\.Shell\.StringTable strings\)\s*=> new\(\)").Count);   // the question and the one-button refusal notice, each made in its own builder

        // the top bar's media control is made the first time it is to be shown, and in no other place: no entry and no node before that
        Assert.Single(Regex.Matches(topBar, @"new RvMusicControl\(_strings, ""media"""));
        int show = topBar.IndexOf("public void ShowMedia(bool shown)", StringComparison.Ordinal);
        int made = topBar.IndexOf("new RvMusicControl(_strings, \"media\"", StringComparison.Ordinal);
        int next = topBar.IndexOf("public void SetTime", StringComparison.Ordinal);
        Assert.InRange(made, show + 1, next);
        Assert.Matches(new Regex(@"if \(Media is null\)\s*\{\s*if \(!shown\)\s*return;"), topBar);
        // and no menu file knows about it
        foreach (var menu in Directory.GetFiles(Path.Combine(TestPaths.RepoRoot, "host", "Viewer.Godot"), "*Menu*.cs", SearchOption.AllDirectories))
            Assert.DoesNotContain("MediaVideo", File.ReadAllText(menu));
    }
}
