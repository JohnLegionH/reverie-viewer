// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// The helper's "pack" and "play" lines, how the client sends them, and the committed test clip. None of these needs the video pack;
/// the tests that decode the clip with it are in <see cref="VideoDecodingTests"/>.
/// </summary>
public sealed class HelperPlayTests
{
    // full paths that exist nowhere: the lines are only sent to a stand-in link
    private static readonly string Folder = Path.Combine(AppContext.BaseDirectory, "example pack");
    private static readonly string Clip = Path.Combine(AppContext.BaseDirectory, "example media", "clip.mp4");

    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public readonly Queue<string> Replies = new();
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) => Replies.TryDequeue(out line!);
        public bool HasExited => false;
        public void Dispose() { }
    }

    private static (MediaHelperClient Client, FakeLink Link) Rig()
    {
        var link = new FakeLink();
        return (new MediaHelperClient(() => link, () => TimeSpan.Zero), link);
    }

    [Fact]
    public void PackAndPlayCrossTheWireUnchanged()
    {
        foreach (var command in new[] { new HelperCommand("pack", Map: Folder), new HelperCommand("play", 4, Map: Clip), new HelperCommand("play", 2, Map: Path.Combine(Folder, "a b", "c.mp4")) })
            Assert.Equal(command, HelperWire.Parse(HelperWire.Format(command)));
    }

    [Theory]
    [InlineData("pack")]
    [InlineData("pack ")]
    [InlineData("play")]
    [InlineData("play 1")]
    [InlineData("play 1 ")]
    [InlineData("play x /a/b.mp4")]
    [InlineData("play -1 /a/b.mp4")]
    public void OnlyWellFormedPackAndPlayLinesAreRead(string line) => Assert.Null(HelperWire.Parse(line));

    [Fact]
    public void TheHelpersAnswersAreReadBack()
    {
        Assert.Equal(new HelperReply("ended", 3, 50, 88200, 11000), HelperWire.ParseReply("ended 3 frames=50 samples=88200 rms=11000"));
        Assert.Equal(new HelperReply("playing", 3), HelperWire.ParseReply("playing 3"));
        Assert.Equal(new HelperReply("pack", 0), HelperWire.ParseReply("pack loaded"));
        Assert.Equal(new HelperReply("error", 3, Detail: "no such file"), HelperWire.ParseReply("error 3 no such file"));
        Assert.Equal(new HelperReply("error", 0, Detail: "no libvlc"), HelperWire.ParseReply("error pack no libvlc"));
        foreach (var line in new[] { "", "ready 1", "ended", "ended x frames=1 samples=1 rms=1", "ended 1 frames=1", "opened 2", "error" })
            Assert.Null(HelperWire.ParseReply(line));
    }

    [Fact]
    public void ThePackIsSentWhenTheHelperStartsAndBeforeTheFirstSurface()
    {
        var (client, link) = Rig();
        Assert.True(client.UsePack(Folder));
        Assert.Empty(link.Sent);   // no helper yet: nothing starts for a pack alone
        Assert.False(client.Running);
        client.Open("a", 4, 4);
        Assert.Equal($"pack {Folder}", link.Sent[0]);
        Assert.StartsWith("open 1 4 4 ", link.Sent[1]);
        Assert.True(client.UsePack(Path.Combine(Folder, "two")));   // a running helper is told at once
        Assert.Equal($"pack {Path.Combine(Folder, "two")}", link.Sent[^1]);
        client.Dispose();
    }

    [Theory]
    [InlineData("relative-pack")]
    [InlineData("")]
    [InlineData("C:pack")]
    public void APackFolderThatIsNotAFullPathIsNotSent(string folder)
    {
        var (client, link) = Rig();
        Assert.False(client.UsePack(folder));
        client.Open("a", 4, 4);
        Assert.DoesNotContain(link.Sent, l => l.StartsWith("pack", StringComparison.Ordinal));
        client.Dispose();
    }

    [Fact]
    public void PlayNeedsAnOpenSurfaceAndAFullPathOnOneLine()
    {
        var (client, link) = Rig();
        Assert.False(client.Play("a", Clip));                    // no such surface
        client.Open("a", 4, 4);
        Assert.False(client.Play("a", "clip.mp4"));              // relative
        Assert.False(client.Play("a", Clip + "\nquit"));         // a second command smuggled in
        Assert.False(client.Play("a", Clip + "\rquit"));
        Assert.DoesNotContain(link.Sent, l => l.StartsWith("play", StringComparison.Ordinal));
        Assert.True(client.Play("a", Clip));
        Assert.Equal($"play 1 {Clip}", link.Sent[^1]);
        client.Close("a");
        Assert.False(client.Play("a", Clip));                    // closed again
        client.Dispose();
    }

    [Fact]
    public void WhatTheHelperSaysIsPassedOn()
    {
        var (client, link) = Rig();
        var said = new List<string>();
        client.Said += said.Add;
        client.Open("a", 4, 4);
        link.Replies.Enqueue("playing 1");
        link.Replies.Enqueue("ended 1 frames=2 samples=3 rms=4");
        client.Poll();
        Assert.Equal(["playing 1", "ended 1 frames=2 samples=3 rms=4"], said);
        client.Dispose();
    }

    // ---- the committed test clip ----

    private static string ClipFile => Path.Combine(TestPaths.RepoRoot, "fixtures", "media", "test-clip.mp4");

    private static IEnumerable<(string Type, int Start, int End)> Boxes(byte[] data, int start, int end)
    {
        while (start + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(start));
            string type = Encoding.Latin1.GetString(data, start + 4, 4);
            int header = 8;
            if (size == 1) { size = (long)BinaryPrimitives.ReadUInt64BigEndian(data.AsSpan(start + 8)); header = 16; }
            if (size == 0) size = end - start;
            if (size < header || start + size > end) yield break;
            yield return (type, start + header, (int)(start + size));
            start += (int)size;
        }
    }

    private static (string Handler, int Samples, string Entry) Track(byte[] data, (int Start, int End) trak)
    {
        string handler = "", entry = "";
        int samples = -1;
        void Walk(int start, int end)
        {
            foreach (var (type, s, e) in Boxes(data, start, end))
                switch (type)
                {
                    case "mdia" or "minf" or "stbl": Walk(s, e); break;
                    case "hdlr": handler = Encoding.Latin1.GetString(data, s + 8, 4); break;
                    case "stsd": entry = Encoding.Latin1.GetString(data, s + 12, 4); break;
                    case "stsz": samples = (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(s + 8)); break;
                }
        }
        Walk(trak.Start, trak.End);
        return (handler, samples, entry);
    }

    [Fact]
    public void TheTestClipIsAnMp4WithH264VideoAndAacAudio()
    {
        byte[] data = File.ReadAllBytes(ClipFile);
        Assert.InRange(data.Length, 10_000, 200_000);   // small enough to live in the repository
        var top = Boxes(data, 0, data.Length).ToList();
        Assert.Equal("ftyp", top[0].Type);
        var moov = Assert.Single(top, b => b.Type == "moov");
        var tracks = Boxes(data, moov.Start, moov.End).Where(b => b.Type == "trak").Select(b => Track(data, (b.Start, b.End))).ToList();
        Assert.Equal(2, tracks.Count);
        var video = Assert.Single(tracks, t => t.Handler == "vide");
        var audio = Assert.Single(tracks, t => t.Handler == "soun");
        Assert.Equal(("avc1", 50), (video.Entry, video.Samples));   // H.264, 50 pictures
        Assert.Equal("mp4a", audio.Entry);                          // AAC
        Assert.True(audio.Samples > 80, "about two seconds of AAC frames");
    }

    [Fact]
    public void TheTestClipHasANoteThatSaysHowItWasMadeAndItsHashMatches()
    {
        string note = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "fixtures", "media", "README.md"));
        string hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(ClipFile))).ToLowerInvariant();
        Assert.Contains(hash, note);
        Assert.Contains("make-test-clip.ps1", note);
        Assert.Contains("Media Foundation", note);
        Assert.True(File.Exists(Path.Combine(TestPaths.RepoRoot, "tools", "media-pack", "make-test-clip.ps1")));
    }
}
