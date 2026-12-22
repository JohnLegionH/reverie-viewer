// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Collections.Concurrent;
using System.Net;
using System.Net.Http;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using Viewer.Core.Media.Helper;
using Xunit;

namespace Viewer.Core.Tests.Media;

/// <summary>
/// Test certificates, made in memory: a root and leaves it signs. Nothing is written to a store or to disk; a test hands the root to the gate it
/// builds (the gate adds it to its trust for that gate alone) or leaves it out, and the machine's own trust is never touched.
/// </summary>
internal static class TestCertificates
{
    public static X509Certificate2 Root(string name = "Test Root")
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + name, key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(true, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign, true));
        var now = DateTimeOffset.UtcNow;
        using var made = request.CreateSelfSigned(now.AddDays(-60), now.AddDays(60));
        return X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null);
    }

    /// <summary>A server certificate for the given names (and the loopback address), signed by <paramref name="root"/>, valid for the given span.</summary>
    public static X509Certificate2 Leaf(X509Certificate2 root, string[] names, DateTimeOffset from, DateTimeOffset to)
    {
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=" + names[0], key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment, true));
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.1")], false));
        var alt = new SubjectAlternativeNameBuilder();
        foreach (var name in names) alt.AddDnsName(name);
        alt.AddIpAddress(IPAddress.Loopback);
        request.CertificateExtensions.Add(alt.Build());
        var serial = new byte[8];
        RandomNumberGenerator.Fill(serial);
        serial[0] &= 0x7f;
        using var signed = request.Create(root, from, to, serial);
        using var withKey = signed.CopyWithPrivateKey(key);
        // the key goes through a PKCS#12 round trip so that the platform's own TLS (Windows) can use it
        return X509CertificateLoader.LoadPkcs12(withKey.Export(X509ContentType.Pfx), null);
    }

    public static X509Certificate2Collection Trusting(X509Certificate2 root) => [X509CertificateLoader.LoadCertificate(root.RawData)];
}

/// <summary>A small https server on the loopback address: what a request is answered with is the test's; <c>Requests</c> counts requests that arrived over a finished handshake.</summary>
internal sealed class TlsSite : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly X509Certificate2 _certificate;
    private int _requests, _handshakes, _handshakeFailures;
    public readonly ConcurrentQueue<string> Heads = new();

    public TlsSite(X509Certificate2 certificate, Func<string, string> answer)
        : this(certificate, head => Encoding.ASCII.GetBytes(answer(head.Split(' ')[1])), bytes: true) { }

    /// <param name="answer">For a request's whole head, the bytes to answer with (the head, then the body).</param>
    public TlsSite(X509Certificate2 certificate, Func<string, byte[]> answer, bool bytes)
    {
        _certificate = certificate;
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
                            using var tls = new SslStream(c.GetStream(), false);
                            try { await tls.AuthenticateAsServerAsync(_certificate); }
                            catch (Exception e) when (e is AuthenticationException or IOException) { Interlocked.Increment(ref _handshakeFailures); return; }
                            Interlocked.Increment(ref _handshakes);
                            var head = new StringBuilder();
                            var one = new byte[1];
                            while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                                if (await tls.ReadAsync(one, _stop.Token) == 0) return; else head.Append((char)one[0]);
                            Interlocked.Increment(ref _requests);
                            Heads.Enqueue(head.ToString().Replace("\r\n", " / "));
                            await tls.WriteAsync(answer(head.ToString()), _stop.Token);
                            await tls.FlushAsync(_stop.Token);
                        }
                        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException or AuthenticationException) { }
                    });
                }
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
        });
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
    public int Requests => Volatile.Read(ref _requests);
    public int Handshakes => Volatile.Read(ref _handshakes);
    public int HandshakeFailures => Volatile.Read(ref _handshakeFailures);
    public Uri At(string host, string path) => new($"https://{host}:{Port}{path}");
    public void Dispose() { _stop.Cancel(); _listener.Stop(); }
}

/// <summary>
/// An https address played through the gate: the gate fetches it itself with the platform's TLS and certificate checks, the engine talks plain http
/// to the gate. A certificate that fails the checks is refused before a byte of the request is sent; the test certificates are trusted by the gate
/// under test only.
/// </summary>
public sealed class HttpsGateTests
{
    private static readonly DateTimeOffset Now = DateTimeOffset.UtcNow;

    private static string Ok(string body) => $"HTTP/1.1 200 OK\r\nContent-Type: text/plain\r\nConnection: close\r\nContent-Length: {body.Length}\r\n\r\n{body}";
    private static string Moved(Uri to) => $"HTTP/1.1 302 Found\r\nLocation: {to}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n";

    private static HttpClient Through(SiteGate gate) =>
        new(new HttpClientHandler { Proxy = TestGate.Proxy(gate), UseProxy = true, AllowAutoRedirect = false }) { Timeout = TimeSpan.FromSeconds(20) };

    private static Uri Engine(Uri https) => SiteGate.ForEngine(https) ?? throw new InvalidOperationException("no engine address for " + https);

    private sealed class Rig : IDisposable
    {
        public readonly X509Certificate2 Root = TestCertificates.Root();
        public readonly List<Uri> Blocked = [];
        public readonly List<(Uri Address, GateRefusal Why)> Refused = [];
        public SiteGate Gate = null!;
        public HttpClient Client = null!;

        public Rig Start(Func<string, bool> allowed, bool trustRoot = true)
        {
            Gate = new SiteGate(allowed, a => { lock (Blocked) Blocked.Add(a); }, TestGate.Token, refused: (a, why) => { lock (Refused) Refused.Add((a, why)); },
                testRoots: trustRoot ? TestCertificates.Trusting(Root) : null, allowLocal: () => true);
            Client = Through(Gate);
            return this;
        }

        public X509Certificate2 Good(params string[] names) => TestCertificates.Leaf(Root, names, Now.AddDays(-1), Now.AddDays(30));
        public void Dispose() { Client?.Dispose(); Gate?.Dispose(); Root.Dispose(); }
    }

    [Fact]
    public void An_https_address_is_given_to_the_engine_as_plain_http_with_the_reserved_suffix_and_only_that_way()
    {
        Assert.Equal("http://example.org.https.invalid/a/b.mp4?x=1", SiteGate.ForEngine(new Uri("https://example.org/a/b.mp4?x=1"))?.AbsoluteUri);
        Assert.Equal("http://example.org.https.invalid:8443/c", SiteGate.ForEngine(new Uri("https://Example.org:8443/c"))?.AbsoluteUri);
        Assert.Equal("http://example.org/a", SiteGate.ForEngine(new Uri("http://example.org/a"))?.AbsoluteUri);
        Assert.Equal("http://192.0.2.7.https.invalid/a", SiteGate.ForEngine(new Uri("https://192.0.2.7/a"))?.AbsoluteUri);
        // not carried: an IPv6 host has no room for the suffix, port 80 on https would read as http's own default; nothing but http and https at all
        Assert.Null(SiteGate.ForEngine(new Uri("https://[2001:db8::1]/a")));
        Assert.Null(SiteGate.ForEngine(new Uri("https://example.org:80/a")));
        Assert.Null(SiteGate.ForEngine(new Uri("ftp://example.org/a")));
        Assert.Null(SiteGate.ForEngine(new Uri("file:///a")));
    }

    [Fact]
    public async Task A_good_certificate_plays_the_address_fetched_by_the_gate_with_the_right_host_name()
    {
        using var rig = new Rig();
        using var site = new TlsSite(rig.Good("localhost"), path => Ok("secure " + path));
        rig.Start(s => s == "localhost");
        Assert.Equal("secure /a?x=1", await rig.Client.GetStringAsync(Engine(site.At("localhost", "/a?x=1"))));
        Assert.Equal(1, site.Requests);
        Assert.Contains($"Host: localhost:{site.Port} /", site.Heads.Single());
        Assert.Empty(rig.Blocked);
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task An_expired_certificate_is_refused_with_no_request_made()
    {
        using var rig = new Rig();
        using var site = new TlsSite(TestCertificates.Leaf(rig.Root, ["localhost"], Now.AddDays(-30), Now.AddDays(-1)), path => Ok("must not be read"));
        rig.Start(s => s == "localhost");
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/clip.mp4")));
        Assert.False(answer.IsSuccessStatusCode);
        Assert.Empty(await answer.Content.ReadAsByteArrayAsync());
        Assert.Equal(0, site.Requests);
        Assert.Equal([(site.At("localhost", "/clip.mp4"), GateRefusal.Certificate)], rig.Refused);
    }

    [Fact]
    public async Task A_certificate_for_another_name_is_refused_with_no_request_made()
    {
        using var rig = new Rig();
        using var site = new TlsSite(rig.Good("other.example.org"), path => Ok("must not be read"));
        rig.Start(s => s == "localhost");
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/clip.mp4")));
        Assert.False(answer.IsSuccessStatusCode);
        Assert.Equal(0, site.Requests);
        Assert.Equal([(site.At("localhost", "/clip.mp4"), GateRefusal.Certificate)], rig.Refused);
    }

    [Fact]
    public async Task A_certificate_nobody_the_gate_trusts_signed_is_refused_with_no_request_made()
    {
        using var rig = new Rig();
        using var stranger = TestCertificates.Root("Stranger Root");
        using var site = new TlsSite(TestCertificates.Leaf(stranger, ["localhost"], Now.AddDays(-1), Now.AddDays(30)), path => Ok("must not be read"));
        rig.Start(s => s == "localhost");
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/clip.mp4")));
        Assert.False(answer.IsSuccessStatusCode);
        Assert.Equal(0, site.Requests);
        Assert.Equal([(site.At("localhost", "/clip.mp4"), GateRefusal.Certificate)], rig.Refused);
    }

    [Fact]
    public async Task A_certificate_signed_by_a_root_that_is_not_trusted_on_this_machine_is_refused_when_the_gate_is_given_no_test_root()
    {
        // the proof that the test root is trusted by the gate under test alone: without it the same certificate fails the platform's own checks
        using var rig = new Rig();
        using var site = new TlsSite(rig.Good("localhost"), path => Ok("must not be read"));
        rig.Start(s => s == "localhost", trustRoot: false);
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/clip.mp4")));
        Assert.False(answer.IsSuccessStatusCode);
        Assert.Equal(0, site.Requests);
        Assert.Single(rig.Refused);
    }

    [Fact]
    public async Task A_self_signed_certificate_is_refused_with_no_request_made()
    {
        using var rig = new Rig();
        using var key = RSA.Create(2048);
        var request = new CertificateRequest("CN=localhost", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        var alt = new SubjectAlternativeNameBuilder();
        alt.AddDnsName("localhost");
        request.CertificateExtensions.Add(alt.Build());
        using var made = request.CreateSelfSigned(Now.AddDays(-1), Now.AddDays(30));
        using var site = new TlsSite(X509CertificateLoader.LoadPkcs12(made.Export(X509ContentType.Pfx), null), path => Ok("must not be read"));
        rig.Start(s => s == "localhost");
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/clip.mp4")));
        Assert.False(answer.IsSuccessStatusCode);
        Assert.Equal(0, site.Requests);
        Assert.Single(rig.Refused);
    }

    [Fact]
    public async Task A_site_that_is_not_allowed_is_not_connected_to_and_is_reported_as_a_site_to_ask_about()
    {
        using var rig = new Rig();
        using var site = new TlsSite(rig.Good("localhost"), path => Ok("must not be read"));
        rig.Start(_ => false);
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/clip.mp4")));
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal(0, site.Handshakes + site.HandshakeFailures);
        Assert.Equal([site.At("localhost", "/clip.mp4")], rig.Blocked);
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task A_redirect_from_https_to_a_site_that_is_not_allowed_stops_there_and_asks_with_nothing_requested_from_it()
    {
        using var rig = new Rig();
        using var far = new TlsSite(rig.Good("127.0.0.1"), path => Ok("must not be read"));
        using var site = new TlsSite(rig.Good("localhost"), path => Moved(far.At("127.0.0.1", "/x.mp4")));
        rig.Start(s => s == "localhost");
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/a.mp4")));
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal([far.At("127.0.0.1", "/x.mp4")], rig.Blocked);
        Assert.Equal(0, far.Handshakes + far.HandshakeFailures);
    }

    [Fact]
    public async Task A_redirect_from_https_to_an_allowed_https_site_comes_back_through_the_gate_and_is_followed()
    {
        using var rig = new Rig();
        using var far = new TlsSite(rig.Good("127.0.0.1"), path => Ok("far " + path));
        using var site = new TlsSite(rig.Good("localhost"), path => Moved(far.At("127.0.0.1", "/x.mp4")));
        rig.Start(s => s is "localhost" or "127.0.0.1");
        var first = await rig.Client.GetAsync(Engine(site.At("localhost", "/a.mp4")));
        Assert.Equal(HttpStatusCode.Found, first.StatusCode);
        var again = first.Headers.Location!;
        Assert.Equal($"http://127.0.0.1.https.invalid:{far.Port}/x.mp4", again.AbsoluteUri);   // the engine is sent back to the gate, not to the site
        Assert.Equal("far /x.mp4", await rig.Client.GetStringAsync(again));
        Assert.Equal(1, far.Requests);
    }

    [Fact]
    public async Task A_relative_redirect_on_https_stays_on_https_through_the_gate()
    {
        using var rig = new Rig();
        using var site = new TlsSite(rig.Good("localhost"), path => path == "/a.mp4" ? "HTTP/1.1 302 Found\r\nLocation: /b/c.mp4\r\nConnection: close\r\nContent-Length: 0\r\n\r\n" : Ok("at " + path));
        rig.Start(s => s == "localhost");
        var first = await rig.Client.GetAsync(Engine(site.At("localhost", "/a.mp4")));
        Assert.Equal($"http://localhost.https.invalid:{site.Port}/b/c.mp4", first.Headers.Location!.AbsoluteUri);
        Assert.Equal("at /b/c.mp4", await rig.Client.GetStringAsync(first.Headers.Location));
    }

    [Fact]
    public async Task A_redirect_from_https_down_to_plain_http_on_the_same_site_is_refused_and_nothing_is_requested_over_http()
    {
        using var rig = new Rig();
        int plain = 0;
        using var plainSite = new PlainCounter(() => Interlocked.Increment(ref plain));
        using var site = new TlsSite(rig.Good("localhost"), path => Moved(new Uri($"http://localhost:{plainSite.Port}/x.mp4")));
        rig.Start(s => s == "localhost");
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/a.mp4")));
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal([(new Uri($"http://localhost:{plainSite.Port}/x.mp4"), GateRefusal.Downgrade)], rig.Refused);
        Assert.Empty(rig.Blocked);   // not a question: the site is allowed, the downgrade is what is refused
        Assert.Equal(0, Volatile.Read(ref plain));
    }

    [Fact]
    public async Task A_redirect_from_plain_http_up_to_https_on_the_same_site_is_followed_through_the_gate()
    {
        using var rig = new Rig();
        using var site = new TlsSite(rig.Good("localhost"), path => Ok("secure " + path));
        using var plain = new PlainRedirect(() => site.At("localhost", "/x.mp4"));
        rig.Start(s => s == "localhost");
        var first = await rig.Client.GetAsync(new Uri($"http://localhost:{plain.Port}/a.mp4"));
        Assert.Equal(HttpStatusCode.Found, first.StatusCode);
        Assert.Equal($"http://localhost.https.invalid:{site.Port}/x.mp4", first.Headers.Location!.AbsoluteUri);
        Assert.Equal("secure /x.mp4", await rig.Client.GetStringAsync(first.Headers.Location));
    }

    [Fact]
    public async Task A_redirect_from_https_to_another_scheme_is_not_followed()
    {
        using var rig = new Rig();
        using var site = new TlsSite(rig.Good("localhost"), path => Moved(new Uri("ftp://localhost/x.mp4")));
        rig.Start(s => s == "localhost");
        var answer = await rig.Client.GetAsync(Engine(site.At("localhost", "/a.mp4")));
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
    }

    [Fact]
    public async Task The_body_of_a_good_https_answer_is_passed_on_whole()
    {
        using var rig = new Rig();
        string body = new string('x', 200_000);
        using var site = new TlsSite(rig.Good("localhost"), path => Ok(body));
        rig.Start(s => s == "localhost");
        Assert.Equal(body, await rig.Client.GetStringAsync(Engine(site.At("localhost", "/big.mp4"))));
    }

    [Fact]
    public void An_address_the_gate_cannot_carry_is_null_and_never_throws()
    {
        Assert.Null(SiteGate.ForEngine(new Uri("http://evil.example.org.https.invalid/a")));   // already marked: not an address to play
        string[] odd = ["https://example.org./a", "https://" + new string('a', 63) + "." + new string('b', 63) + "." + new string('c', 63) + "." + new string('d', 60) + ".org/x"];
        foreach (var text in odd)
            if (Uri.TryCreate(text, UriKind.Absolute, out var uri))
                _ = SiteGate.ForEngine(uri);   // a result or null, not an exception
    }

    [Fact]
    public async Task A_site_fetched_over_https_is_not_fetched_over_plain_http_afterwards_by_the_same_gate()
    {
        using var rig = new Rig();
        int plain = 0;
        using var plainSite = new PlainCounter(() => Interlocked.Increment(ref plain));
        using var site = new TlsSite(rig.Good("localhost"), path => Ok("secure"));
        rig.Start(s => s == "localhost");
        Assert.Equal("secure", await rig.Client.GetStringAsync(Engine(site.At("localhost", "/a.mp4"))));
        var answer = await rig.Client.GetAsync($"http://localhost:{plainSite.Port}/x.mp4");   // as a playlist entry or a second redirect hop would ask
        Assert.Equal(HttpStatusCode.Forbidden, answer.StatusCode);
        Assert.Equal(0, Volatile.Read(ref plain));
        Assert.Contains(rig.Refused, r => r.Why == GateRefusal.Downgrade);
    }

    [Fact]
    public async Task A_server_that_does_not_speak_tls_is_a_bad_gateway_not_a_certificate_refusal()
    {
        using var rig = new Rig();
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    using var c = await listener.AcceptTcpClientAsync();
                    var hello = new byte[4096];
                    _ = await c.GetStream().ReadAsync(hello);   // the TLS hello, read, so the close below is a clean one
                    await c.GetStream().WriteAsync(Encoding.ASCII.GetBytes("HTTP/1.1 200 OK\r\nContent-Length: 0\r\n\r\nplain text, not a TLS answer, long enough to be read as a record header"));
                }
                catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { }
            });
            rig.Start(s => s == "localhost");
            var answer = await rig.Client.GetAsync(Engine(new Uri($"https://localhost:{((IPEndPoint)listener.LocalEndpoint).Port}/a.mp4")));
            Assert.False(answer.IsSuccessStatusCode);
        }
        finally { listener.Stop(); }
        Assert.Empty(rig.Refused);
    }

    [Fact]
    public async Task A_tunnel_request_is_still_never_made()
    {
        using var rig = new Rig();
        rig.Start(_ => true);
        using var tcp = new TcpClient();
        await tcp.ConnectAsync(rig.Gate.Proxy.Host, rig.Gate.Proxy.Port);
        var stream = tcp.GetStream();
        await stream.WriteAsync(Encoding.ASCII.GetBytes("CONNECT localhost:443 HTTP/1.1\r\nHost: localhost:443\r\n" + TestGate.Header + "\r\n"));
        var buffer = new byte[64];
        int n = await stream.ReadAsync(buffer);
        Assert.StartsWith("HTTP/1.1 403", Encoding.ASCII.GetString(buffer, 0, n));
    }

    /// <summary>A plain http server that only counts the requests it gets.</summary>
    private sealed class PlainCounter : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public PlainCounter(Action requested)
        {
            _listener.Start();
            _ = Task.Run(async () =>
            {
                try
                {
                    while (true)
                    {
                        using var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                        requested();
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }

    /// <summary>A plain http server that answers every request with a redirect.</summary>
    private sealed class PlainRedirect : IDisposable
    {
        private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
        private readonly CancellationTokenSource _stop = new();

        public PlainRedirect(Func<Uri> to)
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
                                await stream.WriteAsync(Encoding.ASCII.GetBytes(Moved(to())), _stop.Token);
                            }
                            catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException) { }
                        });
                    }
                }
                catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
            });
        }

        public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;
        public void Dispose() { _stop.Cancel(); _listener.Stop(); }
    }
}
