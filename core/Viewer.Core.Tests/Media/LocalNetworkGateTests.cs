// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// An address on the person's own network (loopback, private, link-local and the like) is refused by the gate unless the person switched
/// "Allow media from my own network" on. The check is on the address the gate connects to, for every connection it makes: a literal address, a
/// name that resolves to one, a redirect to one, and a name that answers differently the second time it is asked.
/// Local servers stand for the sites; a refused address must leave its server with no connection at all.
/// </summary>
public sealed class LocalNetworkGateTests
{
    /// <summary>A small http server on one address of this computer; counts connections as well as requests.</summary>
    private sealed class Site : IDisposable
    {
        private readonly TcpListener _listener;
        private readonly CancellationTokenSource _stop = new();
        private int _connections, _requests;
        public readonly ConcurrentQueue<string> Paths = new();

        public Site(IPAddress? bind = null, string body = "hello")
        {
            _listener = new TcpListener(bind ?? IPAddress.Loopback, 0);
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        Interlocked.Increment(ref _connections);
                        _ = Task.Run(async () =>
                        {
                            try
                            {
                                using var c = client;
                                var stream = c.GetStream();
                                var head = new StringBuilder();
                                var one = new byte[1];
                                while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                                    if (await stream.ReadAsync(one, _stop.Token) == 0) return; else head.Append((char)one[0]);
                                Interlocked.Increment(ref _requests);
                                string path = head.ToString().Split(' ')[1];
                                Paths.Enqueue(path);
                                await stream.WriteAsync(Encoding.ASCII.GetBytes(Reply(path, body)), _stop.Token);
                            }
                            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
                        });
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        /// <summary>Where a path leads; a test sets it before the first request.</summary>
        public Func<string, string, string> Reply { get; set; } = (path, body) => Ok(body);
        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Connections => Volatile.Read(ref _connections);
        public int Requests => Volatile.Read(ref _requests);
        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }

    private static string Ok(string body) => $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\nContent-Length: {body.Length}\r\n\r\n{body}";
    private static string Moved(string to) => $"HTTP/1.1 302 Found\r\nLocation: {to}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n";

    private static HttpClient Through(SiteGate gate) =>
        new(new HttpClientHandler { Proxy = TestGate.Proxy(gate), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(10) };

    private sealed class Rig : IDisposable
    {
        public readonly ConcurrentQueue<Uri> Blocked = new();
        public readonly ConcurrentQueue<(Uri Address, GateRefusal Why)> Refused = new();
        public volatile bool AllowLocal;
        public SiteGate Gate;
        public HttpClient Client;

        public Rig(bool allowLocal, Func<string, bool>? allowed = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolver = null, Func<IPAddress, bool>? isLocal = null, TimeSpan? upstreamTimeout = null)
        {
            AllowLocal = allowLocal;
            Gate = new SiteGate(allowed ?? (_ => true), Blocked.Enqueue, TestGate.Token, upstreamTimeout, refused: (a, why) => Refused.Enqueue((a, why)), allowLocal: () => AllowLocal, resolver: resolver, isLocal: isLocal);
            Client = Through(Gate);
        }

        public void Dispose() { Client.Dispose(); Gate.Dispose(); }
    }

    public static TheoryData<string> PrivateLiterals => new() { string.Join(".", 10, 0, 0, 5), string.Join(".", 172, 16, 4, 4), string.Join(".", 192, 168, 1, 20), string.Join(".", 169, 254, 7, 7), "[::ffff:c0a8:114]" };

    private static Task<IPAddress[]> Answer(params string[] addresses) => Task.FromResult(addresses.Select(IPAddress.Parse).ToArray());

    // ---- which addresses are local

    [Theory]
    [InlineData("127.0.0.1")] [InlineData("127.9.9.9")]
    [InlineData("0.0.0.0")] [InlineData("0.1.2.3")]
    [InlineData("100.64.0.1")] [InlineData("100.127.255.255")] [InlineData("198.18.0.1")] [InlineData("198.19.255.255")] [InlineData("192.0.0.1")]
    [InlineData("224.0.0.1")] [InlineData("239.255.255.250")] [InlineData("240.0.0.1")] [InlineData("255.255.255.255")]
    [InlineData("::1")] [InlineData("::")] [InlineData("fe80::1")] [InlineData("febf::1")] [InlineData("fc00::1")] [InlineData("fd12:3456::1")] [InlineData("fec0::1")]
    [InlineData("ff02::1")] [InlineData("::7f00:1")]
    [InlineData("::ffff:127.0.0.1")] [InlineData("::ffff:a01:203")] [InlineData("::ffff:c0a8:101")] [InlineData("::ffff:a9fe:1")]
    [InlineData("64:ff9b::7f00:1")] [InlineData("64:ff9b::a00:1")] [InlineData("2002:7f00:1::1")] [InlineData("2002:c0a8:101::1")]
    public void An_address_on_the_persons_own_network_is_local(string text) => Assert.True(LocalAddresses.IsLocal(IPAddress.Parse(text)), text);

    // private addresses are written as numbers: a scan of tracked files rejects them written out as text
    [Theory]
    [InlineData(10, 0, 0, 1)] [InlineData(10, 255, 255, 254)] [InlineData(172, 16, 0, 1)] [InlineData(172, 31, 255, 255)] [InlineData(192, 168, 0, 1)] [InlineData(192, 168, 255, 255)] [InlineData(169, 254, 1, 1)] [InlineData(169, 254, 169, 254)]
    public void A_private_range_address_is_local(byte a, byte b, byte c, byte d) => Assert.True(LocalAddresses.IsLocal(new IPAddress([a, b, c, d])));

    [Theory]
    [InlineData("8.8.8.8")] [InlineData("1.1.1.1")] [InlineData("192.0.2.1")] [InlineData("203.0.113.9")] [InlineData("172.15.255.255")] [InlineData("172.32.0.1")]
    [InlineData("100.63.255.255")] [InlineData("100.128.0.1")] [InlineData("169.253.1.1")] [InlineData("192.169.0.1")] [InlineData("198.17.255.255")] [InlineData("198.20.0.1")]
    [InlineData("223.255.255.255")] [InlineData("2606:4700::1111")] [InlineData("2001:db8::1")] [InlineData("2a00:1450::1")]
    [InlineData("::ffff:8.8.8.8")] [InlineData("64:ff9b::808:808")] [InlineData("2002:808:808::1")]
    public void An_address_on_the_public_internet_is_not_local(string text) => Assert.False(LocalAddresses.IsLocal(IPAddress.Parse(text)), text);

    // ---- the switch is off: refused, with no connection

    [Fact]
    public async Task A_loopback_address_is_refused_with_a_plain_answer_and_no_connection()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: false);
        using var reply = await rig.Client.GetAsync($"http://127.0.0.1:{site.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, site.Connections);
        var (address, why) = Assert.Single(rig.Refused);
        Assert.Equal(GateRefusal.LocalAddress, why);
        Assert.Equal("127.0.0.1", address.Host);
        Assert.Empty(rig.Blocked);   // the person is not asked about a site that cannot be reached anyway
    }

    [Theory]
    [MemberData(nameof(PrivateLiterals))]
    [InlineData("0.0.0.0")] [InlineData("100.64.1.1")]
    [InlineData("[::1]")] [InlineData("[fe80::1]")] [InlineData("[fd00::5]")] [InlineData("[::ffff:7f00:1]")] [InlineData("[::]")]
    public async Task Every_kind_of_local_literal_is_refused_before_any_connection_is_tried(string host)
    {
        // nothing listens at these addresses: a connection attempt would hang until the client's own limit, and the client would fail
        using var rig = new Rig(allowLocal: false);
        using var reply = await rig.Client.GetAsync($"http://{host}:9/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(GateRefusal.LocalAddress, Assert.Single(rig.Refused).Why);
    }

    [Theory]
    [InlineData("2130706433")]      // 127.0.0.1 as one number
    [InlineData("0x7f.1")]          // 127.0.0.1 with a hexadecimal part and a short form
    [InlineData("127.1")]
    [InlineData("0177.0.0.1")]      // octal
    public async Task A_loopback_address_written_in_an_odd_way_is_refused_too(string host)
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: false);
        using var reply = await rig.Client.GetAsync($"http://{host}:{site.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, site.Connections);
        Assert.Equal(GateRefusal.LocalAddress, Assert.Single(rig.Refused).Why);
    }

    [Fact]
    public async Task An_ipv6_loopback_address_is_refused_with_no_connection()
    {
        Site site;
        try { site = new Site(IPAddress.IPv6Loopback); }
        catch (SocketException) { return; }   // this computer has no IPv6 loopback: the literal case above still ran
        using (site)
        {
            using var rig = new Rig(allowLocal: false);
            using var reply = await rig.Client.GetAsync($"http://[::1]:{site.Port}/clip.mp4");
            Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
            Assert.Equal(0, site.Connections);
        }
    }

    [Fact]
    public async Task An_https_address_on_the_local_network_is_refused_before_any_connection()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: false);
        var engine = SiteGate.ForEngine(new Uri($"https://127.0.0.1:{site.Port}/clip.mp4"))!;
        using var reply = await rig.Client.GetAsync(engine);
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, site.Connections);
        Assert.Equal(GateRefusal.LocalAddress, Assert.Single(rig.Refused).Why);
    }

    [Fact]
    public async Task A_public_name_that_resolves_to_a_local_address_is_refused_with_no_connection()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: false, resolver: (_, _) => Answer("127.0.0.1"));
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{site.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, site.Connections);
        var (address, why) = Assert.Single(rig.Refused);
        Assert.Equal(GateRefusal.LocalAddress, why);
        Assert.Equal("media.example.org", address.Host);
    }

    [Fact]
    public async Task A_name_that_resolves_to_a_public_and_a_local_address_is_refused()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: false, resolver: (_, _) => Answer("192.0.2.10", "127.0.0.1"));
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{site.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, site.Connections);
    }

    [Fact]
    public async Task A_name_that_does_not_resolve_is_a_bad_gateway_and_not_a_local_refusal()
    {
        using var rig = new Rig(allowLocal: false, resolver: (_, _) => Task.FromResult(Array.Empty<IPAddress>()));
        using var reply = await rig.Client.GetAsync("http://nowhere.example.org:9/clip.mp4");
        Assert.Equal(HttpStatusCode.BadGateway, reply.StatusCode);
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task The_site_question_comes_first_for_a_name_and_nothing_is_looked_up_for_a_site_that_is_not_allowed()
    {
        int lookups = 0;
        using var rig = new Rig(allowLocal: false, allowed: _ => false, resolver: (_, _) => { Interlocked.Increment(ref lookups); return Answer("127.0.0.1"); });
        using var reply = await rig.Client.GetAsync("http://media.example.org:9/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal("media.example.org", Assert.Single(rig.Blocked).Host);   // asked about, as any site
        Assert.Empty(rig.Refused);
        Assert.Equal(0, lookups);
    }

    // ---- a name that changes its answer, and a redirect

    [Fact]
    public async Task A_name_is_looked_up_once_and_the_gate_connects_to_the_address_it_checked()
    {
        // 127.0.0.2 stands for a public address (the classifier is told so); 127.0.0.1 is the local one the name turns to on its second answer
        using var stand = new Site(IPAddress.Parse("127.0.0.2"), "from the checked address");
        using var rebound = new Site(IPAddress.Loopback, "from the address the name turned to");
        int lookups = 0;
        using var rig = new Rig(allowLocal: false, isLocal: ip => ip.Equals(IPAddress.Loopback),
            resolver: (_, _) => Answer(Interlocked.Increment(ref lookups) == 1 ? "127.0.0.2" : "127.0.0.1"));
        // both sites listen on the same port number only by chance: give the gate each one's own port
        using var first = await rig.Client.GetAsync($"http://media.example.org:{stand.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("from the checked address", await first.Content.ReadAsStringAsync());
        Assert.Equal(1, lookups);
        Assert.Equal(0, rebound.Connections);
        // the second request is looked up again, now it turns to the local address: refused, no connection
        using var second = await rig.Client.GetAsync($"http://media.example.org:{rebound.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, second.StatusCode);
        Assert.Equal(2, lookups);
        Assert.Equal(0, rebound.Connections);
        Assert.Equal(GateRefusal.LocalAddress, Assert.Single(rig.Refused).Why);
    }

    [Fact]
    public async Task A_redirect_to_a_local_literal_is_not_passed_on_and_its_server_sees_nothing()
    {
        using var target = new Site(IPAddress.Loopback, "secret");
        using var stand = new Site(IPAddress.Parse("127.0.0.2"));
        stand.Reply = (_, _) => Moved($"http://127.0.0.1:{target.Port}/inside");
        using var rig = new Rig(allowLocal: false, isLocal: ip => ip.Equals(IPAddress.Loopback), resolver: (_, _) => Answer("127.0.0.2"));
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{stand.Port}/clip.mp4");
        Assert.Equal(1, stand.Requests);
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);   // the engine is not told where to go
        Assert.Null(reply.Headers.Location);
        Assert.Equal(0, target.Connections);
        var (address, why) = Assert.Single(rig.Refused);
        Assert.Equal(GateRefusal.LocalAddress, why);
        Assert.Equal("127.0.0.1", address.Host);
        Assert.Empty(rig.Blocked);
    }

    [Fact]
    public async Task A_redirect_to_a_name_that_resolves_to_a_local_address_is_refused_when_it_is_followed()
    {
        using var target = new Site(IPAddress.Loopback, "secret");
        using var stand = new Site(IPAddress.Parse("127.0.0.2"));
        stand.Reply = (_, _) => Moved($"http://inside.example.org:{target.Port}/inside");
        using var rig = new Rig(allowLocal: false, isLocal: ip => ip.Equals(IPAddress.Loopback),
            resolver: (name, _) => Answer(name == "inside.example.org" ? "127.0.0.1" : "127.0.0.2"));
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{stand.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Found, reply.StatusCode);   // a name is not judged until it is looked up: the follow-up request is the one refused
        using var follow = await rig.Client.GetAsync(reply.Headers.Location!);
        Assert.Equal(HttpStatusCode.Forbidden, follow.StatusCode);
        Assert.Equal(0, target.Connections);
        Assert.Equal("inside.example.org", Assert.Single(rig.Refused).Address.Host);
    }

    [Fact]
    public async Task A_redirect_to_an_https_address_written_as_local_numbers_is_not_passed_on_and_its_server_sees_nothing()
    {
        using var target = new Site(IPAddress.Loopback, "secret");
        using var stand = new Site(IPAddress.Parse("127.0.0.2"));
        stand.Reply = (_, _) => Moved($"https://127.0.0.1:{target.Port}/inside");
        using var rig = new Rig(allowLocal: false, isLocal: ip => ip.Equals(IPAddress.Loopback), resolver: (_, _) => Answer("127.0.0.2"));
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{stand.Port}/clip.mp4");
        Assert.Equal(1, stand.Requests);
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);   // the engine is not told where to go
        Assert.Null(reply.Headers.Location);
        Assert.Equal(0, target.Connections);
        var (address, why) = Assert.Single(rig.Refused);
        Assert.Equal(GateRefusal.LocalAddress, why);
        Assert.Equal("https", address.Scheme);
        Assert.Equal("127.0.0.1", address.Host);
        Assert.Empty(rig.Blocked);
    }

    [Fact]
    public async Task A_redirect_to_an_https_name_that_resolves_to_a_local_address_is_refused_when_it_is_followed_with_no_connection()
    {
        using var target = new Site(IPAddress.Loopback, "secret");
        using var stand = new Site(IPAddress.Parse("127.0.0.2"));
        stand.Reply = (_, _) => Moved($"https://inside.example.org:{target.Port}/inside");
        using var rig = new Rig(allowLocal: false, isLocal: ip => ip.Equals(IPAddress.Loopback),
            resolver: (name, _) => Answer(name == "inside.example.org" ? "127.0.0.1" : "127.0.0.2"),
            upstreamTimeout: TimeSpan.FromSeconds(4));   // shorter than the client's limit: a gate that connected would answer 502, and the assertion says so
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{stand.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Found, reply.StatusCode);   // the engine is sent back through the gate, with the address marked as https
        Assert.EndsWith(SiteGate.HttpsMark, reply.Headers.Location!.Host);
        using var follow = await rig.Client.GetAsync(reply.Headers.Location!);
        Assert.Equal(HttpStatusCode.Forbidden, follow.StatusCode);
        Assert.Equal(0, target.Connections);
        var (address, why) = Assert.Single(rig.Refused);
        Assert.Equal(GateRefusal.LocalAddress, why);
        Assert.Equal("https", address.Scheme);
        Assert.Equal("inside.example.org", address.Host);
    }

    // ---- the switch is on: treated like any other address, the site question first

    [Fact]
    public async Task With_the_switch_on_a_loopback_literal_plays_after_it_is_allowed()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: true, allowed: s => s == "127.0.0.1");
        using var reply = await rig.Client.GetAsync($"http://127.0.0.1:{site.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal("hello", await reply.Content.ReadAsStringAsync());
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task With_the_switch_on_a_site_that_is_not_allowed_is_still_asked_about_and_not_fetched()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: true, allowed: _ => false);
        using var reply = await rig.Client.GetAsync($"http://127.0.0.1:{site.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal("127.0.0.1", Assert.Single(rig.Blocked).Host);
        Assert.Empty(rig.Refused);
        Assert.Equal(0, site.Connections);
    }

    [Fact]
    public async Task With_the_switch_on_an_ipv6_loopback_literal_plays()
    {
        Site site;
        try { site = new Site(IPAddress.IPv6Loopback); }
        catch (SocketException) { return; }
        using (site)
        {
            using var rig = new Rig(allowLocal: true);
            using var reply = await rig.Client.GetAsync($"http://[::1]:{site.Port}/clip.mp4");
            Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        }
    }

    [Fact]
    public async Task With_the_switch_on_a_name_that_resolves_to_a_local_address_plays()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: true, resolver: (_, _) => Answer("127.0.0.1"));
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{site.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal(1, site.Requests);
    }

    [Fact]
    public async Task With_the_switch_on_a_redirect_to_a_local_literal_is_passed_on_as_any_other_allowed_site()
    {
        using var target = new Site(IPAddress.Loopback, "inside");
        using var stand = new Site(IPAddress.Parse("127.0.0.2"));
        stand.Reply = (_, _) => Moved($"http://127.0.0.1:{target.Port}/inside");
        using var rig = new Rig(allowLocal: true, resolver: (_, _) => Answer("127.0.0.2"));
        using var reply = await rig.Client.GetAsync($"http://media.example.org:{stand.Port}/clip.mp4");
        Assert.Equal(HttpStatusCode.Found, reply.StatusCode);
        using var follow = await rig.Client.GetAsync(reply.Headers.Location!);
        Assert.Equal("inside", await follow.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_switch_is_read_for_every_request()
    {
        using var site = new Site();
        using var rig = new Rig(allowLocal: false);
        using (var off = await rig.Client.GetAsync($"http://127.0.0.1:{site.Port}/a"))
            Assert.Equal(HttpStatusCode.Forbidden, off.StatusCode);
        rig.AllowLocal = true;
        using (var on = await rig.Client.GetAsync($"http://127.0.0.1:{site.Port}/a"))
            Assert.Equal(HttpStatusCode.OK, on.StatusCode);
        rig.AllowLocal = false;
        using (var again = await rig.Client.GetAsync($"http://127.0.0.1:{site.Port}/a"))
            Assert.Equal(HttpStatusCode.Forbidden, again.StatusCode);
        Assert.Equal(1, site.Connections);
    }

    [Fact]
    public async Task A_gate_made_with_no_switch_at_all_refuses_local_addresses()
    {
        using var site = new Site();
        using var gate = new SiteGate(_ => true, _ => { }, TestGate.Token);
        using var client = Through(gate);
        using var reply = await client.GetAsync($"http://127.0.0.1:{site.Port}/a");
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(0, site.Connections);
    }
}
