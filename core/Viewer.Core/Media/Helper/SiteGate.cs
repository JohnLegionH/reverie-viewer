// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Viewer.Core.Media.Helper;

/// <summary>Why the gate refused to go on with an address (not asked about: the person's answer for the site cannot change it). <see cref="ErrorAnswer"/>: the site answered a judged address with an error status (4xx or 5xx) or a redirect that names nowhere to go. <see cref="LocalAddress"/>: the address leads to the person's own network (see <see cref="LocalAddresses"/>) and the person has not allowed that. <see cref="LocalStopped"/>: the gate had fetched from such an address while it was allowed, and the person has switched that off since.</summary>
public enum GateRefusal { Certificate, Downgrade, NotVideo, ErrorAnswer, LocalAddress, LocalStopped }

/// <summary>
/// A plain http proxy on the loopback address that a video engine fetches through, so that the engine can only reach sites the person has allowed.
/// A request for a site that is not allowed is not forwarded (no connection is made to it) and is reported through <c>blocked</c>; a redirect
/// that names such a site is not passed on to the engine but reported the same way. Same-site requests and redirects pass.
/// Only GET and HEAD of absolute http addresses pass; a tunnel (CONNECT) never does.
/// An https address is fetched by the gate itself (see <see cref="ForEngine"/>): the engine speaks plain http to the gate and the gate speaks TLS to the
/// site, with the platform's own certificate checks (the operating system's trust, expiry and the host name) and no way around them: a certificate that
/// fails them ends the request before any byte of it is sent, and is told through <c>refused</c>. An https answer that redirects to plain http on the same
/// site is refused the same way (a downgrade); a redirect to another site is asked about like any other. A site is a host name: the port is not part of it,
/// and a name that resolves to a local address (see <see cref="LocalAddresses"/>) is refused with no connection unless the person switched on "Allow media from my own network" (<c>allowLocal</c>); with that on it is reached once the person has allowed the name. A name is looked up once for a request, every address it gave is checked, and the connection goes to those addresses. Every upstream request asks for the
/// connection to be closed after the answer, so the engine's request is the only one on a connection.
/// </summary>
public sealed class SiteGate : IDisposable
{
    private const int MaxHead = 16 * 1024;
    private const int MaxInterim = 16;
    private const int DefaultMaxConnections = 64;
    private static readonly TimeSpan DefaultUpstreamTimeout = TimeSpan.FromSeconds(30);
    private static bool NotPassedOn(string header) => header is "host" or "proxy-connection" or "proxy-authorization" or "connection" or "keep-alive" or "te" or "upgrade";

    /// <summary>The host-name suffix that marks an address the engine was given as plain http but that the gate fetches over https (.invalid is reserved and never resolves).</summary>
    internal const string HttpsMark = ".https.invalid";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, bool> _allowed;
    private readonly Action<Uri> _blocked;
    private readonly TimeSpan _timeout;
    private readonly int _maxConnections;
    private readonly Action<Uri, GateRefusal>? _refused;
    private readonly X509Certificate2Collection? _testRoots;
    private readonly bool _judgeType;
    private readonly Func<bool> _allowLocal;
    private const string TokenUser = "reverie";
    private readonly string? _token;
    private readonly Func<IPAddress, bool> _isLocal;
    private readonly Func<string, CancellationToken, Task<IPAddress[]>> _resolver;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, bool> _httpsHosts = new();
    private int _connections;
    private static readonly TimeSpan SwitchLook = TimeSpan.FromMilliseconds(100);
    // the connections to the person's own network that are open (the site's side, with the engine's side and the address), and the address last
    // fetched from there while nothing has been fetched from a public address since
    private readonly System.Collections.Concurrent.ConcurrentDictionary<TcpClient, (TcpClient Engine, Uri Target)> _localConnections = new();
    private Uri? _servedLocal;
    // something was fetched from the person's own network and LeftOwnNetwork has not been told since; and whether public media has arrived since
    private int _wasHome;
    private volatile bool _publicLast;
    private int _watching;

    /// <param name="allowed">Whether a site (a host name in lower case) may be fetched; called from several threads.</param>
    /// <param name="upstreamTimeout">How long a client may take to send its request, and a site to connect and to answer with its head (default 30 s); the body that follows has no limit, a stream may last for hours.</param>
    /// <param name="maxConnections">How many connections are served at once; one past that is closed at once.</param>
    /// <param name="blocked">Told the address of every request or redirect that was stopped because of its site; called from several threads.</param>
    /// <param name="refused">Told the address of every https request whose certificate failed the checks, and of every redirect from https down to plain http on the same site; called from several threads.</param>
    /// <param name="testRoots">Extra roots to trust, for a test that serves a certificate of its own; null (always, outside tests) leaves the operating system's own trust alone. The roots count for this gate only; nothing is installed.</param>
    /// <param name="allowLocal">Whether an address on the person's own network (loopback, private, link-local and the like: see <see cref="LocalAddresses"/>) may be reached; null or false (the default) refuses it before any connection is made. Read for every request, so a change takes effect at once.</param>
    /// <param name="resolver">How a host name is turned into addresses (default: the system's lookup); a test puts its own here. A name is looked up once for a request, and the gate connects only to an address it has checked.</param>
    /// <param name="isLocal">Which addresses count as local (default: <see cref="LocalAddresses.IsLocal"/>); a test that has only loopback addresses to serve from puts its own here.</param>
    /// <param name="token">The session's token: a request that does not carry it as Basic proxy credentials (see <see cref="EngineProxy"/>) is answered 407 and nothing else is done with it, so another program on the computer cannot fetch through this gate. With none, or an empty one, every request is answered so.</param>
    /// <param name="judgeType">True for an address that did not name a video file: an answer is not passed on, not one byte of it, and is told through <c>refused</c> as <see cref="GateRefusal.NotVideo"/>, unless it is a redirect that names where it goes or a success (any 2xx, or 101) whose Content-Type says video (see <see cref="IsVideoType"/>); so a 4xx or 5xx answer, a redirect with no Location and a success of another type are all refused. False (the default) passes answers on as before.</param>
    public SiteGate(Func<string, bool> allowed, Action<Uri> blocked, string? token, TimeSpan? upstreamTimeout = null, int maxConnections = DefaultMaxConnections,
        Action<Uri, GateRefusal>? refused = null, X509Certificate2Collection? testRoots = null, bool judgeType = false,
        Func<bool>? allowLocal = null, Func<string, CancellationToken, Task<IPAddress[]>>? resolver = null, Func<IPAddress, bool>? isLocal = null)
    {
        (_allowed, _blocked, _refused, _testRoots, _judgeType) = (allowed, blocked, refused, testRoots, judgeType);
        (_allowLocal, _resolver, _isLocal) = (allowLocal ?? (() => false), resolver ?? ((name, token) => Dns.GetHostAddressesAsync(name, token)), isLocal ?? LocalAddresses.IsLocal);
        _token = token;
        (_timeout, _maxConnections) = (upstreamTimeout ?? DefaultUpstreamTimeout, maxConnections);
        _listener.Start();
        _ = Task.Run(Accept);
    }

    /// <summary>
    /// The address to give the engine for one it is to play: an http address as it is; an https address as plain http with <see cref="HttpsMark"/> after the
    /// host name (port kept), which the gate takes off again and fetches over https. Null for what cannot be carried that way: an IPv6 host (no name to
    /// put the mark on), https with its port written as 80 (it would read as http's default), and any other scheme.
    /// </summary>
    public static Uri? ForEngine(Uri address)
    {
        // an http address that already carries the mark would be read by the gate as https: it is not an address to play
        if (address.Scheme == Uri.UriSchemeHttp) return address.Host.EndsWith(HttpsMark, StringComparison.OrdinalIgnoreCase) ? null : address;
        if (address.Scheme != Uri.UriSchemeHttps || address.HostNameType == UriHostNameType.IPv6 || address.Port == 80 || address.Host.Length == 0) return null;
        try { return new UriBuilder(address) { Scheme = Uri.UriSchemeHttp, Host = address.Host + HttpsMark, Port = address.IsDefaultPort ? -1 : address.Port }.Uri; }
        catch (UriFormatException) { return null; }   // a host name too long, or not one, with the mark on it
    }

    /// <summary>The address the engine's request names, as the site sees it: the mark taken off a host and https for the port that was not written.</summary>
    private static Uri Real(Uri asked)
    {
        if (!asked.Host.EndsWith(HttpsMark, StringComparison.OrdinalIgnoreCase)) return asked;
        string host = asked.Host[..^HttpsMark.Length];
        if (host.Length == 0) return asked;
        try { return new UriBuilder(asked) { Scheme = Uri.UriSchemeHttps, Host = host, Port = asked.IsDefaultPort ? -1 : asked.Port }.Uri; }
        catch (UriFormatException) { return new Uri("about:blank"); }   // never allowed
    }

    /// <summary>The address an http or https address is written as, when its host is numbers (any IPv4 form the URI parser reads, or an IPv6 one in brackets); null for a name.</summary>
    private static IPAddress? Literal(Uri address) =>
        address.HostNameType is UriHostNameType.IPv4 or UriHostNameType.IPv6 && IPAddress.TryParse(address.IdnHost, out var ip) ? ip : null;

    /// <summary>Told when the bytes of a successful answer from a public address arrive after the last fetch was from the person's own network (a
    /// redirect or a playlist that started there): what plays now is not from their network. Called from several threads.</summary>
    public Action? LeftOwnNetwork { get; set; }

    /// <summary>The address to give the engine as its http proxy.</summary>
    public Uri Proxy => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

    /// <summary>The address to give the engine as its http proxy, with the gate's token as the password the engine answers the gate's challenge with (the plain address when the gate has no token, and then admits nothing).</summary>
    public string EngineProxy => string.IsNullOrEmpty(_token) ? $"http://127.0.0.1:{Proxy.Port}" : $"http://{TokenUser}:{_token}@127.0.0.1:{Proxy.Port}";

    /// <summary>Whether a request's head carries the gate's token: exactly one Proxy-Authorization header, Basic, with this gate's user and token.</summary>
    private bool Admitted(string[] lines)
    {
        if (string.IsNullOrEmpty(_token)) return false;
        string? given = null;
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0 || !line[..colon].Trim().Equals("proxy-authorization", StringComparison.OrdinalIgnoreCase)) continue;
            if (given is not null) return false;
            given = line[(colon + 1)..].Trim();
        }
        if (given is null || !given.StartsWith("Basic ", StringComparison.OrdinalIgnoreCase)) return false;
        var expected = Encoding.ASCII.GetBytes(Convert.ToBase64String(Encoding.ASCII.GetBytes(TokenUser + ":" + _token)));
        return System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(Encoding.Latin1.GetBytes(given[6..].Trim()), expected);
    }

    private async Task Accept()
    {
        try
        {
            while (!_stop.IsCancellationRequested)
            {
                var client = await _listener.AcceptTcpClientAsync(_stop.Token);
                if (Interlocked.Increment(ref _connections) > _maxConnections)
                {
                    Interlocked.Decrement(ref _connections);
                    client.Dispose();
                    continue;
                }
                _ = Task.Run(async () =>
                {
                    try { await Serve(client); }
                    finally { Interlocked.Decrement(ref _connections); }
                });
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException or SocketException) { }
    }

    private async Task Serve(TcpClient client)
    {
        try
        {
            using var _ = client;
            var down = client.GetStream();
            using var wait = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            wait.CancelAfter(_timeout);
            var head = await ReadHead(down, null, wait.Token);
            if (head is null) return;
            var lines = Encoding.Latin1.GetString(head.Value.Head).Split("\r\n");
            // before anything else: a request from a program that does not know the token learns nothing, and nothing is reported, looked up or fetched for it
            if (!Admitted(lines))
            {
                await down.WriteAsync("HTTP/1.1 407 Proxy Authentication Required\r\nProxy-Authenticate: Basic realm=\"media\"\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"u8.ToArray(), _stop.Token);
                return;
            }
            var request = lines[0].Split(' ');
            if (request.Length == 3 && request[0] == "CONNECT" && Uri.TryCreate("https://" + request[1], UriKind.Absolute, out var tunnel) && tunnel.Host.Length > 0)
            {
                // a tunnel (https): the person is told it is not played, never asked
                _blocked(tunnel);
                await Reply(down, 403);
                return;
            }
            if (request.Length != 3 || request[0] is not ("GET" or "HEAD")) { await Reply(down, 405); return; }
            if (!Uri.TryCreate(request[1], UriKind.Absolute, out var asked) || asked.Scheme != Uri.UriSchemeHttp || asked.Host.Length == 0) { await Reply(down, 403); return; }
            // an address marked as https is fetched over TLS; everywhere below, target is the address as the site sees it
            var target = Real(asked);
            bool secure = target.Scheme == Uri.UriSchemeHttps;
            // read once: the answer holds for this whole request (the person may switch it between two requests)
            bool local = _allowLocal();
            var literal = Literal(target);
            // an address written as numbers that leads to the person's own network is refused outright: not asked about, nothing looked up or connected
            if (!local && literal is not null && _isLocal(literal))
            {
                _refused?.Invoke(target, GateRefusal.LocalAddress);
                await Reply(down, 403);
                return;
            }
            if (!_allowed(target.Host.ToLowerInvariant()))
            {
                _blocked(target);
                await Reply(down, 403);
                return;
            }
            // a site this gate has fetched over https is not fetched over plain http afterwards (a redirect chain or a playlist entry cannot step down)
            if (!secure && _httpsHosts.ContainsKey(target.Host.ToLowerInvariant()))
            {
                _refused?.Invoke(target, GateRefusal.Downgrade);
                await Reply(down, 403);
                return;
            }
            var up = new StringBuilder($"{request[0]} {target.PathAndQuery} HTTP/1.1\r\nHost: {target.Authority}\r\n");
            foreach (var line in lines.Skip(1))
            {
                int colon = line.IndexOf(':');
                if (colon > 0 && !NotPassedOn(line[..colon].Trim().ToLowerInvariant())) up.Append(line).Append("\r\n");
            }
            up.Append("Connection: close\r\n\r\n");
            using var upstream = new TcpClient();
            using var forget = new Forget(this, upstream);
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(_timeout);
            bool home = false;
            (byte[] Head, byte[] Extra)? answer;
            Stream origin;
            var certificateErrors = System.Net.Security.SslPolicyErrors.None;
            try
            {
                // the name is looked up once, every address it gave is checked, and the connection goes to those very addresses: a name that answers
                // differently the next time it is asked changes nothing for this request
                IPAddress[] addresses = literal is not null ? new[] { literal } : await _resolver(target.IdnHost, limit.Token);
                if (addresses.Length == 0) throw new SocketException((int)SocketError.HostNotFound);
                if (!local && addresses.Any(_isLocal))
                {
                    _refused?.Invoke(target, GateRefusal.LocalAddress);
                    await Reply(down, 403);
                    return;
                }
                home = addresses.Any(_isLocal);
                if (home)
                {
                    // read again: the lookup can take a while, and the person may have switched this off while it ran
                    if (!_allowLocal())
                    {
                        _refused?.Invoke(target, GateRefusal.LocalAddress);
                        await Reply(down, 403);
                        return;
                    }
                    FromOwnNetwork(target, upstream, client);
                }
                await upstream.ConnectAsync(addresses, target.Port, limit.Token);
                origin = upstream.GetStream();
                if (secure)
                {
                    try { origin = await Handshake(origin, target, limit.Token, errors => certificateErrors = errors); }
                    catch (AuthenticationException)
                    {
                        // the certificate (or the protocol) failed the platform's checks: nothing was sent, and there is no way on from here.
                        // (A connection that merely drops during the handshake is an IOException: it ends this request like any other dropped
                        // connection and is not reported as a certificate failure.)
                        if (certificateErrors != System.Net.Security.SslPolicyErrors.None) _refused?.Invoke(target, GateRefusal.Certificate);
                        await Reply(down, certificateErrors != System.Net.Security.SslPolicyErrors.None ? 403 : 502);
                        return;
                    }
                    _httpsHosts[target.Host.ToLowerInvariant()] = true;
                }
                await origin.WriteAsync(Encoding.Latin1.GetBytes(up.ToString()), limit.Token);
                answer = await ReadHead(origin, null, limit.Token);
                // an interim answer (100 Continue, 102 Processing, 103 Early Hints; RFC 9110 section 15.2) is not the answer: it is passed over, not
                // forwarded, and the final answer that follows is the one checked and passed on. A server that never gets to a final one is a bad gateway.
                for (int interim = 0; answer is { } shown && IsInterim(shown.Head); interim++)
                {
                    if (interim == MaxInterim) { await Reply(down, 502); return; }
                    answer = await ReadHead(origin, shown.Extra, limit.Token);
                }
            }
            catch (OperationCanceledException) when (!_stop.IsCancellationRequested)
            {
                await Reply(down, 502);   // the site did not connect or answer in time
                return;
            }
            catch (Exception e) when (e is SocketException or NotSupportedException or ArgumentException)
            {
                await Reply(down, 502);   // a name that does not resolve (or is not a name), a connection refused, or no TLS on this platform
                return;
            }
            limit.CancelAfter(Timeout.InfiniteTimeSpan);   // the head is in: the body may take as long as it takes
            if (answer is null) { await Reply(down, 502); return; }
            var final = answer.Value.Head;
            var leads = Redirects(final, target);
            // a move down from https to plain http on the same site is refused outright (nothing was asked of the person: the site is allowed, the way to it is not)
            if (secure && leads.FirstOrDefault(to => to.Scheme == Uri.UriSchemeHttp && string.Equals(to.Host, target.Host, StringComparison.OrdinalIgnoreCase)) is { } downgrade)
            {
                _refused?.Invoke(downgrade, GateRefusal.Downgrade);
                await Reply(down, 403);
                return;
            }
            // a redirect to an address written as numbers on the person's own network is not passed on and not asked about (a name is judged when it is looked up, on the request that follows)
            if (!local && leads.FirstOrDefault(to => Literal(to) is { } ip && _isLocal(ip)) is { } inside)
            {
                _refused?.Invoke(inside, GateRefusal.LocalAddress);
                await Reply(down, 403);
                return;
            }
            // anything else that is not http or https, or on a site that is not allowed, stops here and the person is asked about the site
            if (leads.FirstOrDefault(to => !(to.Scheme == Uri.UriSchemeHttp || to.Scheme == Uri.UriSchemeHttps && ForEngine(to) is not null) || !_allowed(to.Host.ToLowerInvariant())) is { } stopped)
            {
                _blocked(stopped);
                await Reply(down, 403);
                return;
            }
            // an address that named no video file plays only if the site's own answer says video; anything else, a missing or generic type
            // included, is refused here before a byte of the body reaches the engine
            if (_judgeType && !JudgedPlayable(final, leads.Count))
            {
                _refused?.Invoke(target, IsErrorAnswer(final, leads.Count) ? GateRefusal.ErrorAnswer : GateRefusal.NotVideo);
                await Reply(down, 403);
                return;
            }
            // a redirect to an allowed https address sends the engine back through this gate
            if (leads.Any(to => to.Scheme == Uri.UriSchemeHttps)) final = WithLocations(final, target);
            try
            {
                // only a success from a public address whose bytes are arriving says what plays now is not from their network: not a redirect,
                // not an error answer, and not an answer with no body
                bool away = !home && leads.Count == 0 && StatusCode(final) is >= 200 and <= 299;
                var first = answer.Value.Extra;
                await down.WriteAsync(final, _stop.Token);
                if (away && first.Length == 0)
                {
                    var more = new byte[4096];
                    first = more[..await origin.ReadAsync(more, _stop.Token)];
                }
                if (away && first.Length > 0)
                {
                    _publicLast = true;
                    TellIfLeft();
                }
                await down.WriteAsync(first, _stop.Token);
                await origin.CopyToAsync(down, _stop.Token);
            }
            finally
            {
                // a redirect is not media, but it is cut at switch-off for as long as its server keeps sending; once it is over, nothing is being
                // fetched from their network by it
                if (leads.Count > 0 && _localConnections.TryRemove(upstream, out var moved))
                {
                    Interlocked.CompareExchange(ref _servedLocal, null, moved.Target);
                    TellIfLeft();
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException or InvalidOperationException) { }
    }

    /// <summary>A connection to the person's own network is about to be made (it is allowed now): it is kept, so that switching that off can cut it.</summary>
    private void FromOwnNetwork(Uri target, TcpClient upstream, TcpClient engine)
    {
        _publicLast = false;
        Volatile.Write(ref _wasHome, 1);
        _localConnections[upstream] = (engine, target);
        Volatile.Write(ref _servedLocal, target);
        if (Interlocked.Exchange(ref _watching, 1) == 0) _ = Task.Run(WatchSwitch);
    }

    /// <summary>
    /// Runs from the first fetch from the person's own network: when that is switched off, what was fetched from there is reported as stopped (also
    /// with no connection open, since the engine plays on from what it has buffered) and every open connection there is cut. The report comes first, so
    /// whoever plays the video knows why the connection went.
    /// </summary>
    private async Task WatchSwitch()
    {
        try
        {
            while (true)
            {
                await Task.Delay(SwitchLook, _stop.Token);
                if (_allowLocal()) continue;
                var served = Interlocked.Exchange(ref _servedLocal, null);
                var open = new List<(TcpClient Site, TcpClient Engine)>();
                foreach (var site in _localConnections.Keys)
                    if (_localConnections.TryRemove(site, out var held))
                    {
                        open.Add((site, held.Engine));
                        served ??= held.Target;   // still open to their network, whatever was fetched since
                    }
                if (served is null) continue;
                _refused?.Invoke(served, GateRefusal.LocalStopped);
                foreach (var (site, engine) in open)
                {
                    site.Dispose();
                    engine.Dispose();
                }
            }
        }
        catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException) { }
    }

    /// <summary>Tells <see cref="LeftOwnNetwork"/> once no connection to the person's own network is open and public media has arrived since the
    /// last fetch from there: as it arrives, or when a home server that was slow to close finally has.</summary>
    private void TellIfLeft()
    {
        if (!_publicLast || !_localConnections.IsEmpty || Interlocked.Exchange(ref _wasHome, 0) == 0) return;
        Volatile.Write(ref _servedLocal, null);
        LeftOwnNetwork?.Invoke();
    }

    private sealed class Forget(SiteGate gate, TcpClient site) : IDisposable
    {
        public void Dispose()
        {
            if (gate._localConnections.TryRemove(site, out _))
                gate.TellIfLeft();
        }
    }

    /// <summary>Reads up to the end of a head; returns the head, and whatever came after it in the same reads.</summary>
    private async Task<(byte[] Head, byte[] Extra)?> ReadHead(Stream stream, byte[]? carried, CancellationToken token)
    {
        var buffer = new byte[MaxHead];
        int have = 0;
        if (carried is { Length: > 0 })
        {
            if (carried.Length > buffer.Length) return null;
            carried.CopyTo(buffer, 0);
            have = carried.Length;
        }
        while (have <= buffer.Length)
        {
            int end = buffer.AsSpan(0, have).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return (buffer[..(end + 4)], buffer[(end + 4)..have]);
            if (have == buffer.Length) return null;
            int n = await stream.ReadAsync(buffer.AsMemory(have), token);
            if (n == 0) return null;
            have += n;
        }
        return null;
    }

    /// <summary>
    /// For an address judged by its answer: whether the answer may go on to the engine. A redirect that names where it goes does (the next hop is judged in
    /// its turn); a success (any 2xx, or 101) does when its Content-Type says video; everything else does not: a 4xx or 5xx answer, a 3xx with no Location,
    /// a success of another or no type, and a status that cannot be read.
    /// </summary>
    private static bool JudgedPlayable(byte[] head, int redirectCount) => StatusCode(head) switch
    {
        >= 300 and <= 399 => redirectCount > 0,
        (>= 200 and <= 299) or 101 => IsVideoType(ContentType(head)),
        _ => false,
    };

    /// <summary>For an address judged by its answer: whether the site answered with an error (a 4xx or 5xx status, or a 3xx that names nowhere to go) and not with a page or a file of another type. Told apart so the person reads "the site answered with an error" and not "not a video".</summary>
    private static bool IsErrorAnswer(byte[] head, int redirectCount) => StatusCode(head) switch
    {
        >= 400 and <= 599 => true,
        >= 300 and <= 399 => redirectCount == 0,
        _ => false,
    };

    /// <summary>The media type of an answer's Content-Type header, in lower case without its parameters; null when there is none, it is empty, there is more than one header, or one header joins several types with commas (the engine might read another one than this gate did).</summary>
    internal static string? ContentType(byte[] head)
    {
        string? found = null;
        foreach (var line in Encoding.Latin1.GetString(head).Replace("\r", "").Split('\n').Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon <= 0 || !line[..colon].Trim().Equals("content-type", StringComparison.OrdinalIgnoreCase)) continue;
            if (found is not null) return null;
            string value = line[(colon + 1)..];
            if (HasCommaOutsideQuotes(value)) return null;   // one header that joins several types: the engine might read another one than this gate did
            found = value.Split(';')[0].Trim().ToLowerInvariant();
        }
        return string.IsNullOrEmpty(found) ? null : found;
    }

    private static bool HasCommaOutsideQuotes(string value)
    {
        bool quoted = false;
        for (int i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\' && quoted) i++;
            else if (value[i] == '"') quoted = !quoted;
            else if (value[i] == ',' && !quoted) return true;
        }
        return false;
    }

    /// <summary>Whether a media type says video: video/*, or the two application types that hold video (Ogg and MP4). Generic types (application/octet-stream), playlists, pages and no type at all do not.</summary>
    internal static bool IsVideoType(string? mediaType) =>
        mediaType is not null && (mediaType.StartsWith("video/", StringComparison.Ordinal) || mediaType is "application/ogg" or "application/mp4");

    /// <summary>True for an answer whose status is 1xx but not 101 (a switch of protocol is the answer itself).</summary>
    private static bool IsInterim(byte[] head) => StatusCode(head) is >= 100 and <= 199 and not 101;

    /// <summary>The status code of a head, read from its first line only and as tolerantly as <see cref="Redirects"/> reads it (a bare line feed ends the line, spaces may repeat, the reason phrase may be missing); null when it cannot be read.</summary>
    private static int? StatusCode(byte[] head)
    {
        int end = Array.IndexOf(head, (byte)'\n');
        var line = Encoding.Latin1.GetString(head, 0, end < 0 ? head.Length : end).TrimEnd('\r');
        var status = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return status.Length >= 2 && int.TryParse(status[1], NumberStyles.None, CultureInfo.InvariantCulture, out int code) ? code : null;
    }

    /// <summary>
    /// Where an answer says to go, as full addresses: every Location header of an answer that is a redirect or whose status line cannot be read
    /// (read tolerantly: a bare line feed ends a line, spaces may repeat). Empty for an ordinary answer. An address that cannot be read comes back
    /// as about:blank, which is never allowed.
    /// </summary>
    private static List<Uri> Redirects(byte[] head, Uri from)
    {
        var lines = Encoding.Latin1.GetString(head).Replace("\r", "").Split('\n');
        int? code = StatusCode(head);
        bool readable = code is not null;
        bool redirect = code is >= 300 and <= 399;
        var found = new List<Uri>();
        // an interim answer that got this far (the caller passes them over) is not an answer this gate can vouch for: fail closed
        if (code is >= 100 and <= 199 and not 101) return [new Uri("about:blank")];
        if (readable && !redirect) return found;
        foreach (var line in lines.Skip(1))
        {
            int colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals("location", StringComparison.OrdinalIgnoreCase))
                found.Add(Uri.TryCreate(from, line[(colon + 1)..].Trim(), out var to) ? to : new Uri("about:blank"));
        }
        if (!readable && found.Count == 0) found.Add(new Uri("about:blank"));
        return found;
    }

    /// <summary>
    /// The TLS handshake with a site, by the platform's own checks: the host name is the one asked for, the chain must lead to a root the operating system
    /// trusts (or, for a test, to one of the roots the gate was given), and the certificate must be in date. No callback can wave a failure through.
    /// </summary>
    private async Task<SslStream> Handshake(Stream raw, Uri target, CancellationToken token, Action<SslPolicyErrors> failed)
    {
        var tls = new SslStream(raw, false);
        try
        {
            // the callback only notes what the platform found and always answers no to a failure: it cannot accept one
            var options = new SslClientAuthenticationOptions { TargetHost = target.IdnHost, RemoteCertificateValidationCallback = (_, _, _, errors) => { if (errors != SslPolicyErrors.None) failed(errors); return errors == SslPolicyErrors.None; } };
            if (_testRoots is not null)
            {
                options.CertificateChainPolicy = new X509ChainPolicy { TrustMode = X509ChainTrustMode.CustomRootTrust, RevocationMode = X509RevocationMode.NoCheck };
                options.CertificateChainPolicy.CustomTrustStore.AddRange(_testRoots);
            }
            await tls.AuthenticateAsClientAsync(options, token);
            return tls;
        }
        catch
        {
            tls.Dispose();
            throw;
        }
    }

    /// <summary>The head with each Location that names an https address changed to the address the engine is given for it (see <see cref="ForEngine"/>); relative ones are read against <paramref name="from"/>.</summary>
    private static byte[] WithLocations(byte[] head, Uri from)
    {
        var lines = Encoding.Latin1.GetString(head).Split("\r\n");
        for (int i = 1; i < lines.Length; i++)
        {
            int colon = lines[i].IndexOf(':');
            if (colon <= 0 || !lines[i][..colon].Trim().Equals("location", StringComparison.OrdinalIgnoreCase)) continue;
            if (Uri.TryCreate(from, lines[i][(colon + 1)..].Trim(), out var to) && to.Scheme == Uri.UriSchemeHttps && ForEngine(to) is { } engine)
                lines[i] = lines[i][..(colon + 1)] + " " + engine.AbsoluteUri;
        }
        return Encoding.Latin1.GetBytes(string.Join("\r\n", lines));
    }

    private async Task Reply(NetworkStream stream, int code)
    {
        string text = code switch { 403 => "Forbidden", 405 => "Method Not Allowed", _ => "Bad Gateway" };
        await stream.WriteAsync(Encoding.ASCII.GetBytes($"HTTP/1.1 {code} {text}\r\nConnection: close\r\nContent-Length: 0\r\n\r\n"), _stop.Token);
    }

    public void Dispose()
    {
        _stop.Cancel();
        _listener.Stop();
    }
}
