// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Diagnostics;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// With the pack: the real engine plays the clip from a local https site, through the helper's gate. The helper is a Debug build (the tests run Debug),
/// which trusts the one test root named on its command line, for that process alone; nothing is installed on the machine. A Release helper has no such way.
/// </summary>
public sealed class HttpsPlayTests
{
    private static readonly string Program = Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Viewer.MediaHelper.exe" : "Viewer.MediaHelper");
    private static readonly string ClipFile = Path.Combine(TestPaths.RepoRoot, "fixtures", "media", "test-clip.mp4");
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    /// <summary>The answer to a request for the clip, with byte ranges, as the engine asks.</summary>
    private static byte[] ClipAnswer(byte[] file, string head)
    {
        long from = 0, to = file.Length - 1;
        bool ranged = false;
        foreach (var line in head.Split("\r\n"))
            if (line.StartsWith("Range: bytes=", StringComparison.OrdinalIgnoreCase))
            {
                var bounds = line["Range: bytes=".Length..].Split('-');
                from = long.Parse(bounds[0]);
                if (bounds.Length > 1 && bounds[1].Length > 0) to = Math.Min(to, long.Parse(bounds[1]));
                ranged = true;
            }
        string header = ranged ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{to}/{file.Length}\r\n" : "HTTP/1.1 200 OK\r\n";
        header += $"Content-Type: video/mp4\r\nAccept-Ranges: bytes\r\nConnection: close\r\nContent-Length: {to - from + 1}\r\n\r\n";
        return [.. Encoding.ASCII.GetBytes(header), .. file.AsSpan((int)from, (int)(to - from + 1))];
    }

    private static byte[] Text(string answer) => Encoding.ASCII.GetBytes(answer);

    private sealed class Playing : IDisposable
    {
        public readonly List<string> Lines = [];
        public readonly HelperProcessLink Link;
        public readonly SharedFrame Frame = SharedFrame.Create(64, 64);
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly string? _rootFile;

        /// <param name="root">The test root the helper's gate trusts besides the operating system's; null starts the helper with no extra trust.</param>
        public Playing(X509Certificate2? root)
        {
            if (root is not null)
            {
                _rootFile = TestTemp.NewFilePath("https-test-root", ".pem");
                File.WriteAllText(_rootFile, root.ExportCertificatePem());
            }
            Link = _rootFile is null ? HelperProcessLink.Start(Program) : HelperProcessLink.Start(Program, "--test-trust-root", _rootFile);
            Link.Send("local 1");   // these tests serve from loopback: the person's switch for their own network is on
            Link.Send(HelperWire.Format(new HelperCommand("open", 1, 64, 64, Frame.Name)));
            Next(l => l == "opened 1");
            Link.Send(HelperWire.Format(new HelperCommand("pack", Map: VideoPackFactAttribute.Folder!)));
            Next(l => l == "pack loaded");
        }

        public string Next(Func<string, bool> match)
        {
            while (_clock.Elapsed < TimeSpan.FromSeconds(90))
            {
                while (Link.TryReceive(out var line))
                {
                    if (!line.StartsWith("sound ", StringComparison.Ordinal)) Lines.Add(line);
                    if (match(line)) return line;
                }
                Thread.Sleep(10);
            }
            throw new TimeoutException(string.Join(" | ", Lines));
        }

        /// <summary>Plays an address and waits for how it went: the "ended", "refused", "needsite" or "error" line.</summary>
        public string Play(Uri address) =>
            PlayAndWait(address, l => l.StartsWith("ended 1 ", StringComparison.Ordinal) || l.StartsWith("refused 1 ", StringComparison.Ordinal)
                                       || l.StartsWith("needsite 1 ", StringComparison.Ordinal) || l.StartsWith("error 1 ", StringComparison.Ordinal));

        private string PlayAndWait(Uri address, Func<string, bool> done)
        {
            Link.Send($"playurl 1 0 {address.AbsoluteUri}");
            return Next(done);
        }

        public void Dispose()
        {
            Link.Dispose();
            Frame.Dispose();
            if (_rootFile is not null) TestTemp.Delete(_rootFile);
        }
    }

    [VideoPackFact]
    public void The_helper_plays_the_clip_from_a_local_https_address_with_a_good_certificate()
    {
        using var root = TestCertificates.Root();
        var file = File.ReadAllBytes(ClipFile);
        using var site = new TlsSite(TestCertificates.Leaf(root, ["localhost"], Now.AddDays(-1), Now.AddDays(30)), head => ClipAnswer(file, head), bytes: true);
        using var helper = new Playing(root);
        string result = helper.Play(site.At("localhost", "/test-clip.mp4"));
        Assert.True(result.StartsWith("ended 1 ", StringComparison.Ordinal), $"the clip played to its end; the helper said: {string.Join(" | ", helper.Lines)}");
        var reply = HelperWire.ParseReply(result)!;
        Assert.True(reply.Frames > 0 && reply.Samples > 0, $"the engine decoded the clip: {reply.Frames} pictures, {reply.Samples} samples");
        Assert.True(site.Requests >= 1, "the clip was fetched over https");
        Assert.DoesNotContain(helper.Lines, l => l.StartsWith("refused", StringComparison.Ordinal) || l.StartsWith("needsite", StringComparison.Ordinal) || l.StartsWith("error", StringComparison.Ordinal));
    }

    public enum Bad { Expired, WrongName, Untrusted }

    [VideoPackTheory]
    [InlineData(Bad.Expired)]
    [InlineData(Bad.WrongName)]
    [InlineData(Bad.Untrusted)]
    public void A_certificate_that_fails_the_checks_is_refused_with_a_plain_line_and_no_media_is_fetched(Bad bad)
    {
        using var root = TestCertificates.Root();
        using var stranger = TestCertificates.Root("Stranger Root");
        var file = File.ReadAllBytes(ClipFile);
        var certificate = bad switch
        {
            Bad.Expired => TestCertificates.Leaf(root, ["localhost"], Now.AddDays(-30), Now.AddDays(-1)),
            Bad.WrongName => TestCertificates.Leaf(root, ["other.example.org"], Now.AddDays(-1), Now.AddDays(30)),
            _ => TestCertificates.Leaf(stranger, ["localhost"], Now.AddDays(-1), Now.AddDays(30)),
        };
        using var site = new TlsSite(certificate, head => ClipAnswer(file, head), bytes: true);
        using var helper = new Playing(root);
        var address = site.At("localhost", "/test-clip.mp4");
        Assert.Equal($"refused 1 certificate {address.AbsoluteUri}", helper.Play(address));
        Assert.Equal(0, site.Requests);
        Assert.DoesNotContain(helper.Lines, l => l.StartsWith("ended", StringComparison.Ordinal));
        // the helper goes on: the surface can play something else afterwards
        Assert.Contains(helper.Lines, l => l == "playing 1");
    }

    [VideoPackFact]
    public void A_good_test_certificate_is_refused_by_a_helper_that_was_not_given_the_test_root()
    {
        // the root is trusted by the helper that was told it and by nothing else on this machine
        using var root = TestCertificates.Root();
        var file = File.ReadAllBytes(ClipFile);
        using var site = new TlsSite(TestCertificates.Leaf(root, ["localhost"], Now.AddDays(-1), Now.AddDays(30)), head => ClipAnswer(file, head), bytes: true);
        using var helper = new Playing(null);
        var address = site.At("localhost", "/test-clip.mp4");
        Assert.Equal($"refused 1 certificate {address.AbsoluteUri}", helper.Play(address));
        Assert.Equal(0, site.Requests);
    }

    [VideoPackFact]
    public void A_redirect_from_https_to_another_site_asks_first_and_nothing_is_requested_from_it()
    {
        using var root = TestCertificates.Root();
        var file = File.ReadAllBytes(ClipFile);
        using var far = new TlsSite(TestCertificates.Leaf(root, ["127.0.0.1"], Now.AddDays(-1), Now.AddDays(30)), head => ClipAnswer(file, head), bytes: true);
        using var site = new TlsSite(TestCertificates.Leaf(root, ["localhost"], Now.AddDays(-1), Now.AddDays(30)),
            head => Text($"HTTP/1.1 302 Found\r\nLocation: {far.At("127.0.0.1", "/test-clip.mp4")}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), bytes: true);
        using var helper = new Playing(root);
        string result = helper.Play(site.At("localhost", "/a.mp4"));
        Assert.Equal($"needsite 1 {far.At("127.0.0.1", "/test-clip.mp4").AbsoluteUri}", result);
        Assert.Equal(0, far.Handshakes + far.HandshakeFailures);
        Assert.Equal(0, far.Requests);
    }

    [VideoPackFact]
    public void A_redirect_from_https_down_to_plain_http_on_the_same_site_is_refused_and_nothing_is_requested_over_http()
    {
        using var root = TestCertificates.Root();
        using var plain = new HelperUrlTests.ClipServer(ClipFile);
        using var site = new TlsSite(TestCertificates.Leaf(root, ["localhost"], Now.AddDays(-1), Now.AddDays(30)),
            head => Text($"HTTP/1.1 302 Found\r\nLocation: {plain.At("localhost", "/test-clip.mp4")}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), bytes: true);
        using var helper = new Playing(root);
        string result = helper.Play(site.At("localhost", "/a.mp4"));
        Assert.Equal($"refused 1 downgrade {plain.At("localhost", "/test-clip.mp4").AbsoluteUri}", result);
        Assert.Equal(0, plain.Requests);
    }

    [VideoPackFact]
    public void A_playlist_over_https_that_names_another_site_plays_nothing_and_requests_nothing_from_it()
    {
        using var root = TestCertificates.Root();
        using var other = new HelperUrlTests.ClipServer(ClipFile);
        var list = Text($"HTTP/1.1 200 OK\r\nContent-Type: audio/x-mpegurl\r\nConnection: close\r\nContent-Length: {other.Address.AbsoluteUri.Length + 8}\r\n\r\n#EXTM3U\n{other.Address.AbsoluteUri}");
        using var site = new TlsSite(TestCertificates.Leaf(root, ["localhost"], Now.AddDays(-1), Now.AddDays(30)), head => list, bytes: true);
        using var helper = new Playing(root);
        string result = helper.Play(site.At("localhost", "/list.m3u8"));
        Assert.StartsWith("error 1 nothing was played", result);
        Assert.Equal(0, other.Requests);
    }
}
