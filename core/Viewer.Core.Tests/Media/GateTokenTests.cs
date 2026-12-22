// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>The session token of the helper's loopback gate: a request that does not carry it is refused before anything else is done with it.</summary>
public sealed class GateTokenTests : IDisposable
{
    private const string Token = "3f9c1e2a7b6d40518293a4b5c6d7e8f90123456789abcdef0123456789abcdef";
    private readonly TcpListener _site = new(IPAddress.Loopback, 0);
    private readonly ConcurrentQueue<string> _heads = new();
    private readonly ConcurrentQueue<Uri> _blocked = new();
    private readonly ConcurrentQueue<GateRefusal> _refused = new();
    private int _connections, _lookups;

    public GateTokenTests()
    {
        _site.Start();
        _ = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    using var client = await _site.AcceptTcpClientAsync();
                    Interlocked.Increment(ref _connections);
                    var stream = client.GetStream();
                    var head = new StringBuilder();
                    var buffer = new byte[1024];
                    int n;
                    while (!head.ToString().Contains("\r\n\r\n") && (n = await stream.ReadAsync(buffer)) > 0) head.Append(Encoding.ASCII.GetString(buffer, 0, n));
                    _heads.Enqueue(head.ToString());
                    await stream.WriteAsync("HTTP/1.1 200 OK\r\nContent-Type: video/mp4\r\nContent-Length: 2\r\nConnection: close\r\n\r\nok"u8.ToArray());
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException or System.IO.IOException) { }
        });
    }

    public void Dispose() => _site.Stop();

    private SiteGate NewGate(bool allowSites = true, bool allowLocal = true) => new(_ => allowSites, _blocked.Enqueue, refused: (_, why) => _refused.Enqueue(why),
        allowLocal: () => allowLocal, isLocal: _ => true,
        resolver: (_, _) => { Interlocked.Increment(ref _lookups); return Task.FromResult(new[] { IPAddress.Loopback }); }, token: Token);

    private int Port => ((IPEndPoint)_site.LocalEndpoint).Port;

    private static string Basic(string token) => "Proxy-Authorization: Basic " + Convert.ToBase64String(Encoding.ASCII.GetBytes("reverie:" + token)) + "\r\n";

    private static string Ask(SiteGate gate, string requestLine, string headers)
    {
        using var engine = new TcpClient();
        engine.Connect(IPAddress.Loopback, gate.Proxy.Port);
        engine.ReceiveTimeout = 15000;
        var stream = engine.GetStream();
        stream.Write(Encoding.ASCII.GetBytes($"{requestLine}\r\nHost: media.example.org\r\n{headers}\r\n"));
        using var reader = new System.IO.StreamReader(stream, Encoding.ASCII);
        return reader.ReadToEnd();
    }

    private string Get => $"GET http://media.example.org:{Port}/clip.mp4 HTTP/1.1";

    private void NothingHappened()
    {
        Assert.Equal(0, Volatile.Read(ref _connections));
        Assert.Equal(0, Volatile.Read(ref _lookups));
        Assert.Empty(_blocked);
        Assert.Empty(_refused);
    }

    [Fact]
    public void A_request_with_no_token_is_refused_with_a_challenge_and_nothing_is_looked_up_or_fetched()
    {
        using var gate = NewGate();
        string answer = Ask(gate, Get, "");
        Assert.StartsWith("HTTP/1.1 407 ", answer);
        Assert.Contains("\r\nProxy-Authenticate: Basic realm=", answer);
        NothingHappened();
    }

    [Theory]
    [InlineData("0000000000000000000000000000000000000000000000000000000000000000")]
    [InlineData("3f9c1e2a7b6d40518293a4b5c6d7e8f90123456789abcdef0123456789abcde")]
    [InlineData("3f9c1e2a7b6d40518293a4b5c6d7e8f90123456789abcdef0123456789abcdef0")]
    [InlineData("")]
    public void A_request_with_another_token_is_refused(string other)
    {
        using var gate = NewGate();
        Assert.StartsWith("HTTP/1.1 407 ", Ask(gate, Get, Basic(other)));
        NothingHappened();
    }

    [Theory]
    [InlineData("Proxy-Authorization: Basic ***not base64***\r\n")]
    [InlineData("Proxy-Authorization: Bearer " + Token + "\r\n")]
    [InlineData("Authorization: Basic cmV2ZXJpZTp4\r\n")]
    public void A_request_with_credentials_of_another_form_is_refused(string header)
    {
        using var gate = NewGate();
        Assert.StartsWith("HTTP/1.1 407 ", Ask(gate, Get, header));
        NothingHappened();
    }

    [Fact]
    public void A_request_with_the_right_token_twice_over_is_refused()
    {
        using var gate = NewGate();
        Assert.StartsWith("HTTP/1.1 407 ", Ask(gate, Get, Basic(Token) + Basic(Token)));
        NothingHappened();
    }

    [Fact]
    public void Without_the_token_the_viewer_is_not_told_of_a_tunnel_a_site_or_an_own_network_address()
    {
        using var gate = NewGate(allowSites: false, allowLocal: false);
        Assert.StartsWith("HTTP/1.1 407 ", Ask(gate, "CONNECT media.example.org:443 HTTP/1.1", ""));
        Assert.StartsWith("HTTP/1.1 407 ", Ask(gate, Get, ""));
        Assert.StartsWith("HTTP/1.1 407 ", Ask(gate, "GET http://127.0.0.1/clip.mp4 HTTP/1.1", ""));
        NothingHappened();
    }

    [Theory]
    [InlineData(null, "")]
    [InlineData("", "")]
    [InlineData(null, "Proxy-Authorization: Basic cmV2ZXJpZTo=\r\n")]
    [InlineData("", "Proxy-Authorization: Basic cmV2ZXJpZTo=\r\n")]
    public void A_gate_with_no_token_refuses_everything(string? token, string header)
    {
        using var gate = new SiteGate(_ => true, _blocked.Enqueue, allowLocal: () => true, isLocal: _ => true,
            resolver: (_, _) => { Interlocked.Increment(ref _lookups); return Task.FromResult(new[] { IPAddress.Loopback }); }, token: token);
        Assert.StartsWith("HTTP/1.1 407 ", Ask(gate, Get, header));
        NothingHappened();
    }

    [Fact]
    public void With_the_token_the_address_is_fetched_and_the_token_is_not_passed_to_the_site()
    {
        using var gate = NewGate();
        Assert.StartsWith("HTTP/1.1 200 ", Ask(gate, Get, Basic(Token)));
        Assert.Equal(1, Volatile.Read(ref _connections));
        string head = Assert.Single(_heads);
        Assert.DoesNotContain("Proxy-Authorization", head, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Token, head);
    }

    [Fact]
    public void The_engines_proxy_address_carries_the_token()
    {
        using var gate = NewGate();
        Assert.Equal($"http://reverie:{Token}@127.0.0.1:{gate.Proxy.Port}", gate.EngineProxy);
    }

    private sealed class FakeLink : IHelperLink
    {
        public readonly List<string> Sent = [];
        public bool Exited;
        public void Send(string line) => Sent.Add(line);
        public bool TryReceive(out string line) { line = ""; return false; }
        public bool HasExited => Exited;
        public void Dispose() { }
    }

    [Fact]
    public void The_client_hands_each_helper_it_starts_a_token_of_its_own_as_the_first_line_of_its_input()
    {
        var links = new List<FakeLink>();
        using var client = new MediaHelperClient(() => { links.Add(new FakeLink()); return links[^1]; }, () => TimeSpan.Zero);
        client.UsePack(TestPaths.RepoRoot);
        client.AllowLocal = true;
        Assert.NotNull(client.Open("one", 4, 4));
        client.Close("one");
        Assert.NotNull(client.Open("two", 4, 4));
        Assert.Equal(2, links.Count);
        Assert.Matches("^token [0-9a-f]{64}$", links[0].Sent[0]);
        Assert.Matches("^token [0-9a-f]{64}$", links[1].Sent[0]);
        Assert.NotEqual(links[0].Sent[0], links[1].Sent[0]);
        Assert.Single(links[0].Sent, line => line.StartsWith("token ", StringComparison.Ordinal));
    }

    [Fact]
    public void The_token_line_is_read_back_and_a_malformed_one_is_not()
    {
        var read = HelperWire.Parse(HelperWire.Format(new HelperCommand("token", Map: Token)));
        Assert.Equal("token", read?.Verb);
        Assert.Equal(Token, read?.Map);
        Assert.Null(HelperWire.Parse("token short"));
        Assert.Null(HelperWire.Parse("token " + Token + " more"));
        Assert.Null(HelperWire.Parse("token " + new string('g', 64)));
    }

    [Fact]
    public void The_helper_is_started_with_no_arguments_and_gives_its_engine_the_proxy_address_with_the_token()
    {
        string client = File.ReadAllText(Path.Combine(TestPaths.RepoRoot, "core", "Viewer.Core", "Media", "Helper", "MediaHelperClient.cs"));
        Assert.Contains("HelperProcessLink.Start(path)", client);
        string helper = Path.Combine(TestPaths.RepoRoot, "host", "Viewer.MediaHelper");
        string engine = File.ReadAllText(Path.Combine(helper, "VlcEngine.cs"));
        Assert.Contains("\":http-proxy=\" + _sites.EngineProxy", engine);
        Assert.Matches(@"case ""token"":\s*\n(\s*//[^\n]*\n)*\s*LocalNetworkSwitch\.Told\(command\);", File.ReadAllText(Path.Combine(helper, "Program.cs")));
    }
}
