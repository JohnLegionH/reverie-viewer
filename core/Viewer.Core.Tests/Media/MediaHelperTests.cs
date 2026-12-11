// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Generic;
using System.Diagnostics;
using Viewer.Core.Media;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The media helper: its messages, its shared picture, when the process runs and how it ends.</summary>
public sealed class MediaHelperTests
{
    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Viewer.MediaHelper.exe" : "Viewer.MediaHelper");
    private static readonly TimeSpan Cap = TimeSpan.FromSeconds(30);

    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public readonly Queue<string> Replies = new();
        public bool Exited, Disposed;
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) => Replies.TryDequeue(out line!);
        public bool HasExited => Exited;
        public void Dispose() => Disposed = true;
    }

    private sealed class Rig
    {
        public readonly List<FakeLink> Links = [];
        public TimeSpan Now;
        public readonly MediaHelperClient Client;
        public Rig() => Client = new MediaHelperClient(() => { Links.Add(new FakeLink()); return Links[^1]; }, () => Now);
    }

    private static void Until(Func<bool> done, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!done())
        {
            Assert.True(clock.Elapsed < Cap, "timed out: " + what);
            Thread.Sleep(15);
        }
    }

    private static bool Gone(int pid)
    {
        try { using var p = Process.GetProcessById(pid); return p.HasExited; }
        catch (ArgumentException) { return true; }
    }

    [Fact]
    public void CommandsCrossTheWireUnchanged()
    {
        foreach (var command in new[] { new HelperCommand("open", 3, 256, 128, "map-name"), new HelperCommand("close", 3), new HelperCommand("quit") })
            Assert.Equal(command, HelperWire.Parse(HelperWire.Format(command)));
    }

    [Fact]
    public void OnlyWellFormedCommandsAreRead()
    {
        Assert.NotNull(HelperWire.Parse("open 1 1024 1024 m"));
        foreach (var line in new[] { "", "open", "open 1 0 4 m", "open 1 4 1025 m", "open x 4 4 m", "close", "run 1", "open 1 4 4" })
            Assert.Null(HelperWire.Parse(line));
    }

    [Fact]
    public void APictureWrittenIsReadOnceByTheOtherSide()
    {
        using var made = SharedFrame.Create(8, 4);
        using var other = SharedFrame.Open(made.Name);
        Assert.Equal((8, 4), (other.Width, other.Height));
        var drawn = new byte[8 * 4 * 4];
        TestPattern.Fill(drawn, 8, 4, 1);
        var read = new byte[drawn.Length];
        Assert.False(made.TryRead(read));   // nothing drawn yet
        other.Write(drawn, 7);
        Assert.True(made.TryRead(read));
        Assert.Equal(drawn, read);
        Assert.Equal(7, made.FrameNumber);
        Assert.False(made.TryRead(read));   // the same picture again
    }

    [Fact]
    public void APictureBeingWrittenIsNotRead()
    {
        using var made = SharedFrame.Create(4, 4);
        made.Write(new byte[64], 1);
        made.TearForTest();
        Assert.False(made.TryRead(new byte[64]));
    }

    [Fact]
    public void TheTestPatternHasFourQuartersAndABarThatMoves()
    {
        var first = new byte[64 * 64 * 4];
        var later = new byte[64 * 64 * 4];
        TestPattern.Fill(first, 64, 64, 0);
        TestPattern.Fill(later, 64, 64, 5);
        static (byte, byte, byte, byte) At(byte[] p, int x, int y) => (p[(y * 64 + x) * 4], p[(y * 64 + x) * 4 + 1], p[(y * 64 + x) * 4 + 2], p[(y * 64 + x) * 4 + 3]);
        Assert.Equal((200, 40, 40, 255), At(first, 16, 16));
        Assert.Equal((40, 180, 40, 255), At(first, 48, 16));
        Assert.Equal((40, 60, 200, 255), At(first, 16, 48));
        Assert.Equal((220, 200, 40, 255), At(first, 48, 48));
        Assert.Equal((255, 255, 255, 255), At(first, 0, 10));
        Assert.Equal((255, 255, 255, 255), At(later, 20, 10));
        Assert.NotEqual((255, 255, 255, 255), At(later, 0, 10));
    }

    [Fact]
    public void WithNoProgramThereIsNoClientAndNothingRuns()
    {
        Assert.Null(MediaHelperClient.ForProgram(null));
        Assert.Null(MediaHelperClient.ForProgram(""));
        Assert.Null(MediaHelperClient.ForProgram(Path.Combine(AppContext.BaseDirectory, "no-such-helper")));
        Assert.Null(MediaHelperClient.ForProgram("relative-helper"));
        using var present = MediaHelperClient.ForProgram(Program);
        Assert.NotNull(present);
        present.Poll();
        Assert.False(present.Running);   // a program alone starts nothing: only a surface does
    }

    [Fact]
    public void TheHelperStartsWithTheFirstSurfaceAndQuitsWithTheLast()
    {
        var rig = new Rig();
        rig.Client.Poll();
        Assert.Empty(rig.Links);
        Assert.NotNull(rig.Client.Open("a", 4, 4));
        Assert.NotNull(rig.Client.Open("b", 4, 4));
        var link = Assert.Single(rig.Links);
        rig.Client.Close("a");
        Assert.DoesNotContain("quit", link.Sent);
        rig.Client.Close("b");
        Assert.Equal("quit", link.Sent[^1]);
        link.Exited = true;
        rig.Client.Poll();
        Assert.True(link.Disposed);
        Assert.False(rig.Client.Running);
    }

    [Fact]
    public void AHelperThatDoesNotQuitIsEndedAfterTheLimit()
    {
        var rig = new Rig();
        Assert.NotNull(rig.Client.Open("a", 4, 4));
        var link = Assert.Single(rig.Links);
        rig.Client.Close("a");
        rig.Now = MediaHelperClient.ExitLimit - TimeSpan.FromMilliseconds(1);
        rig.Client.Poll();
        Assert.False(link.Disposed);
        rig.Now = MediaHelperClient.ExitLimit;
        rig.Client.Poll();
        Assert.True(link.Disposed);
    }

    [Fact]
    public void AHelperThatDiesLosesItsSurfacesAndIsNotRestartedForEver()
    {
        var rig = new Rig();
        for (int i = 0; i < MediaHelperClient.MaxFailures; i++)
        {
            Assert.NotNull(rig.Client.Open("a", 4, 4));
            rig.Links[^1].Exited = true;
            rig.Client.Poll();
            Assert.Empty(rig.Client.Keys);
        }
        Assert.Null(rig.Client.Open("a", 4, 4));
        Assert.Equal(MediaHelperClient.MaxFailures, rig.Links.Count);
    }

    [Fact]
    public void TheSurfacesAreTheParcelsMediaAndFourFacesAtMost()
    {
        var texture = Guid.NewGuid();
        var thing = Guid.NewGuid();
        IReadOnlyList<FaceMediaEntry> faces = [.. Enumerable.Range(0, 6).Select(f => new FaceMediaEntry(f, "http://media.example.org/", ""))];
        var none = new List<(Guid, IReadOnlyList<FaceMediaEntry>)>();
        Assert.Empty(MediaSurfacePlan.Wanted(ParcelMediaInfo.None, none));
        var video = new ParcelMediaInfo("http://media.example.org/a.mp4", texture, Type: "video/mp4");
        Assert.Equal([MediaSurfacePlan.ParcelKey], MediaSurfacePlan.Wanted(video, none));
        Assert.Empty(MediaSurfacePlan.Wanted(video with { Type = "none/none" }, none));
        Assert.Empty(MediaSurfacePlan.Wanted(video with { TextureId = Guid.Empty }, none));
        var wanted = MediaSurfacePlan.Wanted(video, [(thing, faces)]);
        Assert.Equal(1 + MediaSurfacePlan.MaxFaces, wanted.Count);
        Assert.Contains(MediaSurfacePlan.FaceKey(thing, 0), wanted);
    }

    [Fact]
    public void TheRealHelperDrawsAMovingPatternAndExitsWithItsLastSurface()
    {
        using var client = MediaHelperClient.ForProgram(Program);
        Assert.NotNull(client);
        var frame = client.Open("a", 64, 64);
        Assert.NotNull(frame);
        int pid = client.ProcessId;
        var pixels = new byte[64 * 64 * 4];
        Until(() => { client.Poll(); return frame.TryRead(pixels); }, "a first picture");
        long first = frame.FrameNumber;
        var expected = new byte[pixels.Length];
        TestPattern.Fill(expected, 64, 64, first);
        Assert.Equal(expected, pixels);
        Until(() => frame.TryRead(pixels) && frame.FrameNumber > first + 3, "later pictures");
        client.Close("a");
        Until(() => Gone(pid), "the helper exiting by itself");   // not polled meanwhile, so the client has not ended it
        client.Poll();
        Assert.False(client.Running);
    }

    [Fact]
    public void AKilledHelperIsSeenByTheViewer()
    {
        using var client = MediaHelperClient.ForProgram(Program);
        Assert.NotNull(client);
        Assert.NotNull(client.Open("a", 16, 16));
        using (var helper = Process.GetProcessById(client.ProcessId)) helper.Kill();
        Until(() => { client.Poll(); return client.Keys.Count == 0; }, "the surface being dropped");
        Assert.False(client.Running);
    }

    [Fact]
    public void TheHelperExitsWhenTheViewersEndOfThePipeCloses()
    {
        // what the operating system does to the pipe when the viewer dies
        var info = new ProcessStartInfo(Program) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true };
        using var helper = Process.Start(info);
        Assert.NotNull(helper);
        helper.StandardInput.Close();
        bool ended = helper.WaitForExit(Cap);
        if (!ended) helper.Kill();
        Assert.True(ended);
    }

    [Fact]
    public void WithMediaSwitchedOffNoHelperIsLeftAndNoneStarts()
    {
        using var client = MediaHelperClient.ForProgram(Program);
        Assert.NotNull(client);
        Assert.NotNull(client.Open("a", 16, 16));
        int pid = client.ProcessId;
        client.On = false;
        Assert.Empty(client.Keys);
        Until(() => Gone(pid), "the helper exiting by itself after the switch");
        Assert.Null(client.Open("a", 16, 16));
        Assert.False(client.Running);
        client.On = true;
        Assert.NotNull(client.Open("a", 16, 16));
    }

    [Fact]
    public void ShowingAnotherSetKeepsTheOneHelperAndSaysWhetherAnythingChanged()
    {
        var rig = new Rig();
        Assert.True(rig.Client.Show(["a", "b"], 4));
        Assert.False(rig.Client.Show(["b", "a"], 4));
        Assert.True(rig.Client.Show(["c"], 4));
        Assert.Equal(["c"], rig.Client.Keys);
        var link = Assert.Single(rig.Links);
        Assert.DoesNotContain("quit", link.Sent);
        Assert.True(rig.Client.Show([], 4));
        Assert.Equal("quit", link.Sent[^1]);
    }

    [Fact]
    public void WhenSharedMemoryCannotBeMadeNothingIsThrownAndNoHelperIsStarted()
    {
        var rig = new Rig();
        rig.Client.MakeFrame = (_, _) => throw new UnauthorizedAccessException();
        Assert.Null(rig.Client.Open("a", 4, 4));
        Assert.Empty(rig.Links);
        Assert.False(rig.Client.Running);
    }

    [Fact]
    public void AFaceOfAnObjectThatIsGoneGetsNoSurface()
    {
        Guid here = Guid.NewGuid(), gone = Guid.NewGuid();
        IReadOnlyList<FaceMediaEntry> face = [new FaceMediaEntry(0, "http://media.example.org/", "")];
        var wanted = MediaSurfacePlan.Wanted(ParcelMediaInfo.None, [(gone, face), (here, face)], id => id == here);
        Assert.Equal([MediaSurfacePlan.FaceKey(here, 0)], wanted);
    }

    [Fact]
    public void QuittingTheViewerLeavesNoHelper()
    {
        var client = MediaHelperClient.ForProgram(Program);
        Assert.NotNull(client);
        Assert.NotNull(client.Open("a", 16, 16));
        int pid = client.ProcessId;
        client.Dispose();
        Until(() => Gone(pid), "the helper ending with the viewer");
    }

    /// <summary>With no helper (no pack) the viewer holds no media object, adds no menu entry and does no per-frame media work.</summary>
    [Fact]
    public void WithNoHelperNothingOfMediaIsHeld()
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var none = MediaHelperClient.ForProgram(null);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Null(none);
        Assert.Equal(0, allocated);

        string host = Source("host", "Viewer.Godot", "Main.MediaSurfaces.cs");
        // nothing made for each viewer window until a helper exists: no field of Main starts with an object
        Assert.DoesNotMatch(@"(?m)^    private [^\r\n]*\s=\s+new\b", host);
        Assert.Matches(@"if \(_media is not \{ \} media\)\s+return;", host);
        Assert.DoesNotMatch("Menu|AddItem|AddChild", host);
        Assert.DoesNotMatch(@"_liveMaterials = new", Source("host", "Viewer.Godot", "Presentation", "PrimLayer.cs"));
    }

    private static string Source(params string[] parts)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "Viewer.sln"))) folder = folder.Parent;
        Assert.NotNull(folder);
        return File.ReadAllText(Path.Combine([folder.FullName, .. parts]));
    }

    [Fact]
    public void AHungHelperIsEndedWhenItsJobCloses()
    {
        if (!OperatingSystem.IsWindows()) return;   // Linux ends it by the parent-death signal, which needs the parent to die
        var link = HelperProcessLink.Start(Program, "--ignore-input-end");
        int pid = link.ProcessId;
        Assert.True(pid > 0, "no helper process was started");
        Assert.False(Gone(pid));
        link.CloseJobForTest();
        Until(() => Gone(pid), "the job ending the helper");
        link.Dispose();
    }
}
