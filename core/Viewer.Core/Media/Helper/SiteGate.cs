// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Viewer.Core.Media.Helper;

/// <summary>
/// A plain http proxy on the loopback address that a video engine fetches through, so that the engine can only reach sites the person has allowed.
/// A request for a site that is not allowed is not forwarded (no connection is made to it) and is reported through <c>blocked</c>; a redirect
/// that names such a site is not passed on to the engine but reported the same way. Same-site requests and redirects pass.
/// Only GET and HEAD of absolute http addresses pass; a tunnel (CONNECT, so https) never does. A site is a host name: the port is not part of it,
/// and a name that resolves to a local address is reached once the person has allowed the name. Every upstream request asks for the
/// connection to be closed after the answer, so the engine's request is the only one on a connection.
/// </summary>
public sealed class SiteGate : IDisposable
{
    private const int MaxHead = 16 * 1024;
    private const int MaxInterim = 16;
    private const int DefaultMaxConnections = 64;
    private static readonly TimeSpan DefaultUpstreamTimeout = TimeSpan.FromSeconds(30);
    private static bool NotPassedOn(string header) => header is "host" or "proxy-connection" or "proxy-authorization" or "connection" or "keep-alive" or "te" or "upgrade";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, bool> _allowed;
    private readonly Action<Uri> _blocked;
    private readonly TimeSpan _timeout;
    private readonly int _maxConnections;
    private int _connections;

    /// <param name="allowed">Whether a site (a host name in lower case) may be fetched; called from several threads.</param>
    /// <param name="upstreamTimeout">How long a client may take to send its request, and a site to connect and to answer with its head (default 30 s); the body that follows has no limit, a stream may last for hours.</param>
    /// <param name="maxConnections">How many connections are served at once; one past that is closed at once.</param>
    /// <param name="blocked">Told the address of every request or redirect that was stopped because of its site; called from several threads.</param>
    public SiteGate(Func<string, bool> allowed, Action<Uri> blocked, TimeSpan? upstreamTimeout = null, int maxConnections = DefaultMaxConnections)
    {
        (_allowed, _blocked) = (allowed, blocked);
        (_timeout, _maxConnections) = (upstreamTimeout ?? DefaultUpstreamTimeout, maxConnections);
        _listener.Start();
        _ = Task.Run(Accept);
    }

    /// <summary>The address to give the engine as its http proxy.</summary>
    public Uri Proxy => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}");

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
            var request = lines[0].Split(' ');
            if (request.Length == 3 && request[0] == "CONNECT" && Uri.TryCreate("https://" + request[1], UriKind.Absolute, out var tunnel) && tunnel.Host.Length > 0)
            {
                // a tunnel (https): the person is told it is not played, never asked
                _blocked(tunnel);
                await Reply(down, 403);
                return;
            }
            if (request.Length != 3 || request[0] is not ("GET" or "HEAD")) { await Reply(down, 405); return; }
            if (!Uri.TryCreate(request[1], UriKind.Absolute, out var target) || target.Scheme != Uri.UriSchemeHttp || target.Host.Length == 0) { await Reply(down, 403); return; }
            if (!_allowed(target.Host.ToLowerInvariant()))
            {
                _blocked(target);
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
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(_stop.Token);
            limit.CancelAfter(_timeout);
            (byte[] Head, byte[] Extra)? answer;
            NetworkStream origin;
            try
            {
                await upstream.ConnectAsync(target.Host, target.Port, limit.Token);
                origin = upstream.GetStream();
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
            limit.CancelAfter(Timeout.InfiniteTimeSpan);   // the head is in: the body may take as long as it takes
            if (answer is null) { await Reply(down, 502); return; }
            if (Redirects(answer.Value.Head, target).FirstOrDefault(to => to.Scheme != Uri.UriSchemeHttp || !_allowed(to.Host.ToLowerInvariant())) is { } stopped)
            {
                _blocked(stopped);
                await Reply(down, 403);
                return;
            }
            await down.WriteAsync(answer.Value.Head, _stop.Token);
            await down.WriteAsync(answer.Value.Extra, _stop.Token);
            await origin.CopyToAsync(down, _stop.Token);
        }
        catch (Exception e) when (e is OperationCanceledException or IOException or ObjectDisposedException or SocketException or InvalidOperationException) { }
    }

    /// <summary>Reads up to the end of a head; returns the head, and whatever came after it in the same reads.</summary>
    private async Task<(byte[] Head, byte[] Extra)?> ReadHead(NetworkStream stream, byte[]? carried, CancellationToken token)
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
