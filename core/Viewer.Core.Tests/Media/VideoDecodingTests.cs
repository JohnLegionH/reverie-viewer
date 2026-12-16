// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// A fact that needs the built video pack: it is skipped, with the reason stated, when NV_VIDEO_PACK does not name a pack folder
/// (the pack is an optional download, not part of the repository). A variable that is set to something that is not a pack fails the run.
/// </summary>
public sealed class VideoPackFactAttribute : FactAttribute
{
    public const string Variable = "NV_VIDEO_PACK";

    public VideoPackFactAttribute()
    {
        if (Folder is null) Skip = $"needs the video pack: {Variable} is not set (the pack is a separate download, built by tools/build-video-pack.ps1)";
    }

    public static string? Folder
    {
        get
        {
            string? value = Environment.GetEnvironmentVariable(Variable);
            if (string.IsNullOrEmpty(value)) return null;
            if (!Path.IsPathFullyQualified(value) || !File.Exists(Path.Combine(value, "libvlc.dll")))
                throw new InvalidOperationException($"{Variable} is set but is not a video pack folder (no libvlc.dll in it)");
            return value;
        }
    }
}

/// <summary>A theory that needs the video pack, as <see cref="VideoPackFactAttribute"/>.</summary>
public sealed class VideoPackTheoryAttribute : TheoryAttribute
{
    public VideoPackTheoryAttribute()
    {
        if (VideoPackFactAttribute.Folder is null) Skip = $"needs the video pack: {VideoPackFactAttribute.Variable} is not set (the pack is a separate download, built by tools/build-video-pack.ps1)";
    }
}

/// <summary>
/// The helper loads the video pack and decodes the committed test clip (H.264 video, AAC audio), and hands the pictures to a surface the
/// viewer's side reads. Each test starts the real helper program and speaks to it through the client, as the viewer does; the clip is
/// served over http on the loopback address (the pack has no local-file access plugin, and the viewer plays nothing but http).
/// </summary>
public sealed class VideoDecodingTests : IDisposable
{
    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Viewer.MediaHelper.exe" : "Viewer.MediaHelper");
    private static readonly string ClipFile = Path.Combine(TestPaths.RepoRoot, "fixtures", "media", "test-clip.mp4");
    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(60);

    private readonly MediaHelperClient _client = MediaHelperClient.ForProgram(Program)!;
    private readonly List<string> _said = [];
    private readonly object _gate = new();

    private readonly Xunit.Abstractions.ITestOutputHelper _out;

    public VideoDecodingTests(Xunit.Abstractions.ITestOutputHelper output)
    {
        _out = output;
        _client.Said += line =>
        {
            lock (_gate) _said.Add(line);
            output.WriteLine("helper said: " + line);
        };
    }

    private readonly List<HelperUrlTests.ClipServer> _servers = [];

    /// <summary>The address the clip is served at, from a server of this test's own.</summary>
    private Uri ClipAddress()
    {
        var server = new HelperUrlTests.ClipServer(ClipFile);
        _servers.Add(server);
        return server.Address;
    }

    public void Dispose()
    {
        _client.Dispose();
        foreach (var server in _servers) server.Dispose();
    }

    private HelperReply? Reply(Func<HelperReply, bool> match)
    {
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < Cap)
        {
            _client.Poll();
            lock (_gate)
                foreach (var line in _said)
                    if (HelperWire.ParseReply(line) is { } reply && match(reply)) return reply;
            Thread.Sleep(20);
        }
        return null;
    }

    private SharedFrame Surface() => _client.Open("clip", 320, 240) ?? throw new InvalidOperationException("no surface");

    /// <summary>One pixel of a picture the helper wrote (RGBA, top row first).</summary>
    private static (int R, int G, int B, int A) At(byte[] p, int x, int y) => (p[(y * 320 + x) * 4], p[(y * 320 + x) * 4 + 1], p[(y * 320 + x) * 4 + 2], p[(y * 320 + x) * 4 + 3]);

    private static void Near((int R, int G, int B, int A) pixel, (int R, int G, int B) wanted, string where)
    {
        const int Tolerance = 40;   // H.264 keeps one colour per 2 x 2 pixels and rounds
        Assert.True(Math.Abs(pixel.R - wanted.R) <= Tolerance && Math.Abs(pixel.G - wanted.G) <= Tolerance && Math.Abs(pixel.B - wanted.B) <= Tolerance && pixel.A == 255,
            $"{where}: got {pixel}, wanted about {wanted} with alpha 255");
    }

    [VideoPackFact]
    public void TheHelperDecodesTheClipAndHandsItsPicturesToTheSurface()
    {
        var frame = Surface();
        _client.AllowLocal = true;   // served from loopback: the person's switch for their own network is on
        Assert.True(_client.UsePack(VideoPackFactAttribute.Folder!));
        Assert.NotNull(Reply(r => r.Kind == "pack"));
        // pictures the viewer's side sees while it plays, to show that they change
        var seen = new List<byte[]>();
        Assert.True(_client.PlayUrl("clip", ClipAddress(), loop: false));
        HelperReply? ended = null;
        var clock = Stopwatch.StartNew();
        var buffer = new byte[320 * 240 * 4];
        while (ended is null && clock.Elapsed < Cap)
        {
            if (frame.TryRead(buffer) && (seen.Count == 0 || !seen[^1].AsSpan().SequenceEqual(buffer))) seen.Add((byte[])buffer.Clone());
            _client.Poll();
            lock (_gate) ended = _said.Select(HelperWire.ParseReply).FirstOrDefault(r => r is { Kind: "ended" });
            Thread.Sleep(5);
        }
        Assert.NotNull(ended);
        // how many pictures and samples the engine gets out of the two seconds (50 pictures, about 88200 samples) depends on how busy the machine is
        // (49 or 51 pictures, fewer samples when starved): reported, not gated. What is gated is that none is lost on the way to the viewer's side.
        Assert.True(ended.Frames > 0 && ended.Samples > 0, $"the engine decoded nothing: {ended.Frames} pictures, {ended.Samples} samples");
        frame.TryRead(buffer);
        Assert.True(frame.FrameNumber == ended.Frames, $"a picture was lost: the helper wrote {ended.Frames}, the last one the viewer's side holds is number {frame.FrameNumber}");
        _out.WriteLine($"decoded {ended.Frames} pictures and {ended.Samples} samples of the clip's 50 and about 88200");
        Assert.InRange(ended.Rms, 9_000, 12_500);                        // a 440 Hz tone of peak 16000 has level 11314; the AAC start-up is quieter
        Assert.True(seen.Count >= 2, "the surface showed changing pictures while playing");

        Assert.True(frame.TryRead(buffer) || seen.Count > 0);
        var last = frame.TryRead(buffer) ? buffer : seen[^1];
        Near(At(last, 24, 24), (220, 30, 30), "top left is red");
        Near(At(last, 296, 24), (30, 200, 30), "top right is green");
        Near(At(last, 24, 216), (30, 30, 220), "bottom left is blue");
        Near(At(last, 296, 216), (230, 220, 30), "bottom right is yellow");
        // the white square on the middle band is at 6 pixels per picture, so far to the right in the last one
        int run = 0, first = -1;
        for (int x = 0; x < 320; x++)
            if (At(last, x, 120) is { R: > 200, G: > 200, B: > 200 }) { if (first < 0) first = x; run++; }
        Assert.InRange(run, 10, 22);
        Assert.InRange(first, 6 * 40, 6 * 49 + 4);
    }

    [VideoPackFact]
    public void AnAddressWithNothingBehindItIsAnErrorAndTheHelperGoesOn()
    {
        Surface();
        _client.AllowLocal = true;   // served from loopback: the person's switch for their own network is on
        Assert.True(_client.UsePack(VideoPackFactAttribute.Folder!));
        Assert.NotNull(Reply(r => r.Kind == "pack"));
        var gone = new HelperUrlTests.ClipServer(ClipFile);
        var nothing = gone.Address;
        gone.Dispose();   // its port is free again: nothing answers there
        Assert.True(_client.PlayUrl("clip", nothing, loop: false));
        var error = Reply(r => r.Kind == "error" && r.Id == 1);
        Assert.NotNull(error);
        Assert.False(string.IsNullOrEmpty(error.Detail));
        Assert.True(_client.Running);
        // and it still plays the real clip afterwards
        Assert.True(_client.PlayUrl("clip", ClipAddress(), loop: false));
        Assert.NotNull(Reply(r => r.Kind == "ended"));
    }

    [VideoPackFact]
    public void AVideoPlayingFromTheOwnNetworkStopsWhenTheSwitchIsTurnedOff()
    {
        var frame = Surface();
        var told = new List<Viewer.Core.Media.Video.VideoAddressKind>();
        _client.Refused += (_, why, _) => told.Add(why);
        _client.AllowLocal = true;   // served from loopback: the person's switch for their own network is on
        Assert.True(_client.UsePack(VideoPackFactAttribute.Folder!));
        Assert.NotNull(Reply(r => r.Kind == "pack"));
        Assert.True(_client.PlayUrl("clip", ClipAddress(), loop: true));
        var picture = new byte[320 * 240 * 4];
        var clock = Stopwatch.StartNew();
        while (frame.FrameNumber < 5 && clock.Elapsed < Cap)
        {
            frame.TryRead(picture);
            _client.Poll();
            Thread.Sleep(20);
        }
        Assert.True(frame.FrameNumber >= 5, "the clip did not start playing");
        Assert.Empty(told);
        _client.AllowLocal = false;
        clock.Restart();
        while (told.Count == 0 && clock.Elapsed < TimeSpan.FromSeconds(20))
        {
            _client.Poll();
            Thread.Sleep(20);
        }
        Assert.Equal([Viewer.Core.Media.Video.VideoAddressKind.LocalStopped], told);
        // and no further picture comes; proving that something does not happen: a real wait
        Thread.Sleep(500);
        frame.TryRead(picture);
        long stoppedAt = frame.FrameNumber;
        Thread.Sleep(2000);
        frame.TryRead(picture);
        Assert.Equal(stoppedAt, frame.FrameNumber);
    }

    [VideoPackFact]
    public void NamingThePackAgainWhileAVideoIsPlayingStopsThatVideoAndTheHelperPlaysTheNextOne()
    {
        Surface();
        _client.AllowLocal = true;   // served from loopback: the person's switch for their own network is on
        Assert.True(_client.UsePack(VideoPackFactAttribute.Folder!));
        Assert.NotNull(Reply(r => r.Kind == "pack"));
        Assert.True(_client.PlayUrl("clip", ClipAddress(), loop: false));
        Assert.NotNull(Reply(r => r.Kind == "playing"));
        _client.AllowLocal = true;   // served from loopback: the person's switch for their own network is on
        Assert.True(_client.UsePack(VideoPackFactAttribute.Folder!));   // the engine is replaced under a playing file
        Assert.NotNull(Reply(r => r.Kind == "pack" && _said.Count(l => l == "pack loaded") == 2));
        Assert.True(_client.Running);
        Assert.True(_client.PlayUrl("clip", ClipAddress(), loop: false));
        // the answer that counts is one said after the second file started (the first may have ended before the engine was replaced, or been stopped by it)
        Assert.NotNull(Reply(r => r.Kind == "playing" && _said.Count(l => l.StartsWith("playing ", StringComparison.Ordinal)) == 2));
        var ended = Reply(r => r.Kind == "ended" && _said.FindLastIndex(l => l.StartsWith("ended ", StringComparison.Ordinal)) > _said.FindLastIndex(l => l.StartsWith("playing ", StringComparison.Ordinal)));
        Assert.NotNull(ended);
        Assert.True(ended.Frames > 0, "the second play drew pictures");
        _out.WriteLine($"decoded {ended.Frames} pictures of the clip's 50");
    }

    [Fact]
    public void PlayingBeforeAPackIsLoadedIsAnErrorThatNamesThePack()
    {
        Surface();
        Assert.True(_client.PlayUrl("clip", ClipAddress(), loop: false));
        var error = Reply(r => r.Kind == "error" && r.Id == 1);
        Assert.NotNull(error);
        Assert.Contains("pack", error.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.True(_client.Running);
    }

    [Fact]
    public void AFolderThatIsNotAPackIsRefused()
    {
        Surface();
        Assert.True(_client.UsePack(AppContext.BaseDirectory));   // has no libvlc.dll
        var error = Reply(r => r.Kind == "error" && r.Id == 0);
        Assert.NotNull(error);
        Assert.Contains("libvlc", error.Detail, StringComparison.OrdinalIgnoreCase);
        Assert.True(_client.Running);
    }
}
