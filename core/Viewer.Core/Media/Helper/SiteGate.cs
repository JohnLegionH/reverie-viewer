// Copyright (c) 2026 Legion Builds
// SPDX-License-Identifier: LGPL-2.1-or-later

using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Viewer.Core.Media.Helper;

/// <summary>
/// A plain http proxy on the loopback address that a video engine fetches through, so that the engine can only reach sites the person has allowed.
/// A request for a site that is not allowed is not forwarded (no connection is made to it) and is reported through <c>blocked</c>; a redirect
/// that names such a site is not passed on to the engine but reported the same way. Same-site requests and redirects pass.
/// Only GET and HEAD of absolute http addresses pass; a tunnel (CONNECT, so https) never does. Every upstream request asks for the
/// connection to be closed after the answer, so the engine's request is the only one on a connection.
/// </summary>
public sealed class SiteGate : IDisposable
{
    private const int MaxHead = 16 * 1024;
    private static bool NotPassedOn(string header) => header is "host" or "proxy-connection" or "proxy-authorization" or "connection" or "keep-alive" or "te" or "upgrade";

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _stop = new();
    private readonly Func<string, bool> _allowed;
    private readonly Action<Uri> _blocked;

    /// <param name="allowed">Whether a site (a host name in lower case) may be fetched; called from several threads.</param>
    /// <param name="blocked">Told the address of every request or redirect that was stopped because of its site; called from several threads.</param>
    public SiteGate(Func<string, bool> allowed, Action<Uri> blocked)
    {
        (_allowed, _blocked) = (allowed, blocked);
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
                _ = Task.Run(() => Serve(client));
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
            var head = await ReadHead(down, null);
            if (head is null) return;
            var lines = Encoding.Latin1.GetString(head.Value.Head).Split("\r\n");
            var request = lines[0].Split(' ');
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
            await upstream.ConnectAsync(target.Host, target.Port, _stop.Token);
            var origin = upstream.GetStream();
            await origin.WriteAsync(Encoding.Latin1.GetBytes(up.ToString()), _stop.Token);
            var answer = await ReadHead(origin, request[0]);
            if (answer is null) { await Reply(down, 502); return; }
            if (Redirect(answer.Value.Head, target) is { } to && (to.Scheme != Uri.UriSchemeHttp || !_allowed(to.Host.ToLowerInvariant())))
            {
                _blocked(to);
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
    private async Task<(byte[] Head, byte[] Extra)?> ReadHead(NetworkStream stream, string? _)
    {
        var buffer = new byte[MaxHead];
        int have = 0;
        while (have < buffer.Length)
        {
            int n = await stream.ReadAsync(buffer.AsMemory(have), _stop.Token);
            if (n == 0) return null;
            have += n;
            int end = buffer.AsSpan(0, have).IndexOf("\r\n\r\n"u8);
            if (end >= 0) return (buffer[..(end + 4)], buffer[(end + 4)..have]);
        }
        return null;
    }

    /// <summary>Where a 3xx answer says to go, as a full address; null for any other answer.</summary>
    private static Uri? Redirect(byte[] head, Uri from)
    {
        var lines = Encoding.Latin1.GetString(head).Split("\r\n");
        var status = lines[0].Split(' ');
        if (status.Length < 2 || !int.TryParse(status[1], out int code) || code is < 300 or > 399) return null;
        foreach (var line in lines.Skip(1))
            if (line.StartsWith("location:", StringComparison.OrdinalIgnoreCase))
                return Uri.TryCreate(from, line[9..].Trim(), out var to) ? to : new Uri("about:blank");
        return null;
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
