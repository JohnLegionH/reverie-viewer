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
/// The gate the video engine fetches through: nothing reaches a site the person has not allowed, not even by a redirect. Two local servers
/// stand for two sites (127.0.0.1 and localhost are different host names, so different sites).
/// </summary>
public sealed class SiteGateTests
{
    /// <summary>A small http server on the loopback address; <c>answer</c> gives the reply for each path.</summary>
    private sealed class Site : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();
        private int _requests;
        public readonly ConcurrentQueue<string> Paths = new();

        public Site(Func<string, string> answer)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        var client = await _listener.AcceptTcpClientAsync(_stop.Token);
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
                                await stream.WriteAsync(Encoding.ASCII.GetBytes(answer(path)), _stop.Token);
                            }
                            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
                        });
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public int Requests => Volatile.Read(ref _requests);
        public Uri At(string host, string path) => new($"http://{host}:{Port}{path}");
        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }

    private static string Ok(string body) => $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\nContent-Length: {body.Length}\r\n\r\n{body}";
    private static string Moved(Uri to) => $"HTTP/1.1 302 Found\r\nLocation: {to}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n";

    private static HttpClient Through(SiteGate gate) =>
        new(new HttpClientHandler { Proxy = TestGate.Proxy(gate), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    [Fact]
    public async Task A_site_that_is_allowed_is_fetched_through_the_gate()
    {
        using var site = new Site(path => Ok("hello " + path));
        using var gate = new SiteGate(s => s == "127.0.0.1", _ => Assert.Fail("nothing is blocked here"), TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        Assert.Equal("hello /a?x=1", await client.GetStringAsync(site.At("127.0.0.1", "/a?x=1")));
        Assert.Equal(1, site.Requests);
    }

    [Fact]
    public async Task A_request_for_a_site_that_is_not_allowed_makes_no_connection_and_is_reported()
    {
        using var other = new Site(_ => Ok("secret"));
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(other.At("localhost", "/x"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal(other.At("localhost", "/x"), Assert.Single(blocked));
        Assert.Equal(0, other.Requests);
    }

    [Fact]
    public async Task A_redirect_to_another_site_is_not_followed_and_not_passed_on_and_the_second_site_sees_nothing()
    {
        using var second = new Site(_ => Ok("second"));
        using var first = new Site(path => Moved(second.At("localhost", "/target")));
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(first.At("127.0.0.1", "/clip.mp4"));
        Assert.Equal(1, first.Requests);
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);   // the engine is not told where to go
        Assert.Null(reply.Headers.Location);
        Assert.Equal(second.At("localhost", "/target"), Assert.Single(blocked));
        Assert.Equal(0, second.Requests);
    }

    [Fact]
    public async Task A_redirect_inside_the_same_site_is_followed()
    {
        using var real = new Site(path => path == "/start" ? "HTTP/1.1 302 Found\r\nLocation: /end\r\nConnection: close\r\nContent-Length: 0\r\n\r\n" : Ok("the end"));
        using var gate = new SiteGate(s => s == "127.0.0.1", _ => Assert.Fail("a same-site redirect is not blocked"), TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var first = await client.GetAsync(real.At("127.0.0.1", "/start"));
        Assert.Equal(HttpStatusCode.Found, first.StatusCode);
        Assert.Equal("/end", first.Headers.Location!.ToString());
        Assert.Equal("the end", await client.GetStringAsync(real.At("127.0.0.1", "/end")));
    }

    [Fact]
    public async Task A_redirect_to_an_https_address_on_a_site_that_is_not_allowed_is_blocked_too()
    {
        using var first = new Site(_ => "HTTP/1.1 301 Moved\r\nLocation: https://cdn.example.org/x\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(first.At("127.0.0.1", "/a"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal("https", Assert.Single(blocked).Scheme);
    }

    [Theory]
    [InlineData("HTTP/1.1 103 Early Hints\r\nLink: </style.css>; rel=preload\r\n\r\n")]
    [InlineData("HTTP/1.1 100 Continue\r\n\r\n")]
    [InlineData("HTTP/1.1 103 Early Hints\r\nLink: </a>; rel=preload\r\n\r\nHTTP/1.1 102 Processing\r\n\r\n")]
    public async Task An_interim_answer_is_passed_over_and_the_final_answer_is_used(string interim)
    {
        using var site = new Site(_ => interim + Ok("the end"));
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(site.At("127.0.0.1", "/a"));
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal("the end", await reply.Content.ReadAsStringAsync());
        Assert.Empty(blocked);
    }

    [Fact]
    public async Task An_interim_answer_does_not_hide_a_redirect_to_a_site_that_is_not_allowed()
    {
        // 103 Early Hints and then the real answer, a redirect to another site: the interim answer is passed over, the redirect is still checked
        using var site = new Site(_ => "HTTP/1.1 103 Early Hints\r\nLink: </a>; rel=preload\r\n\r\nHTTP/1.1 302 Found\r\nLocation: http://localhost:1/x\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(site.At("127.0.0.1", "/a"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Equal("localhost", Assert.Single(blocked).Host);
    }

    [Theory]
    [InlineData("HTTP/1.1 103\r\nLink: </a>; rel=preload\r\n\r\n")]                                  // no reason phrase
    [InlineData("HTTP/1.1                                                                  103 Early Hints\r\n\r\n")]   // padded far past the first bytes
    [InlineData("HTTP/1.1 103 Early Hints\n\n")]                                                        // bare line feeds
    public async Task An_interim_answer_read_in_any_form_never_hides_a_redirect_to_a_site_that_is_not_allowed(string interim)
    {
        using var site = new Site(_ => interim + "HTTP/1.1 302 Found\r\nLocation: http://localhost:1/x\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(site.At("127.0.0.1", "/a"));
        // refused (403) when the redirect is read, or a bad gateway when the odd head swallowed it (bare line feeds do not end a head): never passed on
        Assert.True(reply.StatusCode is HttpStatusCode.Forbidden or HttpStatusCode.BadGateway, $"answered {reply.StatusCode}");
        Assert.All(blocked, b => Assert.Equal("localhost", b.Host));
    }

    [Fact]
    public async Task An_endless_run_of_interim_answers_is_a_bad_gateway()
    {
        using var site = new Site(_ => string.Concat(Enumerable.Repeat("HTTP/1.1 102 Processing\r\n\r\n", 40)) + Ok("x"));
        using var gate = new SiteGate(s => s == "127.0.0.1", _ => { }, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(site.At("127.0.0.1", "/a"));
        Assert.Equal(HttpStatusCode.BadGateway, reply.StatusCode);
    }

    [Fact]
    public async Task An_interim_answer_followed_by_a_blocked_redirect_is_still_blocked()
    {
        // 100 Continue and then a redirect to an address that is not http: the interim answer is passed over, the redirect is refused
        using var site = new Site(_ => "HTTP/1.1 100 Continue\r\n\r\nHTTP/1.1 302 Found\r\nLocation: ftp://127.0.0.1/x\r\nConnection: close\r\nContent-Length: 0\r\n\r\n");
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(site.At("127.0.0.1", "/a"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Single(blocked);
    }

    [Fact]
    public async Task A_site_that_never_answers_is_a_bad_gateway_after_the_timeout()
    {
        // a listener that accepts and says nothing
        using var silent = new TcpListener(IPAddress.Loopback, 0);
        silent.Start();
        // the accepted connections are kept: a connection nobody refers to is closed by the garbage collector, and the gate would then see the site
        // hang up (and answer nothing) instead of the site staying silent
        var held = new ConcurrentQueue<TcpClient>();
        _ = Task.Run(async () => { try { while (true) held.Enqueue(await silent.AcceptTcpClientAsync()); } catch (Exception e) when (e is ObjectDisposedException or SocketException) { } });
        var timeout = TimeSpan.FromSeconds(1);
        using var gate = new SiteGate(s => s == "127.0.0.1", _ => { }, TestGate.Token, upstreamTimeout: timeout, allowLocal: () => true);
        using var client = Through(gate);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        // garbage collections all through the wait: the site must stay silent whatever the collector does
        using var answered = new CancellationTokenSource();
        var pressure = Task.Run(async () => { while (!answered.IsCancellationRequested) { GC.Collect(); GC.WaitForPendingFinalizers(); await Task.Delay(50); } });
        using var reply = await client.GetAsync($"http://127.0.0.1:{((IPEndPoint)silent.LocalEndpoint).Port}/a");
        Assert.Equal(HttpStatusCode.BadGateway, reply.StatusCode);
        Assert.True(clock.Elapsed >= timeout * 0.7, "it waited for the timeout and did not give up early");
        answered.Cancel();
        await pressure;
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(20), "it gave up");
        foreach (var each in held) each.Dispose();
    }

    [Fact]
    public async Task Connections_past_the_limit_are_closed_at_once_and_a_freed_place_is_used_again()
    {
        using var site = new Site(_ => Ok("x"));
        using var gate = new SiteGate(s => s == "127.0.0.1", _ => { }, TestGate.Token, maxConnections: 2, allowLocal: () => true);
        var held = new List<TcpClient>();
        for (int i = 0; i < 2; i++)
        {
            var c = new TcpClient();
            await c.ConnectAsync(gate.Proxy.Host, gate.Proxy.Port);
            held.Add(c);   // sends nothing: holds its place
        }
        await Task.Delay(300);
        using var third = new TcpClient();
        await third.ConnectAsync(gate.Proxy.Host, gate.Proxy.Port);
        var buffer = new byte[16];
        var read = third.GetStream().ReadAsync(buffer).AsTask();
        Assert.True(await Task.WhenAny(read, Task.Delay(5000)) == read, "the third connection was closed");
        Assert.Equal(0, await read);
        foreach (var c in held) c.Dispose();
        // places free again: an ordinary request goes through
        await Task.Delay(300);
        using var client = Through(gate);
        Assert.Equal("x", await client.GetStringAsync(site.At("127.0.0.1", "/a")));
    }

    [Fact]
    public async Task A_tunnel_request_is_reported_as_an_https_address_and_never_connects()
    {
        using var site = new Site(_ => Ok("x"));
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(_ => true, blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(gate.Proxy.Host, gate.Proxy.Port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT cdn.example.org:443 HTTP/1.1\r\nHost: cdn.example.org:443\r\n{TestGate.Header}\r\n"));
        var buffer = new byte[64];
        int n = await stream.ReadAsync(buffer);
        Assert.StartsWith("HTTP/1.1 403", Encoding.ASCII.GetString(buffer, 0, n));
        var told = Assert.Single(blocked);
        Assert.Equal("https", told.Scheme);
        Assert.Equal("cdn.example.org", told.Host);
        Assert.Equal(0, site.Requests);
    }

    [Fact]
    public async Task A_tunnel_request_is_refused_and_never_connects()
    {
        using var site = new Site(_ => Ok("x"));
        using var gate = new SiteGate(_ => true, _ => { }, TestGate.Token, allowLocal: () => true);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(gate.Proxy.Host, gate.Proxy.Port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"CONNECT 127.0.0.1:{site.Port} HTTP/1.1\r\nHost: 127.0.0.1:{site.Port}\r\n{TestGate.Header}\r\n"));
        var buffer = new byte[64];
        int n = await stream.ReadAsync(buffer);
        Assert.StartsWith("HTTP/1.1 4", Encoding.ASCII.GetString(buffer, 0, n));
        Assert.Equal(0, site.Requests);
    }

    [Theory]
    [InlineData("HTTP/1.1 302 Found\nLocation: rtsp://127.0.0.1/x\r\nContent-Length: 0\r\n\r\n")]       // a bare line feed ends the status line
    [InlineData("HTTP/1.1 302 Found\r\nLocation : http://localhost:1/x\r\nContent-Length: 0\r\n\r\n")]  // a space before the colon
    [InlineData("HTTP/1.1  302 Found\r\nLocation: http://localhost:1/x\r\nContent-Length: 0\r\n\r\n")]  // two spaces in the status line
    [InlineData("HTTP/1.1 302 Found\r\nLocation: /ok\r\nLocation: http://localhost:1/x\r\nContent-Length: 0\r\n\r\n")]  // the last of two Location headers
    [InlineData("garbage\r\nContent-Length: 0\r\n\r\n")]                                               // a status line that cannot be read
    public async Task A_redirect_written_in_an_unusual_way_is_still_stopped(string answer)
    {
        using var first = new Site(_ => answer);
        var blocked = new ConcurrentQueue<Uri>();
        using var gate = new SiteGate(s => s == "127.0.0.1", blocked.Enqueue, TestGate.Token, allowLocal: () => true);
        using var client = Through(gate);
        using var reply = await client.GetAsync(first.At("127.0.0.1", "/a"));
        Assert.Equal(HttpStatusCode.Forbidden, reply.StatusCode);
        Assert.Single(blocked);
    }
}
